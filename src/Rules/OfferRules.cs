// Jobs & Gigs: offer pacing and 3-ignore auto-off-duty rules (design 6.5, 10.2). Pure, unit-tested.
using System;

namespace JobsAndGigs.Rules
{
    public sealed class OfferRules
    {
        public const int MaxConsecutiveIgnores = 3;

        private int _consecutiveIgnores;

        public int ConsecutiveIgnores { get { return _consecutiveIgnores; } }

        public void Reset() { _consecutiveIgnores = 0; }

        /// <summary>Records an accepted offer, resetting the consecutive ignore counter.</summary>
        public void OnAccepted() { _consecutiveIgnores = 0; }

        /// <summary>Records an ignored/lapsed offer. Returns true when 3 in a row puts the player off duty.</summary>
        public bool OnIgnored()
        {
            _consecutiveIgnores++;
            if (_consecutiveIgnores >= MaxConsecutiveIgnores)
            {
                _consecutiveIgnores = 0;
                return true;
            }
            return false;
        }

        /// <summary>Picks next offer wait in ms within [minSec, maxSec], stretched x1.3 if rating < 3.0.</summary>
        public static int NextDelayMs(int minSeconds, int maxSeconds, double avgRating, Random rng)
        {
            if (minSeconds < 1) minSeconds = 1;
            if (maxSeconds < minSeconds) maxSeconds = minSeconds;
            int sec = maxSeconds == minSeconds ? minSeconds : rng.Next(minSeconds, maxSeconds + 1);
            double mult = RatingRules.OfferGapMultiplier(avgRating);
            return (int)Math.Round(sec * 1000.0 * mult);
        }
    }
}
