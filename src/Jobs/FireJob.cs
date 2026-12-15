// Jobs & Gigs: Firefighter. A car, two dumpsters or the front of a house is burning; put it out with the truck's water cannon or an
// extinguisher. At a house fire someone is too scared to move, and needs a hand once it's out.
// Every flame is tracked by the Registry and removed however the job ends.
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
    public sealed class FireJob : WorkJob
    {
        private const float FireRadius = 9f;
        private const int SceneMs = 240000;
        private static readonly string[] Cars = { "emperor", "primo", "asea", "ingot" };

        private enum Fires { Car, Dumpsters, House }
        private const int HelpMs = 45000;
        private static readonly string[] Keys = { "firefighter.offer", "firefighter.offer.dumpster", "firefighter.offer.house" };
        private static readonly string[] People = { "a_f_y_hipster_01", "a_m_m_business_01", "a_f_y_soucent_01" };

        private readonly Fires _what;
        private readonly Prop[] _bins = new Prop[2];
        private readonly ModelRequest _pedReq = new ModelRequest();
        private Ped _resident;
        private bool _placed, _residentAsked;
        private int _outAt;
        private float _ground;
        private readonly Stop _scene;
        private readonly ModelRequest _carReq = new ModelRequest();
        private Vehicle _car;
        private bool _asked, _lit, _timedOut, _arrived;
        private int _startCount, _outSince, _pollAt;
        private double _seconds, _sceneSeconds;
        private Vector3 _spot;
        private Ped _lentTo; // who was handed an extinguisher, so it isn't taken from someone else after a character switch

        public static WorkJob Create(Vehicle veh, JobContext ctx)
        {
            Vector3 p = veh.Position;
            int hour = GTA.World.CurrentTimeOfDay.Hours;
            Stop scene = ctx.Picker.Pick(ctx.Stops, ctx.Rng.Next(3) == 0 ? StopType.Business : StopType.Home, p.X, p.Y, 400f, 2500f, hour, null, false, ctx.Rng, StopFit.Fire)
                      ?? ctx.Picker.Pick(ctx.Stops, StopType.Home, p.X, p.Y, 200f, 5000f, hour, null, false, ctx.Rng, StopFit.Fire);
            return scene == null ? null : new FireJob(veh, ctx, scene);
        }

        private FireJob(Vehicle veh, JobContext ctx, Stop scene) : base(DutyJob.Firefighter, veh, ctx)
        {
            _scene = scene;
            _spot = Pos(scene);
            int roll = ctx.Rng.Next(100);
            _what = roll < 40 ? Fires.Car : roll < 65 || !StopFit.House(scene) ? Fires.Dumpsters : Fires.House;
            ctx.Picker.Remember(scene.Id);
            Estimate = Payout(ctx, 0.7, false, PayRules.RouteMiles(0, scene.Distance2D(veh.Position.X, veh.Position.Y))).Total;
            OfferSummary = Lang.C(Keys[(int)_what], "area", Area(scene), "est", Money(Estimate)) + " (" + Lang.Miles(PayRules.RouteMiles(0, scene.Distance2D(veh.Position.X, veh.Position.Y))) + ")";
        }

        public override int OnEnterState(JobState state, JobContext ctx)
        {
            if (state == JobState.ToPickup) StartLeg(ctx, _spot, Lang.T("firefighter.blip"));
            else if (state == JobState.AtPickup)
            {
                if (!_arrived)
                {
                    _arrived = true;
                    EndLeg(ctx);
                    ctx.Bars.ConfigureProgressAndMoney(Lang.T("bar.firefighter"), Lang.T("bar.pay"), plain: true);
                    GiveExtinguisher();
                }
                Help.Show(Lang.C("firefighter.prompt"), 8000, true);
                return Math.Max(10000, SceneMs - (int)(_sceneSeconds * 1000));
            }
            return 0;
        }

        private void GiveExtinguisher()
        {
            Ped player = Game.Player.Character;
            int hash = Game.GenerateHash("WEAPON_FIREEXTINGUISHER");
            if (Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, player, hash, false)) return;
            Function.Call(Hash.GIVE_WEAPON_TO_PED, player, hash, 2000, false, false);
            _lentTo = player;
        }

        public override JobState OnTimeout(JobState state, JobContext ctx)
        {
            if (state != JobState.AtPickup) return JobState.Idle;
            if (_outAt != 0) return JobState.Done;
            _timedOut = true;
            return JobState.Interrupted;
        }

        public override JobState OnTickState(JobState state, JobContext ctx, double dt)
        {
            Ped player = Game.Player.Character;
            if (VehLost) return JobState.Interrupted;
            _seconds += dt;
            float d = SpotResolver.HorizontalDistance(player.Position, _spot);

            if (!_asked && SpotResolver.Near(_spot, d, 130f))
            {
                _asked = true;
                _carReq.Begin(_what == Fires.Car ? Cars[ctx.Rng.Next(Cars.Length)] : "prop_dumpster_01a");
            }
            if (_asked && !_placed)
            {
                LoadStatus st = _carReq.Poll();
                if (st == LoadStatus.Loading) return state;
                if (!(_what == Fires.House ? PlaceHouse(ctx) : PlaceCar(st == LoadStatus.Ready, ctx))) { Feed("work.calledOff"); return JobState.Interrupted; }
                _placed = true;
            }
            SpawnResident(ctx);
            if (_resident != null && _resident.Exists() && _resident.IsDead)
            {
                if (HurtByPlayer(_resident)) { HurtSomeone = true; return JobState.Failed; }
                WalkAway(ref _resident, ctx);
            }
            if (_placed && !_lit && d <= 90f) Light(ctx);
            if (state == JobState.ToPickup)
            {
                // Once lit, the fires are the target; flames that die out on their own before arrival end the call unpaid.
                if (!_lit || d > 45f) return JobState.ToPickup;
                if (!_arrived && Flames() == 0) Light(ctx); // some didn't catch from further away
                return JobState.AtPickup;
            }

            _sceneSeconds += dt;
            if (d > 120f) return JobState.ToPickup;
            int now = Game.GameTime;
            if (_outAt != 0) return HelpResident(player, ctx, now);
            if (now - _pollAt < 250) return state;
            _pollAt = now;
            int left = Flames();
            if (left > _startCount) _startCount = left;
            Condition = WorkRules.Clamp100(100 - _sceneSeconds / 2.4 - Math.Max(0, _seconds - _sceneSeconds - 90) / 6.0);
            Estimate = Payout(ctx, Condition / 100.0, true).Total;
            ctx.Bars.UpdateProgressAndMoney(_startCount > 0 ? 100f * left / _startCount : 0f, Estimate);
            if (left > 0) { _outSince = 0; return state; }
            if (_outSince == 0) _outSince = now;
            if (now - _outSince < 2000) return state;
            if (_sceneSeconds < 4)
            {
                Feed("firefighter.burntOut");
                return JobState.Interrupted;
            }
            if (Gone(_resident)) return JobState.Done;
            _outAt = now;
            MoveLeg(ctx, _resident.Position, Lang.T("firefighter.blip.resident"));
            Help.Show(Lang.C("firefighter.resident"), 6000, true);
            return state;
        }

        private JobState HelpResident(Ped player, JobContext ctx, int now)
        {
            if (Gone(_resident) || now - _outAt > HelpMs) return JobState.Done; // out of reach: the fire is out, so the call is done
            if (player.IsInVehicle() || player.Position.DistanceTo(_resident.Position) > 2.4f) return JobState.AtPickup;
            if (!Hold(Lang.C("firefighter.prompt.help"), 1500)) return JobState.AtPickup;
            Function.Call(Hash.CLEAR_PED_TASKS, _resident);
            Speech.Say(_resident, NpcSpeech.Thanks);
            WalkAway(ref _resident, ctx);
            return JobState.Done;
        }

        private bool PlaceHouse(JobContext ctx)
        {
            _carReq.Cancel();
            _spot = SpotResolver.ResolveFootSpot(_spot);
            _ground = _spot.Z;
            MoveLeg(ctx, _spot, Lang.T("firefighter.blip"));
            _residentAsked = _pedReq.Begin(People[ctx.Rng.Next(People.Length)]);
            return true;
        }

        private void SpawnResident(JobContext ctx)
        {
            if (!_residentAsked) return;
            LoadStatus st = _pedReq.Poll();
            if (st == LoadStatus.Loading) return;
            _residentAsked = false;
            if (st != LoadStatus.Ready) return;
            // A few steps to the side of the fire, where there's ground to stand on.
            Vector3 at = _spot;
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4.0;
                Vector3 p = _spot + new Vector3((float)Math.Cos(a) * 6.5f, (float)Math.Sin(a) * 6.5f, 0f);
                float z;
                if (!SpotResolver.TryGetGroundZ(p.X, p.Y, p.Z + 1.5f, out z) || Math.Abs(z - _ground) > 0.8f) continue;
                p.Z = z;
                if (GTA.World.Raycast(_spot + new Vector3(0f, 0f, 1f), p + new Vector3(0f, 0f, 1f), IntersectFlags.Map).DidHit) continue;
                at = p;
                break;
            }
            if (at == _spot) { _pedReq.Cancel(); return; } // nowhere safe, so nobody is there
            _resident = CreatePed(_pedReq, at, _scene.Heading, ctx, ctx.Registry.CustomersGroup);
            if (_resident == null) return;
            _resident.IsFireProof = true;
            Function.Call(Hash.TASK_COWER, _resident, -1);
        }

        private bool PlaceCar(bool carReady, JobContext ctx)
        {
            Vector3 pos;
            float heading;
            if (!carReady || !Roads.CarSpot(_spot, true, out pos, out heading)) return false;
            if (_what == Fires.Dumpsters) return PlaceBins(pos, heading, ctx);
            if (!ctx.Registry.CanSpawnVehicle) return false;
            _car = GTA.World.CreateVehicle(_carReq.Model, pos, heading);
            _carReq.ReleaseModel();
            if (_car == null || !_car.Exists()) { _car = null; return false; }
            _car.PlaceOnGround();
            _car.IsExplosionProof = true; // it burns, but never blows up on the player
            _car.IsFireProof = true;
            ctx.Registry.TrackVehicle(_car, Markers.MakePlate(30, Markers.RoleWork));
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, _car, 2);

            _spot = _car.Position;
            _ground = _spot.Z - _car.HeightAboveGround;
            MoveLeg(ctx, _spot, Lang.T("firefighter.blip"));
            return true;
        }

        private bool PlaceBins(Vector3 pos, float heading, JobContext ctx)
        {
            _spot = SpotResolver.ResolveGroundSpot(pos);
            _ground = _spot.Z;
            double rad = heading * Math.PI / 180.0;
            var along = new Vector3((float)-Math.Sin(rad), (float)Math.Cos(rad), 0f);
            int made = 0;
            for (int i = 0; i < _bins.Length && ctx.Registry.CanSpawnProp; i++)
            {
                Vector3 at = SpotResolver.ResolveGroundSpot(_spot + along * (i == 0 ? -1.5f : 1.5f));
                Prop b = GTA.World.CreateProp(_carReq.Model, at, false, true);
                if (b == null || !b.Exists()) continue;
                ctx.Registry.TrackProp(b);
                b.Heading = heading + 90f;
                b.IsPositionFrozen = true;
                _bins[i] = b;
                made++;
            }
            _carReq.ReleaseModel();
            if (made == 0) return false;
            MoveLeg(ctx, _spot, Lang.T("firefighter.blip"));
            return true;
        }

        private void Light(JobContext ctx)
        {
            ctx.Registry.RemoveFires();
            float ground = _ground, ring = _what == Fires.House ? 1.7f : 2.4f;
            int started = 0;
            int n = WorkRules.FlamesOnArrival(_seconds);
            for (int i = 0; i < n; i++)
            {
                double a = i * Math.PI * 2.0 / n;
                var at = _spot + new Vector3((float)Math.Cos(a) * ring, (float)Math.Sin(a) * ring, 0f);
                float z;
                if (SpotResolver.TryGetGroundZ(at.X, at.Y, at.Z + 2f, out z) && Math.Abs(z - ground) < 2f) at.Z = z;
                else at.Z = ground;
                if (ctx.Registry.StartFire(at)) started++;
            }
            _startCount = started;
            _lit = true;
            Log.Write("Firefighter: started " + started + " of " + n + " fires, game counts " + Flames());
        }

        private int Flames()
        {
            return Function.Call<int>(Hash.GET_NUMBER_OF_FIRES_IN_RANGE, _spot.X, _spot.Y, _spot.Z, FireRadius);
        }

        public override int ComputePartialPay(JobContext ctx)
        {
            return _timedOut && _startCount > 0 ? PayRules.ComputePartial(Payout(ctx, 0, false).Fare, _startCount - Math.Min(_startCount, Flames()), _startCount) : 0;
        }

        public override void Cleanup(JobContext ctx)
        {
            _carReq.Cancel();
            _pedReq.Cancel();
            for (int i = 0; i < _bins.Length; i++) if (_bins[i] != null) ctx.Registry.Release(_bins[i]);
            if (_resident != null) WalkAway(ref _resident, ctx);
            ctx.Registry.RemoveFires();
            if (_lit) Function.Call(Hash.STOP_FIRE_IN_RANGE, _spot.X, _spot.Y, _spot.Z, FireRadius + 4f);
            if (_lentTo != null && _lentTo.Exists())
                Function.Call(Hash.REMOVE_WEAPON_FROM_PED, _lentTo, Game.GenerateHash("WEAPON_FIREEXTINGUISHER"));
            if (_car != null) ctx.Registry.Release(_car);
            _car = null;
        }
    }
}
