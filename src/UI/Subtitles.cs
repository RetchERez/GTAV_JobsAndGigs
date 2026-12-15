// Jobs & Gigs: native GTA bottom-centre subtitles for passenger and customer lines (v1.0 text only).
using System.Collections.Generic;
using GTA.Native;
using JobsAndGigs.Core;

namespace JobsAndGigs.UI
{
    public static class Subtitles
    {
        public static void Show(string text, int durationMs = 4000, bool drawImmediately = true)
        {
            if (string.IsNullOrEmpty(text)) return;
            Function.Call(Hash.BEGIN_TEXT_COMMAND_PRINT, "CELL_EMAIL_BCON");
            List<string> pieces = NotifyQueue.Pieces(text, 99, 10);
            for (int i = 0; i < pieces.Count; i++) Function.Call(Hash.ADD_TEXT_COMPONENT_SUBSTRING_PLAYER_NAME, pieces[i]);
            Function.Call(Hash.END_TEXT_COMMAND_PRINT, durationMs, drawImmediately);
        }
    }
}
