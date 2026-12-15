// Jobs & Gigs: food delivery temperature and care scoring (design 8.1). Pure, unit-tested.
using System;

namespace JobsAndGigs.Rules
{
    public static class TemperatureRules
    {
        public const int MaxRoughRides = 3;

        /// <summary>Linear heat 1.0 -> 0.0 over coldMinutes real minutes.</summary>
        public static double HeatFraction(double elapsedRealSeconds, int coldMinutes)
        {
            if (coldMinutes <= 0) return 0.0;
            if (elapsedRealSeconds <= 0) return 1.0;
            double totalSeconds = coldMinutes * 60.0;
            double h = 1.0 - (elapsedRealSeconds / totalSeconds);
            return h < 0.0 ? 0.0 : (h > 1.0 ? 1.0 : h);
        }

        public static double CareScore(int roughRides)
        {
            if (roughRides <= 0) return 1.0;
            if (roughRides >= MaxRoughRides) return 0.0;
            double c = 1.0 - 0.33 * roughRides;
            return c < 0.0 ? 0.0 : c;
        }

        public static double Quality(double heatFraction, int roughRides)
        {
            double h = heatFraction < 0.0 ? 0.0 : (heatFraction > 1.0 ? 1.0 : heatFraction);
            double q = 0.6 * h + 0.4 * CareScore(roughRides);
            return Math.Max(0.0, Math.Min(1.0, q));
        }
    }
}
