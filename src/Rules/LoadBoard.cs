// Jobs & Gigs: pure Port of Los Santos hourly load board generator (design 8.3). Unit-tested.
using System;
using System.Collections.Generic;
using JobsAndGigs.Core;
using JobsAndGigs.Data;

namespace JobsAndGigs.Rules
{
    public enum TruckCargoKind
    {
        Fuel,
        Container,
        Flatbed,
        Logs,
        Boxed
    }

    public sealed class TruckLoadOffer
    {
        public TruckCargoKind Kind;
        public Stop Destination;
        public string TrailerModel;
        public CargoWeight Weight;
        public double EstMiles;
        public int EstPay;
    }

    public sealed class LoadBoard
    {
        public const int LoadsPerRefresh = 3;

        private readonly List<TruckLoadOffer> _loads = new List<TruckLoadOffer>();
        private int _lastRefreshHour = -1;

        public List<TruckLoadOffer> Current { get { return _loads; } }

        public static string TrailerModelFor(TruckCargoKind kind, Random rng)
        {
            switch (kind)
            {
                case TruckCargoKind.Fuel: return "tanker";
                case TruckCargoKind.Container: return "docktrailer";
                case TruckCargoKind.Flatbed: return "trflat";
                case TruckCargoKind.Logs: return "trailerlogs";
                default:
                    int v = rng != null ? rng.Next(3) : 0;
                    return v == 0 ? "trailers" : (v == 1 ? "trailers2" : "trailers3");
            }
        }

        public static CargoWeight WeightFor(TruckCargoKind kind)
        {
            switch (kind)
            {
                case TruckCargoKind.Fuel:
                case TruckCargoKind.Logs:
                    return CargoWeight.Heavy;
                case TruckCargoKind.Container:
                    return CargoWeight.Light;
                default:
                    return CargoWeight.Medium;
            }
        }

        public static string RequiredFlagFor(TruckCargoKind kind)
        {
            switch (kind)
            {
                case TruckCargoKind.Fuel: return "tanker";
                case TruckCargoKind.Container: return "container";
                case TruckCargoKind.Flatbed: return "flatbed";
                case TruckCargoKind.Logs: return "logs";
                default: return "boxed";
            }
        }

        /// <summary>Refreshes the 3 port loads once per in-game hour (or forced).</summary>
        public bool RefreshIfNeeded(StopDb db, float depotX, float depotY, int gameHour, Config config, Random rng, bool force = false)
        {
            if (!force && _lastRefreshHour == gameHour && _loads.Count > 0) return false;
            _lastRefreshHour = gameHour;
            _loads.Clear();

            if (db == null || config == null || rng == null) return false;
            List<Stop> dests = db.OfType(StopType.TruckDest);
            if (dests.Count == 0) return false;

            TruckCargoKind[] kinds = { TruckCargoKind.Fuel, TruckCargoKind.Container, TruckCargoKind.Flatbed, TruckCargoKind.Logs, TruckCargoKind.Boxed };
            var usedDestIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int slot = 0; slot < LoadsPerRefresh; slot++)
            {
                TruckCargoKind kind = kinds[(slot + rng.Next(kinds.Length)) % kinds.Length];
                if (slot == 0) kind = TruckCargoKind.Fuel;
                else if (slot == 1) kind = TruckCargoKind.Container;
                else kind = rng.Next(3) == 0 ? TruckCargoKind.Logs : (rng.Next(2) == 0 ? TruckCargoKind.Flatbed : TruckCargoKind.Boxed);

                Stop dest = PickDest(dests, RequiredFlagFor(kind), gameHour, usedDestIds, rng);
                if (dest == null) dest = PickDest(dests, null, gameHour, usedDestIds, rng);
                if (dest == null) break;

                usedDestIds.Add(dest.Id);
                double miles = PayRules.RouteMiles(0, dest.Distance2D(depotX, depotY));
                PayRules.Payout pay = PayRules.Compute(config.TruckingBase, config.TruckingPerMile, miles, config.PayScale, 0, 1.0, false);

                _loads.Add(new TruckLoadOffer
                {
                    Kind = kind,
                    Destination = dest,
                    TrailerModel = TrailerModelFor(kind, rng),
                    Weight = WeightFor(kind),
                    EstMiles = miles,
                    EstPay = pay.Total
                });
            }
            return _loads.Count > 0;
        }

        private static Stop PickDest(List<Stop> dests, string requiredFlag, int hour, HashSet<string> used, Random rng)
        {
            var matches = new List<Stop>();
            for (int i = 0; i < dests.Count; i++)
            {
                Stop s = dests[i];
                if (s.Avoid || used.Contains(s.Id)) continue;
                if (StopPicker.IsRestrictedZone(s.X, s.Y)) continue;
                if (!s.IsOpenAt(hour)) continue;
                if (!string.IsNullOrEmpty(requiredFlag) && !s.HasFlag(requiredFlag)) continue;
                matches.Add(s);
            }
            if (matches.Count == 0) return null;
            return matches[rng.Next(matches.Count)];
        }
    }
}
