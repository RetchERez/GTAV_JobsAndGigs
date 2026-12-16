// Jobs & Gigs: Cash Transit. Collects cases from businesses and takes them to a bank. Two things can go wrong:
// robbers may come for the truck, or the player may keep the money. Taking it costs stars (3 for one case up to 5 for a
// full load), it only pays if the police are lost, and the company won't hire that character for 7 in-game days.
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
    public sealed class CashJob : RouteJob
    {
        private const string CaseModel = "prop_security_case_01";
        private const int RobberyMaxMs = 180000;
        private const int BeatRobberyBonus = 250;

        /// <summary>The Final Test doesn't drive, so it can't wait for the robbers to catch up. Only ever set by the dev tools.</summary>
#if DEVTOOLS
        internal static bool DevRobNow;
#else
        private const bool DevRobNow = false;
#endif

        private enum Robbery { None, Due, Loading, Active, Over }

        private readonly ModelRequest _carReq = new ModelRequest(), _pedReq = new ModelRequest();
        private readonly List<Ped> _robbers = new List<Ped>();
        private Vehicle _robberCar;
        private readonly Blip[] _robberBlips = new Blip[3];
        private Robbery _robbery;
        private bool _beatThem;
        private int _robberyAt, _farMs, _checkAt;
        private double _legSeconds;

        private bool _stolen, _sawWanted, _holdClock, _bankTimedOut;
        private const int DontInfluenceWantedLevel = 42; // ped config flag: the police don't mind what happens to them, as with Vigilante suspects
        private int _stolenAt;
        // Built once per run, so nothing is formatted every frame.
        private readonly string _objRobbers, _objBank, _objCollect, _objLose;
        private string _stealPrompt;
        private int _stealFor = -1;

        public static WorkJob Create(Vehicle veh, JobContext ctx)
        {
            List<Stop> r = Plan(ctx, veh, new[] { StopType.Business }, 3, 3000f, 300f, 2500f, (i, s) => StopFit.Cash(s));
            if (r.Count < 2) return null;
            int pays = r.Count;
            Stop bank = JobTable.NearestOf(ctx.Stops, JobTable.Banks, r[pays - 1].X, r[pays - 1].Y, true);
            if (bank == null) return null;
            r.Add(bank);
            return new CashJob(veh, ctx, r, pays);
        }

        private CashJob(Vehicle veh, JobContext ctx, List<Stop> r, int pays)
            : base(DutyJob.CashTransit, veh, ctx, r, pays, CaseModel, false, 0.10)
        {
            _objRobbers = Lang.C("cash.obj.robbers");
            _objBank = Lang.C("cash.obj.bank");
            _objCollect = Lang.C("cash.obj.collect");
            _objLose = Lang.C("cash.obj.lose");
        }

        protected override Kinds KindOf(int i) { return i < Pays ? Kinds.DoorToVan : Kinds.VanToDoor; }
        /// <summary>Not while robbers are on the truck: the player may fight beside it or chase them in another car.</summary>
        public override bool RequiresVehicle { get { return !_stolen && _robbery != Robbery.Active; } }
        public override bool OnTheClock { get { return !_stolen; } }
        public override string FailKey { get { return Condition <= 0 ? "cash.lost" : base.FailKey; } }
        public override int FailureStars { get { return _stolen ? 1 : 0; } }
        public override string StatusLine
        {
            get { return _stolen ? Lang.C("cash.stolen.help", "cash", Money(WorkRules.StolenCash(Done))) : base.StatusLine; }
        }

        protected override void OnLegStarted(JobContext ctx)
        {
            _legSeconds = 0;
            if (_robbery == Robbery.Due) _robbery = Robbery.None;
            if (_robbery == Robbery.None && WorkRules.RobberyHappens(Done, false, ctx.Rng.Next(100), ctx.Config.RobberyChance))
                _robbery = Robbery.Due;
        }

        public override int OnEnterState(JobState state, JobContext ctx)
        {
            if (_stolen) return 1200000;
            if (_holdClock)
            {
                // The same stop again after a robbery held the clock: a fresh timer, without starting the stop over.
                _holdClock = false;
                return state == JobState.AtDropoff ? 180000 : 0;
            }
            return base.OnEnterState(state, ctx);
        }

        public override JobState OnTimeout(JobState state, JobContext ctx)
        {
            if (_stolen) return Game.Player.WantedLevel > 0 ? JobState.AtDropoff : JobState.Done; // no money until the police are lost
            // Robbers on the truck stop the clock: nobody can finish a stop in a gunfight.
            if (_robbery == Robbery.Active && (state == JobState.ToDropoff || state == JobState.AtDropoff))
            {
                _holdClock = true;
                return state;
            }
            // A bank that can't be reached ends the run, paying for the cases collected.
            if (Index >= Pays && (state == JobState.ToDropoff || state == JobState.AtDropoff))
            {
                _bankTimedOut = true;
                Feed("cash.bankLate");
                return JobState.Interrupted;
            }
            return base.OnTimeout(state, ctx);
        }

        public override JobState OnTickState(JobState state, JobContext ctx, double dt)
        {
            if (_stolen) return TickGetaway(ctx);
            TickRobbery(ctx, dt, state);
            if (Condition <= 0)
            {
                return JobState.Failed; // FailKey gives the reason: the cash was lost
            }
            JobState next = base.OnTickState(state, ctx, dt);
            Guide(next);
            return next;
        }

        /// <summary>The objective for where the run is, and the drop-off corona at the bank, drawn every tick like Rockstar's drop-offs.</summary>
        private void Guide(JobState state)
        {
            if (state != JobState.ToDropoff && state != JobState.AtDropoff) return;
            if (_robbery == Robbery.Active) { Objective.Show(_objRobbers); return; }
            bool bank = Index >= Pays;
            Objective.Show(bank ? _objBank : _objCollect);
            if (!bank || !Target.HasValue) return;
            if (state == JobState.ToDropoff) Corona.Draw(Target.Value, CoronaKind.Destination, 3f);
            else if (Hands.Active && !Game.Player.Character.IsInVehicle()) Corona.Draw(Target.Value, CoronaKind.Destination, 1.2f); // the case goes in at the door
        }

        protected override JobState Drive(Ped ped, JobContext ctx, double dt)
        {
            if (ctx.Config.CashTheft && Done > 0 && !ped.IsInVehicle()
                && SpotResolver.WithinTrigger(ped.Position, RearOf(Veh), 2.2f, 3f)
                && Target.HasValue && SpotResolver.HorizontalDistance(ped.Position, Target.Value) > 40f
                && Hold(StealPrompt(), 1500))
            {
                Steal(ctx);
                return JobState.AtDropoff;
            }
            return base.Drive(ped, ctx, dt);
        }

        /// <summary>The steal prompt, formatted again only when the number of cases changes.</summary>
        private string StealPrompt()
        {
            if (_stealFor != Done || _stealPrompt == null)
            {
                _stealFor = Done;
                _stealPrompt = Lang.C("cash.prompt.steal", "cash", Money(WorkRules.StolenCash(Done)), "stars", WorkRules.StarsForTheft(Done));
            }
            return _stealPrompt;
        }

        private void Steal(JobContext ctx)
        {
            _stolen = true;
            _stolenAt = Game.GameTime;
            EndRobbery(ctx);
            Target = null;
            ctx.Blips.Clear();
            ctx.Bars.Hide();
            Function.Call(Hash.SET_VEHICLE_DOOR_OPEN, Veh, 2, false, false);
            Function.Call(Hash.SET_VEHICLE_DOOR_OPEN, Veh, 3, false, false);
            Hands.Begin(CaseModel, false);
            int stars = Math.Max(Game.Player.WantedLevel, WorkRules.StarsForTheft(Done));
            Function.Call(Hash.SET_PLAYER_WANTED_LEVEL, Game.Player, stars, false);
            Function.Call(Hash.SET_PLAYER_WANTED_LEVEL_NOW, Game.Player, false);
            if (ctx.Save != null) ctx.Save.CashBanUntil = WorkRules.BanUntil(GTA.World.CurrentDate);
            Help.Show(Lang.C("cash.stolen.help", "cash", Money(WorkRules.StolenCash(Done))), 8000, true);
            Feed("cash.fired", "days", WorkRules.BanDays);
            Log.Write("Cash Transit: player took " + Done + " cases, " + stars + " stars, no work for " + WorkRules.BanDays + " days");
        }

        /// <summary>The money is theirs once the police give up. Death or arrest ends the job with nothing (recovery table).</summary>
        private JobState TickGetaway(JobContext ctx)
        {
            Hands.Update(Game.Player.Character, ctx.Registry);
            int ms = Game.GameTime - _stolenAt;
            if (Game.Player.WantedLevel > 0) { _sawWanted = true; Objective.Show(_objLose); return JobState.AtDropoff; }
            return (_sawWanted && ms > 3000) || ms > 15000 ? JobState.Done : JobState.AtDropoff;
        }

        private void TickRobbery(JobContext ctx, double dt, JobState state)
        {
            if (_robbery == Robbery.Due && state == JobState.ToDropoff)
            {
                if (Veh.Exists() && Game.Player.Character.IsInVehicle(Veh) && Veh.Speed > 8f) _legSeconds += dt;
                if (_legSeconds < 12 && !DevRobNow) return;
                _robbery = _carReq.Begin("emperor") && _pedReq.Begin("s_m_y_robber_01") ? Robbery.Loading : Robbery.Over;
            }
            else if (_robbery == Robbery.Loading)
            {
                LoadStatus car = _carReq.Poll(), ped = _pedReq.Poll();
                if (car == LoadStatus.Loading || ped == LoadStatus.Loading) return;
                if (car == LoadStatus.Ready && ped == LoadStatus.Ready && SpawnRobbers(ctx)) _robbery = Robbery.Active;
                else EndRobbery(ctx);
            }
            else if (_robbery == Robbery.Active)
            {
                int now = Game.GameTime;
                int step = now - _checkAt;
                if (step < 500) return;
                _checkAt = now;
                int alive = 0;
                float nearest = float.MaxValue;
                Vector3 me = Game.Player.Character.Position;
                for (int i = 0; i < _robbers.Count; i++)
                {
                    if (Gone(_robbers[i]) || _robbers[i].IsDead) { Unmark(i); continue; }
                    alive++;
                    nearest = Math.Min(nearest, _robbers[i].Position.DistanceTo(me));
                }
                _farMs = nearest > 300f ? _farMs + Math.Min(step, 1000) : 0;
                // Robbers still fighting close by keep at it a while longer, so they don't turn and leave mid-fight.
                int ran = now - _robberyAt;
                if (alive > 0 && _farMs < 10000 && (ran < RobberyMaxMs || nearest < 100f && ran < RobberyMaxMs * 2)) return;
                _beatThem = alive == 0;
                Feed(_beatThem ? "cash.robbery.beaten" : "cash.robbery.escaped");
                EndRobbery(ctx);
            }
        }

        private bool SpawnRobbers(JobContext ctx)
        {
            Vector3 pos;
            float heading;
            if (VehLost || !ctx.Registry.CanSpawnVehicle) return false;
            if (!Roads.Lane(Veh.GetOffsetPosition(new Vector3(0f, -95f, 0f)), out pos, out heading) || pos.DistanceTo(Veh.Position) < 50f) return false;
            if (CargoRules.HeadingDiffDeg(heading, Veh.Heading) > 90f) heading += 180f;
            _robberCar = GTA.World.CreateVehicle(_carReq.Model, pos, heading);
            if (_robberCar == null || !_robberCar.Exists()) return false;
            ctx.Registry.TrackVehicle(_robberCar, Markers.MakePlate(66, Markers.RoleWork));
            Function.Call(Hash.SET_VEHICLE_ENGINE_ON, _robberCar, true, true, false);

            Ped player = Game.Player.Character;
            int mine = player.RelationshipGroup.Hash, hostile = ctx.Registry.HostileGroup.Hash;
            Feelings(5, hostile, mine);
            Feelings(5, hostile, Game.GenerateHash(FriendsGroup));
            for (int i = 0; i < 3 && ctx.Registry.CanSpawnPed; i++)
            {
                Ped p = GTA.World.CreatePed(_pedReq.Model, pos + new Vector3(0f, 0f, 1f), heading);
                if (p == null || !p.Exists()) continue;
                ctx.Registry.Track(p, ctx.Registry.HostileGroup);
                p.SetIntoVehicle(_robberCar, (VehicleSeat)(i - 1));
                Function.Call(Hash.SET_PED_CONFIG_FLAG, p, DontInfluenceWantedLevel, true); // defending the truck brings no police
                Function.Call(Hash.GIVE_WEAPON_TO_PED, p, Game.GenerateHash("WEAPON_PISTOL"), 90, false, true);
                p.Accuracy = 15;
                for (int attr = 1; attr <= 3; attr++) Function.Call(Hash.SET_PED_COMBAT_ATTRIBUTES, p, attr, true);
                Function.Call(Hash.TASK_COMBAT_PED, p, player, 0, 16);
                _robbers.Add(p);
            }
            _carReq.Cancel();
            _pedReq.Cancel();
            if (_robbers.Count == 0) return false;
            _robberyAt = _checkAt = Game.GameTime;
            // Each robber is a small red enemy blip, in the car or out of it.
            for (int i = 0; i < _robbers.Count && i < _robberBlips.Length; i++)
            {
                Blip b = _robbers[i].AddBlip();
                if (b == null || !b.Exists()) continue;
                b.Color = BlipColor.Red;
                b.Scale = 0.7f;
                b.Name = Lang.T("cash.blip.robbers");
                _robberBlips[i] = b;
            }
            Help.Show(Lang.C("cash.robbery.start"), 6000, true);
            Log.Write("Cash Transit: robbery started with " + _robbers.Count + " robbers");
            return true;
        }

        private void EndRobbery(JobContext ctx)
        {
            if (_robbers.Count > 0)
            {
                int mine = Game.Player.Character.RelationshipGroup.Hash, hostile = ctx.Registry.HostileGroup.Hash;
                Feelings(3, hostile, mine);
                Feelings(3, hostile, Game.GenerateHash(FriendsGroup));
            }
            _robbery = Robbery.Over;
            _carReq.Cancel();
            _pedReq.Cancel();
            for (int i = 0; i < _robberBlips.Length; i++) Unmark(i);
            for (int i = 0; i < _robbers.Count; i++)
            {
                Ped p = _robbers[i];
                if (p == null || !p.Exists()) continue;
                p.AlwaysKeepTask = true;
                if (!p.IsDead) Function.Call(Hash.TASK_SMART_FLEE_PED, p, Game.Player.Character, 500f, -1, false, false);
                ctx.Registry.Release(p);
            }
            _robbers.Clear();
            if (_robberCar != null) ctx.Registry.Release(_robberCar);
            _robberCar = null;
        }

        private void Unmark(int i)
        {
            if (i >= _robberBlips.Length) return;
            if (_robberBlips[i] != null && _robberBlips[i].Exists()) _robberBlips[i].Delete();
            _robberBlips[i] = null;
        }

        public override JobResult BuildCompletionResult(JobContext ctx)
        {
            if (_stolen)
            {
                int cash = Math.Min(PayRules.MaxSingleRunPay, WorkRules.StolenCash(Done)); // same figure the prompt showed
                return new JobResult { Fare = cash, Total = cash, Stars = 1, NotCompleted = true, Summary = Lang.C("cash.stolen.done", "cash", Money(cash)) };
            }
            double q = Condition / 100.0;
            int total = (int)(Payout(ctx, 0, false).Total * (0.3 + 0.7 * q) * Done / Pays) + (_beatThem ? BeatRobberyBonus : 0);
            total = Math.Min(total, PayRules.MaxSingleRunPay);
            return new JobResult
            {
                Fare = total, Total = total, Miles = Miles, Stars = RatingRules.QualityToStars(q * Done / Pays),
                BonusLabel = _beatThem ? Lang.T("cash.bonus.robbery") : ""
            };
        }

        /// <summary>Nothing for an abandoned run; the collected cases when the bank couldn't be reached in time.</summary>
        public override int ComputePartialPay(JobContext ctx)
        {
            if (!_bankTimedOut || _stolen || Done <= 0) return 0;
            double q = Condition / 100.0;
            return Math.Min(PayRules.MaxSingleRunPay, (int)(Payout(ctx, 0, false).Total * (0.3 + 0.7 * q) * Done / Pays));
        }

        public override void Cleanup(JobContext ctx)
        {
            EndRobbery(ctx);
            base.Cleanup(ctx);
        }
    }
}
