// Jobs & Gigs: which places make sense for which job. A VIP isn't dropped at a scrapyard, a bus doesn't serve a trailhead,
// and nobody collects cash from a news desk. Pure, unit-tested against the shipped stops.dat.
using System;
using System.Collections.Generic;
using JobsAndGigs.Data;

namespace JobsAndGigs.Rules
{
    public static class StopFit
    {
        private static readonly HashSet<string> NoCash = Set(
            "biz_fridgit_office", "biz_pisswasser_office", "biz_bagco_office", "biz_plaza_arirang", "biz_lifeinvader", "biz_weazel_news",
            "biz_lombank_west", "biz_weazel_plaza_biz");

        private static readonly HashSet<string> ByPumps = Set(
            "home_harmony_joshua_01", "home_rt68_chaparral_01", "home_chumash_north_01", "biz_harmony_lsc");

        private static readonly HashSet<string> NoBus = Set(
            "td_lsia_arrivals", "td_sandy_airfield", "td_mckenzie_field", "td_vespucci_heli", "td_hotel_tongva_resort",
            "td_beach_palomino", "td_beach_alamo_marina", "td_beach_paleto_cove", "td_office_murrieta_oil",
            "td_office_port_authority", "td_land_la_puerta_scrap", "td_land_cypress_range",
            "td_land_redwood_track", "td_land_rancho_towers",
            "td_beach_ferris_wheel", "td_beach_vespucci_gym", "td_beach_vespucci_north", "td_beach_vespucci_skate"); // on the pier, the sand or a dock

        // Where a VIP would be staying, and where they would want to go.
        private static readonly HashSet<string> VipStay = Set(
            "td_hotel_richman", "td_hotel_opium_nights", "td_hotel_banner", "td_hotel_pegasus",
            "td_hotel_chumash_inn", "td_lsia_departures", "td_vespucci_heli",
            "home_tinsel_towers", "home_eclipse_towers", "home_integrity_way_01");
        private static readonly string[] VipHomes = { "home_rockford_", "home_richman_", "home_vw_whispymound", "home_vw_wildoats", "home_vw_normandy",
            "home_vw_hillcrest", "home_vw_stilt", "home_vw_madwayne", "home_vw_acejones", "home_vw_kimble" };
        private static readonly HashSet<string> VipVisit = Set(
            "td_hotel_tongva_resort", "td_club_cockatoos", "td_club_hornbills", "td_club_bahamamamas", "td_club_tequilala", "td_club_vanilla",
            "td_club_split_sides", "td_bar_singletons", "td_bar_eclipse_lounge", "td_beach_golf_club",
            "td_beach_galileo_park", "td_office_lifeinvader", "td_office_weazel_plaza", "td_office_city_hall", "td_office_courthouse", "td_land_oriental_theater", "td_land_mazebank_arena", "td_land_rockford_plaza",
            "td_land_portola_shops", "biz_ponsonbys_rockford", "biz_ponsonbys_burton", "biz_pdm_dealership");

        private static HashSet<string> Set(params string[] ids) { return new HashSet<string>(ids, StringComparer.Ordinal); }

        public static bool Cash(Stop s) { return !NoCash.Contains(s.Id); }

        public static bool VipHome(Stop s)
        {
            if (VipStay.Contains(s.Id)) return true;
            for (int i = 0; i < VipHomes.Length; i++) if (s.Id.StartsWith(VipHomes[i], StringComparison.Ordinal)) return true;
            return false;
        }

        public static bool VipPlace(Stop s) { return VipVisit.Contains(s.Id); }

        /// <summary>Public places only; bars and clubs have no bus stop of their own.</summary>
        public static bool Bus(Stop s) { return !s.HasFlag("bar") && !s.HasFlag("club") && !NoBus.Contains(s.Id); }

        public static bool AirportTerminal(Stop s) { return s.Id == "td_lsia_departures" || s.Id == "td_lsia_greenwich" || s.Id == "td_lsia_metro"; }
        public static bool AirportRun(Stop s) { return Bus(s) && !s.HasFlag("airport") && (s.HasFlag("hotel") || s.HasFlag("landmark")); }

        private const float HillTops = 140f;

        /// <summary>Food goes anywhere in Los Santos, short of the winding roads at the top of the Vinewood Hills.</summary>
        public static bool Food(Stop s) { return Metro.City(s.X, s.Y) && s.Z <= HillTops; }

        /// <summary>Nobody takes a ride to a scrapyard or an oil field.</summary>
        public static bool Ride(Stop s) { return Metro.City(s.X, s.Y) && s.Id != "td_land_la_puerta_scrap" && s.Id != "td_office_murrieta_oil"; }

        /// <summary>A house with its own front door, not the lobby of an apartment building.</summary>
        public static bool House(Stop s) { return s.Type == StopType.Home && !s.HasFlag("nodoorped"); }

        /// <summary>People don't call an ambulance to a hospital.</summary>
        public static bool Patient(Stop s) { return Array.IndexOf(JobTable.Hospitals, s.Id) < 0 && !s.HasFlag("airport"); }

        /// <summary>Open yards in Blaine County with room for a falling crate. Not between the power station's chimneys.</summary>
        public static bool AirDrop(Stop s) { return s.Y > 1500f && (s.HasFlag("flatbed") || s.HasFlag("logs")); }

        /// <summary>No fires next to fuel pumps.</summary>
        public static bool Fire(Stop s) { return !ByPumps.Contains(s.Id) && s.Id.IndexOf("_ltd", StringComparison.Ordinal) < 0; }

        /// <summary>At least 300 m from every place in the list, so a trip there is a real trip.</summary>
        public static bool FarFrom(StopDb db, string[] ids, Stop s)
        {
            Stop near = JobTable.NearestOf(db, ids, s.X, s.Y);
            return near == null || near.Distance2D(s.X, s.Y) >= 300f;
        }

        /// <summary>A car that broke down at the garage needs no tow truck.</summary>
        public static bool Tow(Stop s) { return Array.IndexOf(JobTable.Garages, s.Id) < 0 && s.Id.IndexOf("_lsc", StringComparison.Ordinal) < 0; }

        /// <summary>Puts the stops from index keep onwards in driving order, always taking the nearest one next, so a round doesn't zigzag.</summary>
        public static void InOrder(List<Stop> route, int keep, float x, float y)
        {
            if (keep > 0 && keep <= route.Count) { x = route[keep - 1].X; y = route[keep - 1].Y; }
            for (int i = keep; i < route.Count - 1; i++)
            {
                int best = i;
                for (int j = i + 1; j < route.Count; j++)
                    if (route[j].Distance2D(x, y) < route[best].Distance2D(x, y)) best = j;
                Stop t = route[best];
                route[best] = route[i];
                route[i] = t;
                x = t.X;
                y = t.Y;
            }
        }
    }
}
