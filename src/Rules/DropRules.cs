// Jobs & Gigs: where a thrown newspaper or a crate on a parachute comes down. The mod moves both itself along these paths,
// so what you see is exactly what counts, even far behind a plane where the game stops its physics. Pure, unit-tested.
using System;

namespace JobsAndGigs.Rules
{
    public static class DropRules
    {
        public const double Gravity = 9.8;

        // Crates: a short free fall, then the parachute holds them at a steady speed while the air slows them down.
        public const double ChuteOpens = 1.5, ChuteSpeed = 15, DriftSeconds = 1.2;
        public const double CrateOnTarget = 90, CratePerfect = 35; // metres from the marker
        public const double MinDropHeight = 25, MaxDropHeight = 160;

        // Papers
        public const double PaperReach = 4.5;  // metres from the door that still count as the porch
        public const double PaperSpeed = 16, PaperRange = 32;

        private static double FreeFall { get { return 0.5 * Gravity * ChuteOpens * ChuteOpens; } }

        /// <summary>Metres fallen after t seconds.</summary>
        public static double Fallen(double t)
        {
            if (t <= 0) return 0;
            return t <= ChuteOpens ? 0.5 * Gravity * t * t : FreeFall + ChuteSpeed * (t - ChuteOpens);
        }

        public static double FallSeconds(double height)
        {
            if (height <= 0) return 0;
            return height <= FreeFall ? Math.Sqrt(2 * height / Gravity) : ChuteOpens + (height - FreeFall) / ChuteSpeed;
        }

        /// <summary>How far the crate is carried along after t seconds, in seconds of the plane's own speed.</summary>
        public static double Drift(double t) { return t <= 0 ? 0 : DriftSeconds * (1 - Math.Exp(-t / DriftSeconds)); }

        /// <summary>How far from the marker the crate lands. dx, dy = marker minus plane, vx, vy = the plane's speed.</summary>
        public static double CrateMiss(double dx, double dy, double vx, double vy, double height)
        {
            double t = Drift(FallSeconds(height));
            double mx = dx - vx * t, my = dy - vy * t;
            return Math.Sqrt(mx * mx + my * my);
        }

        /// <summary>100 for a crate on the marker, 50 at the edge of the drop zone, 0 outside it.</summary>
        public static double CrateScore(double miss)
        {
            if (double.IsNaN(miss) || miss > CrateOnTarget) return 0;
            if (miss <= CratePerfect) return 100;
            return 100 - 50 * (miss - CratePerfect) / (CrateOnTarget - CratePerfect);
        }

        /// <summary>How long a paper flies to a point that far away. Beyond the arm's range it simply falls short.</summary>
        public static double PaperSeconds(double distance) { return Math.Max(0.3, Math.Min(PaperRange, distance) / PaperSpeed); }

        /// <summary>The share of the way to the aimed point a throw covers: 1 within range, less beyond it.</summary>
        public static double PaperShare(double distance) { return distance <= PaperRange ? 1.0 : PaperRange / distance; }

        /// <summary>Upward speed that reaches a point dz higher (or lower) after t seconds.</summary>
        public static double PaperRise(double dz, double t) { return dz / t + 0.5 * Gravity * t; }
    }
}
