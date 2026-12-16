// Jobs & Gigs: shared interface implemented by every job (Delivery, Taxi, Trucking, M2 TestJob).
using GTA;
using GTA.Math;
using JobsAndGigs.Data;
using JobsAndGigs.Rules;

namespace JobsAndGigs.Jobs
{
    public struct JobResult
    {
        public int Fare;
        public int Tip;
        public int Total;
        public int Stars;           // 0 = no rating change, 1-5 = record star rating
        public double Miles;
        public string Summary;      // feed message shown at job end
        public string BonusLabel;   // optional Rockstar-style bonus tags ("Still Hot, Punctual")
        public bool NotCompleted;   // money was paid but the job does not count as completed (cash stolen)
    }

    /// <summary>For jobs that handle a state running out of time themselves. Return Idle to use the normal recovery table.</summary>
    public interface IOwnTimeouts
    {
        JobState OnTimeout(JobState state, JobContext ctx);
    }

    /// <summary>Optional details a job can give JobRunner.</summary>
    public interface IJobDetails
    {
        /// <summary>Text key for why the job failed, or null for the general message.</summary>
        string FailKey { get; }

        /// <summary>False once the player stopped doing the job, e.g. ran off with the cash.</summary>
        bool OnTheClock { get; }
    }

    /// <summary>For jobs whose state time limit is only a safety net (no stuck jobs), not a deadline the player races:
    /// JobRunner shows no "hurry up" warning for those states.</summary>
    public interface ISafetyTimeout
    {
        /// <summary>True when the time limit of this state is a safety net only.</summary>
        bool IsSafetyNet(JobState state);
    }

    /// <summary>For jobs with a real countdown the player should see. JobRunner asks every tick while the job is active and
    /// shows it as the TIME row of the job bars (red under 60 s, Rockstar's beeps); false hides the row.</summary>
    public interface ICountdown
    {
        /// <summary>True with the time left and the row's label (a cached string, not built per tick) while a countdown runs.</summary>
        bool CountdownMs(out int msLeft, out string label);
    }

    public interface IJob
    {
        DutyJob Kind { get; }
        string BrandName { get; }
        string FeedIcon { get; }

        /// <summary>True if the job expects the player to stay with a specific job vehicle (enables abandon/destroy checks).</summary>
        bool RequiresVehicle { get; }

        /// <summary>The tracked job vehicle (may be null while on foot or before pickup).</summary>
        Vehicle JobVehicle { get; }

        /// <summary>Current target position for off-route checks, or null if none.</summary>
        Vector3? ActiveTarget { get; }

        /// <summary>Offer feed text shown when state enters Offered (null if job starts directly in ToPickup, e.g. Trucking).</summary>
        string OfferSummary { get; }

        /// <summary>Short one-line status shown on request when JobBars is turned off (design 6.6).</summary>
        string StatusLine { get; }

        /// <summary>Called when transitioning into a state. Return custom timeoutMs or 0 for JobRunner's default.</summary>
        int OnEnterState(JobState state, JobContext ctx);

        /// <summary>Called every tick while gate is open. Return the next JobState to transition, or current state to stay.</summary>
        JobState OnTickState(JobState state, JobContext ctx, double dtSeconds);

        /// <summary>Called when the player gains a wanted level during the job.</summary>
        void OnWantedLevel(JobContext ctx, int wantedLevel);

        /// <summary>Optional star rating (1-5) applied on failure (0 = no rating change).</summary>
        int FailureStars { get; }
        /// <summary>Computes final payout/rating when finishing cleanly (Done).</summary>
        JobResult BuildCompletionResult(JobContext ctx);

        /// <summary>Computes partial pay (fare scaled by distance progress, no tip) when interrupted/abandoned.</summary>
        int ComputePartialPay(JobContext ctx);

        /// <summary>Cleans up any job-owned entities, props, or blips.</summary>
        void Cleanup(JobContext ctx);
    }
}
