// Jobs & Gigs: what counts as "not free roam". Never runs in a story mission, Strangers & Freaks,
// Rockstar's own odd jobs (taxi, towing, trafficking, bail bonds, hunting, rampages, property missions),
// minigames, heists, friend activities, or Director Mode.
// Pure: no game calls, unit-tested.
using System.Collections.Generic;

namespace JobsAndGigs.Core
{
    public static class FreeRoamRules
    {
        /// <summary>Blocking game scripts (design 6.1). Always-on controllers and launchers
        /// (controller_taxi, taxilauncher, hunting_ambient, etc.) are intentionally excluded, and so is
        /// golf_ai_foursome: those are the other golfers, there whenever you drive past the course.</summary>
        public static readonly string[] Blocking = Build();

        private static string[] Build()
        {
            var list = new List<string>();
            // Story missions
            list.AddRange(new[] { "prologue1", "armenian1", "armenian2", "armenian3", "franklin0", "franklin1", "franklin2", "lamar1",
                "family1", "family2", "family3", "family4", "family5", "family6", "michael1", "michael2", "michael3", "michael4",
                "trevor1", "trevor2", "trevor3", "trevor4", "fbi1", "fbi2", "fbi3", "fbi4_intro", "fbi4", "fbi5a",
                "chinese1", "chinese2", "exile1", "exile2", "exile3", "martin1", "solomon1", "solomon2", "solomon3", "lester1",
                "carsteal1", "carsteal2", "carsteal3", "carsteal4", "finale_intro", "finale_heist1", "finale_heist2_intro",
                "finale_heist2a", "finale_heist2b", "finalea", "finaleb", "finalec1", "finalec2", "finale_choice", "finale_credits",
                "selling_short_1", "selling_short_2" });
            // Heists
            list.AddRange(new[] { "jewelry_setup1", "jewelry_prep1a", "jewelry_prep1b", "jewelry_prep2a", "jewelry_heist",
                "docks_setup", "docks_prep1", "docks_prep2b", "docks_heista", "docks_heistb",
                "rural_bank_setup", "rural_bank_prep1", "rural_bank_heist",
                "agency_prep1", "agency_heist1", "agency_heist2", "agency_heist3a", "agency_heist3b",
                "fbi4_prep1", "fbi4_prep2", "fbi4_prep3", "fbi4_prep4", "fbi4_prep5",
                "finale_heist_prepa", "finale_heist_prepb", "finale_heist_prepc", "finale_heist_prepd" });
            // Strangers and Freaks, Lester's assassinations, bail bonds, hunting
            list.AddRange(new[] { "abigail1", "abigail2", "barry1", "barry2", "barry3", "barry3a", "barry3c", "barry4", "dreyfuss1",
                "epsilon1", "epsilon2", "epsilon3", "epsilon4", "epsilon5", "epsilon6", "epsilon7", "epsilon8",
                "extreme1", "extreme2", "extreme3", "extreme4", "fanatic1", "fanatic2", "fanatic3", "hao1", "hunting1", "hunting2",
                "josh1", "josh2", "josh3", "josh4", "maude1", "minute1", "minute2", "minute3", "mrsphilips1", "mrsphilips2",
                "nigel1", "nigel1a", "nigel1b", "nigel1c", "nigel1d", "nigel2", "nigel3", "omega1", "omega2",
                "paparazzo1", "paparazzo2", "paparazzo3", "paparazzo3a", "paparazzo3b", "paparazzo4",
                "tonya1", "tonya2", "tonya3", "tonya4", "tonya5", "thelastone",
                "bailbond1", "bailbond2", "bailbond3", "bailbond4",
                "assassin_bus", "assassin_construction", "assassin_hooker", "assassin_multi", "assassin_valet",
                "me_amanda1", "me_jimmy1", "me_tracey1" });
            // Rockstar's own odd jobs: taxi, private fares, towing, trafficking, property missions, rampages
            list.AddRange(new[] { "taxiservice", "taxitutorial", "taxi_procedural", "taxi_clowncar", "taxi_cutyouin", "taxi_deadline",
                "taxi_followcar", "taxi_gotyounow", "taxi_gotyourback", "taxi_needexcitement", "taxi_takeiteasy", "taxi_taketobest",
                "towing", "traffick_air", "traffick_ground",
                "pm_defend", "pm_delivery", "pm_gang_attack", "pm_plane_promotion", "pm_recover_stolen",
                "rampage1", "rampage2", "rampage3", "rampage4", "rampage5" });
            // Minigames and activities
            list.AddRange(new[] { "golf", "tennis", "darts", "yoga",
                "triathlonsp", "offroad_races", "country_race", "stunt_plane_races", "pilot_school", "range_modern",
                "bj", "friendactivity" });
            // Director Mode
            list.Add("director_mode");
            return list.ToArray();
        }

        /// <summary>Playable protagonist model names in index order: 0=michael, 1=franklin, 2=trevor.</summary>
        public static readonly string[] Protagonists = { "player_zero", "player_one", "player_two" };

        /// <summary>Save file keys corresponding to Protagonists.</summary>
        public static readonly string[] CharacterKeys = { "michael", "franklin", "trevor" };
    }
}
