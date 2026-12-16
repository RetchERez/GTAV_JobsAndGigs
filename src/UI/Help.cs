// Jobs & Gigs: native GTA top-left help box (draws the keyboard or controller button by itself).
// Rockstar's rules: it beeps, it shows one message at a time, and a tip that keeps coming back stops after 5 showings.
using System.Collections.Generic;
using GTA.Native;
using JobsAndGigs.Core;

namespace JobsAndGigs.UI
{
    public static class Help
    {
        private const string Format = "CELL_EMAIL_BCON";
        public const int DefaultMs = 7000;

        private static string _text;
        private static List<string> _pieces;

        // Help that isn't urgent waits until the box is free.
        private struct Waiting { public string Text; public int Ms; public bool Beep; }
        private static readonly Queue<Waiting> _queue = new Queue<Waiting>();
        private static int _busyUntil;

        // How often each repeating tip has been shown this game session.
        private static readonly Dictionary<string, int> _shown = new Dictionary<string, int>();

        /// <summary>One piece of text is cut off at 99 bytes, so longer lines go in several. Kept while the same prompt stays up.</summary>
        private static void AddText(string text)
        {
            if (text != _text) { _pieces = NotifyQueue.Pieces(text, 99, 10); _text = text; }
            for (int i = 0; i < _pieces.Count; i++) Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, _pieces[i]);
        }

        /// <summary>Shows a help message now, for durationMs, with Rockstar's beep. For things the player must see straight away.</summary>
        public static void Show(string text, int durationMs = 5000, bool beep = true)
        {
            if (string.IsNullOrEmpty(text)) return;
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, Format);
            AddText(text);
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, beep, durationMs);
            _busyUntil = GTA.Game.GameTime + durationMs;
        }

        /// <summary>Shows a help message once the help box is free (nothing of ours or the game's on it). Use for tips and status.</summary>
        public static void Queue(string text, int durationMs = DefaultMs, bool beep = true)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (Waiting w in _queue) if (w.Text == text) return; // already waiting
            if (_queue.Count >= 6) _queue.Dequeue();
            _queue.Enqueue(new Waiting { Text = text, Ms = durationMs, Beep = beep });
        }

        /// <summary>A tip that can come up again and again: shown at most maxShows times per game session, waiting for a free help box.</summary>
        public static void ShowOnce(string key, string text, int maxShows = 5)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(text)) return;
            int n;
            _shown.TryGetValue(key, out n);
            if (n >= maxShows) return;
            _shown[key] = n + 1;
            Queue(text);
        }

        /// <summary>Times a tip has been shown this session.</summary>
        public static int TimesShown(string key)
        {
            int n;
            return key != null && _shown.TryGetValue(key, out n) ? n : 0;
        }

        /// <summary>Call every tick: puts the next waiting message up when the help box is free.</summary>
        public static void Update()
        {
            if (_queue.Count == 0) return;
            if (GTA.Game.GameTime < _busyUntil || GTA.UI.Screen.IsHelpTextDisplayed) return;
            Waiting w = _queue.Dequeue();
            Show(w.Text, w.Ms, w.Beep);
            _busyUntil += 500; // a short gap, as between Rockstar's own help messages
        }

        /// <summary>Shows a silent frame-refreshed prompt while standing at a door or in a vehicle with a choice to make.</summary>
        public static void ShowThisFrame(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, Format);
            AddText(text);
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, false, 150);
        }

        /// <summary>Takes our help message off the screen. Help the game or another mod put up is left alone.</summary>
        public static void Clear()
        {
            if (_text == null || !OursOnScreen()) return;
            Function.Call(Hash.CLEAR_ALL_HELP_MESSAGES);
            _busyUntil = 0;
        }

        /// <summary>Drops help still waiting to be shown, e.g. tips about a job that has just ended.</summary>
        public static void DropWaiting()
        {
            _queue.Clear();
        }

        private static bool OursOnScreen()
        {
            Function.Call(Hash.BEGIN_TEXT_COMMAND_IS_THIS_HELP_MESSAGE_BEING_DISPLAYED, Format);
            for (int i = 0; i < _pieces.Count; i++) Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, _pieces[i]);
            return Function.Call<bool>(Hash.END_TEXT_COMMAND_IS_THIS_HELP_MESSAGE_BEING_DISPLAYED, 0);
        }
    }
}
