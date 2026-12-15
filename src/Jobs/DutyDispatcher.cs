// Jobs & Gigs: live on-duty offer dispatcher (Delivery & Taxi), StreetHailWatch host,
// and optional +$100 Port depot truck return bonus watcher (design 6.5, 8.1, 8.2, 8.3).
using System;
using GTA;
using GTA.Math;
using GTA.Native;
using JobsAndGigs.Core;
using JobsAndGigs.Data;
using JobsAndGigs.Rules;
using JobsAndGigs.UI;
using JobsAndGigs.World;

namespace JobsAndGigs.Jobs
{
    public sealed class DutyDispatcher
    {
        private const int DepotReturnBonus = 100;
        private const float DepotReturnRadius = 65.0f;

        private readonly JobContext _ctx;
        private readonly JobRunner _runner;
        private readonly StreetHailWatch _hails = new StreetHailWatch();

        private DutyJob _lastDuty = DutyJob.None;
        private int _nextOfferRemainingMs;
        private bool _offerScheduled;
        private int _lastTickRealMs;
        private bool _hasLastTick;
        private Vehicle _depotReturnTruck;
        private Vector3 _depotReturnPos;
        private int _returnCheckAt;

        // Vehicle jobs: calls only come while driving the job's vehicle; 60 s out of it ends the shift.
        private const int LeftVehicleMs = 60000;
        private int _outOfVehicleMs;
        private bool _firstCall = true;
        private int _noWorkNearby;

        public DutyDispatcher(JobContext ctx, JobRunner runner)
        {
            _ctx = ctx;
            _runner = runner;
        }

        public void OnDutyChanged(DutyJob duty)
        {
            _lastDuty = duty;
            _firstCall = true;
            _noWorkNearby = 0;
            _outOfVehicleMs = 0;
            _nextOfferRemainingMs = 0;
            _offerScheduled = false;
            _hasLastTick = false;
            _hails.Reset();
            _runner.OfferTracker.Reset();
        }

        public void WatchDepotTruckReturn(Vehicle truck, Vector3 depotPos)
        {
            _depotReturnTruck = truck;
            _depotReturnPos = depotPos;
        }

        public void Reset()
        {
            _nextOfferRemainingMs = 0;
            _offerScheduled = false;
            _hasLastTick = false;
            _hails.Reset();
            _depotReturnTruck = null;
        }

        /// <summary>Called on tick while gate is open.</summary>
        public void Update(DutyJob duty, bool cabPaused)
        {
            CheckDepotReturnBonus();

            if (duty != _lastDuty) OnDutyChanged(duty);
            if (duty == DutyJob.None || _runner.IsActive)
            {
                _hasLastTick = false;
                if (_hails.HasActiveHail) _hails.Reset();
                return;
            }
            if (duty == DutyJob.Taxi && cabPaused)
            {
                _hasLastTick = false;
                if (_hails.HasActiveHail) _hails.Reset();
                return;
            }

            int now = Game.GameTime;
            int stepMs = _hasLastTick ? now - _lastTickRealMs : 0;
            if (stepMs < 0) stepMs = 0;
            if (stepMs > Scheduler.MaxStepMs) stepMs = Scheduler.MaxStepMs;
            _lastTickRealMs = now;
            _hasLastTick = true;

            Vehicle workVeh = null;
            if (JobTable.IsWork(duty) && !ReadyForCalls(duty, stepMs, out workVeh)) return;

            // Street hails while on Taxi duty.
            if (duty == DutyJob.Taxi && _ctx.StreetHailsEnabled != null && _ctx.StreetHailsEnabled())
            {
                TaxiJob hailJob = _hails.Update(_ctx, stepMs);
                if (hailJob != null)
                {
                    _offerScheduled = false;
                    _nextOfferRemainingMs = 0;
                    _runner.Start(hailJob, skipOffer: true);
                    return;
                }
                if (_hails.HasActiveHail) return; // don't fire a phone offer while someone is actively hailing
            }

            if (!_offerScheduled)
            {
                ScheduleNextOffer(duty);
                return;
            }
            _nextOfferRemainingMs -= stepMs;
            if (_nextOfferRemainingMs > 0) return;

            IJob next = workVeh != null ? BuildWork(duty, workVeh, _ctx)
                      : duty == DutyJob.Delivery ? (IJob)TryBuildDeliveryOffer() : TryBuildTaxiOffer();
            if (next != null)
            {
                _offerScheduled = false;
                _nextOfferRemainingMs = 0;
                _runner.Start(next, skipOffer: duty == DutyJob.Vigilante && VigilanteJob.KeepsComing);
            }
            else
            {
                // No suitable stop in range yet (e.g. stops.dat still empty before M3): retry quietly in 30 s.
                _offerScheduled = true;
                _nextOfferRemainingMs = workVeh != null ? 10000 : 30000;
                Vector3 me = Game.Player.Character.Position;
                if ((workVeh != null ? ++_noWorkNearby == 2 : !Metro.City(me.X, me.Y) && ++_noWorkNearby == 1)) Help.Show(Lang.C("work.noneNear"), 7000, true);
            }
        }

        private bool ReadyForCalls(DutyJob duty, int stepMs, out Vehicle veh)
        {
            veh = null;
            if (duty == DutyJob.CashTransit && _ctx.Save != null && WorkRules.IsBanned(_ctx.Save.CashBanUntil, GTA.World.CurrentDate))
            {
                if (_ctx.EndDuty != null) _ctx.EndDuty();
                return false;
            }
            Ped ped = Game.Player.Character;
            Vehicle v = ped != null && ped.Exists() && ped.IsInVehicle() ? ped.CurrentVehicle : null;
            if (v == null || !v.Exists() || v.Driver != ped || !JobTable.Drives(JobTable.Find(duty), v.Model.Hash))
            {
                _outOfVehicleMs += stepMs;
                if (_outOfVehicleMs >= LeftVehicleMs && _ctx.EndDuty != null) _ctx.EndDuty();
                return false;
            }
            _outOfVehicleMs = 0;
            // The tow truck's horn would start the game's own towing job.
            if (duty == DutyJob.Tow) Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 86, true);
            if (Game.Player.WantedLevel > 0) return false; // no new calls until the police give up
            veh = v;
            return true;
        }

        /// <summary>Builds one call for a vehicle job, or null when nothing suitable is in range.</summary>
        public static IJob BuildWork(DutyJob duty, Vehicle veh, JobContext ctx)
        {
            switch (duty)
            {
                case DutyJob.Courier: return RouteJob.Courier(veh, ctx);
                case DutyJob.Garbage: return RouteJob.Garbage(veh, ctx);
                case DutyJob.CashTransit: return CashJob.Create(veh, ctx);
                case DutyJob.Chauffeur: return ChauffeurJob.Create(veh, ctx);
                case DutyJob.Bus: return BusJob.Create(veh, ctx);
                case DutyJob.Paramedic: return ParamedicJob.Create(veh, ctx);
                case DutyJob.Tow: return TowJob.Create(veh, ctx);
                case DutyJob.Firefighter: return FireJob.Create(veh, ctx);
                case DutyJob.Vigilante: return VigilanteJob.Create(veh, ctx);
                case DutyJob.Mechanic: return MechanicJob.Create(veh, ctx);
                case DutyJob.AirCargo: return AirCargoJob.Create(veh, ctx);
                case DutyJob.Forklift: return ForkliftJob.Create(veh, ctx);
                case DutyJob.PaperRoute: return PaperJob.Create(veh, ctx);
                default: return null;
            }
        }

        private void ScheduleNextOffer(DutyJob duty)
        {
            if (_firstCall && JobTable.IsWork(duty))
            {
                _firstCall = false;
                _nextOfferRemainingMs = 8000 + _ctx.Rng.Next(4000);
                _offerScheduled = true;
                return;
            }
            if (duty == DutyJob.Vigilante && VigilanteJob.KeepsComing)
            {
                _nextOfferRemainingMs = 3000;
                _offerScheduled = true;
                return;
            }
            double rating = _ctx.RatingFor(duty);
            _nextOfferRemainingMs = OfferRules.NextDelayMs(_ctx.Config.OfferMinSeconds, _ctx.Config.OfferMaxSeconds, rating, _ctx.Rng);
            _offerScheduled = true;
        }

        public DeliveryJob TryBuildDeliveryOffer()
        {
            Ped ped = Game.Player.Character;
            if (ped == null || !ped.Exists()) return null;

            bool onFoot = !ped.IsInVehicle();
            int hour = GTA.World.CurrentTimeOfDay.Hours;
            double rating = _ctx.RatingFor(DutyJob.Delivery);
            bool highRating = RatingRules.HasHighRatingBonus(rating);

            float minR = onFoot ? 30f : 120f;
            float maxR = onFoot ? 900f : 2000f;
            Stop restaurant = _ctx.Picker.Pick(_ctx.Stops, StopType.Restaurant, ped.Position.X, ped.Position.Y, minR, maxR, hour, null, false, _ctx.Rng, Metro.InCity);
            if (restaurant == null)
                restaurant = _ctx.Picker.Pick(_ctx.Stops, StopType.Restaurant, ped.Position.X, ped.Position.Y, 20f, 5500f, hour, null, false, _ctx.Rng, Metro.InCity);
            if (restaurant == null) return null;

            return TryBuildDeliveryFromRestaurant(restaurant, onFoot);
        }

        public DeliveryJob TryBuildDeliveryFromRestaurant(Stop restaurant, bool onFoot = false)
        {
            if (restaurant == null) return null;
            int hour = GTA.World.CurrentTimeOfDay.Hours;
            double rating = _ctx.RatingFor(DutyJob.Delivery);
            bool highRating = RatingRules.HasHighRatingBonus(rating);

            float minD = onFoot ? 120f : 350f;
            float maxD = onFoot ? 1300f : 3000f;
            StopType dropType = _ctx.Rng.Next(3) == 0 ? StopType.Business : StopType.Home;
            Stop dropoff = _ctx.Picker.Pick(_ctx.Stops, dropType, restaurant.X, restaurant.Y, minD, maxD, hour, null, highRating, _ctx.Rng, StopFit.Food);
            if (dropoff == null)
            {
                StopType alt = dropType == StopType.Home ? StopType.Business : StopType.Home;
                dropoff = _ctx.Picker.Pick(_ctx.Stops, alt, restaurant.X, restaurant.Y, minD, maxD, hour, null, highRating, _ctx.Rng, StopFit.Food);
            }
            if (dropoff == null)
                dropoff = _ctx.Picker.Pick(_ctx.Stops, StopType.Home, restaurant.X, restaurant.Y, 100f, 4500f, hour, null, highRating, _ctx.Rng, StopFit.Food);
            if (dropoff == null) return null;

            return new DeliveryJob(restaurant, dropoff, _ctx.Config, rating, _ctx.Rng);
        }

        public TaxiJob TryBuildTaxiOffer(bool forceDodger = false)
        {
            Ped ped = Game.Player.Character;
            if (ped == null || !ped.Exists()) return null;

            Vehicle veh;
            if (VehicleCheck.ForRideshare(ped, out veh) != VehicleVerdict.Ok) return null;

            int hour = GTA.World.CurrentTimeOfDay.Hours;
            double rating = _ctx.RatingFor(DutyJob.Taxi);
            bool highRating = RatingRules.HasHighRatingBonus(rating);

            // Pick a nearby street pickup point 150-550 m away.
            double angle = _ctx.Rng.NextDouble() * Math.PI * 2.0;
            float dist = 150f + (float)(_ctx.Rng.NextDouble() * 400.0);
            Vector3 probe = ped.Position + new Vector3((float)Math.Cos(angle) * dist, (float)Math.Sin(angle) * dist, 0f);
            if (StopPicker.IsRestrictedZone(probe.X, probe.Y)) return null;
            Vector3 streetPos = GTA.World.GetNextPositionOnStreet(probe);
            if (streetPos == Vector3.Zero || StopPicker.IsRestrictedZone(streetPos.X, streetPos.Y) || !Metro.City(streetPos.X, streetPos.Y)) return null;

            // Snap waiting passenger to the nearest pavement/sidewalk so they never stand in oncoming traffic.
            var safeOut = new OutputArgument();
            bool hasSidewalk = Function.Call<bool>(Hash.GET_SAFE_COORD_FOR_PED, streetPos.X, streetPos.Y, streetPos.Z, true, safeOut, 1);
            Vector3 pickupPos = hasSidewalk ? safeOut.GetResult<Vector3>() : streetPos;
            if (pickupPos == Vector3.Zero || StopPicker.IsRestrictedZone(pickupPos.X, pickupPos.Y)) pickupPos = streetPos;
            // The pavement the game offers can be round a corner, behind a wall or on another level; a fare waits where a car can stop.
            if (SpotResolver.HorizontalDistance(pickupPos, streetPos) > 8f || Math.Abs(pickupPos.Z - streetPos.Z) > 2.5f)
            {
                Vector3 kerb;
                float kerbHeading;
                pickupPos = Roads.Kerb(streetPos, out kerb, out kerbHeading, 12f, 2.5f) ? kerb : streetPos;
            }

            string prefFlag = StopPicker.PreferredTaxiFlag(hour, _ctx.Rng);
            Stop dropoff = !string.IsNullOrEmpty(prefFlag)
                ? _ctx.Picker.Pick(_ctx.Stops, StopType.TaxiDest, pickupPos.X, pickupPos.Y, 500f, 4000f, hour, prefFlag, highRating, _ctx.Rng, StopFit.Ride)
                : null;
            if (dropoff == null)
                dropoff = _ctx.Picker.Pick(_ctx.Stops, StopType.TaxiDest, pickupPos.X, pickupPos.Y, 500f, 5000f, hour, null, highRating, _ctx.Rng, StopFit.Ride);
            if (dropoff == null)
                dropoff = _ctx.Picker.Pick(_ctx.Stops, StopType.Home, pickupPos.X, pickupPos.Y, 500f, 5000f, hour, null, highRating, _ctx.Rng, StopFit.Ride);
            if (dropoff == null)
                dropoff = BuildFallbackTaxiStop(pickupPos, _ctx.Rng);
            if (dropoff == null) return null;

            string area = GTA.World.GetZoneLocalizedName(pickupPos);
            return new TaxiJob(pickupPos, (float)(_ctx.Rng.NextDouble() * 360.0), area, dropoff, _ctx.Config, rating, _ctx.Rng, forceDodger);
        }

        internal static Stop BuildFallbackTaxiStop(Vector3 from, Rng rng)
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                double ang = (rng != null ? rng.NextDouble() : 0.35) * Math.PI * 2.0;
                float d = 900f + (float)((rng != null ? rng.NextDouble() : 0.5) * 1800.0);
                Vector3 probe = from + new Vector3((float)Math.Cos(ang) * d, (float)Math.Sin(ang) * d, 0f);
                if (StopPicker.IsRestrictedZone(probe.X, probe.Y)) continue;
                Vector3 road = GTA.World.GetNextPositionOnStreet(probe);
                if (road == Vector3.Zero || StopPicker.IsRestrictedZone(road.X, road.Y) || !Metro.City(road.X, road.Y)) continue;
                if (road.DistanceTo(from) < 400f) continue;
                var s = new Stop { Type = StopType.TaxiDest, Id = "road_dest", X = road.X, Y = road.Y, Z = road.Z };
                string zone = GTA.World.GetZoneLocalizedName(road);
                s.Extra["name"] = string.IsNullOrEmpty(zone) ? GTA.World.GetStreetName(road) : zone;
                return s;
            }
            return null;
        }

        private void CheckDepotReturnBonus()
        {
            if (_depotReturnTruck == null) return;
            int now = Game.GameTime;
            if (now - _returnCheckAt < 1000) return;
            _returnCheckAt = now;

            if (!_depotReturnTruck.Exists() || _depotReturnTruck.IsDead)
            {
                _depotReturnTruck = null;
                return;
            }
            Ped ped = Game.Player.Character;
            if (ped == null || !ped.Exists()) return;
            if (ped.IsInVehicle(_depotReturnTruck) && _depotReturnTruck.Position.DistanceTo(_depotReturnPos) <= DepotReturnRadius)
            {
                _depotReturnTruck = null;
                if (_ctx.PayPlayer != null) _ctx.PayPlayer(DepotReturnBonus);
                Sounds.Play(SoundCue.PaidMoneyTotal);
                Notifier.Post("CHAR_PROPERTY_TOWING_IMPOUND", Lang.T("brand.trucking"), Lang.T("duty.subject.status"), Lang.T("trucking.returnBonusPaid"));
                Log.Write("Trucking: +$100 depot truck return bonus paid");
            }
        }
    }
}
