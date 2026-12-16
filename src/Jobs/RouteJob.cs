// Jobs & Gigs: jobs that carry something at every stop: Courier (van to door), Garbage (kerb to truck)
// and, through CashJob, Cash Transit (door to truck, then truck to bank).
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
    public class RouteJob : WorkJob
    {
        protected enum Kinds { VanToDoor, DoorToVan, DriveTo }

        protected readonly List<Stop> Route;
        protected readonly int Pays;            // stops that count for pay; anything after them is the trip back
        protected readonly Carry Hands = new Carry();
        protected int Index;
        private readonly string _prop;
        private readonly bool _twoHands;
        private readonly double _crashScale;
        private readonly ModelRequest _bagReq = new ModelRequest();
        private const string TrashDict = "anim@heists@narcotics@trash";
        private const int ThrowMs = 550;
        private readonly AnimRequest _anim = new AnimRequest();
        private Prop _bag;
        private int _legFor = -1, _step, _stepAt, _doorsAt; // _doorsAt: when the back doors were opened to take or put something, 0 = shut
        private Vector3 _spot, _blipAt;
        private bool _resolved;
        private readonly Stranded _stranded = new Stranded();
        private double _elapsed;
        private readonly double _estimated;
        private readonly JobGuide _guide = new JobGuide();
        private const float DoorRing = 1.25f; // the yellow corona at a parcel's door

        public static WorkJob Courier(Vehicle veh, JobContext ctx)
        {
            List<Stop> r = Plan(ctx, veh, new[] { StopType.Home, StopType.Business }, 3 + ctx.Rng.Next(3), 2500f, 250f, 2200f, null);
            bool fragile = ctx.Rng.Next(100) < WorkRules.HardCallPercent; // every bump does twice the damage, for better pay
            return r.Count < 2 ? null : new RouteJob(DutyJob.Courier, veh, ctx, r, r.Count, "prop_cs_cardbox_01", true, fragile ? 0.3 : 0.15, fragile ? ".offer.fragile" : ".offer", fragile ? WorkRules.HardCallWorth : 1.0);
        }

        public static WorkJob Garbage(Vehicle veh, JobContext ctx)
        {
            List<Stop> r = Plan(ctx, veh, new[] { StopType.Home, StopType.Business }, 5 + ctx.Rng.Next(3), 2500f, 100f, 900f, null);
            if (r.Count < 3) return null;
            int pays = r.Count;
            Stop home = JobTable.NearestBase(ctx.Stops, JobTable.Find(DutyJob.Garbage), r[pays - 1].X, r[pays - 1].Y, true);
            if (home != null) r.Add(home);
            return new RouteJob(DutyJob.Garbage, veh, ctx, r, pays, "prop_rub_binbag_01", false, 0);
        }

        protected static List<Stop> Plan(JobContext ctx, Vehicle veh, StopType[] types, int count, float firstMax, float min, float max, System.Func<int, Stop, bool> fits)
        {
            Vector3 p = veh.Position;
            List<Stop> r = WorkRules.PickRoute(ctx.Stops, ctx.Picker, types, p.X, p.Y, count, firstMax, min, max, GTA.World.CurrentTimeOfDay.Hours, ctx.Rng, fits);
            StopFit.InOrder(r, 0, p.X, p.Y);
            return r;
        }

        protected RouteJob(DutyJob job, Vehicle veh, JobContext ctx, List<Stop> route, int pays, string prop, bool twoHands, double crashScale, string offer = ".offer", double worth = 1.0)
            : base(job, veh, ctx)
        {
            Worth = worth;
            Route = route;
            Pays = pays;
            _prop = prop;
            _twoHands = twoHands;
            _crashScale = crashScale;
            double miles = 0;
            float x = veh.Position.X, y = veh.Position.Y;
            for (int i = 0; i < route.Count; i++)
            {
                miles += PayRules.RouteMiles(0, route[i].Distance2D(x, y));
                x = route[i].X; y = route[i].Y;
            }
            _estimated = miles * 80.0 + pays * 45.0;
            Done = pays;
            Estimate = Payout(ctx, 0.8, false, miles).Total;
            Done = 0;
            OfferSummary = Lang.C(Info.Key + offer, "count", pays, "area", Area(route[0]), "est", Money(Estimate)) + " (" + Lang.Miles(miles) + ")";
        }

        protected virtual Kinds KindOf(int i)
        {
            if (Kind == DutyJob.Courier) return Kinds.VanToDoor;
            return i < Pays ? Kinds.DoorToVan : Kinds.DriveTo;
        }

        public override int OnEnterState(JobState state, JobContext ctx)
        {
            if (state == JobState.ToPickup && Kind == DutyJob.Garbage) _anim.Begin(TrashDict);
            if (state == JobState.ToPickup)
                ctx.Bars.ConfigureProgressAndMoney(Lang.T("bar." + Info.Key), Lang.T("bar.stops"), plain: Kind == DutyJob.Garbage);
            else if (state == JobState.ToDropoff)
            {
                Stop s = Route[Index];
                if (_legFor != Index)
                {
                    _legFor = Index;
                    _resolved = false;
                    _spot = Pos(s);
                    StartLeg(ctx, _spot, Places.Name(s));
                    OnLegStarted(ctx);
                }
                else MoveLeg(ctx, _spot, Places.Name(s));
            }
            else if (state == JobState.AtDropoff)
            {
                EndLeg(ctx);
                _step = 0;
                _blipAt = Vector3.Zero;
                return 180000;
            }
            return 0;
        }

        protected virtual void OnLegStarted(JobContext ctx) { }

        public override JobState OnTimeout(JobState state, JobContext ctx)
        {
            if (state != JobState.ToDropoff && state != JobState.AtDropoff) return JobState.Idle;
            if (Index >= Pays) return JobState.Interrupted; // never drove back: paid for what was collected, not the whole round
            if (Index < Pays) Feed("work.stopSkipped");
            return Next(ctx);
        }

        private JobState Next(JobContext ctx)
        {
            Hands.End(Game.Player.Character, ctx.Registry, null);
            DropBag(ctx);
            ShutDoors();
            Index++;
            if (Index == Pays && Done == 0) return JobState.Interrupted; // nothing collected, so no trip back
            if (Index < Route.Count) return JobState.ToDropoff;
            return Done > 0 ? JobState.Done : JobState.Interrupted;
        }

        public override JobState OnTickState(JobState state, JobContext ctx, double dt)
        {
            Ped ped = Game.Player.Character;
            if (state == JobState.ToPickup) return JobState.ToDropoff;
            if (VehLost) return JobState.Interrupted;
            if (!ctx.HeldByWanted) _elapsed += dt; // the police hold the job: the round's clock waits

            double damage;
            bool brake;
            if (PollVehicle(Veh, out damage, out brake) && _crashScale > 0)
                Condition = WorkRules.Clamp100(Condition - WorkRules.CrashLoss(damage, _crashScale));
            ctx.Bars.UpdateProgressAndCount(Kind == DutyJob.Garbage ? 100f * Done / Pays : (float)Condition, Done, Pays);

            if (Hands.Update(ped, ctx.Registry) && Kind == DutyJob.Courier)
            {
                Condition = WorkRules.Clamp100(Condition - 10);
                Help.Show(Lang.C("courier.dropped"), 3500, true);
            }
            return state == JobState.ToDropoff ? Drive(ped, ctx, dt) : AtStop(ped, ctx);
        }

        protected virtual JobState Drive(Ped ped, JobContext ctx, double dt)
        {
            float d = SpotResolver.HorizontalDistance(ped.Position, _spot);
            bool toYard = KindOf(Index) == Kinds.DriveTo;
            // Bags are put out before the truck comes into view, so they never appear in front of the player.
            if (!_resolved && SpotResolver.Near(_spot, d, Kind == DutyJob.Garbage && !toYard ? 150f : 85f))
            {
                _resolved = true;
                Vector3 s = toYard ? SpotResolver.ResolveGroundSpot(_spot) : SpotResolver.ResolveFootSpot(_spot);
                ParkReach = Roads.Reach(s, toYard ? 28f : 35f, 60f);
                if (s.DistanceTo(_spot) > 0.25f) { _spot = s; MoveLeg(ctx, _spot, Places.Name(Route[Index])); }
                if (Kind == DutyJob.Garbage && !toYard) _bagReq.Begin(_prop);
                return JobState.ToDropoff; // the place may have moved, so measure again first
            }
            if (_bagReq.Poll() == LoadStatus.Ready && _bag == null && ctx.Registry.CanSpawnProp)
            {
                _bag = GTA.World.CreateProp(_bagReq.Model, _spot, false, true);
                _bagReq.ReleaseModel();
                if (_bag != null && _bag.Exists()) ctx.Registry.TrackProp(_bag);
            }
            Guide(toYard ? "garbage.obj.depot" : Kind == DutyJob.Garbage ? "garbage.obj.drive" : "courier.obj.drive", JobGuide.RunnerTalking(Veh));
            if (_resolved && Kind == DutyJob.Courier) JobGuide.Ring(_spot, CoronaKind.Destination, DoorRing, JobGuide.RunnerTalking(Veh));
            if (toYard)
            {
                if (!_resolved || d > ParkReach || !ped.IsInVehicle(Veh) || Veh.Speed > 2f) return JobState.ToDropoff;
                EndLeg(ctx);
                return Next(ctx);
            }
            return _resolved && d <= ParkReach && (!ped.IsInVehicle() || Veh.Speed < 1f) ? JobState.AtDropoff : JobState.ToDropoff;
        }

        private JobState AtStop(Ped ped, JobContext ctx)
        {
            if (_doorsAt != 0 && Game.GameTime - _doorsAt >= 1400) ShutDoors(); // taken out or put in: the doors go shut behind it
            if (_step == 2 && Hands.Active && Game.GameTime - _stepAt >= ThrowMs) Hands.End(ped, ctx.Registry, null); // the bag leaves the hand
            if (_step == 2)
                return Game.GameTime - _stepAt >= 1300 ? Finish(ctx) : JobState.AtDropoff;

            if (ped.IsInVehicle())
            {
                DoorInReach(ctx);
                ShutDoors();
                if (Hands.Active) { Hands.End(ped, ctx.Registry, null); _step = 0; }
                if (SpotResolver.HorizontalDistance(ped.Position, _spot) > 70f) return JobState.ToDropoff;
                if (_blipAt != _spot) { _blipAt = _spot; MoveLeg(ctx, _spot, Places.Name(Route[Index])); } // parking closer
                if (ped.IsInVehicle(Veh) && Veh.Speed < 1f) Guide("work.getOut", Game.Player.WantedLevel > 0);
                if (Kind == DutyJob.Courier) JobGuide.Ring(_spot, CoronaKind.Destination, DoorRing, Game.Player.WantedLevel > 0);
                return JobState.AtDropoff;
            }

            bool fromVan = KindOf(Index) == Kinds.VanToDoor;
            bool goVan = fromVan == (_step == 0);       // the half of the job that happens behind the vehicle
            if (!goVan) DoorInReach(ctx);
            Vector3 goal = goVan ? RearOf(Veh) : _spot;
            bool wanted = Game.Player.WantedLevel > 0;
            if (Kind == DutyJob.Courier)
            {
                Guide(_step == 0 ? "courier.obj.take" : "courier.obj.leave", wanted);
                if (!goVan) JobGuide.Ring(_spot, CoronaKind.Destination, DoorRing, wanted);
            }
            else if (Kind == DutyJob.Garbage) Guide(_step == 0 ? "garbage.obj.take" : "garbage.obj.throw", wanted);
            if (goal.DistanceTo(_blipAt) > 2f)
            {
                _blipAt = goal;
                MoveLeg(ctx, goal, goVan ? Lang.T("work.blip.vehicle") : Places.Name(Route[Index]));
            }
            if (!SpotResolver.WithinTrigger(ped.Position, goal, goVan ? 2.2f : 3.2f, 4.5f)) return JobState.AtDropoff;

            string key = Info.Key + (Kind == DutyJob.CashTransit && fromVan ? ".bank" : "") + (_step == 0 ? ".prompt.take" : ".prompt.leave");
            if (!Tap(key)) return JobState.AtDropoff;

            if (_step == 0)
            {
                if (goVan) OpenRear(true);
                if (goVan && Kind != DutyJob.Garbage) _doorsAt = Game.GameTime;
                if (_bag != null && _bag.Exists()) { Hands.Adopt(_bag, ped); _bag = null; }
                else Hands.Begin(_prop, _twoHands);
                Trash(ped, "pickup");
                _step = 1;
            }
            else
            {
                if (Kind == DutyJob.Garbage)
                {
                    ped.Heading = Veh.Heading; // facing the hatch
                    OpenRear(true);
                    Trash(ped, "throw_b");
                }
                else Hands.End(ped, ctx.Registry, goVan || Kind == DutyJob.CashTransit ? (Vector3?)null : goal); // the bank keeps the case
                if (Kind != DutyJob.Garbage && goVan) { OpenRear(true); _doorsAt = Game.GameTime; } // shut again a moment later, never from the far end of the street
                _step = 2;
                _stepAt = Game.GameTime;
            }
            return JobState.AtDropoff;
        }

        /// <summary>Courier and Garbage only: Cash Transit (CashJob) has its own lines.</summary>
        private void Guide(string key, bool quiet)
        {
            if (Kind == DutyJob.Courier || Kind == DutyJob.Garbage) _guide.Show(key, quiet);
        }

        /// <summary>The safety net: a door on a roof or a ledge comes down to the roadside.</summary>
        private void DoorInReach(JobContext ctx)
        {
            Vector3 to;
            if (!_stranded.Check(null, _spot, Veh, false, out to)) return;
            _spot = to;
            if (_bag != null && _bag.Exists()) _bag.Position = to;
        }

        private void Trash(Ped ped, string clip)
        {
            if (Kind == DutyJob.Garbage && _anim.Poll() == LoadStatus.Ready)
                Function.Call(Hash.TASK_PLAY_ANIM, ped, TrashDict, clip, 8.0f, -8.0f, 1200, 0, 0.0f, false, false, false);
        }

        private void OpenRear(bool open)
        {
            int last = Kind == DutyJob.Garbage ? 5 : 3; // rear doors, and the hatch of a garbage truck; ignored by models without them
            for (int door = 2; door <= last; door++)
            {
                if (open) Function.Call(Hash.SET_VEHICLE_DOOR_OPEN, Veh, door, false, false);
                else Function.Call(Hash.SET_VEHICLE_DOOR_SHUT, Veh, door, false);
            }
        }

        private void ShutDoors()
        {
            if (_doorsAt == 0) return;
            _doorsAt = 0;
            if (!VehLost) OpenRear(false);
        }

        private JobState Finish(JobContext ctx)
        {
            if (Kind == DutyJob.Garbage) OpenRear(false);
            if (Index < Pays) Done++;
            Log.Write(Kind + ": stop " + (Index + 1) + "/" + Route.Count + " finished, condition " + (int)Condition);
            return Next(ctx);
        }

        private void DropBag(JobContext ctx)
        {
            _bagReq.Cancel();
            if (_bag != null) ctx.Registry.Despawn(_bag);
            _bag = null;
        }

        private double Quality
        {
            get
            {
                double share = (double)Done / Pays;
                if (Kind != DutyJob.Garbage) return Condition / 100.0 * share;
                return share * (_elapsed <= _estimated ? 1.0 : _estimated / _elapsed);
            }
        }

        public override JobResult BuildCompletionResult(JobContext ctx)
        {
            PayRules.Payout p = Payout(ctx, Quality, true);
            return new JobResult
            {
                Fare = p.Fare, Tip = p.Tip, Total = p.Total, Miles = Miles, Stars = RatingRules.QualityToStars(Quality),
                BonusLabel = _elapsed <= _estimated ? Lang.T("bonus.punctual") : ""
            };
        }

        public override int ComputePartialPay(JobContext ctx) { return RoutePartial(ctx, Pays); }

        public override void Cleanup(JobContext ctx)
        {
            Hands.End(Game.Player.Character, ctx.Registry, null);
            DropBag(ctx);
            ShutDoors();
            _anim.Cancel();
        }
    }
}
