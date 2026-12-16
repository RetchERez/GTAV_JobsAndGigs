// Jobs & Gigs: the context button (E / D-pad right), whether another mod's menu is on screen,
// and a short grace after getting into a vehicle, so the press that got the player in never also accepts a job.
using GTA;
using GTA.Native;

namespace JobsAndGigs.UI
{
    public static class Buttons
    {
        private const int NextCamera = 0, CharacterWheel = 19, Phone = 27, Context = 51;

        /// <summary>After getting into a vehicle, the accept button is ignored this long.</summary>
        public const int EnterGraceMs = 3000;

        /// <summary>The in-game test's own button presses. Only ever set by the dev tools.</summary>
        public static bool RobotHeld, RobotTap;

        private static int _vehicle, _enteredAt;

        /// <summary>E or D-pad right pressed this frame.</summary>
        public static bool ContextTapped { get { return RobotTap || Game.IsControlJustPressed(Control.Context); } }

        /// <summary>E or D-pad right pressed this frame to say yes to something: not while a menu is open, and not in the first
        /// 3 s after getting into a vehicle.</summary>
        public static bool AcceptTapped
        {
            get
            {
                if (RobotTap) return true;
                if (JustEnteredVehicle || MenuOpen) return false;
                return Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 0, Context) || Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, Context);
            }
        }

        /// <summary>True in the first 3 s after the player got into a vehicle.</summary>
        public static bool JustEnteredVehicle
        {
            get { return !RobotTap && !RobotHeld && _vehicle != 0 && Game.GameTime - _enteredAt < EnterGraceMs; }
        }

        /// <summary>Call every tick: notices the player getting into a vehicle. Handles only, so nothing is allocated.</summary>
        public static void Track()
        {
            int ped = Function.Call<int>(Hash.PLAYER_PED_ID);
            int v = Function.Call<bool>(Hash.IS_PED_IN_ANY_VEHICLE, ped, false) ? Function.Call<int>(Hash.GET_VEHICLE_PED_IS_IN, ped, false) : 0;
            if (v == _vehicle) return;
            _vehicle = v;
            if (v != 0) _enteredAt = Game.GameTime;
        }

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

        /// <summary>E or D-pad right held. Ignored while a menu is open, where D-pad right changes menu options,
        /// and in the first 3 s after getting into a vehicle.</summary>
        public static bool ContextHeld
        {
            get
            {
                return RobotHeld || !MenuOpen && !JustEnteredVehicle && (Function.Call<bool>(Hash.IS_CONTROL_PRESSED, 0, Context)
                    || Function.Call<bool>(Hash.IS_DISABLED_CONTROL_PRESSED, 0, Context));
            }
        }
    }
}
