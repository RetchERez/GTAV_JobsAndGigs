// Jobs & Gigs: save-format migrations. Pure: no game calls, unit-tested.
namespace JobsAndGigs.Data
{
    public static class Migrations
    {
        /// <summary>Upgrades a loaded save to CurrentVersion. Returns false if the file came from a newer mod version.</summary>
        public static bool Upgrade(CharacterSave save)
        {
            if (save == null) return false;
            if (save.Version > CharacterSave.CurrentVersion) return false;
            if (save.Version < 1) save.Version = 1;
            save.Version = CharacterSave.CurrentVersion;
            return true;
        }
    }
}
