// Jobs & Gigs: trucking cargo condition and jackknife angle math (design 8.3). Pure, unit-tested.
using System;

namespace JobsAndGigs.Rules
{
    public enum CargoWeight
    {
        Light,   // Container (docktrailer, 2,000 kg)
        Medium,  // Flatbed / Boxed goods (trflat / trailers1-3, 3,500 kg)
        Heavy    // Fuel tanker / Logs (tanker / trailerlogs, 5,000 kg)
    }

    public static class CargoRules
    {
        public const double JackknifePenalty = 25.0;
        public const double TankerLeakPer10s = 1.0;
        public const float DefaultJackknifeAngleDeg = 75f;
        public const float JackknifeClearDeg = 45f; // straightened up again: the next swing-out counts as a new one
        public const float MinJackknifeSpeedMps = 5.0f;

        /// <summary>Applies a trailer health drop (0-1000 scale) to cargo condition (0-100%).</summary>
        public static double ApplyDamageJump(double condition, double damageJump, CargoWeight weight)
        {
            if (damageJump <= 0 || double.IsNaN(damageJump)) return Clamp(condition);
            double scale = weight == CargoWeight.Heavy ? 0.15 : (weight == CargoWeight.Medium ? 0.10 : 0.07);
            return Clamp(condition - damageJump * scale);
        }

        public static double ApplyJackknifeOrRollover(double condition)
        {
            return Clamp(condition - JackknifePenalty);
        }

        public static double ApplyTankerLeak(double condition, double elapsedSeconds)
        {
            if (elapsedSeconds <= 0) return Clamp(condition);
            return Clamp(condition - (elapsedSeconds / 10.0) * TankerLeakPer10s);
        }

        public static double Quality(double condition, bool underEstimate)
        {
            double q = Clamp(condition) / 100.0 + (underEstimate ? 0.1 : 0.0);
            return q > 1.0 ? 1.0 : (q < 0.0 ? 0.0 : q);
        }

        /// <summary>Smallest unsigned angle in degrees [0, 180] between two headings.</summary>
        public static float HeadingDiffDeg(float headingA, float headingB)
        {
            float d = (headingA - headingB) % 360f;
            if (d < -180f) d += 360f;
            if (d > 180f) d -= 360f;
            return Math.Abs(d);
        }

        /// <summary>Graded lateness, the way San Andreas trucking does it: late, very late, last chance. 0 = on time.
        /// The first quarter over the estimate is free, because the estimate can't see traffic.</summary>
        public static int LateLevel(double elapsedSeconds, double expectedSeconds)
        {
            if (expectedSeconds <= 0 || double.IsNaN(elapsedSeconds)) return 0;
            double r = elapsedSeconds / expectedSeconds;
            return r <= 1.25 ? 0 : r <= 1.75 ? 1 : r <= 2.5 ? 2 : 3;
        }

        /// <summary>Share of the pay kept at each lateness level. Lateness costs pay, never the job.</summary>
        public static double LatePay(int level)
        {
            switch (level)
            {
                case 0: return 1.0;
                case 1: return 0.85;
                case 2: return 0.7;
                default: return 0.55;
            }
        }

        private static double Clamp(double v)
        {
            if (double.IsNaN(v) || v < 0.0) return 0.0;
            if (v > 100.0) return 100.0;
            return v;
        }
    }
}
