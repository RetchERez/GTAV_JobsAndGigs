// Jobs & Gigs: M2 framework test job ("drive to A, then B") from design section 14.
// Lets the owner test offers, accept hold, GPS route, job bars, payout, and every recovery row in game.
using System;
using System.Globalization;
using GTA;
using GTA.Math;
using JobsAndGigs.Core;
using JobsAndGigs.Data;
using JobsAndGigs.Rules;
using JobsAndGigs.UI;

namespace JobsAndGigs.Jobs
{
    public sealed class TestJob : IJob
    {
        private readonly Vector3 _pointA;
        private readonly Vector3 _pointB;
        private readonly string _offerText;
        private Vehicle _veh;
        private double _miles;
        private double _startDistToB;
        private int _fareEstimate;
        private double _elapsedDropoffSec;

        public DutyJob Kind { get { return DutyJob.Delivery; } }
        public string BrandName { get { return Lang.T("brand.mod"); } }
        public string FeedIcon { get { return "CHAR_DEFAULT"; } }
        public bool RequiresVehicle { get { return _veh != null; } }
        public Vehicle JobVehicle { get { return _veh; } }
        public Vector3? ActiveTarget { get { return _currentTarget; } }
        public string OfferSummary { get { return _offerText; } }
        public int FailureStars { get { return 0; } }

        private Vector3? _currentTarget;

        public string StatusLine
        {
            get
            {
                return "Test run | Est: $" + _fareEstimate.ToString("N0", CultureInfo.InvariantCulture)
                     + " | Elapsed: " + ((int)_elapsedDropoffSec) + " s";
            }
        }

        public TestJob(Vector3 pointA, Vector3 pointB)
        {
            _pointA = pointA;
            _pointB = pointB;
            double estMiles = PayRules.RouteMiles(0, pointA.DistanceTo(pointB));
            _offerText = "M2 Test Run: Stop A -> Stop B (~" + estMiles.ToString("0.1", CultureInfo.InvariantCulture) + " mi).";
        }

        public int OnEnterState(JobState state, JobContext ctx)
        {
            Ped ped = Game.Player.Character;
            if (ped != null && ped.Exists() && ped.IsInVehicle()) _veh = ped.CurrentVehicle;

            if (state == JobState.ToPickup)
            {
                _currentTarget = _pointA;
                ctx.Blips.SetStop(_pointA, "Test Stop A", BlipColor.Yellow);
                Subtitles.Show("Drive to Stop A to test the M2 job framework.", 4500);
            }
            else if (state == JobState.AtPickup)
            {
                Help.Show("Arrived at Stop A. Starting leg to Stop B.", 3000, true);
            }
            else if (state == JobState.ToDropoff)
            {
                _currentTarget = _pointB;
                _elapsedDropoffSec = 0;
                ctx.Blips.SetStop(_pointB, "Test Stop B", BlipColor.Yellow);
                _startDistToB = ped != null && ped.Exists() ? ped.Position.DistanceTo(_pointB) : 500.0;
                _miles = ctx.Blips.RouteMiles;
                _fareEstimate = PayRules.Compute(ctx.Config.DeliveryBase, ctx.Config.DeliveryPerMile, _miles, ctx.Config.PayScale, 0, 1.0, false).Fare;
                ctx.Bars.ConfigureProgressAndMoney("TEST", "EST");
                Subtitles.Show("Now drive to Stop B (or test abandoning/destroying vehicle, pause, etc.).", 5000);
            }
            else if (state == JobState.AtDropoff)
            {
                Help.Show("Reached Stop B.", 2500, true);
            }
            return 0;
        }

        public JobState OnTickState(JobState state, JobContext ctx, double dtSeconds)
        {
            Ped ped = Game.Player.Character;
            if (ped == null || !ped.Exists()) return state;
            if (_veh == null && ped.IsInVehicle()) _veh = ped.CurrentVehicle;

            if (state == JobState.ToPickup)
            {
                if (ped.Position.DistanceTo(_pointA) <= 10f) return JobState.AtPickup;
            }
            else if (state == JobState.AtPickup)
            {
                return JobState.ToDropoff;
            }
            else if (state == JobState.ToDropoff)
            {
                _elapsedDropoffSec += dtSeconds;
                if (ctx.Blips.RouteMeasured && ctx.Blips.RouteMiles > 0) _miles = ctx.Blips.RouteMiles;
                double pct = Math.Max(0, 100.0 - _elapsedDropoffSec * 0.5);
                PayRules.Payout est = PayRules.Compute(ctx.Config.DeliveryBase, ctx.Config.DeliveryPerMile, _miles,
                    ctx.Config.PayScale, ctx.Config.DeliveryMaxTip, pct / 100.0, false);
                _fareEstimate = est.Fare;
                ctx.Bars.UpdateProgressAndMoney((float)pct, est.Total);
                if (ped.Position.DistanceTo(_pointB) <= 10f) return JobState.AtDropoff;
            }
            else if (state == JobState.AtDropoff)
            {
                return JobState.Done;
            }
            return state;
        }

        public void OnWantedLevel(JobContext ctx, int wantedLevel)
        {
            Subtitles.Show("Wanted level " + wantedLevel + " gained (M2 recovery: job continues).", 3500);
        }

        public JobResult BuildCompletionResult(JobContext ctx)
        {
            double quality = Math.Max(0.25, 1.0 - (_elapsedDropoffSec / 300.0));
            PayRules.Payout pay = PayRules.Compute(
                ctx.Config.DeliveryBase, ctx.Config.DeliveryPerMile, _miles,
                ctx.Config.PayScale, ctx.Config.DeliveryMaxTip, quality,
                RatingRules.HasHighRatingBonus(ctx.RatingFor(Kind)));
            return new JobResult
            {
                Fare = pay.Fare,
                Tip = pay.Tip,
                Total = pay.Total,
                Stars = RatingRules.QualityToStars(quality),
                Miles = _miles,
                BonusLabel = "M2 Test Complete"
            };
        }

        public int ComputePartialPay(JobContext ctx)
        {
            if (_startDistToB <= 1.0) return 0;
            Ped ped = Game.Player.Character;
            if (ped == null || !ped.Exists()) return 0;
            double remaining = ped.Position.DistanceTo(_pointB);
            double done = Math.Max(0.0, _startDistToB - remaining);
            return PayRules.ComputePartial(_fareEstimate, done, _startDistToB);
        }

        public void Cleanup(JobContext ctx) { }
    }
}
