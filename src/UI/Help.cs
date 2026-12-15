// Jobs & Gigs: native GTA top-left help prompts (automatically draws keyboard/controller glyphs).
using System.Collections.Generic;
using GTA.Native;
using JobsAndGigs.Core;

namespace JobsAndGigs.UI
{
    public static class Help
    {
        private static string _text;
        private static List<string> _pieces;

        /// <summary>One piece of text is cut off at 99 bytes, so longer lines go in several. Kept while the same prompt stays up.</summary>
        private static void AddText(string text)
        {
            if (text != _text) { _pieces = NotifyQueue.Pieces(text, 99, 10); _text = text; }
            for (int i = 0; i < _pieces.Count; i++) Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, _pieces[i]);
        }

        /// <summary>Shows a one-shot help message for durationMs (with optional beep).</summary>
        public static void Show(string text, int durationMs = 5000, bool beep = true)
        {
            if (string.IsNullOrEmpty(text)) return;
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, "CELL_EMAIL_BCON");
            AddText(text);
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, beep, durationMs);
        }

        /// <summary>Shows a silent frame-refreshed prompt while standing at a door or holding an accept window.</summary>
        public static void ShowThisFrame(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Function.Call(Hash.BEGIN_TEXT_COMMAND_DISPLAY_HELP, "CELL_EMAIL_BCON");
            AddText(text);
            Function.Call(Hash.END_TEXT_COMMAND_DISPLAY_HELP, 0, false, false, 150);
        }

        public static void Clear()
        {
            Function.Call(Hash.CLEAR_ALL_HELP_MESSAGES);
        }
    }
}
