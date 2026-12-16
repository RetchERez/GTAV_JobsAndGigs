// Jobs & Gigs: crash-safe per-character save service (save_michael.json, save_franklin.json, save_trevor.json).
//   1. Write .tmp and flush to disk.
//   2. Rotate backups: bak2 -> bak3, bak1 -> bak2.
//   3. File.Replace(tmp, main, bak1) atomically swaps the live save.
// Load tries main, then bak1..bak3. Corrupt main files are moved aside so good backups survive.
// Pure: no game calls, unit-tested.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;

namespace JobsAndGigs.Data
{
    public sealed class SaveService
    {
        public sealed class LoadResult
        {
            public CharacterSave Save;
            /// <summary>"save_franklin.json", "save_franklin.bak1".. , "new", or "locked".</summary>
            public string Source;
            /// <summary>True when a save existed on disk but could not be read, so a backup or fresh save was used.</summary>
            public bool Recovered;
        }

        private readonly string _dir;
        private readonly Action<string> _log;
        private readonly HashSet<string> _locked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public SaveService(string directory, Action<string> log)
        {
            _dir = directory;
            _log = log ?? (s => { });
        }

        public string DirectoryPath { get { return _dir; } }

        public static string NormalizeCharacter(string character)
        {
            if (string.IsNullOrEmpty(character)) return "franklin";
            string c = character.Trim().ToLowerInvariant();
            if (c == "michael" || c == "franklin" || c == "trevor") return c;
            return "franklin";
        }

        public string MainFileName(string character) { return "save_" + NormalizeCharacter(character) + ".json"; }
        public string MainPath(string character) { return Path.Combine(_dir, MainFileName(character)); }
        public string TempPath(string character) { return Path.Combine(_dir, "save_" + NormalizeCharacter(character) + ".tmp"); }
        public string BackupFileName(string character, int i) { return "save_" + NormalizeCharacter(character) + ".bak" + i; }
        public string BackupPath(string character, int i) { return Path.Combine(_dir, BackupFileName(character, i)); }

        public bool IsLocked(string character) { return _locked.Contains(NormalizeCharacter(character)); }

        public void Save(CharacterSave state)
        {
            if (state == null) return;
            string who = NormalizeCharacter(state.Character);
            if (IsLocked(who)) return;

            Directory.CreateDirectory(_dir);
            state.Character = who;
            state.EnsureDefaults(who);
            Sanitize(state);
            state.SaveCount++;

            string main = MainPath(who);
            string tmp = TempPath(who);

            var ser = new DataContractJsonSerializer(typeof(CharacterSave));
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                ser.WriteObject(fs, state);
                fs.Flush(true);
            }

            if (File.Exists(BackupPath(who, 2))) File.Copy(BackupPath(who, 2), BackupPath(who, 3), true);
            if (File.Exists(BackupPath(who, 1))) File.Copy(BackupPath(who, 1), BackupPath(who, 2), true);

            if (File.Exists(main))
            {
                try { File.Replace(tmp, main, BackupPath(who, 1), true); }
                catch (IOException ex)
                {
                    // File.Replace can fail in a synced folder (OneDrive): plain copies do the same job, just not in one step.
                    _log("Save: File.Replace failed (" + ex.Message + "), copying instead");
                    File.Copy(main, BackupPath(who, 1), true);
                    File.Copy(tmp, main, true);
                    File.Delete(tmp);
                }
            }
            else
            {
                File.Move(tmp, main);
            }
        }

        /// <summary>Strip NaN/Infinity so JSON serialization can never fail or produce an unreadable file.</summary>
        public static void Sanitize(CharacterSave s)
        {
            if (s == null) return;
            for (int i = 0; i < CharacterSave.AllJobs.Length; i++) SanitizeJob(s.ForJob(CharacterSave.AllJobs[i]));
            if (s.CashBanUntil < 0) s.CashBanUntil = 0;
        }

        private static void SanitizeJob(JobStats j)
        {
            if (j == null) return;
            if (double.IsNaN(j.LongestRun) || double.IsInfinity(j.LongestRun) || j.LongestRun < 0) j.LongestRun = 0;
            if (j.Earned < 0) j.Earned = 0;
            if (j.BestPay < 0) j.BestPay = 0;
            if (j.RatingHistory != null)
            {
                for (int i = 0; i < j.RatingHistory.Count; i++)
                {
                    if (j.RatingHistory[i] < 1) j.RatingHistory[i] = 1;
                    if (j.RatingHistory[i] > 5) j.RatingHistory[i] = 5;
                }
                while (j.RatingHistory.Count > JobStats.MaxRatingHistory) j.RatingHistory.RemoveAt(0);
            }
        }

        public LoadResult Load(string character)
        {
            string who = NormalizeCharacter(character);
            string mainName = MainFileName(who);
            string[] names =
            {
                mainName,
                BackupFileName(who, 1),
                BackupFileName(who, 2),
                BackupFileName(who, 3)
            };

            bool hadFile = false;
            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];
                string path = Path.Combine(_dir, name);
                if (!File.Exists(path)) continue;
                hadFile = true;
                try
                {
                    CharacterSave s = Read(path);
                    if (s == null) throw new InvalidDataException("empty file");
                    if (!Migrations.Upgrade(s))
                    {
                        _log("Save " + name + " is version " + s.Version + ", newer than this mod (" +
                             CharacterSave.CurrentVersion + "). Saving is locked for " + who + ".");
                        _locked.Add(who);
                        return new LoadResult { Save = NewSave(who), Source = "locked" };
                    }
                    s.EnsureDefaults(who);
                    Sanitize(s);
                    if (name != mainName) _log("Loaded " + who + " save from backup " + name);
                    return new LoadResult { Save = s, Source = name, Recovered = name != mainName };
                }
                catch (Exception ex)
                {
                    _log("Save " + name + " could not be read (" + ex.GetType().Name + ": " + ex.Message + ")");
                    if (name == mainName) MoveAside(who, path);
                }
            }

            if (hadFile) _log("No save or backup could be read for " + who + ": starting fresh (unreadable files kept)");
            return new LoadResult { Save = NewSave(who), Source = "new", Recovered = hadFile };
        }

        /// <summary>Copies each character's saves and the language choice from an older folder name. A character that
        /// already has any save in the new folder is left alone, and the old files are never changed. Returns files copied.</summary>
        public static int ImportOldSaves(string oldDir, string newDir)
        {
            if (!Directory.Exists(oldDir)) return 0;
            int copied = 0;
            string[] who = { "michael", "franklin", "trevor" };
            for (int i = 0; i < who.Length; i++)
            {
                if (Directory.GetFiles(newDir, "save_" + who[i] + ".*").Length > 0) continue;
                string[] files = Directory.GetFiles(oldDir, "save_" + who[i] + ".*");
                for (int j = 0; j < files.Length; j++)
                {
                    if (files[j].EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                    File.Copy(files[j], Path.Combine(newDir, Path.GetFileName(files[j])), false);
                    copied++;
                }
            }
            string lang = Path.Combine(oldDir, "language.txt");
            string newLang = Path.Combine(newDir, "language.txt");
            if (File.Exists(lang) && !File.Exists(newLang)) { File.Copy(lang, newLang, false); copied++; }
            return copied;
        }

        public static CharacterSave NewSave(string character)
        {
            string who = NormalizeCharacter(character);
            var s = new CharacterSave
            {
                Character = who,
                CreatedUtc = DateTime.UtcNow.ToString("o"),
                RngState = Core.Rng.NewState()
            };
            s.EnsureDefaults(who);
            return s;
        }

        private static CharacterSave Read(string path)
        {
            var ser = new DataContractJsonSerializer(typeof(CharacterSave));
            using (var fs = File.OpenRead(path)) return (CharacterSave)ser.ReadObject(fs);
        }

        private void MoveAside(string who, string path)
        {
            try
            {
                string dest = Path.Combine(_dir, "save_" + who + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json");
                File.Move(path, dest);
                _log("Moved unreadable save to " + Path.GetFileName(dest));
            }
            catch (Exception ex)
            {
                _log("Could not move unreadable save aside: " + ex.Message);
            }
        }
    }
}
