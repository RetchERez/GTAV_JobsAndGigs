// Jobs & Gigs: shared job state machine host (design 7.1, 7.2).
// Runs one active IJob at a time, manages timeouts, accept hold (0.5 s INPUT_CONTEXT with 74/86 disabled),
// universal recovery checks (abandon, destroy, off-route, pause gate), and guaranteed cleanup.
using System;
using System.Globalization;
using GTA;
using GTA.Math;
using GTA.Native;
using JobsAndGigs.Core;
using JobsAndGigs.Data;
using JobsAndGigs.Rules;
using JobsAndGigs.UI;

namespace JobsAndGigs.Jobs
{
    public sealed class JobRunner
    {
        private const int AcceptHoldMs = 500;

        private readonly JobContext _ctx;
        private readonly OfferRules _offerRules = new OfferRules();

        private IJob _job;
        private JobState _state = JobState.Idle;
        private long _stateElapsedMs;
        private int _stateTimeoutMs;
        private int _lastTickRealMs;
        private bool _hasLastTick;
        private PauseReason _paused = PauseReason.None;

        // Accept hold tracking (control 51 held 0.5 s while disabling 74 and 86).
        private bool _acceptHolding;
        private int _acceptHeldMs;

        // Universal recovery timers (ms of open-gate time).
        private long _abandonedMs;
        private bool _abandonedWarned;
        private long _offRouteMs;
        private float _closestToTarget = float.MaxValue;
        private int _lastWantedLevel;
        private int _recoveryAccumMs;
        private int _startedAt;

        public bool IsActive { get { return _job != null && _state != JobState.Idle; } }
        public JobState State { get { return _state; } }
        /// <summary>How the last job ended, for the in-game test. Idle = cancelled.</summary>
        public JobState LastEnd { get; private set; }
        public JobResult LastResult { get; private set; }
        public IJob CurrentJob { get { return _job; } }
        /// <summary>The player is doing a job they accepted (and hasn't run off with the cash).</summary>
        public bool AtWork
        {
            get
            {
                if (!IsActive || _state == JobState.Offered) return false;
                var details = _job as IJobDetails;
                return details == null || details.OnTheClock;
            }
        }

        public OfferRules OfferTracker { get { return _offerRules; } }

        public JobRunner(JobContext ctx)
        {
            _ctx = ctx;
        }

        /// <summary>Starts a job in Offered (for delivery/taxi offers) or directly in ToPickup (e.g. trucking / street hail).</summary>
        public void Start(IJob job, bool skipOffer = false)
        {
            if (job == null) return;
            if (_paused != PauseReason.None) { Log.Write("No new " + job.Kind + " job: " + _paused); return; } // whatever asked for it, nothing starts during a mission
            if (IsActive) CancelInternal("replaced by new job", false, 0);

            _job = job;
            _startedAt = Game.GameTime;
            _abandonedMs = 0;
            _abandonedWarned = false;
            _offRouteMs = 0;
            _recoveryAccumMs = 0;
            _lastWantedLevel = Game.Player.WantedLevel;
            _hasLastTick = false;

            bool autoAccept = _ctx.AutoAcceptEnabled != null && _ctx.AutoAcceptEnabled();
            if (skipOffer || string.IsNullOrEmpty(job.OfferSummary))
            {
                _offerRules.OnAccepted();
                TransitionTo(JobState.ToPickup);
            }
            else if (autoAccept)
            {
                _offerRules.OnAccepted();
                Notifier.Post(job.FeedIcon, job.BrandName, Lang.T("job.subject.offer"), job.OfferSummary);
                Sounds.Play(SoundCue.OfferPhoneAccept);
                TransitionTo(JobState.ToPickup);
            }
            else
            {
                TransitionTo(JobState.Offered);
            }
        }

        public string GetStatusLine()
        {
            if (!IsActive) return Lang.T("job.status.none");
            return _job.StatusLine ?? "";
        }

        /// <summary>Called every tick while pause gate is open.</summary>
        public void Update()
        {
            if (!IsActive) return;

            int now = Game.GameTime;
            int stepMs = _hasLastTick ? now - _lastTickRealMs : 0;
            if (stepMs < 0) stepMs = 0;
            if (stepMs > Scheduler.MaxStepMs) stepMs = Scheduler.MaxStepMs;
            _lastTickRealMs = now;
            _hasLastTick = true;

            _stateElapsedMs += stepMs;
            _ctx.Blips.PollRouteLength();

            if (_state == JobState.Offered)
            {
                _startedAt = now;
                TickOffered(stepMs);
                return;
            }

            // State timeout check.
            if (_stateTimeoutMs > 0 && _stateElapsedMs >= _stateTimeoutMs)
            {
                HandleStateTimeout();
                return;
            }

            // Universal recovery checks (throttled to 4 Hz of open-gate time).
            _recoveryAccumMs += stepMs;
            if (_recoveryAccumMs >= 250)
            {
                int recDt = _recoveryAccumMs;
                _recoveryAccumMs = 0;
                if (CheckUniversalRecovery(recDt)) return;
            }

            if (AtWork && WorkSignal.AttackedCrewSince(_startedAt))
            {
                ApplyRecovery(RecoveryEvent.CrewAttacked, "attacked a crew");
                WorkSignal.End(); // they fight back
                return;
            }

            // Tick the active job.
            JobState next = _job.OnTickState(_state, _ctx, stepMs / 1000.0);
            if (!IsActive) return; // job may have ended itself
            // Jobs notice a lost vehicle before the check above does; it is a failure either way.
            if (next == JobState.Interrupted && _job.RequiresVehicle && _job.JobVehicle != null && IsDestroyed(_job.JobVehicle))
                ApplyRecovery(RecoveryEvent.VehicleDestroyed, "job vehicle destroyed");
            else if (next != _state) TransitionTo(next);
        }

        /// <summary>Called when PauseGate changes state. Freezes timers on short pauses; interrupts/fails on missions/death.</summary>
        public void OnPauseGateChanged(PauseReason reason)
        {
            _paused = reason;
            if (!IsActive) return;
            if (reason == PauseReason.None)
            {
                _hasLastTick = false; // resume without counting paused duration
                return;
            }

            if (reason == PauseReason.Cutscene || reason == PauseReason.FadedOut || reason == PauseReason.NoControl)
            {
                _hasLastTick = false;
                return;
            }

            if (_state == JobState.Offered) { CancelInternal("offer dropped: " + reason, false, 0); return; }

            RecoveryEvent ev;
            if (reason == PauseReason.Online) ev = RecoveryEvent.Online;
            else if (reason == PauseReason.CharacterSwitch) ev = RecoveryEvent.CharacterSwitch;
            else if (reason == PauseReason.PlayerNotPlaying) 
                ev = Function.Call<bool>(Hash.IS_PLAYER_BEING_ARRESTED, Game.Player, true) ? RecoveryEvent.Arrest : RecoveryEvent.Death;
            else ev = RecoveryEvent.MissionOrSideJob;

            ApplyRecovery(ev, reason.ToString());
        }

        public void InterruptForError(string why)
        {
            if (!IsActive) return;
            ApplyRecovery(RecoveryEvent.ExceptionFailure, why);
        }

        /// <summary>Free, zero-penalty cancellation from the Jobs menu (matches Rockstar's always-free quit rule).</summary>
        public void CancelByPlayer()
        {
            if (!IsActive) return;
            CancelInternal("cancelled by player", true, 0);
        }

        public void AbortAll()
        {
            if (!IsActive) return;
            CancelInternal("script abort", false, 0);
        }

        private void TransitionTo(JobState next)
        {
            if (_job == null) return;
            _state = next;
            _stateElapsedMs = 0;
            _closestToTarget = float.MaxValue;
            _acceptHolding = false;
            _acceptHeldMs = 0;

            if (next == JobState.Done) { FinishDone(); return; }
            if (next == JobState.Failed) { FinishEnded(JobState.Failed, 0, _job.FailureStars, FailText()); return; }
            if (next == JobState.Interrupted)
            {
                int partial = _job.ComputePartialPay(_ctx);
                FinishEnded(JobState.Interrupted, partial, 0,
                    partial > 0 ? Lang.C("job.ended.interruptedPay", "pay", partial.ToString("N0", CultureInfo.InvariantCulture))
                                : Lang.C("job.ended.interrupted"));
                return;
            }

            if (next == JobState.Offered)
            {
                _stateTimeoutMs = _ctx.Config.OfferAcceptSeconds * 1000;
                Sounds.Play(SoundCue.OfferTextTone);
                Notifier.Post(_job.FeedIcon, _job.BrandName, Lang.T("job.subject.offer"), _job.OfferSummary);
                Log.Write("Job offered (" + _job.Kind + "): " + _job.OfferSummary);
            }
            else
            {
                int customTimeout = _job.OnEnterState(next, _ctx);
                _stateTimeoutMs = customTimeout > 0 ? customTimeout : DefaultTimeoutMs(next);
                Log.Write("Job " + _job.Kind + " -> " + next + " (timeout " + (_stateTimeoutMs / 1000) + " s)");
            }
        }

        private int DefaultTimeoutMs(JobState state)
        {
            double km = _ctx.Blips.RouteMiles / PayRules.MetersToMiles / 1000.0;
            switch (state)
            {
                case JobState.ToPickup: return RecoveryRules.ToPickupTimeoutMs(km);
                case JobState.AtPickup: return RecoveryRules.AtStopTimeoutMs;
                case JobState.ToDropoff: return RecoveryRules.ToDropoffTimeoutMs(km);
                case JobState.AtDropoff: return RecoveryRules.AtStopTimeoutMs;
                default: return 0;
            }
        }

        private void TickOffered(int stepMs)
        {
            if (_stateElapsedMs >= _stateTimeoutMs)
            {
                Help.Clear();
                bool offDuty = _offerRules.OnIgnored();
                string brand = _job.BrandName;
                Log.Write("Job offer lapsed (" + _job.Kind + ", ignores=" + _offerRules.ConsecutiveIgnores + ", offDuty=" + offDuty + ")");
                CancelInternal("offer lapsed", false, 0);
                if (offDuty && _ctx.PutOffDuty != null) _ctx.PutOffDuty(brand);
                return;
            }

            // Disable 74 (headlights / trailer detach) and 86 (horn) during the offer window (design 6.5).
            Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 74, true);
            Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 86, true);
            Help.ShowThisFrame(Lang.C("job.prompt.accept"));

            bool pressed = Buttons.ContextHeld;
            if (pressed)
            {
                if (!_acceptHolding) { _acceptHolding = true; _acceptHeldMs = 0; }
                else
                {
                    _acceptHeldMs += stepMs;
                    if (_acceptHeldMs >= AcceptHoldMs)
                    {
                        _acceptHolding = false;
                        _acceptHeldMs = 0;
                        Help.Clear();
                        _offerRules.OnAccepted();
                        Sounds.Play(SoundCue.OfferPhoneAccept);
                        TransitionTo(JobState.ToPickup);
                    }
                }
            }
            else
            {
                _acceptHolding = false;
                _acceptHeldMs = 0;
            }
        }

        private void HandleStateTimeout()
        {
            // Jobs with several stops skip the one that timed out instead of ending.
            var multi = _job as IOwnTimeouts;
            if (multi != null)
            {
                JobState next = multi.OnTimeout(_state, _ctx);
                if (next != JobState.Idle)
                {
                    Log.Write("Job " + _job.Kind + " timed out in " + _state + " -> " + next);
                    TransitionTo(next);
                    return;
                }
            }
            RecoveryEvent ev;
            switch (_state)
            {
                case JobState.ToPickup: ev = RecoveryEvent.TimeoutToPickup; break;
                case JobState.AtPickup: ev = RecoveryEvent.TimeoutAtPickup; break;
                case JobState.ToDropoff: ev = RecoveryEvent.TimeoutToDropoff; break;
                case JobState.AtDropoff: ev = RecoveryEvent.TimeoutAtDropoff; break;
                default: return;
            }
            ApplyRecovery(ev, "timeout in " + _state);
        }

        private string FailText()
        {
            var details = _job as IJobDetails;
            return Lang.C(details != null && details.FailKey != null ? details.FailKey : "job.ended.failed");
        }

        /// <summary>Blown up, burnt out or sunk.</summary>
        public static bool IsDestroyed(Vehicle veh)
        {
            return !veh.Exists() || veh.IsDead
                || Function.Call<float>(Hash.GET_VEHICLE_ENGINE_HEALTH, veh) <= -3900f
                || (Function.Call<bool>(Hash.IS_ENTITY_IN_WATER, veh) && !Function.Call<bool>(Hash.IS_VEHICLE_ON_ALL_WHEELS, veh) && veh.SubmersionLevel > 0.7f);
        }

        private bool CheckUniversalRecovery(int dtMs)
        {
            Ped ped = Game.Player.Character;
            if (ped == null || !ped.Exists()) return false;

            // Wanted level check (job continues; taxi applies comfort penalty).
            int wanted = Game.Player.WantedLevel;
            if (wanted > _lastWantedLevel)
                _job.OnWantedLevel(_ctx, wanted);
            _lastWantedLevel = wanted;

            // Job vehicle checks (only while driving between stops, not while walking up at a stop).
            Vehicle veh = _job.JobVehicle;
            if (_job.RequiresVehicle && veh != null)
            {
                if (IsDestroyed(veh))
                {
                    ApplyRecovery(RecoveryEvent.VehicleDestroyed, "job vehicle destroyed");
                    return true;
                }

                if (_state == JobState.AtPickup || _state == JobState.AtDropoff) { } // walking around at a stop is part of the work
                else if (!ped.IsInVehicle(veh))
                {
                    _abandonedMs += dtMs;
                    if (!_abandonedWarned && _abandonedMs >= RecoveryRules.AbandonedWarnMs)
                    {
                        _abandonedWarned = true;
                        Help.Show(Lang.C("job.warn.returnVehicle"), 6000, true);
                    }
                    else if (_abandonedMs >= RecoveryRules.AbandonedEndMs)
                    {
                        ApplyRecovery(RecoveryEvent.VehicleAbandoned3Min, "vehicle abandoned 3 min");
                        return true;
                    }
                }
                else
                {
                    _abandonedMs = 0;
                    _abandonedWarned = false;
                }
            }

            // Off-route check: 5 km+ from active target for 2 min.
            Vector3? target = _job.ActiveTarget;
            if (target.HasValue && (_state == JobState.ToPickup || _state == JobState.ToDropoff))
            {
                float dist = ped.Position.DistanceTo(target.Value);
                if (dist < _closestToTarget) _closestToTarget = dist;
                if (RecoveryRules.IsOffRoute(dist, _closestToTarget))
                {
                    _offRouteMs += dtMs;
                    if (_offRouteMs >= RecoveryRules.OffRouteEndMs)
                    {
                        ApplyRecovery(RecoveryEvent.OffRoute2Min, "off-route 5km+ for 2 min");
                        return true;
                    }
                }
                else
                {
                    _offRouteMs = 0;
                }
            }

            return false;
        }

        private void ApplyRecovery(RecoveryEvent ev, string why)
        {
            if (_job == null) return;
            RecoveryOutcome outcome = RecoveryRules.Evaluate(ev, _state);
            Log.Write("Job recovery (" + _job.Kind + ", " + ev + ", " + why + ") -> " + outcome.Action);

            switch (outcome.Action)
            {
                case RecoveryAction.CompleteAnyway:
                    FinishDone();
                    break;
                case RecoveryAction.EndPartialPay:
                case RecoveryAction.InterruptPartialPay:
                {
                    int partial = _job.ComputePartialPay(_ctx);
                    string msg = partial > 0
                        ? Lang.C("job.ended.partialPay", "pay", partial.ToString("N0", CultureInfo.InvariantCulture))
                        : Lang.C("job.ended.interrupted");
                    FinishEnded(JobState.Interrupted, partial, 0, msg);
                    break;
                }
                case RecoveryAction.CancelNoPay:
                {
                    int stars = outcome.Rating == RatingImpact.SmallHit ? 2 : 0;
                    FinishEnded(JobState.Failed, 0, stars, Lang.C("job.ended.cancelled"));
                    break;
                }
                case RecoveryAction.FailNoPay:
                    FinishEnded(JobState.Failed, 0, outcome.Rating == RatingImpact.SmallHit ? 2 : 0, Lang.T(RecoveryRules.FailKey(ev)));
                    break;
                case RecoveryAction.ShutdownOnline:
                    CancelInternal("online", false, 0);
                    break;
                default:
                    break;
            }
        }

        private void FinishDone()
        {
            IJob job = _job;
            JobResult res = job.BuildCompletionResult(_ctx);
            LastEnd = JobState.Done;
            LastResult = res;
            CleanupActive();

            if (res.Total > 0 && _ctx.PayPlayer != null)
            {
                _ctx.PayPlayer(res.Total);
                Sounds.Play(SoundCue.PaidMoneyTotal);
            }
            if (_ctx.RecordJobEnd != null) _ctx.RecordJobEnd(job.Kind, JobState.Done, res);

            string body = res.Summary;
            if (string.IsNullOrEmpty(body))
            {
                body = res.Tip > 0
                    ? Lang.C("job.done.withTip", "fare", res.Fare.ToString("N0", CultureInfo.InvariantCulture),
                        "tip", res.Tip.ToString("N0", CultureInfo.InvariantCulture), "stars", res.Stars)
                    : Lang.C("job.done.noTip", "fare", res.Total.ToString("N0", CultureInfo.InvariantCulture), "stars", res.Stars);
                if (!string.IsNullOrEmpty(res.BonusLabel)) body += " (" + res.BonusLabel + ")";
            }
            Notifier.Post(job.FeedIcon, job.BrandName, Lang.T("job.subject.complete"), body);
            Log.Write("Job DONE (" + job.Kind + "): $" + res.Fare + " + $" + res.Tip + " tip = $" + res.Total + ", " + res.Stars + " stars, " + res.Miles.ToString("0.00", CultureInfo.InvariantCulture) + " mi");
        }

        private void FinishEnded(JobState finalState, int partialPay, int stars, string message)
        {
            IJob job = _job;
            CleanupActive();

            if (partialPay > 0 && _ctx.PayPlayer != null)
            {
                _ctx.PayPlayer(partialPay);
                Sounds.Play(SoundCue.PaidMoneyTotal);
            }
            var details = job as IJobDetails;
            Log.Write("Job " + finalState + " (" + job.Kind + "): " + (details != null && details.FailKey != null ? details.FailKey : message) + ", paid $" + partialPay);
            var res = new JobResult { Fare = partialPay, Total = partialPay, Stars = stars };
            LastEnd = finalState;
            LastResult = res;
            if (_ctx.RecordJobEnd != null) _ctx.RecordJobEnd(job.Kind, finalState, res);
            if (!string.IsNullOrEmpty(message))
                Notifier.Post(job.FeedIcon, job.BrandName, finalState == JobState.Failed && message != Lang.T("job.ended.cancelled") ? Lang.T("job.subject.failed") : Lang.T("job.subject.ended"), message);
        }

        private void CancelInternal(string why, bool notify, int partialPay)
        {
            IJob job = _job;
            LastEnd = JobState.Idle;
            LastResult = default(JobResult);
            CleanupActive();
            Log.Write("Job cancelled (" + (job != null ? job.Kind.ToString() : "none") + "): " + why);
            if (notify && job != null)
                Notifier.Post(job.FeedIcon, job.BrandName, Lang.C("job.subject.ended"), Lang.C("job.ended.cancelled"));
        }

        private void CleanupActive()
        {
            IJob job = _job;
            _job = null;
            _state = JobState.Idle;
            _stateElapsedMs = 0;
            _stateTimeoutMs = 0;
            _acceptHolding = false;
            _acceptHeldMs = 0;
            _abandonedMs = 0;
            _abandonedWarned = false;
            _offRouteMs = 0;
            _recoveryAccumMs = 0;

            try { if (job != null) job.Cleanup(_ctx); } catch (Exception ex) { Log.Error("Job.Cleanup", ex); }
            _ctx.Blips.Clear();
            _ctx.Bars.Hide();
            Help.Clear();
        }
    }
}
