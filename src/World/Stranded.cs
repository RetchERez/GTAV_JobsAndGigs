// Jobs & Gigs: the safety net for a person or a door nobody can get to, such as on a roof. Once the player has been stopped close by for a while
// without getting there, it finds a spot at the roadside next to them. People only move while neither they nor the new spot are in view.
using System;
using GTA;
using GTA.Math;
using GTA.Native;
using JobsAndGigs.Core;

namespace JobsAndGigs.World
{
    public sealed class Stranded
    {
        public const int WaitMs = 20000;
        private const int LevelWaitMs = 60000; // at the same height the player may just be taking their time
        private const float Close = 45f, Height = 3.5f;

        /// <summary>Set by the Full Test, whose camera never turns away.</summary>
#if DEVTOOLS
        public static bool IgnoreView;
#else
        private const bool IgnoreView = false;
#endif

        private Vector3 _for;
        private int _since, _triedAt;
        private bool _moved;

        /// <summary>Call every tick while somebody or something waits there. True once, when it has to go to the new spot.
        /// who: the person waiting, or null for a door, which only moves when it's on another level. byCar: they have to reach the car, so the car counts and not the player.</summary>
        public bool Check(Ped who, Vector3 at, Vehicle car, bool byCar, out Vector3 to, int waitMs = WaitMs)
        {
            to = at;
            Ped player = Game.Player.Character;
            int now = Game.GameTime;
            if (who != null)
            {
                if (!who.Exists() || who.IsInVehicle()) { _since = 0; return false; }
                at = who.Position;
            }
            if (at.DistanceTo(_for) > 2f) { _for = at; _since = 0; _moved = false; } // another place, or they are walking
            if (_moved) return false;

            bool hasCar = car != null && car.Exists() && (byCar || player.Position.DistanceTo(car.Position) < 60f);
            Vector3 from = hasCar ? car.Position : player.Position;
            Vector3 actor = byCar ? from : player.Position;
            float up = Math.Abs(actor.Z - at.Z);
            if (SpotResolver.HorizontalDistance(actor, at) > Close || hasCar && car.Speed > 1f || !byCar && player.Position.DistanceTo(at) <= 4f
                || who == null && up <= Height) { _since = 0; return false; }
            if (_since == 0) _since = now;
            if (now - _since < (up > Height ? waitMs : Math.Max(waitMs, LevelWaitMs)) || now - _triedAt < 500) return false;
            _triedAt = now;
            // Moved out of view when possible; still stuck in plain sight 25 s later, they are moved anyway rather than the job failing.
            if (who != null && !IgnoreView && who.IsOnScreen && !who.IsOccluded && now - _since < (up > Height ? waitMs : Math.Max(waitMs, LevelWaitMs)) + 25000) return false;
            if (!Roadside(from, who != null, out to)) return false;
            _moved = true;
            _for = to;
            _since = 0;
            Log.Write(string.Format(System.Globalization.CultureInfo.InvariantCulture, "Out of reach at {0:0.0}, {1:0.0}, {2:0.0}: moved to the roadside at {3:0.0}, {4:0.0}, {5:0.0}", at.X, at.Y, at.Z, to.X, to.Y, to.Z));
            return true;
        }

        private static bool Roadside(Vector3 from, bool unseen, out Vector3 to)
        {
            Vector3 lane;
            float heading;
            to = from;
            if (!Roads.Lane(from, out lane, out heading)) return false;
            double rad = heading * Math.PI / 180.0;
            var along = new Vector3((float)-Math.Sin(rad), (float)Math.Cos(rad), 0f);
            for (int i = 0; i < 4; i++)
            {
                Vector3 kerb;
                float h;
                if (!Roads.Kerb(lane + along * ((i < 2 ? 9f : 16f) * (i % 2 == 0 ? 1f : -1f)), out kerb, out h)) continue;
                Vector3 spot = SpotResolver.ResolveFootSpot(kerb);
                float away = SpotResolver.HorizontalDistance(spot, from);
                if (away < 4f || away > 30f || Math.Abs(spot.Z - from.Z) > 3f || SpotResolver.Problem(spot, true) != null) continue;
                if (unseen && !IgnoreView && InView(spot + new Vector3(0f, 0f, 1f))) continue;
                to = spot;
                return true;
            }
            return false;
        }

        private static bool InView(Vector3 p)
        {
            return Function.Call<bool>(Hash.GET_SCREEN_COORD_FROM_WORLD_COORD, p.X, p.Y, p.Z, new OutputArgument(), new OutputArgument());
        }
    }
}
