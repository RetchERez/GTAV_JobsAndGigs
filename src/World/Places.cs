// Jobs & Gigs: place names for the player. stops.dat is in English, so other languages use the game's own
// district names, and the game's street name for homes ("Forum Drive House"). Shop and venue names stay as they are.
using GTA.Math;
using JobsAndGigs.Core;
using JobsAndGigs.Data;
using JobsAndGigs.Rules;

namespace JobsAndGigs.World
{
    public static class Places
    {
        public static string Name(Stop s)
        {
            if (s.Id == "base_garbage") return Lang.T("place.sanitation");
            if (s.Id == "base_tow") return Lang.T("place.impound");
            if (Lang.Current != "en" && s.Type == StopType.Home)
            {
                string street = GTA.World.GetStreetName(new Vector3(s.X, s.Y, s.Z));
                if (!string.IsNullOrEmpty(street)) return street;
            }
            return s.DisplayName;
        }

        /// <summary>Name for Lang.C: starts with the owner's colour code when a Fronts & Rivals crew holds the place.</summary>
        public static string Label(Stop s) { return PlaceColors.At(s.X, s.Y) + Name(s); }

        public static string Area(Stop s)
        {
            if (Lang.Current != "en" || s.AreaName.Length == 0)
            {
                string zone = GTA.World.GetZoneLocalizedName(new Vector3(s.X, s.Y, s.Z));
                if (!string.IsNullOrEmpty(zone)) return zone;
            }
            return s.AreaName.Length > 0 ? s.AreaName : Name(s);
        }
    }
}
