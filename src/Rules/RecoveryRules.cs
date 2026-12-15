// Jobs & Gigs: shared job state machine timeouts and universal recovery table (design 6.1, 7.1, 7.2).
// Pure: no game calls, unit-tested.
using System;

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
        TimeoutAtDropoff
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

        /// <summary>Off route = 5 km farther from the target than the closest the player has been on this leg.
        /// (Measuring from the target itself ended every long haul, e.g. port to Sandy Shores, after 2 minutes.)</summary>
        public static bool IsOffRoute(float distance, float closestSoFar) { return distance >= closestSoFar + OffRouteMeters; }

        /// <summary>ToPickup timeout: at least 4 min, +1 min per km (design 7.1).</summary>
        public static int ToPickupTimeoutMs(double routeKm)
        {
            double km = routeKm > 0 ? routeKm : 0;
            return (int)Math.Round((4.0 + km) * 60000.0);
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
                case RecoveryEvent.VehicleAbandoned3Min: return "job.fail.abandoned";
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
                case RecoveryEvent.TimeoutToPickup:
                    return new RecoveryOutcome { Action = RecoveryAction.CancelNoPay, Rating = RatingImpact.SmallHit };
                case RecoveryEvent.TimeoutAtPickup:
                    return new RecoveryOutcome { Action = RecoveryAction.CancelNoPay, Rating = RatingImpact.None };
                case RecoveryEvent.TimeoutToDropoff:
                    return new RecoveryOutcome { Action = RecoveryAction.EndPartialPay, Rating = RatingImpact.None };
                case RecoveryEvent.TimeoutAtDropoff:
                    return new RecoveryOutcome { Action = RecoveryAction.CompleteAnyway, Rating = RatingImpact.None };
                default:
                    return new RecoveryOutcome { Action = RecoveryAction.Continue, Rating = RatingImpact.None };
            }
        }
    }
}
