// Jobs & Gigs: finds flat, empty ground once an area has streamed in, for parked work vehicles and forklift pallets.
// Depot positions are only a starting point, so a wall, a roof or a parked car there never traps the vehicle.
using System;
using GTA;
using GTA.Math;
using GTA.Native;
using JobsAndGigs.Data;

namespace JobsAndGigs.World
{
    public static class OpenGround
    {
        public const float ParkReach = 70f;
        public const int Rings = 9;

        // Why places were turned down since the last reset, for the log when a yard turns out to be too crowded.
        private static int _level, _taken, _roof, _wall, _slope, _hidden;

        public static void ResetCounts() { _level = _taken = _roof = _wall = _slope = _hidden = 0; }

        public static string Counts
        {
            get { return "turned down: " + _level + " wrong height, " + _taken + " taken, " + _roof + " under something, " + _wall + " beside something, " + _slope + " uneven, " + _hidden + " out of sight"; }
        }

        /// <summary>True when nothing stands within the given distance, there's sky above and the ground is level with the starting point.</summary>
        public static bool IsClear(Vector3 at, float clearance, float levelZ, out Vector3 ground)
        {
            ground = at;
            float z;
            if (!SpotResolver.TryGetGroundZ(at.X, at.Y, levelZ + 2.5f, out z) || Math.Abs(z - levelZ) > 1.2f) { _level++; return false; }
            ground = new Vector3(at.X, at.Y, z);
            if (Occupied(ground, clearance)) { _taken++; return false; }
            Vector3 chest = ground + new Vector3(0f, 0f, 0.8f);
            if (Blocked(chest, chest + new Vector3(0f, 0f, 10f)) || SpotResolver.Indoors(ground)) { _roof++; return false; }
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4.0;
                var side = new Vector3((float)Math.Cos(a) * clearance, (float)Math.Sin(a) * clearance, 0f);
                if (Blocked(chest, chest + side)) { _wall++; return false; }
                float edge;
                if (!SpotResolver.TryGetGroundZ(at.X + side.X, at.Y + side.Y, z + 2f, out edge) || Math.Abs(edge - z) > 0.9f) { _slope++; return false; }
            }
            return true;
        }

        private static Vector3 Ahead(float heading)
        {
            double rad = heading * Math.PI / 180.0;
            return new Vector3((float)-Math.Sin(rad), (float)Math.Cos(rad), 0f);
        }

        /// <summary>Room for something long pointing the given way.</summary>
        private static bool IsStripClear(Vector3 p, Vector3 along, float halfLength, float levelZ, out Vector3 spot)
        {
            Vector3 end;
            return IsClear(p, 2f, levelZ, out spot) && IsClear(p + along * halfLength, 2f, levelZ, out end) && IsClear(p - along * halfLength, 2f, levelZ, out end);
        }

        /// <summary>Looks for a free strip for something long, such as a trailer, one ring (0 to Rings - 1) at a time so a search never holds up a frame.
        /// Tries the given direction first, then across it. Keeps its distance from another spot.</summary>
        public static bool FindLong(Vector3 center, int ring, float halfLength, Vector3 avoid, float avoidRange, ref float heading, out Vector3 spot)
        {
            Vector3 along = Ahead(heading);
            var across = new Vector3(along.Y, -along.X, 0f);
            for (int i = -ring; i <= ring; i++)
                for (int j = -ring; j <= ring; j++)
                {
                    if (Math.Max(Math.Abs(i), Math.Abs(j)) != ring) continue;
                    Vector3 p = center + along * (i * 7f) + across * (j * 7f);
                    if (avoidRange > 0f && SpotResolver.HorizontalDistance(p, avoid) < avoidRange) continue;
                    if (IsStripClear(p, along, halfLength, center.Z, out spot)) return true;
                    if (!IsStripClear(p, across, halfLength, center.Z, out spot)) continue;
                    heading += 90f;
                    return true;
                }
            spot = center;
            return false;
        }

        /// <summary>A place for a truck that gets loaded from the side: room for the truck itself, and for the forklift on the side facing the middle.</summary>
        public static bool FindLoading(Vector3 center, float min, float max, float halfLength, Random rng, out Vector3 spot, out float heading)
        {
            for (int i = 0; i < 16; i++)
            {
                double a = rng.NextDouble() * Math.PI * 2.0;
                float d = min + (float)rng.NextDouble() * (max - min);
                var outward = new Vector3((float)Math.Cos(a), (float)Math.Sin(a), 0f);
                Vector3 p = center + outward * d, side;
                heading = Function.Call<float>(Hash.GET_HEADING_FROM_VECTOR_2D, outward.X, outward.Y) + 90f;
                if (IsStripClear(p, Ahead(heading), halfLength, center.Z, out spot) && IsClear(p - outward * 4.5f, 2f, center.Z, out side)) return true;
            }
            spot = center;
            heading = 0f;
            return false;
        }

        /// <summary>The side of the nearest road, when nothing is parked there.</summary>
        public static bool FindKerb(Vector3 near, float room, Vector3 avoid, float avoidRange, out Vector3 spot, out float heading)
        {
            return Roads.Kerb(near, out spot, out heading) && SpotResolver.HorizontalDistance(spot, avoid) >= avoidRange && !Occupied(spot, room);
        }

        private static bool Occupied(Vector3 p, float range)
        {
            return Function.Call<bool>(Hash.IS_POSITION_OCCUPIED, p.X, p.Y, p.Z, range, false, true, true, false, false, 0, false);
        }

        private static bool Blocked(Vector3 from, Vector3 to)
        {
            return GTA.World.Raycast(from, to, IntersectFlags.Everything, Game.Player.Character).DidHit;
        }

        /// <summary>A clear spot in a ring around a place that can be seen from it, or false after 16 tries.</summary>
        public static bool Find(Vector3 center, float min, float max, float clearance, Random rng, Entity skip, out Vector3 spot, bool inSight = true)
        {
            Vector3 eye = center + new Vector3(0f, 0f, 2.6f);
            for (int i = 0; i < 16; i++)
            {
                double a = rng.NextDouble() * Math.PI * 2.0;
                float d = min + (float)rng.NextDouble() * (max - min);
                Vector3 p = center + new Vector3((float)Math.Cos(a) * d, (float)Math.Sin(a) * d, 0f);
                if (!IsClear(p, clearance, center.Z, out spot)) continue;
                if (!inSight) return true;
                if (!GTA.World.Raycast(eye, spot + new Vector3(0f, 0f, 1.2f), IntersectFlags.Map | IntersectFlags.Objects, skip).DidHit) return true;
                _hidden++;
            }
            spot = center;
            return false;
        }

        /// <summary>Where to park a depot's vehicle: the recorded place when it's free, otherwise the nearest roadside or open ground.</summary>
        public static bool ParkSpot(Stop at, JobInfo info, Random rng, out Vector3 pos, out float heading)
        {
            float room = info.Job == DutyJob.AirCargo ? 6.5f : info.Job == DutyJob.PaperRoute ? 1.2f : 2.2f;
            heading = at.Heading;
            Vector3 place = SpotResolver.ResolveGroundSpot(new Vector3(at.X, at.Y, at.Z));
            // A recorded place inside a building comes back as the nearest roadside, which is only where the search starts.
            bool asRecorded = SpotResolver.HorizontalDistance(place, new Vector3(at.X, at.Y, at.Z)) < 1f;
            if (asRecorded && IsClear(place, room, place.Z, out pos) && SpotResolver.Problem(pos, true) == null) return true;
            bool offRoad = info.Job == DutyJob.AirCargo || info.Job == DutyJob.Forklift;
            if (!offRoad && Roads.Kerb(place, out pos, out heading) && SpotResolver.HorizontalDistance(pos, place) < ParkReach && !Occupied(pos, 3f)) return true;
            for (int i = 0; i < 4 && !offRoad; i++) // further along the road, or round the corner
            {
                double a = i * Math.PI / 2.0;
                if (Roads.Kerb(place + new Vector3((float)Math.Cos(a) * 30f, (float)Math.Sin(a) * 30f, 0f), out pos, out heading)
                    && SpotResolver.HorizontalDistance(pos, place) < ParkReach && !Occupied(pos, 3f)) return true;
            }
            heading = at.Heading;
            return Find(place, 4f, 30f, room, rng, null, out pos) || Find(place, 20f, ParkReach - 5f, room, rng, null, out pos)
                || info.Job == DutyJob.Forklift && FindKerb(place, 3f, Vector3.Zero, 0f, out pos, out heading);
        }
    }
}
