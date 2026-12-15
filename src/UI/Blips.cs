// Jobs & Gigs: single active stop blip + GPS route + Rockstar's route-length reader (design 6.6, 7.3).
using System;
using GTA;
using GTA.Math;
using GTA.Native;
using JobsAndGigs.Rules;

namespace JobsAndGigs.UI
{
    public sealed class Blips
    {
        private Blip _active;
        private Blip _radiusBlip;
        private Vector3 _target;
        private bool _hasTarget;
        private int _routeSetAt;
        private double _routeMiles;
        private bool _routeMeasured, _wantsRoute;
        private int _routeCheckAt;

        public bool HasActive { get { return _hasTarget && _active != null && _active.Exists(); } }
        public Vector3 Target { get { return _target; } }
        public bool RouteMeasured { get { return _routeMeasured; } }
        public double RouteMiles { get { return _routeMiles; } }

        public void SetStop(Vector3 pos, string name, BlipColor color = BlipColor.Yellow, BlipSprite sprite = BlipSprite.Standard, bool showRoute = true, float zoneRadius = 0f)
        {
            Clear();
            _target = pos;
            _hasTarget = true;
            _wantsRoute = showRoute;
            _routeCheckAt = Game.GameTime;
            _active = GTA.World.CreateBlip(pos);
            if (_active != null && _active.Exists())
            {
                _active.Sprite = sprite;
                _active.Color = color;
                if (!string.IsNullOrEmpty(name)) _active.Name = name;
                _active.ShowRoute = showRoute;
            }
            if (zoneRadius > 0f)
            {
                _radiusBlip = GTA.World.CreateBlip(pos, zoneRadius);
                if (_radiusBlip != null && _radiusBlip.Exists())
                {
                    _radiusBlip.Color = color;
                    _radiusBlip.Alpha = 110;
                }
            }
            _routeSetAt = Game.GameTime;
            _routeMeasured = false;
            float straightM = Game.Player.Character != null && Game.Player.Character.Exists()
                ? Game.Player.Character.Position.DistanceTo(pos)
                : 0f;
            _routeMiles = PayRules.RouteMiles(0, straightM);
        }

        /// <summary>Moves the blip and GPS line during a leg (snapping to the kerb, pointing at a lost trailer)
        /// but keeps the leg's measured distance. Using SetStop here re-measured from where the player now is,
        /// so runs paid for the last ~100 m instead of the whole trip.</summary>
        public void MoveStop(Vector3 pos, string name, BlipColor color = BlipColor.Yellow, BlipSprite sprite = BlipSprite.Standard, bool showRoute = true, float zoneRadius = 0f)
        {
            double miles = _routeMiles;
            SetStop(pos, name, color, sprite, showRoute, zoneRadius);
            _routeMiles = miles;
            _routeMeasured = true;
        }

        /// <summary>Polls GET_GPS_BLIP_ROUTE_FOUND / LENGTH a few frames after setting the route.
        /// Falls back to straight-line x 1.3 after 3 seconds so pay never stalls.</summary>
        public void PollRouteLength()
        {
            KeepRoute();
            if (_routeMeasured || !_hasTarget) return;
            int elapsed = Game.GameTime - _routeSetAt;
            if (elapsed < 250) return;

            if (Function.Call<bool>(Hash.GET_GPS_BLIP_ROUTE_FOUND))
            {
                int meters = Function.Call<int>(Hash.GET_GPS_BLIP_ROUTE_LENGTH);
                if (meters > 0)
                {
                    _routeMiles = PayRules.RouteMiles(meters, 0);
                    _routeMeasured = true;
                    return;
                }
            }
            if (elapsed >= 3000)
                _routeMeasured = true; // keep straight-line x 1.3 fallback
        }

        /// <summary>The game drops the GPS line now and then, for example after the player sets a waypoint. Asks for it again every 5 s while it's missing.</summary>
        private void KeepRoute()
        {
            if (!_wantsRoute || !HasActive || Game.GameTime - _routeCheckAt < 5000) return;
            _routeCheckAt = Game.GameTime;
            if (Function.Call<bool>(Hash.GET_GPS_BLIP_ROUTE_FOUND) || Function.Call<bool>(Hash.IS_WAYPOINT_ACTIVE)) return;
            if (Game.Player.Character.Position.DistanceTo(_target) < 100f) return;
            _active.ShowRoute = false;
            _active.ShowRoute = true;
        }

        public void Clear()
        {
            if (_active != null && _active.Exists()) _active.Delete();
            _active = null;
            if (_radiusBlip != null && _radiusBlip.Exists()) _radiusBlip.Delete();
            _radiusBlip = null;
            _hasTarget = false;
            _routeMeasured = false;
        }
    }
}
