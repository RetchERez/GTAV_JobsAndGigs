// Jobs & Gigs: Trucking job from the Port of Los Santos depot (design 8.3).
// Spawns trailer (and optional depot semi truck), monitors real hitching via TrailerWatch,
// cargo condition, jackknife/rollover, tanker gunfire leaks, and delivery-zone unhitching.
// Rockstar's way: the trailer to hitch is blue, the drop-off yellow with a ground corona; lateness lowers the pay
// in steps (late, very late, last chance) the way San Andreas trucking does, and never ends the run by itself.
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
    public sealed class TruckingJob : IJob, IJobDetails, IOwnTimeouts, ISafetyTimeout
    {
        private const float SlowDetachSpeedMps = 1.4f; // ~3 mph
        private const float YardRange = 120f; // the yard has to be loaded before anything can be parked there
        private const int HitchMs = 600000;   // walking to the truck and backing onto a trailer can take a few tries
        private const float CoronaRange = 400f; // the drop-off corona shows from this close, like Rockstar's own drop-offs
        private static readonly string[] BaseSemiModels = { "phantom", "packer", "hauler" };

        private readonly TruckLoadOffer _load;
        private readonly Vector3 _truckSpawnPos;
        private readonly float _truckSpawnHeading;
        private readonly Vector3 _trailerSpawnPos;
        private readonly float _trailerSpawnHeading;

        private readonly ModelRequest _truckReq = new ModelRequest();
        private readonly ModelRequest _trailerReq = new ModelRequest();
        private readonly TrailerWatch _watch;

        private Vehicle _truck;
        private Vehicle _trailer;
        private bool _spawnedDepotTruck;
        private bool _spawnDone;
        private bool _needsTruckSpawn;
        private Vector3 _trailerAt, _truckAt;
        private float _trailerHeading, _truckHeading;
        private int _ring;               // how far out the search for a free strip has got
        private bool _trailerPlaced, _truckPlaced;
        private bool _truckEngaged;
        private bool _farFromYard;       // started from a semi somewhere else: nothing is created until they get near the port

        private Vector3? _target;
        private double _miles;
        private double _startDistToDest;
        private double _estimatedSeconds;
        private double _haulElapsedSec;
        private int _payEstimate;
        private bool _detachLostWarning;
        private bool _hauling;
        private bool _delivered;
        private bool _trailerDestroyed;
        private Vector3 _destSpot;
        private bool _destResolved;
        private int _late;               // 0 on time, 1 late, 2 very late, 3 last chance
        private string _objHitch, _objRehitch, _objDeliver, _objUnhitch, _helpUnhitch, _helpSlow; // built once, not every frame

        public DutyJob Kind { get { return DutyJob.Trucking; } }
        public string BrandName { get { return Lang.T("brand.trucking"); } }
        public string FeedIcon { get { return "CHAR_PROPERTY_TOWING_IMPOUND"; } }
        public bool RequiresVehicle { get { return _truck != null && _truckEngaged; } }
        public Vehicle JobVehicle { get { return _truck; } }
        public Vector3? ActiveTarget { get { return _target; } }
        public string OfferSummary { get { return null; } } // started from LoadMenu, never phone offer
        public int FailureStars { get { return 0; } }
        public bool OnTheClock { get { return true; } }
        public string FailKey { get { return _failKey; } }
        private string _failKey;

        /// <summary>Exposed so Main can offer the optional +$100 depot truck return bonus after delivery.</summary>
        public Vehicle DepotTruckUsed { get { return _spawnedDepotTruck ? _truck : null; } }
        public float DeliveryRadius { get { return _load.Destination.Radius; } }
        public TruckCargoKind CargoKind { get { return _load.Kind; } }

        public string StatusLine
        {
            get
            {
                return Lang.C("trucking.status",
                    "cond", ((int)Math.Round(_watch.Condition)).ToString(CultureInfo.InvariantCulture),
                    "pay", _payEstimate.ToString("N0", CultureInfo.InvariantCulture));
            }
        }

        public TruckingJob(
            TruckLoadOffer load,
            Vector3 truckSpawnPos, float truckSpawnHeading,
            Vector3 trailerSpawnPos, float trailerSpawnHeading,
            bool devLogAngles)
        {
            _load = load;
            _truckSpawnPos = truckSpawnPos;
            _truckSpawnHeading = truckSpawnHeading;
            _trailerSpawnPos = trailerSpawnPos;
            _trailerSpawnHeading = trailerSpawnHeading;
            _payEstimate = load.EstPay;
            _watch = new TrailerWatch(load.Weight, load.Kind == TruckCargoKind.Fuel, devLogAngles);
        }

        public int OnEnterState(JobState state, JobContext ctx)
        {
            Ped player = Game.Player.Character;
            if (state == JobState.ToPickup)
            {
                _spawnDone = _trailerPlaced = _truckPlaced = false;
                _ring = 0;
                _trailerDestroyed = false;
                _truckEngaged = false;

                // Use player's own semi if they arrived in one; otherwise spawn a depot semi when DepotTrucks=true.
                Vehicle cur = player != null && player.Exists() ? (player.CurrentVehicle ?? player.LastVehicle) : null;
                if (TrailerWatch.IsSemiTruck(cur))
                {
                    _truck = cur;
                    _needsTruckSpawn = false;
                    if (player != null && player.IsInVehicle(cur)) _truckEngaged = true;
                }
                else if (ctx.Config.DepotTrucks && ctx.Registry.CanSpawnVehicle)
                {
                    string semi = BaseSemiModels[ctx.Rng.Next(BaseSemiModels.Length)];
                    _needsTruckSpawn = _truckReq.Begin(semi);
                }
                else
                {
                    _needsTruckSpawn = false;
                    Help.Show(Lang.C("trucking.bringOwnSemi"), 6000, true);
                }

                _farFromYard = player != null && player.Exists() && player.Position.DistanceTo(_trailerSpawnPos) > YardRange;
                if (!_farFromYard) _trailerReq.Begin(_load.TrailerModel);
                _target = _trailerSpawnPos;
                ctx.Blips.SetStop(_trailerSpawnPos, Lang.T("trucking.blip.trailer"), BlipColor.Blue, BlipSprite.Truck, _farFromYard); // something to hook up: blue
                _objHitch = Lang.C("trucking.obj.hitch");
                _objRehitch = Lang.C("trucking.obj.rehitch");
                _objDeliver = Lang.C("trucking.obj.deliver");
                _objUnhitch = Lang.C("trucking.obj.unhitch");
                _helpUnhitch = Lang.C("trucking.help.unhitch");
                _helpSlow = Lang.C("trucking.prompt.slowDown");
                double km = ctx.Blips.RouteMiles / PayRules.MetersToMiles / 1000.0;
                return Math.Max(HitchMs, RecoveryRules.ToPickupTimeoutMs(km));
            }
            else if (state == JobState.ToDropoff && _hauling)
            {
                // Rolled out of the delivery area: the distance and time already counted stay.
                if (!_watch.IsHitched) TrailerLost(ctx);
                return HaulSafetyMs();
            }
            else if (state == JobState.ToDropoff)
            {
                _hauling = true;
                _truckEngaged = true;
                _destSpot = new Vector3(_load.Destination.X, _load.Destination.Y, _load.Destination.Z);
                _destResolved = false;
                _target = _destSpot;
                _haulElapsedSec = 0;
                _detachLostWarning = false;
                ctx.Blips.SetStop(_destSpot, Places.Name(_load.Destination), BlipColor.Yellow, BlipSprite.Standard, true, _load.Destination.Radius);
                _startDistToDest = player != null && player.Exists() ? player.Position.DistanceTo(_destSpot) : 2000.0;
                _miles = ctx.Blips.RouteMiles;
                _estimatedSeconds = Math.Max(90.0, _miles * 95.0);
                _late = 0;
                ctx.Bars.ConfigureProgressAndMoney(Lang.T("bar.cargo"), Lang.T("bar.pay"));
                Sounds.Play(SoundCue.OfferPhoneAccept);
                return HaulSafetyMs();
            }
            else if (state == JobState.AtDropoff)
            {
                return 300000;
            }
            return 0;
        }

        /// <summary>The haul's limit is HaulSafetyMs, only a safety net: no "Hurry up".</summary>
        public bool IsSafetyNet(JobState s) { return s == JobState.ToDropoff; }

        /// <summary>Only a net for a run that was left alone: a slow haul costs pay through the lateness steps, not the job.</summary>
        private int HaulSafetyMs()
        {
            return Math.Max(1800000, (int)Math.Min(int.MaxValue / 2, _estimatedSeconds * 4000.0));
        }

        /// <summary>The bottom line for what to do now. Objective prints each text once.</summary>
        private void Objectives(JobState state)
        {
            if (state == JobState.ToPickup) Objective.Show(_objHitch);
            else if (!_watch.IsHitched && _detachLostWarning) Objective.Show(_objRehitch);
            else if (state == JobState.AtDropoff) Objective.Show(_objUnhitch);
            else Objective.Show(_objDeliver);
        }

        /// <summary>Graded lateness: each step costs a share of the pay and says so once.</summary>
        private void Lateness()
        {
            int level = CargoRules.LateLevel(_haulElapsedSec, _estimatedSeconds);
            if (level <= _late) return;
            _late = level;
            Help.Show(Lang.C(level == 1 ? "late.pay" : level == 2 ? "late.payMore" : "late.payMost"), 6000, true);
        }

        /// <summary>No hitch in time: the load goes to someone else, with no mark against the rating. Parked in the yard without unhitching: paid for the trip, no bonus.</summary>
        public JobState OnTimeout(JobState state, JobContext ctx)
        {
            string why = state == JobState.ToPickup ? "trucking.hitchTimeout"
                : state == JobState.ToDropoff ? "trucking.tooLong"
                : state == JobState.AtDropoff ? "trucking.notUnhitched" : null;
            if (why == null) return JobState.Idle;
            Post(why);
            return JobState.Interrupted;
        }

        /// <summary>Every end says why, in the phone feed.</summary>
        private void Post(string key)
        {
            Notifier.Post(FeedIcon, BrandName, Lang.C("duty.subject.status"), Lang.C(key));
        }

        public JobState OnTickState(JobState state, JobContext ctx, double dtSeconds)
        {
            Ped player = Game.Player.Character;
            if (player == null || !player.Exists()) return state;

            // Update active semi truck if player hopped into their own semi (or the spawned depot semi).
            if (player.IsInVehicle() && TrailerWatch.IsSemiTruck(player.CurrentVehicle))
            {
                _truck = player.CurrentVehicle;
                _truckEngaged = true;
            }

            if (_objHitch != null) Objectives(state);
            if (state == JobState.ToPickup) return TickToPickup(ctx);
            if (state == JobState.ToDropoff) return TickToDropoff(ctx, dtSeconds);
            if (state == JobState.AtDropoff) return TickAtDropoff(ctx, dtSeconds);
            return state;
        }

        private JobState TickToPickup(JobContext ctx)
        {
            if (_farFromYard)
            {
                if (Game.Player.Character.Position.DistanceTo(_trailerSpawnPos) > YardRange) return JobState.ToPickup;
                _farFromYard = false;
                _trailerReq.Begin(_load.TrailerModel);
            }
            if (!_spawnDone)
            {
                LoadStatus tStat = _needsTruckSpawn ? _truckReq.Poll() : LoadStatus.Idle;
                LoadStatus trStat = _trailerReq.Poll();
                bool tDone = !_needsTruckSpawn || tStat == LoadStatus.Ready || tStat == LoadStatus.Failed;
                bool trDone = trStat == LoadStatus.Ready || trStat == LoadStatus.Failed;
                if (!tDone || !trDone) return JobState.ToPickup;

                if (trStat != LoadStatus.Ready || !ctx.Registry.CanSpawnTrailer)
                {
                    _truckReq.Cancel();
                    _trailerReq.Cancel();
                    Post("work.calledOff");
                    return JobState.Interrupted;
                }

                bool needsTruck = _needsTruckSpawn && tStat == LoadStatus.Ready && ctx.Registry.CanSpawnVehicle;
                if (!_trailerPlaced)
                {
                    _trailerPlaced = FindStrip("the trailer", _trailerSpawnPos, _trailerSpawnHeading, 5f, Vector3.Zero, 0f, out _trailerAt, out _trailerHeading);
                    return JobState.ToPickup;
                }
                if (needsTruck && !_truckPlaced)
                {
                    _truckPlaced = FindStrip("the truck", _truckSpawnPos, _truckSpawnHeading, 2f, _trailerAt, 13f, out _truckAt, out _truckHeading);
                    return JobState.ToPickup;
                }

                Vector3 trSpot = _trailerAt;
                if (needsTruck)
                {
                    ClearSpotOfAmbientVehicles(_truckAt, 7.0f);
                    _truck = GTA.World.CreateVehicle(_truckReq.Model, _truckAt, _truckHeading);
                    if (_truck != null && _truck.Exists())
                    {
                        _truck.PlaceOnGround();
                        ctx.Registry.TrackVehicle(_truck, Markers.MakePlate(1, Markers.RoleTruck));
                        _spawnedDepotTruck = true;
                    }
                }
                _truckReq.ReleaseModel();

                ClearSpotOfAmbientVehicles(trSpot, 10.0f);
                _trailer = GTA.World.CreateVehicle(_trailerReq.Model, trSpot, _trailerHeading);
                _trailerReq.ReleaseModel();
                if (_trailer == null || !_trailer.Exists()) { Post("work.calledOff"); return JobState.Interrupted; }
                _trailer.PlaceOnGround();
                ctx.Registry.TrackTrailer(_trailer, Markers.MakePlate(1, Markers.RoleTrailer));
                _spawnDone = true;
                Log.Write("Trucking: " + _load.TrailerModel + " parked " + SpotResolver.HorizontalDistance(trSpot, _trailerSpawnPos).ToString("0", CultureInfo.InvariantCulture)
                    + " m from the recorded spot, truck " + (_truck != null && _truck.Exists() ? "ready" : "missing"));
            }

            if (_trailer == null || !_trailer.Exists() || _trailer.IsDead) return TrailerGone();

            if (TrailerWatch.IsAttachedTo(_truck, _trailer))
                return JobState.ToDropoff;

            // The marker stays on the trailer, wherever it was parked or got pushed to.
            if (SpotResolver.HorizontalDistance(_trailer.Position, _target.Value) > 2f)
            {
                _target = _trailer.Position;
                ctx.Blips.MoveStop(_trailer.Position, Lang.T("trucking.blip.trailer"), BlipColor.Blue, BlipSprite.Truck, false);
            }
            return JobState.ToPickup;
        }

        /// <summary>Looks for a free strip one ring per tick, then along the nearest road. True once it has settled on a spot.</summary>
        private bool FindStrip(string what, Vector3 recorded, float recordedHeading, float halfLength, Vector3 avoid, float avoidRange, out Vector3 spot, out float heading)
        {
            heading = recordedHeading;
            if (_ring == 0) OpenGround.ResetCounts();
            Vector3 center = SpotResolver.ResolveGroundSpot(recorded);
            bool found = OpenGround.FindLong(center, _ring, halfLength, avoid, avoidRange, ref heading, out spot);
            if (!found && ++_ring < OpenGround.Rings) return false;
            if (!found)
            {
                found = OpenGround.FindKerb(center, halfLength + 1f, avoid, avoidRange, out spot, out heading);
                Log.Write("Trucking: no free strip for " + what + ", using the " + (found ? "roadside" : "recorded spot") + ", " + OpenGround.Counts);
                if (!found) { spot = center; heading = recordedHeading; }
            }
            _ring = 0;
            return true;
        }

        private JobState TrailerGone()
        {
            _trailerDestroyed = true;
            _failKey = "trucking.trailerDestroyed";
            Log.Write("Trucking: trailer " + (_trailer == null || !_trailer.Exists() ? "no longer exists" : "destroyed at " + _trailer.Position) + ", bound for " + _load.Destination.Id);
            return JobState.Failed;
        }

        private JobState TickToDropoff(JobContext ctx, double dtSeconds)
        {
            if (_trailer == null || !_trailer.Exists() || _trailer.IsDead) return TrailerGone();

            if (!ctx.HeldByWanted) _haulElapsedSec += dtSeconds; // the police hold the job: the late clock waits
            if (ctx.Blips.RouteMeasured && ctx.Blips.RouteMiles > 0)
            {
                _miles = ctx.Blips.RouteMiles;
                _estimatedSeconds = Math.Max(90.0, _miles * 95.0);
            }

            if (!_destResolved && SpotResolver.HorizontalDistance(_trailer.Position, _destSpot) <= 120f)
            {
                _destResolved = true;
                Vector3 snapped = SpotResolver.ResolveGroundSpot(_destSpot);
                if (Math.Abs(snapped.Z - _destSpot.Z) > 0.3f)
                {
                    _destSpot = snapped;
                    _target = _destSpot;
                    if (!_detachLostWarning)
                        ctx.Blips.MoveStop(_destSpot, Places.Name(_load.Destination), BlipColor.Yellow, BlipSprite.Standard, true, _load.Destination.Radius);
                }
            }

            bool inZone = SpotResolver.WithinTrigger(_trailer.Position, _destSpot, _load.Destination.Radius, 14.0f);

            _watch.Update(_truck, _trailer, inZone, dtSeconds);

            if (_watch.JustJackknifed) Help.Show(Lang.C("trucking.warn.jackknife"), 4000, true);
            if (_watch.JustStartedLeak) Help.Show(Lang.C("trucking.warn.leak"), 4500, true);

            if (_watch.JustDetached && !inZone)
            {
                TrailerLost(ctx);
            }
            else if (_watch.JustRehitched && _detachLostWarning)
            {
                _detachLostWarning = false;
                ctx.Blips.MoveStop(_destSpot, Places.Name(_load.Destination), BlipColor.Yellow, BlipSprite.Standard, true, _load.Destination.Radius);
            }

            if (_watch.DetachedMs >= TrailerWatch.ReHitchTimeoutMs)
            {
                Post("trucking.lostTrailer");
                return JobState.Interrupted; // partial pay (design 8.3)
            }

            Lateness();
            DrawDropOff();

            _payEstimate = CurrentPay(ctx);
            ctx.Bars.UpdateProgressAndMoney((float)_watch.Condition, _payEstimate);

            // Inside the area, hitched or not: a trailer that came loose on the kerb at the gate is still delivered.
            if (inZone)
                return JobState.AtDropoff;

            return JobState.ToDropoff;
        }

        private void TrailerLost(JobContext ctx)
        {
            _detachLostWarning = true;
            Help.Show(Lang.C("trucking.warn.rehitch"), 5000, true);
            ctx.Blips.MoveStop(_trailer.Position, Lang.T("trucking.blip.trailer"), BlipColor.Blue, BlipSprite.Truck, false);
        }

        /// <summary>A yellow corona the size of the delivery area, once it is near, like Rockstar's drop-offs.</summary>
        private void DrawDropOff()
        {
            if (_detachLostWarning || _truck == null || !_truck.Exists()) return;
            if (SpotResolver.HorizontalDistance(_truck.Position, _destSpot) > CoronaRange) return;
            Corona.Draw(_destSpot, CoronaKind.Destination, Math.Max(3f, _load.Destination.Radius), CoronaRange);
        }

        /// <summary>Distance pay scaled by the cargo's condition, for the PAY bar and the final pay alike.</summary>
        private int CurrentPay(JobContext ctx)
        {
            PayRules.Payout full = PayRules.Compute(ctx.Config.TruckingBase, ctx.Config.TruckingPerMile, _miles, ctx.Config.PayScale, 0, 0, false);
            return (int)Math.Round(full.Total * Math.Max(0.25, _watch.Condition / 100.0) * CargoRules.LatePay(_late));
        }

        private JobState TickAtDropoff(JobContext ctx, double dtSeconds)
        {
            if (_trailer == null || !_trailer.Exists() || _trailer.IsDead) return TrailerGone();

            bool inZone = SpotResolver.WithinTrigger(_trailer.Position, _destSpot, _load.Destination.Radius + 2.0f, 14.0f);

            _watch.Update(_truck, _trailer, inZone, dtSeconds);
            _payEstimate = CurrentPay(ctx);
            ctx.Bars.UpdateProgressAndMoney((float)_watch.Condition, _payEstimate);
            DrawDropOff();

            if (!inZone && _watch.IsHitched)
                return JobState.ToDropoff;

            if (_watch.IsHitched)
            {
                if (_truck != null && _truck.Exists() && _truck.Speed <= SlowDetachSpeedMps)
                    Help.ShowThisFrame(_helpUnhitch);
                else
                    Help.ShowThisFrame(_helpSlow);
                return JobState.AtDropoff;
            }

            // Detached inside the delivery area -> run complete!
            if (inZone)
            {
                Help.Clear();
                if (ctx.Save != null && ctx.Save.TruckLoadsByType != null)
                {
                    if (_load.Kind == TruckCargoKind.Fuel) ctx.Save.TruckLoadsByType.Tanker++;
                    else if (_load.Kind == TruckCargoKind.Container) ctx.Save.TruckLoadsByType.Container++;
                    else ctx.Save.TruckLoadsByType.Flatbed++;
                }
                // Leave trailer for the customer (released so the engine cleans it up once out of view).
                ctx.Registry.Release(_trailer);
                _trailer = null;
                return JobState.Done;
            }

            return JobState.ToDropoff;
        }

        private static void ClearSpotOfAmbientVehicles(Vector3 pos, float radius)
        {
            // Never clear if the player or their current vehicle is sitting right on the spawn spot.
            Ped ped = Game.Player.Character;
            if (ped != null && ped.Exists() && ped.Position.DistanceTo(pos) < radius + 2.0f) return;
            // Traffic the player can see never vanishes; the strip was picked because it was free anyway.
            if (Function.Call<bool>(Hash.IS_SPHERE_VISIBLE, pos.X, pos.Y, pos.Z, radius)) return;
            Function.Call(Hash.CLEAR_AREA_OF_VEHICLES, pos.X, pos.Y, pos.Z, radius, false, false, false, false, false);
        }

        public void OnWantedLevel(JobContext ctx, int wantedLevel) { }

        public JobResult BuildCompletionResult(JobContext ctx)
        {
            bool punctual = _haulElapsedSec <= _estimatedSeconds;
            double quality = CargoRules.Quality(_watch.Condition, punctual);
            int scaled = CurrentPay(ctx);
            _delivered = true;

            string bonus = "";
            if (_watch.Condition >= 95.0) bonus = Lang.T("bonus.intactCargo");
            if (punctual) bonus = bonus.Length > 0 ? bonus + ", " + Lang.T("bonus.punctual") : Lang.T("bonus.punctual");

            string summary = Lang.C("trucking.done",
                "pay", scaled.ToString("N0", CultureInfo.InvariantCulture),
                "cond", ((int)Math.Round(_watch.Condition)).ToString(CultureInfo.InvariantCulture),
                "stars", RatingRules.QualityToStars(quality));
            if (!string.IsNullOrEmpty(bonus)) summary += " (" + bonus + ")";
            if (_late > 0) summary += " " + Lang.C("trucking.lateDone");
            if (_spawnedDepotTruck) summary += " " + Lang.C("trucking.returnBonusHint");

            return new JobResult
            {
                Fare = scaled,
                Tip = 0,
                Total = scaled,
                Stars = RatingRules.QualityToStars(quality),
                Miles = _miles,
                Summary = summary,
                BonusLabel = bonus
            };
        }

        public int ComputePartialPay(JobContext ctx)
        {
            if (_trailerDestroyed || _startDistToDest <= 1.0) return 0;
            Ped player = Game.Player.Character;
            if (player == null || !player.Exists()) return 0;
            Vector3 dest = new Vector3(_load.Destination.X, _load.Destination.Y, _load.Destination.Z);
            double done = Math.Max(0.0, _startDistToDest - player.Position.DistanceTo(dest));
            return PayRules.ComputePartial(_payEstimate, done, _startDistToDest);
        }

        public void Cleanup(JobContext ctx)
        {
            _truckReq.Cancel();
            _trailerReq.Cancel();
            if (_delivered && _trailer != null && _trailer.Exists()) // left standing at the customer's, still hitched when the wait ran out
            {
                if (_watch.IsHitched && _truck != null && _truck.Exists()) Function.Call(Hash.DETACH_VEHICLE_FROM_TRAILER, _truck);
                ctx.Registry.Release(_trailer);
                _trailer = null;
            }
            if (_trailer != null) { ctx.Registry.Despawn(_trailer); _trailer = null; }
            if (_spawnedDepotTruck && _truck != null)
            {
                // Release depot truck so the player isn't dropped onto the asphalt if sitting inside it.
                ctx.Registry.Release(_truck);
                _truck = null;
            }
        }
    }
}
