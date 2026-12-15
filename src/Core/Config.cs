// Jobs & Gigs: reads JobsAndGigs.ini. Bad or out-of-range values fall back to the design
// defaults and log a warning. Pure: no game calls, unit-tested.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using JobsAndGigs.Data;

namespace JobsAndGigs.Core
{
    /// <summary>Minimal INI reader: [Section], key=value, ';' or '#' comments. Case-insensitive.</summary>
    public sealed class IniFile
    {
        private readonly Dictionary<string, Dictionary<string, string>> _sections =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        public static IniFile Parse(string text)
        {
            var ini = new IniFile();
            Dictionary<string, string> current = null;
            if (text == null) return ini;
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    string name = line.Substring(1, line.Length - 2).Trim();
                    if (!ini._sections.TryGetValue(name, out current))
                    {
                        current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        ini._sections[name] = current;
                    }
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0 || current == null) continue;
                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                int comment = value.IndexOf(" ;", StringComparison.Ordinal);
                if (comment >= 0) value = value.Substring(0, comment).Trim();
                current[key] = value;
            }
            return ini;
        }

        public string Get(string section, string key)
        {
            Dictionary<string, string> s;
            string v;
            if (_sections.TryGetValue(section, out s) && s.TryGetValue(key, out v)) return v;
            return null;
        }
    }

    public sealed class Config
    {
        /// <summary>Keys reserved by Fronts & Rivals (O), GTA (M, Back, F1-F3, F5-F11) or SHVDN (F4, Insert).</summary>
        private static readonly string[] ReservedKeys = { "O", "M", "Back", "F4", "F11", "Insert" };

        // [General]
        public bool Enabled = true;
        public string Language = "auto";
        public string MenuKey = "None";
        public bool MenuButton = false;
        public bool Tips = true;
        public bool JobBars = true;
        public bool NpcVoices = true;

        // [Offers]
        public int OfferMinSeconds = 30;
        public int OfferMaxSeconds = 90;
        public int OfferAcceptSeconds = 20;
        public bool AutoAccept = false;

        // [Pay]
        public double PayScale = 1.0;
        public int DeliveryBase = 100;
        public int DeliveryPerMile = 65;
        public int TaxiBase = 60;
        public int TaxiPerMile = 55;
        public int TruckingBase = 300;
        public int TruckingPerMile = 230;
        public int DeliveryMaxTip = 30;
        public int TaxiMaxTip = 40;

        // [Delivery]
        public bool DeliveryEnabled = true;
        public int ColdMinutes = 8;
        public bool AllowBikes = true;

        // [Taxi]
        public bool TaxiEnabled = true;
        public bool StreetHails = true;
        public int FareDodgeChance = 3;
        public int MaxPassengers = 2;

        // [Trucking]
        public bool TruckingEnabled = true;
        public bool DepotTrucks = true;

        // [Courier] ... [PaperRoute]: one entry per row of JobTable.Work
        public sealed class WorkSettings
        {
            public bool Enabled = true;
            public int Base, PerMile, PerStop, MaxTip;
        }
        private readonly WorkSettings[] _work = NewWork();
        public bool VehiclePrompts = true;
        public bool CashTheft = true;
        public bool WorkOutfits = true;
        public int RobberyChance = 13;

        private static WorkSettings[] NewWork()
        {
            var w = new WorkSettings[JobTable.Work.Length];
            for (int i = 0; i < w.Length; i++)
            {
                JobInfo j = JobTable.Work[i];
                w[i] = new WorkSettings { Base = j.Base, PerMile = j.PerMile, PerStop = j.PerStop, MaxTip = j.MaxTip };
            }
            return w;
        }

        public WorkSettings Work(DutyJob job)
        {
            for (int i = 0; i < JobTable.Work.Length; i++) if (JobTable.Work[i].Job == job) return _work[i];
            return null;
        }

        public bool IsEnabled(DutyJob job)
        {
            switch (job)
            {
                case DutyJob.Delivery: return DeliveryEnabled;
                case DutyJob.Taxi: return TaxiEnabled;
                case DutyJob.Trucking: return TruckingEnabled;
                default: WorkSettings w = Work(job); return w != null && w.Enabled;
            }
        }

        // [Map]
        public bool ShowStartBlips = true;

#if DEVTOOLS
        // [Debug] (test builds only)
        public bool DevTools = false;
        public string RecordKey = "Decimal";
#endif

        public static bool IsReservedKey(string keyName)
        {
            if (string.IsNullOrEmpty(keyName)) return false;
            string trimmed = keyName.Trim();
            for (int i = 0; i < ReservedKeys.Length; i++)
                if (trimmed.Equals(ReservedKeys[i], StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Loads the INI at path. A missing file gives all defaults.</summary>
        public static Config Load(string path, Action<string> warn)
        {
            string text = null;
            try
            {
                if (File.Exists(path)) text = File.ReadAllText(path);
                else if (warn != null) warn("Config: " + path + " not found, using defaults");
            }
            catch (Exception ex)
            {
                if (warn != null) warn("Config: could not read " + path + ": " + ex.Message);
            }
            return FromIni(IniFile.Parse(text), warn);
        }

        public static Config FromIni(IniFile ini, Action<string> warn)
        {
            var c = new Config();

            // [General]
            c.Enabled = Bool(ini, "General", "Enabled", c.Enabled, warn);
            string lang = ini.Get("General", "Language");
            if (!string.IsNullOrEmpty(lang))
            {
                lang = lang.Trim();
                if (lang.Equals("auto", StringComparison.OrdinalIgnoreCase)
                    || lang.Equals("qps", StringComparison.OrdinalIgnoreCase)
                    || Array.Exists(Lang.Codes, x => x.Equals(lang, StringComparison.OrdinalIgnoreCase)))
                {
                    c.Language = lang;
                }
                else if (warn != null)
                {
                    warn("Config: [General] Language=" + lang + " is not valid, using auto");
                }
            }
            string menuKey = ini.Get("General", "MenuKey");
            if (!string.IsNullOrEmpty(menuKey))
            {
                menuKey = menuKey.Trim();
                if (IsReservedKey(menuKey))
                {
                    if (warn != null) warn("Config: [General] MenuKey=" + menuKey + " clashes with GTA, SHVDN or Fronts & Rivals, using None");
                }
                else
                {
                    c.MenuKey = menuKey;
                }
            }
            c.MenuButton = Bool(ini, "General", "MenuButton", c.MenuButton, warn);
            c.Tips = Bool(ini, "General", "Tips", c.Tips, warn);
            c.JobBars = Bool(ini, "General", "JobBars", c.JobBars, warn);
            c.NpcVoices = Bool(ini, "General", "NpcVoices", c.NpcVoices, warn);

            // [Offers]
            c.OfferMinSeconds = Int(ini, "Offers", "OfferMinSeconds", c.OfferMinSeconds, 5, 600, warn);
            c.OfferMaxSeconds = Int(ini, "Offers", "OfferMaxSeconds", c.OfferMaxSeconds, 5, 1200, warn);
            if (c.OfferMaxSeconds < c.OfferMinSeconds)
            {
                if (warn != null) warn("Config: [Offers] OfferMaxSeconds (" + c.OfferMaxSeconds + ") < OfferMinSeconds (" + c.OfferMinSeconds + "), raising max to match min");
                c.OfferMaxSeconds = c.OfferMinSeconds;
            }
            c.OfferAcceptSeconds = Int(ini, "Offers", "OfferAcceptSeconds", c.OfferAcceptSeconds, 5, 120, warn);
            c.AutoAccept = Bool(ini, "Offers", "AutoAccept", c.AutoAccept, warn);

            // [Pay]
            c.PayScale = Double(ini, "Pay", "PayScale", c.PayScale, 0.25, 4.0, warn);
            c.DeliveryBase = Int(ini, "Pay", "Delivery.Base", c.DeliveryBase, 0, 5000, warn);
            c.DeliveryPerMile = Int(ini, "Pay", "Delivery.PerMile", c.DeliveryPerMile, 0, 1000, warn);
            c.TaxiBase = Int(ini, "Pay", "Taxi.Base", c.TaxiBase, 0, 5000, warn);
            c.TaxiPerMile = Int(ini, "Pay", "Taxi.PerMile", c.TaxiPerMile, 0, 1000, warn);
            c.TruckingBase = Int(ini, "Pay", "Trucking.Base", c.TruckingBase, 0, 5000, warn);
            c.TruckingPerMile = Int(ini, "Pay", "Trucking.PerMile", c.TruckingPerMile, 0, 1000, warn);
            c.DeliveryMaxTip = Int(ini, "Pay", "Delivery.MaxTip", c.DeliveryMaxTip, 0, 100, warn);
            c.TaxiMaxTip = Int(ini, "Pay", "Taxi.MaxTip", c.TaxiMaxTip, 0, 100, warn);

            // [Delivery]
            c.DeliveryEnabled = Bool(ini, "Delivery", "Enabled", c.DeliveryEnabled, warn);
            c.ColdMinutes = Int(ini, "Delivery", "ColdMinutes", c.ColdMinutes, 1, 60, warn);
            c.AllowBikes = Bool(ini, "Delivery", "AllowBikes", c.AllowBikes, warn);

            // [Taxi]
            c.TaxiEnabled = Bool(ini, "Taxi", "Enabled", c.TaxiEnabled, warn);
            c.StreetHails = Bool(ini, "Taxi", "StreetHails", c.StreetHails, warn);
            c.FareDodgeChance = Int(ini, "Taxi", "FareDodgeChance", c.FareDodgeChance, 0, 100, warn);
            c.MaxPassengers = Int(ini, "Taxi", "MaxPassengers", c.MaxPassengers, 1, 3, warn);

            // [Trucking]
            c.TruckingEnabled = Bool(ini, "Trucking", "Enabled", c.TruckingEnabled, warn);
            c.DepotTrucks = Bool(ini, "Trucking", "DepotTrucks", c.DepotTrucks, warn);

            // Vehicle jobs: [Courier] Enabled and the pay lines in [Pay]
            for (int i = 0; i < JobTable.Work.Length; i++)
            {
                WorkSettings w = c._work[i];
                string sec = JobTable.Work[i].Job.ToString();
                w.Enabled = Bool(ini, sec, "Enabled", w.Enabled, warn);
                w.Base = Int(ini, "Pay", sec + ".Base", w.Base, 0, 5000, warn);
                w.PerMile = Int(ini, "Pay", sec + ".PerMile", w.PerMile, 0, 1000, warn);
                w.PerStop = Int(ini, "Pay", sec + ".PerStop", w.PerStop, 0, 1000, warn);
                w.MaxTip = Int(ini, "Pay", sec + ".MaxTip", w.MaxTip, 0, 100, warn);
            }
            c.VehiclePrompts = Bool(ini, "General", "VehiclePrompts", c.VehiclePrompts, warn);
            c.WorkOutfits = Bool(ini, "General", "WorkOutfits", c.WorkOutfits, warn);
            c.CashTheft = Bool(ini, "CashTransit", "AllowTheft", c.CashTheft, warn);
            c.RobberyChance = Int(ini, "CashTransit", "RobberyChance", c.RobberyChance, 0, 100, warn);

            // [Map]
            c.ShowStartBlips = Bool(ini, "Map", "ShowStartBlips", c.ShowStartBlips, warn);

#if DEVTOOLS
            // [Debug] (test builds only; a release ignores the section)
            c.DevTools = Bool(ini, "Debug", "DevTools", c.DevTools, warn);
            string recKey = ini.Get("Debug", "RecordKey");
            if (!string.IsNullOrEmpty(recKey))
            {
                recKey = recKey.Trim();
                if (IsReservedKey(recKey))
                {
                    if (warn != null) warn("Config: [Debug] RecordKey=" + recKey + " is reserved, using Decimal");
                }
                else
                {
                    c.RecordKey = recKey;
                }
            }
#endif

            return c;
        }

        private static bool Bool(IniFile ini, string s, string k, bool def, Action<string> warn)
        {
            string v = ini.Get(s, k);
            if (v == null) return def;
            if (v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1") return true;
            if (v.Equals("false", StringComparison.OrdinalIgnoreCase) || v == "0") return false;
            Warn(warn, s, k, v, def.ToString());
            return def;
        }

        private static int Int(IniFile ini, string s, string k, int def, int min, int max, Action<string> warn)
        {
            string v = ini.Get(s, k);
            if (v == null) return def;
            int r;
            if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out r) && r >= min && r <= max) return r;
            Warn(warn, s, k, v, def.ToString(CultureInfo.InvariantCulture));
            return def;
        }

        private static double Double(IniFile ini, string s, string k, double def, double min, double max, Action<string> warn)
        {
            string v = ini.Get(s, k);
            if (v == null) return def;
            double r;
            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out r)
                && !double.IsNaN(r) && !double.IsInfinity(r) && r >= min && r <= max) return r;
            Warn(warn, s, k, v, def.ToString(CultureInfo.InvariantCulture));
            return def;
        }

        private static void Warn(Action<string> warn, string s, string k, string v, string def)
        {
            if (warn != null) warn("Config: [" + s + "] " + k + "=" + v + " is not valid, using " + def);
        }
    }
}
