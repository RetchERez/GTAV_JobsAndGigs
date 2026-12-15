// Jobs & Gigs: Paper Route. Ride a bicycle past the houses on the route and throw a paper at each door.
// The paper flies to the point you are looking at and stops at whatever is in its way, so it has to reach the porch.
// A quick round earns the better tip, and there are a few spare papers for bad throws.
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
    public sealed class PaperJob : WorkJob
    {
        public const int Houses = 8;
        public const float FirstMax = 350f, Near = 40f, Far = 450f;
        public static readonly StopType[] Homes = { StopType.Home };
        private const int Spares = 5, LegMs = 300000, ThrowGapMs = 700;
        private const float ThrowRange = 32f, AtDoor = 3.5f;
        private const string ThrowDict = "weapons@projectile@", ThrowAnim = "throw_m_fb_stand";

        private readonly List<Stop> _route;
        private readonly ModelRequest _paperReq = new ModelRequest();
        private Prop _paper;
        private int _index, _thrown, _paperGoneAt, _nextThrowAt;
        private readonly AnimRequest _anim = new AnimRequest();
        private bool _resolved, _hinted, _flying, _missed;
        private int _thrownAt;
        private double _seconds;
        private readonly double _expected;
        private Vector3 _spot, _hand, _speed, _last;

        public static WorkJob Create(Vehicle veh, JobContext ctx)
        {
            Vector3 p = veh.Position;
            List<Stop> r = WorkRules.PickRoute(ctx.Stops, ctx.Picker, Homes, p.X, p.Y, Houses, FirstMax, Near, Far, GTA.World.CurrentTimeOfDay.Hours, ctx.Rng, (i, s) => StopFit.House(s));
            if (r.Count < 4) return null;
            StopFit.InOrder(r, 0, p.X, p.Y);
            return new PaperJob(veh, ctx, r);
        }

        private PaperJob(Vehicle veh, JobContext ctx, List<Stop> route) : base(DutyJob.PaperRoute, veh, ctx)
        {
            _route = route;
            double miles = 0;
            float x = veh.Position.X, y = veh.Position.Y;
            for (int i = 0; i < route.Count; i++)
            {
                miles += PayRules.RouteMiles(0, route[i].Distance2D(x, y));
                x = route[i].X; y = route[i].Y;
            }
            _expected = miles * 170 + route.Count * 12 + 30;
            Done = route.Count;
            Estimate = Payout(ctx, 0.8, false, miles).Total;
            Done = 0;
            OfferSummary = Lang.C("paper.offer", "count", route.Count, "area", Area(route[0]), "est", Money(Estimate)) + " (" + Lang.Miles(miles) + ")";
        }

        private int PapersLeft { get { return _route.Count + Spares - _thrown; } }

        public override int OnEnterState(JobState state, JobContext ctx)
        {
            if (state == JobState.ToPickup)
            {
                _paperReq.Begin("prop_cs_newspaper");
                _anim.Begin(ThrowDict);
                ctx.Bars.ConfigureProgressAndMoney(Lang.T("bar.paper"), Lang.T("bar.stops"), plain: true);
                return 0;
            }
            Stop s = _route[_index];
            _spot = Pos(s);
            _resolved = false;
            StartLeg(ctx, _spot, Places.Name(s));
            return LegMs;
        }

        public override JobState OnTimeout(JobState state, JobContext ctx)
        {
            if (state == JobState.ToPickup) return JobState.Idle;
            Feed("work.stopSkipped");
            return Next(state, ctx);
        }

        /// <summary>Houses take turns between two states, so each one gets its own timer.</summary>
        private JobState Next(JobState state, JobContext ctx)
        {
            EndLeg(ctx);
            _flying = false;
            _index++;
            if (_index >= _route.Count || PapersLeft <= 0) return Done > 0 ? JobState.Done : JobState.Interrupted;
            return state == JobState.ToDropoff ? JobState.AtDropoff : JobState.ToDropoff;
        }

        public override JobState OnTickState(JobState state, JobContext ctx, double dt)
        {
            if (state == JobState.ToPickup) return JobState.ToDropoff;
            if (VehLost) return JobState.Interrupted;
            Ped player = Game.Player.Character;
            int now = Game.GameTime;
            _seconds += dt;
            ctx.Bars.UpdateProgressAndCount(100f * PapersLeft / (_route.Count + Spares), Done, _route.Count);
            if (_paper != null && !_flying && now >= _paperGoneAt) { ctx.Registry.Despawn(_paper); _paper = null; }

            float d = SpotResolver.HorizontalDistance(player.Position, _spot);
            if (!_resolved && SpotResolver.Near(_spot, d))
            {
                _resolved = true;
                _spot = SpotResolver.ResolveFootSpot(_spot);
                MoveLeg(ctx, _spot, Places.Name(_route[_index]));
            }
            if (_flying)
            {
                if (!Fly(player)) return state;
                return Landed(state, ctx);
            }
            if (d > ThrowRange || now < _nextThrowAt || Math.Abs(player.Position.Z - _spot.Z) > 12f) return state;
            if (player.IsInVehicle() && !player.IsInVehicle(Veh)) return state;
            if (!_hinted)
            {
                _hinted = true;
                _nextThrowAt = now + 2500;
                Help.Show(Lang.C("paper.aim"), 5000, true);
                return state;
            }
            if (!Tap("paper.prompt.throw")) return state;

            _nextThrowAt = now + ThrowGapMs;
            _thrown++;
            Throw(player, ctx);
            return state;
        }

        private JobState Landed(JobState state, JobContext ctx)
        {
            Log.Write("Paper " + _thrown + " for house " + (_index + 1) + "/" + _route.Count + (_missed ? " missed, thrown from " : " delivered from ")
                + SpotResolver.HorizontalDistance(_hand, _spot).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m");
            if (!_missed)
            {
                Done++;
                Sounds.Play(SoundCue.OfferPhoneAccept);
                return Next(state, ctx);
            }
            if (PapersLeft <= 0)
            {
                Feed("paper.out");
                return Next(state, ctx);
            }
            Help.Show(Lang.C("paper.missed", "count", PapersLeft), 3000, true);
            return state;
        }

        /// <summary>The point in the middle of the screen: what the camera's line of sight hits, or a point well ahead.</summary>
        private static Vector3 LookingAt(Ped player)
        {
            Vector3 cam = GameplayCamera.Position, dir = GameplayCamera.Direction;
            Vector3 from = cam + dir * (cam.DistanceTo(player.Position) + 1.5f); // past the player and the bike
            RaycastResult hit = GTA.World.Raycast(from, from + dir * 60f, IntersectFlags.Everything, player);
            return hit.DidHit ? hit.HitPosition : from + dir * 25f;
        }

        private void Throw(Ped player, JobContext ctx)
        {
            _hand = player.Position + new Vector3(0f, 0f, 0.6f);
            Vector3 aim = LookingAt(player);
            float away = SpotResolver.HorizontalDistance(_hand, aim);
            float share = (float)DropRules.PaperShare(away);
            float t = (float)DropRules.PaperSeconds(away);
            _speed = new Vector3((aim.X - _hand.X) * share / t, (aim.Y - _hand.Y) * share / t, (float)DropRules.PaperRise(aim.Z - _hand.Z, t));
            _last = _hand;
            _thrownAt = Game.GameTime;
            _flying = true;
            _missed = true;

            if (!player.IsInVehicle() && _anim.Poll() == LoadStatus.Ready)
                Function.Call(Hash.TASK_PLAY_ANIM, player, ThrowDict, ThrowAnim, 8.0f, -4.0f, 900, 48, 0.0f, false, false, false);
            if (_paper != null) { ctx.Registry.Despawn(_paper); _paper = null; }
            if (_paperReq.Poll() != LoadStatus.Ready || !ctx.Registry.CanSpawnProp) return; // the throw still counts
            _paper = GTA.World.CreatePropNoOffset(_paperReq.Model, _hand, false);
            if (_paper == null || !_paper.Exists()) { _paper = null; return; }
            ctx.Registry.TrackProp(_paper);
            _paper.IsCollisionEnabled = false;
            _paper.IsPositionFrozen = true;
        }

        /// <summary>Moves the paper along its arc. True once it has hit something, with _missed telling whether that was the porch.</summary>
        private bool Fly(Ped player)
        {
            float t = (Game.GameTime - _thrownAt) / 1000f;
            Vector3 at = _hand + _speed * t - new Vector3(0f, 0f, (float)(0.5 * DropRules.Gravity) * t * t);
            RaycastResult hit = GTA.World.Raycast(_last, at, IntersectFlags.Everything, player);
            bool own = hit.DidHit && hit.HitEntity != null && Veh.Exists() && hit.HitEntity.Handle == Veh.Handle;
            bool stop = hit.DidHit && !own;
            if (!stop && t < 4f)
            {
                _last = at;
                if (_paper != null && _paper.Exists())
                {
                    Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, _paper, at.X, at.Y, at.Z, false, false, false);
                    Function.Call(Hash.SET_ENTITY_ROTATION, _paper, 0f, t * 720f, player.Heading, 2, true);
                }
                return false;
            }
            _flying = false;
            Vector3 end = stop ? hit.HitPosition : at;
            float z;
            if (SpotResolver.TryGetGroundZ(end.X, end.Y, end.Z + 0.5f, out z) && end.Z - z < 6f) end.Z = z; // off the wall and onto the ground
            _missed = !(SpotResolver.HorizontalDistance(end, _spot) <= DropRules.PaperReach && Math.Abs(end.Z - _spot.Z) < 4f)
                   && SpotResolver.HorizontalDistance(_hand, _spot) > AtDoor; // right at the door it can't miss
            if (_paper != null && _paper.Exists())
            {
                Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, _paper, end.X, end.Y, end.Z + 0.03f, false, false, false);
                Function.Call(Hash.SET_ENTITY_ROTATION, _paper, 0f, 0f, player.Heading, 2, true);
            }
            _paperGoneAt = Game.GameTime + 12000;
            return true;
        }

        /// <summary>Houses served, less a little for every wasted paper after the first and for a slow round.</summary>
        private double Quality { get { return (double)Done / _route.Count * Math.Min(1.0, (Done + 1.0) / Math.Max(1, _thrown)) * (_seconds <= _expected ? 1.0 : Math.Max(0.4, _expected / _seconds)); } }

        public override JobResult BuildCompletionResult(JobContext ctx)
        {
            PayRules.Payout p = Payout(ctx, Quality, true);
            return new JobResult { Fare = p.Fare, Tip = p.Tip, Total = p.Total, Miles = Miles, Stars = RatingRules.QualityToStars(Quality) };
        }

        public override int ComputePartialPay(JobContext ctx) { return RoutePartial(ctx, _route.Count); }

        public override void Cleanup(JobContext ctx)
        {
            _paperReq.Cancel();
            _anim.Cancel();
            if (_paper != null) ctx.Registry.Despawn(_paper);
            _paper = null;
        }
    }
}
