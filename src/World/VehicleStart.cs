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
        private const float BaseRange = OpenGround.ParkReach + 20f, ParkNear = 150f, ParkFar = 260f;

        private readonly StartPromptRules _rules = new StartPromptRules();
        private readonly ModelRequest _parkReq = new ModelRequest();
        private JobInfo _info;
        private int _vehicle, _checkAt, _heldMs, _lastTick;

        private Vehicle _parked;
        private Blip _parkedBlip;
        private Stop _parkedAt, _parkWanted;
        private int _parkCheckAt, _roomTries, _viewTries, _parkRetryAt;
        private bool _haveSpot;
        private Vector3 _spot;
        private float _spotHeading;

        /// <summary>The vehicle waiting at a base, or null.</summary>
        public Vehicle Parked { get { return _parked != null && _parked.Exists() ? _parked : null; } }

        /// <summary>The base that vehicle belongs to.</summary>
        public Stop ParkedBase { get { return Parked != null ? _parkedAt : null; } }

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

            Vehicle cur = _vehicle != 0 ? Game.Player.Character.CurrentVehicle : null;
            float speed = cur != null && cur.Exists() ? cur.Speed : 0f;
            if (!_rules.Update(_vehicle, busy || Game.Player.WantedLevel > 0, now, speed) || _info == null) { _heldMs = 0; return; }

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

        /// <summary>Parking failed: try again in 15 s rather than only after the player has left and come back.</summary>
        private void RetryLater()
        {
            _parkedAt = null;
            _haveSpot = false;
            _parkRetryAt = Game.GameTime + 15000;
        }

        /// <summary>Once a second: one parked vehicle at the nearest base within 150 m, removed again when the player leaves it there.
        /// While off duty it has a short-range blip, so it can be found when it's round a corner.</summary>
        public void UpdateParked(JobContext ctx, bool busy, bool offDuty = true)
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
                    DropBlip();
                    ctx.Registry.Release(_parked); // theirs now; the game looks after it
                    _parked = null;
                }
                else if (_parked != null && far) { DropBlip(); ctx.Registry.Despawn(_parked); _parked = null; }
                else if (_parked != null) ShowBlip(offDuty);
                if (far) _parkedAt = null; // the next visit finds a new one
                return;
            }
            if (busy || Game.Player.WantedLevel > 0 || !ctx.Registry.CanSpawnVehicle || ctx.Stops == null || now < _parkRetryAt) return;

            var bases = ctx.Stops.OfType(StopType.Base);
            for (int i = 0; i < bases.Count; i++)
            {
                float d = bases[i].Distance2D(p.X, p.Y);
                JobInfo info = d < ParkNear && d > 12f ? InfoFor(bases[i]) : null;
                if (info == null || !ctx.Config.IsEnabled(info.Job) || !_parkReq.Begin(info.ParkedModel)) continue;
                _parkWanted = bases[i];
                _roomTries = _viewTries = 0;
                _haveSpot = false;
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
            if ((_roomTries > 0 || _viewTries > 0) && Game.GameTime - _parkCheckAt < 1000) return;
            _parkCheckAt = Game.GameTime;
            Stop at = _parkWanted;
            _parkWanted = null;
            _parkedAt = at;
            if (st != LoadStatus.Ready || !ctx.Registry.CanSpawnVehicle) { _parkReq.Cancel(); RetryLater(); return; }
            // The search (many raycasts) runs once; while waiting to be out of view, only that spot is checked again.
            if (_haveSpot && OpenGround.Occupied(_spot, 2.5f)) _haveSpot = false; // something stopped there meanwhile
            if (!_haveSpot)
            {
                if (!OpenGround.ParkSpot(at, InfoFor(at), ctx.Rng, out _spot, out _spotHeading))
                {
                    if (++_roomTries < 10) { _parkWanted = at; return; } // traffic passing through can block it for a moment
                    Log.Write("Base " + at.Id + ": no room to park");
                    _parkReq.Cancel();
                    RetryLater();
                    return;
                }
                _haveSpot = true;
            }
            Vector3 pos = _spot;
            float heading = _spotHeading;
            // Never appear out of thin air in front of the player: wait up to 30 s for a moment it's out of view.
            Vector3 me = Game.Player.Character.Position;
            if (_viewTries < 30 && me.DistanceTo(pos) < 110f && Function.Call<bool>(Hash.IS_SPHERE_VISIBLE, pos.X, pos.Y, pos.Z, 4f))
            {
                _viewTries++;
                _parkWanted = at;
                return;
            }
            _haveSpot = false;
            _parked = GTA.World.CreateVehicle(_parkReq.Model, pos, heading);
            _parkReq.ReleaseModel();
            if (_parked == null || !_parked.Exists()) { _parked = null; return; }
            _parked.PlaceOnGround();
            ctx.Registry.TrackVehicle(_parked, Markers.MakePlate(20, Markers.RoleWork));
            // It's there for the player to take, so it counts as theirs: no hotwiring and not reported stolen.
            Function.Call(Hash.SET_VEHICLE_HAS_BEEN_OWNED_BY_PLAYER, _parked, true);
            Function.Call(Hash.SET_VEHICLE_IS_STOLEN, _parked, false);
            Function.Call(Hash.SET_VEHICLE_NEEDS_TO_BE_HOTWIRED, _parked, false);
            ShowBlip(true);
            Log.Write("Base " + at.Id + ": parked " + SpotResolver.HorizontalDistance(pos, new Vector3(at.X, at.Y, at.Z)).ToString("0") + " m from the recorded spot");
        }

        private void ShowBlip(bool on)
        {
            if (!on) { DropBlip(); return; }
            if (_parkedBlip != null && _parkedBlip.Exists() || _parked == null || !_parked.Exists()) return;
            JobInfo info = _parkedAt != null ? InfoFor(_parkedAt) : null;
            if (info == null) return;
            _parkedBlip = _parked.AddBlip();
            if (_parkedBlip == null || !_parkedBlip.Exists()) { _parkedBlip = null; return; }
            _parkedBlip.Sprite = Interact.BaseSprite(info.Job);
            _parkedBlip.Color = BlipColor.Blue;
            _parkedBlip.IsShortRange = true;
            _parkedBlip.Name = Lang.T("job." + info.Key + ".name");
        }

        private void DropBlip()
        {
            try { if (_parkedBlip != null && _parkedBlip.Exists()) _parkedBlip.Delete(); } catch { }
            _parkedBlip = null;
        }

        /// <summary>The world was cleared: forget the prompt and the parked vehicle (the Registry already deleted it).</summary>
        public void Reset()
        {
            _parkReq.Cancel();
            DropBlip();
            _parked = null;
            _haveSpot = false;
            _parkedAt = _parkWanted = null;
            _info = null;
            _vehicle = 0;
        }
    }
}
