// Jobs & Gigs: Rockstar's midsized "shard" for a finished job (MIDSIZED_MESSAGE scaleform): a white title with the job's name
// and a pay line, held 4 s (skippable with Accept when not on foot: on a pad Accept is also sprint), then wiped out, with CHECKPOINT_UNDER_THE_BRIDGE. Drawn each frame, never waits.
using System;
using GTA;
using GTA.Native;

namespace JobsAndGigs.UI
{
    public static class Shard
    {
        public const int HoldMs = 4000;
        private const int OutMs = 600, LoadGiveUpMs = 3000, SkipAfterMs = 500;
        private const int HudColourBlack = 2;
        private const int FrontendAccept = 201;

        private enum Stage { None, Loading, Showing, Out }

        private static Scaleform _movie;
        private static Stage _stage;
        private static string _title, _detail;
        private static Action _fallback;
        private static int _stageAt, _shownAt;
        private const int MaxBusyMs = LoadGiveUpMs + HoldMs + OutMs + 1000;

        /// <summary>True while a shard is loading or on screen. Never longer than the longest a shard can take, so nothing
        /// that waits on it can be held for good if the shard stopped being updated.</summary>
        public static bool Busy { get { return _stage != Stage.None && Game.GameTime - _shownAt < MaxBusyMs; } }

        /// <summary>Shows a "job done" shard. fallback runs instead (e.g. a feed message) if the game can't load the movie.</summary>
        public static void ShowPassed(string title, string detail, Action fallback = null)
        {
            Stop();
            _title = title ?? "";
            _detail = detail ?? "";
            _fallback = fallback;
            _movie = new Scaleform("MIDSIZED_MESSAGE");
            _stage = Stage.Loading;
            _stageAt = _shownAt = Game.GameTime;
        }

        /// <summary>Call every frame. gateOpen = free roam; a mission or cutscene takes the shard away.</summary>
        public static void Update(bool gateOpen)
        {
            if (_stage == Stage.None) return;
            int now = Game.GameTime;
            if (!gateOpen)
            {
                // Never shown: the pay line still goes to the feed. Once it was on screen, it just goes.
                Action fb = _stage == Stage.Loading ? _fallback : null;
                Stop();
                if (fb != null) fb();
                return;
            }

            if (_stage == Stage.Loading)
            {
                if (!_movie.IsLoaded)
                {
                    if (now - _stageAt < LoadGiveUpMs) return;
                    Action fb = _fallback;
                    Stop();
                    if (fb != null) fb();
                    return;
                }
                _movie.CallFunction("SHOW_SHARD_MIDSIZED_MESSAGE", _title, _detail, HudColourBlack, false, false);
                Sounds.PlayRaw("CHECKPOINT_UNDER_THE_BRIDGE", "HUD_MINI_GAME_SOUNDSET");
                _stage = Stage.Showing;
                _stageAt = now;
            }
            else if (_stage == Stage.Showing)
            {
                // On foot, Accept is sprint on a pad: there the shard plays out its 4 s.
                bool skip = now - _stageAt >= SkipAfterMs && !OnFoot()
                    && (Function.Call<bool>(Hash.IS_CONTROL_JUST_PRESSED, 2, FrontendAccept) || Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 2, FrontendAccept));
                if (skip || now - _stageAt >= HoldMs)
                {
                    _movie.CallFunction("SHARD_ANIM_OUT", HudColourBlack, 0.33f);
                    _stage = Stage.Out;
                    _stageAt = now;
                }
            }
            else if (now - _stageAt >= OutMs)
            {
                Stop();
                return;
            }

            if (Function.Call<bool>(Hash.IS_PAUSE_MENU_ACTIVE) || Function.Call<bool>(Hash.IS_HUD_HIDDEN)) return;
            _movie.Render2D();
        }

        private static bool OnFoot()
        {
            Ped ped = Game.Player.Character;
            return ped == null || !ped.Exists() || Function.Call<bool>(Hash.IS_PED_ON_FOOT, ped);
        }

        /// <summary>Takes the shard away at once and frees the movie.</summary>
        public static void Stop()
        {
            if (_movie != null) { try { _movie.Dispose(); } catch { } }
            _movie = null;
            _stage = Stage.None;
            _fallback = null;
        }
    }
}
