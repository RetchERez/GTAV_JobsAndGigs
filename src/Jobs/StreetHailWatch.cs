// Jobs & Gigs: ambient street-hail scanner while on Strangr Taxi duty (design 8.2).
// Scans nearby ambient peds at most twice a second; ped stays ambient until the player stops,
// then is taken over with SetIsPersistentNoClearTask(true) and handed to TaxiJob.
using System;
using GTA;
using GTA.Math;
using GTA.Native;
using JobsAndGigs.Core;
using JobsAndGigs.Data;
using JobsAndGigs.Rules;
using JobsAndGigs.UI;
using JobsAndGigs.World;

namespace JobsAndGigs.Jobs
{
    public sealed class StreetHailWatch
    {
        private const int ScanIntervalMs = 500;
        private const int MinGapMs = 60000;
        private const int MaxGapMs = 180000;
        private const int HailTimeoutMs = 25000;

        private readonly AnimRequest _animReq = new AnimRequest();

        private Ped _hailer;
        private Blip _hailBlip;
        private int _hailElapsedMs;
        private int _nextHailRemainingMs;
        private bool _gapScheduled;
        private int _scanAccumMs;
        private bool _animPlaying;

        public bool HasActiveHail { get { return _hailer != null && _hailer.Exists(); } }

        public void Reset()
        {
            ClearHail(playForgetIt: false);
            _nextHailRemainingMs = 0;
            _gapScheduled = false;
            _scanAccumMs = 0;
        }

        /// <summary>Called on tick while gate is open, on Taxi duty, idle, not in a cab, and StreetHails=true.</summary>
        public TaxiJob Update(JobContext ctx, int stepMs)
        {
            Ped player = Game.Player.Character;
            if (player == null || !player.Exists()) return null;

            Vehicle car;
            if (VehicleCheck.ForRideshare(player, out car) != VehicleVerdict.Ok)
            {
                if (HasActiveHail) ClearHail(playForgetIt: false);
                return null;
            }

            if (HasActiveHail)
                return UpdateActiveHail(player, car, ctx, stepMs);

            // Wait for 60-180 s of open-gate free-roam time between hails and throttle scans to 2 Hz.
            if (!_gapScheduled)
            {
                ScheduleNext(ctx);
                return null;
            }
            if (_nextHailRemainingMs > 0)
            {
                _nextHailRemainingMs -= stepMs;
                return null;
            }
            _scanAccumMs += stepMs;
            if (_scanAccumMs < ScanIntervalMs) return null;
            _scanAccumMs = 0;

            // Only hail at city/town driving speeds (not highways at >50 mph).
            if (car.Speed > 22.5f || !Metro.City(car.Position.X, car.Position.Y)) return null;

            TryStartHail(player, car);
            return null;
        }

        private void TryStartHail(Ped player, Vehicle car)
        {
            Vector3 fwd = car.ForwardVector;
            Ped[] nearby = GTA.World.GetNearbyPeds(player, 50f);
            Ped best = null;
            float bestDist = 999f;

            for (int i = 0; i < nearby.Length; i++)
            {
                Ped p = nearby[i];
                if (p == null || !p.Exists() || p == player || p.IsPlayer || p.IsDead || p.IsInVehicle() || p.IsInCombat || p.IsFleeing)
                    continue;
                if (!p.IsHuman || p.IsPersistent) continue;
                Vector3 toPed = p.Position - car.Position;
                float dist = toPed.Length();
                if (dist < 14f || dist > 48f) continue;
                // Must be ahead of the car.
                if (Vector3.Dot(fwd, toPed / dist) < 0.45f) continue;
                if (dist < bestDist) { bestDist = dist; best = p; }
            }

            if (best == null) return;

            _hailer = best;
            _hailElapsedMs = 0;
            _animPlaying = false;
            _animReq.Begin("taxi_hail");

            _hailBlip = _hailer.AddBlip();
            if (_hailBlip != null && _hailBlip.Exists())
            {
                _hailBlip.Color = BlipColor.Blue; // a person to collect: blue, like the game's own fares
                _hailBlip.Scale = 0.7f;
                _hailBlip.Name = Lang.T("taxi.blip.hail");
            }
            Help.ShowOnce("taxi.hail.notice", Lang.C("taxi.hail.notice")); // the blue blip says it from then on
        }

        private TaxiJob UpdateActiveHail(Ped player, Vehicle car, JobContext ctx, int stepMs)
        {
            if (_hailer == null || !_hailer.Exists() || _hailer.IsDead || _hailer.IsFleeing || _hailer.IsInVehicle())
            {
                ClearHail(playForgetIt: false);
                ScheduleNext(ctx);
                return null;
            }

            _hailElapsedMs += stepMs;

            if (!_animPlaying)
            {
                LoadStatus st = _animReq.Poll();
                if (st == LoadStatus.Ready)
                {
                    // They stop, turn to the car and keep waving (full body) until the car stops or passes, instead of waving while walking off.
                    TaskSeq.FaceThenLoopAnim(_hailer, car, "taxi_hail", "hail_taxi");
                    Speech.Say(_hailer, NpcSpeech.Greet);
                    _animPlaying = true;
                }
            }

            float dist = car.Position.DistanceTo(_hailer.Position);

            // Player drove past or timed out -> decline gracefully (forget_it).
            if (dist > 65f || _hailElapsedMs >= HailTimeoutMs)
            {
                ClearHail(playForgetIt: true);
                ScheduleNext(ctx);
                return null;
            }

            // Player slowed down and stopped near the hailer -> accept street hail!
            if (dist <= 10.0f && car.Speed <= 2.2f)
            {
                Ped accepted = _hailer;
                ClearHailKeepPed();

                Stop dest = PickTaxiDestination(ctx, player.Position);
                if (dest == null)
                {
                    ScheduleNext(ctx);
                    return null;
                }

                // Take over the ambient ped cleanly without clearing its tasks (RESEARCH_FINDINGS A.11).
                ctx.Registry.TrackAmbientPed(accepted, ctx.Registry.PassengersGroup);
                accepted.AlwaysKeepTask = true;
                Function.Call(Hash.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS, accepted, true);

                ScheduleNext(ctx);
                return new TaxiJob(accepted, dest, ctx.Config, ctx.Rng);
            }

            return null;
        }

        private static Stop PickTaxiDestination(JobContext ctx, Vector3 from)
        {
            int hour = GTA.World.CurrentTimeOfDay.Hours;
            bool highRating = RatingRules.HasHighRatingBonus(ctx.RatingFor(DutyJob.Taxi));
            string prefFlag = StopPicker.PreferredTaxiFlag(hour, ctx.Rng);
            Stop dest = !string.IsNullOrEmpty(prefFlag)
                ? ctx.Picker.Pick(ctx.Stops, StopType.TaxiDest, from.X, from.Y, 500f, 4000f, hour, prefFlag, highRating, ctx.Rng, StopFit.Ride)
                : null;
            if (dest == null)
                dest = ctx.Picker.Pick(ctx.Stops, StopType.TaxiDest, from.X, from.Y, 500f, 5000f, hour, null, highRating, ctx.Rng, StopFit.Ride);
            if (dest != null) return dest;
            // Fallback to a recorded home or dynamic road destination so street hails never cancel empty-handed.
            dest = ctx.Picker.Pick(ctx.Stops, StopType.Home, from.X, from.Y, 500f, 5000f, hour, null, highRating, ctx.Rng, StopFit.Ride);
            return dest ?? DutyDispatcher.BuildFallbackTaxiStop(from, ctx.Rng);
        }

        private void ScheduleNext(JobContext ctx)
        {
            _nextHailRemainingMs = ctx.Rng.Next(MinGapMs, MaxGapMs);
            _gapScheduled = true;
            _scanAccumMs = 0;
        }

        private void ClearHailKeepPed()
        {
            if (_hailBlip != null && _hailBlip.Exists()) _hailBlip.Delete();
            _hailBlip = null;
            _animReq.Cancel();
            _hailer = null;
            _animPlaying = false;
        }

        private void ClearHail(bool playForgetIt)
        {
            if (_hailer != null && _hailer.Exists() && !_hailer.IsDead)
            {
                if (playForgetIt && Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, "taxi_hail"))
                {
                    // Full body, so it replaces the waving loop; they go back to their day when it ends.
                    Function.Call(Hash.TASK_PLAY_ANIM, _hailer, "taxi_hail", "forget_it",
                        4.0f, -4.0f, 2000, 0, 0.0f, false, false, false);
                    Speech.Say(_hailer, NpcSpeech.Dismiss);
                }
                else if (_animPlaying)
                {
                    Function.Call(Hash.CLEAR_PED_TASKS, _hailer); // stop waving and walk on
                }
            }
            ClearHailKeepPed();
        }
    }
}
