// Jobs & Gigs: first-time help-box tips, each shown once per character save.
using System;
using System.Collections.Generic;
using JobsAndGigs.Core;
using JobsAndGigs.Data;

namespace JobsAndGigs.UI
{
    [Flags]
    public enum Tip
    {
        Jobs = 1,
        Cab = 2,
        Keys = 4 // no phone contact: the keys that open Jobs
    }

    public static class Tips
    {
        private const int ShowMs = 8000;

        public static Func<CharacterSave> Save;
        public static Func<bool> Enabled = () => true;
        public static Func<string> KeysText;

        private static readonly Queue<string> _queue = new Queue<string>();
        private static int _busyUntil;

        public static string Text(Tip t)
        {
            switch (t)
            {
                case Tip.Jobs: return Lang.T("ui.tips.jobs");
                case Tip.Cab: return Lang.T("ui.tips.cab");
                case Tip.Keys: return KeysText != null ? KeysText() : Lang.T("ui.tips.jobs");
                default: return "";
            }
        }

        public static void Show(Tip t)
        {
            if (!Enabled()) return;
            CharacterSave s = Save != null ? Save() : null;
            if (s == null || (s.TipsSeen & (int)t) != 0) return;
            s.TipsSeen |= (int)t;
            string text = Text(t);
            if (!string.IsNullOrEmpty(text)) _queue.Enqueue(text);
        }

        public static void Update()
        {
            if (_queue.Count == 0 || GTA.Game.GameTime < _busyUntil || GTA.UI.Screen.IsHelpTextDisplayed) return;
            GTA.UI.Screen.ShowHelpText(_queue.Dequeue(), ShowMs, true, false);
            _busyUntil = GTA.Game.GameTime + ShowMs + 500;
        }

        public static void Reset()
        {
            CharacterSave s = Save != null ? Save() : null;
            if (s != null) s.TipsSeen = 0;
        }

        public static void Clear() { _queue.Clear(); }
    }
}
