// Jobs & Gigs: Chauffeur. One VIP in a stretch limo: pick up, two or three stops where you wait for them, then the last drop-off.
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
    public sealed class ChauffeurJob : WorkJob
    {
        private const int MinBoardMs = 30000;
        private const double TooRough = 15;
        private static readonly string[] Models = { "a_m_y_business_02", "a_f_m_bevhills_01", "a_m_m_business_01", "a_f_y_vinewood_01", "a_m_y_vinewood_01" };

        private enum Step { Leave, WalkIn, Inside, Board }

        public override int Progress { get { return _index * 10 + (int)_step; } }

        private readonly List<Stop> _route; // [0] is the pickup
        private readonly ModelRequest _pedReq = new ModelRequest();
        private Ped _vip;
        private int _vipHealth;
        private bool _spawnAsked, _resolved, _retried, _wantsOut, _driving;
        private readonly Stranded _stranded = new Stranded();
        private int _index = 1, _legFor = -1, _stepAt, _waitMs, _farMs, _boardMs = MinBoardMs;
        private float _legLength;
        private Step _step;
        private bool _leftThem;

        public override string FailKey { get { return _leftThem ? "chauffeur.gaveUp" : _vip != null && _vip.IsDead ? "job.fail.passenger" : base.FailKey; } }
        private Vector3 _spot, _door; // where the car stops, and the entrance they walk to
        private VehicleSeat _seat;

#if DEVTOOLS
        /// <summary>For the dev test: the first place the client wants to visit.</summary>
        public static string DevVisit;
#endif

        public static WorkJob Create(Vehicle veh, JobContext ctx)
        {
            Vector3 p = veh.Position;
#if DEVTOOLS
            string visit = DevVisit;
#else
            const string visit = null;
#endif
            // Pick up where they are staying, visit one or two places that suit them, then back to a hotel or home.
            int count = 3 + ctx.Rng.Next(2);
            List<Stop> r = WorkRules.PickRoute(ctx.Stops, ctx.Picker, new[] { StopType.TaxiDest, StopType.Home, StopType.Business }, p.X, p.Y, count,
                6000f, 400f, 4500f, GTA.World.CurrentTimeOfDay.Hours, ctx.Rng,
                (i, s) => i == 0 || i == count - 1 ? StopFit.VipHome(s) : visit != null && i == 1 ? s.Id == visit : StopFit.VipPlace(s));
#if DEVTOOLS
            if (r.Count < count && visit != null) { DevVisit = null; return Create(veh, ctx); }
#endif
            return r.Count < count ? null : new ChauffeurJob(veh, ctx, r);
        }

        private ChauffeurJob(Vehicle veh, JobContext ctx, List<Stop> r) : base(DutyJob.Chauffeur, veh, ctx)
        {
            _route = r;
            double miles = 0;
            for (int i = 1; i < r.Count; i++) miles += PayRules.RouteMiles(0, r[i].Distance2D(r[i - 1].X, r[i - 1].Y));
            Done = r.Count - 1;
            Estimate = Payout(ctx, 0.8, false, miles).Total;
            Done = 0;
            OfferSummary = Lang.C("chauffeur.offer", "count", r.Count - 1, "area", Area(r[0]), "est", Money(Estimate)) + " (" + Lang.Miles(miles) + ")";
            _spot = Pos(r[0]);
        }

        public override int OnEnterState(JobState state, JobContext ctx)
        {
            if (state == JobState.ToPickup)
            {
                Target = _spot;
                ctx.Blips.SetStop(_spot, Places.Name(_route[0]), BlipColor.Yellow);
            }
            else if (state == JobState.AtPickup)
            {
                StartBoarding();
                return _boardMs * 2 + 10000;
            }
            else if (state == JobState.ToDropoff)
            {
                _driving = true;
                if (_legFor != _index)
                {
                    _legFor = _index;
                    _resolved = false;
                    _spot = Pos(_route[_index]);
                    StartLeg(ctx, _spot, Places.Name(_route[_index]));
                    _legLength = Math.Max(1f, Veh.Position.DistanceTo(_spot));
                    if (_index == 1) ctx.Bars.ConfigureTwoMoney(Lang.T("bar.fare"), Lang.T("bar.tip"));
                    Subtitles.Show(Lang.C("chauffeur.dest", "dest", Places.Label(_route[_index])), 4500);
                }
                else MoveLeg(ctx, _spot, Places.Name(_route[_index]));
            }
            else if (state == JobState.AtDropoff)
            {
                EndLeg(ctx);
                _driving = false;
                _step = Step.Leave;
                _stepAt = Game.GameTime;
                _farMs = 0;
                if (!Gone(_vip)) Function.Call(Hash.TASK_LEAVE_VEHICLE, _vip, Veh, 0);
                return 300000;
            }
            return 0;
        }

        public override JobState OnTimeout(JobState state, JobContext ctx)
        {
            return state == JobState.AtDropoff ? JobState.Interrupted : JobState.Idle; // stuck halfway is not a finished booking
        }

        private static int WalkMs(float metres) { return (int)(metres / 1.2f * 1000f); }

        private void StartBoarding()
        {
            _retried = false;
            _boardMs = VehLost || Gone(_vip) ? MinBoardMs : Math.Max(MinBoardMs, 15000 + WalkMs(_vip.Position.DistanceTo(Veh.Position)));
            _stepAt = Game.GameTime;
            BoardRear(-99);
        }

        private bool BoardRear(int skip)
        {
            if (VehLost || Gone(_vip)) return false;
            VehicleSeat? seat = FreeSeat(Veh, 1, skip);
            if (!seat.HasValue) return false;
            _seat = seat.Value;
            _stepAt = Game.GameTime;
            Board(_vip, Veh, _seat);
            return true;
        }

        /// <summary>1 = in the car, -1 = gave up, 0 = still getting in. Tries a second seat before giving up.</summary>
        private int Boarding()
        {
            if (_vip.IsInVehicle(Veh)) return 1;
            if (!FreeSeat(Veh, 1).HasValue && !_vip.IsGettingIntoVehicle) Help.ShowThisFrame(Lang.C("work.full"));
            if (Game.GameTime - _stepAt < _boardMs) return 0;
            if (_retried) return -1;
            _retried = true;
            return BoardRear((int)_seat) ? 0 : -1;
        }

        public override JobState OnTickState(JobState state, JobContext ctx, double dt)
        {
            Ped player = Game.Player.Character;
            if (VehLost) return JobState.Interrupted;
            if (_vip != null)
            {
                if (!_vip.Exists()) return JobState.Interrupted;
                // Riding along, a crash only costs comfort unless it kills them. On foot it counts when the player did it.
                bool riding = _vip.IsInVehicle(Veh);
                if (_vip.IsDead || _vip.Health < _vipHealth - 5)
                {
                    HurtSomeone = _vip.IsDead && riding || !riding && HurtByPlayer(_vip);
                    if (HurtSomeone) return JobState.Failed;
                    if (_vip.IsDead) return JobState.Interrupted;
                    _vipHealth = _vip.Health;
                }
            }
            if (state == JobState.ToPickup) return ToPickup(player, ctx);
            if (state == JobState.AtPickup)
            {
                if (_vip != null && Rescue(ctx, 0)) StartBoarding();
                int b = _vip == null ? -1 : Boarding();
                return b == 0 ? state : (b > 0 ? JobState.ToDropoff : GaveUp(ctx));
            }
            return state == JobState.ToDropoff ? Drive(player, ctx) : AtStop(player, ctx, dt);
        }

        /// <summary>The safety net: brings the client to the roadside when the car can't get to them.</summary>
        private bool Rescue(JobContext ctx, int stop)
        {
            Vector3 to;
            if (!_stranded.Check(_vip, _spot, Veh, true, out to)) return false;
            Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, _vip);
            _vip.Position = to;
            _spot = to;
            Target = to;
            ParkReach = Roads.Reach(to, 24f, 45f);
            ctx.Blips.MoveStop(to, Places.Name(_route[stop]), BlipColor.Yellow);
            return true;
        }

        private JobState GaveUp(JobContext ctx)
        {
            Feed("work.cantBoard");
            WalkAway(ref _vip, ctx);
            return JobState.Interrupted;
        }

        private JobState ToPickup(Ped player, JobContext ctx)
        {
            float d = SpotResolver.HorizontalDistance(player.Position, _spot);
            if (!_spawnAsked && SpotResolver.Near(_spot, d))
            {
                _spawnAsked = true;
                _spot = Roads.WaitingSpot(_spot);
                ParkReach = Roads.Reach(_spot, 24f, 45f);
                ctx.Blips.MoveStop(_spot, Places.Name(_route[0]), BlipColor.Yellow);
                _pedReq.Begin(Models[ctx.Rng.Next(Models.Length)]);
                return JobState.ToPickup; // the place may have moved, so measure again first
            }
            if (_spawnAsked && _vip == null)
            {
                LoadStatus st = _pedReq.Poll();
                if (st == LoadStatus.Loading) return JobState.ToPickup;
                if (st == LoadStatus.Ready) _vip = CreatePed(_pedReq, _spot, _route[0].Heading, ctx, ctx.Registry.PassengersGroup);
                if (_vip == null) return JobState.Interrupted;
                _vipHealth = _vip.Health;
            }
            if (_vip != null && Rescue(ctx, 0)) return JobState.ToPickup;
            if (_vip == null || d > ParkReach || !player.IsInVehicle(Veh) || Veh.Speed > 0.5f) return JobState.ToPickup;

            if (VehicleCheck.IsDamagedOrUnsafe(Veh) || Veh.BodyHealth < 850f)
            {
                Subtitles.Show(Lang.C("chauffeur.refuse"), 4500);
                Speech.Say(_vip, NpcSpeech.Dismiss);
                WalkAway(ref _vip, ctx);
                return JobState.Interrupted;
            }
            Speech.Say(_vip, NpcSpeech.Greet);
            return JobState.AtPickup;
        }

        private JobState Drive(Ped player, JobContext ctx)
        {
            double damage;
            bool brake;
            if (PollVehicle(Veh, out damage, out brake))
            {
                double before = Condition;
                Condition = WorkRules.Clamp100(Condition - WorkRules.CrashLoss(damage, 0.35) - (brake && damage < 12 ? 4 : 0));
                if (before > 60 && Condition <= 60 || before > 35 && Condition <= 35)
                {
                    Speech.Say(_vip, NpcSpeech.Annoyed);
                    Subtitles.Show(Lang.C("chauffeur.complain"), 3500);
                }
                if (!_wantsOut && Condition <= TooRough)
                {
                    _wantsOut = true;
                    Subtitles.Show(Lang.C("taxi.react.bailout"), 4500);
                }
                PayRules.Payout p = Payout(ctx, Condition / 100.0, true, ctx.Blips.RouteMiles);
                Estimate = p.Total;
                ctx.Bars.UpdateTwoMoney(p.Fare, p.Tip);
            }
            if (_wantsOut)
            {
                Help.ShowThisFrame(Lang.C("taxi.stopBailOut"));
                if (Veh.Speed > 1f) return JobState.ToDropoff;
                Function.Call(Hash.TASK_LEAVE_VEHICLE, _vip, Veh, 0);
                ctx.Registry.Release(_vip);
                _vip = null;
                return JobState.Interrupted;
            }

            float d = SpotResolver.HorizontalDistance(Veh.Position, _spot);
            if (!_resolved && SpotResolver.Near(_spot, d))
            {
                _resolved = true;
                _door = SpotResolver.ResolveFootSpot(_spot);
                _spot = Roads.WaitingSpot(_spot);
                // An entrance on another level or a long way off would leave them searching for a way in.
                Vector3 toDoor = _door - _spot;
                float walk = SpotResolver.HorizontalDistance(_door, _spot);
                if (walk > 18f || Math.Abs(toDoor.Z) > 4f)
                    _door = SpotResolver.ResolveFootSpot(_spot + new Vector3(toDoor.X, toDoor.Y, 0f) * (12f / Math.Max(walk, 1f)));
                ParkReach = Roads.Reach(_spot, 24f, 45f);
                MoveLeg(ctx, _spot, Places.Name(_route[_index]));
                return JobState.ToDropoff; // the place may have moved, so measure again first
            }
            return _resolved && d <= ParkReach && Veh.Speed < 0.5f && player.IsInVehicle(Veh) ? JobState.AtDropoff : JobState.ToDropoff;
        }

        private JobState AtStop(Ped player, JobContext ctx, double dt)
        {
            int ms = Game.GameTime - _stepAt;
            bool last = _index == _route.Count - 1;

            // Driving off without them: a warning, then the job fails after a minute.
            if (!last && SpotResolver.HorizontalDistance(player.Position, _spot) > 200f)
            {
                _farMs += (int)(dt * 1000);
                Help.ShowThisFrame(Lang.C("chauffeur.leftBehind"));
                if (_farMs > 60000) { _leftThem = true; return JobState.Failed; }
            }
            else _farMs = 0;

            switch (_step)
            {
                case Step.Leave:
                    if (_vip.IsInVehicle() && ms < 8000) return JobState.AtDropoff;
                    Done++;
                    if (last)
                    {
                        Speech.Say(_vip, Condition >= 60 ? NpcSpeech.Thanks : NpcSpeech.Bye);
                        WalkAway(ref _vip, ctx);
                        return JobState.Done;
                    }
                    Function.Call(Hash.TASK_FOLLOW_NAV_MESH_TO_COORD, _vip, _door.X, _door.Y, _door.Z, 1.0f, 80000, 0.5f, false, 0f);
                    _waitMs = 9000 + ctx.Rng.Next(5000);
                    Subtitles.Show(Lang.C("chauffeur.wait"), 4500);
                    Go(Step.WalkIn);
                    Log.Write("Chauffeur: at " + _route[_index].Id + ", the client walks " + _spot.DistanceTo(_door).ToString("0") + " m");
                    return JobState.AtDropoff;

                case Step.WalkIn:
                    float left = _vip.Position.DistanceTo(_door);
                    int most = Math.Min(50000, 8000 + WalkMs(_spot.DistanceTo(_door) + 24f));
                    if (left > 1.6f && (ms < most || ms < most + 10000 && _vip.IsOnScreen)) return JobState.AtDropoff;
                    if (left > 4f) Log.Write("Chauffeur: the client didn't reach the entrance, " + left.ToString("0") + " m short");
                    Hide(true);
                    Go(Step.Inside);
                    return JobState.AtDropoff;

                case Step.Inside:
                    bool carHere = SpotResolver.HorizontalDistance(Veh.Position, _spot) <= ParkReach + 20f; // anywhere they could have parked, with some slack
                    if (_farMs == 0) Help.ShowThisFrame(Lang.C(carHere || ms < _waitMs ? "chauffeur.waiting" : "chauffeur.leftBehind"));
                    if (ms < _waitMs || !carHere) return JobState.AtDropoff;
                    Hide(false);
                    StartBoarding();
                    _step = Step.Board;
                    return JobState.AtDropoff;

                default:
                    if (Rescue(ctx, _index)) StartBoarding();
                    int b = Boarding();
                    if (b == 0) return JobState.AtDropoff;
                    if (b < 0) return GaveUp(ctx);
                    _index++;
                    return JobState.ToDropoff;
            }
        }

        private void Go(Step next) { _step = next; _stepAt = Game.GameTime; }

        private void Hide(bool hide)
        {
            _vip.IsVisible = !hide;
            _vip.IsCollisionEnabled = !hide;
            _vip.IsPositionFrozen = hide;
            _vip.IsInvincible = hide;
            if (hide) Function.Call(Hash.CLEAR_PED_TASKS, _vip);
        }

        public override int ComputePartialPay(JobContext ctx) 
        {
            // Getting out early still pays for the distance covered.
            double share = _driving && !VehLost ? Math.Max(0, Math.Min(1, 1.0 - Veh.Position.DistanceTo(_spot) / _legLength)) : 0;
            return RoutePartial(ctx, _route.Count - 1, share);
        }

        public override void Cleanup(JobContext ctx)
        {
            _pedReq.Cancel();
            if (_vip != null && _vip.Exists() && !_vip.IsVisible) Hide(false);
            if (_vip != null && _vip.Exists() && !_vip.IsDead && _vip.IsInVehicle()) Function.Call(Hash.TASK_LEAVE_VEHICLE, _vip, Veh, 0);
            if (_vip != null) ctx.Registry.Release(_vip);
            _vip = null;
        }
    }
}
