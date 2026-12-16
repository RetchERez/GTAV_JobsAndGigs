// Jobs & Gigs: Paramedic. Reach the patient, treat them, get them to hospital before their condition runs out (JOBS_4_TO_6.md).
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
    public sealed class ParamedicJob : WorkJob, ISafetyTimeout
    {
        private const int TreatMs = 4000, BoardMs = 30000;
        private const int SceneMs = 600000; // a backstop only: the first one goes on, the second hands the call over
        private const string Limp = "move_injured_generic";
        private static readonly string[] Models = { "a_m_y_hipster_01", "a_f_y_hipster_01", "a_m_m_business_01", "a_m_m_soucent_01", "a_f_y_soucent_01", "a_m_m_farmer_01" };

        private static readonly string[] Wrecks = { "asea", "primo", "ingot", "emperor" };
        private const string Slumped = "WORLD_HUMAN_BUM_SLUMPED";
        private const string LieDict = "mini@cpr@char_b@cpr_def", LieClip = "cpr_pumpchest_idle";
        private const string PumpedDict = "mini@cpr@char_b@cpr_str", PumpDict = "mini@cpr@char_a@cpr_str", PumpClip = "cpr_pumpchest";
        private const string HurtDict = "combat@damage@writheidle_a", HurtClip = "writhe_idle_a";
        private const int PumpMs = 7000, RiseMs = 3500;

        private enum Step { Bag, Treat, Board }

        private readonly Stop _scene, _hospital;
        private readonly ModelRequest _pedReq = new ModelRequest();
        private readonly Carry _bag = new Carry();
        private Ped _patient;
        private int _health, _stepAt, _treatedMs, _lastTickAt;
        private bool _spawnAsked, _resolved, _kneeling, _retried, _lost;
        private readonly Stranded _stranded = new Stranded();
        private Step _step;
        private Vector3 _spot, _door;
        private VehicleSeat _seat;
        private double _secondsToScene, _lossPerSecond = 0.25;
        private float _startDist;
        private readonly WorkRules.Scene _what;
        private readonly bool _critical; // collapsed: needs chest compressions, gets worse faster, pays more
        private readonly ModelRequest _carReq = new ModelRequest();
        private readonly AnimRequest _lie = new AnimRequest(), _pumped = new AnimRequest(), _pump = new AnimRequest();
        private Vehicle _wreck;
        private bool _wreckDone, _lying, _pumping;
        private int _riseAt;
        private int _backstops;
        private bool _sceneAgain; // the scene's backstop ran out once and the scene goes on: keep the step timing
        // Built once per call, so nothing is formatted every frame.
        private readonly string _objGo, _objBag, _objTreat, _objBoard, _objHospital, _helpGetOut, _promptTreat, _helpCloser, _helpFull;

        /// <summary>The scene the Final Test wants next, or -1.</summary>
#if DEVTOOLS
        internal static int DevScene = -1;
#else
        private const int DevScene = -1;
#endif

        /// <summary>For the test: the player is busy with the patient, and which special pose the game didn't have (null when all is well).</summary>
        internal bool Treating { get { return _kneeling; } }
        internal string MissingPose { get; private set; }
        internal bool SceneComplete { get { return _what != WorkRules.Scene.Crash || _wreck != null; } }

        public static WorkJob Create(Vehicle veh, JobContext ctx)
        {
            Vector3 p = veh.Position;
            int hour = GTA.World.CurrentTimeOfDay.Hours;
            StopType type = ctx.Rng.Next(2) == 0 ? StopType.Home : StopType.TaxiDest;
            Predicate<Stop> fits = s => StopFit.Patient(s) && StopFit.FarFrom(ctx.Stops, JobTable.Hospitals, s);
            Stop scene = ctx.Picker.Pick(ctx.Stops, type, p.X, p.Y, 400f, 2500f, hour, null, false, ctx.Rng, fits)
                      ?? ctx.Picker.Pick(ctx.Stops, StopType.Home, p.X, p.Y, 200f, 5000f, hour, null, false, ctx.Rng, fits);
            if (scene == null) return null;
            Stop hospital = JobTable.NearestBase(ctx.Stops, JobTable.Find(DutyJob.Paramedic), scene.X, scene.Y, true);
            if (hospital == null || hospital.Id == scene.Id) return null;
            return new ParamedicJob(veh, ctx, scene, hospital);
        }

        private ParamedicJob(Vehicle veh, JobContext ctx, Stop scene, Stop hospital) : base(DutyJob.Paramedic, veh, ctx)
        {
            _scene = scene;
            _hospital = hospital;
            _spot = Pos(scene);
            _door = Pos(hospital);
            ctx.Picker.Remember(scene.Id);
            _what = DevScene >= 0 ? (WorkRules.Scene)DevScene : WorkRules.PatientScene(ctx.Rng.Next(100));
            _critical = _what == WorkRules.Scene.Collapse;
            if (_critical) Worth = WorkRules.HardCallWorth;
            Estimate = Payout(ctx, 0.7, false, PayRules.RouteMiles(0, scene.Distance2D(hospital.X, hospital.Y))).Total;
            OfferSummary = Lang.C(_critical ? "paramedic.offer.critical" : _what == WorkRules.Scene.Crash ? "paramedic.offer.crash" : "paramedic.offer", "area", Area(scene), "est", Money(Estimate)) + " (" + Lang.Miles(PayRules.RouteMiles(0, scene.Distance2D(hospital.X, hospital.Y))) + ")";
            _objGo = Lang.C("paramedic.obj.go");
            _objBag = Lang.C("paramedic.obj.bag");
            _objTreat = Lang.C("paramedic.obj.treat");
            _objBoard = Lang.C("paramedic.obj.board");
            _objHospital = Lang.C("paramedic.obj.hospital");
            _helpGetOut = Lang.C("work.getOut");
            _promptTreat = Lang.C(_critical ? "paramedic.prompt.cpr" : "paramedic.prompt.treat");
            _helpCloser = Lang.C("paramedic.closer");
            _helpFull = Lang.C("work.full");
        }

        /// <summary>The scene's timer is a backstop only: no "Hurry up".</summary>
        public bool IsSafetyNet(JobState s) { return s == JobState.AtPickup; }

        public override int OnEnterState(JobState state, JobContext ctx)
        {
            if (state == JobState.ToPickup)
            {
                Target = _spot;
                ctx.Blips.SetStop(_spot, Lang.T("paramedic.blip"), BlipColor.Blue); // a person to collect: blue, with the route
            }
            else if (state == JobState.AtPickup)
            {
                // The backstop ran out once and the scene goes on: nothing is reset, the player carries on where they were.
                if (_sceneAgain) { _sceneAgain = false; return SceneMs; }
                if (_step == Step.Treat && !_bag.Active) _step = Step.Bag;
                _stepAt = Game.GameTime;
                if (_step == Step.Bag) ctx.Blips.MoveStop(RearOf(Veh), Lang.T("work.blip.vehicle"), BlipColor.Blue);
                return SceneMs; // a backstop only: the scene itself has no clock (see OnTimeout)
            }
            else if (state == JobState.ToDropoff)
            {
                StartLeg(ctx, _door, Places.Name(_hospital));
                _startDist = Veh.Position.DistanceTo(_door);
                ctx.Bars.ConfigureProgressAndMoney(Lang.T("bar.paramedic"), Lang.T("bar.pay"));
                // The objective line below says it; the drive needs no extra tip.
            }
            return 0;
        }

        public override JobState OnTimeout(JobState state, JobContext ctx)
        {
            // Like GTA IV, only getting there is timed: the scene has no clock, so the first backstop just starts it again.
            // Leaving (over 120 m) goes back to driving, and a patient who can't get in gives up on their own.
            // A scene left for a second backstop ends the call (the runner says it was cut short).
            if (state != JobState.AtPickup) return JobState.Idle;
            if (++_backstops < 2)
            {
                _sceneAgain = true;
                Log.Write("Paramedic: still at the scene after " + (SceneMs / 60000) + " minutes, the scene goes on");
                return JobState.AtPickup;
            }
            Log.Write("Paramedic: still at the scene after a second backstop, the call ends");
            return JobState.Interrupted;
        }

        public override JobState OnTickState(JobState state, JobContext ctx, double dt)
        {
            Ped player = Game.Player.Character;
            if (VehLost) return JobState.Interrupted;
            if (_patient != null)
            {
                if (!_patient.Exists()) { Log.Write("Paramedic: the patient is gone"); Feed("work.calledOff"); return JobState.Interrupted; }
                // The patient can't be hurt by anything else (see Protect), so only the player can fail the call this way.
                if (state != JobState.ToDropoff && PlayerHurt(player)) { HurtSomeone = true; return JobState.Failed; }
                if (_patient.IsDead)
                {
                    Log.Write("Paramedic: the patient died, cause " + Function.Call<int>(Hash.GET_PED_CAUSE_OF_DEATH, _patient));
                    return LosePatient();
                }
                if (_patient.Health < _health) _patient.Health = _health; // a knock from the traffic doesn't hurt them further
            }
            if (state == JobState.ToPickup) return ToScene(player, ctx, dt);
            if (state == JobState.AtPickup) return AtScene(player, ctx);
            return state == JobState.ToDropoff ? ToHospital(player, ctx, dt) : JobState.Done;
        }

        public override string FailKey { get { return _lost ? "paramedic.lost" : base.FailKey; } }

        /// <summary>The patient died, or their condition ran out, without the player hurting them: the call ends with no rating hit.</summary>
        private JobState LosePatient()
        {
            _lost = true;
            Feed("paramedic.lost");
            return JobState.Interrupted;
        }

        /// <summary>From the moment they are there until the call ends, nothing at the scene or on the road can kill them.</summary>
        private void Protect()
        {
            _patient.IsInvincible = true;
            Function.Call(Hash.CLEAR_ENTITY_LAST_DAMAGE_ENTITY, _patient);
        }

        /// <summary>The player shot or struck the patient, or hit them with the ambulance at speed. A slow nudge while parking doesn't count.</summary>
        private bool PlayerHurt(Ped player)
        {
            bool byPed = Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, _patient, player, true);
            bool byVeh = Veh != null && Veh.Exists() && Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, _patient, Veh, true);
            if (!byPed && !byVeh) return false;
            Function.Call(Hash.CLEAR_ENTITY_LAST_DAMAGE_ENTITY, _patient);
            if (byPed && !player.IsInVehicle()) return true;
            return Veh != null && Veh.Exists() && Veh.Speed > 4f || player.IsInVehicle() && player.CurrentVehicle != null && player.CurrentVehicle.Speed > 4f;
        }

        private JobState ToScene(Ped player, JobContext ctx, double dt)
        {
            if (!ctx.HeldByWanted) _secondsToScene += dt; // the police hold the job: the patient's clock waits
            if (player.IsInVehicle(Veh) && Game.Player.WantedLevel == 0) Objective.Show(_objGo); // the runner's own line ("Get back in", "Lose the cops") wins while out of the vehicle or wanted
            float d = SpotResolver.HorizontalDistance(player.Position, _spot);
            if (!_spawnAsked && SpotResolver.Near(_spot, d))
            {
                _spawnAsked = true;
                _spot = Roads.WaitingSpot(_spot); // beside the road, so the ambulance can get close
                Target = _spot;
                ctx.Blips.MoveStop(_spot, Lang.T("paramedic.blip"), BlipColor.Blue);
                _pedReq.Begin(Models[ctx.Rng.Next(Models.Length)]);
                Function.Call(Hash.REQUEST_CLIP_SET, Limp);
                if (_what == WorkRules.Scene.Crash) _carReq.Begin(Wrecks[ctx.Rng.Next(Wrecks.Length)]);
                if (_what != WorkRules.Scene.Street) Load(_lie, _critical ? LieDict : HurtDict);
                if (_critical) { Load(_pumped, PumpedDict); Load(_pump, PumpDict); }
                return JobState.ToPickup; // the place may have moved, so measure again first
            }
            if (_spawnAsked && _patient == null)
            {
                LoadStatus st = _pedReq.Poll();
                if (st == LoadStatus.Loading || _lie.Poll() == LoadStatus.Loading) return JobState.ToPickup;
                if (_what == WorkRules.Scene.Crash && !_wreckDone)
                {
                    LoadStatus car = _carReq.Poll();
                    if (car == LoadStatus.Loading) return JobState.ToPickup;
                    _wreckDone = true;
                    if (car == LoadStatus.Ready) PlaceWreck(ctx); // without room for a car it's just an injured person
                    return JobState.ToPickup;
                }
                if (st == LoadStatus.Ready) _patient = CreatePed(_pedReq, _spot, _scene.Heading, ctx, ctx.Registry.PassengersGroup);
                if (_patient == null) { Feed("work.calledOff"); return JobState.Interrupted; }
                if (_what == WorkRules.Scene.Crash) Function.Call(Hash.APPLY_PED_DAMAGE_PACK, _patient, "BigHitByVehicle", 0f, 1f);
                _health = _patient.Health;
                Protect();
                Pose();
            }
            return _patient != null && d <= 30f && Veh.Speed < 1f ? JobState.AtPickup : JobState.ToPickup;
        }

        private static void Load(AnimRequest anim, string dict)
        {
            if (Function.Call<bool>(Hash.DOES_ANIM_DICT_EXIST, dict)) anim.Begin(dict);
        }

        private static bool Has(AnimRequest anim, string clip)
        {
            return anim.Poll() == LoadStatus.Ready && Function.Call<float>(Hash.GET_ANIM_DURATION, anim.Dict, clip) > 0f;
        }

        private void Missing(string what)
        {
            if (MissingPose != null) return;
            MissingPose = what;
            Log.Write("Paramedic: the game has no " + what + ", so the usual pose is used");
        }

        /// <summary>The wrecked car at the kerb, with the patient on the ground beside it.</summary>
        private void PlaceWreck(JobContext ctx)
        {
            Vector3 pos;
            float heading;
            if (!ctx.Registry.CanSpawnVehicle || !Roads.CarSpot(_spot, false, out pos, out heading)) return;
            _wreck = GTA.World.CreateVehicle(_carReq.Model, pos, heading + 20f);
            _carReq.ReleaseModel();
            if (_wreck == null || !_wreck.Exists()) { _wreck = null; return; }
            _wreck.PlaceOnGround();
            ctx.Registry.TrackVehicle(_wreck, Markers.MakePlate(32, Markers.RoleWork));
            Vector3 front = _wreck.Model.Dimensions.Item2;
            Function.Call(Hash.SET_VEHICLE_DAMAGE, _wreck, front.X * 0.4f, front.Y, 0.2f, 900f, 300f, true);
            Function.Call(Hash.SET_VEHICLE_DAMAGE, _wreck, front.X, front.Y * 0.6f, 0.2f, 600f, 250f, true);
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, _wreck, false, true, true);
            Function.Call(Hash.SET_VEHICLE_UNDRIVEABLE, _wreck, true);
            Function.Call(Hash.SET_VEHICLE_DOORS_LOCKED, _wreck, 2);
            Function.Call(Hash.SET_VEHICLE_TYRE_BURST, _wreck, 0, true, 1000f);
            Function.Call(Hash.SMASH_VEHICLE_WINDOW, _wreck, 0);
            Function.Call(Hash.SET_VEHICLE_INDICATOR_LIGHTS, _wreck, 0, true);
            Function.Call(Hash.SET_VEHICLE_INDICATOR_LIGHTS, _wreck, 1, true);
            Function.Call(Hash.SET_VEHICLE_ENGINE_HEALTH, _wreck, 300f); // smokes but doesn't burn
            Function.Call(Hash.SET_VEHICLE_PETROL_TANK_HEALTH, _wreck, 1000f);
            _spot = SpotResolver.ResolveFootSpot(_wreck.GetOffsetPosition(new Vector3(front.X + 2.2f, -0.5f, 0f)));
            Vector3 off = _wreck.GetPositionOffset(_spot);
            if (Math.Abs(off.X) < front.X + 2f && Math.Abs(off.Y) < front.Y + 1.5f)
            {
                off.X = (off.X < 0f ? -1f : 1f) * (front.X + 2.2f);
                Vector3 clear = _wreck.GetOffsetPosition(off);
                float z;
                _spot = new Vector3(clear.X, clear.Y, SpotResolver.TryGetGroundZ(clear.X, clear.Y, clear.Z + 1.5f, out z) ? z : _spot.Z);
            }
            Function.Call(Hash.SET_VEHICLE_DOOR_OPEN, _wreck, off.X < 0f ? 1 : 0, false, true);
            Target = _spot;
            ctx.Blips.MoveStop(_spot, Lang.T("paramedic.blip"), BlipColor.Blue);
        }

        /// <summary>How the patient waits: slumped on the ground, flat on the back, or writhing beside the wreck.</summary>
        private void Pose()
        {
            string clip = _critical ? LieClip : HurtClip;
            _lying = _what != WorkRules.Scene.Street && Has(_lie, clip);
            if (_lying) { Play(_patient, _lie.Dict, clip); return; }
            if (_what != WorkRules.Scene.Street) Missing(clip);
            Function.Call(Hash.TASK_START_SCENARIO_IN_PLACE, _patient, Slumped, 0, true);
        }

        private static void Play(Ped ped, string dict, string clip)
        {
            Function.Call(Hash.TASK_PLAY_ANIM, ped, dict, clip, 4.0f, -4.0f, -1, 1, 0.0f, false, false, false);
        }

        private static Vector3 StartOf(string dict) { return Function.Call<Vector3>(Hash.GET_ANIM_INITIAL_OFFSET_POSITION, dict, PumpClip, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 2); }
        private static float TurnOf(string dict) { return Function.Call<Vector3>(Hash.GET_ANIM_INITIAL_OFFSET_ROTATION, dict, PumpClip, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 2).Z; }

        /// <summary>Both chest compression animations share one starting point, so the game's own numbers say where the player kneels.</summary>
        private void KneelBeside(Ped player)
        {
            Vector3 gap = StartOf(PumpDict) - StartOf(PumpedDict), p = _patient.Position;
            float far = (float)Math.Sqrt(gap.X * gap.X + gap.Y * gap.Y), turn = _patient.Heading - TurnOf(PumpedDict);
            if (far > 0.2f && far < 2f)
            {
                double r = turn * Math.PI / 180.0;
                float c = (float)Math.Cos(r), s = (float)Math.Sin(r);
                Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, player, p.X + gap.X * c - gap.Y * s, p.Y + gap.X * s + gap.Y * c, player.Position.Z, false, false, false);
                player.Heading = turn + TurnOf(PumpDict);
                return;
            }
            Log.Write("Paramedic: no starting points for the chest compressions, so the player kneels where they stand");
            player.Heading = Function.Call<float>(Hash.GET_HEADING_FROM_VECTOR_2D, p.X - player.Position.X, p.Y - player.Position.Y);
        }

        /// <summary>Right up against a vehicle, where going limp would push them into it.</summary>
        private bool Touches(Vehicle v)
        {
            if (v == null || !v.Exists()) return false;
            Vector3 off = v.GetPositionOffset(_patient.Position), size = v.Model.Dimensions.Item2;
            return Math.Abs(off.X) < size.X + 1.5f && Math.Abs(off.Y) < size.Y + 1.5f;
        }

        /// <summary>Turned towards the patient, and never kneeling on top of them.</summary>
        private void FacePatient(Ped player)
        {
            Vector3 p = _patient.Position, from = player.Position - p;
            float far = (float)Math.Sqrt(from.X * from.X + from.Y * from.Y);
            if (far < 0.9f)
            {
                if (_wreck != null && _wreck.Exists()) from = p - _wreck.Position; // the open side
                else if (far < 0.1f) from = -player.ForwardVector;
                from.Z = 0f;
                from.Normalize();
                Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, player, p.X + from.X * 0.95f, p.Y + from.Y * 0.95f, player.Position.Z, false, false, false);
            }
            player.Heading = Function.Call<float>(Hash.GET_HEADING_FROM_VECTOR_2D, p.X - player.Position.X, p.Y - player.Position.Y);
        }

        private JobState AtScene(Ped player, JobContext ctx)
        {
            int now = Game.GameTime;
            int tick = now - _lastTickAt;
            _lastTickAt = now;

            _bag.Update(player, ctx.Registry);
            Vector3 to;
            if (!_kneeling && _stranded.Check(_patient, _spot, Veh, _step == Step.Board, out to))
            {
                Function.Call(Hash.CLEAR_PED_TASKS_IMMEDIATELY, _patient);
                _patient.Position = to;
                _spot = to;
                if (_step == Step.Board) { _stepAt = 0; _retried = false; }
                else Pose();
                Target = to;
                if (_step != Step.Bag) ctx.Blips.MoveStop(to, Lang.T("paramedic.blip"), BlipColor.Blue);
            }
            if (Game.Player.WantedLevel == 0) Objective.Show(_step == Step.Bag ? _objBag : _step == Step.Treat ? _objTreat : _objBoard);
            if (_step == Step.Bag)
            {
                if (SpotResolver.HorizontalDistance(player.Position, _spot) > 120f) return JobState.ToPickup;
                if (player.IsInVehicle())
                {
                    if (player.IsInVehicle(Veh) && Veh.Speed < 1f) Help.ShowThisFrame(_helpGetOut);
                    return JobState.AtPickup;
                }
                if (!SpotResolver.WithinTrigger(player.Position, RearOf(Veh), 2.4f, 3f))
                {
                    return JobState.AtPickup;
                }
                if (!Tap("paramedic.prompt.bag")) return JobState.AtPickup;
                RearDoors(true);
                _bag.Begin("prop_med_bag_01b", false);
                ctx.Blips.MoveStop(_spot, Lang.T("paramedic.blip"), BlipColor.Blue);
                _step = Step.Treat;
                return JobState.AtPickup;
            }

            if (_step == Step.Treat)
            {
                bool close = !player.IsInVehicle() && player.Position.DistanceTo(_patient.Position) <= 2.6f;
                bool held = close && Buttons.ContextHeld;
                if (!close)
                {
                    Kneel(player, false);
                    if (SpotResolver.HorizontalDistance(player.Position, _spot) > 120f) return JobState.ToPickup;
                    return JobState.AtPickup;
                }
                Help.ShowThisFrame(_promptTreat);
                Kneel(player, held);
                _treatedMs = held && tick < 250 ? _treatedMs + tick : _treatedMs;
                if (_pumping) Function.Call(Hash.SET_ENTITY_NO_COLLISION_ENTITY, _patient, player, true);
                if (_treatedMs < (_critical ? PumpMs : TreatMs)) return JobState.AtPickup;

                Kneel(player, false);
                _bag.End(player, ctx.Registry, null);
                Help.Clear();
                // Arriving in about the time a 30 mph drive takes keeps them at 100; every 6 s later costs a point.
                Condition = WorkRules.Clamp100(100 - Math.Max(0, _secondsToScene - Math.Max(60.0, ctx.Blips.RouteMiles * 120.0)) / 6.0);
                Function.Call(Hash.CLEAR_PED_TASKS, _patient);
                if (_lying)
                {
                    // A moment limp on the ground, then the game's own getting up.
                    if (!Touches(Veh) && !Touches(_wreck))
                    {
                        Function.Call(Hash.SET_PED_TO_RAGDOLL, _patient, 800, 1200, 0, false, false, false);
                        _riseAt = now + RiseMs;
                    }
                    _lying = false;
                }
                if (Function.Call<bool>(Hash.HAS_CLIP_SET_LOADED, Limp)) Function.Call(Hash.SET_PED_MOVEMENT_CLIPSET, _patient, Limp, 1.0f);
                _retried = false;
                _step = Step.Board;
                _stepAt = 0;
                return JobState.AtPickup;
            }

            if (now < _riseAt) return JobState.AtPickup;
            if (_patient.IsInVehicle(Veh)) { _health = _patient.Health; RearDoors(false); return JobState.ToDropoff; }
            if (_patient.Position.DistanceTo(Veh.Position) > (_stepAt == 0 ? 18f : 35f))
            {
                Help.ShowThisFrame(_helpCloser);
                _stepAt = 0;
                return JobState.AtPickup;
            }
            if (_stepAt == 0 || now - _stepAt >= BoardMs)
            {
                bool second = _stepAt != 0;
                if (second && _retried) return CantBoard(ctx);
                VehicleSeat? seat = FreeSeat(Veh, 1, second ? (int)_seat : -99);
                if (!seat.HasValue)
                {
                    if (second) return CantBoard(ctx);
                    Help.ShowThisFrame(_helpFull); // bodyguards took every seat; the patient waits until one is free
                    return JobState.AtPickup;
                }
                _retried = second;
                _seat = seat.Value;
                _stepAt = now;
                Board(_patient, Veh, _seat);
            }
            return JobState.AtPickup;
        }

        private void RearDoors(bool open)
        {
            for (int door = 2; door <= 3; door++)
            {
                if (open) Function.Call(Hash.SET_VEHICLE_DOOR_OPEN, Veh, door, false, false);
                else Function.Call(Hash.SET_VEHICLE_DOOR_SHUT, Veh, door, false);
            }
        }

        private JobState CantBoard(JobContext ctx)
        {
            Feed("work.cantBoard");
            _patient.IsInvincible = false;
            WalkAway(ref _patient, ctx);
            return JobState.Interrupted;
        }

        private void Kneel(Ped player, bool on)
        {
            if (on == _kneeling) return;
            _kneeling = on;
            if (on) _patient.IsInvincible = true; // from here until they sit in the ambulance nothing at the scene can kill them
            bool pump = on && _critical && _lying && Has(_pump, PumpClip) && Has(_pumped, PumpClip);
            if (on && _critical && !pump) Missing(PumpClip);
            if (pump)
            {
                _pumping = true;
                KneelBeside(player);
                Play(player, PumpDict, PumpClip);
                Play(_patient, PumpedDict, PumpClip);
            }
            else if (on)
            {
                FacePatient(player);
                Function.Call(Hash.TASK_START_SCENARIO_IN_PLACE, player, "CODE_HUMAN_MEDIC_KNEEL", 0, true);
            }
            else
            {
                Function.Call(Hash.CLEAR_PED_TASKS, player);
                if (_pumping && !Gone(_patient)) Pose();
                _pumping = false;
                _bag.PickUp(player);
            }
            if (on) _bag.PutDown(player.GetOffsetPosition(new Vector3(0.75f, 0.1f, -0.5f)));
        }

        private JobState ToHospital(Ped player, JobContext ctx, double dt)
        {
            // Timed for about 30 mph (2 minutes a mile); an on-time drive costs 15-20 points, a critical patient a quarter more.
            _lossPerSecond = WorkRules.PatientLossPerSecond(Math.Max(90.0, ctx.Blips.RouteMiles * 120.0)) * (_critical ? 1.25 : 1.0);
            Condition = WorkRules.Clamp100(Condition - _lossPerSecond * dt);
            double damage;
            bool brake;
            if (PollVehicle(Veh, out damage, out brake))
            {
                double loss = WorkRules.CrashLoss(damage, 0.25);
                Condition = WorkRules.Clamp100(Condition - loss);
                if (loss > 4) Speech.Say(_patient, NpcSpeech.Scared);
                Estimate = Payout(ctx, Condition / 100.0, true, ctx.Blips.RouteMiles).Total;
            }
            ctx.Bars.UpdateProgressAndMoney((float)Condition, Estimate);
            if (Condition <= 0) return LosePatient();
            if (player.IsInVehicle(Veh) && Game.Player.WantedLevel == 0) // the runner's own line ("Get back in", "Lose the cops") wins while out of the vehicle or wanted
            {
                Objective.Show(_objHospital);
                if (_resolved) Corona.Draw(_door, CoronaKind.Destination, 3.5f); // the drop-off bay, marked the way Rockstar marks drop-offs
            }

            float d = SpotResolver.HorizontalDistance(Veh.Position, _door);
            if (!_resolved && SpotResolver.Near(_door, d))
            {
                _resolved = true;
                _door = Roads.WaitingSpot(_door);
                ParkReach = Roads.Reach(_door, 25f, 45f);
                MoveLeg(ctx, _door, Places.Name(_hospital));
                return JobState.ToDropoff; // the place may have moved, so measure again first
            }
            if (!_resolved || d > ParkReach || Veh.Speed > 0.6f || !player.IsInVehicle(Veh)) return JobState.ToDropoff;
            EndLeg(ctx);
            Speech.Say(_patient, NpcSpeech.Thanks);
            return JobState.Done;
        }

        public override int ComputePartialPay(JobContext ctx)
        {
            if (_lost || _startDist <= 1f || VehLost || _patient == null) return 0;
            double gone = _startDist - Veh.Position.DistanceTo(_door);
            return PayRules.ComputePartial(Payout(ctx, 0, false, ctx.Blips.RouteMiles).Fare, gone, _startDist);
        }

        public override void Cleanup(JobContext ctx)
        {
            _pedReq.Cancel();
            Function.Call(Hash.REMOVE_CLIP_SET, Limp);
            if (_kneeling) Kneel(Game.Player.Character, false);
            if (_lying && !Gone(_patient)) Function.Call(Hash.CLEAR_PED_TASKS, _patient);
            _lie.Cancel();
            _pump.Cancel();
            _pumped.Cancel();
            _carReq.Cancel();
            if (_wreck != null) ctx.Registry.Release(_wreck);
            _wreck = null;
            _bag.End(Game.Player.Character, ctx.Registry, null);
            if (_patient != null && _patient.Exists() && !_patient.IsDead && _patient.IsInVehicle())
                Function.Call(Hash.TASK_LEAVE_VEHICLE, _patient, Veh, 0);
            if (_patient != null && _patient.Exists()) _patient.IsInvincible = false;
            if (_patient != null) ctx.Registry.Release(_patient);
            _patient = null;
        }
    }
}
