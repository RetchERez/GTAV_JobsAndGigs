// Jobs & Gigs: tells Fronts & Rivals when the player is at work, so its crews leave them alone, and hears back when the
// player attacks one anyway. Plain named values in the shared script domain, so neither mod needs the other. Pure, unit-tested.
using System;

namespace JobsAndGigs.Rules
{
    public static class WorkSignal
    {
        private const string Working = "GTAV.Working", Me = "JobsAndGigs";
        private const string Peace = "FrontsAndRivals.WorkPeace", Attacked = "FrontsAndRivals.CrewAttacked";

        /// <summary>How long crews still leave the player alone after a job, so there is time to walk off.</summary>
        public const int GraceMs = 60000;

        private static bool _on;
        private static int _lastWorkAt;

        /// <summary>True while a version of Fronts & Rivals that keeps the peace is running.</summary>
        public static bool CrewsKeepPeace { get { return AppDomain.CurrentDomain.GetData(Peace) as string == "1"; } }

        /// <summary>Call every tick, with the game time.</summary>
        public static void Update(bool atWork, int now)
        {
            if (atWork)
            {
                _lastWorkAt = now;
                if (!_on) AppDomain.CurrentDomain.SetData(Working, Me);
                _on = true;
            }
            else if (_on && now - _lastWorkAt > GraceMs) End();
        }

        /// <summary>No grace: the script stopped, or the player started a fight.</summary>
        public static void End()
        {
            if (!_on) return;
            _on = false;
            if (AppDomain.CurrentDomain.GetData(Working) as string == Me) AppDomain.CurrentDomain.SetData(Working, null);
        }

        /// <summary>Has the player attacked a peaceful crew since this game time?</summary>
        public static bool AttackedCrewSince(int since)
        {
            object at = AppDomain.CurrentDomain.GetData(Attacked);
            return at is int && (int)at > since;
        }
    }
}
