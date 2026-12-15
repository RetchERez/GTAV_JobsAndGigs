// Jobs & Gigs: the colour of the crew that owns a place, shared by Fronts & Rivals as "x,y,~o~;x,y,~g~" (doors of owned
// fronts). Without that mod, or for a place nobody owns, the answer is "" and the name is only bold. Pure, unit-tested.
using System;
using System.Globalization;

namespace JobsAndGigs.Rules
{
    public static class PlaceColors
    {
        public const string Key = "FrontsAndRivals.PlaceColors";
        public const float Near = 15f; // the same building; the closest neighbour in stops.dat is 21 m from a front's door

        public static string At(float x, float y) { return At(AppDomain.CurrentDomain.GetData(Key) as string, x, y); }

        public static string At(string shared, float x, float y)
        {
            if (string.IsNullOrEmpty(shared)) return "";
            string best = "";
            double nearest = Near * Near;
            foreach (string entry in shared.Split(';'))
            {
                string[] p = entry.Split(',');
                float fx, fy;
                if (p.Length != 3 || p[2].Length != 3 || p[2][0] != '~' || p[2][2] != '~' || p[2] == "~s~"
                    || !float.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out fx)
                    || !float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out fy)) continue;
                double d = (fx - x) * (double)(fx - x) + (fy - y) * (double)(fy - y);
                if (d > nearest) continue;
                nearest = d;
                best = p[2];
            }
            return best;
        }
    }
}
