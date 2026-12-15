// Jobs & Gigs: starting a job from its vehicle (ALL_JOBS_v1.0.md "Vehicle starts"). Getting in an ambulance, tow truck, bus...
// shows a short hold prompt; ignoring it does nothing. Also keeps one parked work vehicle at a nearby recorded base.
using System;
using GTA;
using GTA.Math;
using GTA.Native;
using JobsAndGigs.Core;
using JobsAndGigs.Data;
using JobsAndGigs.Jobs;
using JobsAndGigs.Rules;
using JobsAndGigs.UI;

namespace JobsAndGigs.World
{
    public sealed class VehicleStart
    {
        private const int HoldMs = 500;
        private const float BaseRange = OpenGround.ParkReach + 20f, ParkNear = 90f, ParkFar = 220f;

        private readonly StartPromptRules _rules = new StartPromptRules();
        private readonly ModelRequest _parkReq = new ModelRequest();
        private JobInfo _info;
        private int _vehicle, _checkAt, _heldMs, _lastTick;

        private Vehicle _parked;
        private Stop _parkedAt, _parkWanted;
        private int _parkCheckAt, _parkTries;

        /// <summary>The job whose vehicle the player is driving, or null.</summary>
        public static JobInfo DrivenJob(StopDb stops, out Vehicle vehicle)
        {
            vehicle = null;
            Ped ped = Game.Player.Character;
            if (ped == null || !ped.Exists() || !ped.IsInVehicle()) return null;
            Vehicle v = ped.CurrentVehicle;
            if (v == null || !v.Exists() || v.IsDead || v.Driver != ped) return null;
            bool atBaseOnly;
            JobInfo info = JobTable.ForModel(v.Model.Hash, out atBaseOnly);
            if (info == null) return null;
            if (atBaseOnly)
            {
                Stop home = JobTable.NearestBase(stops, info, v.Position.X, v.Position.Y);
                if (home == null || home.Distance2D(v.Position.X, v.Position.Y) > BaseRange) return null;
            }
            vehicle = v;
            return info;
        }

        public void UpdatePrompt(JobContext ctx, bool promptsOn, DutyJob duty, bool busy, Action<DutyJob> start)
        {
            int now = Game.GameTime;
            int step = now - _lastTick;
            _lastTick = now;
            if (now - _checkAt >= 500)
            {
                _checkAt = now;
                Vehicle v;
                _info = promptsOn ? DrivenJob(ctx.Stops, out v) : NoVehicle(out v);
                if (_info != null && (_info.Job == duty || !ctx.Config.IsEnabled(_info.Job))) _info = null;
                if (_info == JobTable.Trucking && Function.Call<bool>(Hash.IS_VEHICLE_ATTACHED_TO_TRAILER, v)) _info = null;
                _vehicle = _info != null ? v.Handle : 0;
            }

            if (!_rules.Update(_vehicle, busy || Game.Player.WantedLevel > 0, now) || _info == null) { _heldMs = 0; return; }

            if (_info.Job == DutyJob.CashTransit && ctx.Save != null && WorkRules.IsBanned(ctx.Save.CashBanUntil, GTA.World.CurrentDate))
            {
                Help.ShowThisFrame(Lang.C("cash.banned", "days", WorkRules.BanDaysLeft(ctx.Save.CashBanUntil, GTA.World.CurrentDate)));
                return;
            }

            Help.ShowThisFrame(Lang.C("work.prompt.start", "job", Lang.T("job." + _info.Key + ".name")));
            Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 74, true); // headlights and horn share the button
            Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 86, true);
            bool down = Buttons.ContextHeld;
            _heldMs = down && step < 250 ? _heldMs + step : 0;
            if (_heldMs < HoldMs) return;
            _heldMs = 0;
            _rules.Stop();
            Help.Clear();
            Sounds.Play(SoundCue.OfferPhoneAccept);
            start(_info.Job);
        }

        private static JobInfo NoVehicle(out Vehicle v) { v = null; return null; }

        /// <summary>Once a second: one parked vehicle at the nearest base within 90 m, removed again when the player leaves it there.</summary>
        public void UpdateParked(JobContext ctx, bool busy)
        {
            int now = Game.GameTime;
            if (_parkWanted != null) { FinishParking(ctx); return; }
            if (now - _parkCheckAt < 1000) return;
            _parkCheckAt = now;
            Ped ped = Game.Player.Character;
            if (ped == null || !ped.Exists()) return;
            Vector3 p = ped.Position;

            if (_parkedAt != null)
            {
                bool far = _parkedAt.Distance2D(p.X, p.Y) > ParkFar;
                if (_parked != null && (!_parked.Exists() || busy || ped.IsInVehicle(_parked)))
                {
                    ctx.Registry.Release(_parked); // theirs now; the game looks after it
                    _parked = null;
                }
                else if (_parked != null && far) { ctx.Registry.Despawn(_parked); _parked = null; }
                if (far) _parkedAt = null; // the next visit finds a new one
                return;
            }
            if (busy || Game.Player.WantedLevel > 0 || !ctx.Registry.CanSpawnVehicle || ctx.Stops == null) return;

            var bases = ctx.Stops.OfType(StopType.Base);
            for (int i = 0; i < bases.Count; i++)
            {
                float d = bases[i].Distance2D(p.X, p.Y);
                JobInfo info = d < ParkNear && d > 12f ? InfoFor(bases[i]) : null;
                if (info == null || !ctx.Config.IsEnabled(info.Job) || !_parkReq.Begin(info.ParkedModel)) continue;
                _parkWanted = bases[i];
                _parkTries = 0;
                return;
            }
        }

        public static JobInfo InfoFor(Stop b)
        {
            for (int i = 0; i < JobTable.Work.Length; i++) if (b.HasFlag(JobTable.Work[i].Key)) return JobTable.Work[i];
            return null;
        }

        private void FinishParking(JobContext ctx)
        {
            LoadStatus st = _parkReq.Poll();
            if (st == LoadStatus.Loading) return;
            if (_parkTries > 0 && Game.GameTime - _parkCheckAt < 1000) return;
            _parkCheckAt = Game.GameTime;
            Stop at = _parkWanted;
            _parkWanted = null;
            _parkedAt = at; // even when it failed, so it isn't retried every second
            if (st != LoadStatus.Ready || !ctx.Registry.CanSpawnVehicle) { _parkReq.Cancel(); return; }
            Vector3 pos;
            float heading;
            if (!OpenGround.ParkSpot(at, InfoFor(at), ctx.Rng, out pos, out heading))
            {
                if (++_parkTries < 10) { _parkWanted = at; return; } // traffic passing through can block it for a moment
                Log.Write("Base " + at.Id + ": no room to park");
                _parkReq.Cancel();
                return;
            }
            _parked = GTA.World.CreateVehicle(_parkReq.Model, pos, heading);
            _parkReq.ReleaseModel();
            if (_parked == null || !_parked.Exists()) { _parked = null; return; }
            _parked.PlaceOnGround();
            ctx.Registry.TrackVehicle(_parked, Markers.MakePlate(20, Markers.RoleWork));
            // It's there for the player to take, so it counts as theirs: no hotwiring and not reported stolen.
            Function.Call(Hash.SET_VEHICLE_HAS_BEEN_OWNED_BY_PLAYER, _parked, true);
            Function.Call(Hash.SET_VEHICLE_IS_STOLEN, _parked, false);
            Function.Call(Hash.SET_VEHICLE_NEEDS_TO_BE_HOTWIRED, _parked, false);
            Log.Write("Base " + at.Id + ": parked " + SpotResolver.HorizontalDistance(pos, new Vector3(at.X, at.Y, at.Z)).ToString("0") + " m from the recorded spot");
        }

        /// <summary>The world was cleared: forget the prompt and the parked vehicle (the Registry already deleted it).</summary>
        public void Reset()
        {
            _parkReq.Cancel();
            _parked = null;
            _parkedAt = _parkWanted = null;
            _info = null;
            _vehicle = 0;
        }
    }
}
