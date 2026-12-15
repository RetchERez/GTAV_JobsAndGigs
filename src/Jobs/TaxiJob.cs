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
    public sealed class TaxiJob : IJob, IJobDetails
    {
        private const float PickupApproachDist = 8.0f;
        private const float DropoffArriveDist = 15.0f;
        private const float StoppedSpeedMps = 2.2f;
        private const float HighSpeedMps = 40.23f; // 90 mph
        private const int BoardingTimeoutMs = 20000;
        private const int DodgerTimeoutMs = 60000;

        private static readonly string[] PassengerModels =
        {
            "a_m_y_business_01", "a_f_y_business_01", "a_m_y_vinewood_01", "a_f_y_vinewood_02",
            "a_m_m_bevhills_01", "a_f_m_bevhills_02", "a_m_y_hipster_02", "a_f_y_tourist_01"
        };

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
        private int _airborneMs;
        private int _highSpeedMs;
        private bool _bailOutDemanded;
        private bool _midTripLinePlayed;
        private bool _honkPrompted;
        private int _lastHitPedAt;

        // Boarding / Dodger state
        private bool _boardingTasked;
        private int _boardingStartedAt;
        private bool _spawnRequested;
        private readonly Stranded _stranded = new Stranded();
        private bool _dodgerActive;
        private int _dodgerStartedAt;
        private Blip _dodgerBlip;
        private bool _dodgerCaught;
        private bool _dodgerHurt;
        private bool _dodgerEscaped;
        private bool _exitingAtDropoff;
        private int _exitStartedAt;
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

        public int OnEnterState(JobState state, JobContext ctx)
        {
            Ped player = Game.Player.Character;
            if (state == JobState.ToPickup)
            {
                _target = _pickupPos;
                ctx.Blips.SetStop(_pickupPos, Lang.T("taxi.blip.pickup"), BlipColor.Yellow);
                if (_isStreetHail)
                {
                    // Player already stopped for the street hail: move directly to boarding.
                    return 0;
                }
            }
            else if (state == JobState.AtPickup)
            {
                _boardingTasked = false;
                _boardingStartedAt = Game.GameTime;
                return BoardingTimeoutMs + 5000; // BoardingTimeoutMs enforced cleanly inside TickAtPickup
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
                _lastBodyHealth = _car != null && _car.Exists() ? Function.Call<float>(Hash.GET_VEHICLE_BODY_HEALTH, _car) : 1000f;

                ctx.Blips.SetStop(_dropoffSpot, Places.Name(_dropoff), BlipColor.Yellow);
                ctx.Picker.Remember(_dropoff.Id);
                _startDistToDropoff = player != null && player.Exists() ? player.Position.DistanceTo(_dropoffSpot) : 800.0;
                _miles = ctx.Blips.RouteMiles;
                _estimatedSeconds = Math.Max(45.0, _miles * 80.0); // ~45 mph average city/county pace

                ctx.Bars.ConfigureTwoMoney(Lang.T("bar.fare"), Lang.T("bar.tip"));
                string destLine = _mood == TaxiMood.Hurry
                    ? Lang.C("taxi.dest.hurry", "dest", Places.Label(_dropoff))
                    : Lang.C("taxi.dest.relaxed", "dest", Places.Label(_dropoff));
                Subtitles.Show(destLine, 4500);
                if (_passengers.Count > 0) Speech.Say(_passengers[0], NpcSpeech.Greet);
            }
            else if (state == JobState.AtDropoff)
            {
                _dodgerActive = false;
                _dodgerCaught = false;
                _dodgerHurt = false;
                _dodgerEscaped = false;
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

        private JobState TickToPickup(Ped player, JobContext ctx)
        {
            if (_isStreetHail) return JobState.AtPickup;

            float dist = SpotResolver.HorizontalDistance(player.Position, _pickupPos);
            if (Math.Abs(player.Position.Z - _pickupPos.Z) > 8f) dist = Math.Max(dist, 30f); // on a bridge above or below

            // Spawn waiting passenger(s) once player is within 85 m.
            if (!_spawnRequested && _passengers.Count == 0 && SpotResolver.Near(_pickupPos, dist))
            {
                _spawnRequested = true;
                Vector3 foot = OffTheRoad(_pickupPos);
                if (foot.DistanceTo(_pickupPos) > 1f)
                {
                    _pickupPos = foot;
                    _target = foot;
                    ctx.Blips.MoveStop(foot, Lang.T("taxi.blip.pickup"), BlipColor.Yellow);
                }
                PickupReach = Roads.Reach(_pickupPos, PickupApproachDist, 20f);
                string modelName = PassengerModels[ctx.Rng.Next(PassengerModels.Length)];
                _paxReq.Begin(modelName);
                return JobState.ToPickup; // the place may have moved, so measure again first
            }
            if (_spawnRequested && _passengers.Count == 0)
            {
                LoadStatus st = _paxReq.Poll();
                if (st == LoadStatus.Ready)
                {
                    int toSpawn = Math.Min(_wantedPassengers, Registry.MaxPeds - ctx.Registry.PedCount);
                    for (int i = 0; i < toSpawn; i++)
                    {
                        Vector3 offset = i == 0 ? Vector3.Zero : new Vector3(0.9f, 0.4f, 0f);
                        Vector3 spawnPos = _pickupPos + offset;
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
                    if (_passengers.Count == 0)
                    {
                        Log.Write("TaxiJob: could not spawn waiting passenger at pickup; ending as Interrupted (no Failed stat)");
                        return JobState.Interrupted;
                    }
                }
                else if (st == LoadStatus.Failed)
                {
                    return JobState.Interrupted;
                }
            }

            if (AnyPassengerDeadOrGone()) return JobState.Failed;

            Vector3 to;
            if (_passengers.Count > 0 && _stranded.Check(_passengers[0], _pickupPos, player.CurrentVehicle, player.IsInVehicle(), out to))
            {
                MovePassengers(to);
                ctx.Blips.MoveStop(to, Lang.T("taxi.blip.pickup"), BlipColor.Yellow);
                return JobState.ToPickup;
            }

            // Honk at pickup (within 25 m) announces arrival and triggers boarding cleanly like GTA Online Taxi Work.
            // Nobody to pick up yet (still appearing after a quick arrival): wait for them instead of ending the ride.
            if (player.IsInVehicle() && player.CurrentVehicle != null && dist <= 25f && _passengers.Count > 0)
            {
                if (dist <= PickupReach && player.CurrentVehicle.Speed <= StoppedSpeedMps)
                    return JobState.AtPickup;
                if (dist <= 22f && player.CurrentVehicle.Speed <= 6.0f && Game.IsControlJustPressed(Control.VehicleHorn))
                    return JobState.AtPickup;
                if (!_honkPrompted && dist <= 20f && _passengers.Count > 0)
                {
                    _honkPrompted = true;
                    Help.Show(Lang.C("taxi.prompt.honk"), 4000, false);
                }
            }

            return JobState.ToPickup;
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
        }

        /// <summary>Somewhere to wait that isn't in the middle of a lane.</summary>
        private static Vector3 OffTheRoad(Vector3 at)
        {
            Vector3 foot = SpotResolver.ResolveFootSpot(at), lane, kerb;
            float heading;
            if (!Roads.Lane(foot, out lane, out heading) || SpotResolver.HorizontalDistance(foot, lane) > 3.5f) return foot;
            return Roads.Kerb(foot, out kerb, out heading) ? SpotResolver.ResolveFootSpot(kerb) : foot;
        }

        private JobState TickAtPickup(Ped player, JobContext ctx)
        {
            if (_passengers.Count == 0) return _boardingTasked ? JobState.Failed : JobState.Interrupted;
            if (AnyPassengerDeadOrGone()) return JobState.Failed;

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
                    if (_passengers.Count > 0) Speech.Say(_passengers[0], NpcSpeech.Annoyed);
                    Subtitles.Show(Lang.C("taxi.refuse.damaged"), 4000);
                    ReleasePassengersWalkAway(ctx);
                    _failKey = "taxi.refused";
                    return JobState.Failed;
                }
                if (verdict != VehicleVerdict.Ok)
                {
                    Help.ShowThisFrame(Lang.C("taxi.needCar"));
                    return JobState.AtPickup;
                }

                _car = veh;
                VehicleCheck.FindFreePassengerSeats(_car, _passengers.Count, _seatScratch);
                if (_seatScratch.Count < _passengers.Count)
                {
                    // Drop extras if player arrived in a 2-door car with only 1 free seat.
                    while (_passengers.Count > _seatScratch.Count && _passengers.Count > 1)
                    {
                        Ped extra = _passengers[_passengers.Count - 1];
                        _passengers.RemoveAt(_passengers.Count - 1);
                        ctx.Registry.Release(extra);
                    }
                }
                if (_seatScratch.Count == 0)
                {
                    Help.ShowThisFrame(Lang.C("taxi.needCar"));
                    return JobState.AtPickup;
                }

                for (int i = 0; i < _passengers.Count && i < _seatScratch.Count; i++)
                {
                    _passengers[i].Task.EnterVehicle(_car, _seatScratch[i], -1, 1.0f, // no task timeout: the game would teleport them in
                        EnterVehicleFlags.ResumeIfInterupted | EnterVehicleFlags.BlockSeatShuffling);
                }
                _boardingTasked = true;
                _boardingStartedAt = Game.GameTime;
                Help.Show(Lang.C("taxi.waitBoarding"), 4000, false);
                return JobState.AtPickup;
            }

            // Check if all passengers are inside the car.
            bool allIn = true;
            for (int i = 0; i < _passengers.Count; i++)
                if (!_passengers[i].IsInVehicle(_car)) { allIn = false; break; }
            if (allIn) return JobState.ToDropoff;

            Vector3 to;
            if (_stranded.Check(_passengers[0], _pickupPos, _car, true, out to, 8000))
            {
                MovePassengers(to);
                _boardRetried = false;
                _boardingStartedAt = Game.GameTime - BoardingTimeoutMs / 2; // asks them again right below
            }

            // Stuck on the way to the door? Ask once more, at a jog.
            if (!_boardRetried && Game.GameTime - _boardingStartedAt >= BoardingTimeoutMs / 2)
            {
                _boardRetried = true;
                for (int i = 0; i < _passengers.Count && i < _seatScratch.Count; i++)
                    if (!_passengers[i].IsInVehicle(_car) && !_passengers[i].IsGettingIntoVehicle)
                        _passengers[i].Task.EnterVehicle(_car, _seatScratch[i], -1, 2.0f, EnterVehicleFlags.ResumeIfInterupted | EnterVehicleFlags.BlockSeatShuffling);
            }

            // 20 s boarding timeout: never warp/teleport peds in (design 8.2).
            if (Game.GameTime - _boardingStartedAt >= BoardingTimeoutMs)
            {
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
            if (AnyPassengerDeadOrGone()) return JobState.Failed;
            _driveElapsedSec += dtSeconds;

            if (ctx.Blips.RouteMeasured && ctx.Blips.RouteMiles > 0)
            {
                _miles = ctx.Blips.RouteMiles;
                _estimatedSeconds = Math.Max(45.0, _miles * 80.0);
            }

            // If passenger demanded to be let out (comfort <= 0.2), wait for player to slow down, then end with partial pay.
            if (_bailOutDemanded)
            {
                Help.ShowThisFrame(Lang.C("taxi.stopBailOut"));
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

            if (_car != null && _car.Exists()
                && SpotResolver.WithinTrigger(_car.Position, _dropoffSpot, DropoffReach + 1.0f, 12.0f)
                && _car.Speed <= StoppedSpeedMps)
            {
                if (_mood == TaxiMood.Hurry && _driveElapsedSec <= _estimatedSeconds)
                    _comfort = ComfortRules.Apply(_comfort, _mood, ComfortEvent.ArrivedFast);
                return JobState.AtDropoff;
            }

            return JobState.ToDropoff;
        }

        /// <summary>The bars and the final pay use this same sum. Someone who tried to run off leaves no tip.</summary>
        private PayRules.Payout CurrentPay(JobContext ctx)
        {
            return PayRules.Compute(ctx.Config.TaxiBase, ctx.Config.TaxiPerMile, _miles,
                ctx.Config.PayScale, _dodgerActive || _dodgerCaught ? 0 : ctx.Config.TaxiMaxTip, _comfort,
                RatingRules.HasHighRatingBonus(ctx.RatingFor(Kind)), ctx.StreakWithThisJob,
                JobContext.IsRainingNow() || JobContext.IsNightRushNow() || _isExpress);
        }

        private void CheckComfort(Ped player, JobContext ctx, int dtMs)
        {
            if (_car == null || !_car.Exists()) return;

            float body = Function.Call<float>(Hash.GET_VEHICLE_BODY_HEALTH, _car);
            if (_lastBodyHealth >= 0 && _lastBodyHealth - body >= 25f)
                ApplyComfort(ComfortEvent.Collision, ctx);
            _lastBodyHealth = body;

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

            if (Function.Call<bool>(Hash.IS_PED_SHOOTING, player))
                ApplyComfort(ComfortEvent.Gunfire, ctx);

            // Detect hitting a pedestrian with the car (3 s cooldown so one impact doesn't double-count).
            int now = Game.GameTime;
            if (now - _lastHitPedAt >= 3000 && _car.Speed > 2.0f)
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

            if (_car.Speed >= HighSpeedMps)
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

        private void ApplyComfort(ComfortEvent ev, JobContext ctx)
        {
            _comfort = ComfortRules.Apply(_comfort, _mood, ev);
            ComfortBand band = ComfortRules.Band(_comfort);
            if (band != _lastBand)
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
        }

        private JobState TickAtDropoff(Ped player, JobContext ctx)
        {
            if (_exitingAtDropoff)
            {
                // Wait briefly until passengers finish stepping out onto the curb (or 2.0 s max) before paying.
                bool anyStillIn = false;
                for (int i = 0; i < _passengers.Count; i++)
                {
                    Ped p = _passengers[i];
                    if (p != null && p.Exists() && _car != null && _car.Exists() && p.IsInVehicle(_car))
                    {
                        anyStillIn = true;
                        break;
                    }
                }
                if (!anyStillIn || Game.GameTime - _exitStartedAt >= 2000)
                {
                    ReleasePassengersOnly(ctx);
                    return JobState.Done;
                }
                return JobState.AtDropoff;
            }

            if (!_dodgerActive)
            {
                bool shouldDodge = (_isStreetHail && ctx.Rng.Next(100) < ctx.Config.FareDodgeChance) || _forceDodger;
                if (shouldDodge && _passengers.Count > 0 && _passengers[0] != null && _passengers[0].Exists())
                {
                    Ped runner = _passengers[0];
                    _dodgerActive = true;
                    _dodgerStartedAt = Game.GameTime;
                    if (_car != null && _car.Exists())
                        Function.Call(Hash.TASK_LEAVE_VEHICLE, runner, _car, 256);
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
                    return JobState.AtDropoff;
                }

                // Normal arrival: passenger thanks/says bye, steps out of the car, then payout triggers cleanly.
                if (_passengers.Count > 0)
                    Speech.Say(_passengers[0], _comfort >= 0.5 ? NpcSpeech.Thanks : NpcSpeech.Bye);
                for (int i = 0; i < _passengers.Count; i++)
                {
                    Ped p = _passengers[i];
                    if (p != null && p.Exists() && _car != null && _car.Exists() && p.IsInVehicle(_car))
                        Function.Call(Hash.TASK_LEAVE_VEHICLE, p, _car, 0);
                }
                _exitingAtDropoff = true;
                _exitStartedAt = Game.GameTime;
                return JobState.AtDropoff;
            }

            // Fare dodger chase (60 s to catch on foot; hurting them = no pay).
            ctx.Bars.UpdateTwoMoney(_fareSoFar, 0);
            Ped dodger = _passengers.Count > 0 ? _passengers[0] : null;
            if (dodger == null || !dodger.Exists())
            {
                _dodgerEscaped = true;
                _failKey = "taxi.dodger.escaped";
                return JobState.Failed;
            }
            if (dodger.IsDead || dodger.Health < dodger.MaxHealth - 5)
            {
                _dodgerHurt = true;
                _failKey = "taxi.dodger.hurt";
                return JobState.Failed;
            }
            if (!player.IsInVehicle() && player.Position.DistanceTo(dodger.Position) <= 3.0f)
            {
                _dodgerCaught = true;
                Speech.Say(dodger, NpcSpeech.Annoyed);
                Subtitles.Show(Lang.C("taxi.dodger.caught"), 3500);
                ReleasePassengersWalkAway(ctx); // the runner and anyone who rode with them
                return JobState.Done;
            }
            if (Game.GameTime - _dodgerStartedAt >= DodgerTimeoutMs)
            {
                _dodgerEscaped = true;
                _failKey = "taxi.dodger.escaped";
                ReleasePassengersWalkAway(ctx);
                return JobState.Failed;
            }
            return JobState.AtDropoff;
        }

        private bool AnyPassengerDeadOrGone()
        {
            for (int i = 0; i < _passengers.Count; i++)
                {
                    Ped p = _passengers[i];
                    if (p != null && p.Exists() && !p.IsDead) continue;
                    if (p != null && p.Exists()) _failKey = "job.fail.passenger";
                    return true;
                }
            return false;
        }

        private void ReleasePassengersWalkAway(JobContext ctx)
        {
            for (int i = 0; i < _passengers.Count; i++)
            {
                Ped p = _passengers[i];
                if (p != null && p.Exists())
                {
                    Function.Call(Hash.TASK_WANDER_STANDARD, p, 10.0f, 10);
                    ctx.Registry.Release(p);
                }
            }
            _passengers.Clear();
        }

        private void ReleasePassengersOnly(JobContext ctx)
        {
            for (int i = 0; i < _passengers.Count; i++)
            {
                Ped p = _passengers[i];
                if (p != null && p.Exists()) ctx.Registry.Release(p);
            }
            _passengers.Clear();
        }

        private void ExitAndReleasePassengers(JobContext ctx)
        {
            for (int i = 0; i < _passengers.Count; i++)
            {
                Ped p = _passengers[i];
                if (p != null && p.Exists())
                {
                    if (_car != null && _car.Exists() && p.IsInVehicle(_car))
                        Function.Call(Hash.TASK_LEAVE_VEHICLE, p, _car, 0);
                    ctx.Registry.Release(p);
                }
            }
            _passengers.Clear();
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
}
