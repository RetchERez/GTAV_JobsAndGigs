// Jobs & Gigs: shared job state machine host (design 7.1, 7.2).
// Runs one active IJob at a time: state timeouts, the offer window, Rockstar's out-of-vehicle and wanted handling,
// universal recovery checks (destroyed, off-route, pause gate), the end-of-job shard or quiet reason line, and guaranteed cleanup.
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
        private readonly JobContext _ctx;
        private readonly OfferRules _offerRules = new OfferRules();

        private IJob _job;
        private JobState _state = JobState.Idle;
        private long _stateElapsedMs;
        private int _stateTimeoutMs;
        private bool _defaultTimeout, _routeAdjusted, _lateWarned; // travel limits grow once the GPS has measured the real route
        private int _lastTickRealMs;
        private bool _hasLastTick;
        private PauseReason _paused = PauseReason.None;

        // Out of the work vehicle between stops (Rockstar: destination hidden, blue blip and route on the vehicle, "Get back in").
        private bool _away;
        private int _awayPendingMs;
        private int _awayMs; // time out of the vehicle (not counting a wanted hold): the distance ends the call only after 2 min
        private Blip _vehBlip;

        // Wanted during a call (Rockstar: destination hidden, "Lose the cops.", clock stopped, called off after 3 minutes).
        private bool _wantedHold;
        private int _wantedMs;

        // Universal recovery timers (ms of open-gate time).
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

        /// <summary>The player is out of the work vehicle between stops and is being asked to get back in.</summary>
        public bool AwayFromVehicle { get { return _away; } }

        /// <summary>The call is on hold until the police are lost.</summary>
        public bool HeldByWanted { get { return _wantedHold; } }

        public OfferRules OfferTracker { get { return _offerRules; } }

        public JobRunner(JobContext ctx)
        {
            _ctx = ctx;
        }

        /// <summary>Starts a job in Offered (for delivery/taxi offers) or directly in ToPickup (e.g. trucking / street hail).</summary>
        public void Start(IJob job, bool skipOffer = false, bool acceptNow = false)
        {
            if (job == null) return;
            if (_paused != PauseReason.None) { Log.Write("No new " + job.Kind + " job: " + _paused); return; } // whatever asked for it, nothing starts during a mission
            if (IsActive) CancelInternal("replaced by new job", false, 0);

            _job = job;
            _startedAt = Game.GameTime;
            _offRouteMs = 0;
            _recoveryAccumMs = 0;
            _away = _wantedHold = false;
            _awayPendingMs = _wantedMs = _awayMs = 0;
            SyncContext();
            _lastWantedLevel = Game.Player.WantedLevel;
            _hasLastTick = false;
            Shard.Stop(); // the last job's shard makes way for the new call

            bool autoAccept = _ctx.AutoAcceptEnabled != null && _ctx.AutoAcceptEnabled();
            if (skipOffer || string.IsNullOrEmpty(job.OfferSummary))
            {
                _offerRules.OnAccepted();
                TransitionTo(JobState.ToPickup);
            }
            else if (autoAccept || acceptNow) // acceptNow: vehicle jobs, where every call is taken straight away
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

            if (!_wantedHold) _stateElapsedMs += stepMs; // the clock stops while the player loses the police
            _ctx.Blips.PollRouteLength();

            if (_state == JobState.Offered)
            {
                _startedAt = now;
                TickOffered(stepMs);
                return;
            }

            // Travel limits were first set from a straight-line guess: once the GPS has the real route, never give less than it needs.
            if (_defaultTimeout && !_routeAdjusted && _ctx.Blips.RouteMeasured && (_state == JobState.ToPickup || _state == JobState.ToDropoff))
            {
                _routeAdjusted = true;
                int measured = DefaultTimeoutMs(_state);
                if (measured > _stateTimeoutMs) { _stateTimeoutMs = measured; Log.Write("Job " + _job.Kind + ": time limit now " + (measured / 1000) + " s for the measured route"); }
            }
            if (!_lateWarned && !_wantedHold && _stateTimeoutMs > 0 && (_state == JobState.ToPickup || _state == JobState.ToDropoff) && _stateElapsedMs >= _stateTimeoutMs * 3L / 4)
            {
                _lateWarned = true;
                var safety = _job as ISafetyTimeout;
                if (safety == null || !safety.IsSafetyNet(_state)) // a safety-net limit isn't a deadline: no "hurry up" for it
                {
                    Help.Show(Lang.C("job.warn.late"), 6000, true);
                    Log.Write("Job " + _job.Kind + ": hurry warning shown in " + _state);
                }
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
            SyncContext();
            JobState next = _job.OnTickState(_state, _ctx, stepMs / 1000.0);
            if (!IsActive) return; // job may have ended itself
            // Jobs notice a lost vehicle before the check above does; it is a failure either way.
            if (next == JobState.Interrupted && _job.RequiresVehicle && _job.JobVehicle != null && IsDestroyed(_job.JobVehicle))
                ApplyRecovery(RecoveryEvent.VehicleDestroyed, "job vehicle destroyed");
            else if (next != _state) TransitionTo(next);
            if (IsActive) UpdateCountdown();
        }

        /// <summary>The TIME row of the job bars: shown while the job has a real countdown running, hidden otherwise.</summary>
        private void UpdateCountdown()
        {
            var countdown = _job as ICountdown;
            int msLeft;
            string label;
            if (countdown != null && countdown.CountdownMs(out msLeft, out label)) _ctx.Bars.SetTime(label, msLeft);
            else _ctx.Bars.HideTime();
        }

        /// <summary>Copies the hold and away flags into the context the jobs read.</summary>
        private void SyncContext()
        {
            _ctx.HeldByWanted = _wantedHold;
            _ctx.AwayFromVehicle = _away;
        }

        /// <summary>Called when PauseGate changes state. Freezes timers on short pauses; interrupts/fails on missions/death.</summary>
        public void OnPauseGateChanged(PauseReason reason)
        {
            _paused = reason;
            if (!IsActive) return;
            if (reason == PauseReason.None)
            {
                _hasLastTick = false; // resume without counting paused duration
                if (_state != JobState.Offered) Objective.Repeat(); // back from a cutscene or a fade: say again what to do
                return;
            }

            // No offer stays up without player control, in a minigame or during a character switch (Rockstar's rule).
            if (_state == JobState.Offered) { CancelInternal("offer dropped: " + reason, false, 0); return; }

            // A random event nearby (a mugging, a bike thief) only holds the job: it carries on once the event is over.
            if (reason == PauseReason.Cutscene || reason == PauseReason.FadedOut || reason == PauseReason.NoControl || reason == PauseReason.RandomEvent)
            {
                _hasLastTick = false;
                return;
            }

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
            _defaultTimeout = _routeAdjusted = _lateWarned = false;
            _closestToTarget = float.MaxValue;
            _awayPendingMs = 0;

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

            // At a stop, walking around is part of the work: the destination comes back before the job says what to do there.
            if (_away && !RecoveryRules.TravelState(_job.Kind, next)) EndAway();
            SyncContext();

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
                _defaultTimeout = customTimeout <= 0;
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

        /// <summary>The offer window: one press accepts, as in Rockstar's own jobs. A wanted level takes the offer away.</summary>
        private void TickOffered(int stepMs)
        {
            if (Game.Player.WantedLevel > 0)
            {
                CancelInternal("offer dropped: wanted", false, 0); // not the player ignoring it, so it doesn't count toward going off duty
                return;
            }
            if (_stateElapsedMs >= _stateTimeoutMs)
            {
                Help.Clear();
                bool offDuty = _offerRules.OnIgnored();
                string brand = _job.BrandName;
                Log.Write("Job offer lapsed (" + _job.Kind + ", ignores=" + _offerRules.ConsecutiveIgnores + ", offDuty=" + offDuty + ")");
                CancelInternal("offer lapsed", false, 0);
                if (offDuty && _ctx.PutOffDuty != null) _ctx.PutOffDuty(brand);
                else Help.ShowOnce("job.offer.expired", Lang.C("job.offer.expired"), 1);
                return;
            }

            // E is also the horn and D-pad right the headlights in a vehicle, so those wait while the offer is up (design 6.5).
            Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 74, true);
            Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 86, true);
            Help.ShowThisFrame(Lang.C("job.prompt.acceptTap"));

            if (Buttons.AcceptTapped || Buttons.RobotHeld)
            {
                Help.Clear();
                _offerRules.OnAccepted();
                Sounds.Play(SoundCue.OfferPhoneAccept);
                TransitionTo(JobState.ToPickup);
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

            int wanted = Game.Player.WantedLevel;
            if (wanted > _lastWantedLevel)
                _job.OnWantedLevel(_ctx, wanted);
            _lastWantedLevel = wanted;
            if (CheckWanted(wanted, dtMs)) return true;

            // The work vehicle: destroyed fails the call; out of it between stops, Rockstar's "get back in", and the call ends only
            // when the player is more than 250 m away after 2 minutes out of it. RequiresVehicle is asked every time: a job turns it
            // off while the vehicle may be left on purpose (a robbery, a foot chase).
            Vehicle veh = _job.JobVehicle;
            if (_job.RequiresVehicle && veh != null)
            {
                if (IsDestroyed(veh))
                {
                    ApplyRecovery(RecoveryEvent.VehicleDestroyed, "job vehicle destroyed");
                    return true;
                }

                if (!RecoveryRules.TravelState(_job.Kind, _state))
                {
                    _awayPendingMs = 0; // walking around at a stop is part of the work
                    if (_away) EndAway();
                }
                else if (!InOrGettingIn(ped, veh))
                {
                    if (!_away)
                    {
                        _awayPendingMs += dtMs;
                        if (_awayPendingMs >= RecoveryRules.OutOfVehicleSettleMs) BeginAway(veh);
                    }
                    else
                    {
                        if (!_wantedHold) _awayMs += dtMs; // losing the police on foot doesn't use up the time
                        if (RecoveryRules.LeftBehind(ped.Position.DistanceTo(veh.Position), _awayMs))
                        {
                            ApplyRecovery(RecoveryEvent.VehicleLeftBehind, "more than " + (int)RecoveryRules.LeftBehindMeters + " m from the vehicle after " + (_awayMs / 1000) + " s out of it");
                            return true;
                        }
                    }
                }
                else
                {
                    _awayPendingMs = 0;
                    if (_away) EndAway();
                }
            }
            else if (_away) EndAway(); // the job no longer needs its vehicle in this state (e.g. a foot chase)

            // Off-route check: 5 km+ from active target for 2 min.
            Vector3? target = _job.ActiveTarget;
            if (target.HasValue && RecoveryRules.TravelState(_job.Kind, _state) && !_wantedHold)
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

        private static bool InOrGettingIn(Ped ped, Vehicle veh)
        {
            if (ped.IsInVehicle(veh)) return true;
            Vehicle entering = ped.VehicleTryingToEnter;
            return entering != null && entering.Handle == veh.Handle;
        }

        // ---- out of the vehicle

        private void BeginAway(Vehicle veh)
        {
            _away = true;
            _awayPendingMs = 0;
            _awayMs = 0;
            SyncContext();
            _ctx.Blips.SetHidden(true);
            if (_vehBlip == null) _vehBlip = Blips.ForVehicle(veh, BlipColor.Blue, Lang.T("job.blip.workVehicle"), route: true);
            if (!_wantedHold) Objective.ShowOverride(Lang.T("job.obj.backInVehicle"));
            Log.Write("Job " + _job.Kind + ": out of the vehicle in " + _state + ", asked to get back in");
        }

        private void EndAway()
        {
            _away = false;
            _awayPendingMs = 0;
            _awayMs = 0;
            SyncContext();
            DeleteVehicleBlip();
            _ctx.Blips.SetHidden(_wantedHold);
            if (!_wantedHold) Objective.EndOverride(); // the job's own objective again (Rockstar repeats it)
            if (_job != null) Log.Write("Job " + _job.Kind + ": back with the vehicle");
        }

        private void DeleteVehicleBlip()
        {
            if (_vehBlip != null && _vehBlip.Exists()) _vehBlip.Delete();
            _vehBlip = null;
        }

        // ---- wanted

        /// <summary>Rockstar's rule: a wanted level before a passenger is picked up cancels; otherwise the destination is hidden
        /// and the clock stops until the police are lost. True when the job ended.</summary>
        private bool CheckWanted(int wanted, int dtMs)
        {
            var details = _job as IJobDetails;
            bool applies = RecoveryRules.WantedHolds(_job.Kind, _state) && (details == null || details.OnTheClock);
            if (wanted > 0 && applies)
            {
                if (!_wantedHold)
                {
                    if (RecoveryRules.WantedCancels(_job.Kind, _state))
                    {
                        ApplyRecovery(RecoveryEvent.WantedBeforePickup, "wanted before the pickup");
                        return true;
                    }
                    _wantedHold = true;
                    _wantedMs = 0;
                    _ctx.Blips.SetHidden(true);
                    Objective.ShowOverride(Lang.T("job.obj.loseCops"));
                    Log.Write("Job " + _job.Kind + ": wanted in " + _state + ", on hold until the police are lost");
                    return false;
                }
                _wantedMs += dtMs;
                if (_wantedMs >= RecoveryRules.WantedEndMs)
                {
                    ApplyRecovery(RecoveryEvent.WantedTooLong, "still wanted after " + (RecoveryRules.WantedEndMs / 1000) + " s");
                    return true;
                }
                return false;
            }
            if (_wantedHold)
            {
                _wantedHold = false;
                _hasLastTick = false;
                _ctx.Blips.SetHidden(_away);
                if (_away) Objective.ShowOverride(Lang.T("job.obj.backInVehicle"));
                else Objective.EndOverride(); // the job's own objective again
                Log.Write("Job " + _job.Kind + ": police lost after " + (_wantedMs / 1000) + " s");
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
                    string pay = partial.ToString("N0", CultureInfo.InvariantCulture);
                    string key = RecoveryRules.EndKey(ev, partial > 0);
                    string msg = key != null ? Lang.C(key, "pay", pay)
                        : partial > 0 ? Lang.C("job.ended.partialPay", "pay", pay)
                        : Lang.C("job.ended.interrupted");
                    FinishEnded(JobState.Interrupted, partial, 0, msg);
                    break;
                }
                case RecoveryAction.CancelNoPay:
                {
                    int stars = outcome.Rating == RatingImpact.SmallHit ? 2 : 0;
                    string key = RecoveryRules.EndKey(ev, false) ?? "job.ended.cancelled";
                    // A customer who cancels isn't the player failing: it counts as cut short, not failed.
                    FinishEnded(ev == RecoveryEvent.WantedBeforePickup ? JobState.Interrupted : JobState.Failed, 0, stars, Lang.C(key));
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

        /// <summary>Done: Rockstar's midsized shard with the job's name and the pay, instead of a feed message saying the same.</summary>
        private void FinishDone()
        {
            IJob job = _job;
            JobResult res = job.BuildCompletionResult(_ctx);
            LastEnd = JobState.Done;
            LastResult = res;
            CleanupActive();

            bool shard = !res.NotCompleted; // keeping the cash isn't a job well done
            if (res.Total > 0 && _ctx.PayPlayer != null)
            {
                _ctx.PayPlayer(res.Total);
                if (!shard) Sounds.Play(SoundCue.PaidMoneyTotal); // the shard has its own sound
            }
            if (_ctx.RecordJobEnd != null) _ctx.RecordJobEnd(job.Kind, JobState.Done, res);

            string feed = res.Summary; // a job's own summary says something the shard doesn't, so it stays
            if (string.IsNullOrEmpty(feed) && !shard) feed = DoneFeedText(res);
            if (shard)
            {
                string detail = res.Tip > 0
                    ? Lang.T("job.shard.detail", "fare", Money(res.Fare), "tip", Money(res.Tip), "total", Money(res.Total))
                    : Lang.T("job.shard.detailNoTip", "total", Money(res.Total));
                string icon = job.FeedIcon, brand = job.BrandName, fallback = string.IsNullOrEmpty(feed) ? DoneFeedText(res) : null;
                Shard.ShowPassed(brand, detail, fallback == null ? (Action)null
                    : () => Notifier.Post(icon, brand, Lang.T("job.subject.complete"), fallback));
            }
            if (!string.IsNullOrEmpty(feed)) Notifier.Post(job.FeedIcon, job.BrandName, Lang.T("job.subject.complete"), feed);
            Log.Write("Job DONE (" + job.Kind + "): $" + res.Fare + " + $" + res.Tip + " tip = $" + res.Total + ", " + res.Stars + " stars, " + res.Miles.ToString("0.00", CultureInfo.InvariantCulture) + " mi");
        }

        private static string DoneFeedText(JobResult res)
        {
            string body = res.Tip > 0
                ? Lang.C("job.done.withTip", "fare", Money(res.Fare), "tip", Money(res.Tip), "stars", res.Stars)
                : Lang.C("job.done.noTip", "fare", Money(res.Total), "stars", res.Stars);
            if (!string.IsNullOrEmpty(res.BonusLabel)) body += " (" + res.BonusLabel + ")";
            return body;
        }

        private static string Money(int n) { return n.ToString("N0", CultureInfo.InvariantCulture); }

        /// <summary>Failed or cut short: quiet, as Rockstar's small jobs end. Prints and help are cleared, and one feed line says why.</summary>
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
            if (string.IsNullOrEmpty(message)) message = Lang.C(finalState == JobState.Failed ? "job.ended.failed" : "job.ended.interrupted");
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
            _offRouteMs = 0;
            _recoveryAccumMs = 0;
            _away = _wantedHold = false;
            _awayPendingMs = _wantedMs = _awayMs = 0;
            SyncContext();
            DeleteVehicleBlip();

            try { if (job != null) job.Cleanup(_ctx); } catch (Exception ex) { Log.Error("Job.Cleanup", ex); }
            _ctx.Blips.Clear();
            _ctx.Blips.SetHidden(false);
            _ctx.Bars.HideTime();
            _ctx.Bars.Hide();
            Objective.Clear();
            Help.Clear();
            Help.DropWaiting();
        }
    }
}
