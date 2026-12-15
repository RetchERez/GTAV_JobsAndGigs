// Jobs & Gigs: live ground/sidewalk/street coordinate resolver once a target area has streamed in.
// Ensures door prompts, customer peds, paper bags, and trailer drop zones always sit on solid, reachable ground.
using System;
using GTA;
using GTA.Math;
using GTA.Native;

namespace JobsAndGigs.World
{
    public static class SpotResolver
    {
        public static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        public static bool WithinTrigger(Vector3 actor, Vector3 spot, float horizRadius, float maxDz)
        {
            return HorizontalDistance(actor, spot) <= horizRadius && Math.Abs(actor.Z - spot.Z) <= maxDz;
        }

        private static Vector3 _loadFor;
        private static int _loadSince, _loadSeen, _solidAt;

        /// <summary>True once the player is within range of a place and the ground and buildings around it have had time to load, so it can be checked.
        /// Call every tick until it says yes. Gives up waiting after 6 seconds.</summary>
        public static bool Near(Vector3 place, float away, float range = 85f)
        {
            if (away > range) return false;
            int now = Game.GameTime;
            if (place.DistanceTo(_loadFor) > 1f || now - _loadSeen > 2000 || now < _loadSeen)
            {
                _loadFor = place;
                _loadSince = now;
                _solidAt = 0;
            }
            _loadSeen = now;
            Function.Call(Hash.REQUEST_COLLISION_AT_COORD, place.X, place.Y, place.Z);
            if (away < 25f && now - _loadSince > 250 && Function.Call<bool>(Hash.HAS_COLLISION_LOADED_AROUND_ENTITY, Game.Player.Character)) return true;
            float z;
            if (!TryGetGroundZ(place.X, place.Y, place.Z + 60f, out z)) _solidAt = 0;
            else if (_solidAt == 0 && Function.Call<bool>(Hash.IS_NAVMESH_LOADED_IN_AREA, place.X - 18f, place.Y - 18f, place.Z - 12f, place.X + 18f, place.Y + 18f, place.Z + 12f)) _solidAt = now;
            return _solidAt != 0 && now - _solidAt >= 1500 || now - _loadSince > 6000;
        }

        private static bool RoofSurface(Vector3 p)
        {
            RaycastResult under = GTA.World.Raycast(p + new Vector3(0f, 0f, 1f), p - new Vector3(0f, 0f, 1f), IntersectFlags.Map, null);
            return under.DidHit && (under.MaterialHash == MaterialHash.RoofTile || under.MaterialHash == MaterialHash.RoofFelt);
        }

        /// <summary>On top of a house or shed: roofing underfoot, or a sudden drop of a storey in most directions.</summary>
        private static bool OnRoof(Vector3 p)
        {
            if (RoofSurface(p)) return true;
            int drops = 0;
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4.0;
                float last = p.Z, z;
                for (float m = 1.5f; m <= 18f; m += 1.5f)
                {
                    if (!TryGetGroundZ(p.X + (float)Math.Cos(a) * m, p.Y + (float)Math.Sin(a) * m, last + 1.5f, out z)) continue;
                    if (last - z > 2.2f) { drops++; break; }
                    last = z;
                }
            }
            return drops >= 5;
        }

        private const float FootSlope = 0.35f, WheelSlope = 0.15f; // homes climb hillsides, parked trucks don't

        /// <summary>False for a roof: ground far above the nearest road for how close that road is.</summary>
        private static bool StreetLevel(Vector3 p, float recordedZ, float slope)
        {
            Vector3 road;
            float heading;
            if (!Roads.Lane(new Vector3(p.X, p.Y, recordedZ), out road, out heading)) return Math.Abs(p.Z - recordedZ) <= 4f;
            float away = HorizontalDistance(p, road);
            return away > 150f ? Math.Abs(p.Z - recordedZ) <= 10f : p.Z - road.Z <= 4f + away * slope;
        }

        /// <summary>Standing on an interior's own floor. The game's other check, GET_INTERIOR_AT_COORDS, uses a box that reaches out over the pavement.</summary>
        private static bool InInterior(Vector3 p) { return Function.Call<int>(Hash.GET_INTERIOR_FROM_COLLISION, p.X, p.Y, p.Z + 0.5f) != 0; }

        /// <summary>Inside a building: in one of the game's interiors, or under a roof with walls around. A fuel station canopy is fine.</summary>
        public static bool Indoors(Vector3 p)
        {
            Vector3 chest = p + new Vector3(0f, 0f, 1f);
            // Open sky is never indoors. Looked at from above too, because some building shells only stop a ray that comes from that side.
            RaycastResult above = GTA.World.Raycast(p + new Vector3(0f, 0f, 60f), chest, IntersectFlags.Map, null);
            if ((!above.DidHit || above.HitPosition.Z - p.Z < 2.5f) && !GTA.World.Raycast(chest, p + new Vector3(0f, 0f, 60f), IntersectFlags.Map, null).DidHit) return false;
            if (InInterior(p)) return true;
            int walls = 0;
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4.0;
                Vector3 far = chest + new Vector3((float)Math.Cos(a) * 30f, (float)Math.Sin(a) * 30f, 0f);
                if (GTA.World.Raycast(chest, far, IntersectFlags.Map, null).DidHit || GTA.World.Raycast(far, chest, IntersectFlags.Map, null).DidHit) walls++;
            }
            return walls >= 7;
        }

        /// <summary>Right beside a road and level with it, so a car gets there whatever is overhead: an underpass, a covered forecourt.</summary>
        private static bool OnRoadside(Vector3 p)
        {
            Vector3 road;
            float heading;
            return Roads.Lane(p, out road, out heading) && HorizontalDistance(p, road) <= 10f && Math.Abs(p.Z - road.Z) <= 2.5f;
        }

        private static bool UnderWater(Vector3 p)
        {
            var level = new OutputArgument();
            return Function.Call<bool>(Hash.GET_WATER_HEIGHT, p.X, p.Y, p.Z + 40f, level) && level.GetResult<float>() > p.Z + 0.6f;
        }

        private const float LongestWalk = 40f; // metres from the road

        private static bool NearRoad(Vector3 p)
        {
            Vector3 road;
            float heading;
            return !Roads.Lane(p, out road, out heading) || HorizontalDistance(p, road) <= LongestWalk;
        }

        /// <summary>What is wrong with a place, or null when nothing is. chosen: the mod picked it, so a roadside under a bridge or a roof is fine.</summary>
        public static string Problem(Vector3 p, bool chosen = false)
        {
            float z;
            if (!Floor(p, out z) && (!TryGetGroundZ(p.X, p.Y, p.Z + 2f, out z) || Math.Abs(z - p.Z) > 4f))
                return TryGetGroundZ(p.X, p.Y, p.Z + 60f, out z) && z > p.Z + 4f ? "inside something solid, the only ground is " + (z - p.Z).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " m up" : "no ground here";
            var at = new Vector3(p.X, p.Y, z);
            if (UnderWater(at)) return "under water";
            if (chosen && OnRoadside(at)) return null;
            if (Indoors(at)) return InInterior(at) ? "in an interior" : "inside a closed building";
            return StreetLevel(at, p.Z, FootSlope) && !OnRoof(at) ? null : "on a roof";
        }

        /// <summary>The floor right at the recorded height. Looked for first: from 2 m up, the roof of a low porch is found instead.</summary>
        private static bool Floor(Vector3 p, out float z) { return TryGetGroundZ(p.X, p.Y, p.Z + 0.7f, out z) && Math.Abs(z - p.Z) <= 1.6f; }

        private static bool Usable(Vector3 raw, float probe, float maxGap, float slope, bool checkLevel, out Vector3 at)
        {
            float z;
            at = raw;
            if (!Floor(raw, out z) && (!TryGetGroundZ(raw.X, raw.Y, raw.Z + probe, out z) || Math.Abs(z - raw.Z) > maxGap)) return false;
            at = new Vector3(raw.X, raw.Y, z);
            return (!checkLevel || StreetLevel(at, raw.Z, slope)) && !UnderWater(at) && !Indoors(at) && !OnRoof(at);
        }

        /// <summary>The roadside nearest a place. There is nearly always one, so nobody is ever sent somewhere they can't reach.</summary>
        private static bool Beside(Vector3 raw, out Vector3 at)
        {
            float heading, z;
            if (!Roads.Kerb(raw, out at, out heading) && !Roads.Kerb(raw, out at, out heading, 160f, 80f)) return false;
            Vector3 side = at, road;
            if (!Roads.Lane(side, out road, out heading)) return true;
            for (int i = 0; i < 3; i++) // the roadside itself can be a wall or a bank, so then it moves in towards the lane
            {
                Vector3 p = side + (road - side) * (i * 0.5f);
                if (!TryGetGroundZ(p.X, p.Y, road.Z + 2f, out z) || Math.Abs(z - road.Z) > 2.4f) continue;
                at = new Vector3(p.X, p.Y, z);
                if (Problem(at, true) == null) return true;
            }
            return true;
        }

        private static bool Walkable(Vector3 p, Vector3 raw, float within)
        {
            return p != Vector3.Zero && HorizontalDistance(raw, p) <= within && StreetLevel(p, raw.Z, FootSlope) && NearRoad(p) && !UnderWater(p) && !Indoors(p) && !OnRoof(p);
        }

        /// <summary>Once within ~85 m (collision/navmesh loaded), puts a foot/door stop on walkable ground outside: its own place, else the nearest pavement,
        /// else the roadside. Never a roof, never inside a building and never a long walk from the road.</summary>
        public static Vector3 ResolveFootSpot(Vector3 raw)
        {
            Vector3 at = FootSpot(raw), kerb;
            return Problem(at, true) != null && Beside(raw, out kerb) ? kerb : at; // a porch roof can hide right above a good floor
        }

        private static Vector3 FootSpot(Vector3 raw)
        {
            Function.Call(Hash.REQUEST_COLLISION_AT_COORD, raw.X, raw.Y, raw.Z);

            // Close to the recorded height first: probing from high up finds canopies and roofs instead of the pavement.
            Vector3 ground;
            bool level = Usable(raw, 2f, 3f, FootSlope, false, out ground);
            bool hasGround = (level || Usable(raw, 10f, 10f, FootSlope, true, out ground) || Usable(raw, 30f, 10f, FootSlope, true, out ground)) && NearRoad(ground);

            var safeOut = new OutputArgument();
            bool hasSafe = Function.Call<bool>(Hash.GET_SAFE_COORD_FOR_PED, raw.X, raw.Y, hasGround ? ground.Z : raw.Z, true, safeOut, 1);
            Vector3 safe = hasSafe ? safeOut.GetResult<Vector3>() : Vector3.Zero;
            hasSafe = hasSafe && safe != Vector3.Zero;

            // Pavement right here (<= 3 m) means the place itself is walkable, so it stays where it is. Higher up than recorded, it needs that proof.
            if (hasGround && (!hasSafe ? level : HorizontalDistance(ground, safe) <= 3.0f && Math.Abs(ground.Z - safe.Z) <= 2f)) return ground;
            if (hasSafe && Walkable(safe, raw, 22f)) return safe;

            Vector3 sidewalk = GTA.World.GetNextPositionOnSidewalk(raw);
            if (Walkable(sidewalk, raw, 24f)) return sidewalk;
            if (hasGround && level) return ground;
            Vector3 kerb;
            return Beside(raw, out kerb) ? kerb : hasGround ? ground : raw;
        }

        /// <summary>Puts a vehicle/trailer place on the ground once nearby. A place inside a building or only on a roof moves to the nearest roadside.
        /// byRoad: a car has to get there, so it may not be far from one.</summary>
        public static Vector3 ResolveGroundSpot(Vector3 raw, bool byRoad = false)
        {
            Function.Call(Hash.REQUEST_COLLISION_AT_COORD, raw.X, raw.Y, raw.Z);
            Vector3 at, road;
            float heading;
            if (Usable(raw, 2.5f, 4f, WheelSlope, false, out at) // under a fuel station canopy
                && (!byRoad || Roads.Lane(at, out road, out heading) && HorizontalDistance(at, road) <= 34f)) return at;
            // Found well above or below the recorded height: only believed when a road close by is at that height.
            if ((Usable(raw, 12f, 15f, WheelSlope, true, out at) || Usable(raw, 40f, 25f, WheelSlope, true, out at))
                && Roads.Lane(at, out road, out heading) && HorizontalDistance(at, road) <= 30f && Math.Abs(at.Z - road.Z) <= 3f) return at;
            return Beside(raw, out at) ? at : raw;
        }

        public static bool TryGetGroundZ(float x, float y, float probeZ, out float groundZ)
        {
            var outZ = new OutputArgument();
            if (Function.Call<bool>(Hash.GET_GROUND_Z_FOR_3D_COORD, x, y, probeZ, outZ, false))
            {
                groundZ = outZ.GetResult<float>();
                if (groundZ > -150.0f) return true;
            }
            groundZ = 0f;
            return false;
        }
    }
}
