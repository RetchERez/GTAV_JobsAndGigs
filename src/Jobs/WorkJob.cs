// Jobs & Gigs: what every vehicle job shares (ALL_JOBS_v1.0.md): the work vehicle, legs and distance, crash checks, prompts and pay.
using System;
using System.Globalization;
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
    public abstract class WorkJob : IJob, IOwnTimeouts, IJobDetails
    {
        protected readonly JobInfo Info;
        protected readonly Config.WorkSettings Pay;
        protected Vehicle Veh;
        protected Vector3? Target;
        protected double Miles;         // finished legs only
        protected double Condition = 100;
        protected int Done;             // stops finished
        protected bool HurtSomeone;
        protected int Estimate;
        protected double Worth = 1.0;   // harder calls pay more than the usual base

        private bool _legOpen;
        private float _lastHealth = -1f, _lastSpeed;
        private int _pollAt, _heldMs, _lastHoldAt;

        public DutyJob Kind { get { return Info.Job; } }
        public string BrandName { get { return Lang.T("job." + Info.Key + ".name"); } }
        public string FeedIcon { get { return "CHAR_DEFAULT"; } }
        public virtual bool RequiresVehicle { get { return true; } }
        public Vehicle JobVehicle { get { return Veh; } }
        public Vector3? ActiveTarget { get { return Target; } }
        public string OfferSummary { get; protected set; }
        public virtual int FailureStars { get { return HurtSomeone ? 1 : 0; } }
        public virtual string FailKey { get { return HurtSomeone ? "job.fail.hurt" : null; } }
        public virtual bool OnTheClock { get { return true; } }
        public virtual string StatusLine
        {
            get
            {
                return Lang.C("work.status", "job", BrandName, "cond", (int)Math.Round(Condition), "pay", Money(Estimate));
            }
        }

        protected WorkJob(DutyJob job, Vehicle veh, JobContext ctx)
        {
            Info = JobTable.Find(job);
            Pay = ctx.Config.Work(job);
            Veh = veh;
        }

        public abstract int OnEnterState(JobState state, JobContext ctx);
        public abstract JobState OnTickState(JobState state, JobContext ctx, double dt);
        public virtual JobState OnTimeout(JobState state, JobContext ctx) { return JobState.Idle; }
        public virtual void OnWantedLevel(JobContext ctx, int wantedLevel) { }
        public abstract int ComputePartialPay(JobContext ctx);
        public abstract void Cleanup(JobContext ctx);

        public virtual JobResult BuildCompletionResult(JobContext ctx)
        {
            double q = Condition / 100.0;
            PayRules.Payout p = Payout(ctx, q, true);
            return new JobResult { Fare = p.Fare, Tip = p.Tip, Total = p.Total, Stars = RatingRules.QualityToStars(q), Miles = Miles };
        }

        // ---- pay and distance

        protected PayRules.Payout Payout(JobContext ctx, double quality, bool bonuses, double extraMiles = 0)
        {
            int streak = bonuses ? ctx.StreakWithThisJob : 0;
            return PayRules.Compute((int)((Pay.Base + Pay.PerStop * Done) * Worth), Pay.PerMile, Miles + extraMiles, ctx.Config.PayScale, Pay.MaxTip, quality,
                bonuses && RatingRules.HasHighRatingBonus(ctx.RatingFor(Kind)), streak,
                bonuses && (JobContext.IsRainingNow() || JobContext.IsNightRushNow()));
        }

        /// <summary>Pay for the part of a route that was finished: no tip, and the base in proportion. legShare = how much of the open leg was driven, 0-1.</summary>
        protected int RoutePartial(JobContext ctx, int totalStops, double legShare = 0)
        {
            if (totalStops <= 0 || Done <= 0 && legShare <= 0) return 0;
            return PayRules.Compute((int)((Pay.Base * (Done + legShare) / totalStops + Pay.PerStop * Done) * Worth), Pay.PerMile, Miles + ctx.Blips.RouteMiles * legShare, ctx.Config.PayScale, 0, 0, false).Total;
        }

        protected void StartLeg(JobContext ctx, Vector3 pos, string name)
        {
            Target = pos;
            ctx.Blips.SetStop(pos, name, BlipColor.Yellow);
            _legOpen = true;
        }

        protected void MoveLeg(JobContext ctx, Vector3 pos, string name)
        {
            Target = pos;
            ctx.Blips.MoveStop(pos, name, BlipColor.Yellow);
        }

        protected void EndLeg(JobContext ctx)
        {
            if (_legOpen) Miles += ctx.Blips.RouteMiles;
            _legOpen = false;
        }

        protected static double DriveSeconds(double miles) { return Math.Max(60.0, miles * 80.0); }

        // ---- vehicle checks

        /// <summary>Goes up when a job moves on without changing state, so the Full Test can tell waiting from being stuck.</summary>
        public virtual int Progress { get { return 0; } }

        protected bool VehLost { get { return Veh == null || !Veh.Exists() || Veh.IsDead; } }

        /// <summary>Four times a second: how much body health the vehicle lost, and whether the player braked hard.</summary>
        protected bool PollVehicle(Vehicle v, out double damage, out bool hardBrake)
        {
            damage = 0;
            hardBrake = false;
            int now = Game.GameTime;
            int ms = now - _pollAt;
            if (ms < 250 || v == null || !v.Exists()) return false;
            _pollAt = now;
            float hp = v.BodyHealth, speed = v.Speed;
            if (_lastHealth >= 0f && ms < 1000)
            {
                damage = Math.Max(0, _lastHealth - hp);
                hardBrake = (_lastSpeed - speed) / (ms / 1000f) > 11f;
            }
            _lastHealth = hp;
            _lastSpeed = speed;
            return true;
        }

        protected static Vector3 RearOf(Vehicle v)
        {
            Vector3 rear = v.Model.Dimensions.Item1;
            return v.GetOffsetPosition(new Vector3(0f, rear.Y - 0.7f, 0f));
        }

        // ---- prompts

        protected static bool Tap(string key)
        {
            Help.ShowThisFrame(Lang.C(key));
            if (!Buttons.ContextTapped) return false;
            Help.Clear();
            return true;
        }

        /// <summary>How near the vehicle has to stop to the current place. Set again for every place, because some sit well back from the road.</summary>
        protected float ParkReach = 24f;

        private bool _needRelease;

        /// <summary>Help text plus a held button. The horn and headlights share that button, so they are off while it shows.</summary>
        protected bool Hold(string text, int ms)
        {
            Help.ShowThisFrame(text);
            Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 74, true);
            Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 86, true);
            int now = Game.GameTime;
            int step = now - _lastHoldAt;
            _lastHoldAt = now;
            bool down = Buttons.ContextHeld;
            if (_needRelease) { if (down && step < 250) return false; _needRelease = false; } // one long hold never does two steps
            _heldMs = down && step < 250 ? _heldMs + step : 0;
            if (_heldMs < ms) return false;
            _heldMs = 0;
            _needRelease = true;
            Help.Clear();
            return true;
        }

        protected void Feed(string key, params object[] args)
        {
            Notifier.Post(FeedIcon, BrandName, Lang.C("duty.subject.status"), Lang.C(key, args));
        }

        // ---- people

        protected static Ped CreatePed(ModelRequest req, Vector3 pos, float heading, JobContext ctx, RelationshipGroup group)
        {
            Ped p = ctx.Registry.CanSpawnPed ? GTA.World.CreatePed(req.Model, pos, heading) : null;
            req.ReleaseModel();
            if (p == null || !p.Exists()) return null;
            ctx.Registry.Track(p, group);
            p.AlwaysKeepTask = true;
            Function.Call(Hash.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS, p, true);
            return p;
        }

        /// <summary>True when the player or the work vehicle hurt this ped, so traffic accidents aren't blamed on the player.</summary>
        protected bool HurtByPlayer(Ped p)
        {
            return Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, p, Game.Player.Character, true)
                || Veh != null && Veh.Exists() && Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, p, Veh, true);
        }

        protected static bool Gone(Ped p) { return p == null || !p.Exists() || p.IsDead; }

        protected static void WalkAway(ref Ped p, JobContext ctx)
        {
            if (p != null && p.Exists())
            {
                if (!p.IsDead) Function.Call(Hash.TASK_WANDER_STANDARD, p, 10.0f, 10);
                ctx.Registry.Release(p);
            }
            p = null;
        }

        /// <summary>First free passenger seat counting up from a seat index, then the lower ones. Null when full.</summary>
        protected static VehicleSeat? FreeSeat(Vehicle v, int from, int skip = -99)
        {
            int max = Function.Call<int>(Hash.GET_VEHICLE_MAX_NUMBER_OF_PASSENGERS, v);
            for (int n = 0; n < max; n++)
            {
                int i = (from + n) % max;
                if (i != skip && Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, v, i, true)) return (VehicleSeat)i;
            }
            return null;
        }

        /// <summary>No task timeout, because the game would then teleport them in. Each job gives up after its own time.</summary>
        protected static void Board(Ped p, Vehicle v, VehicleSeat seat, float pace = 1.0f)
        {
            p.Task.EnterVehicle(v, seat, -1, pace, EnterVehicleFlags.ResumeIfInterupted | EnterVehicleFlags.BlockSeatShuffling);
        }

        protected const string FriendsGroup = "FR_GUARDS"; // the player's bodyguards and crew in Fronts & Rivals

        protected static void Feelings(int level, int a, int b)
        {
            if (!Function.Call<bool>(Hash.DOES_RELATIONSHIP_GROUP_EXIST, a) || !Function.Call<bool>(Hash.DOES_RELATIONSHIP_GROUP_EXIST, b)) return;
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, level, a, b);
            Function.Call(Hash.SET_RELATIONSHIP_BETWEEN_GROUPS, level, b, a);
        }

        protected static string Money(int n) { return n.ToString("N0", CultureInfo.InvariantCulture); }
        protected static Vector3 Pos(Stop s) { return new Vector3(s.X, s.Y, s.Z); }
        protected static string Area(Stop s) { return Places.Area(s); }
    }
}
