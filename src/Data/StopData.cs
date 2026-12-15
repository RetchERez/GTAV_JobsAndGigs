// Jobs & Gigs: stop data model (design 9.2). Pure: no game calls, unit-tested.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace JobsAndGigs.Data
{
    public enum StopType
    {
        Restaurant,
        Home,
        Business,
        TaxiDest,
        TaxiRank,
        TruckDest,
        Depot,
        Base        // where a vehicle job's vehicle is kept; its flag is the job's key
    }

    public sealed class Stop
    {
        public StopType Type;
        public string Id;
        public float X;
        public float Y;
        public float Z;
        public float Heading;
        public string[] Flags = new string[0];
        public bool NearRivals; // beside an armed crew of Fronts & Rivals (RivalSpots)
        /// <summary>Too close to a front, unless its crews leave anyone at work alone. Asked each time a stop is picked.</summary>
        public bool Avoid { get { return NearRivals && !JobsAndGigs.Rules.WorkSignal.CrewsKeepPeace; } }
        public int OpenHour = 0;
        public int CloseHour = 24;
        public Dictionary<string, string> Extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public float Radius
        {
            get
            {
                string r;
                float val;
                if (Extra != null && Extra.TryGetValue("radius", out r)
                    && float.TryParse(r, NumberStyles.Float, CultureInfo.InvariantCulture, out val)
                    && val > 0f)
                    return val;
                return Type == StopType.TruckDest ? 12f : 3f;
            }
        }

        public string DisplayName
        {
            get
            {
                string name;
                if (Extra != null && Extra.TryGetValue("name", out name) && !string.IsNullOrEmpty(name))
                    return name;
                return Id ?? "";
            }
        }

        public string AreaName
        {
            get
            {
                string area;
                if (Extra != null && Extra.TryGetValue("area", out area) && !string.IsNullOrEmpty(area))
                    return area;
                return "";
            }
        }

        public bool HasFlag(string flag)
        {
            if (Flags == null || string.IsNullOrEmpty(flag)) return false;
            for (int i = 0; i < Flags.Length; i++)
                if (Flags[i].Equals(flag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>True if the stop is open at the given in-game hour (0-23). Supports overnight windows like 20-4.</summary>
        public bool IsOpenAt(int hour)
        {
            if (OpenHour <= 0 && CloseHour >= 24) return true;
            hour = ((hour % 24) + 24) % 24;
            if (OpenHour < CloseHour) return hour >= OpenHour && hour < CloseHour;
            if (OpenHour > CloseHour) return hour >= OpenHour || hour < CloseHour;
            return true;
        }

        public float Distance2D(float x, float y)
        {
            float dx = X - x;
            float dy = Y - y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        public float Distance3D(float x, float y, float z)
        {
            float dx = X - x;
            float dy = Y - y;
            float dz = Z - z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }

    public sealed class StopDb
    {
        private readonly Dictionary<StopType, List<Stop>> _byType = new Dictionary<StopType, List<Stop>>();
        private readonly Dictionary<string, Stop> _byId = new Dictionary<string, Stop>(StringComparer.OrdinalIgnoreCase);

        public StopDb()
        {
            Array vals = Enum.GetValues(typeof(StopType));
            for (int i = 0; i < vals.Length; i++)
                _byType[(StopType)vals.GetValue(i)] = new List<Stop>();
        }

        public int TotalCount { get { return _byId.Count; } }

        public bool Add(Stop stop)
        {
            if (stop == null || string.IsNullOrEmpty(stop.Id) || _byId.ContainsKey(stop.Id)) return false;
            _byId[stop.Id] = stop;
            _byType[stop.Type].Add(stop);
            return true;
        }

        public List<Stop> OfType(StopType type) { return _byType[type]; }

        public Stop ById(string id)
        {
            Stop s;
            return !string.IsNullOrEmpty(id) && _byId.TryGetValue(id, out s) ? s : null;
        }

        public void Clear()
        {
            _byId.Clear();
            foreach (KeyValuePair<StopType, List<Stop>> kv in _byType) kv.Value.Clear();
        }
    }
}
