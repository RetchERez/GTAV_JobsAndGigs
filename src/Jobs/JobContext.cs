// Jobs & Gigs: shared services passed into jobs and JobRunner.
using System;
using JobsAndGigs.Core;
using JobsAndGigs.Data;
using JobsAndGigs.Rules;
using JobsAndGigs.UI;
using JobsAndGigs.World;

namespace JobsAndGigs.Jobs
{
    public sealed class JobContext
    {
        public Config Config;
        public Func<CharacterSave> GetSave;
        public Func<Rng> GetRng;
        public Registry Registry;
        public StopDb Stops;
        public StopPicker Picker;
        public Blips Blips;
        public Notifier Notifier;
        public JobBars Bars;

        public Func<bool> AutoAcceptEnabled;
        public Func<bool> StreetHailsEnabled;
        public Func<bool> JobBarsEnabled;
        public Func<int> GetCleanStreak;

        /// <summary>The call is on hold until the police are lost (JobRunner's clock is stopped); jobs pause their own lateness clocks too.
        /// Kept current by JobRunner every tick.</summary>
        public bool HeldByWanted { get; internal set; }

        /// <summary>The player is out of the work vehicle on a leg and is being asked to get back in. Kept current by JobRunner every tick.</summary>
        public bool AwayFromVehicle { get; internal set; }

        public static bool IsRainingNow()
        {
            GTA.Weather w = GTA.World.Weather;
            return w == GTA.Weather.Raining || w == GTA.Weather.ThunderStorm || w == GTA.Weather.Clearing;
        }

        public static bool IsNightRushNow()
        {
            return Rules.PayRules.IsNightRush(GTA.World.CurrentTimeOfDay.Hours);
        }

        /// <summary>The clean-run streak this job would reach if it ends well; the tip on the bar counts it, like the final tip.</summary>
        public int StreakWithThisJob { get { return GetCleanStreak != null ? GetCleanStreak() + 1 : 0; } }

        /// <summary>Pays the active protagonist safely through Game.Player.Money (clamped, protagonist-only).</summary>
        public Action<int> PayPlayer;

        /// <summary>Records stats for a completed/failed/interrupted job and saves.</summary>
        public Action<DutyJob, JobState, JobResult> RecordJobEnd;

        /// <summary>Called when 3 consecutive offers are ignored (puts duty off with no penalty).</summary>
        public Action<string> PutOffDuty;

        /// <summary>Ends duty with the normal shift summary (left the work vehicle, or not hired any more).</summary>
        public Action EndDuty;

        public CharacterSave Save { get { return GetSave != null ? GetSave() : null; } }
        public Rng Rng { get { return GetRng != null ? GetRng() : null; } }

        public double RatingFor(DutyJob job)
        {
            CharacterSave s = Save;
            JobStats st = s != null ? s.ForJob(job) : null;
            return st != null ? st.AverageRating() : RatingRules.StarterRating;
        }
    }
}
