// Jobs & Gigs: Roadside Mechanic. A car has broken down by the road. Every repair starts with the tools from the truck:
// Flat tire: take the wheel off, fetch the new one, put it on.
// Dead battery: connect the cables, run your truck's engine, take the cables off.
// Overheated engine: repair it, fetch coolant, fill it up.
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
    public sealed class MechanicJob : WorkJob
    {
        private enum Fault { Tire, Battery, Engine }

        private const int SceneMs = 300000, RepairMs = 4000, ChargeMs = 4000;
        private const float JumpReach = 12f;
        private const string HoodDict = "mini@repair", HoodAnim = "fixing_a_ped", KneelDict = "amb@medic@standing@kneel@base", KneelAnim = "base";
        private static readonly string[] Cars = { "emperor", "primo", "asea", "ingot", "stanier", "premier" };
        private static readonly string[] Keys = { "tire", "battery", "engine" };

        /// <summary>The breakdown the Long Test wants next, or -1 for a random one. Only ever set by the dev tools.</summary>
#if DEVTOOLS
        internal static int DevFault = -1;
#else
        private const int DevFault = -1;
#endif

        private readonly Fault _fault;
        private readonly ModelRequest _carReq = new ModelRequest(), _pedReq = new ModelRequest();
        private readonly AnimRequest _anim = new AnimRequest();
        private readonly Carry _tools = new Carry();
        private readonly double _expected;
        private Vehicle _car;
        private Ped _owner;
        private enum Step { Tools, First, Fetch, Last }
        private Step _step;
        private int _chargeMs, _chargeAt;
        private bool _asked, _ownerAsked, _working, _fixed, _carLost;
        private int _leaveAt;
        private double _seconds;
        private Vector3 _spot, _blipAt;
        private readonly float _sceneHeading;
        // Built once per call, so nothing is formatted every frame.
        private readonly string _objGo, _objFix, _helpGetOut, _helpCloser, _helpStart, _helpCharging, _promptFirst, _promptLast;

        public static WorkJob Create(Vehicle veh, JobContext ctx)
        {
            Vector3 p = veh.Position;
            int hour = GTA.World.CurrentTimeOfDay.Hours;
            Predicate<Stop> fits = s => StopFit.Tow(s) && StopFit.FarFrom(ctx.Stops, JobTable.Garages, s);
            Stop scene = ctx.Picker.Pick(ctx.Stops, ctx.Rng.Next(2) == 0 ? StopType.Business : StopType.Home, p.X, p.Y, 350f, 2500f, hour, null, false, ctx.Rng, fits)
                      ?? ctx.Picker.Pick(ctx.Stops, StopType.Home, p.X, p.Y, 200f, 5000f, hour, null, false, ctx.Rng, fits);
            return scene == null ? null : new MechanicJob(veh, ctx, scene);
        }

        private MechanicJob(Vehicle veh, JobContext ctx, Stop scene) : base(DutyJob.Mechanic, veh, ctx)
        {
            _spot = Pos(scene);
            _sceneHeading = scene.Heading;
            _fault = DevFault >= 0 ? (Fault)DevFault : (Fault)ctx.Rng.Next(3);
            ctx.Picker.Remember(scene.Id);
            double miles = PayRules.RouteMiles(0, scene.Distance2D(veh.Position.X, veh.Position.Y));
            _expected = DriveSeconds(miles) + 120;
            Estimate = Payout(ctx, 0.8, false, miles).Total;
            OfferSummary = Lang.C("mechanic.offer." + Keys[(int)_fault], "area", Area(scene), "est", Money(Estimate)) + " (" + Lang.Miles(miles) + ")";
            _objGo = Lang.C("mechanic.obj.go");
            _objFix = Lang.C("mechanic.obj.fix");
            _helpGetOut = Lang.C("work.getOut");
            _helpCloser = Lang.C("mechanic.closer");
            _helpStart = Lang.C("mechanic.start");
            _helpCharging = Lang.C("mechanic.charging");
            _promptFirst = Lang.C("mechanic.prompt." + Keys[(int)_fault] + "1");
            _promptLast = Lang.C("mechanic.prompt." + Keys[(int)_fault] + "2");
        }

        public override string FailKey { get { return _carLost ? "mechanic.destroyed" : base.FailKey; } }

        public override int OnEnterState(JobState state, JobContext ctx)
        {
            if (state == JobState.ToPickup)
            {
                if (_car == null) StartLeg(ctx, _spot, Lang.T("mechanic.blip"));
                else MoveLeg(ctx, _spot, Lang.T("mechanic.blip"));
            }
            else if (state == JobState.AtPickup)
            {
                EndLeg(ctx);
                _blipAt = Vector3.Zero;
                ctx.Bars.ConfigureProgressAndMoney(Lang.T("bar.mechanic"), Lang.T("bar.pay"));
                return SceneMs;
            }
            return 0;
        }

        public override JobState OnTimeout(JobState state, JobContext ctx)
        {
            if (state != JobState.AtPickup) return JobState.Idle;
            // Time already costs pay (Condition). A car left unfixed this long is towed away by someone else, with the reason given.
            Feed("mechanic.towed");
            return JobState.Interrupted;
        }

        public override JobState OnTickState(JobState state, JobContext ctx, double dt)
        {
            Ped player = Game.Player.Character;
            if (VehLost) return JobState.Interrupted;
            if (!ctx.HeldByWanted) _seconds += dt; // the police hold the job: the pay clock waits
            float d = SpotResolver.HorizontalDistance(player.Position, _spot);

            if (!_asked && SpotResolver.Near(_spot, d, 130f))
            {
                _asked = true;
                _carReq.Begin(Cars[ctx.Rng.Next(Cars.Length)]);
            }
            if (_asked && _car == null)
            {
                LoadStatus st = _carReq.Poll();
                if (st == LoadStatus.Loading) return state;
                if (st != LoadStatus.Ready || !PlaceCar(ctx)) { Feed("work.calledOff"); return JobState.Interrupted; }
            }
            if (_car != null && (!_car.Exists() || _car.IsDead)) { _carLost = true; return JobState.Failed; }
            SpawnOwner(ctx);
            if (_owner != null && _owner.Exists() && _owner.IsDead && HurtByPlayer(_owner)) { HurtSomeone = true; return JobState.Failed; }

            if (!_fixed)
            {
                Condition = WorkRules.Clamp100(100 - Math.Max(0, _seconds - _expected) / 1.8);
                Estimate = Payout(ctx, Condition / 100.0, true).Total;
                ctx.Bars.UpdateProgressAndMoney((float)Condition, Estimate);
            }
            if (state == JobState.ToPickup)
            {
                if (player.IsInVehicle(Veh) && Game.Player.WantedLevel == 0) Objective.Show(_objGo); // the runner's own line ("Get back in", "Lose the cops") wins while out of the vehicle or wanted
                return _car != null && d <= 25f && (!player.IsInVehicle() || Veh.Speed < 1f) ? JobState.AtPickup : JobState.ToPickup;
            }
            if (d > 90f && !_fixed) return JobState.ToPickup;
            if (!_fixed && Game.Player.WantedLevel == 0) Objective.Show(_objFix);
            return Repair(player, ctx);
        }

        private bool PlaceCar(JobContext ctx)
        {
            Vector3 pos;
            float heading;
            if (!ctx.Registry.CanSpawnVehicle) return false;
            if (!Roads.CarSpot(_spot, false, out pos, out heading))
            {
                pos = SpotResolver.ResolveGroundSpot(_spot, true); // no free kerb: it stopped on the ground by the place instead
                heading = _sceneHeading;
            }
            FireJob.FreeKerbSpot(ref pos, heading); // never on top of a parked car, the truck or the player
            _car = GTA.World.CreateVehicle(_carReq.Model, pos, heading);
            _carReq.ReleaseModel();
            if (_car == null || !_car.Exists()) { _car = null; return false; }
            _car.PlaceOnGround();
            ctx.Registry.TrackVehicle(_car, Markers.MakePlate(31, Markers.RoleWork));
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, _car, false, true, true);
            Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, _car, true);
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, _car, 2);
            Function.Call(Hash.SET_VEHICLE_INDICATOR_LIGHTS, _car, 0, true);
            Function.Call(Hash.SET_VEHICLE_INDICATOR_LIGHTS, _car, 1, true);
            if (_fault == Fault.Tire) Function.Call(Hash.SET_VEHICLE_TYRE_BURST, _car, 1, false, 1000f); // front right, away from the traffic
            else Function.Call(Hash.SET_VEHICLE_DOOR_OPEN, _car, 4, false, false);
            if (_fault == Fault.Engine) Function.Call(Hash.SET_VEHICLE_ENGINE_HEALTH, _car, 250f); // smokes but doesn't burn
            _spot = _car.Position;
            MoveLeg(ctx, _spot, Lang.T("mechanic.blip"));
            _ownerAsked = _pedReq.Begin("a_m_m_business_01");
            _anim.Begin(_fault == Fault.Tire ? KneelDict : HoodDict);
            return true;
        }

        private void SpawnOwner(JobContext ctx)
        {
            if (!_ownerAsked || _owner != null) return;
            LoadStatus st = _pedReq.Poll();
            if (st == LoadStatus.Loading) return;
            _ownerAsked = false;
            if (st != LoadStatus.Ready) return;
            Vector3 at = SpotResolver.ResolveFootSpot(_car.GetOffsetPosition(new Vector3(2.5f, -2.5f, 0f)));
            _owner = CreatePed(_pedReq, at, _car.Heading, ctx, ctx.Registry.CustomersGroup);
        }

        private Vector3 WorkSpot()
        {
            Vector3 front = _car.Model.Dimensions.Item2;
            return _fault == Fault.Tire ? _car.GetOffsetPosition(new Vector3(front.X + 0.6f, front.Y * 0.6f, 0f))
                                        : _car.GetOffsetPosition(new Vector3(0f, front.Y + 0.5f, 0f));
        }

        private JobState Repair(Ped player, JobContext ctx)
        {
            if (_fixed)
            {
                if (Game.GameTime < _leaveAt && !Gone(_owner) && !_owner.IsInVehicle(_car)) return JobState.AtPickup;
                SendOff(ctx);
                Done = 1;
                return JobState.Done;
            }
            _tools.Update(player, ctx.Registry);
            if (player.IsInVehicle())
            {
                StopWorking(player);
                if (_step == Step.Fetch && _fault == Fault.Battery && player.IsInVehicle(Veh)) return Charge();
                if (_tools.Active && !player.IsInVehicle(Veh)) _tools.End(player, ctx.Registry, null); // moving the truck keeps what they carry
                if (player.IsInVehicle(Veh) && Veh.Speed < 1f) Help.ShowThisFrame(_helpGetOut);
                return JobState.AtPickup;
            }

            // Said before the tools are fetched, so nobody carries them over only to be sent back to move the truck.
            if (_fault == Fault.Battery && Veh.Position.DistanceTo(_car.Position) > JumpReach)
            {
                StopWorking(player);
                Point(ctx, _car.Position, Lang.T("mechanic.blip"), BlipColor.Blue);
                Help.ShowThisFrame(_helpCloser);
                return JobState.AtPickup;
            }

            // Back at the truck: the tools first, later the new wheel or the coolant. A dead battery needs the truck's engine instead.
            if (_step == Step.Fetch && _fault == Fault.Battery)
            {
                Point(ctx, Veh.Position, Lang.T("work.blip.vehicle"));
                Help.ShowThisFrame(_helpStart);
                return JobState.AtPickup;
            }
            if (_step == Step.Tools || _step == Step.Fetch || !_tools.Active && !(_fault == Fault.Battery && _step == Step.Last))
            {
                bool part = _step == Step.Fetch || _step == Step.Last;
                Vector3 rear = RearOf(Veh);
                Point(ctx, rear, Lang.T("work.blip.vehicle"));
                if (!SpotResolver.WithinTrigger(player.Position, rear, 2.4f, 3f)) return JobState.AtPickup;
                if (!Tap(!part ? "mechanic.prompt.tools" : _fault == Fault.Tire ? "mechanic.prompt.wheel" : "mechanic.prompt.coolant")) return JobState.AtPickup;
                if (!part) _tools.Begin("prop_tool_box_04", false);
                else if (_fault == Fault.Tire) _tools.Begin("prop_wheel_01", true);
                else _tools.Begin("prop_oilcan_01a", false);
                if (_step == Step.Tools) _step = Step.First;
                else if (_step == Step.Fetch) _step = Step.Last;
                return JobState.AtPickup;
            }

            Vector3 spot = WorkSpot();
            Point(ctx, spot, Lang.T("mechanic.blip"), BlipColor.Blue); // the customer's car: blue, as Rockstar marks a friendly
            if (!SpotResolver.WithinTrigger(player.Position, spot, 2.0f, 3f)) { StopWorking(player); return JobState.AtPickup; }
            bool done = Hold(_step == Step.First ? _promptFirst : _promptLast, RepairMs);
            if (Buttons.ContextHeld) Work(player); else StopWorking(player);
            if (!done) return JobState.AtPickup;

            if (_step == Step.First)
            {
                StopWorking(player);
                if (_fault == Fault.Tire) Function.Call(Hash.SET_VEHICLE_TYRE_BURST, _car, 1, true, 1000f); // down to the bare rim
                _tools.End(player, ctx.Registry, null);
                _step = Step.Fetch;
                return JobState.AtPickup;
            }

            StopWorking(player);
            _tools.End(player, ctx.Registry, null);
            _fixed = true;
            _car.Repair();
            Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, _car, false);
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, _car, 1);
            Function.Call(Hash.SET_VEHICLE_INDICATOR_LIGHTS, _car, 0, false);
            Function.Call(Hash.SET_VEHICLE_INDICATOR_LIGHTS, _car, 1, false);
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, _car, true, false, false);
            _leaveAt = Game.GameTime + 9000;
            if (!Gone(_owner))
            {
                Speech.Say(_owner, NpcSpeech.Thanks);
                Board(_owner, _car, VehicleSeat.Driver);
            }
            return JobState.AtPickup;
        }

        /// <summary>With the cables on, the truck's engine has to run close by for a few seconds. Then the dead car starts.</summary>
        private JobState Charge()
        {
            int now = Game.GameTime;
            int step = now - _chargeAt;
            _chargeAt = now;
            if (Veh.Position.DistanceTo(_car.Position) > JumpReach) { Help.ShowThisFrame(_helpCloser); return JobState.AtPickup; }
            Help.ShowThisFrame(_helpCharging);
            if (Veh.IsEngineRunning && Veh.Speed < 1f && step < 250) _chargeMs += step;
            if (_chargeMs < ChargeMs) return JobState.AtPickup;
            Help.Clear();
            Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, _car, false);
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, _car, true, false, false);
            _step = Step.Last;
            return JobState.AtPickup;
        }

        private void Point(JobContext ctx, Vector3 at, string name, BlipColor color = BlipColor.Yellow)
        {
            if (at.DistanceTo(_blipAt) < 2f) return;
            _blipAt = at;
            Target = at;
            ctx.Blips.MoveStop(at, name, color, BlipSprite.Standard, false); // close by: no route line
        }

        private void Work(Ped player)
        {
            if (_working || _anim.Poll() != LoadStatus.Ready) return;
            _working = true;
            player.Heading = Function.Call<float>(Hash.GET_HEADING_FROM_VECTOR_2D, _car.Position.X - player.Position.X, _car.Position.Y - player.Position.Y);
            Function.Call(Hash.TASK_PLAY_ANIM, player, _anim.Dict, _fault == Fault.Tire ? KneelAnim : HoodAnim, 4.0f, -4.0f, -1, 1, 0.0f, false, false, false);
        }

        private void StopWorking(Ped player)
        {
            if (!_working) return;
            _working = false;
            if (player != null && player.Exists() && _anim.Dict != null)
                Function.Call(Hash.STOP_ANIM_TASK, player, _anim.Dict, _fault == Fault.Tire ? KneelAnim : HoodAnim, 3.0f);
        }

        private void SendOff(JobContext ctx)
        {
            if (!Gone(_owner) && _car != null && _owner.IsInVehicle(_car))
            {
                Function.Call(Hash.TASK_VEHICLE_DRIVE_WANDER, _owner, _car, 14f, 786603);
                ctx.Registry.Release(_owner);
                _owner = null;
            }
            else WalkAway(ref _owner, ctx);
        }

        public override int ComputePartialPay(JobContext ctx) { return _fixed ? Payout(ctx, 0, false).Total : 0; }

        public override void Cleanup(JobContext ctx)
        {
            Ped player = Game.Player.Character;
            StopWorking(player);
            _tools.End(player, ctx.Registry, null);
            _carReq.Cancel();
            _pedReq.Cancel();
            _anim.Cancel();
            if (_owner != null) WalkAway(ref _owner, ctx);
            if (_car != null) ctx.Registry.Release(_car);
            _car = null;
        }
    }
}
