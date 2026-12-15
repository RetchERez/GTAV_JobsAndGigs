// Jobs & Gigs: the held "context" button, and whether another mod's menu is on screen.
using GTA;
using GTA.Native;

namespace JobsAndGigs.UI
{
    public static class Buttons
    {
        private const int NextCamera = 0, CharacterWheel = 19, Phone = 27, Context = 51;

        /// <summary>The in-game test's own button presses. Only ever set by the dev tools.</summary>
        public static bool RobotHeld, RobotTap;

        /// <summary>E or D-pad right pressed this frame.</summary>
        public static bool ContextTapped { get { return RobotTap || Game.IsControlJustPressed(Control.Context); } }

        /// <summary>LemonUI switches off nearly every control while one of its menus is open, whichever mod owns that menu.
        /// Three controls we never switch off ourselves are enough to notice, so no link to the other mod is needed.</summary>
        public static bool MenuOpen
        {
            get
            {
                return !Function.Call<bool>(Hash.IS_CONTROL_ENABLED, 0, Phone)
                    && !Function.Call<bool>(Hash.IS_CONTROL_ENABLED, 0, CharacterWheel)
                    && !Function.Call<bool>(Hash.IS_CONTROL_ENABLED, 0, NextCamera);
            }
        }

        /// <summary>E or D-pad right held. Ignored while a menu is open, where D-pad right changes menu options.</summary>
        public static bool ContextHeld
        {
            get
            {
                return RobotHeld || !MenuOpen && (Function.Call<bool>(Hash.IS_CONTROL_PRESSED, 0, Context)
                    || Function.Call<bool>(Hash.IS_DISABLED_CONTROL_PRESSED, 0, Context));
            }
        }
    }
}
