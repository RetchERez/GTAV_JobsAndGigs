// Jobs & Gigs: Food Delivery job ("Lukewarm", design 8.1).
// Any vehicle (bikes/scooters if AllowBikes) or on foot; restaurant door hand-over with bag prop,
// linear real-time heat decay, crash/ragdoll rough-ride detection, doorway customer ped or leave-at-door.
using System;
using System.Globalization;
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
    public sealed class DeliveryJob : IJob, IJobDetails
    {
        private const int RightHandBoneId = 57005;
        private const float DoorInteractDist = 3.6f;
        private const float DoorMaxDz = 4.5f;
        private const float RoughCrashHealthJump = 45.0f;
        private const int RoughCooldownMs = 3000;
        private const float RingRadius = 1.25f;   // the yellow corona at each door, like Pizza This
        private const float RingStep = 1.7f;      // stepping into it hands over (or collects) without a button
        private const float WalkHintDist = 30f;   // in a vehicle this close: park and walk the rest

        // Verified base-game ambient pedestrian models grouped by area (city, upscale, county).
        private static readonly string[] CityCustomerModels =
        {
            "a_m_y_hipster_01", "a_f_y_hipster_01", "a_m_m_business_01", "a_m_m_soucent_01", "a_f_y_soucent_01"
        };
        private static readonly string[] UpscaleCustomerModels =
        {
            "a_f_m_bevhills_01", "a_m_y_bevhills_01", "a_f_y_vinewood_01", "a_m_y_vinewood_01", "a_m_y_business_02"
        };
        private static readonly string[] CountyCustomerModels =
        {
            "a_m_m_hillbilly_01", "a_m_m_farmer_01", "a_f_m_salton_01", "a_m_m_salton_02", "a_f_y_rurmeth_01"
        };

        private readonly Stop _pickup;
        private readonly Stop _dropoff;
        private readonly int _coldMinutes;
        private readonly bool _leaveAtDoor;
        private readonly bool _isPriority;
        private readonly string _offerText;

        private readonly ModelRequest _bagReq = new ModelRequest();
        private readonly ModelRequest _custReq = new ModelRequest();
        private readonly AnimRequest _animReq = new AnimRequest();

        private Prop _bag;
        private Ped _customer;
        private Vehicle _trackedVehicle;
        private float _lastVehHealth = -1f;
        private bool _wasRagdoll;
        private int _lastRoughAt;

        private double _miles;
        private double _startDistToDropoff;
        private double _carryElapsedSec;
        private int _roughRides;
        private int _fareEstimate;

        // Sub-steps inside AtPickup / AtDropoff (non-blocking).
        private int _subStep;
        private int _subStepAt;
        private bool _carrying;
        private int _meterAt;
        private bool _customerHurtByPlayer;
        private readonly JobGuide _guide = new JobGuide();
        private Vector3 _pickupSpot;
        private Vector3 _dropoffSpot;
        private bool _pickupResolved;
        private readonly Stranded _stranded = new Stranded();
        private bool _dropoffResolved;
        private bool _pickupEntered;
        private int _lastInTrackedAt; // when the player was last inside the vehicle the order rides in
        private bool _wasInTracked;
        private Vector3 _meetAt;     // where the customer walks to for the hand-over
        private int _meetTaskAt;

        private const int StepWalkUp = 4;          // the customer walks out to the player
        private const int WalkUpLimitMs = 12000;   // then the order is left at the door instead
        private const float CustomerSpawnAway = 5.0f;

        public DutyJob Kind { get { return DutyJob.Delivery; } }
        public string BrandName { get { return Lang.T("brand.delivery"); } }
        public string FeedIcon { get { return "CHAR_DEFAULT"; } }
        public bool RequiresVehicle { get { return false; } } // delivery works on foot or in any vehicle
        public Vehicle JobVehicle { get { return _trackedVehicle; } }

        private Vector3? _target;
        public Vector3? ActiveTarget { get { return _target; } }
        public string OfferSummary { get { return _offerText; } }
        public int FailureStars { get { return _customerHurtByPlayer ? 1 : 0; } }
        public bool OnTheClock { get { return true; } }
        public string FailKey { get { return _failKey; } }
        private string _failKey;

        public string StatusLine
        {
            get
            {
                int heatPct = (int)Math.Round(TemperatureRules.HeatFraction(_carryElapsedSec, _coldMinutes) * 100.0);
                return Lang.C("delivery.status", "heat", heatPct, "rough", _roughRides,
                    "est", _fareEstimate.ToString("N0", CultureInfo.InvariantCulture));
            }
        }

        public DeliveryJob(Stop pickup, Stop dropoff, Config config, double avgRating, Rng rng = null)
        {
            _pickup = pickup;
            _dropoff = dropoff;
            _pickupSpot = new Vector3(pickup.X, pickup.Y, pickup.Z);
            _dropoffSpot = new Vector3(dropoff.X, dropoff.Y, dropoff.Z);
            _coldMinutes = config != null ? config.ColdMinutes : 8;
            _leaveAtDoor = dropoff.HasFlag("nodoorped") || (rng != null && rng.Next(100) < 25);
            _isPriority = rng != null && rng.Next(100) < 10;

            double estMiles = PayRules.RouteMiles(0, pickup.Distance2D(dropoff.X, dropoff.Y));
            PayRules.Payout est = PayRules.Compute(config.DeliveryBase, config.DeliveryPerMile, estMiles,
                config.PayScale, config.DeliveryMaxTip, 0.85, RatingRules.HasHighRatingBonus(avgRating), 0, _isPriority);
            _fareEstimate = est.Fare;
            string area = Places.Area(pickup);
            string key = _isPriority ? "delivery.offer.priority" : "delivery.offer";
            _offerText = Lang.C(key, "restaurant", Places.Label(pickup), "area", area,
                "est", est.Total.ToString("N0", CultureInfo.InvariantCulture)) + " (" + Lang.Miles(estMiles) + ")";
        }

        public static string BagModelFor(Stop restaurant)
        {
            if (restaurant == null) return "prop_paper_bag_small";
            string id = (restaurant.Id ?? "").ToLowerInvariant();
            string name = (restaurant.DisplayName ?? "").ToLowerInvariant();
            if (restaurant.HasFlag("burgershot") || id.Contains("bs_") || name.Contains("burger"))
                return "prop_food_bs_bag_01";
            if (restaurant.HasFlag("cluckinbell") || id.Contains("cb_") || name.Contains("cluck"))
                return "prop_food_cb_bag_01";
            return "prop_paper_bag_small";
        }

        public int OnEnterState(JobState state, JobContext ctx)
        {
            _subStep = 0;
            _subStepAt = Game.GameTime;

            if (state == JobState.ToPickup)
            {
                if (!_pickupEntered) // stepping back from the counter keeps the door already found and its blip
                {
                    _pickupEntered = true;
                    _pickupSpot = new Vector3(_pickup.X, _pickup.Y, _pickup.Z);
                    _pickupResolved = false;
                    ctx.Blips.SetStop(_pickupSpot, Places.Name(_pickup), BlipColor.Yellow);
                    ctx.Picker.Remember(_pickup.Id);
                }
                _target = _pickupSpot;
            }
            else if (state == JobState.AtPickup) return 180000;
            else if (state == JobState.AtDropoff) return 180000;
            else if (state == JobState.ToDropoff && !_carrying) // stepping back from the door must not restart the trip
            {
                _carrying = true;
                _dropoffSpot = new Vector3(_dropoff.X, _dropoff.Y, _dropoff.Z);
                _dropoffResolved = false;
                _target = _dropoffSpot;
                _carryElapsedSec = 0;
                _roughRides = 0;
                _lastVehHealth = -1f;
                ctx.Blips.SetStop(_dropoffSpot, Places.Name(_dropoff), BlipColor.Yellow);
                ctx.Picker.Remember(_dropoff.Id);

                Ped ped = Game.Player.Character;
                _startDistToDropoff = ped != null && ped.Exists() ? ped.Position.DistanceTo(_dropoffSpot) : 500.0;
                _miles = ctx.Blips.RouteMiles;
                ctx.Bars.ConfigureProgressAndMoney(Lang.T("bar.food"), Lang.T("bar.tip"));
            }
            return 0;
        }

        public JobState OnTickState(JobState state, JobContext ctx, double dtSeconds)
        {
            Ped ped = Game.Player.Character;
            if (ped == null || !ped.Exists()) return state;

            if (state == JobState.ToPickup) return TickToPickup(ped, ctx);
            if (state == JobState.AtPickup) return TickAtPickup(ped, ctx);
            if (state == JobState.ToDropoff) return TickToDropoff(ped, ctx, dtSeconds);
            if (state == JobState.AtDropoff) return TickAtDropoff(ped, ctx, dtSeconds);
            return state;
        }

        private JobState TickToPickup(Ped ped, JobContext ctx)
        {
            // Enforce AllowBikes=false gently if the player is on a bike/bicycle.
            if (!ctx.Config.AllowBikes && ped.IsInVehicle() && ped.CurrentVehicle != null)
            {
                VehicleClass vc = ped.CurrentVehicle.ClassType;
                if (vc == VehicleClass.Motorcycles || vc == VehicleClass.Cycles)
                    Help.ShowThisFrame(Lang.C("delivery.noBikes"));
            }

            if (!_pickupResolved && SpotResolver.Near(_pickupSpot, SpotResolver.HorizontalDistance(ped.Position, _pickupSpot)))
            {
                _pickupResolved = true;
                Vector3 snapped = SpotResolver.ResolveFootSpot(_pickupSpot);
                if (snapped.DistanceTo(_pickupSpot) > 0.25f)
                {
                    _pickupSpot = snapped;
                    _target = _pickupSpot;
                    ctx.Blips.MoveStop(_pickupSpot, Places.Name(_pickup), BlipColor.Yellow);
                }
            }

            Vector3 to;
            if (_pickupResolved && _stranded.Check(null, _pickupSpot, ped.CurrentVehicle ?? ped.LastVehicle, false, out to))
            {
                _pickupSpot = to;
                _target = to;
                ctx.Blips.MoveStop(to, Places.Name(_pickup), BlipColor.Yellow);
            }

            float dist2D = SpotResolver.HorizontalDistance(ped.Position, _pickupSpot);
            bool quiet = JobGuide.RunnerTalking(null);
            _guide.Show(ped.IsInVehicle() && dist2D <= WalkHintDist ? "delivery.obj.walk" : "delivery.obj.pickup", quiet);
            if (_pickupResolved) JobGuide.Ring(_pickupSpot, CoronaKind.Destination, RingRadius, quiet);
            if (ped.IsInVehicle()) return JobState.ToPickup;
            if (SpotResolver.WithinTrigger(ped.Position, _pickupSpot, DoorInteractDist, DoorMaxDz))
                return JobState.AtPickup;
            return JobState.ToPickup;
        }

        private JobState TickAtPickup(Ped ped, JobContext ctx)
        {
            Vector3 door = _pickupSpot;

            if (_subStep == 0)
            {
                if (ped.IsInVehicle() || !SpotResolver.WithinTrigger(ped.Position, door, DoorInteractDist + 1.5f, DoorMaxDz + 1.5f))
                    return JobState.ToPickup;

                JobGuide.Ring(door, CoronaKind.Destination, RingRadius, JobGuide.RunnerTalking(null));
                bool inRing = SpotResolver.WithinTrigger(ped.Position, door, RingStep, DoorMaxDz);
                if (!inRing) Help.ShowThisFrame(Lang.C("delivery.prompt.pickup"));
                if (inRing || Buttons.ContextTapped)
                {
                    Help.Clear();
                    Function.Call(Hash.TASK_TURN_PED_TO_FACE_COORD, ped, door.X, door.Y, door.Z, 700);
                    _bagReq.Begin(BagModelFor(_pickup));
                    _animReq.Begin("mp_common");
                    _subStep = 1;
                    _subStepAt = Game.GameTime;
                }
                return JobState.AtPickup;
            }

            if (_subStep == 1)
            {
                LoadStatus bStat = _bagReq.Poll();
                LoadStatus aStat = _animReq.Poll();
                bool bagDone = bStat == LoadStatus.Ready || bStat == LoadStatus.Failed || bStat == LoadStatus.Idle;
                bool animDone = aStat == LoadStatus.Ready || aStat == LoadStatus.Failed || aStat == LoadStatus.Idle;
                if (!bagDone || !animDone) return JobState.AtPickup;

                if (aStat == LoadStatus.Ready)
                {
                    Function.Call(Hash.TASK_PLAY_ANIM, ped, "mp_common", "givetake1_b",
                        4.0f, -4.0f, 1500, 48, 0.0f, false, false, false);
                }
                if (bStat == LoadStatus.Ready && ctx.Registry.CanSpawnProp)
                {
                    _bag = GTA.World.CreateProp(_bagReq.Model, ped.Position, false, false);
                    if (_bag != null && _bag.Exists())
                    {
                        ctx.Registry.TrackProp(_bag);
                        AttachBagToPed(_bag, ped);
                    }
                }
                _bagReq.ReleaseModel();
                _animReq.Cancel();
                _subStep = 2;
                _subStepAt = Game.GameTime;
                return JobState.AtPickup;
            }

            // Brief 1.1 s beat for the hand-over animation before routing to drop-off.
            if (Game.GameTime - _subStepAt >= 1100)
                return JobState.ToDropoff;

            return JobState.AtPickup;
        }

        private JobState TickToDropoff(Ped ped, JobContext ctx, double dtSeconds)
        {
            // The order rides in the vehicle only while the player is in it; once they get out, the bag is in their hand.
            if (_trackedVehicle != null && JobRunner.IsDestroyed(_trackedVehicle))
            {
                if (ped.IsInVehicle(_trackedVehicle) || _wasInTracked && Game.GameTime - _lastInTrackedAt <= 2000) { _failKey = "job.fail.order"; return JobState.Failed; }
                _trackedVehicle = null;
            }

            if (!ctx.HeldByWanted) _carryElapsedSec += dtSeconds; // the police hold the job: the food clock waits
            if (ctx.Blips.RouteMeasured && ctx.Blips.RouteMiles > 0) _miles = ctx.Blips.RouteMiles;

            UpdateBagVisibilityAndRoughness(ped, true);

            UpdateMeter(ctx);

            if (!_dropoffResolved && SpotResolver.Near(_dropoffSpot, SpotResolver.HorizontalDistance(ped.Position, _dropoffSpot)))
            {
                _dropoffResolved = true;
                Vector3 snapped = SpotResolver.ResolveFootSpot(_dropoffSpot);
                if (snapped.DistanceTo(_dropoffSpot) > 0.25f)
                {
                    _dropoffSpot = snapped;
                    _target = _dropoffSpot;
                    ctx.Blips.MoveStop(_dropoffSpot, Places.Name(_dropoff), BlipColor.Yellow);
                }
            }

            Vector3 to;
            if (_dropoffResolved && _customer == null && _stranded.Check(null, _dropoffSpot, ped.CurrentVehicle ?? ped.LastVehicle, false, out to))
            {
                _dropoffSpot = to;
                _target = to;
                ctx.Blips.MoveStop(to, Places.Name(_dropoff), BlipColor.Yellow);
            }

            float dist2D = SpotResolver.HorizontalDistance(ped.Position, _dropoffSpot);
            bool quiet = JobGuide.RunnerTalking(null);
            _guide.Show(ped.IsInVehicle() && dist2D <= WalkHintDist ? "delivery.obj.walk" : "delivery.obj.dropoff", quiet);
            if (_dropoffResolved) JobGuide.Ring(_dropoffSpot, CoronaKind.Destination, RingRadius, quiet);
            if (ped.IsInVehicle()) return JobState.ToDropoff;
            if (SpotResolver.WithinTrigger(ped.Position, _dropoffSpot, DoorInteractDist, DoorMaxDz))
                return JobState.AtDropoff;

            return JobState.ToDropoff;
        }

        private PayRules.Payout CurrentPay(JobContext ctx, double quality)
        {
            return PayRules.Compute(ctx.Config.DeliveryBase, ctx.Config.DeliveryPerMile, _miles,
                ctx.Config.PayScale, ctx.Config.DeliveryMaxTip, quality, RatingRules.HasHighRatingBonus(ctx.RatingFor(Kind)),
                ctx.StreakWithThisJob, JobContext.IsRainingNow() || JobContext.IsNightRushNow() || _isPriority);
        }

        /// <summary>FOOD and TIP bars, worked out exactly like the final pay.</summary>
        private void UpdateMeter(JobContext ctx)
        {
            int now = Game.GameTime;
            if (now - _meterAt < 250) return;
            _meterAt = now;
            double heat = TemperatureRules.HeatFraction(_carryElapsedSec, ctx.Config.ColdMinutes);
            PayRules.Payout est = CurrentPay(ctx, TemperatureRules.Quality(heat, _roughRides));
            _fareEstimate = est.Fare;
            ctx.Bars.UpdateProgressAndMoney((float)(heat * 100.0), est.Tip);
        }

        private bool HurtByPlayer(Ped p)
        {
            return Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, p, Game.Player.Character, true)
                || _trackedVehicle != null && _trackedVehicle.Exists() && Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, p, _trackedVehicle, true);
        }

        private JobState TickAtDropoff(Ped ped, JobContext ctx, double dtSeconds)
        {
            if (_subStep == 0 && !ctx.HeldByWanted) _carryElapsedSec += dtSeconds; // the food stops cooling once they're at the door with you
            UpdateMeter(ctx);
            UpdateBagVisibilityAndRoughness(ped, _subStep == 0); // a bump from the customer during the hand-over is not a dropped bag

            // Failure check: player hurt or killed the customer ped (design 8.1 table).
            if (_customer != null && _customer.Exists() && (_customer.IsDead || _customer.Health < _customer.MaxHealth - 5) && HurtByPlayer(_customer))
            {
                _customerHurtByPlayer = true;
                _failKey = "job.fail.hurt";
                return JobState.Failed;
            }

            Vector3 door = _dropoffSpot;

            if (_subStep == 0)
            {
                if (ped.IsInVehicle() || !SpotResolver.WithinTrigger(ped.Position, door, DoorInteractDist + 1.5f, DoorMaxDz + 1.5f))
                    return JobState.ToDropoff;

                JobGuide.Ring(door, CoronaKind.Destination, RingRadius, JobGuide.RunnerTalking(null));
                bool inRing = SpotResolver.WithinTrigger(ped.Position, door, RingStep, DoorMaxDz);
                if (!inRing) Help.ShowThisFrame(Lang.C(_leaveAtDoor ? "delivery.prompt.leaveDoor" : "delivery.prompt.dropoff"));
                if (inRing || Buttons.ContextTapped)
                {
                    Help.Clear();
                    Function.Call(Hash.TASK_TURN_PED_TO_FACE_COORD, ped, door.X, door.Y, door.Z, 700);
                    bool business = _dropoff.Type == StopType.Business;
                    _animReq.Begin(business ? "mp_doorbell" : "timetable@jimmy@doorknock@");
                    if (!_leaveAtDoor && ctx.Registry.CanSpawnPed)
                    {
                        string[] pool = PickCustomerPool(_dropoff);
                        string modelName = pool[ctx.Rng.Next(pool.Length)];
                        _custReq.Begin(modelName);
                    }
                    _subStep = 1;
                    _subStepAt = Game.GameTime;
                }
                return JobState.AtDropoff;
            }

            if (_subStep == 1)
            {
                LoadStatus aStat = _animReq.Poll();
                LoadStatus cStat = _custReq.Poll();
                bool aDone = aStat == LoadStatus.Ready || aStat == LoadStatus.Failed || aStat == LoadStatus.Idle;
                bool cDone = cStat == LoadStatus.Ready || cStat == LoadStatus.Failed || cStat == LoadStatus.Idle;
                if (!aDone || !cDone) return JobState.AtDropoff;

                if (aStat == LoadStatus.Ready)
                {
                    bool business = _dropoff.Type == StopType.Business;
                    Function.Call(Hash.TASK_PLAY_ANIM, ped,
                        business ? "mp_doorbell" : "timetable@jimmy@doorknock@",
                        business ? "ring_bell_a" : "knockdoor_idle",
                        4.0f, -4.0f, 1400, 48, 0.0f, false, false, false);
                }
                _animReq.Cancel();

                if (_leaveAtDoor || cStat != LoadStatus.Ready)
                {
                    _custReq.Cancel();
                    LeaveAtDoor(ctx, door);
                    return JobState.AtDropoff;
                }

                // The customer comes out from somewhere the player can't see and walks up, instead of appearing on the spot.
                Vector3 from = CustomerSpawnSpot(door, ped.Position);
                if (from == Vector3.Zero)
                {
                    _custReq.Cancel();
                    LeaveAtDoor(ctx, door);
                    return JobState.AtDropoff;
                }
                float face = Function.Call<float>(Hash.GET_HEADING_FROM_VECTOR_2D, ped.Position.X - from.X, ped.Position.Y - from.Y);
                _customer = GTA.World.CreatePed(_custReq.Model, from, face);
                _custReq.ReleaseModel();
                if (_customer == null || !_customer.Exists())
                {
                    _customer = null;
                    LeaveAtDoor(ctx, door);
                    return JobState.AtDropoff;
                }
                ctx.Registry.Track(_customer, ctx.Registry.CustomersGroup);
                Function.Call(Hash.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS, _customer, true);
                WalkCustomerUp(ped);
                _subStep = StepWalkUp;
                _subStepAt = Game.GameTime;
                return JobState.AtDropoff;
            }

            if (_subStep == StepWalkUp)
            {
                if (_customer == null || !_customer.Exists() || _customer.IsDead)
                {
                    if (_customer != null) ctx.Registry.Release(_customer);
                    _customer = null;
                    LeaveAtDoor(ctx, door);
                    return JobState.AtDropoff;
                }
                // Walked off or drove away: the customer goes back in and the player can knock again.
                if (ped.IsInVehicle() || SpotResolver.HorizontalDistance(ped.Position, door) > 15f)
                {
                    SendCustomerAway(ctx);
                    _subStep = 0;
                    return JobState.ToDropoff;
                }
                int now = Game.GameTime;
                if (SpotResolver.HorizontalDistance(_customer.Position, ped.Position) <= 1.8f)
                {
                    Function.Call(Hash.TASK_TURN_PED_TO_FACE_ENTITY, _customer, ped, 1000);
                    Function.Call(Hash.TASK_TURN_PED_TO_FACE_ENTITY, ped, _customer, 700);
                    Speech.Say(_customer, NpcSpeech.Greet);
                    _animReq.Begin("mp_common");
                    _subStep = 2;
                    _subStepAt = now;
                    return JobState.AtDropoff;
                }
                if (now - _subStepAt >= WalkUpLimitMs)
                {
                    // Couldn't get round to the player: the order goes on the step and they collect it.
                    SendCustomerAway(ctx);
                    LeaveAtDoor(ctx, door);
                    return JobState.AtDropoff;
                }
                if (SpotResolver.HorizontalDistance(ped.Position, _meetAt) > 2.5f && now - _meetTaskAt >= 1000)
                    WalkCustomerUp(ped);
                return JobState.AtDropoff;
            }

            if (_subStep == 2)
            {
                if (Game.GameTime - _subStepAt < 1000) return JobState.AtDropoff;
                LoadStatus aStat = _animReq.Poll();
                if (aStat == LoadStatus.Loading) return JobState.AtDropoff;

                if (aStat == LoadStatus.Ready)
                {
                    Function.Call(Hash.TASK_PLAY_ANIM, ped, "mp_common", "givetake1_a", 4.0f, -4.0f, 1400, 48, 0.0f, false, false, false);
                    if (_customer != null && _customer.Exists())
                        Function.Call(Hash.TASK_PLAY_ANIM, _customer, "mp_common", "givetake1_b", 4.0f, -4.0f, 1400, 48, 0.0f, false, false, false);
                }
                _animReq.Cancel();

                if (_bag != null && _bag.Exists() && _customer != null && _customer.Exists())
                    AttachBagToPed(_bag, _customer);

                double heat = TemperatureRules.HeatFraction(_carryElapsedSec, ctx.Config.ColdMinutes);
                Subtitles.Show(PickCustomerLine(heat, _roughRides, ctx.Rng), 3500);
                if (_customer != null && _customer.Exists())
                {
                    if (_roughRides >= 2) Speech.Say(_customer, NpcSpeech.Annoyed);
                    else if (heat >= 0.25) Speech.Say(_customer, NpcSpeech.Thanks);
                    else Speech.Say(_customer, NpcSpeech.Dismiss);
                }
                _subStep = 3;
                _subStepAt = Game.GameTime;
                return JobState.AtDropoff;
            }

            // Let the customer reaction play for 1.5 s, then release them AND their bag cleanly so the bag doesn't pop out of their hand.
            if (Game.GameTime - _subStepAt >= 1500)
            {
                if (_bag != null && _bag.Exists())
                {
                    ctx.Registry.Release(_bag);
                    _bag = null;
                }
                SendCustomerAway(ctx);
                return JobState.Done;
            }

            return JobState.AtDropoff;
        }

        /// <summary>Puts the bag down at the door and moves on to the short wrap-up beat.</summary>
        private void LeaveAtDoor(JobContext ctx, Vector3 door)
        {
            if (_bag != null && _bag.Exists())
            {
                Function.Call(Hash.DETACH_ENTITY, _bag, true, true);
                _bag.Position = door;
                ctx.Registry.Release(_bag);
                _bag = null;
            }
            Subtitles.Show(Lang.C("delivery.leftAtDoor"), 3000);
            _subStep = 3;
            _subStepAt = Game.GameTime;
        }

        /// <summary>The customer goes about their business and stops being the mod's.</summary>
        private void SendCustomerAway(JobContext ctx)
        {
            if (_customer != null && _customer.Exists())
            {
                Function.Call(Hash.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS, _customer, false);
                Function.Call(Hash.TASK_WANDER_STANDARD, _customer, 10.0f, 10);
                ctx.Registry.Release(_customer);
            }
            _customer = null;
        }

        /// <summary>Sends the customer to just in front of the player.</summary>
        private void WalkCustomerUp(Ped ped)
        {
            Vector3 p = ped.Position;
            Vector3 toCust = _customer.Position - p;
            toCust.Z = 0f;
            float len = toCust.Length();
            _meetAt = len > 0.2f ? p + toCust * (1.1f / len) : p;
            _meetTaskAt = Game.GameTime;
            Function.Call(Hash.TASK_FOLLOW_NAV_MESH_TO_COORD, _customer, _meetAt.X, _meetAt.Y, _meetAt.Z, 1.0f, WalkUpLimitMs, 0.5f, 0, 40000f);
        }

        /// <summary>Somewhere a few metres from the door, away from the player and out of their sight (round a corner, behind them),
        /// on walkable ground at the door's height. Falls back to the farthest usable spot; Vector3.Zero when there is none.</summary>
        private static Vector3 CustomerSpawnSpot(Vector3 door, Vector3 player)
        {
            Vector3 away = door - player;
            away.Z = 0f;
            float len = away.Length();
            Vector3 dir = len > 0.3f ? away * (1f / len) : new Vector3(0f, 1f, 0f);
            Vector3 cam = GameplayCamera.Position;
            Vector3 fallback = Vector3.Zero;
            float fallbackAway = 0f;
            int deepChecks = 0;
            for (int i = 0; i < 8; i++)
            {
                // 0, +45, -45, +90, -90, +135, -135, 180 degrees from "behind the door as seen by the player"
                int step = (i + 1) / 2;
                double ang = (i % 2 == 1 ? 1 : -1) * step * Math.PI / 4.0;
                float c = (float)Math.Cos(ang), s = (float)Math.Sin(ang);
                var d = new Vector3(dir.X * c - dir.Y * s, dir.X * s + dir.Y * c, 0f);
                Vector3 p = door + d * CustomerSpawnAway;
                float z;
                if (!SpotResolver.TryGetGroundZ(p.X, p.Y, door.Z + 2f, out z) || Math.Abs(z - door.Z) > 2f) continue;
                p.Z = z;
                float fromPlayer = SpotResolver.HorizontalDistance(p, player);
                if (fromPlayer < 4f) continue;
                Vector3 head = p + new Vector3(0f, 0f, 1.6f);
                bool onScreen = Function.Call<bool>(Hash.GET_SCREEN_COORD_FROM_WORLD_COORD, head.X, head.Y, head.Z, new OutputArgument(), new OutputArgument());
                bool hidden = !onScreen || GTA.World.Raycast(cam, head, IntersectFlags.Map, null).DidHit;
                if (deepChecks >= 4) break;
                deepChecks++;
                if (SpotResolver.Problem(p, true) != null) continue; // never inside the building or up on a roof
                if (hidden) return p;
                if (fromPlayer > fallbackAway) { fallbackAway = fromPlayer; fallback = p; }
            }
            return fallback;
        }

        private void UpdateBagVisibilityAndRoughness(Ped ped, bool countRagdoll)
        {
            bool inVeh = ped.IsInVehicle() && ped.CurrentVehicle != null;
            if (_bag != null && _bag.Exists())
                _bag.IsVisible = !inVeh;

            int now = Game.GameTime;
            if (inVeh)
            {
                Vehicle v = ped.CurrentVehicle;
                _lastInTrackedAt = now;
                _wasInTracked = true;
                if (v != _trackedVehicle)
                {
                    _trackedVehicle = v;
                    _lastVehHealth = Function.Call<float>(Hash.GET_VEHICLE_BODY_HEALTH, v);
                }
                else if (v.Exists())
                {
                    float hp = Function.Call<float>(Hash.GET_VEHICLE_BODY_HEALTH, v);
                    if (_lastVehHealth - hp >= RoughCrashHealthJump && now - _lastRoughAt >= RoughCooldownMs)
                    {
                        _lastRoughAt = now;
                        if (_roughRides < TemperatureRules.MaxRoughRides)
                        {
                            _roughRides++;
                            Help.Show(Lang.C("delivery.roughRide"), 3500, true);
                        }
                    }
                    _lastVehHealth = hp;
                }
            }
            else
            {
                bool rag = ped.IsRagdoll;
                if (countRagdoll && rag && !_wasRagdoll && now - _lastRoughAt >= RoughCooldownMs)
                {
                    _lastRoughAt = now;
                    if (_roughRides < TemperatureRules.MaxRoughRides)
                    {
                        _roughRides++;
                        Help.Show(Lang.C("delivery.droppedBag"), 3500, true);
                    }
                }
                if (!rag && _wasRagdoll && _bag != null && _bag.Exists())
                    AttachBagToPed(_bag, ped);
                _wasRagdoll = rag;
            }
        }

        private static void AttachBagToPed(Prop bag, Ped ped)
        {
            int bone = Function.Call<int>(Hash.GET_PED_BONE_INDEX, ped, RightHandBoneId);
            Function.Call(Hash.ATTACH_ENTITY_TO_ENTITY, bag, ped, bone,
                0.14f, 0.02f, -0.02f, 0.0f, 90.0f, 180.0f,
                true, true, false, true, 2, true);
        }

        private static string[] PickCustomerPool(Stop drop)
        {
            if (drop != null)
            {
                if (drop.Y >= 1600f) return CountyCustomerModels;
                if (drop.X < -300f && drop.Y > -650f && drop.Y < 900f) return UpscaleCustomerModels;
            }
            return CityCustomerModels;
        }

        private static string PickCustomerLine(double heat, int rough, Rng rng)
        {
            int idx = (rng != null ? rng.Next(3) : 0) + 1;
            if (rough >= 2) return Lang.T("delivery.cust.rough." + idx);
            if (heat >= 0.65) return Lang.T("delivery.cust.hot." + idx);
            if (heat >= 0.25) return Lang.T("delivery.cust.warm." + idx);
            return Lang.T("delivery.cust.cold." + idx);
        }

        public void OnWantedLevel(JobContext ctx, int wantedLevel)
        {
            // Design 7.2: delivery continues with wanted level, no rating penalty.
        }

        public JobResult BuildCompletionResult(JobContext ctx)
        {
            double heat = TemperatureRules.HeatFraction(_carryElapsedSec, ctx.Config.ColdMinutes);
            double quality = TemperatureRules.Quality(heat, _roughRides);
            bool rain = JobContext.IsRainingNow();
            bool night = JobContext.IsNightRushNow();
            int streak = ctx.StreakWithThisJob;

            PayRules.Payout pay = CurrentPay(ctx, quality);

            var tags = new System.Collections.Generic.List<string>(6);
            if (_isPriority) tags.Add(Lang.T("bonus.priority"));
            if (heat >= 0.70) tags.Add(Lang.T("bonus.stillHot"));
            if (_roughRides == 0) tags.Add(Lang.T("bonus.careful"));
            if (rain) tags.Add(Lang.T("bonus.rain"));
            else if (night) tags.Add(Lang.T("bonus.night"));
            if (streak >= PayRules.StreakThreshold) tags.Add(Lang.T("bonus.streak"));

            return new JobResult
            {
                Fare = pay.Fare,
                Tip = pay.Tip,
                Total = pay.Total,
                Stars = RatingRules.QualityToStars(quality),
                Miles = _miles,
                BonusLabel = tags.Count > 0 ? string.Join(", ", tags.ToArray()) : ""
            };
        }

        public int ComputePartialPay(JobContext ctx)
        {
            if (_customerHurtByPlayer || _startDistToDropoff <= 1.0) return 0;
            Ped ped = Game.Player.Character;
            if (ped == null || !ped.Exists()) return 0;
            Vector3 drop = new Vector3(_dropoff.X, _dropoff.Y, _dropoff.Z);
            double done = Math.Max(0.0, _startDistToDropoff - ped.Position.DistanceTo(drop));
            return PayRules.ComputePartial(_fareEstimate, done, _startDistToDropoff);
        }

        public void Cleanup(JobContext ctx)
        {
            _bagReq.Cancel();
            _custReq.Cancel();
            _animReq.Cancel();
            if (_bag != null) { ctx.Registry.Despawn(_bag); _bag = null; }
            SendCustomerAway(ctx);
        }
    }
}
