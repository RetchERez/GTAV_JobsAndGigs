// Jobs & Gigs: stop selection by type, distance band, open hours, restricted zones, and
// no-repeat ring buffer (design 7.5). Pure: no game calls, unit-tested.
using System;
using System.Collections.Generic;
using JobsAndGigs.Data;

namespace JobsAndGigs.Rules
{
    public sealed class StopPicker
    {
        public const int RecentLimit = 10;

        private readonly List<string> _recent = new List<string>();
        private readonly List<Stop> _candidates = new List<Stop>(); // reused to avoid per-call allocations

        public int RecentCount { get { return _recent.Count; } }

        public void Remember(string stopId)
        {
            if (string.IsNullOrEmpty(stopId)) return;
            for (int i = _recent.Count - 1; i >= 0; i--)
                if (_recent[i].Equals(stopId, StringComparison.OrdinalIgnoreCase)) _recent.RemoveAt(i);
            _recent.Add(stopId);
            while (_recent.Count > RecentLimit) _recent.RemoveAt(0);
        }

        public bool IsRecent(string stopId)
        {
            if (string.IsNullOrEmpty(stopId)) return false;
            for (int i = 0; i < _recent.Count; i++)
                if (_recent[i].Equals(stopId, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public void ClearRecent() { _recent.Clear(); }

        /// <summary>Biases rideshare destination flags by time of day (bars/clubs at night, offices/beach by day).</summary>
        public static string PreferredTaxiFlag(int gameHour, Random rng)
        {
            int h = ((gameHour % 24) + 24) % 24;
            int roll = rng != null ? rng.Next(100) : 0;
            if (h >= 21 || h < 4)
            {
                if (roll < 35) return "bar";
                if (roll < 65) return "club";
                if (roll < 80) return "hotel";
                return null;
            }
            if (h >= 8 && h < 18)
            {
                if (roll < 30) return "office";
                if (roll < 55) return "beach";
                if (roll < 75) return "airport";
                return null;
            }
            if (roll < 25) return "hotel";
            if (roll < 45) return "airport";
            return null;
        }

        /// <summary>Rejects coordinates inside Fort Zancudo, Bolingbroke Penitentiary, or LSIA airside tarmac.</summary>
        public static bool IsRestrictedZone(float x, float y)
        {
            // Fort Zancudo military base
            if (x >= -2900f && x <= -1550f && y >= 2750f && y <= 3450f) return true;
            // Bolingbroke Penitentiary
            if (x >= 1530f && x <= 1850f && y >= 2460f && y <= 2740f) return true;
            // LSIA airside runways/tarmac (keeps departures/arrivals terminal frontage outside)
            if (x >= -1900f && x <= -950f && y >= -3500f && y <= -2850f) return true;
            return false;
        }

        /// <summary>Picks a matching stop within [minDist, maxDist] meters, open at hour, not restricted, and not in last 10.
        /// When preferLonger is true (rating >= 4.5), picks the farther of two random candidates to favor +20% longer runs.</summary>
        public Stop Pick(
            StopDb db,
            StopType type,
            float fromX,
            float fromY,
            float minDist,
            float maxDist,
            int gameHour,
            string requiredFlag,
            bool preferLonger,
            Random rng,
            Predicate<Stop> fits = null,
            bool anywhere = false) // true only for jobs that leave town
        {
            if (db == null || rng == null) return null;
            List<Stop> pool = db.OfType(type);
            if (pool.Count == 0) return null;

            CollectCandidates(pool, fromX, fromY, minDist, maxDist, gameHour, requiredFlag, true, fits, anywhere);

            // If every matching stop was in the recent list, relax only the recent constraint (never restricted zones).
            if (_candidates.Count == 0)
                CollectCandidates(pool, fromX, fromY, minDist, maxDist, gameHour, requiredFlag, false, fits, anywhere);

            if (_candidates.Count == 0) return null;

            Stop pick = _candidates[rng.Next(_candidates.Count)];
            if (preferLonger && _candidates.Count > 1)
            {
                Stop second = _candidates[rng.Next(_candidates.Count)];
                if (second.Distance2D(fromX, fromY) > pick.Distance2D(fromX, fromY))
                    pick = second;
            }
            return pick;
        }

        private void CollectCandidates(
            List<Stop> pool,
            float fromX,
            float fromY,
            float minDist,
            float maxDist,
            int gameHour,
            string requiredFlag,
            bool skipRecent,
            Predicate<Stop> fits,
            bool anywhere)
        {
            _candidates.Clear();
            for (int i = 0; i < pool.Count; i++)
            {
                Stop s = pool[i];
                if (IsRestrictedZone(s.X, s.Y)) continue;
                if (s.Avoid || !anywhere && !Metro.Suits(fromX, fromY, s)) continue;
                if (!s.IsOpenAt(gameHour)) continue;
                if (!string.IsNullOrEmpty(requiredFlag) && !s.HasFlag(requiredFlag)) continue;
                if (skipRecent && IsRecent(s.Id)) continue;
                if (fits != null && !fits(s)) continue;
                float d = s.Distance2D(fromX, fromY);
                if (d < minDist || d > maxDist) continue;
                _candidates.Add(s);
            }
        }
    }
}
