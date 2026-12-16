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

        // Vehicle jobs: calls only come while driving the job's vehicle. Out of it, a warning and a blip on it after 1 minute,
        // and the shift ends after 3. Every call is taken straight away, like the game's own emergency jobs.
        private const int LeftVehicleWarnMs = 60000, LeftVehicleMs = 180000, TaxiHintMs = 120000;
        private int _outOfVehicleMs, _taxiNoCarMs;
        private bool _firstCall = true, _leftWarned;
        private int _noWorkNearby;
        private Vehicle _workVeh;   // kept by the game while the shift lasts, so it isn't cleaned up while the player works on foot
        private Blip _workBlip;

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
            _outOfVehicleMs = _taxiNoCarMs = 0;
            _leftWarned = false;
            ReleaseWorkVehicle();
            _nextOfferRemainingMs = 0;
            _offerScheduled = false;
            _hasLastTick = false;
            _hails.Reset();
            _runner.OfferTracker.Reset();
        }

        private void ReleaseWorkVehicle()
        {
            if (_workBlip != null) { if (_workBlip.Exists()) _workBlip.Delete(); _workBlip = null; }
            if (_workVeh != null && _workVeh.Exists()) _workVeh.IsPersistent = false;
            _workVeh = null;
        }

        /// <summary>Rideshare without a car that can take passengers would otherwise stay silent: say so now and then.</summary>
        private bool TaxiCarMissing(int stepMs)
        {
            Vehicle car;
            if (VehicleCheck.ForRideshare(Game.Player.Character, out car) == VehicleVerdict.Ok) { _taxiNoCarMs = 0; return false; }
            int before = _taxiNoCarMs;
            _taxiNoCarMs += stepMs;
            if (before < 10000 && _taxiNoCarMs >= 10000 || before / TaxiHintMs != _taxiNoCarMs / TaxiHintMs) Help.Show(Lang.C("taxi.needCar"), 7000, true);
            return true;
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
            if (duty == DutyJob.Taxi && TaxiCarMissing(stepMs)) return;

            // Rockstar holds every call while the player is wanted, and says so once.
            if (Game.Player.WantedLevel > 0)
            {
                if (_hails.HasActiveHail) _hails.Reset();
                Help.ShowOnce("work.wantedHold", Lang.C("work.wantedHold"), 1);
                return;
            }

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

            if (PauseGate.OffersBlocked()) return; // a phone call, a shop menu or a switch: the call comes once it's over
            if (Shard.Busy) return; // the last job's "done" message plays out first (a new call would cut it short)
            IJob next = workVeh != null ? BuildWork(duty, workVeh, _ctx)
                      : duty == DutyJob.Delivery ? (IJob)TryBuildDeliveryOffer() : TryBuildTaxiOffer();
            if (next != null)
            {
                _offerScheduled = false;
                _nextOfferRemainingMs = 0;
                _runner.Start(next, skipOffer: duty == DutyJob.Vigilante && VigilanteJob.KeepsComing, acceptNow: JobTable.IsWork(duty));
            }
            else
            {
                // No suitable stop in range yet (e.g. stops.dat still empty before M3): retry quietly in 30 s.
                _offerScheduled = true;
                _nextOfferRemainingMs = workVeh != null ? 10000 : 30000;
                Vector3 me = Game.Player.Character.Position;
                if (duty == DutyJob.Chauffeur && workVeh != null && !ChauffeurJob.Presentable(workVeh)) return; // a damaged limo has its own message
                ++_noWorkNearby;
                if (workVeh != null ? _noWorkNearby % 12 == 2 : !Metro.City(me.X, me.Y) && _noWorkNearby % 4 == 1) { Help.Show(Lang.C("work.noneNear"), 7000, true); Log.Write("Shift: no work nearby hint shown"); }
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
                if (!_leftWarned && _outOfVehicleMs >= LeftVehicleWarnMs)
                {
                    _leftWarned = true;
                    Help.Show(Lang.C("work.warn.returnShift"), 7000, true);
                    Log.Write("Shift: out of the work vehicle for 60 s, warning shown");
                    if (_workVeh != null && _workVeh.Exists() && !_workVeh.IsDead && _workBlip == null)
                    {
                        // Rockstar marks the player's work vehicle with a friendly blue blip and a route back to it.
                        _workBlip = Blips.ForVehicle(_workVeh, BlipColor.Blue, Lang.T("job." + JobTable.Find(duty).Key + ".name"), route: true);
                    }
                }
                if (_outOfVehicleMs >= LeftVehicleMs && _ctx.EndDuty != null) { Log.Write("Shift: out of the work vehicle for 3 min, shift ended"); _ctx.EndDuty(); }
                return false;
            }
            if (_leftWarned) Log.Write("Shift: back in the work vehicle after the warning");
            _outOfVehicleMs = 0;
            _leftWarned = false;
            if (_workBlip != null) { if (_workBlip.Exists()) _workBlip.Delete(); _workBlip = null; }
            if (_workVeh != v)
            {
                ReleaseWorkVehicle();
                _workVeh = v;
                _workVeh.IsPersistent = true;
            }
            // The tow truck's horn would start the game's own towing job.
            if (duty == DutyJob.Tow) Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 86, true);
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
                _nextOfferRemainingMs = 4000 + _ctx.Rng.Next(3000);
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

            float minR = onFoot ? 80f : 150f; // never a restaurant right beside the player
            float maxR = onFoot ? 900f : 2000f;
            Stop restaurant = _ctx.Picker.Pick(_ctx.Stops, StopType.Restaurant, ped.Position.X, ped.Position.Y, minR, maxR, hour, null, false, _ctx.Rng, Metro.InCity);
            if (restaurant == null)
                restaurant = _ctx.Picker.Pick(_ctx.Stops, StopType.Restaurant, ped.Position.X, ped.Position.Y, 50f, 5500f, hour, null, false, _ctx.Rng, Metro.InCity);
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

            // A street pickup 150-550 m away (Rockstar's taxi: 100 m to 1 km, never beside the player).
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
                ? _ctx.Picker.Pick(_ctx.Stops, StopType.TaxiDest, pickupPos.X, pickupPos.Y, 1000f, 4000f, hour, prefFlag, highRating, _ctx.Rng, StopFit.Ride)
                : null;
            if (dropoff == null)
                dropoff = _ctx.Picker.Pick(_ctx.Stops, StopType.TaxiDest, pickupPos.X, pickupPos.Y, 1000f, 4000f, hour, null, highRating, _ctx.Rng, StopFit.Ride); // Rockstar's drops: 1-4 km
            if (dropoff == null)
                dropoff = _ctx.Picker.Pick(_ctx.Stops, StopType.TaxiDest, pickupPos.X, pickupPos.Y, 700f, 5000f, hour, null, highRating, _ctx.Rng, StopFit.Ride);
            if (dropoff == null)
                dropoff = _ctx.Picker.Pick(_ctx.Stops, StopType.Home, pickupPos.X, pickupPos.Y, 700f, 5000f, hour, null, highRating, _ctx.Rng, StopFit.Ride);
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
                float d = 1200f + (float)((rng != null ? rng.NextDouble() : 0.5) * 2400.0); // 1.2-3.6 km straight, inside Rockstar's 1-4 km by road
                Vector3 probe = from + new Vector3((float)Math.Cos(ang) * d, (float)Math.Sin(ang) * d, 0f);
                if (StopPicker.IsRestrictedZone(probe.X, probe.Y)) continue;
                Vector3 road = GTA.World.GetNextPositionOnStreet(probe);
                if (road == Vector3.Zero || StopPicker.IsRestrictedZone(road.X, road.Y) || !Metro.City(road.X, road.Y)) continue;
                if (road.DistanceTo(from) < 900f) continue;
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
