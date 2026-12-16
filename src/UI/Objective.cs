// Jobs & Gigs: the bottom-centre objective line, as Rockstar prints it ("Go to the ~y~hospital~s~."):
// printed once per state for 7.5 s, printed again when the player gets back to it, cleared when the job ends.
// Text comes in already coloured: ~y~ destination, ~b~ friendly person or vehicle, ~r~ enemy, ~g~ pickup.
using System.Collections.Generic;
using GTA.Native;
using JobsAndGigs.Core;

namespace JobsAndGigs.UI
{
    public static class Objective
    {
        public const int PrintMs = 7500;
        private const string Format = "CELL_EMAIL_BCON";

        private static string _current;            // the job's objective
        private static List<string> _currentPieces;
        private static string _override;           // "Get back in the vehicle." or "Lose the cops." while that matters more
        private static List<string> _overridePieces;
        private static string _printed;            // what was put on screen last, so Clear only removes our own line
        private static List<string> _printedPieces;

        /// <summary>The job's current objective, or null.</summary>
        public static string Current { get { return _current; } }

        /// <summary>True while JobRunner is showing its own line (out of the vehicle, wanted) instead of the job's.</summary>
        public static bool Overridden { get { return _override != null; } }

        /// <summary>Prints text as the objective. Ignored when it already is the objective, so a job can call it every tick.
        /// While JobRunner shows its own line, the new objective is kept and printed when that line goes.</summary>
        public static void Show(string text)
        {
            if (string.IsNullOrEmpty(text) || text == _current) return;
            _current = text;
            _currentPieces = NotifyQueue.Pieces(text, 99, 10);
            if (_override == null) Print(_current, _currentPieces);
        }

        /// <summary>Clears the objective from the screen (only if it is ours) and forgets it.</summary>
        public static void Clear()
        {
            _current = null;
            _currentPieces = null;
            _override = null;
            _overridePieces = null;
            if (_printed != null && OnScreen()) Function.Call(Hash.CLEAR_PRINTS);
            _printed = null;
            _printedPieces = null;
        }

        /// <summary>Prints the current objective again, e.g. when the player is back in the vehicle or has lost the police.</summary>
        public static void Repeat()
        {
            if (_override != null) Print(_override, _overridePieces);
            else if (_current != null) Print(_current, _currentPieces);
        }

        /// <summary>JobRunner only: shows a line that matters more than the job's own, without forgetting the job's.</summary>
        public static void ShowOverride(string text)
        {
            if (string.IsNullOrEmpty(text) || text == _override) return;
            _override = text;
            _overridePieces = NotifyQueue.Pieces(text, 99, 10);
            Print(_override, _overridePieces);
        }

        /// <summary>JobRunner only: the override is over; the job's objective comes back on screen.</summary>
        public static void EndOverride()
        {
            if (_override == null) return;
            _override = null;
            _overridePieces = null;
            if (_current != null) Print(_current, _currentPieces);
            else if (_printed != null && OnScreen()) { Function.Call(Hash.CLEAR_PRINTS); _printed = null; }
        }

        private static void Print(string text, List<string> pieces)
        {
            if (pieces == null) return;
            Function.Call(Hash.BEGIN_TEXT_COMMAND_PRINT, Format);
            for (int i = 0; i < pieces.Count; i++) Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, pieces[i]);
            Function.Call(Hash.END_TEXT_COMMAND_PRINT, PrintMs, true);
            _printed = text;
            _printedPieces = pieces;
        }

        /// <summary>Is our last printed line still on screen? Then clearing it can't wipe a line someone else printed.</summary>
        private static bool OnScreen()
        {
            if (_printedPieces == null) return false;
            Function.Call(Hash.BEGIN_TEXT_COMMAND_IS_MESSAGE_DISPLAYED, Format);
            for (int i = 0; i < _printedPieces.Count; i++) Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, _printedPieces[i]);
            return Function.Call<bool>(Hash.END_TEXT_COMMAND_IS_MESSAGE_DISPLAYED);
        }
    }
}
