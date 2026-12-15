// Jobs & Gigs: where the towns are. Jobs stay inside the one they start in, so nobody is sent out on a country road for a pizza.
// Trucking and Air Cargo are long-distance work and don't use this. Pure, unit-tested against the shipped stops.dat.
using System;
using JobsAndGigs.Data;

namespace JobsAndGigs.Rules
{
    public enum Town { None, LosSantos, SandyShores, Grapeseed, PaletoBay }

    public static class Metro
    {
        /// <summary>Los Santos ends at the Vinewood Hills houses and the Kortz Center; Chumash, the Tataviam freeway and Lake Vinewood's far side are out.</summary>
        public static Town At(float x, float y)
        {
            if (x >= -2300f && x <= 1500f && y >= -3600f && y <= 800f) return Town.LosSantos;
            if (x >= 1300f && x <= 2100f && y >= 3500f && y <= 4000f) return Town.SandyShores;
            if (x >= 1600f && x <= 2350f && y >= 4550f && y <= 5050f) return Town.Grapeseed;
            if (x >= -500f && x <= 250f && y >= 5950f && y <= 6700f) return Town.PaletoBay;
            return Town.None;
        }

        public static bool City(float x, float y) { return At(x, y) == Town.LosSantos; }

        /// <summary>For Delivery and Rideshare, which only work in Los Santos.</summary>
        public static readonly Predicate<Stop> InCity = s => City(s.X, s.Y);

        /// <summary>In the same town as the place it starts from, or in any town when that place is out in the country.</summary>
        public static bool Suits(float fromX, float fromY, Stop s)
        {
            Town from = At(fromX, fromY), to = At(s.X, s.Y);
            return to != Town.None && (from == Town.None || from == to);
        }
    }
}
