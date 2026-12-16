// Jobs & Gigs: Vigilante, the way the older games played it: chase a suspect in a police car and stop them, dead or alive. The next
// one comes straight away, harder and better paid, until somebody gets away. Surrendering suspects can be arrested for a bonus.
// They drive, ride or run, and whoever runs may steal a car from the traffic, which starts the chase again.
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
    public sealed class VigilanteJob : WorkJob
    {
        private const int ChaseMaxMs = 360000, OnFootMs = 120000;
        private static readonly string[][] Cars =
        {
            new[] { "emperor", "primo", "stanier" }, new[] { "buffalo", "fugitive", "schafter2" }, new[] { "buffalo", "sultan", "schafter2" }
        };
        private static readonly string[] Models = { "s_m_y_robber_01", "a_m_m_soucent_01", "a_m_y_hipster_01" };
        private static readonly string[] Bikes = { "daemon", "bagger", "bati" };
        private static readonly string[] Bikers = { "g_m_y_lost_01", "g_m_y_lost_02", "g_m_y_lost_03" };
        private const float FootNear = 45f;      // close enough for someone on foot to notice the police
        private const float StealReach = 50f;
        private const int StealMs = 14000;       // how long they try for one car
        private const int TiredMs = 25000;       // a runner who is still being followed gives up after this
        private const int DontInfluenceWantedLevel = 42; // ped config flag: the police don't mind what happens to them
        private const float NoticeNear = 150f, NoticeSight = 350f; // they only run once the police car is this close, or in sight
        private const float CloseOnce = 250f, EscapeFar = 600f;    // the escape clock only runs after the player was this close once
        private const int EscapeMs = 30000, MaxRestarts = 3;

        private enum Ending { GivesUp, Runs, Fights }

        private sealed class Suspect
        {
            public Ped Ped;
            public Blip Blip;
            public Ending Ending;
            public bool Told, Arrested, Tired;
            public bool Open { get { return !Arrested && Ped != null && Ped.Exists() && !Ped.IsDead; } }
        }

        private static int _caughtInARow; // suspects stopped since the last one got away, or since the work started
        private static bool _keepsComing;
        public static void ResetStreak() { _caughtInARow = 0; _keepsComing = false; }

        /// <summary>After a catch the next suspect comes without asking.</summary>
        public static bool KeepsComing { get { return _keepsComing; } }

        /// <summary>The Final Test starts at a higher level with this. Only ever set by the dev tools.</summary>
#if DEVTOOLS
        internal static int DevLevel = -1;
#else
        private const int DevLevel = -1;
#endif

        /// <summary>The kind of suspect the Final Test wants next, or -1.</summary>
#if DEVTOOLS
        internal static int DevKind = -1;
#else
        private const int DevKind = -1;
#endif

        /// <summary>The Final Test wants the suspect to steal a car.</summary>
#if DEVTOOLS
        internal static bool DevSteal;
#else
        private const bool DevSteal = false;
#endif

        /// <summary>A suspect drove off in a stolen car.</summary>
        internal bool Stole { get { return _stolen; } }

        private readonly ModelRequest _carReq = new ModelRequest(), _pedReq = new ModelRequest();
        private readonly List<Suspect> _suspects = new List<Suspect>();
        private readonly Vector3 _at;
        private readonly int _level;
        private readonly bool _next;
        private readonly WorkRules.Chase _kind;
        private readonly WorkRules.ChaseTier _tier;
        private Vehicle _car;
        private Blip _carBlip;
        private bool _chaseOver, _escaped, _won, _hostile, _stolen;
        private Vehicle _target;       // the car somebody is about to steal
        private int _thefts, _stealAt, _stealUntil;
        private int _outAt, _chaseAt, _stillMs, _farMs, _checkAt, _arrests, _restarts;
        private bool _fleeing, _closeOnce, _wrecked;
        private bool _chasing;         // the chase is on (ToDropoff or later): any car will do to follow
        private float _suspectFar = float.MaxValue; // the nearest open suspect, measured every tick
        private readonly string _objStop, _objStop1; // built once, so nothing is formatted every frame

        public static WorkJob Create(Vehicle veh, JobContext ctx)
        {
            // A road spot 180-320 m away: close enough that its traffic lanes are loaded.
            // Someone on foot starts closer, where the pavements are loaded too.
            WorkRules.Chase kind = DevKind >= 0 ? (WorkRules.Chase)DevKind : WorkRules.ChaseKind(ctx.Rng.Next(100));
            bool foot = kind == WorkRules.Chase.OnFoot;
            for (int i = 0; i < (foot || i >= 12 ? 18 : 6); i++)
            {
                if (foot && DevKind < 0 && i >= 12) { foot = false; kind = WorkRules.Chase.Car; } // nothing but freeway around here
                double a = ctx.Rng.NextDouble() * Math.PI * 2.0;
                float d = foot ? 110f + (float)ctx.Rng.NextDouble() * 60f : 180f + (float)ctx.Rng.NextDouble() * 140f;
                Vector3 pos;
                float heading;
                if (!Roads.Lane(veh.Position + new Vector3((float)Math.Cos(a) * d, (float)Math.Sin(a) * d, 0f), out pos, out heading)) continue;
                float got = pos.DistanceTo(veh.Position);
                if (foot && !Roads.Pavement(pos, out pos)) continue;
                if (got > (foot ? 80f : 120f) && got < (foot ? 220f : 450f) && !StopPicker.IsRestrictedZone(pos.X, pos.Y)) return new VigilanteJob(veh, ctx, pos, kind);
            }
            return null;
        }

        private VigilanteJob(Vehicle veh, JobContext ctx, Vector3 at, WorkRules.Chase kind) : base(DutyJob.Vigilante, veh, ctx)
        {
            _at = at;
            _kind = kind;
            _level = DevLevel >= 0 ? DevLevel : _caughtInARow;
            _next = _keepsComing;
            _tier = WorkRules.VigilanteTier(_level);
            Estimate = Scaled(ctx, WorkRules.VigilantePay(Pay.Base, _level));
            OfferSummary = Lang.C(_kind == WorkRules.Chase.OnFoot ? "vigilante.offer.foot" : _kind == WorkRules.Chase.Bikers ? "vigilante.offer.biker" : "vigilante.offer", "area", GTA.World.GetZoneLocalizedName(at), "est", Money(Estimate));
            _objStop = Lang.C("vigilante.obj.stop");
            _objStop1 = Lang.C("vigilante.obj.stop1");
        }

        private static int Scaled(JobContext ctx, int pay) { return (int)(pay * PayRules.ClampScale(ctx.Config.PayScale)); }

        public override int OnEnterState(JobState state, JobContext ctx)
        {
            if (state == JobState.ToPickup)
            {
                ctx.Blips.SetStop(_at, Lang.T("vigilante.blip"), BlipColor.Red);
                string[] cars = _kind == WorkRules.Chase.Bikers ? Bikes : Cars[_tier.Cars];
                string[] people = _kind == WorkRules.Chase.Bikers ? Bikers : Models;
                if (_kind != WorkRules.Chase.OnFoot) _carReq.Begin(cars[ctx.Rng.Next(cars.Length)]);
                _pedReq.Begin(people[ctx.Rng.Next(people.Length)]);
                return 30000;
            }
            if (state == JobState.ToDropoff)
            {
                ctx.Blips.Clear();
                if (!Running)
                    ctx.Bars.ConfigureProgressAndMoney(Lang.T(_kind == WorkRules.Chase.Bikers && !_stolen ? "bar.vigilante.biker" : "bar.vigilante"), Lang.T("bar.pay"), plain: true);
                // What to do is the objective line; the help box only carries news (a stolen car, the next suspect's pay).
                if (_stolen) Help.Show(Lang.C("vigilante.stole"), 7000, true);
                else if (_next) Help.Show(Lang.C(_kind == WorkRules.Chase.OnFoot ? "vigilante.next.foot" : _kind == WorkRules.Chase.Bikers ? "vigilante.next.biker" : "vigilante.next", "area", GTA.World.GetZoneLocalizedName(_at), "est", Money(Estimate)), 7000, true);
                _chaseAt = Game.GameTime;
                _chasing = true;
                return ChaseMaxMs + 60000; // the car breaks down at 6 minutes, so this never decides it
            }
            return OnFootMs;
        }

        public override JobState OnTimeout(JobState state, JobContext ctx)
        {
            // Still fighting, or standing there with their hands up: that isn't an escape, so the clock starts again.
            if (state == JobState.AtDropoff && _restarts < MaxRestarts && SuspectWithin(100f))
            {
                _restarts++;
                for (int i = 0; i < _suspects.Count; i++) if (_suspects[i].Open) _suspects[i].Told = false; // hands up again, or back to it
                Log.Write("Vigilante: suspects still at the scene, so the arrest goes on");
                return JobState.AtDropoff;
            }
            return state == JobState.AtDropoff || state == JobState.ToDropoff ? Escaped() : JobState.Interrupted;
        }

        private int OpenCount()
        {
            int n = 0;
            for (int i = 0; i < _suspects.Count; i++) if (_suspects[i].Open) n++;
            return n;
        }

        private bool SuspectWithin(float range)
        {
            Vector3 me = Game.Player.Character.Position;
            for (int i = 0; i < _suspects.Count; i++)
                if (_suspects[i].Open && _suspects[i].Ped.Position.DistanceTo(me) <= range) return true;
            return false;
        }

        /// <summary>The police car is wrecked: the chase is off, with no mark against the player.</summary>
        private bool Wrecked { get { return _wrecked || Veh == null || JobRunner.IsDestroyed(Veh); } }

        /// <summary>The suspect has seen the police: the driver floors it and a passenger starts shooting; anyone on foot runs.</summary>
        private void Notice(Ped player)
        {
            _fleeing = true;
            for (int i = 0; i < _suspects.Count; i++)
            {
                Suspect s = _suspects[i];
                if (!s.Open) continue;
                if (Running) Flee(s.Ped, player);
                else if (i == 0 && _car != null && _car.Exists() && s.Ped.IsInVehicle(_car)) FleeByCar(s.Ped);
                else if (i > 0 && s.Ending == Ending.Fights) Arm(s.Ped);
            }
            Log.Write("Vigilante: the suspect spotted the police");
        }

        /// <summary>The suspect is on foot, so there is no car to stop.</summary>
        private bool Running { get { return _kind == WorkRules.Chase.OnFoot && !_stolen; } }

        /// <summary>The suspects couldn't be put on the road: the call ends with a reason, and no mark against the player.</summary>
        private JobState CalledOff()
        {
            Feed("work.calledOff");
            return JobState.Interrupted;
        }

        private JobState Escaped()
        {
            _escaped = true;
            Feed("vigilante.escaped");
            return JobState.Interrupted;
        }

        public override JobState OnTickState(JobState state, JobContext ctx, double dt)
        {
            Ped player = Game.Player.Character;
            // A police car wrecked after the player already swapped to another car doesn't end the chase.
            bool otherCar = _chasing && player.IsInVehicle() && (VehLost || !player.IsInVehicle(Veh));
            if (state != JobState.AtDropoff && !_stolen && !_wrecked && !otherCar && Wrecked)
            {
                _wrecked = true; // RequiresVehicle goes false, so this ends as an interruption and not a failure
                Feed("vigilante.wrecked");
                return JobState.Interrupted;
            }
            if (state == JobState.ToPickup) return Spawn(ctx);
            Objective.Show(OpenCount() > 1 ? _objStop : _objStop1);

            float d = float.MaxValue;
            bool gone = false;
            Ped nearest = null;
            for (int i = 0; i < _suspects.Count; i++)
            {
                Suspect s = _suspects[i];
                if (s.Open)
                {
                    float far = player.Position.DistanceTo(s.Ped.Position);
                    if (far < d) { d = far; nearest = s.Ped; }
                }
                else if (!s.Arrested && !s.Ped.Exists()) gone = true;
                else Unmark(s);
            }
            _suspectFar = d;
            if (d == float.MaxValue) return gone ? Escaped() : JobState.Done;

            int now = Game.GameTime;
            int step = Math.Min(1000, now - _checkAt);
            if (step >= 250)
            {
                _checkAt = now;
                if (!_fleeing && nearest != null && (d < NoticeNear || d < NoticeSight && Function.Call<bool>(Hash.HAS_ENTITY_CLEAR_LOS_TO_ENTITY, player, nearest, 17)))
                    Notice(player);
                if (d <= CloseOnce) _closeOnce = true;
                _farMs = _closeOnce && d > EscapeFar ? _farMs + step : 0;
                if (_farMs > EscapeMs) return Escaped();
                float hp = _car != null && _car.Exists() ? Math.Max(0f, (_car.BodyHealth - 350f) / 6.5f) : 0f;
                if (!Running) ctx.Bars.UpdateProgressAndMoney(hp, Estimate);
                if (state == JobState.ToDropoff && Stopped(d, hp, step, now))
                {
                    GetOut(ctx);
                    return JobState.AtDropoff;
                }
            }
            if (state == JobState.ToDropoff && !Running) return state;
            Suspect last = null;
            int open = 0;
            for (int i = 0; i < _suspects.Count; i++)
                if (_suspects[i].Open) { last = _suspects[i]; open++; }
            if (open == 1 && Steals(last, player, ctx, now))
            {
                if (state == JobState.ToDropoff) // still far off: the same chase on the same clock, now with a car
                {
                    int since = _chaseAt;
                    OnEnterState(state, ctx);
                    _chaseAt = since;
                }
                return JobState.ToDropoff;
            }
            if (state == JobState.ToDropoff) return state;
            for (int i = 0; i < _suspects.Count; i++)
                if (_suspects[i].Open) OnFoot(_suspects[i], player, ctx, now);
            return JobState.AtDropoff;
        }

        /// <summary>Someone running looks for a car in the traffic around them, pulls the driver out and drives off. True once they are away in it.</summary>
        private bool Steals(Suspect s, Ped player, JobContext ctx, int now)
        {
            if (_thefts <= 0 || !_fleeing || s.Ending != Ending.Runs || s.Tired) return false;
            if (_target != null)
            {
                if (_target.Exists() && s.Ped.IsInVehicle(_target) && _target.Driver == s.Ped)
                {
                    DriveOff(s, ctx);
                    return true;
                }
                if (now < _stealUntil && _target.Exists() && !_target.IsDead && !player.IsInVehicle(_target)
                    && s.Ped.Position.DistanceTo(_target.Position) < StealReach + 15f) return false;
                _target = null; // it got away from them
                _stealAt = now + 3000;
                if (!s.Ped.IsInVehicle()) Flee(s.Ped, player);
                return false;
            }
            if (now < _stealAt || s.Ped.IsInVehicle() || s.Ped.IsRagdoll) return false;
            _stealAt = now + 1500;
            _target = CarToSteal(s.Ped, player, ctx);
            if (_target == null) return false;
            _stealUntil = now + StealMs;
            Log.Write("Vigilante: the suspect goes for a " + _target.DisplayName + ", " + s.Ped.Position.DistanceTo(_target.Position).ToString("0") + " m away");
            // 1 = try again when interrupted, 8 = pull out whoever is driving. No time limit, because the game would then teleport them in.
            Function.Call(Hash.TASK_ENTER_VEHICLE, s.Ped, _target, -1, -1, 2.0f, 1 | 8, 0);
            return false;
        }

        /// <summary>The nearest ordinary car that is slow enough to stop. Never one that belongs to the player, a mission or another mod.</summary>
        private Vehicle CarToSteal(Ped ped, Ped player, JobContext ctx)
        {
            Vehicle best = null;
            float bestD = StealReach;
            foreach (Vehicle v in GTA.World.GetNearbyVehicles(ped.Position, StealReach))
            {
                if (v == null || !v.Exists() || v.IsDead || v.IsPersistent || v == Veh || v == _car || v == player.LastVehicle || !v.Model.IsCar) continue;
                if (v.ClassType == VehicleClass.Emergency || v.Speed > 9f || v.BodyHealth < 700f || v.EngineHealth < 500f) continue;
                if (Function.Call<int>(Hash.GET_VEHICLE_DOOR_LOCK_STATUS, v) > 1 && Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, v, -1, true)) continue;
                float d = v.Position.DistanceTo(ped.Position);
                if (d >= bestD) continue;
                bestD = d;
                best = v;
            }
            return best;
        }

        private void DriveOff(Suspect s, JobContext ctx)
        {
            _thefts--;
            LetGoOfCar(ctx);
            _car = _target;
            _target = null;
            _car.IsPersistent = true; // traffic cars vanish on their own otherwise
            _stolen = true;
            _fleeing = true;
            _chaseOver = false;
            _stillMs = 0;
            s.Told = false;
            s.Ending = ctx.Rng.Next(100) < _tier.Fights ? Ending.Fights : ctx.Rng.Next(2) == 0 ? Ending.Runs : Ending.GivesUp;
            _suspects.Remove(s);
            _suspects.Insert(0, s); // the first one is always the driver
            Mark(s);
            FleeByCar(s.Ped);
            Log.Write("Vigilante: the suspect stole a " + _car.DisplayName);
        }

        private void LetGoOfCar(JobContext ctx)
        {
            if (_car == null) return;
            if (!_stolen) ctx.Registry.Release(_car);
            else if (_car.Exists()) _car.MarkAsNoLongerNeeded();
            _car = null;
        }

        private static void Flee(Ped p, Ped from) { Function.Call(Hash.TASK_SMART_FLEE_PED, p, from, 600f, -1, true, false); }

        /// <summary>8 = flee the player, in a hurry but steering around traffic.</summary>
        private void FleeByCar(Ped driver)
        {
            Function.Call(Hash.TASK_VEHICLE_MISSION_PED_TARGET, driver, _car, Game.Player.Character, 8,
                _tier.Speed + (_kind == WorkRules.Chase.Bikers && !_stolen ? 4f : 0f), 786468, -1f, -1f, true);
        }

        private JobState Spawn(JobContext ctx)
        {
            bool foot = _kind == WorkRules.Chase.OnFoot;
            LoadStatus car = foot ? LoadStatus.Ready : _carReq.Poll(), ped = _pedReq.Poll();
            if (car == LoadStatus.Loading || ped == LoadStatus.Loading) return JobState.ToPickup;
            Vector3 pos;
            float heading;
            if (car != LoadStatus.Ready || ped != LoadStatus.Ready || !foot && !ctx.Registry.CanSpawnVehicle || !Roads.Lane(_at, out pos, out heading)) return CalledOff();
            int people = _tier.People;
            if (foot) pos = SpotResolver.ResolveFootSpot(_at);
            else
            {
                _car = GTA.World.CreateVehicle(_carReq.Model, pos, heading);
                _carReq.ReleaseModel();
                if (_car == null || !_car.Exists()) { _car = null; return CalledOff(); }
                ctx.Registry.TrackVehicle(_car, Markers.MakePlate(40 + ctx.Rng.Next(50), Markers.RoleWork));
                Function.Call(Hash.SET_VEHICLE_ENGINE_ON, _car, true, true, false);
                people = Math.Min(people, 1 + Function.Call<int>(Hash.GET_VEHICLE_MAX_NUMBER_OF_PASSENGERS, _car));
            }
            SetHostile(ctx, true);
            for (int i = 0; i < people && ctx.Registry.CanSpawnPed; i++)
            {
                Ped p = GTA.World.CreatePed(_pedReq.Model, pos + new Vector3(i * 1.2f, 0f, 1f), heading);
                if (p == null || !p.Exists()) continue;
                ctx.Registry.Track(p, ctx.Registry.HostileGroup);
                p.AlwaysKeepTask = true;
                Function.Call(Hash.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS, p, true);
                Function.Call(Hash.SET_PED_CONFIG_FLAG, p, DontInfluenceWantedLevel, true);
                Function.Call(Hash.SET_PED_FLEE_ATTRIBUTES, p, 0, false);
                if (!foot) p.SetIntoVehicle(_car, (VehicleSeat)(i - 1));
                int roll = ctx.Rng.Next(100);
                var s = new Suspect { Ped = p, Ending = roll < _tier.Fights ? Ending.Fights : roll < _tier.Fights + 30 ? Ending.Runs : Ending.GivesUp };
                if (foot)
                {
                    if (s.Ending == Ending.GivesUp) s.Ending = Ending.Runs; // somebody already running makes you work for it
                    Function.Call(Hash.TASK_WANDER_STANDARD, p, 10f, 10); // walks along until they see the police
                    Mark(s);
                }
                else if (i > 0) s.Ending = Ending.Fights; // the passenger shoots from the car once they're spotted
                _suspects.Add(s);
            }
            _pedReq.ReleaseModel();
            if (_suspects.Count == 0) return CalledOff();
            Log.Write("Vigilante: " + _kind + ", level " + (_level + 1) + ", " + _suspects.Count + " suspects");
            // Two in three of those on foot go for a car sooner or later, and one in three of the others once theirs is gone.
            _thefts = DevKind >= 0 ? (DevSteal ? 1 : 0) : ctx.Rng.Next(3) < (foot ? 2 : 1) ? 1 + ctx.Rng.Next(2) : 0;
            _stealAt = Game.GameTime + 5000 + ctx.Rng.Next(6000);
#if DEVTOOLS
            if (DevSteal && DevKind >= 0) _suspects[0].Ending = Ending.Runs;
#endif
            if (foot) return JobState.ToDropoff;
            // Driving along like anyone else until they see the police car.
            Function.Call(Hash.TASK_VEHICLE_DRIVE_WANDER, _suspects[0].Ped, _car, 12f, 786603);
            _carBlip = _car.AddBlip();
            if (_carBlip != null && _carBlip.Exists())
            {
                _carBlip.Color = BlipColor.Red;
                _carBlip.Name = Lang.T("vigilante.blip");
            }
            return JobState.ToDropoff;
        }

        private static void Arm(Ped p)
        {
            Function.Call(Hash.GIVE_WEAPON_TO_PED, p, Game.GenerateHash("WEAPON_PISTOL"), 90, false, true);
            p.Accuracy = 10;
            for (int attr = 1; attr <= 3; attr++) Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, p, attr, true);
            Function.Call(Hash.TASK_COMBAT_PED, p, Game.Player.Character, 0, 16);
        }

        private void SetHostile(JobContext ctx, bool on)
        {
            if (on == _hostile) return;
            _hostile = on;
            int them = ctx.Registry.HostileGroup.Hash;
            Feelings(on ? 5 : 3, them, Game.Player.Character.RelationshipGroup.Hash);
            Feelings(on ? 5 : 3, them, Game.GenerateHash(FriendsGroup));
        }

        private bool Stopped(float d, float hp, int step, int now)
        {
            if (Running) return d < FootNear || now - _chaseAt > ChaseMaxMs;
            if (_car == null || !_car.Exists() || _car.IsDead) return true;
            Ped driver = _suspects[0].Ped;
            if (!_suspects[0].Open || !driver.IsInVehicle(_car)) return true;
            _stillMs = _car.Speed < 1.5f && d < 18f ? _stillMs + step : 0;
            return hp <= 0f || _stillMs > 4000 || now - _chaseAt > ChaseMaxMs;
        }

        private void GetOut(JobContext ctx)
        {
            _chaseOver = true;
            _outAt = Game.GameTime;
            if (!Running) _stealAt = _outAt + 4000;
            if (_carBlip != null && _carBlip.Exists()) _carBlip.Delete();
            _carBlip = null;
            bool car = _car != null && _car.Exists();
            if (car)
            {
                Function.Call(Hash.SET_VEHICLE_ENGINE_ON, _car, false, true, true);
                Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, _car, true);
            }
            for (int i = 0; i < _suspects.Count; i++)
            {
                Suspect s = _suspects[i];
                if (!s.Open) continue;
                if (car && s.Ped.IsInVehicle()) Function.Call(Hash.TASK_LEAVE_VEHICLE, s.Ped, _car, 256);
                Mark(s);
            }
            Help.ShowOnce("vigilante.prompt.arrest", Lang.C("vigilante.prompt.arrest", "bonus", Money(Scaled(ctx, WorkRules.ArrestBonus))));
        }

        private static void Mark(Suspect s)
        {
            if (s.Blip != null && s.Blip.Exists()) return;
            s.Blip = s.Ped.AddBlip();
            if (s.Blip == null || !s.Blip.Exists()) return;
            s.Blip.Color = BlipColor.Red;
            s.Blip.Scale = 0.7f; // a person: the small enemy blip
            s.Blip.Name = Lang.T("vigilante.blip");
        }

        private void OnFoot(Suspect s, Ped player, JobContext ctx, int now)
        {
            if (_target != null && _target.Exists() && s.Ped.IsInVehicle(_target)) return; // sliding over to the wheel
            if (s.Ped.IsInVehicle())
            {
                // A wedged or overturned car can keep the door shut: ask again, then let them out beside it.
                if (now - _outAt > 6000)
                {
                    _outAt = now;
                    Function.Call(Hash.TASK_LEAVE_VEHICLE, s.Ped, s.Ped.CurrentVehicle, 256 | 16);
                }
                return;
            }
            if (!s.Told)
            {
                s.Told = true;
                if (s.Ending == Ending.Runs) { if (_target == null) Flee(s.Ped, player); }
                else if (s.Ending == Ending.Fights) Arm(s.Ped);
                else Function.Call(Hash.TASK_HANDS_UP, s.Ped, OnFootMs, player, -1, true);
            }
            if (s.Ending == Ending.Runs && !s.Tired && now - _outAt > TiredMs
                && !player.IsInVehicle() && player.Position.DistanceTo(s.Ped.Position) < 12f)
            {
                s.Tired = true;
                Function.Call(Hash.TASK_HANDS_UP, s.Ped, OnFootMs, player, -1, true);
            }
            // Armed suspects don't give themselves up.
            if (s.Ending == Ending.Fights || player.IsInVehicle() || player.Position.DistanceTo(s.Ped.Position) > (s.Ending == Ending.Runs ? 2.6f : 2.2f)) return;
            s.Arrested = true;
            _arrests++;
            Speech.Say(s.Ped, NpcSpeech.Annoyed);
            Unmark(s);
            Function.Call(Hash.TASK_HANDS_UP, s.Ped, 8000, player, -1, true);
            ctx.Registry.Release(s.Ped);
        }

        private static void Unmark(Suspect s)
        {
            if (s.Blip != null && s.Blip.Exists()) s.Blip.Delete();
            s.Blip = null;
        }

        public override JobResult BuildCompletionResult(JobContext ctx)
        {
            int total = Estimate + Scaled(ctx, WorkRules.ArrestBonus * _arrests);
            _won = true;
            _caughtInARow++;
            _keepsComing = true;
            return new JobResult { Fare = total, Total = total, Stars = 5, BonusLabel = Lang.T(_arrests > 0 ? "vigilante.bonus.arrest" : "vigilante.bonus.dead") };
        }

        // Once they're out of their car, yours no longer matters. After a theft any car will do to follow them.
        // Chasing a runner on foot isn't leaving the car, and a wrecked one ends the chase without a failure.
        // Once the chase is on, the player may swap to any car, or follow on foot while the suspect is in reach: neither fails it.
        public override bool RequiresVehicle
        {
            get
            {
                if (_chasing && (Game.Player.Character.IsInVehicle() || _suspectFar <= EscapeFar)) return false;
                return !_chaseOver && !_stolen && !Running && !Wrecked;
            }
        }

        /// <summary>Half pay when one of two was already stopped and the other got away.</summary>
        public override int ComputePartialPay(JobContext ctx)
        {
            for (int i = 0; i < _suspects.Count; i++) if (_suspects[i].Arrested || _suspects[i].Ped.Exists() && _suspects[i].Ped.IsDead) return Estimate / 2;
            return 0;
        }

        public override string StatusLine { get { return _escaped ? "" : _chaseOver ? Lang.C("vigilante.prompt.arrest", "bonus", Money(WorkRules.ArrestBonus)) : Lang.C("vigilante.start"); } } // plain text: the status line has no colour codes

        public override void Cleanup(JobContext ctx)
        {
            if (!_won) ResetStreak();
            _carReq.Cancel();
            _pedReq.Cancel();
            SetHostile(ctx, false);
            if (_carBlip != null && _carBlip.Exists()) _carBlip.Delete();
            _carBlip = null;
            for (int i = 0; i < _suspects.Count; i++)
            {
                Unmark(_suspects[i]);
                if (!_suspects[i].Arrested) ctx.Registry.Release(_suspects[i].Ped);
            }
            _suspects.Clear();
            LetGoOfCar(ctx);
            _target = null;
        }
    }
}
