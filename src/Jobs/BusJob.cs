// Jobs & Gigs: Bus Driver. Six stops in a line; people get on and off. At most 4 exist at once (entity budget).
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
    public sealed class BusJob : WorkJob
    {
        private const int BoardMs = 8000, MostBoardMs = 40000, StopMs = 1500; // boarding: 8 s plus the walk; StopMs: standing at the stop before the doors open
        private const float StopReach = 14f, SpawnRange = 150f;
        private const float Hurry = 2.0f; // they jog to the bus, so nobody keeps the driver waiting
        private static readonly string[] Models = { "a_m_y_hipster_01", "a_f_y_hipster_01", "a_m_m_business_01", "a_m_m_soucent_01", "a_f_y_soucent_01", "a_m_m_farmer_01" };

        private readonly List<Stop> _route;
        private readonly ModelRequest _pedReq = new ModelRequest();
        private readonly List<Ped> _waiting = new List<Ped>();
        private readonly List<Ped> _riding = new List<Ped>();
        private readonly List<int> _getOff = new List<int>(); // stop index for each rider
        private readonly List<Ped> _leaving = new List<Ped>();
        private int _index, _legFor = -1, _stepAt, _toSpawn, _boardMs = BoardMs, _stillAt;
        private bool _resolved, _boardingStarted, _braking;
        private Vector3 _spot;
        private Vector3 _ring;                 // the yellow corona on the road at the stop, zero until the stop is placed
        private const float StopRing = 3.0f;
        private readonly JobGuide _guide = new JobGuide();

        public static WorkJob Create(Vehicle veh, JobContext ctx)
        {
            // Coaches make longer trips between stops than city and airport buses.
            bool coach = veh.Model.Hash == Markers.Hash("coach");
            Vector3 p = veh.Position;
            // Airport buses start at a terminal and serve hotels and the centre; the rest serve any public place.
            bool airport = veh.Model.Hash == Markers.Hash("airbus") || veh.Model.Hash == Markers.Hash("rentalbus");
            List<Stop> r = WorkRules.PickRoute(ctx.Stops, ctx.Picker, new[] { StopType.TaxiDest }, p.X, p.Y, coach ? 4 : 5 + ctx.Rng.Next(3),
                coach || airport ? 9000f : 2500f, coach ? 1500f : 350f, coach || airport ? 6000f : 1800f, 12, ctx.Rng,
                (i, s) => !airport ? StopFit.Bus(s) : i == 0 ? StopFit.AirportTerminal(s) : StopFit.AirportRun(s));
            StopFit.InOrder(r, airport ? 1 : 0, p.X, p.Y);
            return r.Count < 3 ? null : new BusJob(veh, ctx, r);
        }

        private BusJob(Vehicle veh, JobContext ctx, List<Stop> r) : base(DutyJob.Bus, veh, ctx)
        {
            _route = r;
            double miles = PayRules.RouteMiles(0, r[0].Distance2D(veh.Position.X, veh.Position.Y)); // the trip to the first stop is paid too
            for (int i = 1; i < r.Count; i++) miles += PayRules.RouteMiles(0, r[i].Distance2D(r[i - 1].X, r[i - 1].Y));
            Done = r.Count;
            Estimate = Payout(ctx, 0.8, false, miles).Total;
            Done = 0;
            OfferSummary = Lang.C("bus.offer", "count", r.Count, "area", Area(r[0]), "est", Money(Estimate)) + " (" + Lang.Miles(miles) + ")";
        }

        public override int OnEnterState(JobState state, JobContext ctx)
        {
            if (state == JobState.ToPickup) ctx.Bars.ConfigureProgressAndMoney(Lang.T("bar.comfort"), Lang.T("bar.stops"));
            else if (state == JobState.ToDropoff)
            {
                Stop s = _route[_index];
                if (_legFor != _index)
                {
                    _legFor = _index;
                    _resolved = false;
                    _ring = Vector3.Zero;
                    _spot = Pos(s);
                    StartLeg(ctx, _spot, Places.Name(s));
                }
            }
            else if (state == JobState.AtDropoff)
            {
                EndLeg(ctx);
                _stillAt = 0;
                _stepAt = Game.GameTime;
                _boardingStarted = false;
                LetRidersOff();
                return 60000;
            }
            return 0;
        }

        private bool Last { get { return _index == _route.Count - 1; } }

        private void LetRidersOff()
        {
            for (int i = _riding.Count - 1; i >= 0; i--)
            {
                if (!Last && _getOff[i] > _index) continue;
                Ped p = _riding[i];
                _riding.RemoveAt(i);
                _getOff.RemoveAt(i);
                if (Gone(p)) continue;
                Function.Call(Hash.TASK_LEAVE_VEHICLE, p, Veh, 0);
                _leaving.Add(p);
            }
        }

        public override JobState OnTimeout(JobState state, JobContext ctx)
        {
            if (state == JobState.ToDropoff) Feed("work.stopSkipped");
            else if (state != JobState.AtDropoff) return JobState.Idle;
            return NextStop(ctx);
        }

        private JobState NextStop(JobContext ctx)
        {
            SendAway(_waiting, ctx);
            SendAway(_leaving, ctx);
            _pedReq.Cancel();
            _toSpawn = 0;
            if (Last) return Done > 0 ? JobState.Done : JobState.Interrupted;
            _index++;
            return JobState.ToDropoff;
        }

        private static void SendAway(List<Ped> list, JobContext ctx)
        {
            for (int i = 0; i < list.Count; i++)
            {
                Ped p = list[i];
                WalkAway(ref p, ctx);
            }
            list.Clear();
        }

        public override JobState OnTickState(JobState state, JobContext ctx, double dt)
        {
            if (state == JobState.ToPickup) return JobState.ToDropoff;
            if (VehLost) return JobState.Interrupted;
            double damage;
            bool brake;
            if (PollVehicle(Veh, out damage, out brake))
            {
                bool hard = brake && damage < 12;
                Condition = WorkRules.Clamp100(Condition - WorkRules.CrashLoss(damage, 0.2) - (hard && !_braking ? 4 : 0)); // one hard stop costs once, however long it lasts
                _braking = hard;
            }
            ctx.Bars.UpdateProgressAndCount((float)Condition, Done, _route.Count);
            if (Condition <= 0)
            {
                Feed("bus.allOff");
                return JobState.Interrupted;
            }
            return state == JobState.ToDropoff ? Drive(ctx) : AtStop(ctx);
        }

        private JobState Drive(JobContext ctx)
        {
            float d = SpotResolver.HorizontalDistance(Veh.Position, _spot);
            // Resolved well before the bus is in sight, so the people waiting are already there when it comes round the corner.
            if (!_resolved && SpotResolver.Near(_spot, d, SpawnRange))
            {
                _resolved = true;
                _spot = Roads.WaitingSpot(_spot);
                ParkReach = Roads.Reach(_spot, StopReach, 30f); // a stop set back from the road still gets a reach the bus can make
                _ring = JobGuide.KerbMark(_spot, ParkReach);
                MoveLeg(ctx, _spot, Places.Name(_route[_index]));
                if (!Last)
                {
                    _toSpawn = 1 + ctx.Rng.Next(2);
                    _pedReq.Begin(Models[ctx.Rng.Next(Models.Length)]);
                }
                return JobState.ToDropoff; // the place may have moved, so measure again first
            }
            if (_toSpawn > 0 && _pedReq.Poll() == LoadStatus.Ready)
            {
                for (int i = 0; i < _toSpawn && ctx.Registry.CanSpawnPed; i++)
                {
                    Ped p = GTA.World.CreatePed(_pedReq.Model, _spot + new Vector3(i * 0.9f, i * 0.5f, 0f), _route[_index].Heading);
                    if (p == null || !p.Exists()) continue;
                    ctx.Registry.Track(p, ctx.Registry.PassengersGroup);
                    p.AlwaysKeepTask = true;
                    Function.Call(Hash.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS, p, true);
                    _waiting.Add(p);
                }
                _toSpawn = 0;
                _pedReq.ReleaseModel();
            }
            bool quiet = JobGuide.RunnerTalking(Veh);
            _guide.Show("bus.obj.drive", quiet);
            JobGuide.Ring(_ring, CoronaKind.Destination, StopRing, quiet);
            // Pulled in at the stop, by the front door, and standing: not a red light short of it. The corona always counts.
            Vector3 door = Door();
            bool atStop = _resolved && (SpotResolver.HorizontalDistance(door, _spot) <= ParkReach
                    || _ring != Vector3.Zero && SpotResolver.WithinTrigger(door, _ring, StopRing + 2f, 4f))
                && Veh.Speed < 0.5f && Game.Player.Character.IsInVehicle(Veh);
            if (!atStop) { _stillAt = 0; return JobState.ToDropoff; }
            if (_stillAt == 0) _stillAt = Game.GameTime;
            return Game.GameTime - _stillAt >= StopMs ? JobState.AtDropoff : JobState.ToDropoff;
        }

        /// <summary>The front door: the front of the bus on the kerb side.</summary>
        private Vector3 Door()
        {
            Vector3 max = Veh.Model.Dimensions.Item2;
            return Veh.GetOffsetPosition(new Vector3(max.X, max.Y * 0.6f, 0f));
        }

        private JobState AtStop(JobContext ctx)
        {
            int ms = Game.GameTime - _stepAt;
            // People get off and on at the same time.
            bool stillLeaving = false;
            for (int i = _leaving.Count - 1; i >= 0; i--)
            {
                Ped p = _leaving[i];
                if (!Gone(p) && p.IsInVehicle()) { stillLeaving = true; continue; }
                WalkAway(ref p, ctx);
                _leaving.RemoveAt(i);
            }

            if (!_boardingStarted)
            {
                _boardingStarted = true;
                int taken = -99;
                float far = 0f;
                for (int i = 0; i < _waiting.Count; i++)
                    if (!Gone(_waiting[i])) far = System.Math.Max(far, _waiting[i].Position.DistanceTo(Door()));
                _boardMs = System.Math.Min(MostBoardMs, BoardMs + (int)(far / 1.2f * 1000f)); // as long as a walk to the door takes
                for (int i = 0; i < _waiting.Count; i++)
                {
                    VehicleSeat? seat = FreeSeat(Veh, 1, taken);
                    if (Gone(_waiting[i]) || !seat.HasValue) continue;
                    taken = (int)seat.Value;
                    Board(_waiting[i], Veh, seat.Value, Hurry);
                }
                return JobState.AtDropoff;
            }

            for (int i = _waiting.Count - 1; i >= 0; i--)
            {
                Ped p = _waiting[i];
                if (Gone(p))
                {
                    if (p != null && p.Exists() && HurtByPlayer(p)) Condition = WorkRules.Clamp100(Condition - 40);
                    if (p != null) ctx.Registry.Release(p);
                    _waiting.RemoveAt(i);
                    continue;
                }
                if (!p.IsInVehicle(Veh)) continue;
                _waiting.RemoveAt(i);
                _riding.Add(p);
                _getOff.Add(_index + 1 + ctx.Rng.Next(2));
            }
            // Nobody is left with one foot in the door: whoever is climbing in gets a few seconds more.
            bool climbing = false;
            for (int i = 0; i < _waiting.Count && ms >= _boardMs; i++) climbing |= _waiting[i].IsGettingIntoVehicle && _waiting[i].Position.DistanceTo(Veh.Position) < 9f;
            if (_waiting.Count > 0 && ms >= _boardMs && !climbing) Log.Write("Bus: " + _waiting.Count + " didn't get on in time");
            if ((_waiting.Count > 0 || stillLeaving) && (ms < _boardMs || climbing && ms < _boardMs + 4000)) { Help.ShowThisFrame(Lang.C("bus.wait")); return JobState.AtDropoff; }
            Done++;
            return NextStop(ctx);
        }

        public override int ComputePartialPay(JobContext ctx) { return RoutePartial(ctx, _route.Count); }

        public override void Cleanup(JobContext ctx)
        {
            _pedReq.Cancel();
            for (int i = 0; i < _riding.Count; i++)
                if (!Gone(_riding[i]) && !VehLost) Function.Call(Hash.TASK_LEAVE_VEHICLE, _riding[i], Veh, 0);
            for (int i = 0; i < _riding.Count; i++) if (_riding[i] != null) ctx.Registry.Release(_riding[i]);
            _riding.Clear();
            SendAway(_waiting, ctx);
            SendAway(_leaving, ctx);
        }
    }
}
