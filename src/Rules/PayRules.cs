// Jobs & Gigs: pure payout calculations (design 7.3, 10.1, 10.2). Unit-tested.
using System;

namespace JobsAndGigs.Rules
{
    public static class PayRules
    {
        public const double MetersToMiles = 0.0006213712;
        public const double StraightLineFactor = 1.3;
        public const double MinPayScale = 0.25;
        public const double MaxPayScale = 4.0;
        public const int MaxSingleRunPay = 5000;
        public const int StreakThreshold = 3;

        /// <summary>True during late-night hours (22:00-04:00) for the Night Rush tip bonus.</summary>
        public static bool IsNightRush(int gameHour)
        {
            int h = ((gameHour % 24) + 24) % 24;
            return h >= 22 || h < 4;
        }

        /// <summary>Extra tip multiplier from high rating (+10%), hot streak (+10%), and rain/night surge (+15%).</summary>
        public static double TipBonusMultiplier(bool highRatingBonus, int cleanStreak, bool rainOrNightSurge)
        {
            double mult = 1.0;
            if (highRatingBonus) mult += 0.10;
            if (cleanStreak >= StreakThreshold) mult += 0.10;
            if (rainOrNightSurge) mult += 0.15;
            return mult;
        }

        public struct Payout
        {
            public int Fare;
            public int Tip;
            public int Total;
        }

        /// <summary>Converts GPS route meters to miles; falls back to straight-line * 1.3 when route wasn't found.</summary>
        public static double RouteMiles(double gpsRouteMeters, double straightLineMeters)
        {
            double meters = gpsRouteMeters > 0 ? gpsRouteMeters : Math.Max(0, straightLineMeters) * StraightLineFactor;
            return meters * MetersToMiles;
        }

        public static double ClampScale(double payScale)
        {
            if (double.IsNaN(payScale) || double.IsInfinity(payScale)) return 1.0;
            if (payScale < MinPayScale) return MinPayScale;
            if (payScale > MaxPayScale) return MaxPayScale;
            return payScale;
        }

        public static Payout Compute(int basePay, int perMile, double miles, double payScale, int maxTipPercent, double quality, bool highRatingBonus, int cleanStreak = 0, bool rainOrNightSurge = false)
        {
            if (basePay < 0) basePay = 0;
            if (perMile < 0) perMile = 0;
            if (miles < 0 || double.IsNaN(miles) || double.IsInfinity(miles)) miles = 0;
            if (quality < 0 || double.IsNaN(quality)) quality = 0;
            if (quality > 1.0) quality = 1.0;
            if (maxTipPercent < 0) maxTipPercent = 0;
            if (maxTipPercent > 100) maxTipPercent = 100;

            double scale = ClampScale(payScale);
            double rawFare = (basePay + perMile * miles) * scale;
            double bonusMult = TipBonusMultiplier(highRatingBonus, cleanStreak, rainOrNightSurge);
            double rawTip = rawFare * (maxTipPercent / 100.0) * quality * bonusMult;

            int fare = (int)Math.Round(rawFare, MidpointRounding.AwayFromZero);
            int total = (int)Math.Round(rawFare + rawTip, MidpointRounding.AwayFromZero);
            if (total > MaxSingleRunPay) total = MaxSingleRunPay;
            if (fare > total) fare = total;
            int tip = Math.Max(0, total - fare);

            return new Payout { Fare = fare, Tip = tip, Total = total };
        }

        /// <summary>Partial pay for interrupted/abandoned runs: fare scaled by progress, no tip.</summary>
        public static int ComputePartial(int fare, double distanceDone, double routeDistance)
        {
            if (fare <= 0 || routeDistance <= 0 || distanceDone <= 0) return 0;
            double frac = distanceDone / routeDistance;
            if (frac < 0) frac = 0;
            if (frac > 1.0) frac = 1.0;
            int amt = (int)Math.Round(fare * frac, MidpointRounding.AwayFromZero);
            return Math.Min(amt, MaxSingleRunPay);
        }

        /// <summary>Safe cash addition clamped to [0, int.MaxValue] (design 6.3).</summary>
        public static int AddCashClamped(int currentCash, int delta)
        {
            long sum = (long)currentCash + delta;
            if (sum < 0) return 0;
            if (sum > int.MaxValue) return int.MaxValue;
            return (int)sum;
        }
    }
}
