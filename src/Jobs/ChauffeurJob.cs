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
        private const int MinBoardMs = 30000, MostPauseMs = 120000, StopMs = 1500, FadeMs = 800;
        private const float StopReach = 10f, SpawnRange = 150f;
        private const double TooRough = 15;
        private static bool _toldRepair; // the "get it repaired" line is said once, until the limo is fit again
        private static readonly string[] Models = { "a_m_y_business_02", "a_f_m_bevhills_01", "a_m_m_business_01", "a_f_y_vinewood_01", "a_m_y_vinewood_01" };

        private enum Step { Leave, WalkIn, FadeOut, Inside, Board }

        public override int Progress { get { return _index * 10 + (int)_step; } }

        private readonly List<Stop> _route; // [0] is the pickup
        private readonly ModelRequest _pedReq = new ModelRequest();
        private Ped _vip;
        private int _vipHealth;
        private bool _spawnAsked, _resolved, _retried, _wantsOut, _driving;
        private readonly Stranded _stranded = new Stranded();
        private int _index = 1, _legFor = -1, _stepAt, _waitMs, _farMs, _boardMs = MinBoardMs;
        private int _stillAt, _gapAt, _boardTickAt, _pausedMs, _fadeInAt;
        private float _bestGap;
        private bool _braking;
        private float _legLength;
        private Step _step;
        private bool _leftThem;

        public override string FailKey { get { return _leftThem ? "chauffeur.gaveUp" : _vip != null && _vip.IsDead ? "job.fail.passenger" : base.FailKey; } }
        private Vector3 _spot, _door; // where the car stops, and the entrance they walk to
        private Vector3 _ring;        // the corona on the road where the car stops: blue at the pickup, yellow after; zero until placed
        private const float StopRing = 3.0f;
        private readonly JobGuide _guide = new JobGuide();
        private int _guideFrom;       // no objective before this, so it doesn't cover the client's line
        private VehicleSeat _seat;

#if DEVTOOLS
        /// <summary>For the dev test: the first place the client wants to visit.</summary>
        public static string DevVisit;
#endif

        public static WorkJob Create(Vehicle veh, JobContext ctx)
        {
            // A VIP is never sent to a car that looks rough: the player hears it once, before driving anywhere.
            if (!Presentable(veh))
            {
                if (!_toldRepair) { _toldRepair = true; Help.Show(Lang.C("chauffeur.needRepair"), 8000, true); }
                return null;
            }
            _toldRepair = false;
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

        /// <summary>Fit to collect a VIP: not burning, dented or with a failing engine. Public so the dispatcher can tell this apart from "no work nearby".</summary>
        public static bool Presentable(Vehicle v)
        {
            return v != null && v.Exists() && !v.IsDead && !v.IsOnFire && v.BodyHealth >= 850f && v.EngineHealth >= 400f;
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
                ctx.Blips.SetStop(_spot, Places.Name(_route[0]), BlipColor.Blue); // a person to collect: blue
            }
            else if (state == JobState.AtPickup)
            {
                _stillAt = 0;
                StartBoarding();
                return _boardMs * 2 + 10000 + MostPauseMs;
            }
            else if (state == JobState.ToDropoff)
            {
                _driving = true;
                if (_legFor != _index)
                {
                    _legFor = _index;
                    _resolved = false;
                    _ring = Vector3.Zero;
                    _spot = Pos(_route[_index]);
                    StartLeg(ctx, _spot, Places.Name(_route[_index]));
                    _legLength = Math.Max(1f, Veh.Position.DistanceTo(_spot));
                    if (_index == 1) ctx.Bars.ConfigureTwoMoney(Lang.T("bar.fare"), Lang.T("bar.tip"));
                    Subtitles.Show(Lang.C("chauffeur.dest", "dest", Places.Label(_route[_index])), 4500);
                    _guideFrom = Game.GameTime + 4600;
                }
                else MoveLeg(ctx, _spot, Places.Name(_route[_index]));
            }
            else if (state == JobState.AtDropoff)
            {
                EndLeg(ctx);
                _driving = false;
                _stillAt = 0;
                _step = Step.Leave;
                _stepAt = Game.GameTime;
                _farMs = 0;
                if (!Gone(_vip)) Function.Call(Hash.TASK_LEAVE_VEHICLE, _vip, Veh, 0);
                return 420000; // out, in, back and on board, with time for a client who got stuck on the way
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
            _pausedMs = 0;
            BoardRear(-99);
        }

        private bool BoardRear(int skip)
        {
            if (VehLost || Gone(_vip)) return false;
            VehicleSeat? seat = FreeSeat(Veh, 1, skip);
            if (!seat.HasValue) return false;
            _seat = seat.Value;
            _stepAt = _gapAt = _boardTickAt = Game.GameTime;
            _bestGap = float.MaxValue;
            Board(_vip, Veh, _seat);
            return true;
        }

        /// <summary>1 = in the car, -1 = gave up, 0 = still getting in. Tries a second seat before giving up.</summary>
        private int Boarding()
        {
            if (_vip.IsInVehicle(Veh)) return 1;
            if (!FreeSeat(Veh, 1).HasValue && !_vip.IsGettingIntoVehicle) Help.ShowThisFrame(Lang.C("work.full"));
            // Not getting any closer: stuck behind something until the safety net brings them round, so their patience doesn't run out meanwhile.
            int now = Game.GameTime, step = now - _boardTickAt;
            _boardTickAt = now;
            float gap = _vip.Position.DistanceTo(Veh.Position);
            if (gap < _bestGap - 1f) { _bestGap = gap; _gapAt = now; }
            if (now - _gapAt > 5000 && !_vip.IsGettingIntoVehicle && _pausedMs < MostPauseMs && step > 0 && step < 1000)
            {
                _stepAt += step;
                _pausedMs += step;
            }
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
            ParkReach = Roads.Reach(to, StopReach, 30f);
            _ring = JobGuide.KerbMark(to, ParkReach);
            ctx.Blips.MoveStop(to, Places.Name(_route[stop]), stop == 0 ? BlipColor.Blue : BlipColor.Yellow);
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
            // Out on the pavement before the limo is in sight, not appearing in front of it.
            if (!_spawnAsked && SpotResolver.Near(_spot, d, SpawnRange))
            {
                _spawnAsked = true;
                _spot = Roads.WaitingSpot(_spot);
                ParkReach = Roads.Reach(_spot, StopReach, 30f);
                _ring = JobGuide.KerbMark(_spot, ParkReach);
                ctx.Blips.MoveStop(_spot, Places.Name(_route[0]), BlipColor.Blue);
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
            bool quiet = JobGuide.RunnerTalking(Veh);
            _guide.Show("chauffeur.obj.pickup", quiet);
            JobGuide.Ring(_ring, CoronaKind.Pickup, StopRing, quiet);
            if (_vip != null && Rescue(ctx, 0)) return JobState.ToPickup;
            if (_vip == null || !Parked()) return JobState.ToPickup;

            // Scrapes were judged when the call was offered; here only a car nobody would get into counts.
            if (Veh.IsDead || Veh.IsOnFire || Function.Call<float>(Hash.GET_ENTITY_UPRIGHT_VALUE, Veh) < 0.5f)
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
                bool hard = brake && damage < 12;
                Condition = WorkRules.Clamp100(Condition - WorkRules.CrashLoss(damage, 0.35) - (hard && !_braking ? 4 : 0)); // one hard stop costs once
                _braking = hard;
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
            bool quiet = JobGuide.RunnerTalking(Veh) || Game.GameTime < _guideFrom;
            if (_wantsOut)
            {
                _guide.Show("taxi.stopBailOut", quiet);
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
                ParkReach = Roads.Reach(_spot, StopReach, 30f);
                _ring = JobGuide.KerbMark(_spot, ParkReach);
                MoveLeg(ctx, _spot, Places.Name(_route[_index]));
                return JobState.ToDropoff; // the place may have moved, so measure again first
            }
            _guide.Show("chauffeur.obj.drive", quiet);
            JobGuide.Ring(_ring, CoronaKind.Destination, StopRing, quiet);
            return _resolved && Parked() ? JobState.AtDropoff : JobState.ToDropoff;
        }

        /// <summary>Pulled in at the place and standing for a moment, not waiting at a red light short of it.</summary>
        private bool Parked()
        {
            bool at = (SpotResolver.HorizontalDistance(Veh.Position, _spot) <= ParkReach
                    || _ring != Vector3.Zero && SpotResolver.WithinTrigger(Veh.Position, _ring, StopRing + 2.5f, 4f)) // the corona always counts
                && Veh.Speed < 0.5f && Game.Player.Character.IsInVehicle(Veh);
            if (!at) { _stillAt = 0; return false; }
            if (_stillAt == 0) _stillAt = Game.GameTime;
            return Game.GameTime - _stillAt >= StopMs;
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
                    if (_vip.IsOnScreen) { Go(Step.FadeOut); return JobState.AtDropoff; } // through the door, not gone in a blink
                    Hide(true);
                    Go(Step.Inside);
                    return JobState.AtDropoff;

                case Step.FadeOut:
                    Function.Call(Hash.SET_ENTITY_ALPHA, _vip, Math.Max(0, 255 - ms * 255 / FadeMs), false);
                    if (ms < FadeMs) return JobState.AtDropoff;
                    Hide(true);
                    Function.Call(Hash.RESET_ENTITY_ALPHA, _vip);
                    Go(Step.Inside);
                    return JobState.AtDropoff;

                case Step.Inside:
                    bool carHere = SpotResolver.HorizontalDistance(Veh.Position, _spot) <= ParkReach + 20f; // anywhere they could have parked, with some slack
                    if (_farMs == 0) Help.ShowThisFrame(Lang.C(carHere || ms < _waitMs ? "chauffeur.waiting" : "chauffeur.leftBehind"));
                    if (ms < _waitMs || !carHere) return JobState.AtDropoff;
                    Hide(false);
                    Function.Call(Hash.SET_ENTITY_ALPHA, _vip, 0, false); // back out through the door
                    _fadeInAt = Game.GameTime;
                    StartBoarding();
                    _step = Step.Board;
                    return JobState.AtDropoff;

                default:
                    if (_fadeInAt != 0)
                    {
                        int faded = Game.GameTime - _fadeInAt;
                        if (faded >= FadeMs) { _fadeInAt = 0; Function.Call(Hash.RESET_ENTITY_ALPHA, _vip); }
                        else Function.Call(Hash.SET_ENTITY_ALPHA, _vip, faded * 255 / FadeMs, false);
                    }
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
            if (_vip != null && _vip.Exists()) Function.Call(Hash.RESET_ENTITY_ALPHA, _vip);
            if (_vip != null && _vip.Exists() && !_vip.IsDead && _vip.IsInVehicle()) Function.Call(Hash.TASK_LEAVE_VEHICLE, _vip, Veh, 0);
            if (_vip != null) ctx.Registry.Release(_vip);
            _vip = null;
        }
    }
}
