// Jobs & Gigs: decides whether the mod may act this tick, and why not.
// Never runs in GTA Online, story missions, side jobs (including vanilla taxi/towing/trafficking),
// minigames, Director Mode, or as anyone other than Michael, Franklin or Trevor.
using GTA;
using GTA.Native;

namespace JobsAndGigs.Core
{
    public enum PauseReason
    {
        None,             // open: the mod may act
        Online,           // GTA Online session: the mod switches itself off for good
        Mission,          // story or strand mission
        RandomEvent,
        CharacterSwitch,
        Cutscene,
        FadedOut,
        PlayerNotPlaying, // dead, arrested, or no ped
        NoControl,
        Minigame,
        SideJob,          // a blocking mission, odd-job or activity script
        DirectorMode,
        NotProtagonist    // anyone other than Michael, Franklin or Trevor
    }

    public static class PauseGate
    {
        private static int _scriptsCheckedAt = -100000;
        private static string _runningScript;
        private static int[] _hashes;
        private static int[] _protagonists;
        private static int _taxiModelHash;

        /// <summary>The game script that last paused the mod (for the log).</summary>
        public static string LastScript { get { return _runningScript; } }

        /// <summary>Checked every tick; all calls are cheap reads (the script list is checked twice a second).</summary>
        public static PauseReason Check()
        {
            if (Function.Call<bool>(Hash.NETWORK_IS_SESSION_STARTED)) return PauseReason.Online;

            if (Game.IsMissionActive) return PauseReason.Mission;
            if (Game.IsRandomEventActive) return PauseReason.RandomEvent;
            if (Function.Call<bool>(Hash.IS_MINIGAME_IN_PROGRESS)) return PauseReason.Minigame;
            if (Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS)) return PauseReason.CharacterSwitch;
            // Playing, not "active": near a mission start the game loads its cutscene in the background and already calls that active.
            if (Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING)) return PauseReason.Cutscene;
            if (Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT)) return PauseReason.FadedOut;

            Player player = Game.Player;
            if (!Function.Call<bool>(Hash.IS_PLAYER_PLAYING, player)) return PauseReason.PlayerNotPlaying;
            if (ProtagonistKey(player.Character) == null) return PauseReason.NotProtagonist;
            if (SideJobRunning()) return _runningScript == "director_mode" ? PauseReason.DirectorMode : PauseReason.SideJob;
            if (!player.CanControlCharacter) return PauseReason.NoControl;

            return PauseReason.None;
        }

        /// <summary>Returns "michael", "franklin", "trevor", or null if not a story protagonist.</summary>
        public static string ProtagonistKey(Ped ped)
        {
            if (ped == null || !ped.Exists()) return null;
            if (_protagonists == null)
            {
                _protagonists = new int[FreeRoamRules.Protagonists.Length];
                for (int i = 0; i < _protagonists.Length; i++)
                    _protagonists[i] = Game.GenerateHash(FreeRoamRules.Protagonists[i]);
            }
            int model = ped.Model.Hash;
            for (int i = 0; i < _protagonists.Length; i++)
                if (_protagonists[i] == model) return FreeRoamRules.CharacterKeys[i];
            return null;
        }

        /// <summary>Design 6.1: rideshare pauses while the player is in a vanilla taxi model, leaving Downtown Cab Co. to Rockstar.</summary>
        public static bool IsInVanillaTaxi(Ped ped)
        {
            if (ped == null || !ped.Exists()) return false;
            Vehicle veh = ped.CurrentVehicle;
            if (veh == null || !veh.Exists()) return false;
            if (_taxiModelHash == 0) _taxiModelHash = Game.GenerateHash("taxi");
            return veh.Model.Hash == _taxiModelHash;
        }

        /// <summary>Any blocking game script running (FreeRoamRules.Blocking). Checked every 500 ms.</summary>
        private static bool SideJobRunning()
        {
            int now = Game.GameTime;
            if (now - _scriptsCheckedAt < 500) return _runningScript != null;
            _scriptsCheckedAt = now;
            if (_hashes == null)
            {
                _hashes = new int[FreeRoamRules.Blocking.Length];
                for (int i = 0; i < _hashes.Length; i++)
                    _hashes[i] = Game.GenerateHash(FreeRoamRules.Blocking[i]);
            }
            for (int i = 0; i < _hashes.Length; i++)
            {
                if (Function.Call<int>(Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH, _hashes[i]) > 0)
                {
                    _runningScript = FreeRoamRules.Blocking[i];
                    return true;
                }
            }
            _runningScript = null;
            return false;
        }

        /// <summary>Rockstar never offers work during a minigame, a character switch, or while the player has no control
        /// (a phone call, a shop menu, a scripted moment). Checked right before an offer as well as by the gate.</summary>
        public static bool OffersBlocked()
        {
            return Function.Call<bool>(Hash.IS_MINIGAME_IN_PROGRESS)
                || Function.Call<bool>(Hash.IS_PLAYER_SWITCH_IN_PROGRESS)
                || !Function.Call<bool>(Hash.IS_PLAYER_CONTROL_ON, Game.Player)
                || Function.Call<bool>(Hash.IS_CUTSCENE_PLAYING);
        }

        /// <summary>True when a pause must clear mod entities and end any active job as interrupted/failed.</summary>
        public static bool ClearsWorld(PauseReason r)
        {
            return r == PauseReason.Online || r == PauseReason.Mission
                || r == PauseReason.CharacterSwitch || r == PauseReason.Minigame || r == PauseReason.SideJob
                || r == PauseReason.DirectorMode || r == PauseReason.NotProtagonist || r == PauseReason.PlayerNotPlaying;
        }
    }
}
