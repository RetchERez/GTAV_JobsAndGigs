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

        private static double Clamp(double v)
        {
            if (double.IsNaN(v) || v < 0.0) return 0.0;
            if (v > 100.0) return 100.0;
            return v;
        }
    }
}
