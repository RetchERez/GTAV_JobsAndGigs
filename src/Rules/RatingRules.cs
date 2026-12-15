// Jobs & Gigs: star rating mapping and rolling effects (design 7.4, 10.2). Pure, unit-tested.
using System.Collections.Generic;
using JobsAndGigs.Data;

namespace JobsAndGigs.Rules
{
    public static class RatingRules
    {
        public const double StarterRating = JobStats.DefaultRating; // 4.0
        public const double HighRatingThreshold = 4.5;
        public const double LowRatingThreshold = 3.0;
        public const double LowRatingGapMultiplier = 1.3;

        public static int QualityToStars(double quality)
        {
            if (quality >= 0.90) return 5;
            if (quality >= 0.75) return 4;
            if (quality >= 0.50) return 3;
            if (quality >= 0.25) return 2;
            return 1;
        }

        public static double RollingAverage(IList<int> history)
        {
            if (history == null || history.Count == 0) return StarterRating;
            int start = history.Count > JobStats.MaxRatingHistory ? history.Count - JobStats.MaxRatingHistory : 0;
            int sum = 0;
            int count = 0;
            for (int i = start; i < history.Count; i++)
            {
                sum += history[i];
                count++;
            }
            return count > 0 ? (double)sum / count : StarterRating;
        }

        public static bool HasHighRatingBonus(double avgRating) { return avgRating >= HighRatingThreshold; }

        public static double OfferGapMultiplier(double avgRating) { return avgRating < LowRatingThreshold ? LowRatingGapMultiplier : 1.0; }
    }
}
