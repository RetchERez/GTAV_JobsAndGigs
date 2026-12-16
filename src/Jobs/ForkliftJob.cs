// Jobs & Gigs: Forklift Operator. Drive the forks under a pallet, raise them to lift it, carry it to a waiting flatbed,
// and lower it onto the bed, where it stays. The truck drives off with the load when it's full.
// The pallet rides on the forks' own bone, so it goes up and down with them. If the forks can't be read, a held button does the step.
using System;
using System.Collections.Generic;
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
    public sealed class ForkliftJob : WorkJob
    {
        public const int Pallets = 4;
        private const int PalletMs = 240000, HelpAfterMs = 10000;
        private const float YardReach = 120f, ForkReach = 1.15f;
        private static readonly string[] Loads = { "prop_boxpile_07d", "prop_boxpile_06a", "prop_boxpile_06b" };

        private readonly ModelRequest _truckReq = new ModelRequest(), _palletReq = new ModelRequest(), _driverReq = new ModelRequest();
        private readonly List<Prop> _loaded = new List<Prop>();
        private Vehicle _truck;
        private Ped _driver;
        private Prop _pallet;
        private bool _carrying, _truckAsked, _palletAsked, _bedKnown, _driverAsked, _left;
        private int _tries, _nextTry, _handled, _alignedAt, _overAt, _bone = -2;
        private double _seconds;
        private float _depth, _bottom, _forkLow, _bedStart, _bedStep, _bedZ, _yaw;
        private Vector3 _center;

        public static WorkJob Create(Vehicle veh, JobContext ctx)
        {
            Stop yard = JobTable.NearestBase(ctx.Stops, JobTable.Find(DutyJob.Forklift), veh.Position.X, veh.Position.Y);
            return yard == null || yard.Distance2D(veh.Position.X, veh.Position.Y) > YardReach ? null : new ForkliftJob(veh, ctx);
        }

        private ForkliftJob(Vehicle veh, JobContext ctx) : base(DutyJob.Forklift, veh, ctx)
        {
            Done = Pallets;
            Estimate = Payout(ctx, 0.8, false).Total;
            Done = 0;
            OfferSummary = Lang.C("forklift.offer", "count", Pallets, "est", Money(Estimate));
        }

        public override int OnEnterState(JobState state, JobContext ctx)
        {
            if (state != JobState.ToPickup) return PalletMs;
            _center = Veh.Position;
            _truckAsked = _truckReq.Begin("flatbed");
            _driverAsked = _driverReq.Begin("s_m_m_trucker_01");
            ctx.Bars.ConfigureProgressAndMoney(Lang.T("bar.forklift"), Lang.T("bar.loads"));
            return 60000;
        }

        public override JobState OnTimeout(JobState state, JobContext ctx)
        {
            if (state == JobState.ToPickup) return JobState.Interrupted;
            Feed("work.stopSkipped");
            if (_pallet != null) ctx.Registry.Despawn(_pallet);
            return Next(ctx);
        }

        public override JobState OnTickState(JobState state, JobContext ctx, double dt)
        {
            if (VehLost) return JobState.Interrupted;
            if (state == JobState.ToPickup) return PlaceTruck(ctx);
            if (_truck == null || !_truck.Exists() || _truck.IsDead) return JobState.Interrupted;
            SeatDriver(ctx);
            if (!ctx.HeldByWanted) _seconds += dt; // the police hold the job: the shift clock waits

            double damage;
            bool brake;
            if (PollVehicle(Veh, out damage, out brake)) Condition = WorkRules.Clamp100(Condition - WorkRules.CrashLoss(damage, 0.2));
            ctx.Bars.UpdateProgressAndCount((float)Condition, Done, Pallets);

            if (_pallet != null && !_pallet.Exists()) { _pallet = null; _carrying = false; _palletAsked = false; }
            if (_pallet == null) return PlacePallet(ctx);
            if (!Game.Player.Character.IsInVehicle(Veh)) return state;
            return _carrying ? Unload(state, ctx) : PickUp(state, ctx);
        }

        // ---- the forks

        private Vector3 Forks { get { return Veh.GetOffsetPosition(new Vector3(0f, ForkReach + _depth / 2f, 0f)); } }

        /// <summary>How high the forks are above the forklift's own zero point, or NaN when the model has no such bone.</summary>
        private float ForkHeight()
        {
            if (_bone == -2) _bone = Function.Call<int>(Hash.GET_ENTITY_BONE_INDEX_BY_NAME, Veh, "forks_attach");
            if (_bone < 0) return float.NaN;
            return Veh.GetPositionOffset(Function.Call<Vector3>(Hash.GET_WORLD_POSITION_OF_ENTITY_BONE, Veh, _bone)).Z;
        }

        private JobState PickUp(JobState state, JobContext ctx)
        {
            float turn = Math.Abs(CornerTurn(_pallet.Heading - Veh.Heading));
            bool aligned = SpotResolver.HorizontalDistance(Forks, _pallet.Position) <= 0.9f && turn <= 25f && Veh.Speed < 1.5f;
            if (!aligned) { _alignedAt = 0; return state; }

            float high = ForkHeight();
            int now = Game.GameTime;
            if (_alignedAt == 0) { _alignedAt = now; _forkLow = high; }
            if (float.IsNaN(high) || now - _alignedAt > HelpAfterMs)
            {
                if (Hold(Lang.C("forklift.prompt.lift"), 600)) return Lift(ctx);
                return state;
            }
            _forkLow = now - _alignedAt < 500 ? high : Math.Min(_forkLow, high); // the forks settle for a moment after stopping
            bool tooHigh = Veh.GetOffsetPosition(new Vector3(0f, ForkReach, high)).Z - _pallet.Position.Z - _bottom > 0.6f;
            Help.ShowThisFrame(Lang.C(tooHigh ? "forklift.lowerFirst" : "forklift.raise"));
            return !tooHigh && now - _alignedAt > 500 && high - _forkLow > 0.06f ? Lift(ctx) : state;
        }

        /// <summary>The smallest turn that squares two boxes up, -45 to 45 degrees.</summary>
        private static float CornerTurn(float degrees)
        {
            float d = degrees % 90f;
            if (d > 45f) d -= 90f;
            if (d < -45f) d += 90f;
            return d;
        }

        private JobState Lift(JobContext ctx)
        {
            _carrying = true;
            _overAt = 0;
            float raw = _pallet.Heading - Veh.Heading;
            _yaw = raw - CornerTurn(raw); // square on the forks
            Function.Call(Hash.FREEZE_ENTITY_POSITION, _pallet, false);
            float high = ForkHeight();
            bool bone = !float.IsNaN(high);
            Vector3 at = bone ? Veh.GetPositionOffset(Function.Call<Vector3>(Hash.GET_WORLD_POSITION_OF_ENTITY_BONE, Veh, _bone)) : Vector3.Zero;
            float floor = bone ? 0.05f : 0.2f - Veh.HeightAboveGround;
            Function.Call(Hash.ATTACH_ENTITY_TO_ENTITY, _pallet, Veh, bone ? _bone : 0,
                -at.X, ForkReach + _depth / 2f - at.Y, floor - _bottom, 0f, 0f, _yaw, true, true, false, false, 2, true);
            Vector3 bed = Slot(FreeSlot());
            Target = bed;
            ctx.Blips.SetStop(bed, Lang.T("forklift.blip.bed"), BlipColor.Yellow, BlipSprite.Standard, false);
            Help.Show(Lang.C("forklift.carry"), 7000, true);
            return JobState.AtDropoff;
        }

        private JobState Unload(JobState state, JobContext ctx)
        {
            int slot = FreeSlot();
            Vector3 bed = Slot(slot);
            float away = SpotResolver.HorizontalDistance(_pallet.Position, bed);
            if (away > 3.5f || Veh.Speed > 1f) { _overAt = 0; return state; }
            if (_overAt == 0) _overAt = Game.GameTime;

            if (away <= 1.3f)
            {
                float above = _pallet.Position.Z + _bottom - bed.Z;
                if (above <= 0.3f && above > -0.3f && Veh.Speed < 0.6f) return SetDown(slot, ctx);
                if (above > 0.3f && Game.GameTime - _overAt <= HelpAfterMs) { Help.ShowThisFrame(Lang.C("forklift.lower")); return state; }
                if (above < -0.3f && Game.GameTime - _overAt <= HelpAfterMs) { Help.ShowThisFrame(Lang.C("forklift.carry")); return state; }
            }
            if (Game.GameTime - _overAt > HelpAfterMs && Hold(Lang.C("forklift.prompt.load"), 600)) return SetDown(slot, ctx);
            return state;
        }

        // ---- the truck's bed

        private Vector3 Slot(int i) { return _truck.GetOffsetPosition(new Vector3(0f, _bedStart + _bedStep * (i + 0.5f), _bedZ)); }

        /// <summary>The free place on the bed closest to the pallet, so the player chooses the order.</summary>
        private int FreeSlot()
        {
            int best = 0;
            float bestD = float.MaxValue;
            for (int i = 0; i < Pallets; i++)
            {
                Vector3 s = Slot(i);
                bool taken = false;
                for (int n = 0; n < _loaded.Count; n++)
                    taken |= _loaded[n] != null && _loaded[n].Exists() && SpotResolver.HorizontalDistance(_loaded[n].Position, s) < _bedStep * 0.5f;
                if (taken) continue;
                float d = SpotResolver.HorizontalDistance(s, _pallet.Position);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        private JobState SetDown(int slot, JobContext ctx)
        {
            float yaw = _pallet.Heading - _truck.Heading;
            yaw -= CornerTurn(yaw);
            Function.Call(Hash.DETACH_ENTITY, _pallet, false, false);
            Function.Call(Hash.ATTACH_ENTITY_TO_ENTITY, _pallet, _truck, 0, 0f, _bedStart + _bedStep * (slot + 0.5f), _bedZ - _bottom + 0.02f,
                0f, 0f, yaw, false, false, false, false, 2, true);
            _loaded.Add(_pallet);
            Done++;
            Sounds.Play(SoundCue.OfferPhoneAccept);
            return Next(ctx);
        }

        /// <summary>Feels along the truck from above to find where its flat bed starts and ends and how high it is.</summary>
        private bool MeasureBed()
        {
            Vector3 min = _truck.Model.Dimensions.Item1, max = _truck.Model.Dimensions.Item2;
            float level = BedHeight(min.Y + 1.2f, max.Z);
            if (float.IsNaN(level)) return false;
            float start = min.Y + 1.2f, end = start;
            while (start - 0.25f > min.Y && Math.Abs(BedHeight(start - 0.25f, max.Z) - level) < 0.12f) start -= 0.25f;
            while (end + 0.25f < max.Y && Math.Abs(BedHeight(end + 0.25f, max.Z) - level) < 0.12f) end += 0.25f;
            if (end - start < 3.5f) return false;
            _bedStart = start;
            _bedStep = Math.Min(1.8f, (end - start) / Pallets);
            _bedZ = level;
            Log.Write("Forklift: truck bed " + (end - start).ToString("0.0") + " m long, " + Pallets + " places");
            return true;
        }

        private float BedHeight(float y, float top)
        {
            RaycastResult hit = GTA.World.Raycast(_truck.GetOffsetPosition(new Vector3(0f, y, top + 3f)), _truck.GetOffsetPosition(new Vector3(0f, y, -0.5f)),
                IntersectFlags.Vehicles, null);
            return hit.DidHit && hit.HitEntity != null && hit.HitEntity.Handle == _truck.Handle ? _truck.GetPositionOffset(hit.HitPosition).Z : float.NaN;
        }

        // ---- the yard

        private JobState CalledOff()
        {
            Feed("work.calledOff");
            return JobState.Interrupted;
        }

        /// <summary>Looks for room four times a second and gives up after 12 tries, so a crowded yard never hangs the job.</summary>
        private bool FindRoom(float min, float max, float clearance, Random rng, out Vector3 at, out bool giveUp)
        {
            // Crowded yards: less room around it, a little further out, and round a corner is fine too.
            bool tight = _tries >= 6;
            if (_tries == 0) OpenGround.ResetCounts();
            at = _center;
            giveUp = false;
            if (Game.GameTime < _nextTry) return false;
            _nextTry = Game.GameTime + 250;
            if (OpenGround.Find(_center, min, tight ? max + 20f : max, tight ? clearance * 0.7f : clearance, rng, Veh, out at, !tight)) { _tries = 0; return true; }
            giveUp = ++_tries >= 12;
            if (giveUp) Log.Write("Forklift: no room for a pallet, " + OpenGround.Counts);
            return false;
        }

        /// <summary>A place for the flatbed: plenty of open ground first, then room on the side it's loaded from, then the nearest roadside.</summary>
        private bool FindTruckRoom(Random rng, out Vector3 at, out float heading, out bool giveUp)
        {
            at = _center;
            heading = 0f;
            giveUp = false;
            if (Game.GameTime < _nextTry) return false;
            _nextTry = Game.GameTime + 250;
            if (_tries == 0) OpenGround.ResetCounts();
            string how = "open ground";
            bool found = false;
            if (_tries < 4)
            {
                found = OpenGround.Find(_center, 16f, 48f, 6.5f, rng, Veh, out at);
                // Its side faces the forklift, because pallets go on from the side.
                if (found) heading = Function.Call<float>(Hash.GET_HEADING_FROM_VECTOR_2D, at.X - _center.X, at.Y - _center.Y) + 90f;
            }
            else if (_tries < 14)
            {
                how = "a tighter spot";
                found = OpenGround.FindLoading(_center, 12f, 70f, 4.5f, rng, out at, out heading);
            }
            else
            {
                how = "the roadside";
                found = OpenGround.FindKerb(_center, 3f, _center, 8f, out at, out heading);
                giveUp = !found;
            }
            _tries++;
            if (found || giveUp) Log.Write("Forklift: " + (found ? "truck parked on " + how + ", " + SpotResolver.HorizontalDistance(at, _center).ToString("0") + " m away" : "no room for the truck")
                + (_tries > 1 ? ", " + OpenGround.Counts : ""));
            if (found) _tries = 0;
            return found;
        }

        private JobState PlaceTruck(JobContext ctx)
        {
            if (!_truckAsked) return CalledOff();
            if (_truck != null)
            {
                if (!_truck.Exists()) return CalledOff();
                if (Game.GameTime < _nextTry) return JobState.ToPickup;
                _nextTry = Game.GameTime + 250;
                _bedKnown = MeasureBed();
                if (_bedKnown) { _tries = 0; return JobState.ToDropoff; } // the pallet search counts its own tries
                if (++_tries < 20) return JobState.ToPickup;
                Log.Write("Forklift: couldn't measure the truck's bed");
                return CalledOff();
            }
            LoadStatus st = _truckReq.Poll();
            if (st == LoadStatus.Loading) return JobState.ToPickup;
            if (st != LoadStatus.Ready || !ctx.Registry.CanSpawnVehicle) return CalledOff();
            Vector3 at;
            float heading;
            bool giveUp;
            if (!FindTruckRoom(ctx.Rng, out at, out heading, out giveUp)) return giveUp ? CalledOff() : JobState.ToPickup;
            _truck = GTA.World.CreateVehicle(_truckReq.Model, at, heading);
            _truckReq.ReleaseModel();
            if (_truck == null || !_truck.Exists()) { _truck = null; return CalledOff(); }
            _truck.PlaceOnGround();
            ctx.Registry.TrackVehicle(_truck, Markers.MakePlate(32, Markers.RoleWork));
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, _truck, 2);
            Function.Call(Hash.FREEZE_ENTITY_POSITION, _truck, true);
            _nextTry = Game.GameTime + 750; // let it settle before measuring
            return JobState.ToPickup;
        }

        private void SeatDriver(JobContext ctx)
        {
            if (!_driverAsked) return;
            LoadStatus st = _driverReq.Poll();
            if (st == LoadStatus.Loading) return;
            _driverAsked = false;
            if (st != LoadStatus.Ready) return;
            _driver = CreatePed(_driverReq, _truck.Position + new Vector3(0f, 0f, 2f), _truck.Heading, ctx, ctx.Registry.CustomersGroup);
            if (_driver != null) _driver.SetIntoVehicle(_truck, VehicleSeat.Driver);
        }

        private JobState PlacePallet(JobContext ctx)
        {
            if (!_palletAsked)
            {
                _palletAsked = _palletReq.Begin(Loads[_handled % Loads.Length]);
                if (!_palletAsked) return CalledOff();
            }
            LoadStatus st = _palletReq.Poll();
            if (st == LoadStatus.Loading) return JobState.ToDropoff;
            if (st != LoadStatus.Ready || !ctx.Registry.CanSpawnProp) return CalledOff();
            Vector3 at;
            bool giveUp;
            if (!FindRoom(8f, 40f, 2.8f, ctx.Rng, out at, out giveUp)) return giveUp ? CalledOff() : JobState.ToDropoff;

            Vector3 min = _palletReq.Model.Dimensions.Item1, max = _palletReq.Model.Dimensions.Item2;
            _depth = Math.Max(0.6f, Math.Min(1.8f, max.Y - min.Y));
            _bottom = min.Z;
            _pallet = GTA.World.CreatePropNoOffset(_palletReq.Model, at - new Vector3(0f, 0f, _bottom), false);
            _palletReq.ReleaseModel();
            _palletAsked = false;
            if (_pallet == null || !_pallet.Exists()) { _pallet = null; return CalledOff(); }
            ctx.Registry.TrackProp(_pallet);
            _pallet.Heading = (float)ctx.Rng.NextDouble() * 360f;
            Function.Call(Hash.FREEZE_ENTITY_POSITION, _pallet, true);
            Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, _pallet, Veh, false);    // the forks slide under it
            Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, _pallet, _truck, false); // and it never shoves the truck
            _alignedAt = 0;
            Target = at;
            ctx.Blips.SetStop(at, Lang.T("forklift.blip.pallet"), BlipColor.Yellow, BlipSprite.Standard, false);
            return JobState.ToDropoff;
        }

        private JobState Next(JobContext ctx)
        {
            _palletReq.Cancel();
            _palletAsked = false;
            _pallet = null;
            _carrying = false;
            _handled++;
            if (_handled < Pallets) return JobState.ToDropoff;
            if (Done == 0) return JobState.Interrupted;
            DriveOff(ctx);
            return JobState.Done;
        }

        private void DriveOff(JobContext ctx)
        {
            if (_truck == null || !_truck.Exists() || Gone(_driver) || !_driver.IsInVehicle(_truck)) return;
            _left = true;
            Function.Call(Hash.FREEZE_ENTITY_POSITION, _truck, false);
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, _truck, true, false, false);
            Function.Call(Hash.TASK_VEHICLE_DRIVE_WANDER, _driver, _truck, 10f, 786603);
        }

        private double Quality
        {
            get
            {
                double expected = Pallets * 60.0;
                return (double)Done / Pallets * (Condition / 100.0) * (_seconds <= expected ? 1.0 : expected / _seconds);
            }
        }

        public override JobResult BuildCompletionResult(JobContext ctx)
        {
            PayRules.Payout p = Payout(ctx, Quality, true);
            return new JobResult { Fare = p.Fare, Tip = p.Tip, Total = p.Total, Stars = RatingRules.QualityToStars(Quality) };
        }

        public override int ComputePartialPay(JobContext ctx) { return RoutePartial(ctx, Pallets); }

        public override void Cleanup(JobContext ctx)
        {
            _truckReq.Cancel();
            _palletReq.Cancel();
            _driverReq.Cancel();
            if (_pallet != null) ctx.Registry.Despawn(_pallet);
            _pallet = null;
            bool there = _truck != null && _truck.Exists();
            bool keep = _left || there && _truck.IsOnScreen;
            for (int i = 0; i < _loaded.Count; i++)
                if (keep) ctx.Registry.Release(_loaded[i]); else ctx.Registry.Despawn(_loaded[i]);
            _loaded.Clear();
            if (_driver != null) { if (keep) ctx.Registry.Release(_driver); else ctx.Registry.Despawn(_driver); }
            _driver = null;
            if (there)
            {
                Function.Call(Hash.FREEZE_ENTITY_POSITION, _truck, false);
                if (keep) ctx.Registry.Release(_truck); else ctx.Registry.Despawn(_truck);
            }
            _truck = null;
        }
    }
}
