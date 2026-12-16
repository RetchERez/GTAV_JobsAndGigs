// Jobs & Gigs: per-character save schema (design 6.3). Pure: no game calls, unit-tested.
using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace JobsAndGigs.Data
{
    public enum DutyJob
    {
        None = 0,
        Delivery = 1,
        Taxi = 2,
        Trucking = 3,
        Courier = 4,
        Tow = 5,
        Paramedic = 6,
        Firefighter = 7,
        Bus = 8,
        Garbage = 9,
        CashTransit = 10,
        Chauffeur = 11,
        Vigilante = 12,
        Mechanic = 13,
        AirCargo = 14,
        Forklift = 15,
        PaperRoute = 16
    }

    [DataContract]
    public sealed class JobStats
    {
        public const int MaxRatingHistory = 50;
        public const double DefaultRating = 4.0;

        [DataMember] public int Completed;
        [DataMember] public int Failed;
        [DataMember] public int Interrupted;
        [DataMember] public long Earned;
        [DataMember] public List<int> RatingHistory = new List<int>();
        [DataMember] public int BestPay;
        [DataMember] public double LongestRun;

        public void EnsureLists()
        {
            if (RatingHistory == null) RatingHistory = new List<int>();
        }

        /// <summary>Average of the last 50 ratings (1-5); defaults to 4.0 for new players (design 7.4).</summary>
        public double AverageRating()
        {
            if (RatingHistory == null || RatingHistory.Count == 0) return DefaultRating;
            int sum = 0;
            for (int i = 0; i < RatingHistory.Count; i++) sum += RatingHistory[i];
            return (double)sum / RatingHistory.Count;
        }

        /// <summary>Adds a clamped 1-5 star rating and trims history to the last 50 entries.</summary>
        public void AddRating(int stars)
        {
            EnsureLists();
            if (stars < 1) stars = 1;
            if (stars > 5) stars = 5;
            RatingHistory.Add(stars);
            while (RatingHistory.Count > MaxRatingHistory) RatingHistory.RemoveAt(0);
        }
    }

    [DataContract]
    public sealed class TruckLoadCounts
    {
        [DataMember] public int Tanker;
        [DataMember] public int Container;
        [DataMember] public int Flatbed;
    }

    [DataContract]
    public sealed class SavedSettings
    {
        [DataMember] public bool? Tips;
        [DataMember] public bool? AutoAccept;
        [DataMember] public bool? StreetHails;
        [DataMember] public bool? ShowStartBlips;
        [DataMember] public bool? JobBars;
        [DataMember] public bool? NpcVoices;
        [DataMember] public bool? VehiclePrompts;
        [DataMember] public bool? WorkOutfits;
    }

    [DataContract]
    public sealed class SavedOutfit
    {
        [DataMember] public int Job;
        [DataMember] public int[] Parts;
    }

    [DataContract]
    public sealed class CharacterSave
    {
        public const int CurrentVersion = 1;
        public static readonly DutyJob[] AllJobs =
        {
            DutyJob.Delivery, DutyJob.Taxi, DutyJob.Trucking, DutyJob.Courier, DutyJob.Tow, DutyJob.Paramedic,
            DutyJob.Firefighter, DutyJob.Bus, DutyJob.Garbage, DutyJob.CashTransit, DutyJob.Chauffeur, DutyJob.Vigilante,
            DutyJob.Mechanic, DutyJob.AirCargo, DutyJob.PaperRoute
        };

        [DataMember] public int Version = CurrentVersion;
        [DataMember] public string ModVersion = "0.1.0";
        [DataMember] public string Character = "franklin";
        [DataMember] public string CreatedUtc;
        [DataMember] public int SaveCount;
        [DataMember] public ulong RngState;
        [DataMember] public int TipsSeen;

        [DataMember] public JobStats Delivery = new JobStats();
        [DataMember] public JobStats Taxi = new JobStats();
        [DataMember] public JobStats Trucking = new JobStats();
        [DataMember] public JobStats Courier = new JobStats();
        [DataMember] public JobStats Tow = new JobStats();
        [DataMember] public JobStats Paramedic = new JobStats();
        [DataMember] public JobStats Firefighter = new JobStats();
        [DataMember] public JobStats Bus = new JobStats();
        [DataMember] public JobStats Garbage = new JobStats();
        [DataMember] public JobStats CashTransit = new JobStats();
        [DataMember] public JobStats Chauffeur = new JobStats();
        [DataMember] public JobStats Vigilante = new JobStats();
        [DataMember] public JobStats Mechanic = new JobStats();
        [DataMember] public JobStats AirCargo = new JobStats();
        [DataMember] public JobStats Forklift = new JobStats();
        [DataMember] public JobStats PaperRoute = new JobStats();

        /// <summary>In-game date (ticks) until which the cash company won't hire this character. 0 = never robbed them.</summary>
        [DataMember] public long CashBanUntil;
        [DataMember] public TruckLoadCounts TruckLoadsByType = new TruckLoadCounts();

        // Resets on a new in-game day (yyyy-MM-dd stamp from GTA.World.CurrentDate).
        [DataMember] public string TodayDay;
        [DataMember] public int TodayEarned;
        [DataMember] public int TodayJobs;
        [DataMember] public int TodayRatingSum;
        [DataMember] public int TodayRatingCount;

        [DataMember] public SavedSettings Settings = new SavedSettings();

        [DataMember] public List<SavedOutfit> Outfits = new List<SavedOutfit>();
        /// <summary>What they wore before the work outfit went on, and that outfit. Both null while they wear their own clothes.</summary>
        [DataMember] public int[] OwnClothes;
        [DataMember] public int[] WornOutfit;
        /// <summary>What actually went on with WornOutfit: a part the game turned down stays as it was. Null in older saves.</summary>
        [DataMember] public int[] WornParts;

        public int[] OutfitFor(DutyJob job)
        {
            for (int i = 0; Outfits != null && i < Outfits.Count; i++) if (Outfits[i] != null && Outfits[i].Job == (int)job) return Outfits[i].Parts;
            return null;
        }

        public void SetOutfit(DutyJob job, int[] parts)
        {
            if (Outfits == null) Outfits = new List<SavedOutfit>();
            for (int i = Outfits.Count - 1; i >= 0; i--) if (Outfits[i] == null || Outfits[i].Job == (int)job) Outfits.RemoveAt(i);
            if (parts != null) Outfits.Add(new SavedOutfit { Job = (int)job, Parts = parts });
        }

        public void EnsureDefaults(string characterKey)
        {
            if (string.IsNullOrEmpty(Character)) Character = characterKey;
            if (Delivery == null) Delivery = new JobStats();
            if (Taxi == null) Taxi = new JobStats();
            if (Trucking == null) Trucking = new JobStats();
            if (Courier == null) Courier = new JobStats();
            if (Tow == null) Tow = new JobStats();
            if (Paramedic == null) Paramedic = new JobStats();
            if (Firefighter == null) Firefighter = new JobStats();
            if (Bus == null) Bus = new JobStats();
            if (Garbage == null) Garbage = new JobStats();
            if (CashTransit == null) CashTransit = new JobStats();
            if (Chauffeur == null) Chauffeur = new JobStats();
            if (Vigilante == null) Vigilante = new JobStats();
            if (Mechanic == null) Mechanic = new JobStats();
            if (AirCargo == null) AirCargo = new JobStats();
            if (Forklift == null) Forklift = new JobStats();
            if (PaperRoute == null) PaperRoute = new JobStats();
            for (int i = 0; i < AllJobs.Length; i++) ForJob(AllJobs[i]).EnsureLists();
            if (TruckLoadsByType == null) TruckLoadsByType = new TruckLoadCounts();
            if (Settings == null) Settings = new SavedSettings();
            if (RngState == 0) RngState = Core.Rng.NewState();
        }

        public JobStats ForJob(DutyJob job)
        {
            switch (job)
            {
                case DutyJob.Delivery: return Delivery;
                case DutyJob.Taxi: return Taxi;
                case DutyJob.Trucking: return Trucking;
                case DutyJob.Courier: return Courier;
                case DutyJob.Tow: return Tow;
                case DutyJob.Paramedic: return Paramedic;
                case DutyJob.Firefighter: return Firefighter;
                case DutyJob.Bus: return Bus;
                case DutyJob.Garbage: return Garbage;
                case DutyJob.CashTransit: return CashTransit;
                case DutyJob.Chauffeur: return Chauffeur;
                case DutyJob.Vigilante: return Vigilante;
                case DutyJob.Mechanic: return Mechanic;
                case DutyJob.AirCargo: return AirCargo;
                case DutyJob.Forklift: return Forklift;
                case DutyJob.PaperRoute: return PaperRoute;
                default: return null;
            }
        }

        /// <summary>Resets today's counters when the in-game date changes.</summary>
        public bool RefreshToday(string dayStamp)
        {
            if (string.IsNullOrEmpty(dayStamp) || dayStamp == TodayDay) return false;
            TodayDay = dayStamp;
            TodayEarned = 0;
            TodayJobs = 0;
            TodayRatingSum = 0;
            TodayRatingCount = 0;
            return true;
        }

        public double TodayAverageRating()
        {
            return TodayRatingCount > 0 ? (double)TodayRatingSum / TodayRatingCount : 0.0;
        }
    }
}
