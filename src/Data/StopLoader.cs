// Jobs & Gigs: validates and parses stops.dat (design 9.2).
// Line format: type | id | x | y | z | heading | flags | hours | extra
// Pure: no game calls, unit-tested.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace JobsAndGigs.Data
{
    public static class StopLoader
    {
        public sealed class LoadResult
        {
            public readonly StopDb Db = new StopDb();
            public readonly List<string> Errors = new List<string>();
            public int LoadedCount { get { return Db.TotalCount; } }
        }

        public static LoadResult LoadFile(string path)
        {
            var result = new LoadResult();
            if (!File.Exists(path)) return result;
            string text = File.ReadAllText(path);
            return Parse(text);
        }

        public static LoadResult Parse(string text)
        {
            var result = new LoadResult();
            if (string.IsNullOrEmpty(text)) return result;

            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                int lineNo = i + 1;
                string raw = StripComment(lines[i]).Trim();
                if (raw.Length == 0) continue;

                string err;
                Stop stop = ParseLine(raw, out err);
                if (stop == null)
                {
                    result.Errors.Add("Line " + lineNo + ": " + err);
                    continue;
                }
                if (!result.Db.Add(stop))
                {
                    result.Errors.Add("Line " + lineNo + ": duplicate id '" + stop.Id + "'");
                }
            }
            return result;
        }

        public static Stop ParseLine(string raw, out string error)
        {
            error = null;
            string[] cols = raw.Split('|');
            if (cols.Length < 6 || cols.Length > 9)
            {
                error = "expected 6-9 pipe-separated columns, got " + cols.Length;
                return null;
            }

            StopType type;
            if (!TryParseType(cols[0].Trim(), out type))
            {
                error = "unknown stop type '" + cols[0].Trim() + "'";
                return null;
            }

            string id = cols[1].Trim();
            if (id.Length == 0)
            {
                error = "missing stop id";
                return null;
            }

            float x, y, z, heading;
            if (!TryCoord(cols[2], -4500f, 4500f, out x)) { error = "invalid X coordinate"; return null; }
            if (!TryCoord(cols[3], -4500f, 7500f, out y)) { error = "invalid Y coordinate"; return null; }
            if (!TryCoord(cols[4], -50f, 1200f, out z)) { error = "invalid Z coordinate"; return null; }
            if (!TryCoord(cols[5], -360f, 720f, out heading)) { error = "invalid heading"; return null; }
            heading = ((heading % 360f) + 360f) % 360f;

            string[] flags = new string[0];
            if (cols.Length >= 7)
            {
                string fStr = cols[6].Trim();
                if (fStr.Length > 0)
                {
                    string[] parts = fStr.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    flags = new string[parts.Length];
                    for (int i = 0; i < parts.Length; i++) flags[i] = parts[i].Trim();
                }
            }

            int openH = 0, closeH = 24;
            if (cols.Length >= 8)
            {
                string hStr = cols[7].Trim();
                if (hStr.Length > 0 && !TryParseHours(hStr, out openH, out closeH))
                {
                    error = "invalid hours '" + hStr + "'";
                    return null;
                }
            }

            var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (cols.Length >= 9)
            {
                string eStr = cols[8].Trim();
                if (eStr.Length > 0)
                {
                    string[] pairs = eStr.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < pairs.Length; i++)
                    {
                        string pair = pairs[i].Trim();
                        int eq = pair.IndexOf('=');
                        if (eq <= 0 || eq == pair.Length - 1)
                        {
                            error = "invalid extra token '" + pair + "'";
                            return null;
                        }
                        string k = pair.Substring(0, eq).Trim();
                        string v = pair.Substring(eq + 1).Trim();
                        if (k.Equals("radius", StringComparison.OrdinalIgnoreCase))
                        {
                            float rv;
                            if (!float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out rv) || rv <= 0f || rv > 100f)
                            {
                                error = "invalid radius '" + v + "'";
                                return null;
                            }
                        }
                        extra[k] = v;
                    }
                }
            }

            return new Stop
            {
                Type = type,
                Id = id,
                X = x,
                Y = y,
                Z = z,
                Heading = heading,
                Flags = flags,
                OpenHour = openH,
                CloseHour = closeH,
                Extra = extra
            };
        }

        private static string StripComment(string line)
        {
            int idx = line.IndexOf(';');
            return idx >= 0 ? line.Substring(0, idx) : line;
        }

        private static bool TryParseType(string s, out StopType type)
        {
            switch (s.ToLowerInvariant())
            {
                case "restaurant": type = StopType.Restaurant; return true;
                case "home": type = StopType.Home; return true;
                case "business": type = StopType.Business; return true;
                case "taxidest": type = StopType.TaxiDest; return true;
                case "taxirank": type = StopType.TaxiRank; return true;
                case "truckdest": type = StopType.TruckDest; return true;
                case "base": type = StopType.Base; return true;
                case "depot": type = StopType.Depot; return true;
                default: type = StopType.Restaurant; return false;
            }
        }

        private static bool TryCoord(string raw, float min, float max, out float val)
        {
            if (float.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out val)
                && !float.IsNaN(val) && !float.IsInfinity(val) && val >= min && val <= max)
                return true;
            val = 0f;
            return false;
        }

        private static bool TryParseHours(string s, out int openH, out int closeH)
        {
            openH = 0; closeH = 24;
            int dash = s.IndexOf('-');
            if (dash <= 0 || dash >= s.Length - 1) return false;
            if (!int.TryParse(s.Substring(0, dash).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out openH)) return false;
            if (!int.TryParse(s.Substring(dash + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out closeH)) return false;
            return openH >= 0 && openH <= 24 && closeH >= 0 && closeH <= 24;
        }
    }
}
