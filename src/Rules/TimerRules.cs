// Jobs & Gigs: Rockstar's countdown timer bar rules (RESEARCH_v1.1 5.9). Pure, unit-tested.
// White, red under 60 s; the TIMER beep each second from 11 s to 5 s, then every half second.
using System;
using System.Globalization;

namespace JobsAndGigs.Rules
{
    public static class TimerRules
    {
        public const int RedBelowMs = 60000;
        public const int BeepFromMs = 11000;
        public const int FastBeepFromMs = 5000;

        /// <summary>Red under 60 s.</summary>
        public static bool IsRed(int msLeft) { return msLeft < RedBelowMs; }

        /// <summary>Which beep the time left belongs to, or -1 when there is none. A beep plays each time this changes to a value other than -1:
        /// at 11, 10, 9, 8, 7, 6 and 5 s, then at 4.5, 4, ... 0.5 s.</summary>
        public static int BeepSlot(int msLeft)
        {
            if (msLeft <= 0 || msLeft > BeepFromMs) return -1;
            if (msLeft > FastBeepFromMs) return (msLeft + 999) / 1000;        // 11 .. 6
            return 100 + (msLeft + 499) / 500;                                 // 110 (5 s) .. 101 (0.5 s)
        }

        /// <summary>The whole seconds shown: rounded up, so the bar reads 0:00 only when time is really out.</summary>
        public static int ShownSeconds(int msLeft) { return msLeft <= 0 ? 0 : (msLeft + 999) / 1000; }

        /// <summary>M:SS, or H:MM:SS from an hour up.</summary>
        public static string Format(int seconds)
        {
            if (seconds < 0) seconds = 0;
            int h = seconds / 3600, m = seconds / 60 % 60, s = seconds % 60;
            return h > 0
                ? h.ToString(CultureInfo.InvariantCulture) + ":" + m.ToString("00", CultureInfo.InvariantCulture) + ":" + s.ToString("00", CultureInfo.InvariantCulture)
                : m.ToString(CultureInfo.InvariantCulture) + ":" + s.ToString("00", CultureInfo.InvariantCulture);
        }
    }
}
