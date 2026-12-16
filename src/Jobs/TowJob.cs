// Jobs & Gigs: Tow Truck. Breakdowns go to a garage, badly parked cars go to the impound yard (JOBS_4_TO_6.md).
// Hooking is the game's own. If the hook won't catch after 20 seconds, a held button attaches the car.
// Rockstar's way: the car to hook is blue, the yard yellow with a corona; lateness lowers the pay, never ends the call.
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
    public sealed class TowJob : WorkJob, ISafetyTimeout
    {
        private const int RehookMs = 180000, HelpAfterMs = 20000, FlippedMs = 4000, HookAllowance = 120;
        private const float YardReach = 28f, YardCorona = 8f, CoronaRange = 300f;
        private const float SpawnFar = 200f, SpawnSeen = 110f; // the car is put there out of sight, or at the latest this close
        private static readonly string[] Cars = { "emperor", "primo", "asea", "ingot", "stanier", "premier" };

        private readonly Stop _scene, _garage;
        private readonly bool _impound;
        private readonly ModelRequest _carReq = new ModelRequest(), _pedReq = new ModelRequest();
        private Vehicle _car;
        private Ped _owner;
        private bool _asked, _ownerAsked, _ownerTold, _hooked, _hauling, _resolved, _carLost;
        private int _rideAt, _sceneAt, _looseAt, _pollAt, _flippedAt, _late;
        private Vector3 _spot, _yard;
        private float _startDist;
        private double _elapsed, _expected; // seconds on the call so far, and what a fair drive would take
        // Built once, so nothing is formatted every frame.
        private readonly string _objGo, _objHook, _objTow, _objRehook, _helpHook, _helpLower;

        public static WorkJob Create(Vehicle veh, JobContext ctx)
        {
            Vector3 p = veh.Position;
            int hour = GTA.World.CurrentTimeOfDay.Hours;
            JobInfo info = JobTable.Find(DutyJob.Tow);
            System.Predicate<Stop> fits = s => StopFit.Tow(s) && StopFit.FarFrom(ctx.Stops, JobTable.Garages, s);
            Stop scene = ctx.Picker.Pick(ctx.Stops, ctx.Rng.Next(2) == 0 ? StopType.Business : StopType.Home, p.X, p.Y, 350f, 2500f, hour, null, false, ctx.Rng, fits)
                      ?? ctx.Picker.Pick(ctx.Stops, StopType.Home, p.X, p.Y, 200f, 5000f, hour, null, false, ctx.Rng, fits);
            if (scene == null) return null;
            Stop yard = JobTable.NearestBase(ctx.Stops, info, scene.X, scene.Y, true);
            Stop garage = JobTable.NearestOf(ctx.Stops, JobTable.Garages, scene.X, scene.Y, true);
            bool impound = yard != null && yard.Distance2D(scene.X, scene.Y) >= 300f && (garage == null || ctx.Rng.Next(2) == 0); // no yard recorded yet: breakdowns only
            Stop dest = impound ? yard : garage;
            return dest == null ? null : new TowJob(veh, ctx, scene, dest, impound);
        }

        private TowJob(Vehicle veh, JobContext ctx, Stop scene, Stop dest, bool impound) : base(DutyJob.Tow, veh, ctx)
        {
            _scene = scene;
            _garage = dest;
            _impound = impound;
            _spot = Pos(scene);
            _yard = Pos(dest);
            ctx.Picker.Remember(scene.Id);
            Estimate = Payout(ctx, 0, false, PayRules.RouteMiles(0, scene.Distance2D(dest.X, dest.Y))).Total;
            OfferSummary = Lang.C(impound ? "tow.offer.impound" : "tow.offer.breakdown", "area", Area(scene), "est", Money(Estimate)) + " (" + Lang.Miles(PayRules.RouteMiles(0, scene.Distance2D(dest.X, dest.Y))) + ")";
            _objGo = Lang.C(impound ? "tow.obj.goImpound" : "tow.obj.goBreakdown");
            _objHook = Lang.C("tow.obj.hook");
            _objTow = Lang.C(impound ? "tow.obj.toImpound" : "tow.obj.toGarage");
            _objRehook = Lang.C("tow.obj.rehook");
            _helpHook = Lang.C("tow.help.hook");
            _helpLower = Lang.C("tow.help.lower");
            _expected = HookAllowance + LegSeconds(PayRules.RouteMiles(0, scene.Distance2D(dest.X, dest.Y)));
        }

        /// <summary>A fair time for a tow truck to drive that far: slower than a car, never under a minute.</summary>
        private static double LegSeconds(double miles) { return Math.Max(60.0, miles * 100.0); }

        /// <summary>Only a safety net for a call that was left alone: a slow drive costs pay, not the job.</summary>
        private static int SafetyMs(double legSeconds) { return Math.Max(900000, (int)(legSeconds * 3000.0)); }

        public override int OnEnterState(JobState state, JobContext ctx)
        {
            if (state == JobState.ToPickup)
            {
                Target = _spot;
                ctx.Blips.SetStop(_spot, Lang.T("tow.blip.car"), BlipColor.Blue); // something to hook: blue, like Rockstar's own tow car
                double toCar = LegSeconds(ctx.Blips.RouteMiles);
                if (_elapsed <= 0) _expected += toCar;
                return SafetyMs(toCar);
            }
            else if (state == JobState.AtPickup)
            {
                _sceneAt = Game.GameTime;
                Help.ShowOnce("tow.prompt.hook", Lang.C("tow.prompt.hook"));
                return 300000;
            }
            else if (state == JobState.ToDropoff)
            {
                double haul = LegSeconds(PayRules.RouteMiles(0, SpotResolver.HorizontalDistance(_car != null && _car.Exists() ? _car.Position : Veh.Position, _yard)));
                if (_hauling) // back from the yard's edge or re-hooking: keep the distance already counted
                {
                    if (_hooked) MoveLeg(ctx, _yard, Places.Name(_garage));
                    else ToCarBlip(ctx);
                    return SafetyMs(haul);
                }
                _hauling = true;
                StartLeg(ctx, _yard, Places.Name(_garage));
                _startDist = Veh.Position.DistanceTo(_yard);
                ctx.Bars.ConfigureProgressAndMoney(Lang.T("bar.tow"), Lang.T("bar.pay"));
                return SafetyMs(haul);
            }
            else if (state == JobState.AtDropoff) return 120000;
            return 0;
        }

        /// <summary>Each end says why. A call left alone for very long pays for the distance covered.</summary>
        /// <summary>The drives to the car and to the yard only time out as a safety net (SafetyMs): no "Hurry up".</summary>
        public bool IsSafetyNet(JobState s) { return s == JobState.ToPickup || s == JobState.ToDropoff; }

        public override JobState OnTimeout(JobState state, JobContext ctx)
        {
            switch (state)
            {
                case JobState.ToPickup: Feed("job.fail.tooSlow"); return JobState.Interrupted;
                case JobState.AtPickup: Feed("tow.cantHook"); return JobState.Interrupted;
                case JobState.ToDropoff: Feed(_hooked ? "tow.tooLong" : "tow.lostCar"); return JobState.Interrupted;
                case JobState.AtDropoff: Feed("tow.notLowered"); return JobState.Interrupted;
                default: return JobState.Idle;
            }
        }

        /// <summary>The bottom-of-screen line for what to do now. Shown once per text by Objective.</summary>
        private void Objectives(JobState state)
        {
            if (state == JobState.ToPickup) Objective.Show(_objGo);
            else if (state == JobState.AtPickup) Objective.Show(_objHook);
            else Objective.Show(_hooked ? _objTow : _objRehook);
        }

        /// <summary>Lateness lowers the pay in steps, with one help line for each step.</summary>
        private void Lateness(double dt)
        {
            _elapsed += dt;
            int level = CargoRules.LateLevel(_elapsed, _expected);
            if (level <= _late) return;
            _late = level;
            Help.Show(Lang.C(level == 1 ? "late.pay" : level == 2 ? "late.payMore" : "late.payMost"), 6000, true);
        }

        /// <summary>Like Rockstar's tow service: a car on its side or roof is set back on its wheels after a few seconds.</summary>
        private void Righten(int now)
        {
            if (_car == null || !_car.Exists() || Attached()) { _flippedAt = 0; return; }
            bool flipped = Function.Call<float>(Hash.GET_ENTITY_UPRIGHT_VALUE, _car) < 0.5f || Function.Call<bool>(Hash.IS_VEHICLE_STUCK_ON_ROOF, _car);
            if (!flipped) { _flippedAt = 0; return; }
            if (_flippedAt == 0) { _flippedAt = now; return; }
            if (now - _flippedAt < FlippedMs) return;
            _flippedAt = 0;
            _car.Rotation = new Vector3(0f, 0f, _car.Heading);
            _car.PlaceOnGround();
            Log.Write("Tow: the car was on its side or roof, so it was set back on its wheels");
        }

        public override string FailKey { get { return _carLost ? "tow.destroyed" : base.FailKey; } }

        private bool Attached()
        {
            return !VehLost && _car != null && _car.Exists() && Function.Call<bool>(Hash.IS_VEHICLE_ATTACHED_TO_TOW_TRUCK, Veh, _car);
        }

        public override JobState OnTickState(JobState state, JobContext ctx, double dt)
        {
            Ped player = Game.Player.Character;
            if (VehLost) return JobState.Interrupted;
            Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 86, true); // the horn would start the game's own towing job
            if (_car != null && (!_car.Exists() || _car.IsDead))
            {
                _carLost = true;
                return JobState.Failed;
            }
            Objectives(state);
            if (!ctx.HeldByWanted) Lateness(dt); // the police hold the job: no lateness while they do
            Righten(Game.GameTime);
            if (state == JobState.ToPickup) return ToCar(player, ctx);
            if (state == JobState.AtPickup) return Hook(player, ctx);
            return Haul(player, ctx, state);
        }

        private JobState ToCar(Ped player, JobContext ctx)
        {
            float d = SpotResolver.HorizontalDistance(player.Position, _spot);
            if (!_asked && SpotResolver.Near(_spot, d, SpawnFar))
            {
                _asked = true;
                _carReq.Begin(Cars[ctx.Rng.Next(Cars.Length)]);
            }
            if (_asked && _car == null)
            {
                LoadStatus st = _carReq.Poll();
                if (st == LoadStatus.Loading) return JobState.ToPickup;
                // Put there out of the player's sight, or once they are close anyway. Drove off again: it waits until they come back.
                if (st == LoadStatus.Ready && (d > SpawnFar + 60f
                    || d > SpawnSeen && Function.Call<bool>(Hash.IS_SPHERE_VISIBLE, _spot.X, _spot.Y, _spot.Z + 1f, 4f))) return JobState.ToPickup;
                Vector3 pos;
                float heading;
                if (st != LoadStatus.Ready || !ctx.Registry.CanSpawnVehicle || !Roads.TowSpot(_spot, out pos, out heading)) { Feed("work.calledOff"); return JobState.Interrupted; }
                _car = GTA.World.CreateVehicle(_carReq.Model, pos, heading);
                _carReq.ReleaseModel();
                if (_car == null || !_car.Exists()) { _car = null; Feed("work.calledOff"); return JobState.Interrupted; }
                _car.PlaceOnGround();
                ctx.Registry.TrackVehicle(_car, Markers.MakePlate(10 + ctx.Rng.Next(80), Markers.RoleWork));
                Function.Call(Hash.SET_VEHICLE_ENGINE_ON, _car, false, true, true);
                Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, _car, true);
                if (!_impound)
                {
                    Function.Call(Hash.SET_VEHICLE_DOOR_OPEN, _car, 4, false, false); // bonnet
                    Function.Call(Hash.SET_VEHICLE_INDICATOR_LIGHTS, _car, 0, true);
                    Function.Call(Hash.SET_VEHICLE_INDICATOR_LIGHTS, _car, 1, true);
                }
                _spot = _car.Position;
                Target = _spot;
                ctx.Blips.MoveStop(_spot, Lang.T("tow.blip.car"), BlipColor.Blue);
                if (!_impound || ctx.Rng.Next(4) == 0) _ownerAsked = _pedReq.Begin("a_m_m_business_01");
            }
            SpawnOwner(player, ctx);
            return _car != null && d <= 25f ? JobState.AtPickup : JobState.ToPickup;
        }

        /// <summary>The driver waits by a broken-down car. At an impound tow the owner comes running from down the street.</summary>
        private void SpawnOwner(Ped player, JobContext ctx)
        {
            if (!_ownerAsked || _owner != null || _car == null) return;
            LoadStatus st = _pedReq.Poll();
            if (st == LoadStatus.Loading) return;
            _ownerAsked = false;
            if (st != LoadStatus.Ready) return;
            Vector3 at = SpotResolver.ResolveFootSpot(_car.GetOffsetPosition(new Vector3(_impound ? 25f : 2.5f, 1.5f, 0f)));
            _owner = CreatePed(_pedReq, at, _car.Heading, ctx, ctx.Registry.CustomersGroup);
        }

        private JobState Hook(Ped player, JobContext ctx)
        {
            SpawnOwner(player, ctx);
            float d = player.Position.DistanceTo(_car.Position);
            if (d > 90f) return JobState.ToPickup;

            if (_impound && !_ownerTold && !Gone(_owner) && Game.GameTime - _sceneAt > 4000)
            {
                _ownerTold = true;
                Function.Call(Hash.TASK_GO_TO_ENTITY, _owner, _car, 20000, 3.0f, 2.5f, 0f, 0);
                Speech.Say(_owner, NpcSpeech.Annoyed);
                Subtitles.Show(Lang.C("tow.owner"), 4000);
            }

            if (!Attached() && Game.GameTime - _sceneAt > HelpAfterMs && player.IsInVehicle(Veh) && Veh.Speed < 1f
                && RearOf(Veh).DistanceTo(_car.Position) < 6.5f && Hold(_helpHook, 1000))
                Attach();

            if (!Attached()) return JobState.AtPickup;
            _hooked = true;
            if (!_impound && !Gone(_owner))
            {
                Function.Call(Hash.SET_VEHICLE_DOOR_SHUT, _car, 4, false);
                VehicleSeat? seat = FreeSeat(Veh, 0);
                if (seat.HasValue) { Board(_owner, Veh, seat.Value); _rideAt = Game.GameTime; }
            }
            return JobState.ToDropoff;
        }

        private void Attach()
        {
            Function.Call(Hash.ATTACH_VEHICLE_TO_TOW_TRUCK, Veh, _car, false, 0f, 0f, 0f);
            Log.Write("Tow: attached by the held-button fallback");
        }

        private JobState Haul(Ped player, JobContext ctx, JobState state)
        {
            double damage;
            bool brake;
            if (PollVehicle(_car, out damage, out brake))
            {
                Condition = WorkRules.Clamp100(Condition - WorkRules.CrashLoss(damage, 0.12)); // damage lowers the pay; only a wrecked car ends the call
                Estimate = Scaled(ctx, ctx.Blips.RouteMiles);
            }
            ctx.Bars.UpdateProgressAndMoney((float)Condition, Estimate);

            int now = Game.GameTime;
            if (_rideAt != 0 && now - _rideAt > 15000)
            {
                _rideAt = 0;
                if (!Gone(_owner) && !_owner.IsInVehicle(Veh)) WalkAway(ref _owner, ctx); // they make their own way
            }
            bool here = SpotResolver.HorizontalDistance(_car.Position, _yard) <= YardReach;
            if (now - _pollAt >= 250)
            {
                _pollAt = now;
                bool on = Attached();
                if (!on && here && _hooked && Veh.Speed < 3f) return Finish(ctx); // lowered with the game's own control
                if (!on && _hooked)
                {
                    _hooked = false;
                    _looseAt = now;
                    Help.Show(Lang.C("tow.slipped"), 6000, true);
                    ToCarBlip(ctx);
                }
                else if (on && !_hooked)
                {
                    _hooked = true;
                    MoveLeg(ctx, _yard, Places.Name(_garage));
                }
            }
            if (!_hooked)
            {
                if (now - _looseAt > RehookMs) { Feed("tow.lostCar"); return JobState.Interrupted; }
                if (now - _looseAt > HelpAfterMs && player.IsInVehicle(Veh) && Veh.Speed < 1f
                    && RearOf(Veh).DistanceTo(_car.Position) < 6.5f && Hold(_helpHook, 1000))
                    Attach();
                return JobState.ToDropoff;
            }

            if (!_resolved && SpotResolver.Near(_yard, SpotResolver.HorizontalDistance(Veh.Position, _yard)))
            {
                _resolved = true;
                _yard = SpotResolver.ResolveGroundSpot(_yard);
                MoveLeg(ctx, _yard, Places.Name(_garage));
            }
            if (SpotResolver.HorizontalDistance(Veh.Position, _yard) < CoronaRange) Corona.Draw(_yard, CoronaKind.Destination, YardCorona, CoronaRange); // where to drop it, as Rockstar marks a drop-off
            if (!here) return JobState.ToDropoff;
            if (Veh.Speed < 1f && player.IsInVehicle(Veh) && Hold(_helpLower, 600))
            {
                Function.Call(Hash.DETACH_VEHICLE_FROM_TOW_TRUCK, Veh, _car);
                return Finish(ctx);
            }
            return JobState.AtDropoff;
        }

        /// <summary>The car came loose: the marker goes back on it, blue, because it is something to hook up.</summary>
        private void ToCarBlip(JobContext ctx)
        {
            Target = _car.Position;
            ctx.Blips.MoveStop(_car.Position, Lang.T("tow.blip.car"), BlipColor.Blue);
        }

        private JobState Finish(JobContext ctx)
        {
            EndLeg(ctx);
            Done = 1;
            return JobState.Done;
        }

        private int Scaled(JobContext ctx, double extraMiles)
        {
            return (int)(Payout(ctx, 0, false, extraMiles).Total * Math.Max(0.25, Condition / 100.0) * CargoRules.LatePay(_late));
        }

        public override JobResult BuildCompletionResult(JobContext ctx)
        {
            // The drop-off can also end on its timer, before the leg was closed.
            if (Done == 0) EndLeg(ctx);
            int total = Scaled(ctx, 0);
            return new JobResult { Fare = total, Total = total, Miles = Miles, Stars = RatingRules.QualityToStars(Condition / 100.0) };
        }

        public override int ComputePartialPay(JobContext ctx)
        {
            if (_carLost || _car == null || !_car.Exists() || _startDist <= 1f) return 0;
            return PayRules.ComputePartial(Scaled(ctx, ctx.Blips.RouteMiles), _startDist - _car.Position.DistanceTo(_yard), _startDist);
        }

        public override void Cleanup(JobContext ctx)
        {
            _carReq.Cancel();
            _pedReq.Cancel();
            if (!Gone(_owner) && _owner.IsInVehicle()) Function.Call(Hash.TASK_LEAVE_VEHICLE, _owner, Veh, 0);
            if (_owner != null) ctx.Registry.Release(_owner);
            _owner = null;
            if (Attached()) Function.Call(Hash.DETACH_VEHICLE_FROM_TOW_TRUCK, Veh, _car);
            if (_car != null) ctx.Registry.Release(_car);
            _car = null;
        }
    }
}
