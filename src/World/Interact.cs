// Jobs & Gigs: walk-up job starts (Port depot office, taxi ranks) and optional short-range start blips
// (design 6.6, 8.2, 8.3). Zero floating 3D markers — native top-left help prompts only.
using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using JobsAndGigs.Core;
using JobsAndGigs.Data;
using JobsAndGigs.Rules;
using JobsAndGigs.UI;

namespace JobsAndGigs.World
{
    public sealed class Interact
    {
        // Jetsam Terminal freight headquarters & flat container apron on Buccaneer Way, Port of Los Santos.
        public static readonly Vector3 DefaultPortOffice = new Vector3(1172.85f, -3108.62f, 5.80f);
        public static readonly Vector3 DefaultTruckYard = new Vector3(1199.87f, -3107.25f, 5.55f);
        public static readonly Vector3 DefaultTrailerYard = new Vector3(1199.87f, -3122.50f, 5.55f);

        private const float PromptRadius = 3.6f;
        private const float PromptMaxDz = 4.5f;

        private readonly List<Blip> _startBlips = new List<Blip>();
        private bool _blipsVisible;

        public Vector3 DepotOfficePos(StopDb stops)
        {
            if (stops != null)
            {
                List<Stop> depots = stops.OfType(StopType.Depot);
                for (int i = 0; i < depots.Count; i++)
                    if (depots[i].HasFlag("office") || depots.Count == 1)
                        return new Vector3(depots[i].X, depots[i].Y, depots[i].Z);
            }
            return DefaultPortOffice;
        }

        public void GetDepotSpawns(StopDb stops, out Vector3 truckPos, out float truckHeading, out Vector3 trailerPos, out float trailerHeading)
        {
            truckPos = DefaultTruckYard; truckHeading = 90f;
            trailerPos = DefaultTrailerYard; trailerHeading = 90f;
            if (stops == null) return;
            List<Stop> depots = stops.OfType(StopType.Depot);
            for (int i = 0; i < depots.Count; i++)
            {
                Stop s = depots[i];
                if (s.HasFlag("truck")) { truckPos = new Vector3(s.X, s.Y, s.Z); truckHeading = s.Heading; }
                else if (s.HasFlag("trailer")) { trailerPos = new Vector3(s.X, s.Y, s.Z); trailerHeading = s.Heading; }
            }
        }

        public void RefreshStartBlips(StopDb stops, bool showStartBlips, bool offDuty, Config config = null)
        {
            bool shouldShow = showStartBlips && offDuty;
            if (!shouldShow)
            {
                if (_blipsVisible) ClearStartBlips();
                return;
            }
            // Only create blips once until cleared (e.g. on duty or stops.dat reload) so map blips never flicker.
            if (_blipsVisible) return;

            ClearStartBlips();
            _blipsVisible = true;

            // Port of Los Santos depot blip (short-range), unless Trucking is switched off in the INI.
            Vector3 depotPos = DepotOfficePos(stops);
            Blip depotBlip = config == null || config.TruckingEnabled ? GTA.World.CreateBlip(depotPos) : null;
            if (depotBlip != null && depotBlip.Exists())
            {
                depotBlip.Sprite = BlipSprite.Truck;
                depotBlip.Color = BlipColor.White;
                depotBlip.IsShortRange = true;
                depotBlip.Name = Lang.T("brand.trucking");
                _startBlips.Add(depotBlip);
            }

            // Taxi rank start blips (short-range).
            if (stops != null)
            {
                List<Stop> ranks = stops.OfType(StopType.TaxiRank);
                for (int i = 0; i < ranks.Count && (config == null || config.TaxiEnabled); i++)
                {
                    Stop r = ranks[i];
                    if (!Metro.City(r.X, r.Y)) continue;
                    Blip b = GTA.World.CreateBlip(new Vector3(r.X, r.Y, r.Z));
                    if (b != null && b.Exists())
                    {
                        b.Sprite = BlipSprite.Cab;
                        b.Color = BlipColor.Yellow;
                        b.IsShortRange = true;
                        b.Name = Lang.T("brand.taxi");
                        _startBlips.Add(b);
                    }
                }

                List<Stop> bases = stops.OfType(StopType.Base);
                for (int i = 0; i < bases.Count; i++)
                {
                    JobInfo info = VehicleStart.InfoFor(bases[i]);
                    if (info == null || config != null && !config.IsEnabled(info.Job)) continue;
                    Blip b = GTA.World.CreateBlip(new Vector3(bases[i].X, bases[i].Y, bases[i].Z));
                    if (b == null || !b.Exists()) continue;
                    b.Sprite = BaseSprite(info.Job);
                    b.Color = BlipColor.White;
                    b.IsShortRange = true;
                    b.Name = Lang.T("job." + info.Key + ".name");
                    _startBlips.Add(b);
                }
            }
        }

        internal static BlipSprite BaseSprite(DutyJob job)
        {
            switch (job)
            {
                case DutyJob.Courier: return BlipSprite.Package;
                case DutyJob.Tow: return BlipSprite.TowTruck;
                case DutyJob.Paramedic: return BlipSprite.Hospital;
                case DutyJob.Firefighter: return BlipSprite.FirePit;
                case DutyJob.Bus: return BlipSprite.Bus;
                case DutyJob.Garbage: return BlipSprite.GarbageTruck;
                case DutyJob.CashTransit: return BlipSprite.ArmoredTruck;
                case DutyJob.Chauffeur: return BlipSprite.Limo;
                case DutyJob.Mechanic: return BlipSprite.Repair;
                case DutyJob.AirCargo: return BlipSprite.Plane;
                case DutyJob.Forklift: return BlipSprite.Warehouse;
                case DutyJob.PaperRoute: return BlipSprite.Triathlon;
                default: return BlipSprite.PoliceStation;
            }
        }

        public void ClearStartBlips()
        {
            for (int i = 0; i < _startBlips.Count; i++)
            {
                try { if (_startBlips[i] != null && _startBlips[i].Exists()) _startBlips[i].Delete(); } catch { }
            }
            _startBlips.Clear();
            _blipsVisible = false;
        }

        /// <summary>Checks walk-up prompts when idle and no menu is open (Port depot, taxi ranks, and restaurant doors).</summary>
        public void UpdateWalkUps(
            StopDb stops,
            Config config,
            DutyJob currentDuty,
            bool jobActive,
            bool menuOpen,
            Action openTruckingLoads,
            Action startTaxiDuty,
            Action<Stop> startRestaurantDelivery = null)
        {
            if (jobActive || menuOpen) return;
            Ped ped = Game.Player.Character;
            if (ped == null || !ped.Exists() || ped.IsInVehicle()) return;

            Vector3 pos = ped.Position;

            // Port of Los Santos depot office door -> Trucking load menu.
            if (config.TruckingEnabled)
            {
                Vector3 office = DepotOfficePos(stops);
                if (SpotResolver.WithinTrigger(pos, office, PromptRadius, PromptMaxDz))
                {
                    Help.ShowThisFrame(Lang.T("interact.depot"));
                    if (Game.IsControlJustPressed(Control.Context) && openTruckingLoads != null)
                    {
                        Help.Clear();
                        openTruckingLoads();
                    }
                    return;
                }
            }

            // Taxi ranks -> quick-start Strangr duty.
            if (config.TaxiEnabled && currentDuty != DutyJob.Taxi && stops != null)
            {
                List<Stop> ranks = stops.OfType(StopType.TaxiRank);
                for (int i = 0; i < ranks.Count; i++)
                {
                    Stop r = ranks[i];
                    if (!Metro.City(r.X, r.Y)) continue;
                    if (SpotResolver.WithinTrigger(pos, new Vector3(r.X, r.Y, r.Z), PromptRadius, PromptMaxDz))
                    {
                        Help.ShowThisFrame(Lang.T("interact.taxiRank"));
                        if (Game.IsControlJustPressed(Control.Context) && startTaxiDuty != null)
                        {
                            Help.Clear();
                            startTaxiDuty();
                        }
                        return;
                    }
                }
            }

            // Restaurant doors while off duty -> walk-up Lukewarm delivery start right from that restaurant (M7).
            if (config.DeliveryEnabled && currentDuty == DutyJob.None && stops != null && startRestaurantDelivery != null)
            {
                List<Stop> rests = stops.OfType(StopType.Restaurant);
                for (int i = 0; i < rests.Count; i++)
                {
                    Stop rest = rests[i];
                    if (rest.NearRivals || !Metro.City(rest.X, rest.Y)) continue; // off duty, its crew is not at peace with the player
                    if (SpotResolver.WithinTrigger(pos, new Vector3(rest.X, rest.Y, rest.Z), PromptRadius, PromptMaxDz))
                    {
                        Help.ShowThisFrame(Lang.T("interact.restaurant"));
                        if (Game.IsControlJustPressed(Control.Context))
                        {
                            Help.Clear();
                            startRestaurantDelivery(rest);
                        }
                        return;
                    }
                }
            }
        }
    }
}
