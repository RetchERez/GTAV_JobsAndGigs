// Jobs & Gigs: Air Cargo. Fly crates from a country airfield to yards in Blaine County. Red smoke marks each target; the crate
// comes down on a parachute and drifts along the way you were flying, so it has to go a little early. Then land back at the nearest airfield. The city airport is left alone, because its runways are a police matter.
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
    public sealed class AirCargoJob : WorkJob
    {
        public const int Drops = 3;
        public const float Near = 900f, Far = 4500f;
        private const int Spares = 2, LegMs = 600000, LandMs = 900000;
        private const float CueRange = 400f, FieldRange = 900f; // FieldRange: anywhere on the airfield, whichever end of the runway the plane rolls out at
        private const float LandCorona = 10f, CoronaRange = 1500f; // a yellow corona marks the apron for the landing; drops get none, as Rockstar's air drops have none
        public static readonly StopType[] Yards = { StopType.TruckDest };

        private readonly List<Stop> _drops;
        private readonly Stop _field;
        private const float SmokeRange = 1200f;
        private const string SmokeAsset = "core", SmokeName = "exp_grd_flare";

        private readonly ModelRequest _crateReq = new ModelRequest(), _chuteReq = new ModelRequest();
        private Prop _crate, _chute;
        private Vector3 _dropFrom, _dropSpeed;
        private float _crateBottom;
        private int _droppedAt, _smoke = -1;
        private bool _falling;
        private int _index, _thrown, _crateGoneAt, _resultAt;
        private bool _hit, _resolved;
        private double _score, _hitScore;
        private Vector3 _spot, _legFrom;
        private readonly string _objDrop, _objLand; // built once, not every frame

        public static WorkJob Create(Vehicle veh, JobContext ctx)
        {
            Vector3 p = veh.Position;
            Stop field = JobTable.NearestBase(ctx.Stops, JobTable.Find(DutyJob.AirCargo), p.X, p.Y);
            if (field == null) return null;
            List<Stop> r = WorkRules.PickRoute(ctx.Stops, ctx.Picker, Yards, field.X, field.Y, Drops, Far, Near, Far,
                GTA.World.CurrentTimeOfDay.Hours, ctx.Rng, (i, s) => StopFit.AirDrop(s), true);
            return r.Count < 2 ? null : new AirCargoJob(veh, ctx, r, field);
        }

        private AirCargoJob(Vehicle veh, JobContext ctx, List<Stop> drops, Stop field) : base(DutyJob.AirCargo, veh, ctx)
        {
            _drops = drops;
            _field = field;
            double miles = 0;
            float x = veh.Position.X, y = veh.Position.Y;
            for (int i = 0; i <= drops.Count; i++)
            {
                Stop s = i < drops.Count ? drops[i] : field;
                miles += PayRules.RouteMiles(0, s.Distance2D(x, y));
                x = s.X; y = s.Y;
            }
            Done = drops.Count;
            Estimate = Payout(ctx, 0.8, false, miles).Total;
            Done = 0;
            OfferSummary = Lang.C("aircargo.offer", "count", drops.Count, "est", Money(Estimate)) + " (" + Lang.Miles(miles) + ")";
            _objDrop = Lang.C("aircargo.obj.drop");
            _objLand = Lang.C("aircargo.obj.land");
        }

        private bool Returning { get { return _index >= _drops.Count; } }

        // Drops take turns between ToDropoff and AtPickup, so each one gets its own timer. AtDropoff is the flight home.
        private JobState StateNow { get { return Returning ? JobState.AtDropoff : _index % 2 == 0 ? JobState.ToDropoff : JobState.AtPickup; } }

        public override int OnEnterState(JobState state, JobContext ctx)
        {
            if (state == JobState.ToPickup)
            {
                ctx.Bars.ConfigureProgressAndMoney(Lang.T("bar.aircargo"), Lang.T("bar.loads"));
                _crateReq.Begin("prop_box_wood02a");
                _chuteReq.Begin("p_cargo_chute_s");
                Function.Call(Hash.REQUEST_NAMED_PTFX_ASSET, SmokeAsset);
                return 0;
            }
            Stop s = Returning ? _field : _drops[_index];
            _spot = Pos(s);
            _resolved = false;
            _legFrom = Game.Player.Character.Position;
            Target = _spot;
            // A drop shows the area a crate counts in, like Rockstar's own drop zones; the airfield is a plain destination.
            ctx.Blips.SetStop(_spot, Places.Name(s), BlipColor.Yellow, BlipSprite.Standard, false, Returning ? 0f : (float)DropRules.CrateOnTarget);
            if (!Returning && _index == 0) Help.ShowOnce("aircargo.start", Lang.C("aircargo.start"));
            return Returning ? LandMs : LegMs;
        }

        public override JobState OnTimeout(JobState state, JobContext ctx)
        {
            if (state == JobState.AtDropoff) { Feed("aircargo.notLanded"); return JobState.Interrupted; } // never landed: paid for the drops only
            if (state == JobState.ToPickup) return JobState.Idle;
            Feed("work.stopSkipped");
            return Next();
        }

        private JobState Next()
        {
            StopSmoke();
            Miles += PayRules.RouteMiles(0, SpotResolver.HorizontalDistance(_legFrom, _spot));
            _index++;
            _resultAt = 0;
            if (Returning && Done == 0) { Feed("aircargo.noneLanded"); return JobState.Interrupted; }
            return StateNow;
        }

        public override JobState OnTickState(JobState state, JobContext ctx, double dt)
        {
            if (state == JobState.ToPickup) return JobState.ToDropoff;
            if (VehLost) return JobState.Interrupted;
            Ped player = Game.Player.Character;
            int now = Game.GameTime;

            double damage;
            bool brake;
            if (PollVehicle(Veh, out damage, out brake)) Condition = WorkRules.Clamp100(Condition - WorkRules.CrashLoss(damage, 0.1));
            ctx.Bars.UpdateProgressAndCount((float)Condition, Done, _drops.Count);
            MoveCrate(ctx);
            if (_crate != null && !_falling && now >= _crateGoneAt) { ctx.Registry.Despawn(_crate); _crate = null; }

            float d = SpotResolver.HorizontalDistance(player.Position, _spot);
            if (!_resolved && SpotResolver.Near(_spot, d, 250f))
            {
                _resolved = true;
                _spot = SpotResolver.ResolveGroundSpot(_spot);
                StopSmoke(); // lit again on the real ground
            }
            if (!Returning && d < SmokeRange) StartSmoke();
            Objective.Show(Returning ? _objLand : _objDrop);
            if (Returning)
            {
                if (d < CoronaRange) Corona.Draw(_spot, CoronaKind.Destination, LandCorona, CoronaRange);
                if (d > FieldRange || !player.IsInVehicle(Veh) || Veh.Speed > 3f || Veh.IsInAir || Veh.IsInWater) return state; // on the field, not the lake beside it
                Miles += PayRules.RouteMiles(0, SpotResolver.HorizontalDistance(_legFrom, _spot));
                return JobState.Done;
            }

            if (_resultAt != 0)
            {
                if (now < _resultAt) return state; // still falling
                _resultAt = 0;
                if (_hit)
                {
                    Done++;
                    _score += _hitScore;
                    Sounds.Play(SoundCue.OfferPhoneAccept);
                    return Next();
                }
                if (_thrown >= _drops.Count + Spares)
                {
                    Feed("aircargo.noCrates");
                    _index = _drops.Count - 1; // straight home
                    return Next();
                }
                Help.Show(Lang.C("aircargo.missed"), 4500, true);
                return state;
            }

            if (d > CueRange || !player.IsInVehicle(Veh) || !Veh.IsInAir) return state;
            float height = Veh.Position.Z - _spot.Z;
            if (height > DropRules.MaxDropHeight) { Help.ShowThisFrame(Lang.C("aircargo.low")); return state; }
            if (height < DropRules.MinDropHeight) return state;
            if (_thrown >= _drops.Count + Spares) return state;
            Vector3 v = Veh.Velocity;
            double miss = DropRules.CrateMiss(_spot.X - Veh.Position.X, _spot.Y - Veh.Position.Y, v.X, v.Y, height);
            bool onTarget = miss <= DropRules.CrateOnTarget;
            if (!onTarget || !Tap("aircargo.help.drop")) return state; // the button only drops inside the window, so a stray press wastes nothing

            _thrown++;
            _hitScore = DropRules.CrateScore(miss);
            _hit = onTarget;
            _resultAt = now + 300 + (int)(DropRules.FallSeconds(height) * 1000);
            ReleaseCrate(ctx);
            return state;
        }

        private void ReleaseCrate(JobContext ctx)
        {
            DropChute(ctx);
            if (_crate != null) { ctx.Registry.Despawn(_crate); _crate = null; }
            _dropFrom = Veh.Position;
            _dropSpeed = Veh.Velocity;
            _droppedAt = Game.GameTime;
            if (_crateReq.Poll() != LoadStatus.Ready || !ctx.Registry.CanSpawnProp) return; // it still counts, you just can't see it
            _crate = GTA.World.CreatePropNoOffset(_crateReq.Model, _dropFrom + new Vector3(0f, 0f, -3f), false);
            if (_crate == null || !_crate.Exists()) { _crate = null; return; }
            ctx.Registry.TrackProp(_crate);
            _crateBottom = _crateReq.Model.Dimensions.Item1.Z;
            _crate.IsCollisionEnabled = false;
            _crate.IsPositionFrozen = true;
            Function.Call(Hash.SET_ENTITY_LOD_DIST, _crate, 1500);
            _falling = true;
        }

        /// <summary>Moves the crate along the same path the landing was worked out with.</summary>
        private void MoveCrate(JobContext ctx)
        {
            if (!_falling) return;
            if (_crate == null || !_crate.Exists()) { _falling = false; DropChute(ctx); _crate = null; return; }
            double t = (Game.GameTime - _droppedAt) / 1000.0;
            float drift = (float)DropRules.Drift(t);
            float floor = _spot.Z - _crateBottom;
            float z = _dropFrom.Z - 3f - (float)DropRules.Fallen(t);
            bool down = z <= floor;
            Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, _crate, _dropFrom.X + _dropSpeed.X * drift, _dropFrom.Y + _dropSpeed.Y * drift, down ? floor : z, false, false, false);
            if (down)
            {
                _falling = false;
                DropChute(ctx);
                _crateGoneAt = Game.GameTime + 20000;
                return;
            }
            if (_chute != null || t < DropRules.ChuteOpens * 0.6 || _chuteReq.Poll() != LoadStatus.Ready || !ctx.Registry.CanSpawnProp) return;
            _chute = GTA.World.CreatePropNoOffset(_chuteReq.Model, _crate.Position, false);
            if (_chute == null || !_chute.Exists()) { _chute = null; return; }
            ctx.Registry.TrackProp(_chute);
            Function.Call(Hash.SET_ENTITY_LOD_DIST, _chute, 1500);
            Function.Call(Hash.ATTACH_ENTITY_TO_ENTITY, _chute, _crate, 0, 0f, 0f, 0.1f, 0f, 0f, 0f, false, false, false, false, 2, true);
        }

        private void DropChute(JobContext ctx)
        {
            if (_chute != null) ctx.Registry.Despawn(_chute);
            _chute = null;
        }

        private void StartSmoke()
        {
            if (_smoke >= 0 || !Function.Call<bool>(Hash.HAS_NAMED_PTFX_ASSET_LOADED, SmokeAsset)) return;
            Function.Call(Hash.USE_PARTICLE_FX_ASSET, SmokeAsset);
            int fx = Function.Call<int>(Hash.START_PARTICLE_FX_LOOPED_AT_COORD, SmokeName, _spot.X, _spot.Y, _spot.Z, 0f, 0f, 0f, 3.0f, false, false, false, false);
            _smoke = fx > 0 ? fx : 0; // 0 = tried, so it isn't asked for every tick
        }

        private void StopSmoke()
        {
            if (_smoke > 0) Function.Call(Hash.STOP_PARTICLE_FX_LOOPED, _smoke, false);
            _smoke = -1;
        }

        private double Quality { get { return _score / 100.0 / _drops.Count * (Condition / 100.0); } }

        public override JobResult BuildCompletionResult(JobContext ctx)
        {
            PayRules.Payout p = Payout(ctx, Quality, true);
            return new JobResult { Fare = p.Fare, Tip = p.Tip, Total = p.Total, Miles = Miles, Stars = RatingRules.QualityToStars(Quality) };
        }

        public override int ComputePartialPay(JobContext ctx)
        {
            if (Done == 0) return 0;
            return PayRules.Compute(Pay.Base * Done / _drops.Count + Pay.PerStop * Done, Pay.PerMile, Miles, ctx.Config.PayScale, 0, 0, false).Total;
        }

        public override void Cleanup(JobContext ctx)
        {
            StopSmoke();
            Function.Call(Hash.REMOVE_NAMED_PTFX_ASSET, SmokeAsset);
            _crateReq.Cancel();
            _chuteReq.Cancel();
            DropChute(ctx);
            if (_crate != null) ctx.Registry.Despawn(_crate);
            _crate = null;
        }
    }
}
