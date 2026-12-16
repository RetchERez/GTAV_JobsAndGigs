// Jobs & Gigs: the single SHVDN Script class that wires all systems together.
// M1: pause gate, scheduler, config, log, per-character crash-safe save, entity registry + orphan sweep,
// Jobs phone contact + LemonUI menu (duty on/off, Today, Stats, Settings), and dev tools + M1 tests.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using JobsAndGigs.Data;
#if DEVTOOLS
using JobsAndGigs.Dev;
#endif
using JobsAndGigs.Jobs;
using JobsAndGigs.Rules;
using JobsAndGigs.UI;
using JobsAndGigs.World;

namespace JobsAndGigs.Core
{
    public sealed class Main : Script
    {
        public const string ModVersion = "1.1.0";

        private readonly Config _config;
        private readonly Scheduler _scheduler;
        private readonly Registry _registry = new Registry();
        private readonly Notifier _notifier = new Notifier();
        private readonly Blips _blips = new Blips();
        private readonly JobBars _bars = new JobBars();
        private readonly StopPicker _picker = new StopPicker();
        private readonly LoadBoard _loadBoard = new LoadBoard();
        private readonly Interact _interact = new Interact();
        private readonly VehicleStart _vehicleStart = new VehicleStart();
        private readonly SaveService _saves;
        private StopDb _stops;
        private readonly JobContext _jobCtx;
        private readonly JobRunner _runner;
        private readonly DutyDispatcher _dispatcher;
        private readonly JobsMenu _menu;
        private readonly LoadMenu _loadMenu;
#if DEVTOOLS
        private readonly DevTools _dev;
#endif
        private readonly object _phone; // PhoneContact held as object so a missing iFruitAddon2.dll can't break Main
        private readonly Keys _menuKey = Keys.None;
#if DEVTOOLS
        private readonly Keys _recordKey = Keys.None;
#endif
        private readonly FailureWindow _tickFailures = new FailureWindow();
        private readonly Stopwatch _tickWatch = new Stopwatch();

        private readonly string _dataDir;
        private readonly string _saveDir;
        private readonly string _langDir;

        private CharacterSave _save;
#if DEVTOOLS
        private CharacterSave _realSave; // kept aside while the in-game test plays with a copy
#endif
        private Rng _rng;
        private string _activeChar;
        private DutyJob _duty = DutyJob.None;
        private bool _cabPaused;
        private bool _crewsKeepPeace; // last logged
        private bool _besideFronts; // Fronts & Rivals is installed
        private int _shiftJobs;
        private int _shiftEarned;
        private int _cleanStreak;

        private PauseReason _gate = PauseReason.PlayerNotPlaying;
        private bool _gateKnown;
        private bool _started;
        private bool _shutDown;
        private bool _saveFailTold;

        public Main()
        {
            _dataDir = Path.Combine(BaseDirectory, "JobsAndGigs");
            Log.Init(_dataDir);
            Log.Write("==== Jobs & Gigs " + ModVersion + " loading");

            _config = Config.Load(Path.Combine(BaseDirectory, "JobsAndGigs.ini"), Log.Write);
            _langDir = Path.Combine(_dataDir, "lang");
            LoadLanguage();

            if (!_config.Enabled)
            {
                Log.Write("Enabled=false in JobsAndGigs.ini. Doing nothing.");
                _shutDown = true;
                return;
            }

            string lemon = Path.Combine(BaseDirectory, "LemonUI.SHVDN3.dll");
            if (!File.Exists(lemon))
            {
                Log.Write("LemonUI.SHVDN3.dll is missing from scripts\\. Jobs & Gigs needs LemonUI (SHVDN3) and is switching off.");
                _shutDown = true;
                bool told = false;
                Tick += (s, a) => { if (!told && !Game.IsLoading) { told = true; GTA.UI.Notification.Show(Lang.T("main.noLemon")); } };
                return;
            }
            try
            {
                Version lv = System.Reflection.AssemblyName.GetAssemblyName(lemon).Version;
                if (lv < new Version(2, 2))
                    Log.Write("WARNING: LemonUI " + lv + " is older than 2.2; menus may misbehave.");
            }
            catch (Exception ex) { Log.Error("LemonUI version", ex); }

            Interval = 0; // every frame; Scheduler paces the work
            _saveDir = ResolveSaveFolder(_dataDir);
            UseLanguage(null); // language.txt next to saves wins over JobsAndGigs.ini
            _saves = new SaveService(_saveDir, Log.Write);
            _scheduler = new Scheduler(OnSystemFailure);

            StopLoader.LoadResult stopRes = StopLoader.LoadFile(Path.Combine(_dataDir, "stops.dat"));
            _stops = stopRes.Db;
            MarkRivalSpots();
            Log.Write("Stops: loaded " + stopRes.LoadedCount + " stops (" + stopRes.Errors.Count + " errors)");
            for (int i = 0; i < stopRes.Errors.Count && i < 10; i++) Log.Write("Stops error: " + stopRes.Errors[i]);

            _jobCtx = new JobContext
            {
                Config = _config,
                GetSave = () => _save,
                GetRng = () => _rng,
                Registry = _registry,
                Stops = _stops,
                Picker = _picker,
                Blips = _blips,
                Notifier = _notifier,
                Bars = _bars,
                AutoAcceptEnabled = EffectiveAutoAccept,
                StreetHailsEnabled = EffectiveStreetHails,
                JobBarsEnabled = EffectiveJobBars,
                GetCleanStreak = () => _cleanStreak,
                PayPlayer = PayActiveProtagonist,
                RecordJobEnd = RecordJobEnd,
                PutOffDuty = PutOffDutyAfterIgnores,
                EndDuty = () => { SetDuty(DutyJob.None); _menu.SyncDutyRows(); }
            };
            _runner = new JobRunner(_jobCtx);
            _dispatcher = new DutyDispatcher(_jobCtx, _runner);

            Tips.Save = () => _save;
            Tips.Enabled = () => EffectiveTips();
            Tips.KeysText = KeysTip;
            Sounds.Enabled = () => true;
            Speech.Enabled = EffectiveNpcVoices;

            _menu = new JobsMenu(
                _config,
                () => _save,
                () => _duty,
                SetDuty,
                FindWork,
                SaveNow,
                () => _runner.IsActive,
                () => _runner.GetStatusLine(),
                () => _runner.CancelByPlayer(),
                LanguageChoice,
                UseLanguage,
                () => SettingsChanged(),
                ShareSetting,
                GameLanguage());
            _loadMenu = new LoadMenu(_menu.Pool, StartTruckingLoad);

            try
            {
                _phone = PhoneHost.TryCreate(AnswerPhone);
                Log.Write("Phone contact \"Jobs\" added");
            }
            catch (Exception ex)
            {
                _phone = null;
                Log.Write("Phone contact unavailable (is iFruitAddon2 installed?): " + ex.GetType().Name + ": " + ex.Message);
            }

            if (!string.IsNullOrEmpty(_config.MenuKey) && !_config.MenuKey.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                Keys parsed;
                if (Enum.TryParse(_config.MenuKey, true, out parsed))
                {
                    _menuKey = parsed;
                    Log.Write("Menu hotkey: " + parsed);
                }
                else
                {
                    Log.Write("Config: MenuKey '" + _config.MenuKey + "' is not a valid key name; disabled");
                }
            }

            // Always a way in: if iFruitAddon2 is missing, no MenuKey is set, and MenuButton is off,
            // enable J and the RB + D-pad Down controller shortcut so Jobs is never unreachable.
            if (_phone == null && _menuKey == Keys.None && !_config.MenuButton)
            {
                _menuKey = Keys.J;
                _config.MenuButton = true;
                Log.Write("No phone contact and no MenuKey: enabled fallback MenuKey J and MenuButton (RB + D-pad Down) so Jobs can still be opened.");
            }

#if DEVTOOLS
            if (_config.DevTools)
            {
                _dev = new DevTools(_dataDir, _registry, _runner, _jobCtx, _dispatcher, ReloadStopsLive, OpenPortLoadMenu, () => _gate, () => _activeChar ?? "none", TestMode,
                    j => { SetDuty(j); _menu.SyncDutyRows(); }, () => _duty);
                _menu.AttachDevMenu(_dev.Menu, _dev.More);
                _dev.ShowMenu = on => { if (on) _menu.Open(); else _menu.HideAll(); };

                if (!string.IsNullOrEmpty(_config.RecordKey) && !_config.RecordKey.Equals("None", StringComparison.OrdinalIgnoreCase))
                {
                    Keys parsedRec;
                    if (Enum.TryParse(_config.RecordKey, true, out parsedRec))
                        _recordKey = parsedRec;
                }
                Log.Write("DevTools enabled: open via Jobs > Dev Tools (quick stop record key: " + _recordKey + ")");
            }
#endif

            // Register subsystems on the Scheduler (UI runs while paused so menus never freeze).
            _scheduler.Add("Notifier", "notifications", 0, () => _notifier.Update(), runWhilePaused: true);
            _scheduler.Add("Menu", "the Jobs menu", 0, () => _menu.Process(), runWhilePaused: true);
            _scheduler.Add("JobBars", "job info bars", 0, () => _bars.Process(EffectiveJobBars(), _gate == PauseReason.None, _menu.IsOpen), runWhilePaused: true);
            if (_phone != null)
                _scheduler.Add("Phone", "the Jobs phone contact", 0, () => PhoneHost.Update(_phone), runWhilePaused: true);
            _scheduler.Add("Shard", "the job done message", 0, () => Shard.Update(_gate == PauseReason.None), runWhilePaused: true);
            _scheduler.Add("Input", "controls and tips", 0, InputTick);
            _scheduler.Add("Duty", "job offers and street hails", 0, () => _dispatcher.Update(_duty, _cabPaused));
            _scheduler.Add("JobRunner", "active job", 0, () => _runner.Update());
            _scheduler.Add("SwitchLock", "no character switch during a job", 0, SwitchLockTick); // not while paused: story missions need the switch
            _scheduler.Add("Interact", "world walk-ups", 0, InteractTick);
            _scheduler.Add("VehicleStart", "vehicle job starts", 0, VehicleStartTick);
            _scheduler.Add("Character", "character and duty checks", 500, CharacterTick);
            _scheduler.Add("Outfit", "work outfits", 500, OutfitTick, runWhilePaused: true);
#if DEVTOOLS
            if (_dev != null)
                _scheduler.Add("DevTools", "dev tools", 0, () => _dev.Update());
            if (_dev != null)
            {
                _scheduler.OnSlow = (name, ms) => Log.Write("Slow frame: " + name + " took " + ms.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " ms");
                _scheduler.Add("FullTest", "the full test", 0, () => _dev.WatchPause(_gate != PauseReason.None), runWhilePaused: true);
            }
#endif

            KeyDown += OnKeyDown;
            Tick += OnTick;
            Aborted += OnAborted;
        }

        private string LanguageSetting()
        {
            try
            {
                string f = _saveDir != null ? Path.Combine(_saveDir, "language.txt") : null;
                if (f != null && File.Exists(f)) { string v = File.ReadAllText(f).Trim(); if (v.Length > 0) return v; }
            }
            catch (Exception ex) { Log.Error("Language file", ex); }
            return _config.Language;
        }

        private string LanguageChoice()
        {
            string s = LanguageSetting();
            return string.IsNullOrEmpty(s) ? "auto" : s;
        }

        private void UseLanguage(string setting)
        {
            try
            {
                if (setting != null && _saveDir != null) File.WriteAllText(Path.Combine(_saveDir, "language.txt"), setting);
                int gameLang = GameLanguage();
                string code = Lang.Resolve(setting ?? LanguageSetting(), gameLang);
                if (Lang.NeedsGameFont(code) && code != Lang.CodeForGame(gameLang))
                {
                    Log.Write("Language: " + code + " only shows when the game itself runs in it; using English");
                    code = "en";
                }
                Lang.Load(_langDir, code, Log.Write);
                if (setting != null)
                {
                    if (_phone != null) PhoneHost.Rename(_phone);
                    if (_menu != null) _menu.RefreshLanguage();
                    if (_loadMenu != null) _loadMenu.RefreshLanguage();
                    if (_started)
                    {
                        _interact.ClearStartBlips();
                        _interact.RefreshStartBlips(_stops, EffectiveShowStartBlips(), _duty == DutyJob.None && !_runner.IsActive, _config);
                    }
                }
            }
            catch (Exception ex) { Log.Error("Language", ex); }
        }

        private static int GameLanguage()
        {
            try { return (int)Game.Language; }
            catch (Exception ex) { Log.Error("Game language", ex); return 0; }
        }

        /// <summary>First tip without the phone contact: the keys that open Jobs instead.</summary>
        private string KeysTip()
        {
            string keys = MenuKeysText();
            return keys == null ? Lang.T("ui.tips.jobs") : Lang.T("ui.tips.jobsKeys", "keys", keys);
        }

        /// <summary>The key and/or controller buttons that open Jobs, or null when only the phone does.</summary>
        private string MenuKeysText()
        {
            const string pad = "RB + D-pad Down";
            string key = _menuKey != Keys.None ? _menuKey.ToString() : null;
            return key != null && _config.MenuButton ? Lang.T("ui.keys.or", "a", key, "b", pad)
                : key ?? (_config.MenuButton ? pad : null);
        }

        /// <summary>One line in the feed when the mod has loaded, once per run of the game (not again after a script reload),
        /// saying how to open it, as script mods conventionally do.</summary>
        private void LoadedNote()
        {
            string mark = Path.Combine(_dataDir, "session.txt");
            string stamp;
            try { stamp = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture); }
            catch (Exception ex) { Log.Error("Game start time", ex); return; }
            try
            {
                if (File.Exists(mark) && File.ReadAllText(mark).Trim() == stamp) return;
                File.WriteAllText(mark, stamp);
            }
            catch (Exception ex) { Log.Error("Session mark", ex); }
            string keys = MenuKeysText();
            string text = _phone != null ? Lang.T("main.loaded")
                : keys != null ? Lang.T("main.loadedKeys", "keys", keys) : Lang.T("main.loaded");
            Notifier.PostLine(text);
        }

        /// <summary>A setting changed in the menu is the same for all three characters, not only the one playing.</summary>
        private void ShareSetting(Action<SavedSettings> apply)
        {
            if (_saves == null || apply == null) return;
#if DEVTOOLS
            if (_realSave != null) return;
#endif
            for (int i = 0; i < FreeRoamRules.CharacterKeys.Length; i++)
            {
                string who = FreeRoamRules.CharacterKeys[i];
                if (who == _activeChar) continue;
                try
                {
                    SaveService.LoadResult other = _saves.Load(who);
                    if (other.Recovered || other.Source == "locked" || other.Save == null) continue;
                    if (other.Save.Settings == null) other.Save.Settings = new SavedSettings();
                    apply(other.Save.Settings);
                    _saves.Save(other.Save);
                }
                catch (Exception ex) { Log.Error("Share setting with " + who, ex); }
            }
        }

        private void LoadLanguage()
        {
            UseLanguage(null);
        }

        /// <summary>Saves live in Documents\Jobs & Gigs so reinstalling GTA V never wipes stats,
        /// with automatic copy-over and fallback to scripts\JobsAndGigs\ (same pattern as F&R).</summary>
        private static string ResolveSaveFolder(string fallbackDir)
        {
            try
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (string.IsNullOrEmpty(docs)) return fallbackDir;
                string dir = Path.Combine(docs, "Jobs & Gigs");
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, "write-check.tmp");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);

                if (Directory.Exists(fallbackDir))
                {
                    string[] legacy = Directory.GetFiles(fallbackDir, "save_*");
                    for (int i = 0; i < legacy.Length; i++)
                    {
                        string dest = Path.Combine(dir, Path.GetFileName(legacy[i]));
                        if (!File.Exists(dest)) File.Copy(legacy[i], dest, false);
                    }
                }
                // Stats from before the rename (the mod was called Honest Work until 2026-12-13).
                int imported = SaveService.ImportOldSaves(Path.Combine(docs, "Honest Work"), dir);
                if (imported > 0) Log.Write("Saves: copied " + imported + " files from Documents\\Honest Work");
                Log.Write("Saves: " + dir);
                return dir;
            }
            catch (Exception ex)
            {
                Log.Error("Save folder in Documents (using " + fallbackDir + " instead)", ex);
                return fallbackDir;
            }
        }

        private bool EffectiveTips()
        {
            if (_save != null && _save.Settings != null && _save.Settings.Tips.HasValue)
                return _save.Settings.Tips.Value;
            return _config.Tips;
        }

        private bool EffectiveAutoAccept()
        {
            if (_save != null && _save.Settings != null && _save.Settings.AutoAccept.HasValue)
                return _save.Settings.AutoAccept.Value;
            return _config.AutoAccept;
        }

        private bool EffectiveStreetHails()
        {
            if (_save != null && _save.Settings != null && _save.Settings.StreetHails.HasValue)
                return _save.Settings.StreetHails.Value;
            return _config.StreetHails;
        }

        private bool EffectiveJobBars()
        {
            if (_save != null && _save.Settings != null && _save.Settings.JobBars.HasValue)
                return _save.Settings.JobBars.Value;
            return _config.JobBars;
        }

        private bool EffectiveShowStartBlips()
        {
            if (_save != null && _save.Settings != null && _save.Settings.ShowStartBlips.HasValue)
                return _save.Settings.ShowStartBlips.Value;
            return _config.ShowStartBlips;
        }

        private bool EffectiveNpcVoices()
        {
            if (_save != null && _save.Settings != null && _save.Settings.NpcVoices.HasValue)
                return _save.Settings.NpcVoices.Value;
            return _config.NpcVoices;
        }

        private bool EffectiveVehiclePrompts()
        {
            if (_save != null && _save.Settings != null && _save.Settings.VehiclePrompts.HasValue)
                return _save.Settings.VehiclePrompts.Value;
            return _config.VehiclePrompts;
        }

        private bool EffectiveWorkOutfits()
        {
            if (_save != null && _save.Settings != null && _save.Settings.WorkOutfits.HasValue)
                return _save.Settings.WorkOutfits.Value;
            return _config.WorkOutfits;
        }

        private void SettingsChanged()
        {
            _menu.SyncDutyRows();
            _interact.ClearStartBlips();
            _interact.RefreshStartBlips(_stops, EffectiveShowStartBlips(), _duty == DutyJob.None && !_runner.IsActive, _config);
        }

        /// <summary>Also runs while a mission has paused the mod, so nobody ends up in a cutscene in their work clothes.</summary>
        private void OutfitTick()
        {
            if (_save == null || PauseGate.ProtagonistKey(Game.Player.Character) != _activeChar) return;
            // A character switch takes the uniform off the one being left, so they aren't seen in it later.
            bool open = _gate == PauseReason.None,
                story = _gate == PauseReason.Mission || _gate == PauseReason.SideJob || _gate == PauseReason.CharacterSwitch;
            if (!open && !story) return;
            DutyJob work = story ? DutyJob.None : _duty;
            if (open && _runner.IsActive && _runner.CurrentJob != null) work = _runner.CurrentJob.Kind; // trucking has no shift of its own
            if (WorkOutfit.Update(_save, work, EffectiveWorkOutfits(), open)) SaveNow();
        }

        /// <summary>With Fronts & Rivals installed, no job sends the player on foot to a front held by an armed crew.</summary>
        private void MarkRivalSpots()
        {
            try
            {
                var spots = RivalSpots.Load(BaseDirectory);
                _besideFronts = spots.Count > 0;
                if (_besideFronts) Log.Write("Fronts & Rivals found: " + RivalSpots.Mark(_stops, spots) + " stops are next to its fronts");
            }
            catch (Exception ex) { Log.Error("RivalSpots", ex); }
        }

        private void ReloadStopsLive()
        {
            StopLoader.LoadResult res = StopLoader.LoadFile(Path.Combine(_dataDir, "stops.dat"));
            _stops = res.Db;
            MarkRivalSpots();
            _jobCtx.Stops = _stops;
            _interact.ClearStartBlips();
            Log.Write("Reloaded stops.dat: " + res.LoadedCount + " stops (" + res.Errors.Count + " errors)");
            Notifier.Post("CHAR_DEFAULT", "Dev Tools", "Stops Reloaded",
                "Loaded " + res.LoadedCount + " stops (" + res.Errors.Count + " errors).");
        }

        private void OpenPortLoadMenu()
        {
            Vector3 office = _interact.DepotOfficePos(_stops);
            int hour = GTA.World.CurrentTimeOfDay.Hours;
            _loadBoard.RefreshIfNeeded(_stops, office.X, office.Y, hour, _config, _rng);

#if DEVTOOLS
            // In DevTools mode before M3 stops exist, offer 3 sample county/city test loads so Trucking can be tested right away.
            if (_loadBoard.Current.Count == 0 && _config.DevTools)
            {
                var tempDb = new StopDb();
                var s1 = new Stop { Type = StopType.TruckDest, Id = "dev_sandy", X = 1702f, Y = 3765f, Z = 34f, Flags = new[] { "tanker" } };
                s1.Extra["name"] = "Sandy Shores Fuel (Test)";
                var s2 = new Stop { Type = StopType.TruckDest, Id = "dev_murrieta", X = 1135f, Y = -1308f, Z = 34f, Flags = new[] { "container" } };
                s2.Extra["name"] = "Murrieta Heights Yard (Test)";
                var s3 = new Stop { Type = StopType.TruckDest, Id = "dev_grapeseed", X = 2110f, Y = 4790f, Z = 41f, Flags = new[] { "flatbed" } };
                s3.Extra["name"] = "Grapeseed Farm (Test)";
                tempDb.Add(s1); tempDb.Add(s2); tempDb.Add(s3);
                _loadBoard.RefreshIfNeeded(tempDb, office.X, office.Y, hour, _config, _rng, force: true);
            }
#endif

            _loadMenu.OpenWithLoads(_loadBoard.Current);
        }

        private void StartTruckingLoad(TruckLoadOffer offer)
        {
            if (offer == null) return;
            if (_duty != DutyJob.None)
            {
                SetDuty(DutyJob.None);
                _menu.SyncDutyRows();
            }
            Vector3 truckPos, trailerPos;
            float truckH, trailerH;
            _interact.GetDepotSpawns(_stops, out truckPos, out truckH, out trailerPos, out trailerH);
            ClearOurWaypoint();
#if DEVTOOLS
            var job = new TruckingJob(offer, truckPos, truckH, trailerPos, trailerH, _config.DevTools);
#else
            var job = new TruckingJob(offer, truckPos, truckH, trailerPos, trailerH, false);
#endif
            _runner.Start(job, skipOffer: true);
            _interact.RefreshStartBlips(_stops, EffectiveShowStartBlips(), false, _config);
        }

        private void InteractTick()
        {
            _interact.UpdateWalkUps(_stops, _config, _duty, _runner.IsActive, _menu.IsOpen,
                OpenPortLoadMenu, () => SetDuty(DutyJob.Taxi), StartWalkUpDelivery);
        }

        private void VehicleStartTick()
        {
            bool busy = _runner.IsActive || _menu.IsOpen;
            _vehicleStart.UpdatePrompt(_jobCtx, EffectiveVehiclePrompts(), _duty, busy, StartFromVehicle);
            _vehicleStart.UpdateParked(_jobCtx, _runner.IsActive, _duty == DutyJob.None);
            WaypointToParked();
        }

        // The waypoint Find Work set, so it can follow the parked vehicle and go away once the shift starts.
        // A waypoint the player set themselves is never touched.
        private Vector3 _ourWaypoint;
        private bool _ourWaypointSet, _waypointOnVehicle;

        private void SetOurWaypoint(float x, float y)
        {
            Function.Call(Hash.SET_NEW_WAYPOINT, x, y);
            _ourWaypoint = new Vector3(x, y, 0f);
            _ourWaypointSet = true;
            _waypointOnVehicle = false;
        }

        private bool OurWaypointActive()
        {
            if (!_ourWaypointSet) return false;
            if (Function.Call<bool>(Hash.IS_WAYPOINT_ACTIVE))
            {
                int blip = Function.Call<int>(Hash.GET_FIRST_BLIP_INFO_ID, 8);
                Vector3 at = Function.Call<Vector3>(Hash.GET_BLIP_INFO_ID_COORD, blip);
                float dx = at.X - _ourWaypoint.X, dy = at.Y - _ourWaypoint.Y;
                if (dx * dx + dy * dy < 100f) return true;
            }
            _ourWaypointSet = false; // reached, removed, or replaced by the player's own
            return false;
        }

        private void ClearOurWaypoint()
        {
            if (OurWaypointActive()) Function.Call(Hash.SET_WAYPOINT_OFF);
            _ourWaypointSet = false;
        }

        /// <summary>Once the base's vehicle is parked, the waypoint moves from the recorded base onto the vehicle itself.</summary>
        private void WaypointToParked()
        {
            if (!_ourWaypointSet || _waypointOnVehicle) return;
            Vehicle parked = _vehicleStart.Parked;
            Stop at = _vehicleStart.ParkedBase;
            if (parked == null || !parked.Exists() || at == null || at.Distance2D(_ourWaypoint.X, _ourWaypoint.Y) > 5f) return;
            if (!OurWaypointActive()) return;
            Vector3 v = parked.Position;
            SetOurWaypoint(v.X, v.Y);
            _waypointOnVehicle = true;
        }

        private void StartFromVehicle(DutyJob job)
        {
            if (job == DutyJob.Trucking) { OpenPortLoadMenu(); return; }
            SetDuty(job);
            _menu.SyncDutyRows();
        }

        /// <summary>The Jobs contact answered: the menu in free roam, otherwise a line saying why not.</summary>
        private void AnswerPhone()
        {
            if (_gate == PauseReason.None) _menu.Open();
            else if (_gate == PauseReason.Mission || _gate == PauseReason.SideJob) UI.Help.Show(Lang.T("ui.phone.mission"));
            else UI.Help.Show(Lang.T("ui.phone.busy"));
        }

        /// <summary>Jobs > Find work: a GPS route to where the vehicle is kept, or a hint when that place isn't recorded.</summary>
        private void FindWork(DutyJob job)
        {
            JobInfo info = JobTable.Find(job);
            Vehicle driven;
            if (info != null && _duty != job && !_runner.IsActive && Game.Player.WantedLevel == 0 && VehicleStart.DrivenJob(_stops, out driven) == info)
            {
                StartFromVehicle(job); // already sitting in its vehicle: start the shift
                return;
            }
            if (job == DutyJob.Trucking) { RouteToPortDepot(); return; }
            if (info == null) return;
            Vector3 p = Game.Player.Character.Position;
            Stop at = JobTable.NearestBase(_stops, info, p.X, p.Y);
            if (at != null) SetOurWaypoint(at.X, at.Y);
            string text = Lang.T("job." + info.Key + ".desc");
            if (at != null) text = Lang.T("work.find.route") + " " + text;
            Notifier.Post("CHAR_DEFAULT", DutyBrand(job), Lang.T("duty.subject.status"), text);
            Log.Write("Find work: " + job + (at != null ? " -> " + at.Id : " (no base recorded)"));
        }

        private static string DutyBrand(DutyJob job)
        {
            if (job == DutyJob.Delivery) return Lang.T("brand.delivery");
            if (job == DutyJob.Taxi) return Lang.T("brand.taxi");
            JobInfo info = JobTable.Find(job);
            return info != null ? Lang.T("job." + info.Key + ".name") : Lang.T("brand.mod");
        }

        private void StartWalkUpDelivery(Stop restaurant)
        {
            if (restaurant == null) return;
            if (_duty != DutyJob.Delivery)
            {
                SetDuty(DutyJob.Delivery);
                _menu.SyncDutyRows();
            }
            DeliveryJob job = _dispatcher.TryBuildDeliveryFromRestaurant(restaurant, onFoot: true);
            if (job != null)
            {
                ClearOurWaypoint();
                _runner.Start(job, skipOffer: true);
                _interact.RefreshStartBlips(_stops, EffectiveShowStartBlips(), false, _config);
            }
        }

        private void PayActiveProtagonist(int amount)
        {
            if (amount <= 0) return;
            if (PauseGate.ProtagonistKey(Game.Player.Character) == null) return;
            Game.Player.Money = PayRules.AddCashClamped(Game.Player.Money, amount);
        }

        private void RecordJobEnd(DutyJob kind, JobState finalState, JobResult res)
        {
            if (_save == null) return;
            RefreshTodayStamp();
            _interact.RefreshStartBlips(_stops, EffectiveShowStartBlips(), _duty == DutyJob.None && !_runner.IsActive, _config);
            JobStats st = _save.ForJob(kind);
            if (st != null)
            {
                bool completed = finalState == JobState.Done && !res.NotCompleted;
                if (completed) st.Completed++;
                else if (res.NotCompleted) _cleanStreak = 0;
                else if (finalState == JobState.Failed) st.Failed++;
                else if (finalState == JobState.Interrupted) st.Interrupted++;

                if (res.Total > 0)
                {
                    st.Earned += res.Total;
                    if (res.Total > st.BestPay) st.BestPay = res.Total;
                    _save.TodayEarned += res.Total;
                    _shiftEarned += res.Total;
                }
                if (completed)
                {
                    _save.TodayJobs++;
                    _shiftJobs++;
                    _cleanStreak++;
                    if (res.Miles > st.LongestRun) st.LongestRun = res.Miles;
                }
                else if (finalState == JobState.Failed)
                {
                    _cleanStreak = 0;
                }
                if (kind == DutyJob.Trucking && finalState == JobState.Done)
                {
                    // Offer optional +$100 return bonus if player used a depot semi truck (even if they just stepped out).
                    Ped ped = Game.Player.Character;
                    Vehicle cur = ped != null && ped.Exists() ? (ped.CurrentVehicle ?? ped.LastVehicle) : null;
                    // The job released the truck already, which gave it an ordinary plate, so the Registry is asked as well.
                    if (cur != null && cur.Exists() && (Markers.IsModPlate(cur.Mods.LicensePlate) || _registry.WasReleased(cur)))
                        _dispatcher.WatchDepotTruckReturn(cur, _interact.DepotOfficePos(_stops));
                }
                if (res.Stars >= 1 && res.Stars <= 5)
                {
                    st.AddRating(res.Stars);
                    _save.TodayRatingSum += res.Stars;
                    _save.TodayRatingCount++;
                }
            }
            SaveNow();
        }

        private void PutOffDutyAfterIgnores(string brand)
        {
            if (_duty == DutyJob.None) return;
            _duty = DutyJob.None;
            _cabPaused = false;
            _shiftJobs = 0;
            _shiftEarned = 0;
            _menu.SyncDutyRows();
            Notifier.Post("CHAR_DEFAULT", brand, Lang.T("duty.subject.status"), Lang.T("job.duty.autoOff"));
            SaveNow();
        }

        private void LogVersions()
        {
            try
            {
                ProcessModule exe = Process.GetCurrentProcess().MainModule;
                Log.Write("Game: " + exe.ModuleName + " " + exe.FileVersionInfo.FileVersion + " (SHVDN enum: " + Game.Version + ")");
            }
            catch (Exception ex) { Log.Write("Game version: unknown (" + ex.Message + ")"); }
            try
            {
                var shvdn = typeof(Script).Assembly;
                string file = FileVersionInfo.GetVersionInfo(shvdn.Location).FileVersion;
                Log.Write("SHVDN API " + shvdn.GetName().Version + ", file version " + file);
            }
            catch (Exception ex) { Log.Write("SHVDN version: unknown (" + ex.Message + ")"); }
            Log.Write("Scripts folder: " + BaseDirectory);
        }

        private void WarnIfInstalledTwice()
        {
            string dir = BaseDirectory;
            for (string d = dir; d != null; d = Path.GetDirectoryName(d))
                if (string.Equals(Path.GetFileName(d), "scripts", StringComparison.OrdinalIgnoreCase)) { dir = d; break; }
            string[] copies = Directory.GetFiles(dir, "JobsAndGigs*.dll", SearchOption.AllDirectories);
            string[] oldName = Directory.GetFiles(dir, "HonestWork*.dll", SearchOption.AllDirectories); // same mod before the rename
            if (oldName.Length > 0)
            {
                int had = copies.Length;
                Array.Resize(ref copies, had + oldName.Length);
                oldName.CopyTo(copies, had);
            }
            if (copies.Length <= 1) return;
            Log.Write("WARNING: Jobs & Gigs is installed more than once: " + string.Join(" | ", copies));
            GTA.UI.Notification.Show(Lang.T("main.installedTwice"));
        }

        private void Start()
        {
            _started = true;
            LogVersions();
            try { _registry.EnsureGroups(); } catch (Exception ex) { Log.Error("EnsureGroups", ex); }
            try { Registry.SweepOrphans(); } catch (Exception ex) { Log.Error("SweepOrphans", ex); }
            try { WarnIfInstalledTwice(); } catch (Exception ex) { Log.Error("Install check", ex); }

            string who = PauseGate.ProtagonistKey(Game.Player.Character);
            if (who != null) LoadCharacterSave(who);
            Tips.Show(_phone != null ? Tip.Jobs : Tip.Keys); // without iFruitAddon2 there's no Jobs contact, so the keys are the way in
            LoadedNote();
        }

        private void LoadCharacterSave(string characterKey)
        {
            if (characterKey == _activeChar && _save != null) return;

            // Save the outgoing character and end duty on character switch (design 6.1).
            if (_save != null)
            {
                if (_duty != DutyJob.None)
                {
                    Log.Write("Character switch: ending " + _duty + " duty for " + _activeChar);
                    _duty = DutyJob.None;
                    _cabPaused = false;
                    _shiftJobs = 0;
                    _shiftEarned = 0;
                }
                SaveNow();
            }

            // A shift belongs to the character who worked it.
            _shiftJobs = 0;
            _shiftEarned = 0;
            _cleanStreak = 0;
            VigilanteJob.ResetStreak();
            _activeChar = characterKey;
            SaveService.LoadResult loaded;
            try { loaded = _saves.Load(characterKey); }
            catch (Exception ex)
            {
                Log.Error("Load " + characterKey, ex);
                loaded = new SaveService.LoadResult { Save = SaveService.NewSave(characterKey), Source = "new" };
            }

            _save = loaded.Save;
            _save.ModVersion = ModVersion;
            _rng = new Rng(_save.RngState);
            RefreshTodayStamp();
            _interact.RefreshStartBlips(_stops, EffectiveShowStartBlips(), _duty == DutyJob.None && !_runner.IsActive, _config);

            Log.Write("Loaded save for " + characterKey + " from " + loaded.Source + " (save #" + _save.SaveCount + ")");
            if (loaded.Recovered)
            {
                GTA.UI.Notification.Show(loaded.Source == "new"
                    ? Lang.T("main.save.unreadableNew", "dir", _saveDir)
                    : Lang.T("main.save.unreadableBackup", "file", loaded.Source));
            }
            if (_saves.IsLocked(characterKey))
                GTA.UI.Notification.Show(Lang.T("main.save.locked"));

            _menu.SyncDutyRows();
        }

        private void RefreshTodayStamp()
        {
            if (_save == null) return;
            try
            {
                string stamp = GTA.World.CurrentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                _save.RefreshToday(stamp);
            }
            catch { }
        }

        private void SetDuty(DutyJob next)
        {
            if (next == _duty) return;
            DutyJob prev = _duty;

            // Cancel any active job that belongs to the previous duty before switching or going off duty.
            if (_runner.IsActive && (next == DutyJob.None || _runner.CurrentJob == null || _runner.CurrentJob.Kind != next))
                _runner.CancelByPlayer();

            if (prev != DutyJob.None)
            {
                PostShiftSummary(prev);
                _shiftJobs = 0;
                _shiftEarned = 0;
                _cleanStreak = 0;
                _cabPaused = false;
            }

            _duty = next;
            VigilanteJob.ResetStreak();
            if (next != DutyJob.None) ClearOurWaypoint(); // it led here; the job sets its own route
            if (next == DutyJob.Delivery)
            {
                Log.Write("Duty: Delivery ON (" + _activeChar + ")");
                Notifier.Post("CHAR_DEFAULT", Lang.T("brand.delivery"), Lang.T("duty.subject.status"), Lang.T("duty.delivery.on"));
            }
            else if (next == DutyJob.Taxi)
            {
                Log.Write("Duty: Taxi ON (" + _activeChar + ")");
                Notifier.Post("CHAR_DEFAULT", Lang.T("brand.taxi"), Lang.T("duty.subject.status"), Lang.T("duty.taxi.on"));
            }
            else if (next != DutyJob.None)
            {
                Log.Write("Duty: " + next + " ON (" + _activeChar + ")");
                Notifier.Post("CHAR_DEFAULT", DutyBrand(next), Lang.T("duty.subject.status"), Lang.T("duty.work.on"));
            }
            else
            {
                Log.Write("Duty: OFF (" + _activeChar + ")");
            }

            _interact.RefreshStartBlips(_stops, EffectiveShowStartBlips(), _duty == DutyJob.None && !_runner.IsActive, _config);
            SaveNow();
        }

        /// <summary>A story mission, side job, Director Mode or character switch ends the shift, as Rockstar's own odd jobs do.
        /// The summary waits until free roam is back.</summary>
        private void EndDutyForPause(PauseReason gate)
        {
            if (_duty == DutyJob.None) return;
            DutyJob prev = _duty;
            Log.Write("Duty: OFF for " + gate + " (" + _activeChar + ")");
            PostShiftSummary(prev, true);
            _duty = DutyJob.None;
            _cabPaused = false;
            _shiftJobs = 0;
            _shiftEarned = 0;
            _cleanStreak = 0;
            VigilanteJob.ResetStreak();
            _menu.SyncDutyRows();
            SaveNow();
        }

        private void PostShiftSummary(DutyJob ended, bool queued = false)
        {
            string brand = DutyBrand(ended);
            string prefix = ended == DutyJob.Delivery ? "duty.delivery" : ended == DutyJob.Taxi ? "duty.taxi" : "duty.work";
            string emptyKey = prefix + ".offEmpty";
            string fullKey = prefix + ".off";

            string subject, text;
            if (_shiftJobs <= 0)
            {
                subject = Lang.T("duty.subject.status");
                text = Lang.T(emptyKey);
            }
            else
            {
                JobStats st = _save != null ? _save.ForJob(ended) : null;
                string rating = (st != null ? st.AverageRating() : JobStats.DefaultRating).ToString("0.0", CultureInfo.InvariantCulture);
                subject = Lang.T("duty.subject.shift");
                text = Lang.C(fullKey, "jobs", _shiftJobs, "earned", _shiftEarned.ToString("N0", CultureInfo.InvariantCulture), "rating", rating);
            }
            if (queued) _notifier.Send(NoteKind.Summary, "CHAR_DEFAULT", brand, subject, text); // held until the pause is over
            else Notifier.Post("CHAR_DEFAULT", brand, subject, text);
        }

        private void RouteToPortDepot()
        {
            Vector3 office = _interact.DepotOfficePos(_stops);
            SetOurWaypoint(office.X, office.Y);
            Notifier.Post("CHAR_DEFAULT", Lang.T("brand.trucking"), Lang.T("duty.subject.status"), Lang.T("duty.trucking.route"));
            Log.Write("Trucking: waypoint set to Port of Los Santos depot");
        }

        private void InputTick()
        {
            Buttons.Track();
            Tips.Update();
            UI.Help.Update();
            // RB + D-pad Left opens the Office of Fronts & Rivals, so ours closes, as with O.
            if (_besideFronts && _menu.IsOpen && Game.LastInputMethod == InputMethod.GamePad
                && Game.IsControlPressed(GTA.Control.FrontendLeft) && Game.IsControlPressed(GTA.Control.FrontendRb)) _menu.HideAll();
            if (!_config.MenuButton) return;
            // Controller shortcut (off by default): RB + D-pad Down. Avoids F&R's RB + D-pad Left and Back/View.
            if (Game.LastInputMethod != InputMethod.GamePad) return;
            bool down = Game.IsControlPressed(GTA.Control.FrontendDown);
            bool rb = Game.IsControlPressed(GTA.Control.FrontendRb);
            // RB is also cover and D-pad Down also the character wheel, so either one held keeps the other's game action quiet.
            if (down) Game.DisableControlThisFrame(GTA.Control.Cover);
            if (rb) Game.DisableControlThisFrame(GTA.Control.CharacterWheel);
            if (down && rb && (Game.IsControlJustPressed(GTA.Control.FrontendDown) || Game.IsControlJustPressed(GTA.Control.FrontendRb)))
                _menu.Toggle();
        }

        private static readonly GTA.Control[] SwitchControls =
        {
            GTA.Control.CharacterWheel, GTA.Control.SelectCharacterMichael, GTA.Control.SelectCharacterFranklin,
            GTA.Control.SelectCharacterTrevor, GTA.Control.SelectCharacterMultiplayer
        };
        private int _switchHeldSince, _switchHintAt;

        /// <summary>A job belongs to the character who took it, so switching waits until it's finished or cancelled. An offer doesn't count yet.</summary>
        private void SwitchLockTick()
        {
            if (!_runner.IsActive || _runner.State == JobState.Offered) { _switchHeldSince = 0; return; }
            bool held = false;
            for (int i = 0; i < SwitchControls.Length; i++)
            {
                Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, (int)SwitchControls[i], true);
                if (Function.Call<bool>(Hash.IS_DISABLED_CONTROL_PRESSED, 0, (int)SwitchControls[i])) held = true;
            }
            int now = Game.GameTime;
            if (!held || _menu.IsOpen) { _switchHeldSince = 0; return; }
            if (_switchHeldSince == 0) _switchHeldSince = now;
            if (now - _switchHeldSince < 200 || _switchHintAt != 0 && now - _switchHintAt < 6000) return; // D-pad Down is tapped for other things too
            _switchHintAt = now;
            UI.Help.Show(Lang.T("job.warn.noSwitch"));
        }

        private void CharacterTick()
        {
            bool peace = WorkSignal.CrewsKeepPeace;
            if (peace != _crewsKeepPeace)
            {
                _crewsKeepPeace = peace;
                Log.Write("Fronts & Rivals crews leave workers alone: " + (peace ? "yes, jobs use every stop" : "no, jobs avoid its fronts"));
            }
            _registry.Prune();
            Ped ped = Game.Player.Character;
            string who = PauseGate.ProtagonistKey(ped);
            if (who != null && who != _activeChar)
                LoadCharacterSave(who);

            RefreshTodayStamp();
            _interact.RefreshStartBlips(_stops, EffectiveShowStartBlips(), _duty == DutyJob.None && !_runner.IsActive, _config);

            // Design 6.1: rideshare duty pauses while inside a vanilla taxi model.
            if (_duty == DutyJob.Taxi)
            {
                bool inCab = PauseGate.IsInVanillaTaxi(ped);
                if (inCab && !_cabPaused)
                {
                    _cabPaused = true;
                    Log.Write("Taxi duty paused: player entered a vanilla taxi");
                    _notifier.Send(NoteKind.Status, "CHAR_DEFAULT", Lang.T("brand.taxi"),
                        Lang.T("duty.subject.status"), Lang.T("duty.taxi.pausedCab"));
                    Tips.Show(Tip.Cab);
                }
                else if (!inCab && _cabPaused)
                {
                    _cabPaused = false;
                    Log.Write("Taxi duty resumed: player left the vanilla taxi");
                }
            }
            else
            {
                _cabPaused = false;
            }
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (_shutDown) return;
#if DEVTOOLS
            if (_dev != null) _tickWatch.Restart();
#endif
            try
            {
                PauseReason gate = PauseGate.Check();
                if (gate == PauseReason.Online) { ShutDownForOnline(); return; }

                WorkSignal.Update(_runner.AtWork, Game.GameTime);
                if (!_gateKnown || gate != _gate)
                {
                    Log.Write("Pause gate: " + (_gateKnown ? _gate.ToString() : "start") + " -> " + gate
                              + (gate == PauseReason.SideJob && PauseGate.LastScript != null ? " (" + PauseGate.LastScript + ")" : ""));
                    if (gate != PauseReason.None && _menu.IsOpen) _menu.HideAll();
                    _runner.OnPauseGateChanged(gate);
                    if (PauseGate.ClearsWorld(gate)) ClearWorld("gate " + gate, gate);
                    if (gate == PauseReason.CharacterSwitch || gate == PauseReason.Mission || gate == PauseReason.SideJob
                        || gate == PauseReason.DirectorMode)
                        EndDutyForPause(gate);
                    _gate = gate;
                    _gateKnown = true;
                }

                bool open = gate == PauseReason.None;
                _notifier.Hold = !open;
                if (open && !_started) Start();
                _scheduler.Update(Game.GameTime, open);
            }
            catch (Exception ex)
            {
                Log.Error("OnTick", ex);
                if (_tickFailures.Record(Game.GameTime))
                {
                    Log.Write("OnTick failed 3 times in 60 s. Jobs & Gigs is switching itself off.");
                    ClearSignals();
                    ClearWorld("tick failures");
                    _shutDown = true;
                    GTA.UI.Notification.Show(Lang.T("main.paused"));
                }
            }
#if DEVTOOLS
            finally
            {
                if (_dev != null)
                {
                    _tickWatch.Stop();
                    _dev.RecordTickCost(_tickWatch.Elapsed.TotalMilliseconds);
                }
            }
#endif
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (_shutDown || _gate != PauseReason.None) return;
            try
            {
                // O opens the Office of Fronts & Rivals; two menus at once would both take the arrow keys.
                if (_besideFronts && e.KeyCode == Keys.O && _menu.IsOpen) _menu.HideAll();
                if (_menuKey != Keys.None && e.KeyCode == _menuKey)
                    _menu.Toggle();
#if DEVTOOLS
                else if (_dev != null && _recordKey != Keys.None && e.KeyCode == _recordKey)
                    _dev.OnRecordKey();
#endif
            }
            catch (Exception ex) { Log.Error("Key " + e.KeyCode, ex); }
        }

        private void ClearWorld(string why, PauseReason paused = PauseReason.None)
        {
            try
            {
#if DEVTOOLS
                if (_dev != null) _dev.Cleanup(silent: true, paused: paused);
#endif
                _dispatcher.Reset();
                _vehicleStart.Reset();
                _blips.Clear();
                if (_interact != null) _interact.ClearStartBlips(); // they come back with free roam
                _bars.Hide();
                // Unless the player died or was arrested, the vehicle they sit in (and its trailer) stays: released, not deleted under them.
                Vehicle keep = null, keepTrailer = null;
                Ped me = Game.Player.Character;
                if (paused != PauseReason.PlayerNotPlaying && me != null && me.Exists() && me.IsInVehicle())
                {
                    keep = me.CurrentVehicle;
                    var trailer = new OutputArgument();
                    if (keep != null && Function.Call<bool>(Hash.GET_VEHICLE_TRAILER_VEHICLE, keep, trailer)) keepTrailer = trailer.GetResult<Vehicle>();
                }
                int n = _registry.DeleteAll(keep, keepTrailer);
                if (n > 0) Log.Write("Cleared " + n + " mod entities (" + why + ")");
            }
            catch (Exception ex) { Log.Error("ClearWorld", ex); }
        }

#if DEVTOOLS
        /// <summary>The in-game test works on a copy of the save, and nothing is written until it's over.</summary>
        private void TestMode(bool on)
        {
            if (on == (_realSave != null) || on && _save == null) return;
            WorkOutfit.Update(_save, DutyJob.None, true, true); // own clothes back on before the saves are swapped
            if (on)
            {
                SaveNow();
                var ser = new System.Runtime.Serialization.DataContractSerializer(typeof(CharacterSave));
                using (var m = new MemoryStream())
                {
                    ser.WriteObject(m, _save);
                    m.Position = 0;
                    var copy = (CharacterSave)ser.ReadObject(m);
                    _realSave = _save;
                    _save = copy;
                }
                _save.CashBanUntil = 0;
                // Every job on, and calls accepted by hand, whatever the player chose.
                if (_save.Settings == null) _save.Settings = new SavedSettings();
                _save.Settings.VehiclePrompts = true;
                _save.Settings.AutoAccept = false;
                return;
            }
            if (_save != null && _save.Character == _realSave.Character) _save = _realSave; // after a character switch the new one's save is already in place
            _realSave = null;
            _shiftJobs = _shiftEarned = _cleanStreak = 0;
        }
#endif

        /// <summary>On every way out. A signal left behind would keep rival crews calm until the next script reload.</summary>
        private void ClearSignals()
        {
            if (_menu != null) _menu.ReleaseTurn();
            WorkSignal.End();
        }

        private void ShutDownForOnline()
        {
            Log.Write("NETWORK_IS_SESSION_STARTED is true. Jobs & Gigs is switching itself off (single-player only).");
            _duty = DutyJob.None;
            _menu.HideAll();
            _interact.ClearStartBlips();
            ClearSignals();
            ClearWorld("online");
            SaveNow();
            _shutDown = true;
        }

        private void SaveNow()
        {
            if (_save == null) return;
#if DEVTOOLS
            if (_realSave != null) return;
#endif
            if (_rng != null) _save.RngState = _rng.State;
            try
            {
                _saves.Save(_save);
            }
            catch (Exception ex)
            {
                Log.Error("Save " + _save.Character, ex);
                if (!_saveFailTold)
                {
                    _saveFailTold = true;
                    GTA.UI.Notification.Show(Lang.T("main.save.failed", "error", ex.GetType().Name, "dir", _saveDir));
                }
            }
        }

        private void OnSystemFailure(string system, string display, Exception ex, bool disabledNow)
        {
            Log.Error(system, ex);
            if (disabledNow)
            {
                Log.Write(system + " failed 3 times in 60 s and is switched off until the next reload.");
                _runner.InterruptForError("subsystem failure: " + system);
                ClearWorld("subsystem failure: " + system);
                GTA.UI.Notification.Show(Lang.T("main.jobPaused", "system", display));
            }
        }

        private void OnAborted(object sender, EventArgs e)
        {
            try { Shard.Stop(); } catch (Exception ex) { Log.Error("Shard on abort", ex); } // frees the scaleform
            ClearSignals();
            if (_runner == null || _menu == null || _interact == null) { Log.Write("==== Jobs & Gigs stopped"); return; } // switched off or failed at load: nothing was started
            _menu.HideAll();
            _runner.AbortAll();
            _interact.ClearStartBlips();
            ClearWorld("script stopped");
            try { SaveNow(); } catch (Exception ex) { Log.Error("Save on abort", ex); }
            Log.Write("==== Jobs & Gigs stopped");
        }
    }
}
