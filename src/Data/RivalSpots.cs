// Jobs & Gigs: keeps every job away from the gang fronts of the owner's other mod, Fronts & Rivals, when it's installed.
// Its crews warn anyone who walks within 25 m of the door or of a soldier and then open fire, and many of those fronts are
// shops we would send you to. Soldiers patrol up to 30 m from the door. Staying in a vehicle isn't safe either: a shot
// nearby or the player's own bodyguards can start the fight. Only that mod's fronts.json and AlertRange are read. Nothing is written, and without the mod every stop is used. Pure, unit-tested.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace JobsAndGigs.Data
{
    public static class RivalSpots
    {
        public const float DoorGap = 60f, PostGap = 30f; // patrol reach + warning range + 5 m; warning range + 5 m
        private const int UsualAlertRange = 25;

        [DataContract]
        public sealed class Spot
        {
            [DataMember(Name = "x")] public float X;
            [DataMember(Name = "y")] public float Y;
            public float Gap;
        }

        [DataContract]
        private sealed class Front
        {
            [DataMember(Name = "door")] public Spot Door = null;
            [DataMember(Name = "posts")] public List<Spot> Posts = null;
        }

        /// <summary>Doors and guard posts of every front. Empty when the mod isn't installed.</summary>
        public static List<Spot> Load(string scriptsDir)
        {
            var spots = new List<Spot>();
            string file = Path.Combine(scriptsDir, "FrontsAndRivals", "fronts.json");
            if (!File.Exists(Path.Combine(scriptsDir, "FrontsAndRivals.dll")) || !File.Exists(file)) return spots;
            using (var s = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(file)))) Read(s, spots);
            string ini = Path.Combine(scriptsDir, "FrontsAndRivals.ini");
            if (File.Exists(ini)) Widen(spots, AlertRange(File.ReadAllLines(ini)));
            return spots;
        }

        /// <summary>Their warning range in metres, 25 when it isn't set.</summary>
        public static int AlertRange(string[] ini)
        {
            foreach (string line in ini)
            {
                int eq = line.IndexOf('='), n;
                if (eq < 0 || !line.Substring(0, eq).Trim().Equals("AlertRange", StringComparison.OrdinalIgnoreCase)) continue;
                if (int.TryParse(line.Substring(eq + 1).Split(';')[0].Trim(), out n)) return Math.Max(5, Math.Min(150, n));
            }
            return UsualAlertRange;
        }

        /// <summary>A longer warning range than usual widens every gap. A shorter one changes nothing.</summary>
        public static void Widen(List<Spot> spots, int alertRange)
        {
            if (alertRange > UsualAlertRange) foreach (Spot s in spots) s.Gap += alertRange - UsualAlertRange;
        }

        public static void Read(Stream json, List<Spot> spots)
        {
            var fronts = (List<Front>)new DataContractJsonSerializer(typeof(List<Front>)).ReadObject(json);
            foreach (Front f in fronts)
            {
                if (f == null) continue;
                Add(spots, f.Door, DoorGap);
                if (f.Posts != null) foreach (Spot p in f.Posts) Add(spots, p, PostGap);
            }
        }

        private static void Add(List<Spot> spots, Spot s, float gap)
        {
            if (s == null || s.X == 0f && s.Y == 0f) return;
            s.Gap = gap;
            spots.Add(s);
        }

        /// <summary>Marks the stops next to a front and returns how many there are.</summary>
        public static int Mark(StopDb db, List<Spot> spots)
        {
            int n = 0;
            foreach (StopType t in Enum.GetValues(typeof(StopType)))
                foreach (Stop s in db.OfType(t))
                {
                    s.NearRivals = false;
                    for (int i = 0; i < spots.Count && !s.NearRivals; i++) s.NearRivals = s.Distance2D(spots[i].X, spots[i].Y) < spots[i].Gap;
                    if (s.NearRivals) n++;
                }
            return n;
        }
    }
}
