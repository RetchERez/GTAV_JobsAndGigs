// Jobs & Gigs: triggers the game's own ambient speech on NPCs using each ped's native voice bank.
// Ships zero audio files; silently does nothing if a ped's voice bank lacks a line.
// Controlled by [General] NpcVoices / Jobs > Settings > NPC voices.
using System;
using GTA;

namespace JobsAndGigs.UI
{
    public enum NpcSpeech
    {
        Greet,
        Thanks,
        Bye,
        Dismiss,
        Annoyed,
        Scared,
        Panic
    }

    public static class Speech
    {
        public static Func<bool> Enabled = () => true;

        public static void Say(Ped ped, NpcSpeech kind)
        {
            if (!Enabled()) return;
            if (ped == null || !ped.Exists() || ped.IsDead || ped.IsPlayer) return;
            try
            {
                if (ped.IsAnySpeechPlaying) return;
                string line;
                SpeechModifier mod = SpeechModifier.ForceNormal;
                switch (kind)
                {
                    case NpcSpeech.Greet:
                        line = "GENERIC_HI";
                        break;
                    case NpcSpeech.Thanks:
                        line = "GENERIC_THANKS";
                        break;
                    case NpcSpeech.Bye:
                        line = "GENERIC_BYE";
                        break;
                    case NpcSpeech.Dismiss:
                        line = "GENERIC_WHATEVER";
                        break;
                    case NpcSpeech.Annoyed:
                        line = "GENERIC_CURSE_MED";
                        break;
                    case NpcSpeech.Scared:
                        line = "GENERIC_SHOCKED_HIGH";
                        mod = SpeechModifier.ForceShouted;
                        break;
                    case NpcSpeech.Panic:
                        line = "GENERIC_FRIGHTENED_HIGH";
                        mod = SpeechModifier.ForceShouted;
                        break;
                    default:
                        return;
                }
                ped.PlayAmbientSpeech(line, mod);
            }
            catch
            {
                // Never let ambient speech errors interrupt gameplay.
            }
        }
    }
}
