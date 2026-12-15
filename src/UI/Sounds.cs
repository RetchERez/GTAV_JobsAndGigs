// Jobs & Gigs: GTA frontend sounds played via PLAY_SOUND_FRONTEND.
// Candidate offer/paid sounds are all verified in RESEARCH_FINDINGS A.7b and tested by ear in M1.
using System;
using GTA.Native;

namespace JobsAndGigs.UI
{
    public enum SoundCue
    {
        OfferTextTone,
        OfferPhoneAccept,
        PaidMoneyTotal,
        PaidCheckpointPerfect
    }

    public static class Sounds
    {
        public static Func<bool> Enabled = () => true;

        public static void Play(SoundCue cue)
        {
            if (!Enabled()) return;
            string name, set;
            GetSound(cue, out name, out set);
            PlayRaw(name, set);
        }

        public static void GetSound(SoundCue cue, out string name, out string set)
        {
            switch (cue)
            {
                case SoundCue.OfferTextTone:
                    name = "Text_Arrive_Tone";
                    set = null;
                    break;
                case SoundCue.OfferPhoneAccept:
                    name = "Menu_Accept";
                    set = "Phone_SoundSet_Default";
                    break;
                case SoundCue.PaidCheckpointPerfect:
                    name = "CHECKPOINT_PERFECT";
                    set = "HUD_MINI_GAME_SOUNDSET";
                    break;
                default:
                    name = "ROBBERY_MONEY_TOTAL";
                    set = "HUD_FRONTEND_CUSTOM_SOUNDSET";
                    break;
            }
        }

        public static void PlayRaw(string name, string set)
        {
            try
            {
                if (string.IsNullOrEmpty(set))
                    Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, name, 0, true);
                else
                    Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, name, set, true);
            }
            catch { }
        }
    }
}
