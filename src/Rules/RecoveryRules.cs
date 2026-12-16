// Jobs & Gigs: shared job state machine timeouts and universal recovery table (design 6.1, 7.1, 7.2).
// Pure: no game calls, unit-tested.
using System;
using JobsAndGigs.Data;

namespace JobsAndGigs.Rules
{
    public enum JobState
    {
        Idle,
        Offered,
        ToPickup,
        AtPickup,
        ToDropoff,
        AtDropoff,
        Done,
        Failed,
        Interrupted
    }

    public enum RecoveryEvent
    {
        VehicleAbandoned2Min,
        VehicleAbandoned3Min,
        VehicleDestroyed,
        WantedLevel,
        OffRoute2Min,
        SpawnedPedLost,
        ShortPause,          // cutscene, fade, no-control under 30 s
        MissionOrSideJob,
        CharacterSwitch,
        Death,
        Arrest,
        CrewAttacked,        // the player attacked a Fronts & Rivals crew while working
        Online,
        ExceptionFailure,
        TimeoutOffered,
        TimeoutToPickup,
        TimeoutAtPickup,
        TimeoutToDropoff,
        TimeoutAtDropoff,
        VehicleLeftBehind,   // the player went more than 250 m from the work vehicle during a call
        WantedTooLong,       // still wanted 3 minutes into a call
        WantedBeforePickup   // wanted before a passenger was picked up: the customer cancels
    }

    public enum RecoveryAction
    {
        Continue,
        Warn,
        FreezeTimers,
        LapseOffer,
        CompleteAnyway,
        EndPartialPay,
        CancelNoPay,
        FailNoPay,
        InterruptPartialPay,
        ShutdownOnline
    }

    public enum RatingImpact
    {
        None,
        SmallHit,
        ByJobRules
    }

    public struct RecoveryOutcome
    {
        public RecoveryAction Action;
        public RatingImpact Rating;
        public bool ClearDuty;
    }

    public static class RecoveryRules
    {
        public const int AbandonedWarnMs = 120000;   // 2 min
        public const int AbandonedEndMs = 180000;    // 3 min
        public const float OffRouteMeters = 5000f;   // 5 km
        public const int OffRouteEndMs = 120000;     // 2 min
        public const int ShortPauseMaxMs = 30000;    // 30 s
        public const int AtStopTimeoutMs = 60000;    // 60 s

        // Rockstar's way with a vehicle left behind during a call: no countdown, a blue blip and "Get back in the vehicle",
        // and the call fails only once the player is far from it (200-300 m in the game's own scripts). Leaving it for job
        // reasons (a chase, a robbery, a look around) is fair, so the distance only counts after two minutes away.
        public const float LeftBehindMeters = 250f;
        public const int LeftBehindGraceMs = 120000;  // 2 min out of the vehicle before the distance can end the call
        public const int OutOfVehicleSettleMs = 1500; // getting out and straight back in (or the door animation) isn't leaving

        // Wanted during a call: the destination is hidden until the police are lost, and the call is called off after 3 minutes.
        public const int WantedEndMs = 180000;

        /// <summary>Jobs where the police are part of the work: a wanted level doesn't hold them.</summary>
        public static bool WantedIsPartOfJob(DutyJob kind) { return kind == DutyJob.Vigilante || kind == DutyJob.CashTransit; }

        /// <summary>Rockstar's taxi cancels a fare still waiting to be picked up when the player is wanted.</summary>
        public static bool WantedCancels(DutyJob kind, JobState state)
        {
            return (kind == DutyJob.Taxi || kind == DutyJob.Chauffeur) && state == JobState.ToPickup;
        }

        /// <summary>Does a wanted level hold this call (hide the destination, "Lose the cops.", stop the clock)?</summary>
        public static bool WantedHolds(DutyJob kind, JobState state)
        {
            if (WantedIsPartOfJob(kind)) return false;
            return state == JobState.ToPickup || state == JobState.AtPickup || state == JobState.ToDropoff || state == JobState.AtDropoff;
        }

        /// <summary>Out-of-vehicle handling applies only between stops: walking around at a stop is part of the work.</summary>
        public static bool DrivingState(JobState state) { return state == JobState.ToPickup || state == JobState.ToDropoff; }

        /// <summary>Jobs whose stops take turns between ToDropoff and AtDropoff/AtPickup while the player stays on the move
        /// (paper route houses, air cargo drops): every stop there is a leg, not a place to walk around.</summary>
        public static bool AlternatingLegs(DutyJob kind) { return kind == DutyJob.PaperRoute || kind == DutyJob.AirCargo; }

        /// <summary>Is this state a leg on the move, for the out-of-vehicle and off-route checks?</summary>
        public static bool TravelState(DutyJob kind, JobState state)
        {
            if (DrivingState(state)) return true;
            return AlternatingLegs(kind) && (state == JobState.AtPickup || state == JobState.AtDropoff);
        }

        /// <summary>Has the player left the work vehicle behind for good? Far from it, and out of it for two minutes.</summary>
        public static bool LeftBehind(float metersFromVehicle, int awayMs) { return metersFromVehicle > LeftBehindMeters && awayMs >= LeftBehindGraceMs; }

        /// <summary>Off route = 5 km farther from the target than the closest the player has been on this leg.
        /// (Measuring from the target itself ended every long haul, e.g. port to Sandy Shores, after 2 minutes.)</summary>
        public static bool IsOffRoute(float distance, float closestSoFar) { return distance >= closestSoFar + OffRouteMeters; }

        /// <summary>ToPickup timeout: at least 5 min, +1.5 min per km of route, which allows for traffic and heavy vehicles.</summary>
        public static int ToPickupTimeoutMs(double routeKm)
        {
            double km = routeKm > 0 ? routeKm : 0;
            return (int)Math.Round((5.0 + 1.5 * km) * 60000.0);
        }

        /// <summary>ToDropoff timeout: ToPickup x 1.5 (design 7.1).</summary>
        public static int ToDropoffTimeoutMs(double routeKm)
        {
            return (int)Math.Round(ToPickupTimeoutMs(routeKm) * 1.5);
        }

        /// <summary>Why the job failed, as a text key.</summary>
        public static string FailKey(RecoveryEvent ev)
        {
            switch (ev)
            {
                case RecoveryEvent.Death: return "job.fail.died";
                case RecoveryEvent.Arrest: return "job.fail.arrested";
                case RecoveryEvent.VehicleDestroyed: return "job.fail.vehicle";
                case RecoveryEvent.VehicleAbandoned3Min:
                case RecoveryEvent.VehicleLeftBehind: return "job.fail.abandoned";
                case RecoveryEvent.CrewAttacked: return "job.fail.crew";
                default: return "job.ended.failed";
            }
        }

        /// <summary>Maps every recovery and timeout event (design 6.1, 7.1, 7.2) to its deterministic outcome.</summary>
        public static RecoveryOutcome Evaluate(RecoveryEvent ev, JobState state)
        {
            switch (ev)
            {
                case RecoveryEvent.VehicleAbandoned2Min:
                    return new RecoveryOutcome { Action = RecoveryAction.Warn, Rating = RatingImpact.None };
                case RecoveryEvent.VehicleAbandoned3Min:
                case RecoveryEvent.VehicleLeftBehind:
                case RecoveryEvent.VehicleDestroyed:
                case RecoveryEvent.Arrest:
                case RecoveryEvent.CrewAttacked:
                    return new RecoveryOutcome { Action = RecoveryAction.FailNoPay, Rating = RatingImpact.SmallHit };
                case RecoveryEvent.WantedLevel:
                    return new RecoveryOutcome { Action = RecoveryAction.Continue, Rating = RatingImpact.ByJobRules };
                case RecoveryEvent.OffRoute2Min:
                    return new RecoveryOutcome { Action = RecoveryAction.EndPartialPay, Rating = RatingImpact.None };
                case RecoveryEvent.SpawnedPedLost:
                    return new RecoveryOutcome { Action = RecoveryAction.FailNoPay, Rating = RatingImpact.ByJobRules };
                case RecoveryEvent.ShortPause:
                    return new RecoveryOutcome { Action = RecoveryAction.FreezeTimers, Rating = RatingImpact.None };
                case RecoveryEvent.MissionOrSideJob:
                    return new RecoveryOutcome { Action = RecoveryAction.InterruptPartialPay, Rating = RatingImpact.None };
                case RecoveryEvent.CharacterSwitch:
                    return new RecoveryOutcome { Action = RecoveryAction.InterruptPartialPay, Rating = RatingImpact.None, ClearDuty = true };
                case RecoveryEvent.Death:
                    return new RecoveryOutcome { Action = RecoveryAction.FailNoPay, Rating = RatingImpact.None };
                case RecoveryEvent.Online:
                    return new RecoveryOutcome { Action = RecoveryAction.ShutdownOnline, Rating = RatingImpact.None, ClearDuty = true };
                case RecoveryEvent.ExceptionFailure:
                    return new RecoveryOutcome { Action = RecoveryAction.InterruptPartialPay, Rating = RatingImpact.None };
                case RecoveryEvent.TimeoutOffered:
                    return new RecoveryOutcome { Action = RecoveryAction.LapseOffer, Rating = RatingImpact.None };
                case RecoveryEvent.TimeoutToPickup: // too slow to reach a call: it goes to someone else, no rating hit
                    return new RecoveryOutcome { Action = RecoveryAction.CancelNoPay, Rating = RatingImpact.None };
                case RecoveryEvent.TimeoutAtPickup:
                    return new RecoveryOutcome { Action = RecoveryAction.CancelNoPay, Rating = RatingImpact.None };
                case RecoveryEvent.TimeoutToDropoff:
                    return new RecoveryOutcome { Action = RecoveryAction.EndPartialPay, Rating = RatingImpact.None };
                case RecoveryEvent.TimeoutAtDropoff: // the last step was never done: pay for the way there, not the whole job
                    return new RecoveryOutcome { Action = RecoveryAction.InterruptPartialPay, Rating = RatingImpact.None };
                case RecoveryEvent.WantedTooLong: // couldn't shake the police: paid for what was done, no rating hit
                    return new RecoveryOutcome { Action = RecoveryAction.InterruptPartialPay, Rating = RatingImpact.None };
                case RecoveryEvent.WantedBeforePickup: // the customer cancels; nothing was done yet, so no pay and no rating hit
                    return new RecoveryOutcome { Action = RecoveryAction.CancelNoPay, Rating = RatingImpact.None };
                default:
                    return new RecoveryOutcome { Action = RecoveryAction.Continue, Rating = RatingImpact.None };
            }
        }

        /// <summary>The one-line reason for an ending that isn't a plain failure, as a text key; null = the job's own text.
        /// "{pay}" versions are used when something was paid.</summary>
        public static string EndKey(RecoveryEvent ev, bool paid)
        {
            switch (ev)
            {
                case RecoveryEvent.WantedTooLong: return paid ? "job.ended.wantedPay" : "job.ended.wanted";
                case RecoveryEvent.WantedBeforePickup: return "job.fail.wantedPickup";
                case RecoveryEvent.TimeoutToPickup: return "job.fail.tooSlow";
                default: return null;
            }
        }
    }
}
