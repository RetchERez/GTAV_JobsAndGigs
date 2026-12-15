// Jobs & Gigs: cleanup markers that need no memory patching.
//   Peds:     a JG_ relationship group (hash via joaat, stable across script reloads).
//   Vehicles: a plate "JG" + 2 digits + 2 capital letters, e.g. JG01TR (6 chars, within 8-char limit).
// Distinct from Fronts & Rivals (FR_ / FR) so both mods coexist cleanly.
// Pure: no game calls, unit-tested.
namespace JobsAndGigs.World
{
    public static class Markers
    {
        public const string CustomersGroup = "JG_CUSTOMERS";
        public const string PassengersGroup = "JG_PASSENGERS";
        public const string DevGroup = "JG_DEV";
        public const string HostileGroup = "JG_HOSTILE"; // cash truck robbers and wanted suspects

        public static readonly string[] AllGroups = { CustomersGroup, PassengersGroup, DevGroup, HostileGroup };

        private static readonly int[] AllGroupHashes =
        {
            Hash(CustomersGroup), Hash(PassengersGroup), Hash(DevGroup), Hash(HostileGroup)
        };

        public static bool IsModGroup(int hash)
        {
            for (int i = 0; i < AllGroupHashes.Length; i++)
                if (AllGroupHashes[i] == hash) return true;
            return false;
        }

        /// <summary>Jenkins one-at-a-time hash (joaat), lower-cased like GTA's Game.GenerateHash.</summary>
        public static int Hash(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            uint h = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= 'A' && c <= 'Z') c = (char)(c + 32);
                h += c;
                h += h << 10;
                h ^= h >> 6;
            }
            h += h << 3;
            h ^= h >> 11;
            h += h << 15;
            return unchecked((int)h);
        }

        /// <summary>2-letter role codes used on plates.</summary>
        public const string RoleTruck = "TR", RoleTrailer = "TL", RoleDev = "DV", RoleWork = "WK";

        /// <summary>"JG" + 2 digits (00-99) + 2-letter role code. 6 characters.</summary>
        public static string MakePlate(int number, string roleCode)
        {
            if (number < 0) number = 0;
            if (number > 99) number = 99;
            if (string.IsNullOrEmpty(roleCode) || roleCode.Length != 2) roleCode = RoleDev;
            return "JG" + (number < 10 ? "0" : "") + number + roleCode.ToUpperInvariant();
        }

        /// <summary>True only for exact Jobs & Gigs plates: JG, 2 digits, 2 uppercase letters.
        /// Never matches player custom plates or Fronts & Rivals (FR) plates.</summary>
        public static bool IsModPlate(string plate)
        {
            if (plate == null) return false;
            string p = plate.Trim();
            if (p.Length != 6) return false;
            if (p[0] != 'J' || p[1] != 'G') return false;
            if (p[2] < '0' || p[2] > '9' || p[3] < '0' || p[3] > '9') return false;
            if (p[4] < 'A' || p[4] > 'Z' || p[5] < 'A' || p[5] > 'Z') return false;
            return true;
        }
    }
}
