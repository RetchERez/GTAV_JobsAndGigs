// Jobs & Gigs: Taxi / Rideshare job ("Strangr", design 8.2).
// Handles both phone requests (1-2 passengers) and street hails, vehicle suitability checks,
// Hurry vs Relaxed passenger moods, 4 Hz comfort checks, bail-out at 0.2, and rare fare dodgers.
using System;
using System.Collections.Generic;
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
    public sealed class TaxiJob : IJob, IJobDetails, ISafetyTimeout
    {
        private const int WalkStuckMs = 8000;   // walking over without getting 2 m closer for this long: they can't reach the car
        private const float WalkGainM = 2f;
        private const float PickupApproachDist = 8.0f;
        private const float DropoffArriveDist = 15.0f;
        private const float StoppedSpeedMps = 2.2f;
        private const float HighSpeedMps = 40.23f; // 90 mph
        private const int BoardingBaseMs = 20000;   // plus BoardingPerMetreMs for every metre they have to walk
        private const int BoardingPerMetreMs = 1000;
        private const int AtPickupLimitMs = 180000; // the runner's backstop; TickAtPickup owns the real limit
        private const int DodgerTimeoutMs = 60000;
        private const int PassengerOutMs = 10000;   // out of the car this long mid-ride: go back for them
        private const float CollisionBodyDrop = 50f;
        private const float CollisionMinSpeedMps = 3f;
        private const int GunfireCooldownMs = 3000;
        private const int SpawnTriesMax = 4;
        private const int SpawnRetryMs = 3000;
        private const double SecondsPerMile = 120.0; // ~30 mph, a fair city pace
        // Rockstar's taxi fares: they walk over once the car is within 20 m, get in once it is within (speed / 5 + 4) m and slow,
        // complain after 15 s parked with them aboard, and lose 3% of the tip for every 30 s late. Being late never ends the ride.
        private const float WalkOverDist = 20f;
        private const float WalkOverMaxSpeed = 8f;
        private const float StopRingRadius = 2.5f;   // the blue circle where the car stops
        private const float DropRingRadius = 3.0f;   // the yellow circle at the destination
        private const int StoppedMoanMs = 15000, StoppedMoanAgainMs = 30000;
        private const double LateTipStep = 0.03, LateStepSeconds = 30.0;

        private static readonly string[] PassengerModels =
        {
            "a_m_y_business_01", "a_f_y_business_01", "a_m_y_vinewood_01", "a_f_y_vinewood_02",
            "a_m_m_bevhills_01", "a_f_m_bevhills_02", "a_m_y_hipster_02", "a_f_y_tourist_01"
        };

        private enum PaxLoss { None, Gone, KilledByOther, KilledByPlayer }

        private Vector3 _pickupPos;
        private readonly float _pickupHeading;
        private readonly Stop _dropoff;
        private readonly bool _isStreetHail;
        private readonly bool _isExpress;
        private readonly bool _forceDodger;
        private readonly int _wantedPassengers;
        private readonly TaxiMood _mood;
        private readonly string _offerText;

        private readonly List<Ped> _passengers = new List<Ped>();
        private readonly List<VehicleSeat> _seatScratch = new List<VehicleSeat>();
        private readonly ModelRequest _paxReq = new ModelRequest();

        private bool _boardRetried;
        private Vehicle _car;
        private Vector3? _target;
        private double _miles;
        private double _startDistToDropoff;
        private double _estimatedSeconds;
        private double _driveElapsedSec;
        private double _comfort = 1.0;
        private ComfortBand _lastBand = ComfortBand.Fine;
        private int _fareSoFar;

        // 4 Hz comfort monitors
        private int _lastComfortCheckAt;
        private float _lastBodyHealth = -1f;
        private float _lastCarSpeed;
        private int _airborneMs;
        private int _highSpeedMs;
        private bool _bailOutDemanded;
        private bool _midTripLinePlayed;
        private bool _honkPrompted;
        private int _lastHitPedAt;
        private int _lastGunfireAt;
        private bool _gunfireSeen;

        // Boarding / Dodger state
        private bool _boardingTasked;
        private bool _boardClockRunning;
        private int _boardingStartedAt;
        private int _boardLimitMs = BoardingBaseMs;
        private bool _spawnRequested;
        private int _spawnTries;
        private int _spawnRetryAt;
        private bool _damageWarned;
        private int _damageCheckAt;
        private readonly Stranded _stranded = new Stranded();
        private bool _dodgerActive;
        private int _dodgerStartedAt;
        private int _dodgerStartHealth;
        private bool _dodgerGaveUp;
        private Blip _dodgerBlip;
        private bool _dodgerCaught;
        private bool _dodgerHurt;
        private bool _dodgerEscaped;
        private bool _exitingAtDropoff;
        private int _exitStartedAt;
        private int _lastLeaveTaskAt;

        // A passenger who got out on the way (car flipped or on fire)
        private bool _paxOut;
        private int _paxOutSince;
        private bool _strayMode;
        private int _strayTaskAt;
        private Vector3 _strayBlipAt;

        private readonly JobGuide _guide = new JobGuide();
        private Vector3 _stopRing;      // where the car stops for the pickup (blue circle); zero until the place is known
        private bool _walkingOver;
        private int _walkOverAt;
        private Vector3 _walkOverCar;
        private int _walkCheckAt;       // when the walk-over last got WalkGainM closer
        private float _walkBest;        // the nearest passenger's distance to the car at that moment
        private bool _walkStuck;        // they couldn't walk over: the stranded check takes it from here
        private int _stoppedSince;      // passengers aboard and the car standing short of the destination since then; 0 = moving
        private int _stoppedMoans;
        private int _guideFrom;         // no objective before this time, so it doesn't cover a line just spoken

        /// <summary>How close the car has to stop. More than usual where the passenger can't be right by the road.</summary>
        public float PickupReach { get; private set; } = PickupApproachDist;
        public float DropoffReach { get; private set; } = DropoffArriveDist;
        private Vector3 _dropoffSpot;
        private bool _dropoffResolved;

        public DutyJob Kind { get { return DutyJob.Taxi; } }
        public string BrandName { get { return Lang.T("brand.taxi"); } }
        public string FeedIcon { get { return "CHAR_DEFAULT"; } }
        public bool RequiresVehicle { get { return _car != null && !_dodgerActive; } }
        public Vehicle JobVehicle { get { return _car; } }
        public Vector3? ActiveTarget { get { return _target; } }
        public string OfferSummary { get { return _offerText; } }
        public int FailureStars { get { return _failKey == "job.fail.passenger" ? 1 : 0; } }
        public bool OnTheClock { get { return true; } }
        public string FailKey { get { return _failKey; } }
        private string _failKey;
        private int _meterAt;

        public string StatusLine
        {
            get
            {
                int pct = (int)Math.Round(_comfort * 100.0);
                return Lang.C("taxi.status", "fare", _fareSoFar.ToString("N0", CultureInfo.InvariantCulture), "comfort", pct);
            }
        }

        /// <summary>Phone request constructor (1-2 passengers spawned at pickupPos).</summary>
        public TaxiJob(Vector3 pickupPos, float pickupHeading, string pickupArea, Stop dropoff, Config config, double avgRating, Rng rng, bool forceDodger = false)
        {
            _pickupPos = pickupPos;
            _pickupHeading = pickupHeading;
            _dropoff = dropoff;
            _isStreetHail = false;
            _isExpress = rng.Next(100) < 10;
            _forceDodger = forceDodger;
            _wantedPassengers = config.MaxPassengers >= 2 && rng.Next(4) == 0 ? 2 : 1;
            _mood = _isExpress || rng.Next(100) < 30 ? TaxiMood.Hurry : TaxiMood.Relaxed;

            double estMiles = PayRules.RouteMiles(0, dropoff.Distance2D(pickupPos.X, pickupPos.Y));
            PayRules.Payout est = PayRules.Compute(config.TaxiBase, config.TaxiPerMile, estMiles,
                config.PayScale, config.TaxiMaxTip, 0.85, RatingRules.HasHighRatingBonus(avgRating), 0, _isExpress);
            _fareSoFar = est.Fare;
            string offerKey = _isExpress ? "taxi.offer.express" : "taxi.offer";
            _offerText = Lang.C(offerKey, "area", string.IsNullOrEmpty(pickupArea) ? Places.Area(dropoff) : pickupArea,
                "est", est.Total.ToString("N0", CultureInfo.InvariantCulture)) + " (" + Lang.Miles(estMiles) + ")";
        }

        /// <summary>Street hail constructor (takes over an existing ambient ped already tracked in Registry).</summary>
        public TaxiJob(Ped hailingPed, Stop dropoff, Config config, Rng rng, bool forceDodger = false)
        {
            _pickupPos = hailingPed.Position;
            _pickupHeading = hailingPed.Heading;
            _dropoff = dropoff;
            _isStreetHail = true;
            _forceDodger = forceDodger;
            _wantedPassengers = 1;
            _mood = rng.Next(100) < 30 ? TaxiMood.Hurry : TaxiMood.Relaxed;
            _passengers.Add(hailingPed);
            _offerText = null; // street hail skips phone offer
        }

        /// <summary>The ride's limit is only a safety net (lateness costs tip, never the ride): no "Hurry up".</summary>
        public bool IsSafetyNet(JobState s) { return s == JobState.ToDropoff; }

        public int OnEnterState(JobState state, JobContext ctx)
        {
            Ped player = Game.Player.Character;
            if (state == JobState.ToPickup)
            {
                _target = _pickupPos;
                ctx.Blips.SetStop(_pickupPos, Lang.T("taxi.blip.pickup"), BlipColor.Blue); // a person to collect: blue, with the route
                if (_isStreetHail)
                {
                    // Player already stopped for the street hail: move directly to boarding.
                    return 0;
                }
            }
            else if (state == JobState.AtPickup)
            {
                _boardingTasked = false;
                _boardClockRunning = false;
                _boardingStartedAt = Game.GameTime;
                return AtPickupLimitMs; // the boarding limit itself is enforced inside TickAtPickup
            }
            else if (state == JobState.ToDropoff)
            {
                _dropoffSpot = new Vector3(_dropoff.X, _dropoff.Y, _dropoff.Z);
                _dropoffResolved = false;
                DropoffReach = DropoffArriveDist;
                _target = _dropoffSpot;
                _driveElapsedSec = 0;
                _comfort = 1.0;
                _lastBand = ComfortBand.Fine;
                _airborneMs = 0;
                _highSpeedMs = 0;
                _bailOutDemanded = false;
                _midTripLinePlayed = false;
                _paxOut = false;
                _strayMode = false;
                _lastBodyHealth = _car != null && _car.Exists() ? Function.Call<float>(Hash.GET_VEHICLE_BODY_HEALTH, _car) : 1000f;
                _lastCarSpeed = 0f;

                ctx.Blips.SetStop(_dropoffSpot, Places.Name(_dropoff), BlipColor.Yellow);
                ctx.Picker.Remember(_dropoff.Id);
                _startDistToDropoff = player != null && player.Exists() ? player.Position.DistanceTo(_dropoffSpot) : 800.0;
                _miles = ctx.Blips.RouteMiles;
                // Until the GPS has measured the route, the straight line stands in, so the late clock never starts from a tiny estimate.
                double estMiles = _miles > 0 ? _miles : PayRules.RouteMiles(0, _startDistToDropoff);
                _estimatedSeconds = Math.Max(45.0, estMiles * SecondsPerMile);
                _stoppedSince = 0;
                _stoppedMoans = 0;

                ctx.Bars.ConfigureTwoMoney(Lang.T("bar.fare"), Lang.T("bar.tip"));
                string destLine = _mood == TaxiMood.Hurry
                    ? Lang.C("taxi.dest.hurry", "dest", Places.Label(_dropoff))
                    : Lang.C("taxi.dest.relaxed", "dest", Places.Label(_dropoff));
                Subtitles.Show(destLine, 4500);
                _guideFrom = Game.GameTime + 4600; // the objective follows the passenger's line instead of covering it
                if (_passengers.Count > 0) Voice.Say(_passengers[0], "TAXI_START", "GENERIC_HI");
                // Rockstar's fares have no time limit, so lateness only costs tip. This is just the runner's backstop for a ride that can't go on.
                return (int)Math.Max(900000.0, _estimatedSeconds * 4000.0);
            }
            else if (state == JobState.AtDropoff)
            {
                _dodgerActive = false;
                _dodgerCaught = false;
                _dodgerHurt = false;
                _dodgerEscaped = false;
                _dodgerGaveUp = false;
                _exitingAtDropoff = false;
                return DodgerTimeoutMs + 5000;
            }
            return 0;
        }

        public JobState OnTickState(JobState state, JobContext ctx, double dtSeconds)
        {
            Ped player = Game.Player.Character;
            if (player == null || !player.Exists()) return state;

            if (state == JobState.ToPickup) return TickToPickup(player, ctx);
            if (state == JobState.AtPickup) return TickAtPickup(player, ctx);
            if (state == JobState.ToDropoff) return TickToDropoff(player, ctx, dtSeconds);
            if (state == JobState.AtDropoff) return TickAtDropoff(player, ctx);
            return state;
        }

        private void BeginPassengerModel(JobContext ctx)
        {
            _paxReq.Begin(PassengerModels[(ctx.Rng.Next(PassengerModels.Length) + _spawnTries) % PassengerModels.Length]);
        }

        /// <summary>The model didn't load or the person couldn't be placed: try again shortly with another model. False once out of tries.</summary>
        private bool RetrySpawn(string why)
        {
            _spawnTries++;
            Log.Write("TaxiJob: " + why + " (try " + _spawnTries + " of " + SpawnTriesMax + ")");
            if (_spawnTries >= SpawnTriesMax) return false;
            _spawnRetryAt = Game.GameTime + SpawnRetryMs;
            return true;
        }

        /// <summary>A second passenger stands beside the first on the same ground, never inside a wall or fence.</summary>
        private static Vector3 BesideFirst(Vector3 first)
        {
            Vector3 chest = first + new Vector3(0f, 0f, 1f);
            for (int i = 0; i < 4; i++)
            {
                Vector3 off = i == 0 ? new Vector3(0.9f, 0.4f, 0f) : i == 1 ? new Vector3(-0.9f, -0.4f, 0f) : i == 2 ? new Vector3(0.4f, -0.9f, 0f) : new Vector3(-0.4f, 0.9f, 0f);
                Vector3 c = first + off;
                float z;
                if (!SpotResolver.TryGetGroundZ(c.X, c.Y, first.Z + 1.5f, out z) || Math.Abs(z - first.Z) > 1.0f) continue;
                c.Z = z;
                if (GTA.World.Raycast(chest, c + new Vector3(0f, 0f, 1f), IntersectFlags.Map, null).DidHit) continue;
                return c;
            }
            return first; // they share the spot and step apart
        }

        private JobState TickToPickup(Ped player, JobContext ctx)
        {
            if (_isStreetHail) return JobState.AtPickup;

            float dist = SpotResolver.HorizontalDistance(player.Position, _pickupPos);
            if (Math.Abs(player.Position.Z - _pickupPos.Z) > 8f) dist = Math.Max(dist, 30f); // on a bridge above or below

            // A warning on the way, so a refusal at the kerb never comes out of nowhere.
            int now = Game.GameTime;
            if (!_damageWarned && now - _damageCheckAt >= 1000)
            {
                _damageCheckAt = now;
                Vehicle cur = player.CurrentVehicle;
                if (cur != null && cur.Exists() && cur.Driver == player && VehicleCheck.IsDamagedOrUnsafe(cur))
                {
                    _damageWarned = true;
                    Help.Show(Lang.C("taxi.warnDamaged"), 6000, true);
                }
            }

            // Spawn waiting passenger(s) once player is within 85 m.
            if (!_spawnRequested && _passengers.Count == 0 && SpotResolver.Near(_pickupPos, dist))
            {
                _spawnRequested = true;
                Vector3 foot = OffTheRoad(_pickupPos);
                if (foot.DistanceTo(_pickupPos) > 1f)
                {
                    _pickupPos = foot;
                    _target = foot;
                    ctx.Blips.MoveStop(foot, Lang.T("taxi.blip.pickup"), BlipColor.Blue);
                }
                PickupReach = Roads.Reach(_pickupPos, PickupApproachDist, 20f);
                _stopRing = JobGuide.KerbMark(_pickupPos, PickupReach);
                BeginPassengerModel(ctx);
                return JobState.ToPickup; // the place may have moved, so measure again first
            }
            if (_spawnRequested && _passengers.Count == 0)
            {
                LoadStatus st = _paxReq.Poll();
                if (st == LoadStatus.Idle)
                {
                    if (now - _spawnRetryAt >= 0) BeginPassengerModel(ctx);
                }
                else if (st == LoadStatus.Ready)
                {
                    int toSpawn = Math.Max(0, Math.Min(_wantedPassengers, Registry.MaxPeds - ctx.Registry.PedCount));
                    for (int i = 0; i < toSpawn; i++)
                    {
                        Vector3 spawnPos = i == 0 ? _pickupPos : BesideFirst(_pickupPos);
                        Ped pax = GTA.World.CreatePed(_paxReq.Model, spawnPos, _pickupHeading);
                        if (pax == null || !pax.Exists())
                        {
                            var safeOut = new OutputArgument();
                            Vector3 retryPos = Function.Call<bool>(Hash.GET_SAFE_COORD_FOR_PED, spawnPos.X, spawnPos.Y, spawnPos.Z, true, safeOut, 1)
                                ? safeOut.GetResult<Vector3>()
                                : spawnPos + new Vector3(0f, 0f, 0.5f);
                            pax = GTA.World.CreatePed(_paxReq.Model, retryPos, _pickupHeading);
                        }
                        if (pax != null && pax.Exists())
                        {
                            ctx.Registry.Track(pax, ctx.Registry.PassengersGroup);
                            pax.AlwaysKeepTask = true;
                            Function.Call(Hash.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS, pax, true);
                            _passengers.Add(pax);
                        }
                    }
                    _paxReq.ReleaseModel();
                    if (_passengers.Count == 0 && !RetrySpawn(toSpawn == 0 ? "no room for another person yet" : "could not place the waiting passenger"))
                        return JobState.Interrupted; // no Failed stat: nothing the player did
                }
                else if (st == LoadStatus.Failed)
                {
                    if (!RetrySpawn("passenger model did not load")) return JobState.Interrupted;
                }
            }

            PaxLoss loss = CheckPassengers(player);
            if (loss != PaxLoss.None) return OnPassengerLost(loss, ctx);

            bool quiet = JobGuide.RunnerTalking(null);
            _guide.Show("taxi.obj.pickup", quiet);
            JobGuide.Ring(_stopRing, CoronaKind.Pickup, StopRingRadius, quiet);

            Vector3 to;
            if (_passengers.Count > 0 && !_walkingOver && _stranded.Check(_passengers[0], _pickupPos, player.CurrentVehicle, player.IsInVehicle(), out to))
            {
                MovePassengers(to);
                ctx.Blips.MoveStop(to, Lang.T("taxi.blip.pickup"), BlipColor.Blue);
                return JobState.ToPickup;
            }

            Vehicle car = player.CurrentVehicle;
            if (!player.IsInVehicle() || car == null || !car.Exists() || _passengers.Count == 0)
            {
                if (_walkingOver) WalkBack();
                return JobState.ToPickup; // nobody to pick up yet (still appearing after a quick arrival): wait for them
            }

            float speed = car.Speed;
            WalkOver(car, dist, speed, now);

            // Like the game's own fares: in the blue circle, by the kerb where they wait, or right beside them once they walked over.
            if (speed <= StoppedSpeedMps)
            {
                if (dist <= PickupReach) return JobState.AtPickup;
                if (_stopRing != Vector3.Zero && SpotResolver.WithinTrigger(car.Position, _stopRing, StopRingRadius + 2.5f, 4f)) return JobState.AtPickup;
                float boardReach = speed / 5f + 4f;
                for (int i = 0; i < _passengers.Count; i++)
                    if (SpotResolver.WithinTrigger(_passengers[i].Position, car.Position, boardReach + 1.5f, 3f)) return JobState.AtPickup; // + half a car's width
            }
            // A honk nearby also tells them you're here.
            if (dist <= 22f && speed <= 6.0f && Game.IsControlJustPressed(Control.VehicleHorn))
                return JobState.AtPickup;
            if (!_honkPrompted && dist <= WalkOverDist)
            {
                _honkPrompted = true;
                Help.ShowOnce("taxi.prompt.honk", Lang.C("taxi.prompt.honk"));
            }
            return JobState.ToPickup;
        }

        /// <summary>The waiting passengers walk out to the car once it is close and slowing, and back to their spot if it drives off.</summary>
        private void WalkOver(Vehicle car, float dist, float speed, int now)
        {
            bool near = dist <= WalkOverDist && Math.Abs(car.Position.Z - _pickupPos.Z) < 4f;
            if (_walkingOver && dist > WalkOverDist + 15f) { WalkBack(); return; }
            if (_walkingOver)
            {
                // No path to the car: after 8 s without getting 2 m closer, the stranded check and MovePassengers take over.
                float n = NearestWalker(car);
                if (n < _walkBest - WalkGainM) { _walkBest = n; _walkCheckAt = now; }
                else if (now - _walkCheckAt > WalkStuckMs)
                {
                    _walkingOver = false;
                    _walkStuck = true;
                    Log.Write("Taxi: the passenger couldn't walk over to the car, so the stranded check takes over");
                    return;
                }
            }
            if (_walkStuck || !near || speed > WalkOverMaxSpeed) return;
            if (!_walkingOver) { _walkCheckAt = now; _walkBest = NearestWalker(car); } // a new walk-over starts
            // A fresh order only when the car has moved on a bit since the last one, so they don't stutter.
            if (_walkingOver && (now - _walkOverAt < 3000 || car.Position.DistanceTo(_walkOverCar) < 4f)) return;
            _walkingOver = true;
            _walkOverAt = now;
            _walkOverCar = car.Position;
            for (int i = 0; i < _passengers.Count; i++)
                Function.Call(Hash.TASK_GO_TO_ENTITY, _passengers[i], car, 20000, 3.0f, 1.0f, 0f, 0);
        }

        /// <summary>How far the nearest passenger still on foot is from the car; 0 when nobody is (they are all getting in).</summary>
        private float NearestWalker(Vehicle car)
        {
            float best = float.MaxValue;
            Vector3 c = car.Position;
            for (int i = 0; i < _passengers.Count; i++)
            {
                Ped p = _passengers[i];
                if (p == null || !p.Exists() || p.IsInVehicle()) continue;
                float d = p.Position.DistanceTo(c);
                if (d < best) best = d;
            }
            return best == float.MaxValue ? 0f : best;
        }

        private void WalkBack()
        {
            _walkingOver = false;
            _walkStuck = false;
            for (int i = 0; i < _passengers.Count; i++)
            {
                Vector3 back = _pickupPos + new Vector3(i * 0.9f, i * 0.4f, 0f);
                Function.Call(Hash.TASK_FOLLOW_NAV_MESH_TO_COORD, _passengers[i], back.X, back.Y, back.Z, 1.0f, 30000, 0.5f, 0, 40000f);
            }
        }

        /// <summary>The safety net: nobody could get to them where they were.</summary>
        private void MovePassengers(Vector3 to)
        {
            for (int i = 0; i < _passengers.Count; i++)
            {
                Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, _passengers[i]);
                _passengers[i].Position = to + new Vector3(i * 0.9f, i * 0.4f, 0f);
            }
            _pickupPos = to;
            _target = to;
            PickupReach = Roads.Reach(to, PickupApproachDist, 20f);
            _stopRing = JobGuide.KerbMark(to, PickupReach);
            _walkingOver = false;
            _walkStuck = false;
        }

        /// <summary>Somewhere to wait that isn't in the middle of a lane.</summary>
        private static Vector3 OffTheRoad(Vector3 at)
        {
            Vector3 foot = SpotResolver.ResolveFootSpot(at), lane, kerb;
            float heading;
            if (!Roads.Lane(foot, out lane, out heading) || SpotResolver.HorizontalDistance(foot, lane) > 3.5f) return foot;
            return Roads.Kerb(foot, out kerb, out heading) ? SpotResolver.ResolveFootSpot(kerb) : foot;
        }

        private void TaskBoard(Ped p, VehicleSeat seat, float speed)
        {
            // Seat shuffling allowed: with a door against a wall they get in the other side and slide over, like the game's own taxi fares.
            p.Task.EnterVehicle(_car, seat, -1, speed, EnterVehicleFlags.ResumeIfInterupted); // no task timeout: the game would teleport them in
        }

        private JobState TickAtPickup(Ped player, JobContext ctx)
        {
            if (_passengers.Count == 0) return _boardingTasked ? JobState.Failed : JobState.Interrupted;
            PaxLoss loss = CheckPassengers(player);
            if (loss != PaxLoss.None) return OnPassengerLost(loss, ctx);

            if (!_boardingTasked)
            {
                Vehicle veh;
                VehicleVerdict verdict = VehicleCheck.ForRideshare(player, out veh);
                if (verdict == VehicleVerdict.EmergencyOrMilitary)
                {
                    if (_passengers.Count > 0) Speech.Say(_passengers[0], NpcSpeech.Dismiss);
                    Subtitles.Show(Lang.C("taxi.refuse.cop"), 4000);
                    ReleasePassengersWalkAway(ctx);
                    _failKey = "taxi.refused";
                    return JobState.Failed;
                }
                if (verdict == VehicleVerdict.DamagedOrUnsafe)
                {
                    // The car got wrecked on the way: the ride is off, but it isn't held against the player's record.
                    if (_passengers.Count > 0) Speech.Say(_passengers[0], NpcSpeech.Annoyed);
                    Subtitles.Show(Lang.C("taxi.refuse.damaged"), 4000);
                    ReleasePassengersWalkAway(ctx);
                    return JobState.Interrupted;
                }
                if (verdict != VehicleVerdict.Ok)
                {
                    Help.ShowThisFrame(Lang.C("taxi.needCar"));
                    return JobState.AtPickup;
                }

                _car = veh;
                VehicleCheck.FindFreePassengerSeats(_car, _passengers.Count, _seatScratch, _passengers[0]);
                // Drop extras if player arrived in a 2-door car with only 1 free seat.
                while (_passengers.Count > _seatScratch.Count && _passengers.Count > 1)
                {
                    Ped extra = _passengers[_passengers.Count - 1];
                    _passengers.RemoveAt(_passengers.Count - 1);
                    LetGo(ctx, extra);
                }
                if (_seatScratch.Count == 0)
                {
                    Help.ShowThisFrame(Lang.C("taxi.needCar"));
                    return JobState.AtPickup;
                }

                for (int i = 0; i < _passengers.Count && i < _seatScratch.Count; i++)
                    TaskBoard(_passengers[i], _seatScratch[i], 1.0f);
                _boardingTasked = true;
                _boardClockRunning = false;
                _boardRetried = false;
                Help.Show(Lang.C("taxi.waitBoarding"), 4000, false);
                return JobState.AtPickup;
            }

            // Check if all passengers are inside the car.
            int inCount = 0;
            for (int i = 0; i < _passengers.Count; i++)
                if (_passengers[i].IsInVehicle(_car)) inCount++;
            if (inCount == _passengers.Count) return JobState.ToDropoff;

            int now = Game.GameTime;
            // The clock only starts once the car has stopped: nobody can get into a rolling car.
            if (!_boardClockRunning)
            {
                if (_car == null || !_car.Exists() || _car.Speed >= 1f) return JobState.AtPickup;
                _boardClockRunning = true;
                _boardingStartedAt = now;
                float walk = 0f;
                for (int i = 0; i < _passengers.Count; i++)
                    if (!_passengers[i].IsInVehicle(_car)) walk = Math.Max(walk, _passengers[i].Position.DistanceTo(_car.Position));
                _boardLimitMs = BoardingBaseMs + (int)(walk * BoardingPerMetreMs);
            }

            Vector3 to;
            if (_stranded.Check(_passengers[0], _pickupPos, _car, true, out to, 8000))
            {
                MovePassengers(to);
                _boardRetried = false;
                _boardingStartedAt = now - _boardLimitMs / 2; // asks them again right below
            }

            // Stuck on the way to the door? Ask once more, at a jog.
            if (!_boardRetried && now - _boardingStartedAt >= _boardLimitMs / 2)
            {
                _boardRetried = true;
                for (int i = 0; i < _passengers.Count && i < _seatScratch.Count; i++)
                    if (!_passengers[i].IsInVehicle(_car) && !_passengers[i].IsGettingIntoVehicle)
                        TaskBoard(_passengers[i], _seatScratch[i], 2.0f);
            }

            // Boarding limit: never warp/teleport peds in (design 8.2).
            if (now - _boardingStartedAt >= _boardLimitMs)
            {
                for (int i = 0; i < _passengers.Count; i++)
                    if (_passengers[i].IsGettingIntoVehicle) return JobState.AtPickup; // a door already opening gets to finish

                if (inCount > 0)
                {
                    // Someone made it: the ones who couldn't get round to a door make their own way.
                    for (int i = _passengers.Count - 1; i >= 0; i--)
                    {
                        Ped p = _passengers[i];
                        if (p.IsInVehicle(_car)) continue;
                        _passengers.RemoveAt(i);
                        LetGo(ctx, p);
                    }
                    return JobState.ToDropoff;
                }

                if (_passengers.Count > 0) Speech.Say(_passengers[0], NpcSpeech.Dismiss);
                Subtitles.Show(Lang.C("taxi.forgetIt"), 3500);
                ReleasePassengersWalkAway(ctx);
                _failKey = "taxi.refused";
                return JobState.Failed;
            }

            return JobState.AtPickup;
        }

        private JobState TickToDropoff(Ped player, JobContext ctx, double dtSeconds)
        {
            PaxLoss loss = CheckPassengers(player);
            if (loss != PaxLoss.None) return OnPassengerLost(loss, ctx);
            if (!ctx.HeldByWanted) _driveElapsedSec += dtSeconds; // the police hold the job: the late clock waits

            if (ctx.Blips.RouteMeasured && ctx.Blips.RouteMiles > 0 && !_strayMode)
            {
                _miles = ctx.Blips.RouteMiles;
                _estimatedSeconds = Math.Max(45.0, _miles * SecondsPerMile);
            }

            // If passenger demanded to be let out (comfort <= 0.2), wait for player to slow down, then end with partial pay.
            bool quiet = JobGuide.RunnerTalking(_car) || Game.GameTime < _guideFrom;
            if (_bailOutDemanded)
            {
                _guide.Show("taxi.stopBailOut", quiet);
                if (_car != null && _car.Exists() && _car.Speed <= StoppedSpeedMps)
                {
                    ExitAndReleasePassengers(ctx);
                    return JobState.Interrupted; // pays partial fare, no tip (design 8.2)
                }
                return JobState.ToDropoff;
            }

            // 4 Hz comfort monitor (design 8.2).
            int now = Game.GameTime;
            if (now - _lastComfortCheckAt >= 250)
            {
                int dtMs = _lastComfortCheckAt == 0 ? 250 : Math.Min(1000, now - _lastComfortCheckAt);
                _lastComfortCheckAt = now;
                CheckComfort(player, ctx, dtMs);
            }

            // Update bottom-right FARE + TIP bars.
            if (now - _meterAt >= 250)
            {
                _meterAt = now;
                PayRules.Payout est = CurrentPay(ctx);
                _fareSoFar = est.Fare;
                ctx.Bars.UpdateTwoMoney(est.Fare, est.Tip);
            }

            // Somebody got out on the way (the car rolled or caught fire): no arriving without them.
            if (TickPassengerOut(ctx, now))
            {
                _stoppedSince = 0;
                if (_strayMode) _guide.Show("taxi.obj.pickup", quiet);
                return JobState.ToDropoff;
            }
            _guide.Show(_passengers.Count > 1 ? "taxi.obj.drive2" : "taxi.obj.drive", quiet);
            if (_dropoffResolved) JobGuide.Ring(_dropoffSpot, CoronaKind.Destination, DropRingRadius, quiet);
            if (ctx.HeldByWanted) _stoppedSince = 0; // stopped for the police is not keeping them waiting
            else TickStopped(now);

            // One dry mid-trip subtitle line on longer drives (> 1.2 mi, around halfway) when ride is calm.
            if (!_midTripLinePlayed && _miles >= 1.2 && _comfort >= 0.75 && _startDistToDropoff > 600.0 && _car != null && _car.Exists())
            {
                Vector3 dropPos = new Vector3(_dropoff.X, _dropoff.Y, _dropoff.Z);
                if (_car.Position.DistanceTo(dropPos) <= _startDistToDropoff * 0.55)
                {
                    _midTripLinePlayed = true;
                    string line;
                    if (JobContext.IsRainingNow()) line = Lang.T("taxi.chatter.rain");
                    else if (JobContext.IsNightRushNow()) line = Lang.T("taxi.chatter.night");
                    else line = Lang.T("taxi.chatter." + ((ctx.Rng != null ? ctx.Rng.Next(3) : 0) + 1));
                    Subtitles.Show(line, 4000);
                }
            }

            if (!_dropoffResolved && _car != null && _car.Exists() && SpotResolver.HorizontalDistance(_car.Position, _dropoffSpot) <= 95f)
            {
                _dropoffResolved = true;
                Vector3 snapped = SpotResolver.ResolveGroundSpot(_dropoffSpot, true);
                DropoffReach = Roads.Reach(snapped, DropoffArriveDist, 40f);
                if (snapped.DistanceTo(_dropoffSpot) > 0.3f)
                {
                    _dropoffSpot = snapped;
                    _target = _dropoffSpot;
                    ctx.Blips.MoveStop(_dropoffSpot, Places.Name(_dropoff), BlipColor.Yellow);
                }
            }

            // Stopped by the destination, which always includes its yellow circle (DropoffReach is never less than 15 m).
            if (_car != null && _car.Exists()
                && SpotResolver.WithinTrigger(_car.Position, _dropoffSpot, Math.Max(DropoffReach, DropRingRadius + 2.5f) + 1.0f, 12.0f)
                && _car.Speed <= StoppedSpeedMps)
            {
                if (_mood == TaxiMood.Hurry && _driveElapsedSec <= _estimatedSeconds)
                    _comfort = ComfortRules.Apply(_comfort, _mood, ComfortEvent.ArrivedFast);
                return JobState.AtDropoff;
            }

            return JobState.ToDropoff;
        }

        /// <summary>True while a passenger is out of the car. After PassengerOutMs the marker goes to them and they're asked back in
        /// once the car stops close by; when everyone is back the marker returns to the destination.</summary>
        private bool TickPassengerOut(JobContext ctx, int now)
        {
            if (_car == null || !_car.Exists()) return false;
            Ped outPax = null;
            for (int i = 0; i < _passengers.Count; i++)
                if (!_passengers[i].IsInVehicle(_car)) { outPax = _passengers[i]; break; }

            if (outPax == null)
            {
                _paxOut = false;
                if (_strayMode)
                {
                    _strayMode = false;
                    _target = _dropoffSpot;
                    ctx.Blips.MoveStop(_dropoffSpot, Places.Name(_dropoff), BlipColor.Yellow);
                }
                return false;
            }

            if (!_paxOut) { _paxOut = true; _paxOutSince = now; }
            if (!_strayMode && now - _paxOutSince >= PassengerOutMs)
            {
                _strayMode = true;
                _strayTaskAt = now - 10000;
                _strayBlipAt = outPax.Position;
                _target = _strayBlipAt;
                ctx.Blips.MoveStop(_strayBlipAt, Lang.T("taxi.blip.pickup"), BlipColor.Blue);
                Help.Show(Lang.C("taxi.paxOut"), 6000, true);
            }
            if (_strayMode)
            {
                if (outPax.Position.DistanceTo(_strayBlipAt) > 6f)
                {
                    _strayBlipAt = outPax.Position;
                    _target = _strayBlipAt;
                    ctx.Blips.MoveStop(_strayBlipAt, Lang.T("taxi.blip.pickup"), BlipColor.Blue);
                }
                if (_car.Speed < 1f && !outPax.IsGettingIntoVehicle && now - _strayTaskAt >= 6000
                    && outPax.Position.DistanceTo(_car.Position) <= 25f && !_car.IsOnFire)
                {
                    _strayTaskAt = now;
                    VehicleCheck.FindFreePassengerSeats(_car, 1, _seatScratch, outPax);
                    if (_seatScratch.Count > 0) TaskBoard(outPax, _seatScratch[0], 2.0f);
                }
            }
            return true;
        }

        /// <summary>Parked with the passengers aboard, short of the destination: they complain after 15 s and every 30 s after that.
        /// Never a fail; the waiting only shows in the tip, through the late clock.</summary>
        private void TickStopped(int now)
        {
            bool standing = _car != null && _car.Exists() && _car.Speed < 0.5f && !_bailOutDemanded && _passengers.Count > 0
                && SpotResolver.HorizontalDistance(_car.Position, _dropoffSpot) > DropoffReach + 1.0f;
            if (!standing)
            {
                if (_car == null || !_car.Exists() || _car.Speed > 3f) { _stoppedSince = 0; _stoppedMoans = 0; }
                return;
            }
            if (_stoppedSince == 0) { _stoppedSince = now; return; }
            if (now - _stoppedSince < StoppedMoanMs + _stoppedMoans * StoppedMoanAgainMs) return;
            Voice.Say(_passengers[0], "TAXI_STOPPED", "GENERIC_INSULT_MED");
            if (_stoppedMoans == 0) Objective.Repeat(); // where they want to go, once more
            _stoppedMoans++;
        }

        /// <summary>Rockstar's late rule: 3% off the tip for every 30 s past the expected drive. A passenger in no rush allows half as long again.
        /// Only the tip shrinks, never the fare, and the ride never ends for it.</summary>
        private double LateShare()
        {
            double grace = _mood == TaxiMood.Hurry ? _estimatedSeconds : _estimatedSeconds * 1.5;
            double over = _driveElapsedSec - grace;
            if (over <= 0) return 1.0;
            return Math.Max(0.0, 1.0 - LateTipStep * Math.Floor(over / LateStepSeconds));
        }

        /// <summary>The bars and the final pay use this same sum. Someone who tried to run off leaves no tip.
        /// The tip follows comfort (knocks and damage) and lateness; the stars follow comfort only.</summary>
        private PayRules.Payout CurrentPay(JobContext ctx)
        {
            return PayRules.Compute(ctx.Config.TaxiBase, ctx.Config.TaxiPerMile, _miles,
                ctx.Config.PayScale, _dodgerActive || _dodgerCaught ? 0 : ctx.Config.TaxiMaxTip, _comfort * LateShare(),
                RatingRules.HasHighRatingBonus(ctx.RatingFor(Kind)), ctx.StreakWithThisJob,
                JobContext.IsRainingNow() || JobContext.IsNightRushNow() || _isExpress);
        }

        private void CheckComfort(Ped player, JobContext ctx, int dtMs)
        {
            if (_car == null || !_car.Exists()) return;

            // A real knock while driving, not traffic tapping a car that's waiting at the lights.
            float body = Function.Call<float>(Hash.GET_VEHICLE_BODY_HEALTH, _car);
            float speed = _car.Speed;
            if (_lastBodyHealth >= 0 && _lastBodyHealth - body >= CollisionBodyDrop && Math.Max(speed, _lastCarSpeed) > CollisionMinSpeedMps
                && !ApplyComfort(ComfortEvent.Collision, ctx) && _passengers.Count > 0)
                Voice.Say(_passengers[0], "CRASH_GENERIC", "GENERIC_SHOCKED_MED"); // a bump with no change of mood still gets a word
            _lastBodyHealth = body;
            _lastCarSpeed = speed;

            bool inAir = _car.IsInAir && !Function.Call<bool>(Hash.IS_VEHICLE_ON_ALL_WHEELS, _car);
            if (inAir)
            {
                _airborneMs += dtMs;
                if (_airborneMs >= 500)
                {
                    _airborneMs = 0;
                    ApplyComfort(ComfortEvent.Airborne, ctx);
                }
            }
            else _airborneMs = 0;

            // One burst of gunfire is one scare, not four a second.
            int now = Game.GameTime;
            if (Function.Call<bool>(Hash.IS_PED_SHOOTING, player) && (!_gunfireSeen || now - _lastGunfireAt >= GunfireCooldownMs))
            {
                _gunfireSeen = true;
                _lastGunfireAt = now;
                ApplyComfort(ComfortEvent.Gunfire, ctx);
            }

            // Detect hitting a pedestrian with the car (3 s cooldown so one impact doesn't double-count).
            if (now - _lastHitPedAt >= 3000 && speed > 2.0f)
            {
                Ped[] near = GTA.World.GetNearbyPeds(_car.Position, 7.0f);
                for (int i = 0; i < near.Length; i++)
                {
                    Ped p = near[i];
                    if (p == null || !p.Exists() || p == player || p.IsPlayer || p.IsInVehicle(_car)) continue;
                    if (Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, p, _car, true))
                    {
                        Function.Call(Hash.CLEAR_ENTITY_LAST_DAMAGE_ENTITY, p);
                        _lastHitPedAt = now;
                        ApplyComfort(ComfortEvent.HitPed, ctx);
                        break;
                    }
                }
            }

            if (speed >= HighSpeedMps)
            {
                _highSpeedMs += dtMs;
                if (_highSpeedMs >= 10000)
                {
                    _highSpeedMs = 0;
                    ApplyComfort(ComfortEvent.HighSpeed10s, ctx);
                }
            }
            else _highSpeedMs = 0;
        }

        /// <summary>True when the passenger's mood changed and they said so.</summary>
        private bool ApplyComfort(ComfortEvent ev, JobContext ctx)
        {
            _comfort = ComfortRules.Apply(_comfort, _mood, ev);
            ComfortBand band = ComfortRules.Band(_comfort);
            if (band == _lastBand) return false;
            {
                _lastBand = band;
                int idx = (ctx.Rng != null ? ctx.Rng.Next(2) : 0) + 1;
                Ped speaker = _passengers.Count > 0 ? _passengers[0] : null;
                if (band == ComfortBand.Mild)
                {
                    Speech.Say(speaker, NpcSpeech.Annoyed);
                    Subtitles.Show(Lang.C("taxi.react.mild." + idx), 3500);
                }
                else if (band == ComfortBand.Strong)
                {
                    Speech.Say(speaker, NpcSpeech.Scared);
                    Subtitles.Show(Lang.C("taxi.react.strong." + idx), 3500);
                }
                else if (band == ComfortBand.BailOut)
                {
                    _bailOutDemanded = true;
                    Speech.Say(speaker, NpcSpeech.Panic);
                    Subtitles.Show(Lang.C("taxi.react.bailout"), 4500);
                }
            }
            return true;
        }

        private JobState TickAtDropoff(Ped player, JobContext ctx)
        {
            if (_exitingAtDropoff)
            {
                // Wait until passengers step out onto the curb before paying. Anyone still sitting there is only let go once the car has stopped.
                int now = Game.GameTime;
                bool carOk = _car != null && _car.Exists();
                bool anyStillIn = false;
                for (int i = 0; i < _passengers.Count; i++)
                {
                    Ped p = _passengers[i];
                    if (p != null && p.Exists() && carOk && p.IsInVehicle(_car))
                    {
                        anyStillIn = true;
                        break;
                    }
                }
                if (!anyStillIn || !carOk)
                {
                    ReleasePassengersOnly(ctx);
                    return JobState.Done;
                }
                if (now - _exitStartedAt >= 2000 && _car.Speed < 0.5f)
                {
                    if (now - _exitStartedAt >= 6000)
                    {
                        ReleasePassengersOnly(ctx); // they get out and walk off on their own
                        return JobState.Done;
                    }
                    if (now - _lastLeaveTaskAt >= 2000)
                    {
                        _lastLeaveTaskAt = now;
                        for (int i = 0; i < _passengers.Count; i++)
                        {
                            Ped p = _passengers[i];
                            if (p != null && p.Exists() && p.IsInVehicle(_car) && !p.IsDead)
                                Function.Call(Hash.TASK_LEAVE_VEHICLE, p, _car, 0);
                        }
                    }
                }
                return JobState.AtDropoff;
            }

            if (!_dodgerActive)
            {
                bool shouldDodge = (_isStreetHail && ctx.Rng.Next(100) < ctx.Config.FareDodgeChance) || _forceDodger;
                if (shouldDodge && _passengers.Count > 0 && _passengers[0] != null && _passengers[0].Exists() && !_passengers[0].IsDead)
                {
                    Ped runner = _passengers[0];
                    _dodgerActive = true;
                    _dodgerStartedAt = Game.GameTime;
                    _dodgerStartHealth = runner.Health; // an ambient fare may already be a little hurt
                    Function.Call(Hash.CLEAR_ENTITY_LAST_DAMAGE_ENTITY, runner);
                    if (_car != null && _car.Exists() && runner.IsInVehicle(_car))
                        TaskSeq.LeaveThenFlee(runner, _car, player);
                    else
                        Function.Call(Hash.TASK_SMART_FLEE_PED, runner, player, 250f, -1, true, false);
                    ctx.Blips.Clear();
                    ClearDodgerBlip();
                    _dodgerBlip = runner.AddBlip();
                    if (_dodgerBlip != null && _dodgerBlip.Exists())
                    {
                        _dodgerBlip.Color = BlipColor.Red;
                        _dodgerBlip.Scale = 0.85f;
                        _dodgerBlip.Name = Lang.T("taxi.blip.dodger");
                    }
                    Notifier.Post(FeedIcon, BrandName, Lang.C("taxi.dodger.subject"), Lang.C("taxi.dodger.ran"));
                    Subtitles.Show(Lang.C("taxi.dodger.sub"), 3500);
                    _guideFrom = Game.GameTime + 3600;
                    return JobState.AtDropoff;
                }

                // Normal arrival: passenger thanks/says bye, steps out of the car, then payout triggers cleanly.
                if (_passengers.Count > 0)
                {
                    if (_comfort >= 0.5) Voice.Say(_passengers[0], "TAXI_GOOD", "GENERIC_THANKS");
                    else if (_comfort >= 0.35) Voice.Say(_passengers[0], "GENERIC_BYE", null);
                    else Voice.Say(_passengers[0], "GENERIC_INSULT_MED", "GENERIC_BYE");
                }
                for (int i = 0; i < _passengers.Count; i++)
                {
                    Ped p = _passengers[i];
                    if (p != null && p.Exists() && _car != null && _car.Exists() && p.IsInVehicle(_car))
                        Function.Call(Hash.TASK_LEAVE_VEHICLE, p, _car, 0);
                }
                _exitingAtDropoff = true;
                _exitStartedAt = Game.GameTime;
                _lastLeaveTaskAt = _exitStartedAt;
                return JobState.AtDropoff;
            }

            // Fare dodger chase (60 s to catch on foot; hurting them = no pay).
            ctx.Bars.UpdateTwoMoney(_fareSoFar, 0);
            _guide.Show("taxi.obj.dodger", Game.Player.WantedLevel > 0 || Game.GameTime < _guideFrom);
            Ped dodger = _passengers.Count > 0 ? _passengers[0] : null;
            if (dodger == null || !dodger.Exists())
            {
                _dodgerEscaped = true;
                _failKey = "taxi.dodger.escaped";
                return JobState.Failed;
            }
            bool hurt = dodger.IsDead || dodger.Health < _dodgerStartHealth - 5;
            if (hurt && HarmedByPlayer(dodger, player))
            {
                _dodgerHurt = true;
                _failKey = "taxi.dodger.hurt";
                return JobState.Failed;
            }
            if (dodger.IsDead)
            {
                // Run over by traffic or caught in someone else's fight: nothing the player did.
                Notifier.Post(FeedIcon, BrandName, Lang.T("job.subject.ended"), Lang.C("taxi.passengerLost"));
                ReleasePassengersOnly(ctx);
                return JobState.Interrupted;
            }
            int t = Game.GameTime;
            // Tripped, clipped or knocked down: they give up and wait with their hands up.
            if (!_dodgerGaveUp && (hurt || dodger.IsRagdoll || Function.Call<bool>(Hash.IS_PED_GETTING_UP, dodger)))
            {
                _dodgerGaveUp = true;
                _dodgerStartedAt = t; // a fresh minute to walk over to them
                Function.Call(Hash.TASK_HANDS_UP, dodger, DodgerTimeoutMs, player, -1, true);
            }
            float reach = _dodgerGaveUp ? 8.0f : 3.0f;
            if ((!player.IsInVehicle() || _dodgerGaveUp) && player.Position.DistanceTo(dodger.Position) <= reach)
            {
                _dodgerCaught = true;
                Speech.Say(dodger, NpcSpeech.Annoyed);
                Subtitles.Show(Lang.C("taxi.dodger.caught"), 3500);
                ReleasePassengersWalkAway(ctx); // the runner and anyone who rode with them
                return JobState.Done;
            }
            if (t - _dodgerStartedAt >= DodgerTimeoutMs)
            {
                _dodgerEscaped = true;
                _failKey = "taxi.dodger.escaped";
                ReleasePassengersWalkAway(ctx);
                return JobState.Failed;
            }
            return JobState.AtDropoff;
        }

        /// <summary>Damaged by the player or by a car the player drives.</summary>
        private bool HarmedByPlayer(Ped p, Ped player)
        {
            if (Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, p, player, true)) return true;
            if (_car != null && _car.Exists() && Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, p, _car, true)) return true;
            Vehicle v = player.CurrentVehicle ?? player.LastVehicle;
            return v != null && v != _car && v.Exists() && Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, p, v, true);
        }

        private PaxLoss CheckPassengers(Ped player)
        {
            for (int i = 0; i < _passengers.Count; i++)
            {
                Ped p = _passengers[i];
                if (p != null && p.Exists() && !p.IsDead) continue;
                if (p == null || !p.Exists()) return PaxLoss.Gone;
                return HarmedByPlayer(p, player) ? PaxLoss.KilledByPlayer : PaxLoss.KilledByOther;
            }
            return PaxLoss.None;
        }

        /// <summary>The player's doing fails the ride; anything else ends it with no mark against them.</summary>
        private JobState OnPassengerLost(PaxLoss loss, JobContext ctx)
        {
            if (loss == PaxLoss.KilledByPlayer)
            {
                _failKey = "job.fail.passenger";
                return JobState.Failed;
            }
            if (loss == PaxLoss.KilledByOther)
                Notifier.Post(FeedIcon, BrandName, Lang.T("job.subject.ended"), Lang.C("taxi.passengerLost"));
            Log.Write("TaxiJob: passenger " + (loss == PaxLoss.Gone ? "no longer exists" : "killed by someone else") + "; ending as Interrupted");
            return JobState.Interrupted;
        }

        /// <summary>Hands a person back to the world: they react normally again, get out if they're still sitting, and walk off.</summary>
        private void LetGo(JobContext ctx, Ped p)
        {
            if (p == null) return;
            if (p.Exists())
            {
                Function.Call(Hash.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS, p, false);
                if (!p.IsDead)
                {
                    Vehicle in_ = p.IsInVehicle() ? p.CurrentVehicle : null;
                    if (in_ != null && in_.Exists()) TaskSeq.LeaveThenWander(p, in_);
                    else Function.Call(Hash.TASK_WANDER_STANDARD, p, 10.0f, 10);
                }
            }
            ctx.Registry.Release(p);
        }

        private void ReleasePassengersWalkAway(JobContext ctx)
        {
            for (int i = 0; i < _passengers.Count; i++) LetGo(ctx, _passengers[i]);
            _passengers.Clear();
        }

        private void ReleasePassengersOnly(JobContext ctx)
        {
            ReleasePassengersWalkAway(ctx);
        }

        private void ExitAndReleasePassengers(JobContext ctx)
        {
            ReleasePassengersWalkAway(ctx);
        }

        public void OnWantedLevel(JobContext ctx, int wantedLevel)
        {
            // Only react if a passenger is actually seated inside the car (never during ToPickup / empty car).
            if (_car == null || !_car.Exists()) return;
            for (int i = 0; i < _passengers.Count; i++)
            {
                Ped p = _passengers[i];
                if (p != null && p.Exists() && p.IsInVehicle(_car))
                {
                    ApplyComfort(ComfortEvent.WantedGained, ctx);
                    return;
                }
            }
        }

        public JobResult BuildCompletionResult(JobContext ctx)
        {
            bool rain = JobContext.IsRainingNow();
            bool night = JobContext.IsNightRushNow();
            int streak = ctx.StreakWithThisJob;

            PayRules.Payout pay = CurrentPay(ctx);

            if (_dodgerCaught) // no tip, no rating, so no bonuses to list either
                return new JobResult { Fare = pay.Fare, Total = pay.Total, Miles = _miles, Summary = Lang.C("taxi.dodger.paid", "fare", pay.Fare.ToString("N0", CultureInfo.InvariantCulture)) };

            var tags = new List<string>(6);
            if (_isExpress) tags.Add(Lang.T("bonus.express"));
            if (_comfort >= 0.90) tags.Add(Lang.T("bonus.smoothRide"));
            if (_mood == TaxiMood.Hurry && _driveElapsedSec <= _estimatedSeconds) tags.Add(Lang.T("bonus.punctual"));
            if (rain) tags.Add(Lang.T("bonus.rain"));
            else if (night) tags.Add(Lang.T("bonus.night"));
            if (streak >= PayRules.StreakThreshold) tags.Add(Lang.T("bonus.streak"));

            return new JobResult
            {
                Fare = pay.Fare,
                Tip = pay.Tip,
                Total = pay.Total,
                Stars = RatingRules.QualityToStars(_comfort),
                Miles = _miles,
                BonusLabel = tags.Count > 0 ? string.Join(", ", tags.ToArray()) : ""
            };
        }

        public int ComputePartialPay(JobContext ctx)
        {
            if (_dodgerHurt || _dodgerEscaped || _startDistToDropoff <= 1.0) return 0;
            Ped player = Game.Player.Character;
            if (player == null || !player.Exists()) return 0;
            Vector3 drop = new Vector3(_dropoff.X, _dropoff.Y, _dropoff.Z);
            double done = Math.Max(0.0, _startDistToDropoff - player.Position.DistanceTo(drop));
            return PayRules.ComputePartial(_fareSoFar, done, _startDistToDropoff);
        }

        private void ClearDodgerBlip()
        {
            if (_dodgerBlip != null && _dodgerBlip.Exists()) _dodgerBlip.Delete();
            _dodgerBlip = null;
        }

        public void Cleanup(JobContext ctx)
        {
            ClearDodgerBlip();
            _paxReq.Cancel();
            ExitAndReleasePassengers(ctx);
        }
    }

    /// <summary>Two tasks in a row for one ped, built with the game's own task sequences.
    /// Called once per event (never per tick); the sequence is freed straight after it is handed over.</summary>
    internal static class TaskSeq
    {
        private static int Open()
        {
            var seq = new OutputArgument();
            Function.Call(Hash.OPEN_SEQUENCE_TASK, seq);
            return seq.GetResult<int>();
        }

        private static void Run(int seq, Ped p)
        {
            Function.Call(Hash.CLOSE_SEQUENCE_TASK, seq);
            Function.Call(Hash.TASK_PERFORM_SEQUENCE, p, seq);
            Function.Call(Hash.CLEAR_SEQUENCE_TASK, new OutputArgument(seq));
        }

        /// <summary>Gets out (once the vehicle stops) and then walks off.</summary>
        public static void LeaveThenWander(Ped p, Vehicle v)
        {
            int seq = Open();
            Function.Call(Hash.TASK_LEAVE_VEHICLE, 0, v, 0);
            Function.Call(Hash.TASK_WANDER_STANDARD, 0, 10.0f, 10);
            Run(seq, p);
        }

        /// <summary>Jumps out and runs from someone.</summary>
        public static void LeaveThenFlee(Ped p, Vehicle v, Ped from)
        {
            int seq = Open();
            Function.Call(Hash.TASK_LEAVE_VEHICLE, 0, v, 256);
            Function.Call(Hash.TASK_SMART_FLEE_PED, 0, from, 250f, -1, true, false);
            Run(seq, p);
        }

        /// <summary>Turns to face someone, then waves at them until told otherwise (full body, standing still).</summary>
        public static void FaceThenLoopAnim(Ped p, Entity face, string dict, string anim)
        {
            int seq = Open();
            Function.Call(Hash.TASK_TURN_PED_TO_FACE_ENTITY, 0, face, 1000);
            Function.Call(Hash.TASK_PLAY_ANIM, 0, dict, anim, 4.0f, -4.0f, -1, 1, 0.0f, false, false, false);
            Run(seq, p);
        }
    }

    /// <summary>The bottom-of-screen objective and the ground circles for one job, Rockstar style.
    /// Quiet while the runner shows its own line instead (wanted, or out of the work vehicle). The text is built once per line, not every tick.</summary>
    internal sealed class JobGuide
    {
        private string _key, _text;

        /// <summary>True while the runner is telling the player to lose the cops or get back in. needs: the vehicle the job is done in, or null.</summary>
        public static bool RunnerTalking(Vehicle needs)
        {
            if (Game.Player.WantedLevel > 0) return true;
            if (needs == null || !needs.Exists()) return false;
            Ped p = Game.Player.Character;
            return p != null && p.Exists() && !p.IsInVehicle(needs);
        }

        /// <summary>Call every tick with the line for the current step; Objective prints each new line once.</summary>
        public void Show(string key, bool quiet)
        {
            if (quiet || key == null) return;
            if (!string.Equals(key, _key, StringComparison.Ordinal))
            {
                _key = key;
                _text = Lang.C(key);
            }
            Objective.Show(_text);
        }

        /// <summary>Call every tick. Nothing while quiet or before the place is known.</summary>
        public static void Ring(Vector3 ground, CoronaKind kind, float radius, bool quiet)
        {
            if (!quiet && ground != Vector3.Zero) Corona.Draw(ground, kind, radius);
        }

        /// <summary>Where a car stops for someone waiting on the pavement: the roadside beside them, on the ground. Called once per place.</summary>
        public static Vector3 KerbMark(Vector3 foot, float within)
        {
            Vector3 k;
            float h, z;
            if (!Roads.Kerb(foot, out k, out h, within, 4f)) return foot;
            if (SpotResolver.TryGetGroundZ(k.X, k.Y, k.Z + 2f, out z) && Math.Abs(z - k.Z) < 3f) k.Z = z;
            return k;
        }
    }

    /// <summary>The game's own speech contexts on a ped's own voice (TAXI_START, TAXI_STOPPED, CRASH_GENERIC...),
    /// with a generic line for voices that lack the first. Follows the NPC voices setting like Speech does.</summary>
    internal static class Voice
    {
        public static void Say(Ped ped, string context, string fallback)
        {
            if (!Speech.Enabled()) return;
            if (ped == null || !ped.Exists() || ped.IsDead || ped.IsPlayer) return;
            try
            {
                if (ped.IsAnySpeechPlaying) return;
                string line = context;
                if (fallback != null && !Function.Call<bool>(Hash.DOES_CONTEXT_EXIST_FOR_THIS_PED, ped, context, false)) line = fallback;
                // Someone in the car is heard clearly over the engine, the way the game plays its own taxi fares.
                ped.PlayAmbientSpeech(line, ped.IsInVehicle() ? SpeechModifier.ForceFrontend : SpeechModifier.ForceNormal);
            }
            catch
            {
                // Never let ambient speech errors interrupt gameplay.
            }
        }
    }
}
