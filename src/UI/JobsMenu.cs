// Jobs & Gigs: the LemonUI Jobs menu (design 6.4, UI_AND_MENUS.md section 2).
// Opened via the "Jobs" phone contact or optional MenuKey/MenuButton.
using System;
using System.Collections.Generic;
using System.Globalization;
using LemonUI;
using LemonUI.Menus;
using JobsAndGigs.Core;
using JobsAndGigs.Data;

namespace JobsAndGigs.UI
{
    public sealed class JobsMenu
    {
        private readonly ObjectPool _pool = new ObjectPool();
        private readonly JobsAndGigs.Rules.OpenMenu _turn = new JobsAndGigs.Rules.OpenMenu("JobsAndGigs");
        private readonly NativeMenu _main;
        private readonly NativeMenu _confirmMenu;
        private readonly NativeMenu _todayMenu;
        private readonly NativeMenu _statsMenu;
        private readonly NativeMenu _findMenu;
        private readonly NativeMenu[] _statsMenus = new NativeMenu[CharacterSave.AllJobs.Length];
        private readonly NativeSubmenuItem[] _statsItems = new NativeSubmenuItem[CharacterSave.AllJobs.Length];
        private readonly NativeItem[] _findItems = new NativeItem[JobTable.Work.Length + 1];
        private readonly NativeMenu _settingsMenu;

        private readonly NativeListItem<string> _deliveryItem;
        private readonly NativeListItem<string> _taxiItem;
        private readonly NativeItem _endDutyItem;
        private readonly NativeItem _statusItem;
        private readonly NativeItem _cancelJobItem;

        private readonly NativeItem _confirmYes;
        private readonly NativeItem _confirmNo;

        private readonly NativeItem _todayJobs;
        private readonly NativeItem _todayEarned;
        private readonly NativeItem _todayRating;

        private readonly NativeCheckboxItem _setTips;
        private readonly NativeCheckboxItem _setAutoAccept;
        private readonly NativeCheckboxItem _setStreetHails;
        private readonly NativeCheckboxItem _setStartBlips;
        private readonly NativeCheckboxItem _setJobBars;
        private readonly NativeCheckboxItem _setVehiclePrompts;
        private readonly NativeCheckboxItem _setNpcVoices;
        private readonly NativeCheckboxItem _setOutfits;
        private readonly NativeListItem<string> _saveOutfit;
        private readonly NativeListItem<string> _setLanguage;
        private readonly NativeItem _resetTipsItem;

        private readonly NativeSubmenuItem _todaySub;
        private readonly NativeSubmenuItem _statsSub;
        private readonly NativeSubmenuItem _settingsSub;
        private readonly NativeSubmenuItem _findSub;
#if DEVTOOLS
        private NativeSubmenuItem _devSub;
#endif

        private readonly Config _config;
        private readonly Func<CharacterSave> _getSave;
        private readonly Func<DutyJob> _getDuty;
        private readonly Action<DutyJob> _setDuty;
        private readonly Action<DutyJob> _findWork;
        private readonly Action _saveNow;
        private readonly Func<bool> _isJobActive;
        private readonly Func<string> _getJobStatus;
        private readonly Action _cancelJob;
        private readonly Func<string> _getLanguageChoice;
        private readonly Action<string> _setLanguageChoice;
        private readonly Action _onSettingsChanged;
        private readonly Action<Action<SavedSettings>> _shareSetting;
        private readonly List<string> _langCodes = new List<string>(); // codes behind the Language row, after "auto"

        private bool _syncing;
        private bool _rowsActive;
        private DutyJob _rowsDuty = DutyJob.None;
        private DutyJob _pendingSwitch = DutyJob.None;

        public ObjectPool Pool { get { return _pool; } }
        public NativeMenu MainMenu { get { return _main; } }
        public bool IsOpen { get { return _pool.AreAnyVisible; } }

        public JobsMenu(
            Config config,
            Func<CharacterSave> getSave,
            Func<DutyJob> getDuty,
            Action<DutyJob> setDuty,
            Action<DutyJob> findWork,
            Action saveNow,
            Func<bool> isJobActive = null,
            Func<string> getJobStatus = null,
            Action cancelJob = null,
            Func<string> getLanguageChoice = null,
            Action<string> setLanguageChoice = null,
            Action onSettingsChanged = null,
            Action<Action<SavedSettings>> shareSetting = null,
            int gameLanguage = 0)
        {
            _config = config;
            _getSave = getSave;
            _getDuty = getDuty;
            _setDuty = setDuty;
            _findWork = findWork;
            _saveNow = saveNow;
            _isJobActive = isJobActive;
            _getJobStatus = getJobStatus;
            _cancelJob = cancelJob;
            _getLanguageChoice = getLanguageChoice;
            _setLanguageChoice = setLanguageChoice;
            _onSettingsChanged = onSettingsChanged;
            _shareSetting = shareSetting;

            _main = new NativeMenu(Lang.T("menu.jobs.title"), Lang.T("menu.jobs.subtitle"));
            MenuStyle.Apply(_main, true);

            string off = Lang.T("menu.jobs.offDuty");
            string on = Lang.T("menu.jobs.onDuty");

            _deliveryItem = new NativeListItem<string>(Lang.T("menu.jobs.delivery"), Lang.T("menu.jobs.delivery.desc"), off, on);
            _deliveryItem.Enabled = _config.DeliveryEnabled;
            if (!_config.DeliveryEnabled) _deliveryItem.AltTitle = Lang.T("menu.jobs.disabled");
            _deliveryItem.ItemChanged += (s, e) => OnDutyListChanged(DutyJob.Delivery, e.Index == 1);
            _deliveryItem.Activated += (s, e) => OnDutyListActivated(DutyJob.Delivery, _deliveryItem);
            _main.Add(_deliveryItem);

            _taxiItem = new NativeListItem<string>(Lang.T("menu.jobs.taxi"), Lang.T("menu.jobs.taxi.desc"), off, on);
            _taxiItem.Enabled = _config.TaxiEnabled;
            if (!_config.TaxiEnabled) _taxiItem.AltTitle = Lang.T("menu.jobs.disabled");
            _taxiItem.ItemChanged += (s, e) => OnDutyListChanged(DutyJob.Taxi, e.Index == 1);
            _taxiItem.Activated += (s, e) => OnDutyListActivated(DutyJob.Taxi, _taxiItem);
            _main.Add(_taxiItem);

            // Find work: the jobs that start from their own vehicle.
            _findMenu = new NativeMenu(Lang.T("menu.find.title"), Lang.T("menu.find.subtitle"));
            MenuStyle.Apply(_findMenu, false);
            for (int i = 0; i < _findItems.Length; i++)
            {
                DutyJob job = FindJobAt(i);
                var item = new NativeItem(JobTitle(job), JobDesc(job));
                item.Enabled = _config.IsEnabled(job);
                item.Activated += (s, e) =>
                {
                    _findMenu.Visible = false;
                    if (_findWork != null) _findWork(job);
                };
                _findItems[i] = item;
                _findMenu.Add(item);
            }
            _pool.Add(_findMenu);
            _findSub = _main.AddSubMenu(_findMenu);
            _findSub.Title = Lang.T("menu.jobs.find");
            _findSub.Description = Lang.T("menu.jobs.find.desc");

            // These three only show while they can be used (ShowJobRows).
            // Jobs started from a vehicle have no On/Off row of their own, so this ends any shift.
            _endDutyItem = new NativeItem(Lang.T("menu.jobs.endDuty"), Lang.T("menu.jobs.endDuty.desc"));
            _endDutyItem.Activated += (s, e) =>
            {
                if (_setDuty != null) _setDuty(DutyJob.None);
                SyncDutyRows();
            };

            _statusItem = new NativeItem(Lang.T("menu.jobs.status"), Lang.T("menu.jobs.status.desc"));
            _statusItem.Activated += (s, e) =>
            {
                _main.Visible = false;
                string line = _getJobStatus != null ? _getJobStatus() : "";
                if (!string.IsNullOrEmpty(line)) Help.Show(line, 6000, false);
            };

            _cancelJobItem = new NativeItem(Lang.T("menu.jobs.cancel"), Lang.T("menu.jobs.cancel.desc"));
            _cancelJobItem.Activated += (s, e) =>
            {
                _main.Visible = false;
                if (_cancelJob != null) _cancelJob();
            };

            // Confirm duty switch menu
            _confirmMenu = new NativeMenu(Lang.T("menu.confirm.title"), Lang.T("menu.confirm.subtitle"));
            MenuStyle.Apply(_confirmMenu, false);
            _confirmYes = new NativeItem(Lang.T("menu.confirm.yes"), "");
            _confirmYes.Activated += (s, e) =>
            {
                DutyJob target = _pendingSwitch;
                _pendingSwitch = DutyJob.None;
                _confirmMenu.Visible = false;
                if (target != DutyJob.None && _setDuty != null) _setDuty(target);
                SyncDutyRows();
                _main.Visible = true;
            };
            _confirmNo = new NativeItem(Lang.T("menu.confirm.no", "from", ""), "");
            _confirmNo.Activated += (s, e) =>
            {
                _pendingSwitch = DutyJob.None;
                _confirmMenu.Visible = false;
                SyncDutyRows();
                _main.Visible = true;
            };
            _confirmMenu.Add(_confirmYes);
            _confirmMenu.Add(_confirmNo);
            _pool.Add(_confirmMenu);

            // Today submenu
            _todayMenu = new NativeMenu(Lang.T("menu.today.title"), Lang.T("menu.today.subtitle"));
            MenuStyle.Apply(_todayMenu, false);
            _todayJobs = new NativeItem(Lang.T("menu.today.jobs"), "", "0");
            _todayEarned = new NativeItem(Lang.T("menu.today.earned"), "", "$0");
            _todayRating = new NativeItem(Lang.T("menu.today.rating"), "", Lang.T("menu.today.noRating"));
            _todayMenu.Add(_todayJobs);
            _todayMenu.Add(_todayEarned);
            _todayMenu.Add(_todayRating);
            _todayMenu.Shown += (s, e) => RefreshToday();
            _pool.Add(_todayMenu);
            _todaySub = _main.AddSubMenu(_todayMenu);
            _todaySub.Title = Lang.T("menu.jobs.today");
            _todaySub.Description = Lang.T("menu.jobs.today.desc");

            // Stats submenu (per job, with NativeStatsPanel bars)
            _statsMenu = new NativeMenu(Lang.T("menu.stats.title"), Lang.T("menu.stats.subtitle"));
            MenuStyle.Apply(_statsMenu, false);

            _pool.Add(_statsMenu);
            for (int i = 0; i < _statsMenus.Length; i++)
            {
                DutyJob job = CharacterSave.AllJobs[i];
                var page = new NativeMenu(Lang.T("menu.stats.title"), JobTitle(job));
                MenuStyle.Apply(page, false);
                page.Shown += (s, e) => PopulateJobStats(page, job);
                _pool.Add(page);
                _statsMenus[i] = page;
                _statsItems[i] = _statsMenu.AddSubMenu(page);
                _statsItems[i].Title = JobTitle(job);
                _statsItems[i].Description = "";
            }
            _statsMenu.Shown += (s, e) => RefreshStatsPanels();
            _statsSub = _main.AddSubMenu(_statsMenu);
            _statsSub.Title = Lang.T("menu.jobs.stats");
            _statsSub.Description = Lang.T("menu.jobs.stats.desc");

            // Settings submenu
            _settingsMenu = new NativeMenu(Lang.T("menu.settings.title"), Lang.T("menu.settings.subtitle"));
            MenuStyle.Apply(_settingsMenu, true);

            _setTips = new NativeCheckboxItem(Lang.T("menu.settings.tips"), Lang.T("menu.settings.tips.desc"), _config.Tips);
            _setAutoAccept = new NativeCheckboxItem(Lang.T("menu.settings.autoAccept"), Lang.T("menu.settings.autoAccept.desc"), _config.AutoAccept);
            _setStreetHails = new NativeCheckboxItem(Lang.T("menu.settings.streetHails"), Lang.T("menu.settings.streetHails.desc"), _config.StreetHails);
            _setStartBlips = new NativeCheckboxItem(Lang.T("menu.settings.startBlips"), Lang.T("menu.settings.startBlips.desc"), _config.ShowStartBlips);
            _setJobBars = new NativeCheckboxItem(Lang.T("menu.settings.jobBars"), Lang.T("menu.settings.jobBars.desc"), _config.JobBars);
            _setVehiclePrompts = new NativeCheckboxItem(Lang.T("menu.settings.vehiclePrompts"), Lang.T("menu.settings.vehiclePrompts.desc"), _config.VehiclePrompts);
            _setNpcVoices = new NativeCheckboxItem(Lang.T("menu.settings.npcVoices"), Lang.T("menu.settings.npcVoices.desc"), _config.NpcVoices);

            _setOutfits = new NativeCheckboxItem(Lang.T("menu.settings.outfits"), Lang.T("menu.settings.outfits.desc"), _config.WorkOutfits);
            _saveOutfit = new NativeListItem<string>(Lang.T("menu.settings.saveOutfit"), Lang.T("menu.settings.saveOutfit.desc"), OutfitJobs());
            _saveOutfit.Activated += (s, e) => SaveOutfit();

            // Japanese, Korean and Chinese only draw when the game itself runs in that language, so the others leave them out.
            string gameCode = Lang.CodeForGame(gameLanguage);
            var langLabels = new List<string> { Lang.T("menu.settings.language.auto") };
            for (int i = 0; i < Lang.Codes.Length; i++)
            {
                if (Lang.NeedsGameFont(Lang.Codes[i]) && Lang.Codes[i] != gameCode) continue;
                _langCodes.Add(Lang.Codes[i]);
                langLabels.Add(Lang.Names[i]);
            }
            _setLanguage = new NativeListItem<string>(Lang.T("menu.settings.language"), Lang.T("menu.settings.language.desc"), langLabels.ToArray());
            // Left/Right only picks; Enter applies, so scrolling through the list doesn't switch the mod's language at every step.
            _setLanguage.Activated += (s, e) =>
            {
                if (_syncing || _setLanguageChoice == null) return;
                int at = _setLanguage.SelectedIndex;
                string code = at <= 0 ? "auto" : _langCodes[at - 1];
                string current = _getLanguageChoice != null ? _getLanguageChoice() : "auto";
                if (code.Equals(current, StringComparison.OrdinalIgnoreCase)) return;
                _setLanguageChoice(code);
                string label = at <= 0 ? Lang.T("menu.settings.language.auto") : _setLanguage.Items[at];
                Notifier.Post("CHAR_DEFAULT", Lang.T("brand.mod"), Lang.T("duty.subject.status"),
                    Lang.T("menu.settings.language.changed", "lang", label));
            };

            _setTips.CheckboxChanged += (s, e) => SaveSetting(st => st.Tips = _setTips.Checked);
            _setAutoAccept.CheckboxChanged += (s, e) => SaveSetting(st => st.AutoAccept = _setAutoAccept.Checked);
            _setStreetHails.CheckboxChanged += (s, e) => SaveSetting(st => st.StreetHails = _setStreetHails.Checked);
            _setStartBlips.CheckboxChanged += (s, e) => SaveSetting(st => st.ShowStartBlips = _setStartBlips.Checked);
            _setJobBars.CheckboxChanged += (s, e) => SaveSetting(st => st.JobBars = _setJobBars.Checked);
            _setVehiclePrompts.CheckboxChanged += (s, e) => SaveSetting(st => st.VehiclePrompts = _setVehiclePrompts.Checked);
            _setNpcVoices.CheckboxChanged += (s, e) => SaveSetting(st => st.NpcVoices = _setNpcVoices.Checked);

            _setOutfits.CheckboxChanged += (s, e) => SaveSetting(st => st.WorkOutfits = _setOutfits.Checked);

            _resetTipsItem = new NativeItem(Lang.T("menu.settings.resetTips"), Lang.T("menu.settings.resetTips.desc"));
            _resetTipsItem.Activated += (s, e) =>
            {
                Tips.Reset();
                if (_saveNow != null) _saveNow();
                Notifier.Post("CHAR_DEFAULT", Lang.T("brand.mod"), Lang.T("duty.subject.status"), Lang.T("menu.settings.resetTips.done"));
            };

            // Clothes, then getting work, then what's on screen, then language.
            _settingsMenu.Add(_setOutfits);
            _settingsMenu.Add(_saveOutfit);
            _settingsMenu.Add(_setAutoAccept);
            _settingsMenu.Add(_setStreetHails);
            _settingsMenu.Add(_setVehiclePrompts);
            _settingsMenu.Add(_setStartBlips);
            _settingsMenu.Add(_setJobBars);
            _settingsMenu.Add(_setNpcVoices);
            _settingsMenu.Add(_setTips);
            _settingsMenu.Add(_resetTipsItem);
            _settingsMenu.Add(_setLanguage);
            _settingsMenu.Shown += (s, e) => RefreshSettings();
            _pool.Add(_settingsMenu);
            _settingsSub = _main.AddSubMenu(_settingsMenu);
            _settingsSub.Title = Lang.T("menu.jobs.settings");
            _settingsSub.Description = Lang.T("menu.jobs.settings.desc");

            _main.Shown += (s, e) => SyncDutyRows();
            _pool.Add(_main);
        }

        /// <summary>Attaches a Dev Tools submenu at the bottom of Jobs (only called when DevTools=true).</summary>
#if DEVTOOLS
        public void AttachDevMenu(NativeMenu devMenu, NativeMenu more)
        {
            if (devMenu == null) return;
            _pool.Add(devMenu);
            _pool.Add(more);
            _devSub = _main.AddSubMenu(devMenu);
            _devSub.Title = Lang.T("menu.jobs.devTools");
            _devSub.Description = Lang.T("menu.jobs.devTools.desc");
        }
#endif

        /// <summary>Re-applies all localized menu titles, subtitles, items, and instructional buttons after a live language switch.</summary>
        public void RefreshLanguage()
        {
            _syncing = true;
            try
            {
                _main.BannerText.Text = Lang.T("menu.jobs.title");
                _main.Name = Lang.T("menu.jobs.subtitle");
                MenuStyle.Apply(_main, true);

                string off = Lang.T("menu.jobs.offDuty");
                string on = Lang.T("menu.jobs.onDuty");

                _deliveryItem.Title = Lang.T("menu.jobs.delivery");
                _deliveryItem.Description = Lang.T("menu.jobs.delivery.desc");
                _deliveryItem.Items = new List<string> { off, on };

                _taxiItem.Title = Lang.T("menu.jobs.taxi");
                _taxiItem.Description = Lang.T("menu.jobs.taxi.desc");
                _taxiItem.Items = new List<string> { off, on };

                _findMenu.BannerText.Text = Lang.T("menu.find.title");
                _findMenu.Name = Lang.T("menu.find.subtitle");
                MenuStyle.Apply(_findMenu, false);
                _findSub.Title = Lang.T("menu.jobs.find");
                _findSub.Description = Lang.T("menu.jobs.find.desc");
                for (int i = 0; i < _findItems.Length; i++)
                {
                    _findItems[i].Title = JobTitle(FindJobAt(i));
                    _findItems[i].Description = JobDesc(FindJobAt(i));
                }

                _endDutyItem.Title = Lang.T("menu.jobs.endDuty");
                _endDutyItem.Description = Lang.T("menu.jobs.endDuty.desc");

                _statusItem.Title = Lang.T("menu.jobs.status");
                _statusItem.Description = Lang.T("menu.jobs.status.desc");

                _cancelJobItem.Title = Lang.T("menu.jobs.cancel");
                _cancelJobItem.Description = Lang.T("menu.jobs.cancel.desc");

                _todaySub.Title = Lang.T("menu.jobs.today");
                _todaySub.Description = Lang.T("menu.jobs.today.desc");
                _statsSub.Title = Lang.T("menu.jobs.stats");
                _statsSub.Description = Lang.T("menu.jobs.stats.desc");
                _settingsSub.Title = Lang.T("menu.jobs.settings");
                _settingsSub.Description = Lang.T("menu.jobs.settings.desc");
#if DEVTOOLS
                if (_devSub != null)
                {
                    _devSub.Title = Lang.T("menu.jobs.devTools");
                    _devSub.Description = Lang.T("menu.jobs.devTools.desc");
                }
#endif

                _confirmMenu.BannerText.Text = Lang.T("menu.confirm.title");
                _confirmMenu.Name = Lang.T("menu.confirm.subtitle");
                MenuStyle.Apply(_confirmMenu, false);
                _confirmYes.Title = Lang.T("menu.confirm.yes");

                _todayMenu.BannerText.Text = Lang.T("menu.today.title");
                _todayMenu.Name = Lang.T("menu.today.subtitle");
                MenuStyle.Apply(_todayMenu, false);
                _todayJobs.Title = Lang.T("menu.today.jobs");
                _todayEarned.Title = Lang.T("menu.today.earned");
                _todayRating.Title = Lang.T("menu.today.rating");

                _statsMenu.BannerText.Text = Lang.T("menu.stats.title");
                _statsMenu.Name = Lang.T("menu.stats.subtitle");
                MenuStyle.Apply(_statsMenu, false);
                for (int i = 0; i < _statsMenus.Length; i++)
                {
                    _statsItems[i].Title = JobTitle(CharacterSave.AllJobs[i]);
                    _statsMenus[i].BannerText.Text = Lang.T("menu.stats.title");
                    _statsMenus[i].Name = JobTitle(CharacterSave.AllJobs[i]);
                    MenuStyle.Apply(_statsMenus[i], false);
                }

                _settingsMenu.BannerText.Text = Lang.T("menu.settings.title");
                _settingsMenu.Name = Lang.T("menu.settings.subtitle");
                MenuStyle.Apply(_settingsMenu, true);
                _setTips.Title = Lang.T("menu.settings.tips");
                _setTips.Description = Lang.T("menu.settings.tips.desc");
                _setAutoAccept.Title = Lang.T("menu.settings.autoAccept");
                _setAutoAccept.Description = Lang.T("menu.settings.autoAccept.desc");
                _setStreetHails.Title = Lang.T("menu.settings.streetHails");
                _setStreetHails.Description = Lang.T("menu.settings.streetHails.desc");
                _setStartBlips.Title = Lang.T("menu.settings.startBlips");
                _setStartBlips.Description = Lang.T("menu.settings.startBlips.desc");
                _setJobBars.Title = Lang.T("menu.settings.jobBars");
                _setJobBars.Description = Lang.T("menu.settings.jobBars.desc");
                _setVehiclePrompts.Title = Lang.T("menu.settings.vehiclePrompts");
                _setVehiclePrompts.Description = Lang.T("menu.settings.vehiclePrompts.desc");
                _setNpcVoices.Title = Lang.T("menu.settings.npcVoices");
                _setNpcVoices.Description = Lang.T("menu.settings.npcVoices.desc");
                _setOutfits.Title = Lang.T("menu.settings.outfits");
                _setOutfits.Description = Lang.T("menu.settings.outfits.desc");
                _saveOutfit.Title = Lang.T("menu.settings.saveOutfit");
                _saveOutfit.Description = Lang.T("menu.settings.saveOutfit.desc");
                int outfitJob = _saveOutfit.SelectedIndex;
                _saveOutfit.Items = new List<string>(OutfitJobs());
                _saveOutfit.SelectedIndex = outfitJob;
                _setLanguage.Title = Lang.T("menu.settings.language");
                _setLanguage.Description = Lang.T("menu.settings.language.desc");
                if (_setLanguage.Items != null && _setLanguage.Items.Count > 0)
                {
                    _setLanguage.Items[0] = Lang.T("menu.settings.language.auto");
                    if (_setLanguage.SelectedIndex == 0)
                        _setLanguage.AltTitle = _setLanguage.Items[0];
                }
                _resetTipsItem.Title = Lang.T("menu.settings.resetTips");
                _resetTipsItem.Description = Lang.T("menu.settings.resetTips.desc");
                _settingsMenu.Recalculate();
                _main.Recalculate();
            }
            finally
            {
                _syncing = false;
            }

            SyncDutyRows();
            if (!_config.DeliveryEnabled) _deliveryItem.AltTitle = Lang.T("menu.jobs.disabled");
            if (!_config.TaxiEnabled) _taxiItem.AltTitle = Lang.T("menu.jobs.disabled");
            if (_todayMenu.Visible) RefreshToday();
            if (_statsMenu.Visible) RefreshStatsPanels();
        }

        public void Open()
        {
            SyncDutyRows();
            _main.Visible = true;
        }

        public void Toggle()
        {
            if (_pool.AreAnyVisible) _pool.HideAll();
            else Open();
        }

        public void HideAll()
        {
            _pool.HideAll();
        }

        public void ReleaseTurn() { _turn.Release(); }

        public void Process()
        {
            if (_turn.MustClose(_pool.AreAnyVisible)) _pool.HideAll();
            if (_main.Visible) ShowJobRows();
            _pool.Process();
        }

        /// <summary>Job Status, Cancel Job and Go Off Duty show under Find Work only while there is a job or a shift, so nothing
        /// in the menu is ever greyed out. Runs before the menus are processed, never from inside a row's own event.</summary>
        private void ShowJobRows()
        {
            DutyJob cur = _getDuty != null ? _getDuty() : DutyJob.None;
            bool active = _isJobActive != null && _isJobActive();
            if (active == _rowsActive && cur == _rowsDuty) return;
            _rowsActive = active;
            _rowsDuty = cur;
            NativeItem selected = _main.SelectedItem;
            _main.Remove(_statusItem);
            _main.Remove(_cancelJobItem);
            _main.Remove(_endDutyItem);
            int at = _main.Items.IndexOf(_findSub) + 1;
            if (active) { _main.Add(at++, _statusItem); _main.Add(at++, _cancelJobItem); }
            if (cur != DutyJob.None) _main.Add(at, _endDutyItem);
            if (selected == null || !_main.Contains(selected)) _main.SelectedIndex = 0;
            else if (_main.SelectedItem != selected) _main.SelectedItem = selected;
            SyncDutyRows();
        }

        public void SyncDutyRows()
        {
            _syncing = true;
            try
            {
                DutyJob cur = _getDuty != null ? _getDuty() : DutyJob.None;
                _deliveryItem.SelectedIndex = cur == DutyJob.Delivery ? 1 : 0;
                _taxiItem.SelectedIndex = cur == DutyJob.Taxi ? 1 : 0;
                _endDutyItem.AltTitle = JobName(cur);
                for (int i = 0; i < _findItems.Length; i++)
                {
                    DutyJob job = FindJobAt(i);
                    _findItems[i].Enabled = _config.IsEnabled(job);
                    _findItems[i].AltTitle = !_config.IsEnabled(job) ? Lang.T("menu.jobs.disabled") : job == cur ? Lang.T("menu.jobs.onDuty") : "";
                }
            }
            finally
            {
                _syncing = false;
            }
        }

        private void OnDutyListActivated(DutyJob job, NativeListItem<string> item)
        {
            // Pressing Enter/A toggles On/Off duty directly as a convenience in addition to Left/Right.
            item.SelectedIndex = item.SelectedIndex == 0 ? 1 : 0;
        }

        private void OnDutyListChanged(DutyJob job, bool wantOn)
        {
            if (_syncing) return;
            DutyJob cur = _getDuty != null ? _getDuty() : DutyJob.None;

            if (!wantOn)
            {
                if (cur == job && _setDuty != null) _setDuty(DutyJob.None);
                SyncDutyRows();
                return;
            }

            // Switching from another active duty asks for confirmation first (design 6.4).
            if (cur != DutyJob.None && cur != job)
            {
                _pendingSwitch = job;
                string fromName = JobName(cur);
                string toName = JobName(job);
                _confirmMenu.Name = Lang.T("menu.confirm.switch", "from", fromName);
                _confirmYes.Description = Lang.T("menu.confirm.switch.desc", "from", fromName, "to", toName);
                _confirmNo.Title = Lang.T("menu.confirm.no", "from", fromName);
                _main.Visible = false;
                _confirmMenu.Visible = true;
                return;
            }

            if (_setDuty != null) _setDuty(job);
            SyncDutyRows();
        }

        private static DutyJob FindJobAt(int i) { return i == 0 ? DutyJob.Trucking : JobTable.Work[i - 1].Job; }

        private static string JobName(DutyJob job)
        {
            if (job == DutyJob.Delivery) return Lang.T("job.delivery.name");
            if (job == DutyJob.Taxi) return Lang.T("job.taxi.name");
            JobInfo info = JobTable.Find(job);
            return info != null ? Lang.T("job." + info.Key + ".name") : "";
        }

        private static string JobTitle(DutyJob job)
        {
            if (job == DutyJob.Delivery) return Lang.T("menu.jobs.delivery");
            if (job == DutyJob.Taxi) return Lang.T("menu.jobs.taxi");
            return JobName(job);
        }

        private static string JobDesc(DutyJob job)
        {
            JobInfo info = JobTable.Find(job);
            return info == null ? "" : job == DutyJob.Trucking ? Lang.T("menu.jobs.trucking.desc") : Lang.T("job." + info.Key + ".desc");
        }

        private void RefreshToday()
        {
            CharacterSave s = _getSave != null ? _getSave() : null;
            if (s == null) return;
            _todayJobs.AltTitle = s.TodayJobs.ToString(CultureInfo.InvariantCulture);
            _todayEarned.AltTitle = "$" + s.TodayEarned.ToString("N0", CultureInfo.InvariantCulture);
            _todayRating.AltTitle = s.TodayRatingCount > 0
                ? Lang.T("menu.stats.ratingValue", "rating", s.TodayAverageRating().ToString("0.0", CultureInfo.InvariantCulture))
                : Lang.T("menu.today.noRating");
        }

        private void RefreshStatsPanels()
        {
            CharacterSave s = _getSave != null ? _getSave() : null;
            if (s == null) return;
            for (int i = 0; i < _statsItems.Length; i++) _statsItems[i].Panel = BuildStatsPanel(s.ForJob(CharacterSave.AllJobs[i]));
        }

        private static NativeStatsPanel BuildStatsPanel(JobStats stats)
        {
            int ratingPct = (int)Math.Round(stats.AverageRating() * 20.0);
            if (ratingPct < 0) ratingPct = 0;
            if (ratingPct > 100) ratingPct = 100;
            int donePct = Math.Min(100, stats.Completed * 2);
            return new NativeStatsPanel(
                new NativeStatsInfo(Lang.T("menu.stats.rating"), ratingPct),
                new NativeStatsInfo(Lang.T("menu.stats.completed"), donePct)
            );
        }

        private void PopulateJobStats(NativeMenu menu, DutyJob job)
        {
            menu.Clear();
            CharacterSave s = _getSave != null ? _getSave() : null;
            if (s == null) return;
            JobStats st = s.ForJob(job);
            if (st == null) return;

            menu.Add(new NativeItem(Lang.T("menu.stats.rating"), "",
                st.RatingHistory == null || st.RatingHistory.Count == 0 ? Lang.T("menu.today.noRating") : Lang.T("menu.stats.ratingValue", "rating", st.AverageRating().ToString("0.0", CultureInfo.InvariantCulture))));
            menu.Add(new NativeItem(Lang.T("menu.stats.completed"), "", st.Completed.ToString("N0", CultureInfo.InvariantCulture)));
            menu.Add(new NativeItem(Lang.T("menu.stats.failed"), "", st.Failed.ToString("N0", CultureInfo.InvariantCulture)));
            menu.Add(new NativeItem(Lang.T("menu.stats.interrupted"), "", st.Interrupted.ToString("N0", CultureInfo.InvariantCulture)));
            menu.Add(new NativeItem(Lang.T("menu.stats.earned"), "", "$" + st.Earned.ToString("N0", CultureInfo.InvariantCulture)));
            menu.Add(new NativeItem(Lang.T("menu.stats.bestPay"), "", "$" + st.BestPay.ToString("N0", CultureInfo.InvariantCulture)));
            menu.Add(new NativeItem(Lang.T("menu.stats.longestRun"), "",
                Lang.T("menu.stats.miles", "miles", st.LongestRun.ToString("0.0", CultureInfo.InvariantCulture))));

            if (job == DutyJob.Trucking && s.TruckLoadsByType != null)
            {
                menu.Add(new NativeItem(Lang.T("menu.stats.tanker"), "", s.TruckLoadsByType.Tanker.ToString("N0", CultureInfo.InvariantCulture)));
                menu.Add(new NativeItem(Lang.T("menu.stats.container"), "", s.TruckLoadsByType.Container.ToString("N0", CultureInfo.InvariantCulture)));
                menu.Add(new NativeItem(Lang.T("menu.stats.flatbed"), "", s.TruckLoadsByType.Flatbed.ToString("N0", CultureInfo.InvariantCulture)));
            }
        }

        private void RefreshSettings()
        {
            _syncing = true;
            try
            {
                CharacterSave s = _getSave != null ? _getSave() : null;
                SavedSettings ov = s != null ? s.Settings : null;
                _setTips.Checked = ov != null && ov.Tips.HasValue ? ov.Tips.Value : _config.Tips;
                _setAutoAccept.Checked = ov != null && ov.AutoAccept.HasValue ? ov.AutoAccept.Value : _config.AutoAccept;
                _setStreetHails.Checked = ov != null && ov.StreetHails.HasValue ? ov.StreetHails.Value : _config.StreetHails;
                _setStartBlips.Checked = ov != null && ov.ShowStartBlips.HasValue ? ov.ShowStartBlips.Value : _config.ShowStartBlips;
                _setJobBars.Checked = ov != null && ov.JobBars.HasValue ? ov.JobBars.Value : _config.JobBars;
                _setVehiclePrompts.Checked = ov != null && ov.VehiclePrompts.HasValue ? ov.VehiclePrompts.Value : _config.VehiclePrompts;
                _setNpcVoices.Checked = ov != null && ov.NpcVoices.HasValue ? ov.NpcVoices.Value : _config.NpcVoices;
                _setOutfits.Checked = ov != null && ov.WorkOutfits.HasValue ? ov.WorkOutfits.Value : _config.WorkOutfits;
                string choice = _getLanguageChoice != null ? _getLanguageChoice() : "auto";
                int idx = 0;
                for (int i = 0; i < _langCodes.Count; i++)
                    if (_langCodes[i].Equals(choice, StringComparison.OrdinalIgnoreCase)) { idx = i + 1; break; }
                _setLanguage.SelectedIndex = idx;
            }
            finally
            {
                _syncing = false;
            }
        }

        private static string[] OutfitJobs()
        {
            var names = new string[CharacterSave.AllJobs.Length];
            for (int i = 0; i < names.Length; i++) names[i] = JobTitle(CharacterSave.AllJobs[i]);
            return names;
        }

        /// <summary>Saves the clothes the character has on for the job shown, or clears them when they're already saved.</summary>
        private void SaveOutfit()
        {
            CharacterSave s = _getSave != null ? _getSave() : null;
            if (s == null) return;
            DutyJob job = CharacterSave.AllJobs[_saveOutfit.SelectedIndex];
            string key;
            if (s.WornOutfit != null || _getDuty != null && _getDuty() != DutyJob.None) key = "menu.settings.saveOutfit.busy";
            else
            {
                key = World.WorkOutfit.SaveFor(s, job) ? "menu.settings.saveOutfit.done" : "menu.settings.saveOutfit.cleared";
                if (_saveNow != null) _saveNow();
            }
            Notifier.Post("CHAR_DEFAULT", Lang.T("brand.mod"), Lang.T("duty.subject.status"), Lang.C(key, "job", JobTitle(job)));
        }

        private void SaveSetting(Action<SavedSettings> apply)
        {
            if (_syncing) return;
            CharacterSave s = _getSave != null ? _getSave() : null;
            if (s == null) return;
            if (s.Settings == null) s.Settings = new SavedSettings();
            apply(s.Settings);
            if (_onSettingsChanged != null) _onSettingsChanged();
            if (_saveNow != null) _saveNow();
            if (_shareSetting != null) _shareSetting(apply); // the same choice for Michael, Franklin and Trevor
        }
    }
}
