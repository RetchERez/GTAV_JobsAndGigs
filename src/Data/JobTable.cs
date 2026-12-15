// Jobs & Gigs: one row per job that starts from its own vehicle (ALL_JOBS_v1.0.md).
// Menus, stats, settings, bases and vehicle prompts are built from this table. Pure, unit-tested.
using System;
using JobsAndGigs.World;

namespace JobsAndGigs.Data
{
    public sealed class JobInfo
    {
        public DutyJob Job;
        public string Key;             // ini section, language keys and the flag of a recorded "base" stop
        public string[] Models;        // getting in one of these shows the start prompt
        public string[] BaseModels;    // ordinary vehicles: prompt only at the job's base
        public string[] StopIds;       // stops that can stand in for a recorded base (hospitals)
        public int Base, PerMile, PerStop, MaxTip; // pay defaults
        internal int[] Hashes, BaseHashes;

        /// <summary>The vehicle parked at the job's base.</summary>
        public string ParkedModel { get { return Models.Length > 0 ? Models[0] : BaseModels[0]; } }
    }

    public static class JobTable
    {
        private static readonly string[] None = new string[0];

        public static readonly string[] Hospitals = { "td_office_pillbox_med", "td_office_mount_zonah", "td_office_st_fiacre", "td_office_sandy_med", "rank_davis_med" };
        public static readonly string[] Garages = { "biz_lsc_burton", "biz_lsc_lsia", "biz_lsc_lamesa", "biz_harmony_lsc" };
        public static readonly string[] Banks = { "td_office_pacific_std", "td_office_fleeca_hawick", "td_office_fleeca_ocean", "td_office_blaine_bank", "td_office_lombank" };

        public static readonly JobInfo Trucking = Row(DutyJob.Trucking, "trucking", new[] { "phantom", "packer", "hauler" }, None, None, 0, 0, 0, 0);

        /// <summary>Jobs 4-12. Trucking keeps its own load menu and pay settings, so it isn't in this list.</summary>
        public static readonly JobInfo[] Work =
        {
            Row(DutyJob.Courier, "courier", new[] { "boxville2", "boxville4" }, new[] { "burrito", "burrito3", "speedo" }, None, 150, 25, 60, 20),
            Row(DutyJob.Tow, "tow", new[] { "towtruck", "towtruck2" }, None, None, 290, 100, 0, 0),
            Row(DutyJob.Paramedic, "paramedic", new[] { "ambulance" }, None, Hospitals, 200, 50, 0, 40),
            Row(DutyJob.Firefighter, "firefighter", new[] { "firetruk" }, None, None, 170, 40, 0, 40),
            Row(DutyJob.Bus, "bus", new[] { "bus", "coach", "airbus", "rentalbus" }, None, None, 95, 20, 45, 25),
            Row(DutyJob.Garbage, "garbage", new[] { "trash", "trash2" }, None, None, 150, 25, 45, 20),
            Row(DutyJob.CashTransit, "cash", new[] { "stockade" }, None, None, 500, 70, 0, 0),
            Row(DutyJob.Chauffeur, "chauffeur", new[] { "stretch" }, None, None, 200, 40, 75, 60),
            Row(DutyJob.Vigilante, "vigilante", new[] { "police", "police2", "police3", "police4", "policet", "sheriff", "sheriff2" }, None, None, 175, 0, 0, 0),
            Row(DutyJob.Mechanic, "mechanic", new[] { "utillitruck3", "utillitruck2", "utillitruck" }, None, Garages, 165, 40, 0, 35),
            Row(DutyJob.AirCargo, "aircargo", new[] { "cuban800", "mammatus", "velum", "velum2", "dodo", "duster" }, None, None, 200, 25, 50, 30),
            // Forklift Operator is out for now: loading the flatbed gets stuck. ForkliftJob.cs, its texts and its saved stats are kept. To bring it back, add
            // Row(DutyJob.Forklift, "forklift", None, new[] { "forklift" }, None, 90, 0, 42, 25) here, the job to CharacterSave.AllJobs and base_forklift to stops.dat.
            Row(DutyJob.PaperRoute, "paper", None, new[] { "cruiser", "bmx", "scorcher", "tribike", "tribike2", "tribike3" }, None, 50, 40, 12, 30)
        };

        private static JobInfo Row(DutyJob job, string key, string[] models, string[] baseModels, string[] stopIds, int b, int mile, int stop, int tip)
        {
            return new JobInfo
            {
                Job = job, Key = key, Models = models, BaseModels = baseModels, StopIds = stopIds,
                Base = b, PerMile = mile, PerStop = stop, MaxTip = tip,
                Hashes = HashAll(models), BaseHashes = HashAll(baseModels)
            };
        }

        private static int[] HashAll(string[] names)
        {
            var h = new int[names.Length];
            for (int i = 0; i < names.Length; i++) h[i] = Markers.Hash(names[i]);
            return h;
        }

        public static JobInfo Find(DutyJob job)
        {
            if (job == DutyJob.Trucking) return Trucking;
            for (int i = 0; i < Work.Length; i++) if (Work[i].Job == job) return Work[i];
            return null;
        }

        public static bool IsWork(DutyJob job) { return job != DutyJob.Trucking && Find(job) != null; }

        /// <summary>The job a vehicle model starts, or null. atBaseOnly is true for ordinary vans that count only at the base.</summary>
        public static JobInfo ForModel(int hash, out bool atBaseOnly)
        {
            atBaseOnly = false;
            if (Array.IndexOf(Trucking.Hashes, hash) >= 0) return Trucking;
            for (int i = 0; i < Work.Length; i++)
            {
                if (Array.IndexOf(Work[i].Hashes, hash) >= 0) return Work[i];
                if (Array.IndexOf(Work[i].BaseHashes, hash) >= 0) { atBaseOnly = true; return Work[i]; }
            }
            return null;
        }

        public static bool Drives(JobInfo info, int hash)
        {
            return info != null && (Array.IndexOf(info.Hashes, hash) >= 0 || Array.IndexOf(info.BaseHashes, hash) >= 0);
        }

        /// <summary>The recorded base nearest to a point, or a stand-in stop, or null when the job has none yet.</summary>
        public static Stop NearestBase(StopDb db, JobInfo info, float x, float y, bool sameTown = false)
        {
            if (db == null || info == null) return null;
            Stop best = null;
            float bestD = float.MaxValue;
            var bases = db.OfType(StopType.Base);
            for (int i = 0; i < bases.Count; i++)
            {
                if (!bases[i].HasFlag(info.Key) || sameTown && !Rules.Metro.Suits(x, y, bases[i])) continue;
                float d = bases[i].Distance2D(x, y);
                if (d < bestD) { bestD = d; best = bases[i]; }
            }
            return best ?? NearestOf(db, info.StopIds, x, y, sameTown);
        }

        public static Stop NearestOf(StopDb db, string[] ids, float x, float y, bool sameTown = false)
        {
            Stop best = null;
            float bestD = float.MaxValue;
            for (int i = 0; db != null && i < ids.Length; i++)
            {
                Stop s = db.ById(ids[i]);
                if (s == null || sameTown && !Rules.Metro.Suits(x, y, s)) continue;
                float d = s.Distance2D(x, y);
                if (d < bestD) { bestD = d; best = s; }
            }
            return best;
        }
    }
}
