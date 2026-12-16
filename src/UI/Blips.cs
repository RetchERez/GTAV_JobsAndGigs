// Jobs & Gigs: the one active stop blip + GPS route + Rockstar's route-length reader (design 6.6, 7.3).
// Rockstar's look: a destination is yellow with a yellow route, someone to pick up is blue, vehicles and places are scale 1.0,
// people and objects 0.7, a new blip flashes for 10 s, and only one target has a route at a time.
using System;
using GTA;
using GTA.Math;
using GTA.Native;
using JobsAndGigs.Rules;

namespace JobsAndGigs.UI
{
    public sealed class Blips
    {
        public const float PlaceScale = 1.0f, PersonScale = 0.7f;
        public const int FlashMs = 10000;

        private Blip _active;
        private Blip _radiusBlip;
        private Vector3 _target;
        private bool _hasTarget;
        private int _routeSetAt;
        private double _routeMiles;
        private bool _routeMeasured, _wantsRoute;
        private int _routeCheckAt;
        private bool _hidden;
        private BlipColor _color = BlipColor.Yellow;

        public bool HasActive { get { return _hasTarget && _active != null && _active.Exists(); } }
        public Vector3 Target { get { return _target; } }
        public bool RouteMeasured { get { return _routeMeasured; } }
        public double RouteMiles { get { return _routeMiles; } }

        /// <summary>True while JobRunner has hidden the destination (out of the vehicle, or wanted).</summary>
        public bool Hidden { get { return _hidden; } }

        /// <summary>A new stop: yellow blip and route by default, flashing for 10 s.</summary>
        public void SetStop(Vector3 pos, string name, BlipColor color = BlipColor.Yellow, BlipSprite sprite = BlipSprite.Standard, bool showRoute = true, float zoneRadius = 0f)
        {
            Place(pos, name, color, sprite, showRoute, zoneRadius, true);
            _routeSetAt = Game.GameTime;
            _routeMeasured = false;
            float straightM = Game.Player.Character != null && Game.Player.Character.Exists()
                ? Game.Player.Character.Position.DistanceTo(pos)
                : 0f;
            _routeMiles = PayRules.RouteMiles(0, straightM);
        }

        /// <summary>Someone to pick up: a blue blip with a blue route, as Rockstar marks a waiting fare.</summary>
        public void SetPickup(Vector3 pos, string name, bool showRoute = true)
        {
            SetStop(pos, name, BlipColor.Blue, BlipSprite.Standard, showRoute);
        }

        /// <summary>Moves the blip and GPS line during a leg (snapping to the kerb, pointing at a lost trailer)
        /// but keeps the leg's measured distance. Using SetStop here re-measured from where the player now is,
        /// so runs paid for the last ~100 m instead of the whole trip. A moved blip doesn't flash again.</summary>
        public void MoveStop(Vector3 pos, string name, BlipColor color = BlipColor.Yellow, BlipSprite sprite = BlipSprite.Standard, bool showRoute = true, float zoneRadius = 0f)
        {
            double miles = _routeMiles;
            Place(pos, name, color, sprite, showRoute, zoneRadius, false);
            _routeSetAt = Game.GameTime;
            _routeMiles = miles;
            _routeMeasured = true;
        }

        private void Place(Vector3 pos, string name, BlipColor color, BlipSprite sprite, bool showRoute, float zoneRadius, bool flash)
        {
            Clear();
            _target = pos;
            _hasTarget = true;
            _wantsRoute = showRoute;
            _color = color;
            _routeCheckAt = Game.GameTime;
            _active = GTA.World.CreateBlip(pos);
            if (_active != null && _active.Exists())
            {
                _active.Sprite = sprite;
                _active.Color = color;
                _active.Scale = PlaceScale;
                if (!string.IsNullOrEmpty(name)) _active.Name = name;
                if (flash && !_hidden) Flash(_active);
                ApplyVisibility();
            }
            if (zoneRadius > 0f)
            {
                _radiusBlip = GTA.World.CreateBlip(pos, zoneRadius);
                if (_radiusBlip != null && _radiusBlip.Exists())
                {
                    _radiusBlip.Color = color;
                    _radiusBlip.Alpha = _hidden ? 0 : 110;
                }
            }
        }

        /// <summary>JobRunner only: hides the destination and its route (out of the vehicle, wanted), or brings them back.</summary>
        public void SetHidden(bool hidden)
        {
            if (hidden == _hidden) return;
            _hidden = hidden;
            Corona.Hidden = hidden; // the ground marker goes with the destination
            ApplyVisibility();
            if (_radiusBlip != null && _radiusBlip.Exists()) _radiusBlip.Alpha = hidden ? 0 : 110;
            if (!hidden && !_routeMeasured) _routeSetAt = Game.GameTime; // measure the route again now it's the GPS's one
        }

        private void ApplyVisibility()
        {
            if (_active == null || !_active.Exists()) return;
            _active.Alpha = _hidden ? 0 : 255;
            if (_hidden) _active.ShowRoute = false;
            else if (_wantsRoute) { _active.ShowRoute = true; RouteColour(_active, _color); }
        }

        /// <summary>Polls GET_GPS_BLIP_ROUTE_FOUND / LENGTH a few frames after setting the route.
        /// Falls back to straight-line x 1.3 after 3 seconds so pay never stalls. Not while hidden: the GPS then leads somewhere else.</summary>
        public void PollRouteLength()
        {
            KeepRoute();
            if (_routeMeasured || !_hasTarget || _hidden) return;
            int elapsed = Game.GameTime - _routeSetAt;
            if (elapsed < 250) return;

            if (_wantsRoute && Function.Call<bool>(Hash.GET_GPS_BLIP_ROUTE_FOUND))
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
            if (!_wantsRoute || _hidden || !HasActive || Game.GameTime - _routeCheckAt < 5000) return;
            _routeCheckAt = Game.GameTime;
            if (Function.Call<bool>(Hash.GET_GPS_BLIP_ROUTE_FOUND) || Function.Call<bool>(Hash.IS_WAYPOINT_ACTIVE)) return;
            if (Game.Player.Character.Position.DistanceTo(_target) < 100f) return;
            _active.ShowRoute = false;
            _active.ShowRoute = true;
            RouteColour(_active, _color);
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

        // ---- other blips, in Rockstar's colours and sizes

        /// <summary>A blip on a person: blue for someone friendly (a fare, a patient), red for an enemy. Scale 0.7. Flashes for 10 s.</summary>
        public static Blip ForPed(Ped ped, BlipColor color, string name = null)
        {
            if (ped == null || !ped.Exists()) return null;
            Blip b = ped.AddBlip();
            if (b == null || !b.Exists()) return null;
            b.Color = color;
            b.Scale = PersonScale;
            if (color == BlipColor.Blue) b.IsFriendly = true;
            if (!string.IsNullOrEmpty(name)) b.Name = name;
            Flash(b);
            return b;
        }

        /// <summary>A blip on a vehicle: blue for the player's work vehicle or a friendly one, red for an enemy's. Scale 1.0.</summary>
        public static Blip ForVehicle(Vehicle veh, BlipColor color, string name = null, bool route = false, bool flash = true)
        {
            if (veh == null || !veh.Exists()) return null;
            Blip b = veh.AddBlip();
            if (b == null || !b.Exists()) return null;
            b.Color = color;
            b.Scale = PlaceScale;
            if (color == BlipColor.Blue) b.IsFriendly = true;
            if (!string.IsNullOrEmpty(name)) b.Name = name;
            if (route) { b.ShowRoute = true; RouteColour(b, color); }
            if (flash) Flash(b);
            return b;
        }

        /// <summary>A blip on an object (a crate, a bag): scale 0.7, green for something to pick up unless told otherwise.</summary>
        public static Blip ForProp(Prop prop, BlipColor color = BlipColor.Green, string name = null)
        {
            if (prop == null || !prop.Exists()) return null;
            Blip b = prop.AddBlip();
            if (b == null || !b.Exists()) return null;
            b.Color = color;
            b.Scale = PersonScale;
            if (!string.IsNullOrEmpty(name)) b.Name = name;
            Flash(b);
            return b;
        }

        /// <summary>Rockstar flashes a new blip for 10 s.</summary>
        public static void Flash(Blip b)
        {
            if (b == null || !b.Exists()) return;
            Function.Call(Hash.SET_BLIP_FLASHES, b.Handle, true);
            Function.Call(Hash.SET_BLIP_FLASH_TIMER, b.Handle, FlashMs);
        }

        /// <summary>The GPS line in the blip's own colour (yellow for a destination, blue for a fare or the work vehicle).</summary>
        public static void RouteColour(Blip b, BlipColor color)
        {
            if (b == null || !b.Exists()) return;
            Function.Call(Hash.SET_BLIP_ROUTE_COLOUR, b.Handle, (int)color);
        }
    }
}
