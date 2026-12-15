// Jobs & Gigs: finds a lane or a kerbside spot near a place, using the game's own road data (only once it has streamed in).
using GTA;
using GTA.Math;
using GTA.Native;

namespace JobsAndGigs.World
{
    public static class Roads
    {
        public static bool Lane(Vector3 near, out Vector3 pos, out float heading)
        {
            var p = new OutputArgument();
            var h = new OutputArgument();
            if (Function.Call<bool>(Hash.GET_CLOSEST_VEHICLE_NODE_WITH_HEADING, near.X, near.Y, near.Z, p, h, 1, 3.0f, 0))
            {
                pos = p.GetResult<Vector3>();
                heading = h.GetResult<float>();
                return pos != Vector3.Zero;
            }
            pos = near;
            heading = 0f;
            return false;
        }

        /// <summary>Pavement along an ordinary street, never a freeway or a tunnel.</summary>
        public static bool Pavement(Vector3 road, out Vector3 at)
        {
            at = road;
            var density = new OutputArgument();
            var flags = new OutputArgument();
            if (!Function.Call<bool>(Hash.GET_VEHICLE_NODE_PROPERTIES, road.X, road.Y, road.Z, density, flags)) return false;
            if ((flags.GetResult<int>() & (64 | 16)) != 0) return false; // 64 freeway, 16 tunnel
            var safe = new OutputArgument();
            if (!Function.Call<bool>(Hash.GET_SAFE_COORD_FOR_PED, road.X, road.Y, road.Z, true, safe, 1)) return false;
            at = safe.GetResult<Vector3>();
            return at != Vector3.Zero && SpotResolver.HorizontalDistance(at, road) < 25f && System.Math.Abs(at.Z - road.Z) < 4f;
        }

        /// <summary>How near a car has to stop to a place: the usual distance, or more when the road doesn't come that close.</summary>
        public static float Reach(Vector3 place, float usual, float most)
        {
            Vector3 lane;
            float heading;
            return Lane(place, out lane, out heading) ? System.Math.Max(usual, System.Math.Min(most, SpotResolver.HorizontalDistance(place, lane) + 4f)) : usual;
        }

        private const float MaxFromPlace = 70f, MaxHeightGap = 12f;

        /// <summary>The roadside nearest a place. False when the nearest road is too far away or on another level.</summary>
        public static bool Kerb(Vector3 near, out Vector3 pos, out float heading, float maxAway = MaxFromPlace, float maxHeightGap = MaxHeightGap)
        {
            if (!Lane(near, out pos, out heading)) return false;
            if (SpotResolver.HorizontalDistance(near, pos) > maxAway || System.Math.Abs(near.Z - pos.Z) > maxHeightGap) return false;
            var side = new OutputArgument();
            if (Function.Call<bool>(Hash.GET_POSITION_BY_SIDE_OF_ROAD, pos.X, pos.Y, pos.Z, 0, side))
            {
                Vector3 s = side.GetResult<Vector3>();
                if (s != Vector3.Zero && s.DistanceTo(pos) < 15f) pos = s;
            }
            return true;
        }

        private static readonly int[] Pumps = { Markers.Hash("prop_gas_pump_1a"), Markers.Hash("prop_gas_pump_1b"), Markers.Hash("prop_gas_pump_1c"),
            Markers.Hash("prop_gas_pump_1d"), Markers.Hash("prop_gas_pump_old2"), Markers.Hash("prop_gas_pump_old3"), Markers.Hash("prop_vintage_pump") };

        private static bool NearPumps(Vector3 p)
        {
            for (int i = 0; i < Pumps.Length; i++)
                if (Function.Call<bool>(Hash.DOES_OBJECT_OF_TYPE_EXIST_AT_COORDS, p.X, p.Y, p.Z, 35f, Pumps[i], false)) return true;
            return false;
        }

        /// <summary>A roadside spot for a parked car near a place, trying further along the road when the first choice doesn't work.
        /// Fires also keep clear of fuel pumps.</summary>
        public static bool CarSpot(Vector3 near, bool clearOfPumps, out Vector3 pos, out float heading)
        {
            for (int i = 0; i < 9; i++)
            {
                double a = i * System.Math.PI / 2.0 + (i > 4 ? System.Math.PI / 4.0 : 0);
                Vector3 from = i == 0 ? near : near + new Vector3((float)System.Math.Cos(a), (float)System.Math.Sin(a), 0f) * 55f;
                if (Kerb(from, out pos, out heading) && !(clearOfPumps && NearPumps(pos))) return true;
            }
            // Hillside homes can sit well above their road.
            return Lane(near, out pos, out heading) && SpotResolver.HorizontalDistance(near, pos) < 130f && !(clearOfPumps && NearPumps(pos));
        }

        /// <summary>Which end of a parked car a tow truck can get to: 1 the front, -1 the back, 0 neither.</summary>
        public static int OpenEnd(Vector3 car, float heading)
        {
            double rad = heading * System.Math.PI / 180.0;
            var ahead = new Vector3((float)-System.Math.Sin(rad), (float)System.Math.Cos(rad), 0f);
            for (int end = 1; end >= -1; end -= 2)
            {
                bool open = true;
                float last = car.Z;
                for (float m = 4f; open && m <= 13f; m += 3f)
                {
                    Vector3 at = car + ahead * (end * m);
                    float z;
                    open = SpotResolver.TryGetGroundZ(at.X, at.Y, last + 2f, out z) && System.Math.Abs(z - last) < 1f;
                    last = z;
                }
                if (!open) continue;
                Vector3 up = new Vector3(0f, 0f, 1f), side = new Vector3(ahead.Y, -ahead.X, 0f);
                Vector3 far = car + ahead * (end * 13f);
                far.Z = last;
                for (int i = -1; open && i <= 1; i++)
                    open = !GTA.World.Raycast(car + up + side * i, far + up + side * i, IntersectFlags.Map, null).DidHit;
                if (open) return end;
            }
            return 0;
        }

        /// <summary>A roadside spot for a car that has to be towed, with room for the truck at one end when there is such a spot nearby.</summary>
        public static bool TowSpot(Vector3 near, out Vector3 pos, out float heading)
        {
            for (int i = 0; i < 9; i++)
            {
                double a = i * System.Math.PI / 4.0;
                Vector3 from = i == 0 ? near : near + new Vector3((float)System.Math.Cos(a), (float)System.Math.Sin(a), 0f) * 45f;
                float z;
                if (!Kerb(from, out pos, out heading)) continue;
                if (SpotResolver.TryGetGroundZ(pos.X, pos.Y, pos.Z + 2f, out z)) pos.Z = z;
                if (OpenEnd(pos, heading) != 0) return true;
            }
            return CarSpot(near, false, out pos, out heading);
        }

        /// <summary>Where someone waits for a car: the door itself when a road runs past it, otherwise the pavement at the nearest road.</summary>
        public static Vector3 WaitingSpot(Vector3 door)
        {
            Vector3 kerb;
            float heading;
            Vector3 foot = SpotResolver.ResolveFootSpot(door);
            if (!Kerb(door, out kerb, out heading) || SpotResolver.HorizontalDistance(foot, kerb) <= 16f) return foot;
            return SpotResolver.ResolveFootSpot(kerb);
        }
    }
}
