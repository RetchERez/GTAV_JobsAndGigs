// Jobs & Gigs: taxi passenger comfort scoring (design 8.2). Pure, unit-tested.
namespace JobsAndGigs.Rules
{
    public enum TaxiMood
    {
        Hurry,
        Relaxed
    }

    public enum ComfortEvent
    {
        Collision,
        Airborne,
        HitPed,
        Gunfire,
        WantedGained,
        HighSpeed10s,
        ArrivedFast
    }

    public enum ComfortBand
    {
        Fine,       // > 0.7
        Mild,       // <= 0.7
        Strong,     // <= 0.4
        BailOut     // <= 0.2
    }

    public static class ComfortRules
    {
        public const double MildThreshold = 0.70;
        public const double StrongThreshold = 0.40;
        public const double BailOutThreshold = 0.20;

        public static double Delta(TaxiMood mood, ComfortEvent ev)
        {
            bool hurry = mood == TaxiMood.Hurry;
            switch (ev)
            {
                case ComfortEvent.Collision: return hurry ? -0.15 : -0.25;
                case ComfortEvent.Airborne: return hurry ? -0.05 : -0.20;
                case ComfortEvent.HitPed: return hurry ? -0.40 : -0.50;
                case ComfortEvent.Gunfire: return hurry ? -0.30 : -0.40;
                case ComfortEvent.WantedGained: return hurry ? -0.30 : -0.40;
                case ComfortEvent.HighSpeed10s: return hurry ? 0.0 : -0.05;
                case ComfortEvent.ArrivedFast: return hurry ? 0.20 : 0.0;
                default: return 0.0;
            }
        }

        public static double Apply(double comfort, TaxiMood mood, ComfortEvent ev)
        {
            double next = comfort + Delta(mood, ev);
            if (next < 0.0) return 0.0;
            if (next > 1.0) return 1.0;
            return next;
        }

        public static ComfortBand Band(double comfort)
        {
            if (comfort <= BailOutThreshold) return ComfortBand.BailOut;
            if (comfort <= StrongThreshold) return ComfortBand.Strong;
            if (comfort <= MildThreshold) return ComfortBand.Mild;
            return ComfortBand.Fine;
        }
    }
}
