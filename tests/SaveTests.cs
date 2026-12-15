using System;
using System.IO;
using JobsAndGigs.Data;

static class SaveTests
{
    public static void Run()
    {
        T.Section("SaveService");

        string dir = Path.Combine(Path.GetTempPath(), "jg_savetest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var logs = new System.Collections.Generic.List<string>();
            var svc = new SaveService(dir, logs.Add);

            // Fresh load creates new save with 4.0 starter rating.
            SaveService.LoadResult r0 = svc.Load("franklin");
            T.Equal("fresh load source", r0.Source, "new");
            T.True("fresh load not recovered", !r0.Recovered);
            T.Equal("character key", r0.Save.Character, "franklin");
            T.Check("starter delivery rating 4.0", r0.Save.Delivery.AverageRating(), 4.0, 0.001);

            // Populate stats, rating history (>50 ratings trims to 50), today counters, settings.
            CharacterSave s = r0.Save;
            s.Delivery.Completed = 12;
            s.Delivery.Earned = 1850;
            s.Delivery.BestPay = 240;
            s.Delivery.LongestRun = 4.6;
            for (int i = 0; i < 60; i++) s.Delivery.AddRating(i < 10 ? 1 : 5);
            T.Check("rating history capped at 50", s.Delivery.RatingHistory.Count, 50, 0);
            T.Check("oldest 10 ones evicted -> avg 5.0", s.Delivery.AverageRating(), 5.0, 0.001);

            s.TruckLoadsByType.Tanker = 3;
            s.TruckLoadsByType.Container = 2;
            s.TruckLoadsByType.Flatbed = 1;
            s.RefreshToday("2026-12-09");
            s.TodayJobs = 4;
            s.TodayEarned = 611;
            s.TodayRatingSum = 18;
            s.TodayRatingCount = 4;
            s.Settings.JobBars = false;
            s.Settings.AutoAccept = true;

            // Round trip + separate per-character files.
            svc.Save(s);
            T.True("save_franklin.json exists", File.Exists(svc.MainPath("franklin")));
            T.True("save_michael.json not touched", !File.Exists(svc.MainPath("michael")));

            SaveService.LoadResult r1 = svc.Load("franklin");
            T.Equal("round trip source", r1.Source, "save_franklin.json");
            T.Check("round trip Completed", r1.Save.Delivery.Completed, 12, 0);
            T.Check("round trip Earned", r1.Save.Delivery.Earned, 1850, 0);
            T.Check("round trip LongestRun", r1.Save.Delivery.LongestRun, 4.6, 0.01);
            T.Check("round trip Tanker count", r1.Save.TruckLoadsByType.Tanker, 3, 0);
            T.Check("round trip TodayEarned", r1.Save.TodayEarned, 611, 0);
            T.Check("round trip TodayAvgRating", r1.Save.TodayAverageRating(), 4.5, 0.01);
            T.True("round trip Settings.JobBars false", r1.Save.Settings.JobBars == false);
            T.True("round trip Settings.AutoAccept true", r1.Save.Settings.AutoAccept == true);

            // New day resets today counters.
            T.True("RefreshToday resets on new day", r1.Save.RefreshToday("2026-12-10"));
            T.Check("TodayEarned reset to 0", r1.Save.TodayEarned, 0, 0);
            T.Check("TodayJobs reset to 0", r1.Save.TodayJobs, 0, 0);

            // Multiple saves rotate bak1, bak2, bak3.
            r1.Save.Taxi.Completed = 1; svc.Save(r1.Save);
            r1.Save.Taxi.Completed = 2; svc.Save(r1.Save);
            r1.Save.Taxi.Completed = 3; svc.Save(r1.Save);
            T.True("bak1 exists", File.Exists(svc.BackupPath("franklin", 1)));
            T.True("bak2 exists", File.Exists(svc.BackupPath("franklin", 2)));
            T.True("bak3 exists", File.Exists(svc.BackupPath("franklin", 3)));

            // Corrupt main save -> moved aside, recovered from bak1.
            File.WriteAllText(svc.MainPath("franklin"), "{ broken json");
            SaveService.LoadResult recovered = svc.Load("franklin");
            T.Equal("recovered from bak1", recovered.Source, "save_franklin.bak1");
            T.True("recovered flag set", recovered.Recovered);
            T.Check("recovered Taxi.Completed from bak1", recovered.Save.Taxi.Completed, 2, 0);
            T.True("corrupt file moved aside", Directory.GetFiles(dir, "save_franklin.corrupt-*.json").Length == 1);

            // NaN / Infinity sanitized before write.
            recovered.Save.Delivery.LongestRun = double.NaN;
            recovered.Save.Taxi.LongestRun = double.PositiveInfinity;
            svc.Save(recovered.Save);
            SaveService.LoadResult clean = svc.Load("franklin");
            T.Check("NaN sanitized to 0", clean.Save.Delivery.LongestRun, 0, 0.001);
            T.Check("Infinity sanitized to 0", clean.Save.Taxi.LongestRun, 0, 0.001);

            // Future schema version locks saving for that character without overwriting disk.
            CharacterSave trevorFuture = SaveService.NewSave("trevor");
            trevorFuture.Version = CharacterSave.CurrentVersion + 10;
            svc.Save(trevorFuture);
            string beforeLock = File.ReadAllText(svc.MainPath("trevor"));

            SaveService.LoadResult locked = svc.Load("trevor");
            T.Equal("future version locked", locked.Source, "locked");
            T.True("IsLocked true for trevor", svc.IsLocked("trevor"));
            T.True("IsLocked false for franklin", !svc.IsLocked("franklin"));
            locked.Save.Trucking.Completed = 99;
            svc.Save(locked.Save);
            T.Equal("locked file untouched on disk", File.ReadAllText(svc.MainPath("trevor")), beforeLock);

            // Rename import: old-folder saves come over once, and never replace a save already in the new folder.
            string oldDir = Path.Combine(dir, "old"), newDir = Path.Combine(dir, "new");
            Directory.CreateDirectory(oldDir); Directory.CreateDirectory(newDir);
            var oldSvc = new SaveService(oldDir, null);
            CharacterSave of = SaveService.NewSave("franklin"); of.Delivery.Completed = 7; oldSvc.Save(of); oldSvc.Save(of);
            CharacterSave om = SaveService.NewSave("michael"); om.Delivery.Completed = 5; oldSvc.Save(om);
            File.WriteAllText(Path.Combine(oldDir, "language.txt"), "fr");
            var newSvc = new SaveService(newDir, null);
            CharacterSave nm = SaveService.NewSave("michael"); nm.Delivery.Completed = 1; newSvc.Save(nm);
            T.Check("import copies franklin save, backup and language", SaveService.ImportOldSaves(oldDir, newDir), 3, 0);
            T.Check("imported stats readable", newSvc.Load("franklin").Save.Delivery.Completed, 7, 0);
            T.Check("existing michael save kept", newSvc.Load("michael").Save.Delivery.Completed, 1, 0);
            T.Check("second import copies nothing", SaveService.ImportOldSaves(oldDir, newDir), 0, 0);
            T.True("old files still there", File.Exists(oldSvc.MainPath("franklin")));
            T.Check("missing old folder is fine", SaveService.ImportOldSaves(Path.Combine(dir, "nope"), newDir), 0, 0);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}
