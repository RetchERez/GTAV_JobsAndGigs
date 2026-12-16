// Jobs & Gigs: work uniforms. Each job has a ready-made one (Uniforms), and the player can save their own clothes for a job instead.
// It goes on when that work starts and their own clothes come back when it ends. Their own clothes are kept in the save file until they are back on, even through a restart.
using GTA;
using GTA.Native;
using JobsAndGigs.Core;
using JobsAndGigs.Data;

namespace JobsAndGigs.World
{
    public static class WorkOutfit
    {
        private const int FirstPart = 3, LastPart = 11;         // clothes only: face, beard and hair stay as they are
        private static readonly int[] Props = { 0, 1 };         // hats and glasses
        private static readonly int[] Telling = { 3, 4, 6, 11 }; // enough to recognise an outfit; hats fall off and parachutes get used
        private const int LeaveAlone = -2; // a hat slot holding a bike helmet: never saved as their hat, never taken off

        private static bool Helmet(Ped p) { return Function.Call<bool>(Hash.IS_PED_WEARING_HELMET, p); }

        private static int[] Read(Ped p)
        {
            var v = new int[(LastPart - FirstPart + 1) * 3 + Props.Length * 2];
            int n = 0;
            for (int c = FirstPart; c <= LastPart; c++)
            {
                v[n++] = Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, p, c);
                v[n++] = Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, p, c);
                v[n++] = Function.Call<int>(Hash.GET_PED_PALETTE_VARIATION, p, c);
            }
            bool helmet = Helmet(p);
            for (int i = 0; i < Props.Length; i++)
            {
                bool skip = helmet && Props[i] == 0;
                v[n++] = skip ? LeaveAlone : Function.Call<int>(Hash.GET_PED_PROP_INDEX, p, Props[i], 0);
                v[n++] = skip ? -1 : Function.Call<int>(Hash.GET_PED_PROP_TEXTURE_INDEX, p, Props[i]);
            }
            return v;
        }

        public static void Wear(Ped p, int[] v)
        {
            int n = 0;
            for (int c = FirstPart; c <= LastPart; c++, n += 3)
                if (Function.Call<bool>(Hash.IS_PED_COMPONENT_VARIATION_VALID, p, c, v[n], v[n + 1]))
                    Function.Call(Hash.SET_PED_COMPONENT_VARIATION, p, c, v[n], v[n + 1], v[n + 2]);
            bool helmet = Helmet(p);
            for (int i = 0; i < Props.Length; i++, n += 2)
            {
                if (v[n] == LeaveAlone || helmet && Props[i] == 0) continue; // riding: the helmet stays on
                if (v[n] < 0) Function.Call(Hash.CLEAR_PED_PROP, p, Props[i], 0);
                else Function.Call(Hash.SET_PED_PROP_INDEX, p, Props[i], v[n], v[n + 1], true, 0);
            }
        }

        private static bool Wearing(Ped p, int[] v)
        {
            for (int i = 0; i < Telling.Length; i++)
            {
                int c = Telling[i], n = (c - FirstPart) * 3;
                if (Function.Call<int>(Hash.GET_PED_DRAWABLE_VARIATION, p, c) != v[n] || Function.Call<int>(Hash.GET_PED_TEXTURE_VARIATION, p, c) != v[n + 1]) return false;
            }
            return true;
        }

        private static bool Good(int[] v) { return v != null && v.Length == (LastPart - FirstPart + 1) * 3 + Props.Length * 2; }

        /// <summary>Puts the work outfit on or takes it off, whichever is due. mayDress is false while the game is busy with a mission
        /// or cutscene; taking it off is still allowed then. True when the save changed.</summary>
        public static bool Update(CharacterSave save, DutyJob work, bool enabled, bool mayDress)
        {
            Ped p = Game.Player.Character;
            if (save == null || p == null || !p.Exists() || p.IsDead) return false;
            int[] outfit = enabled && work != DutyJob.None ? save.OutfitFor(work) ?? Uniforms.For(save.Character, work) : null;

            if (save.WornOutfit != null)
            {
                // Still the right one: leave it. Clothes the player changed on the way are theirs to keep.
                if (outfit != null && Good(save.WornOutfit) && Same(outfit, save.WornOutfit)) return false;
                int[] worn = Good(save.WornParts) ? save.WornParts : save.WornOutfit;
                if (Good(worn) && Good(save.OwnClothes) && Wearing(p, worn)) Wear(p, save.OwnClothes);
                save.WornOutfit = save.OwnClothes = save.WornParts = null;
                return true;
            }
            if (!mayDress || !Good(outfit) || Wearing(p, outfit)) return false;
            save.OwnClothes = Read(p);
            save.WornOutfit = outfit;
            Wear(p, outfit);
            save.WornParts = Read(p); // compared at the end of the shift, so a part the game refused can't strand their own clothes
            return true;
        }

        private static bool Same(int[] a, int[] b)
        {
            for (int i = 0; i < a.Length && i < b.Length; i++) if (a[i] != b[i]) return false;
            return a.Length == b.Length;
        }

        /// <summary>Saves what the character is wearing as the outfit for a job. Saving the same clothes again brings the uniform back: returns false.</summary>
        public static bool SaveFor(CharacterSave save, DutyJob job)
        {
            Ped p = Game.Player.Character;
            int[] old = save.OutfitFor(job);
            if (Good(old) && Wearing(p, old)) { save.SetOutfit(job, null); return false; }
            int[] now = Read(p);
            save.SetOutfit(job, now);
            Log.Write("Outfit for " + job + " (" + save.Character + "): " + string.Join(",", now));
            return true;
        }
    }
}
