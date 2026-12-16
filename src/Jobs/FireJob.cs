// Jobs & Gigs: Firefighter, dispatched like the LSFD calls: burning cars at the kerb, a car crash burning in the road, two dumpsters,
// or the front of a house with a resident too scared to move. Put it out with the truck's water cannon or an extinguisher.
// Time costs pay, never the job: full pay within two minutes of arriving on time, then less each minute, down to half.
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
    public sealed class FireJob : WorkJob, ISafetyTimeout
    {
        private static readonly int ExtinguisherHash = Game.GenerateHash("WEAPON_FIREEXTINGUISHER");
        private static readonly int FireTruckHash = Game.GenerateHash("firetruk");
        private const float FireRadius = 10f;
        private const int SceneMs = 600000;      // a backstop only: while the player is at the scene it starts again (time costs pay, not the job)
        private const double FullPaySeconds = 120, HalfPayAfter = 300; // full pay for 2 minutes, then 10% less a minute down to half
        private static readonly string[] Cars = { "emperor", "primo", "asea", "ingot", "stanier", "premier" };
        private static readonly int[] Paints = { 0, 1, 4, 27, 38, 49, 62, 88, 111, 134 };

        private enum Fires { Cars, Crash, Dumpsters, House }
        private const int HelpMs = 45000;
        private const int MaxCars = 3;
        private static readonly string[] Keys = { "firefighter.offer.cars", "firefighter.offer.crash", "firefighter.offer.dumpster", "firefighter.offer.house" };
        private static readonly string[] People = { "a_f_y_hipster_01", "a_m_m_business_01", "a_f_y_soucent_01" };

        private readonly Fires _what;
        private readonly Prop[] _bins = new Prop[2];
        private readonly ModelRequest _pedReq = new ModelRequest();
        private Ped _resident;
        private Blip _residentBlip;
        private bool _placed, _residentAsked;
        private int _outAt;
        private float _ground;
        private readonly Stop _scene;
        private readonly ModelRequest _carReq = new ModelRequest();
        private readonly Vehicle[] _cars = new Vehicle[MaxCars];
        private readonly Vector3[] _centers = new Vector3[MaxCars];
        private int _centerCount;
        private readonly double _allowance;    // seconds from the call that still earn full pay
        private bool _asked, _lit, _arrived, _tipInVeh, _tipShown;
        private int _backstops;
        private int _startCount, _outSince, _pollAt;
        private double _seconds, _sceneSeconds;
        private Vector3 _spot;
        // The game puts small fires out by itself after a few seconds, so each flame is kept burning until the player sprays it.
        private const int Points = 8;
        private const float FlameReach = 1.1f;   // how near a fire has to be to count as this flame; flames are further apart than this
        private const int HitMs = 1500;          // a flame that goes out this soon after the spray was on it was put out by the player
        private const float CannonReach = 40f, HoseReach = 10f;
        private static readonly float CannonCone = (float)Math.Cos(30.0 * Math.PI / 180.0), HoseCone = (float)Math.Cos(45.0 * Math.PI / 180.0);
        private readonly Vector3[] _at = new Vector3[Points];
        private readonly int[] _fire = new int[Points];
        private readonly bool[] _out = new bool[Points];
        private readonly int[] _misses = new int[Points];
        private readonly int[] _hitAt = new int[Points];
        private int _points, _sprayedOut;
        private Vector3 _truckMin, _truckMax;
#if DEVTOOLS
        internal static bool DevSpray; // the automated test puts fires out without spraying
#else
        private const bool DevSpray = false;
#endif
        private Ped _lentTo; // who was handed an extinguisher, so it isn't taken from someone else after a character switch
        // Built once per call, so nothing is formatted every frame.
        private readonly string _objGo, _objOut, _objRescue, _promptHelp;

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
            _what = roll < 30 ? Fires.Cars : roll < 50 ? Fires.Crash : roll < 75 || !StopFit.House(scene) ? Fires.Dumpsters : Fires.House;
            ctx.Picker.Remember(scene.Id);
            double miles = PayRules.RouteMiles(0, scene.Distance2D(veh.Position.X, veh.Position.Y));
            _allowance = FullPaySeconds + Math.Max(60.0, miles * 120.0); // the drive at about 30 mph, then two minutes at the scene
            Estimate = Payout(ctx, 0.7, false, miles).Total;
            OfferSummary = Lang.C(Keys[(int)_what], "area", Area(scene), "est", Money(Estimate)) + " (" + Lang.Miles(miles) + ")";
            _objGo = Lang.C("firefighter.obj.go");
            _objOut = Lang.C("firefighter.obj.out");
            _objRescue = Lang.C("firefighter.obj.rescue");
            _promptHelp = Lang.C("firefighter.prompt.help");
        }

        /// <summary>The scene's timer is a backstop only (time costs pay, not the job): no "Hurry up".</summary>
        public bool IsSafetyNet(JobState s) { return s == JobState.AtPickup; }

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
                // At the scene the fire is the target: red, and no route.
                if (_outAt == 0)
                {
                    Target = _spot;
                    ctx.Blips.MoveStop(_spot, Lang.T("firefighter.blip"), BlipColor.Red, BlipSprite.Standard, false);
                }
                else ctx.Blips.Clear(); // back for the resident, who has their own blip
                _tipShown = false;
                return SceneMs;
            }
            return 0;
        }

        private void GiveExtinguisher()
        {
            Ped player = Game.Player.Character;
            int hash = ExtinguisherHash;
            if (Function.Call<bool>(Hash.HAS_PED_GOT_WEAPON, player, hash, false))
            {
                // Their own extinguisher, topped up if it's nearly empty.
                if (Function.Call<int>(Hash.GET_AMMO_IN_PED_WEAPON, player, hash) < 500) Function.Call(Hash.SET_PED_AMMO, player, hash, 2000, false);
                return;
            }
            Function.Call(Hash.GIVE_WEAPON_TO_PED, player, hash, 2000, false, false);
            _lentTo = player;
        }

        public override JobState OnTimeout(JobState state, JobContext ctx)
        {
            if (state != JobState.AtPickup) return JobState.Idle;
            if (_outAt != 0) return JobState.Done;
            // The player is still at the scene (further than 120 m goes back to driving), so the fire waits: time costs pay, not the job.
            // Only a scene left burning for a second backstop is handed to another crew, paying for the flames already put out.
            if (++_backstops < 2)
            {
                Log.Write("Firefighter: still burning after " + (SceneMs / 60000) + " minutes, the scene goes on");
                return JobState.AtPickup;
            }
            Feed("firefighter.handedOver");
            return JobState.Interrupted;
        }

        /// <summary>Full pay while the call takes no longer than a 30 mph drive plus two minutes, then 10% less a minute, never under half.</summary>
        private double PayShare()
        {
            double late = Math.Max(0, _seconds - _allowance);
            return Math.Max(0.5, 1.0 - Math.Min(late, HalfPayAfter) / 600.0);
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
                if (_what != Fires.House) _carReq.Begin(_what == Fires.Dumpsters ? "prop_dumpster_01a" : Cars[ctx.Rng.Next(Cars.Length)]);
            }
            if (_asked && !_placed)
            {
                if (_what == Fires.House) PlaceHouse(ctx);
                else
                {
                    LoadStatus st = _carReq.Poll();
                    if (st == LoadStatus.Loading) return state;
                    PlaceCar(st == LoadStatus.Ready, ctx); // always finds somewhere to burn, so the drive is never wasted
                }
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
                if (player.IsInVehicle(Veh) && Game.Player.WantedLevel == 0) Objective.Show(_objGo); // the runner's own line ("Get back in", "Lose the cops") wins while out of the vehicle or wanted
                // Once lit, the fires are the target; flames that die out on their own before arrival end the call unpaid.
                if (!_lit || d > 45f) return JobState.ToPickup;
                if (!_arrived && Flames() == 0) Light(ctx); // some didn't catch from further away
                return JobState.AtPickup;
            }

            _sceneSeconds += dt;
            if (d > 120f) return JobState.ToPickup;
            int now = Game.GameTime;
            if (_outAt != 0) return HelpResident(player, ctx, now);
            if (Game.Player.WantedLevel == 0) Objective.Show(_objOut);
            SprayTip(player);
            TrackSpray(player, now); // every tick: a short burst must not slip between two checks
            if (now - _pollAt < 250) return state;
            _pollAt = now;
            KeepBurning(player, ctx, now);
            int left = Burning(), all = Flames();
            if (left == 0 && all > 0) left = 1; // flames that spread are part of it too
            Condition = WorkRules.Clamp100(100 * PayShare());
            Estimate = Payout(ctx, Condition / 100.0, true).Total;
            ctx.Bars.UpdateProgressAndMoney(_startCount > 0 ? 100f * left / _startCount : 0f, Estimate);
            if (left > 0) { _outSince = 0; return state; }
            if (_outSince == 0) _outSince = now;
            if (now - _outSince < 2000) return state;
            Log.Write("Firefighter: scene clear, " + _sprayedOut + " of " + _startCount + " flames sprayed out, " + _sceneSeconds.ToString("0") + " s at the scene");
            if (_sprayedOut == 0)
            {
                // Nothing went out under the player's spray or truck: the flames wouldn't stay lit, so there is no work to pay for.
                Feed("firefighter.burntOut");
                return JobState.Interrupted;
            }
            if (Gone(_resident)) return JobState.Done;
            _outAt = now;
            // The fire is out: the resident is the target now, a small blue blip on them like any friendly person.
            Target = _resident.Position;
            ctx.Blips.Clear();
            _residentBlip = _resident.AddBlip();
            if (_residentBlip != null && _residentBlip.Exists())
            {
                _residentBlip.Color = BlipColor.Blue;
                _residentBlip.Scale = 0.7f;
                _residentBlip.Name = Lang.T("firefighter.blip.resident");
            }
            return state;
        }

        /// <summary>The control for the tool in hand, once each time the player changes between the truck and on foot (5 times at most).</summary>
        private void SprayTip(Ped player)
        {
            bool inVeh = player.IsInVehicle();
            if (_tipShown && inVeh == _tipInVeh) return;
            _tipShown = true;
            _tipInVeh = inVeh;
            if (inVeh) Help.ShowOnce("firefighter.tip.cannon", Lang.C("firefighter.tip.cannon"));
            else Help.ShowOnce("firefighter.tip.hose", Lang.C("firefighter.tip.hose"));
        }

        private JobState HelpResident(Ped player, JobContext ctx, int now)
        {
            if (Gone(_resident) || now - _outAt > HelpMs) return JobState.Done; // out of reach: the fire is out, so the call is done
            if (Game.Player.WantedLevel == 0) Objective.Show(_objRescue);
            if (player.IsInVehicle() || player.Position.DistanceTo(_resident.Position) > 2.4f) return JobState.AtPickup;
            if (!Hold(_promptHelp, 1500)) return JobState.AtPickup;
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

        /// <summary>The burning cars or the dumpsters at the roadside, or the crash in the road. When there is no room, or the model didn't load,
        /// the fire burns on the ground there instead, so the call is never called off after the drive.</summary>
        private void PlaceCar(bool carReady, JobContext ctx)
        {
            Vector3 pos = Vector3.Zero;
            float heading = 0f;
            bool lane = _what == Fires.Crash && Roads.Lane(_spot, out pos, out heading) && SpotResolver.HorizontalDistance(pos, _spot) < 60f;
            if (!lane && !Roads.CarSpot(_spot, true, out pos, out heading))
            {
                pos = SpotResolver.ResolveGroundSpot(_spot, true);
                heading = _scene.Heading;
            }
            FreeKerbSpot(ref pos, heading);
            if (carReady && _what == Fires.Dumpsters && PlaceBins(pos, heading, ctx)) return;
            if (carReady && (_what == Fires.Cars || _what == Fires.Crash))
            {
                double rad = heading * Math.PI / 180.0;
                var along = new Vector3((float)-Math.Sin(rad), (float)Math.Cos(rad), 0f);
                var side = new Vector3(along.Y, -along.X, 0f);
                if (_what == Fires.Crash)
                {
                    // Two cars that met nearly head on, a little apart, right in the lane.
                    AddCar(pos, heading + 25f, ctx, true);
                    Vector3 other = pos + along * 6.5f + side * 1.2f;
                    if (!Taken(other) && OnGround(ref other, pos.Z)) AddCar(other, heading + 200f, ctx, true);
                }
                else
                {
                    // Up to three parked cars in a row along the kerb, as the budget allows.
                    AddCar(pos, heading, ctx, false);
                    for (int k = 1; k < MaxCars; k++)
                    {
                        Vector3 next = pos + along * (k == 1 ? 6.5f : -6.5f);
                        if (!Taken(next) && OnGround(ref next, pos.Z)) AddCar(next, heading, ctx, false);
                    }
                }
                _carReq.ReleaseModel();
                if (_centerCount > 0)
                {
                    Vector3 mid = Vector3.Zero;
                    float ground = 0f;
                    for (int i = 0; i < _centerCount; i++) { mid += _centers[i]; ground += _centers[i].Z; }
                    _spot = mid / _centerCount;
                    _ground = ground / _centerCount;
                    MoveLeg(ctx, _spot, Lang.T("firefighter.blip"));
                    Log.Write("Firefighter: " + _centerCount + " burning " + (_what == Fires.Crash ? "crashed cars" : "cars"));
                    return;
                }
            }
            _carReq.Cancel();
            _spot = SpotResolver.ResolveGroundSpot(pos);
            _ground = _spot.Z;
            MoveLeg(ctx, _spot, Lang.T("firefighter.blip"));
            Log.Write("Firefighter: no " + _what + " could be placed, so the fire burns on the ground");
        }

        private static bool OnGround(ref Vector3 p, float near)
        {
            float z;
            if (!SpotResolver.TryGetGroundZ(p.X, p.Y, p.Z + 2f, out z) || Math.Abs(z - near) > 1.5f) return false;
            p.Z = z;
            return true;
        }

        /// <summary>One burning car. It never blows up on the player, and a crashed one is dented, with its engine dead.</summary>
        private void AddCar(Vector3 pos, float heading, JobContext ctx, bool crashed)
        {
            if (_centerCount >= MaxCars || !ctx.Registry.CanSpawnVehicle) return;
            Vehicle car = GTA.World.CreateVehicle(_carReq.Model, pos, heading);
            if (car == null || !car.Exists()) return;
            car.PlaceOnGround();
            car.IsExplosionProof = true;
            car.IsFireProof = true;
            ctx.Registry.TrackVehicle(car, Markers.MakePlate(30, Markers.RoleWork));
            int paint = Paints[ctx.Rng.Next(Paints.Length)];
            Function.Call(Hash.SET_VEHICLE_COLOURS, car, paint, paint);
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, car, 2);
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, car, false, true, true);
            if (crashed)
            {
                Vector3 front = car.Model.Dimensions.Item2;
                Function.Call(Hash.SET_VEHICLE_DAMAGE, car, 0f, front.Y, 0.2f, 900f, 300f, true);
                Function.Call(Hash.SET_VEHICLE_DAMAGE, car, front.X * 0.5f, front.Y * 0.8f, 0.3f, 600f, 250f, true);
                Function.Call(Hash.SMASH_VEHICLE_WINDOW, car, 6);
                Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, car, true);
            }
            _cars[_centerCount] = car;
            Vector3 c = car.Position;
            c.Z -= car.HeightAboveGround;
            _centers[_centerCount++] = c;
        }

        /// <summary>A parked car, the work truck or the player can already stand on the kerb spot: it moves along the kerb to a free one.</summary>
        internal static void FreeKerbSpot(ref Vector3 pos, float heading)
        {
            if (!Taken(pos)) return;
            double rad = heading * Math.PI / 180.0;
            var along = new Vector3((float)-Math.Sin(rad), (float)Math.Cos(rad), 0f);
            for (int i = 1; i <= 6; i++)
            {
                Vector3 p = pos + along * ((i % 2 == 1 ? 1f : -1f) * 7f * ((i + 1) / 2));
                float z;
                if (!SpotResolver.TryGetGroundZ(p.X, p.Y, p.Z + 2f, out z) || Math.Abs(z - pos.Z) > 1.5f) continue;
                p.Z = z;
                if (Taken(p)) continue;
                pos = p;
                return;
            }
        }

        private static bool Taken(Vector3 p)
        {
            return Function.Call<bool>(Hash.IS_ANY_VEHICLE_NEAR_POINT, p.X, p.Y, p.Z, 3.5f) || Game.Player.Character.Position.DistanceTo(p) < 4f;
        }

        private bool PlaceBins(Vector3 pos, float heading, JobContext ctx)
        {
            Vector3 spot = SpotResolver.ResolveGroundSpot(pos);
            double rad = heading * Math.PI / 180.0;
            var along = new Vector3((float)-Math.Sin(rad), (float)Math.Cos(rad), 0f);
            int made = 0;
            for (int i = 0; i < _bins.Length && ctx.Registry.CanSpawnProp; i++)
            {
                Vector3 at = SpotResolver.ResolveGroundSpot(spot + along * (i == 0 ? -1.5f : 1.5f));
                Prop b = GTA.World.CreateProp(_carReq.Model, at, false, true);
                if (b == null || !b.Exists()) continue;
                ctx.Registry.TrackProp(b);
                b.Heading = heading; // long side along the kerb, out of the traffic lane
                b.IsPositionFrozen = true;
                _bins[i] = b;
                made++;
            }
            _carReq.ReleaseModel();
            if (made == 0) return false;
            _spot = spot;
            _ground = _spot.Z;
            MoveLeg(ctx, _spot, Lang.T("firefighter.blip"));
            return true;
        }

        /// <summary>The middle of every burning thing: each car, or the one spot for dumpsters, a house front or a fire on the ground.</summary>
        private int Centers()
        {
            if (_centerCount > 0) return _centerCount;
            _centers[0] = new Vector3(_spot.X, _spot.Y, _ground);
            return 1;
        }

        private void Light(JobContext ctx)
        {
            ctx.Registry.RemoveFires();
            Ped player = Game.Player.Character;
            if (Veh != null && Veh.Exists())
            {
                var size = Veh.Model.Dimensions;
                _truckMin = size.Item1;
                _truckMax = size.Item2;
            }
            float ring = _what == Fires.House ? 1.7f : 2.4f;
            int count = 0;
            int centers = Centers();
            int n = Math.Min(Points, Math.Max(centers, WorkRules.FlamesOnArrival(_seconds)));
            _points = n;
            int per = (n + centers - 1) / centers;
            for (int i = 0; i < n; i++)
            {
                // Flames shared round each burning thing in turn.
                Vector3 c = _centers[i % centers];
                float ground = c.Z;
                double a = (i / centers) * Math.PI * 2.0 / per + (i % centers) * 0.7;
                var at = c + new Vector3((float)Math.Cos(a) * ring, (float)Math.Sin(a) * ring, 0f);
                float z;
                if (SpotResolver.TryGetGroundZ(at.X, at.Y, at.Z + 2f, out z) && Math.Abs(z - ground) < 2f) at.Z = z;
                else at.Z = ground;
                _at[i] = at;
                _out[i] = false;
                _misses[i] = 0;
                _hitAt[i] = 0;
                _fire[i] = -1;
                count++;
                if (Blocked(player, at)) continue; // lit once the player or the truck has moved off it
                _fire[i] = ctx.Registry.StartFireId(at);
                if (_fire[i] == -1) { _out[i] = true; count--; } // the game wouldn't start this one
            }
            _startCount = count;
            _lit = true;
            Log.Write("Firefighter: " + count + " of " + n + " flames, game counts " + Flames());
        }

        private static bool Pressed(int control)
        {
            return Function.Call<bool>(Hash.IS_CONTROL_PRESSED, 0, control) || Function.Call<bool>(Hash.IS_DISABLED_CONTROL_PRESSED, 0, control);
        }

        /// <summary>True while the player uses the extinguisher, or the water cannon from the driver's seat of a fire truck. cannon: which of the two.</summary>
        private bool Spraying(Ped player, out bool cannon)
        {
            cannon = player.IsInVehicle();
            if (cannon)
            {
                Vehicle v = player.CurrentVehicle;
                if (v == null || v.Driver != player || v != Veh && v.Model.Hash != FireTruckHash) return false;
                return Pressed(69) || Pressed(70) || Pressed(114);
            }
            if (Function.Call<uint>(Hash.GET_SELECTED_PED_WEAPON, player) != (uint)ExtinguisherHash) return false;
            return Function.Call<bool>(Hash.IS_PED_SHOOTING, player) || Pressed(24);
        }

        /// <summary>Every tick: notes which flames are in the spray right now. The cannon reaches 40 m within 30 degrees of the camera,
        /// the extinguisher 10 m within 45 degrees of the camera or of where the player faces.</summary>
        private void TrackSpray(Ped player, int now)
        {
            if (!_lit) return;
            bool cannon;
            bool dev = DevSpray;
            if (!dev && !Spraying(player, out cannon)) return;
            cannon = player.IsInVehicle();
            Vector3 me = player.Position, cam = GameplayCamera.Position, dir = GameplayCamera.Direction, face = player.ForwardVector;
            dir.Z = 0f;
            face.Z = 0f;
            float dl = dir.Length(), fl = face.Length();
            float reach = cannon ? CannonReach : HoseReach, cone = cannon ? CannonCone : HoseCone;
            for (int i = 0; i < _points; i++)
            {
                if (_out[i]) continue;
                if (dev) { _hitAt[i] = now; continue; }
                if (_at[i].DistanceTo(me) > reach) continue;
                if (InCone(_at[i] - cam, dir, dl, cone) || !cannon && InCone(_at[i] - me, face, fl, cone)) _hitAt[i] = now;
            }
        }

        private static bool InCone(Vector3 to, Vector3 dir, float dirLength, float cone)
        {
            to.Z = 0f;
            float l = to.Length();
            if (l < 1.5f) return true; // right underfoot
            if (dirLength < 0.01f) return false;
            return (to.X * dir.X + to.Y * dir.Y) / (l * dirLength) >= cone;
        }

        /// <summary>The player is standing on it, or the work truck is parked over it.</summary>
        private bool Blocked(Ped player, Vector3 p)
        {
            return player.Position.DistanceTo(p) < 2f || UnderTruck(p);
        }

        private bool UnderTruck(Vector3 p)
        {
            if (Veh == null || !Veh.Exists()) return false;
            Vector3 off = Veh.GetPositionOffset(p);
            return off.X > _truckMin.X - 1.5f && off.X < _truckMax.X + 1.5f && off.Y > _truckMin.Y - 1.5f && off.Y < _truckMax.Y + 1.5f && Math.Abs(off.Z) < 4f;
        }

        /// <summary>A flame that went out under the player's spray stays out; one the game put out by itself is lit again,
        /// but never under the player or the truck.</summary>
        private void KeepBurning(Ped player, JobContext ctx, int now)
        {
            for (int i = 0; i < _points; i++)
            {
                if (_out[i]) continue;
                bool hit = _hitAt[i] != 0 && now - _hitAt[i] <= HitMs;
                if (Function.Call<int>(Hash.GET_NUMBER_OF_FIRES_IN_RANGE, _at[i].X, _at[i].Y, _at[i].Z, FlameReach) > 0)
                {
                    _misses[i] = 0;
                    if (!UnderTruck(_at[i])) continue;
                    // The truck was driven onto it: put it out so the truck doesn't burn. The player did that, so it counts as put out by them.
                    Function.Call(Hash.STOP_FIRE_IN_RANGE, _at[i].X, _at[i].Y, _at[i].Z, FlameReach);
                    PutOut(i, ctx, true);
                    continue;
                }
                if (hit) { PutOut(i, ctx, true); continue; }
                // Smothered by the truck parked on it: the player's doing if it was burning. A spot the truck already stood on
                // when the fire was lit never burned, so it doesn't count.
                if (UnderTruck(_at[i])) { PutOut(i, ctx, _fire[i] != -1); continue; }
                if (Blocked(player, _at[i])) continue; // lit again once the player steps off
                if (++_misses[i] > 8) { PutOut(i, ctx, false); Log.Write("Firefighter: a flame wouldn't stay lit, so it counts as out"); continue; }
                ctx.Registry.RemoveFire(_fire[i]);
                _fire[i] = ctx.Registry.StartFireId(_at[i]);
            }
        }

        private void PutOut(int i, JobContext ctx, bool sprayed)
        {
            _out[i] = true;
            ctx.Registry.RemoveFire(_fire[i]);
            _fire[i] = -1;
            if (sprayed) _sprayedOut++;
        }

        private int Burning()
        {
            int n = 0;
            for (int i = 0; i < _points; i++) if (!_out[i]) n++;
            return n;
        }

        private int Flames()
        {
            return Function.Call<int>(Hash.GET_NUMBER_OF_FIRES_IN_RANGE, _spot.X, _spot.Y, _spot.Z, FireRadius);
        }

        /// <summary>When the call is cut short (a mission, a character switch), the flames already sprayed out are paid for.</summary>
        public override int ComputePartialPay(JobContext ctx)
        {
            return _startCount > 0 && _sprayedOut > 0 ? PayRules.ComputePartial(Payout(ctx, 0, false).Fare, Math.Min(_sprayedOut, _startCount), _startCount) : 0;
        }

        public override void Cleanup(JobContext ctx)
        {
            if (_residentBlip != null && _residentBlip.Exists()) _residentBlip.Delete();
            _residentBlip = null;
            _carReq.Cancel();
            _pedReq.Cancel();
            for (int i = 0; i < _bins.Length; i++) if (_bins[i] != null) ctx.Registry.Release(_bins[i]);
            if (_resident != null) WalkAway(ref _resident, ctx);
            ctx.Registry.RemoveFires();
            if (_lit) Function.Call(Hash.STOP_FIRE_IN_RANGE, _spot.X, _spot.Y, _spot.Z, FireRadius + 4f);
            if (_lentTo != null && _lentTo.Exists())
                Function.Call(Hash.REMOVE_WEAPON_FROM_PED, _lentTo, ExtinguisherHash);
            for (int i = 0; i < MaxCars; i++)
            {
                Vehicle car = _cars[i];
                _cars[i] = null;
                if (car == null) continue;
                // Back to an ordinary car before it is let go: no proofs, unlocked, and it can be moved out of the lane.
                if (car.Exists())
                {
                    car.IsExplosionProof = false;
                    car.IsFireProof = false;
                    Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, car, 1);
                    if (!car.IsDead) Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, car, false);
                }
                ctx.Registry.Release(car);
            }
        }
    }
}
