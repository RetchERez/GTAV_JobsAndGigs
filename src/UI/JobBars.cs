// Jobs & Gigs: Rockstar-style bottom-right job info bars (design 6.6).
// Uses LemonUI TimerBarCollection (max 2 bars):
//   Delivery: FOOD (progress, colour shifts) + TIP ($)
//   Taxi:     FARE ($) + TIP ($)
//   Trucking: CARGO (progress, colour shifts) + PAY ($)
//   Any job: TIME (SetTime), white, red under 60 s, Rockstar's TIMER beeps near the end of a real countdown
// Refreshes at most 4 times/second; hidden when paused, phone open, menu open, HUD hidden, or JobBars=false.
using System;
using System.Drawing;
using System.Globalization;
using GTA;
using GTA.Native;
using JobsAndGigs.Rules;
using LemonUI.TimerBars;

namespace JobsAndGigs.UI
{
    public sealed class JobBars
    {
        private static readonly Color ColorGood = Color.FromArgb(255, 114, 204, 114);   // GTA green
        private static readonly Color ColorWarn = Color.FromArgb(255, 240, 200, 80);    // GTA yellow
        private static readonly Color ColorBad = Color.FromArgb(255, 224, 50, 50);      // GTA red
        private static readonly Color ColorPlain = Color.FromArgb(255, 240, 240, 240);  // HUD white
        private static readonly Color ColorBg = Color.FromArgb(140, 20, 20, 20);

        private readonly TimerBarCollection _collection = new TimerBarCollection();
        private readonly TimerBarProgress _progressBar = new TimerBarProgress("STATUS");
        private readonly TimerBar _textBar1 = new TimerBar("FARE", "$0");
        private readonly TimerBar _textBar2 = new TimerBar("TIP", "$0");
        private readonly TimerBar _timeBar = new TimerBar("TIME", "0:00");

        private bool _timeShown, _wasVisible;
        private int _timeSecs = -1, _beepSlot = -1;

        private bool _active;
        private bool _useProgressMode;
        private bool _plain;
        private int _lastRefreshAt;

        public JobBars()
        {
            _progressBar.BackgroundColor = ColorBg;
            _progressBar.ForegroundColor = ColorGood;
            _collection.Visible = false;
        }

        /// <summary>plain = one colour, for bars where a low value isn't bad (fire left, suspect's car, bags collected).</summary>
        public void ConfigureProgressAndMoney(string progressLabel, string moneyLabel, bool plain = false)
        {
            _plain = plain;
            _collection.Clear();
            _progressBar.Title = progressLabel;
            _progressBar.Progress = 100f;
            _progressBar.ForegroundColor = plain ? ColorPlain : ColorGood;
            _textBar2.Title = moneyLabel;
            _textBar2.Info = "$0";
            _collection.Add(_progressBar);
            _collection.Add(_textBar2);
            if (_timeShown) _collection.Add(_timeBar);
            _useProgressMode = true;
            _active = true;
            _lastRefreshAt = 0;
        }

        public void ConfigureTwoMoney(string label1, string label2)
        {
            _collection.Clear();
            _textBar1.Title = label1;
            _textBar1.Info = "$0";
            _textBar2.Title = label2;
            _textBar2.Info = "$0";
            _collection.Add(_textBar1);
            _collection.Add(_textBar2);
            if (_timeShown) _collection.Add(_timeBar);
            _useProgressMode = false;
            _active = true;
            _lastRefreshAt = 0;
        }

        /// <summary>Updates bar values at most 4 times/second (250 ms) to avoid per-tick string allocations.</summary>
        public void UpdateProgressAndMoney(float percent0To100, int dollars)
        {
            if (!_active || !_useProgressMode) return;
            int now = Game.GameTime;
            if (now - _lastRefreshAt < 250) return;
            _lastRefreshAt = now;

            if (percent0To100 < 0f) percent0To100 = 0f;
            if (percent0To100 > 100f) percent0To100 = 100f;
            _progressBar.Progress = percent0To100;
            if (!_plain) _progressBar.ForegroundColor = percent0To100 >= 60f ? ColorGood : (percent0To100 >= 30f ? ColorWarn : ColorBad);
            _textBar2.Info = "$" + Math.Max(0, dollars).ToString("N0", CultureInfo.InvariantCulture);
        }

        /// <summary>Progress bar plus a count such as 2/4. Uses the same two bars as ConfigureProgressAndMoney.</summary>
        public void UpdateProgressAndCount(float percent0To100, int done, int total)
        {
            if (!_active || !_useProgressMode) return;
            int now = Game.GameTime;
            if (now - _lastRefreshAt < 250) return;
            UpdateProgressAndMoney(percent0To100, 0);
            _textBar2.Info = done.ToString(CultureInfo.InvariantCulture) + "/" + total.ToString(CultureInfo.InvariantCulture);
        }

        public void UpdateTwoMoney(int dollars1, int dollars2)
        {
            if (!_active || _useProgressMode) return;
            int now = Game.GameTime;
            if (now - _lastRefreshAt < 250) return;
            _lastRefreshAt = now;

            _textBar1.Info = "$" + Math.Max(0, dollars1).ToString("N0", CultureInfo.InvariantCulture);
            _textBar2.Info = "$" + Math.Max(0, dollars2).ToString("N0", CultureInfo.InvariantCulture);
        }

        /// <summary>A time row, set every tick. countdown = a real limit that runs out: then it turns red under 60 s and beeps
        /// each second from 11 s to 5 s, then every half second (Rockstar's TIMER sound). Elapsed-time rows stay white and quiet.</summary>
        public void SetTime(string label, int msLeft, bool countdown = true)
        {
            if (!_timeShown)
            {
                _timeShown = true;
                _timeSecs = -1;
                _beepSlot = -1;
                _collection.Add(_timeBar);
            }
            if (label != null && _timeBar.Title != label) _timeBar.Title = label;
            _active = true;
            int secs = TimerRules.ShownSeconds(msLeft);
            if (secs != _timeSecs)
            {
                _timeSecs = secs;
                _timeBar.Info = TimerRules.Format(secs); // a new string once a second, not every tick
                _timeBar.Color = countdown && TimerRules.IsRed(msLeft) ? ColorBad : ColorPlain;
            }
            if (!countdown) return;
            int slot = TimerRules.BeepSlot(msLeft);
            if (slot == _beepSlot) return;
            _beepSlot = slot;
            if (slot != -1 && _wasVisible) Sounds.PlayRaw("TIMER", "HUD_FRONTEND_DEFAULT_SOUNDSET");
        }

        /// <summary>Takes the time row away; the other rows stay.</summary>
        public void HideTime()
        {
            if (!_timeShown) return;
            _timeShown = false;
            _collection.Remove(_timeBar);
        }

        public void Hide()
        {
            _active = false;
            _collection.Visible = false;
            _wasVisible = false;
            if (_timeShown) { _timeShown = false; _collection.Remove(_timeBar); }
        }

        /// <summary>Draws bars every frame when active, enabled, gate open, and no phone/menu/pause overlay is up.</summary>
        public void Process(bool settingEnabled, bool gateOpen, bool menuOpen)
        {
            if (!_active || !settingEnabled || !gateOpen || menuOpen || Buttons.MenuOpen || ShouldHideForGameUi())
            {
                _collection.Visible = false;
                _wasVisible = false;
                return;
            }
            _collection.Visible = true;
            _wasVisible = true;
            _collection.Process();
        }

        private static bool ShouldHideForGameUi()
        {
            if (Function.Call<bool>(Hash.IS_HUD_HIDDEN)) return true;
            if (Function.Call<bool>(Hash.IS_PAUSE_MENU_ACTIVE)) return true;
            if (Function.Call<bool>(Hash.IS_MOBILE_PHONE_CALL_ONGOING)) return true;
            Ped ped = Game.Player.Character;
            if (ped != null && ped.Exists() && Function.Call<bool>(Hash.IS_PED_RUNNING_MOBILE_PHONE_TASK, ped)) return true;
            return false;
        }
    }
}
