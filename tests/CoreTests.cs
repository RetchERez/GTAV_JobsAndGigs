using System;
using System.Collections.Generic;
using System.IO;
using JobsAndGigs.Core;
using JobsAndGigs.World;

static class CoreTests
{
    public static void Run(string repoRoot)
    {
        TestConfig(repoRoot);
        TestFailureWindow();
        TestScheduler();
        TestRng();
        TestMarkers();
        TestFreeRoamRules();
        TestLang(repoRoot);
        TestNotifyQueue();
        TestMessageLength(repoRoot);
    }

    /// <summary>GTA's own help box and feed take 99 characters in one go, about three lines. English stays within that with the
    /// longest names filled in, and other languages within four lines (Asian characters count double).</summary>
    private static void TestMessageLength(string repoRoot)
    {
        T.Section("Message length");
        foreach (string file in Directory.GetFiles(Path.Combine(repoRoot, "src", "Content", "lang"), "*.json"))
        {
            string code = Path.GetFileNameWithoutExtension(file);
            int limit = code == "en" ? 99 : 130;
            string tooLong = "";
            foreach (KeyValuePair<string, string> line in Lang.Read(file))
            {
                if (line.Key.StartsWith("dev.")) continue;
                string s = System.Text.RegularExpressions.Regex.Replace(line.Value, "~INPUT\\w+~", "XXX");
                s = System.Text.RegularExpressions.Regex.Replace(s, "~\\w~", "");
                s = s.Replace("{area}", "Los Santos Intl").Replace("{dest}", "Pillbox Hill Medical Center").Replace("{restaurant}", "Mirror Park Tavern");
                s = s.Replace("{job}", "Garbage Collector").Replace("{system}", "Garbage Collector");
                s = System.Text.RegularExpressions.Regex.Replace(s, "\\{\\w+\\}", "1,250");
                int width = 0;
                foreach (char ch in s) width += ch >= 0x1100 ? 2 : 1;
                if (width > limit) tooLong += " " + line.Key + "=" + width;
            }
            T.Equal(code + ": no message over " + limit, tooLong, "");
        }
    }

    private static void TestConfig(string repoRoot)
    {
        T.Section("Config");

        // Missing file gives all defaults and warns once.
        var warnings = new List<string>();
        Config def = Config.Load(Path.Combine(Path.GetTempPath(), "jg_nonexistent_" + Guid.NewGuid().ToString("N") + ".ini"), warnings.Add);
        T.True("missing ini warns", warnings.Count == 1);
        T.True("default Enabled", def.Enabled);
        T.Equal("default Language", def.Language, "auto");
        T.Equal("default MenuKey", def.MenuKey, "None");
        T.True("default MenuButton false", !def.MenuButton);
        T.True("default Tips", def.Tips);
        T.True("default JobBars", def.JobBars);
        T.True("default NpcVoices", def.NpcVoices);
        T.Check("default OfferMinSeconds", def.OfferMinSeconds, 30, 0);
        T.Check("default OfferMaxSeconds", def.OfferMaxSeconds, 90, 0);
        T.Check("default OfferAcceptSeconds", def.OfferAcceptSeconds, 20, 0);
        T.Check("default PayScale", def.PayScale, 1.0, 0.001);
        T.Check("default DeliveryBase", def.DeliveryBase, 100, 0);
        T.Check("default DeliveryPerMile", def.DeliveryPerMile, 65, 0);
        T.Check("default TaxiBase", def.TaxiBase, 60, 0);
        T.Check("default TaxiPerMile", def.TaxiPerMile, 55, 0);
        T.Check("default TruckingBase", def.TruckingBase, 300, 0);
        T.Check("default TruckingPerMile", def.TruckingPerMile, 230, 0);
        T.Check("default DeliveryMaxTip", def.DeliveryMaxTip, 30, 0);
        T.Check("default TaxiMaxTip", def.TaxiMaxTip, 40, 0);
        T.Check("default ColdMinutes", def.ColdMinutes, 8, 0);
        T.Check("default FareDodgeChance", def.FareDodgeChance, 3, 0);
        T.Check("default MaxPassengers", def.MaxPassengers, 2, 0);

        // Shipped JobsAndGigs.ini parses cleanly with zero warnings.
        warnings.Clear();
        Config shipped = Config.Load(Path.Combine(repoRoot, "src", "JobsAndGigs.ini"), warnings.Add);
        T.Check("shipped ini zero warnings", warnings.Count, 0, 0);
        T.True("shipped ini Enabled", shipped.Enabled);
        T.Check("shipped ini PayScale", shipped.PayScale, 1.0, 0.001);
        // The shipped ini wins over the built-in pay, so the two must say the same.
        var builtIn = new Config();
        foreach (var row in JobsAndGigs.Data.JobTable.Work)
        {
            Config.WorkSettings a = shipped.Work(row.Job), d = builtIn.Work(row.Job);
            T.True("shipped ini pay matches the built-in pay for " + row.Job, a.Base == d.Base && a.PerMile == d.PerMile && a.PerStop == d.PerStop && a.MaxTip == d.MaxTip);
        }

        // Valid overrides + inline comments.
        warnings.Clear();
        string validIni =
            "[General]\nEnabled=false\nMenuKey=J ; safe key\nMenuButton=true\nJobBars=false\n" +
            "[Offers]\nOfferMinSeconds=45\nOfferMaxSeconds=120\nAutoAccept=true\n" +
            "[Pay]\nPayScale=2.5\nTrucking.Base=800\n" +
            "[Delivery]\nColdMinutes=10\nAllowBikes=false\n" +
            "[Taxi]\nStreetHails=false\nFareDodgeChance=10\nMaxPassengers=1\n" +
            "[Trucking]\nDepotTrucks=false\n" +
            "[Map]\nShowStartBlips=false\n" +
            "[Debug]\nDevTools=true\n";
        Config custom = Config.FromIni(IniFile.Parse(validIni), warnings.Add);
        T.Check("valid overrides zero warnings", warnings.Count, 0, 0);
        T.True("override Enabled false", !custom.Enabled);
        T.Equal("override MenuKey", custom.MenuKey, "J");
        T.True("override MenuButton true", custom.MenuButton);
        T.True("override JobBars false", !custom.JobBars);
        T.Check("override PayScale", custom.PayScale, 2.5, 0.001);
        T.Check("override TruckingBase", custom.TruckingBase, 800, 0);
        T.Check("override ColdMinutes", custom.ColdMinutes, 10, 0);
        T.True("override AutoAccept", custom.AutoAccept);

        // Bad / out-of-range / reserved values fall back to defaults and warn.
        warnings.Clear();
        string badIni =
            "[General]\nEnabled=maybe\nLanguage=klingon\nMenuKey=O\n" +
            "[Offers]\nOfferMinSeconds=100\nOfferMaxSeconds=50\n" +
            "[Pay]\nPayScale=99.0\nDelivery.MaxTip=-5\n" +
            "[Taxi]\nMaxPassengers=9\n";
        Config bad = Config.FromIni(IniFile.Parse(badIni), warnings.Add);
        T.True("bad values logged warnings", warnings.Count >= 6);
        T.True("bad Enabled falls back", bad.Enabled);
        T.Equal("bad Language falls back", bad.Language, "auto");
        T.Equal("reserved MenuKey O falls back to None", bad.MenuKey, "None");
        T.Check("OfferMax raised to match OfferMin", bad.OfferMaxSeconds, 100, 0);
        T.Check("PayScale out of bounds falls back", bad.PayScale, 1.0, 0.001);
        T.Check("DeliveryMaxTip out of bounds falls back", bad.DeliveryMaxTip, 30, 0);
        T.Check("MaxPassengers out of bounds falls back", bad.MaxPassengers, 2, 0);
    }

    private static void TestFailureWindow()
    {
        T.Section("FailureWindow");
        var fw = new FailureWindow();
        T.True("1st failure does not trip", !fw.Record(1000));
        T.True("2nd failure does not trip", !fw.Record(20000));
        T.True("3rd failure > 60s later does not trip", !fw.Record(62000));
        T.True("4th failure within 60s of 2nd+3rd trips", fw.Record(70000));
    }

    private static void TestScheduler()
    {
        T.Section("Scheduler");
        int disabledCount = 0;
        var sched = new Scheduler((name, disp, ex, disabled) => { if (disabled) disabledCount++; });

        int gatedRuns = 0, uiRuns = 0, flakyRuns = 0;
        sched.Add("Gated", "gated", 500, () => gatedRuns++);
        sched.Add("UI", "ui", 0, () => uiRuns++, runWhilePaused: true);
        sched.Add("Flaky", "flaky", 0, () => { flakyRuns++; throw new InvalidOperationException("boom"); });

        // While paused: UI runs, gated and active clock do not advance.
        sched.Update(1000, false);
        sched.Update(2000, false);
        T.Check("paused: ActiveMs stays 0", sched.ActiveMs, 0, 0);
        T.Check("paused: gated runs 0", gatedRuns, 0, 0);
        T.Check("paused: UI runs 2", uiRuns, 2, 0);

        // Open gate: hitch > 1000 ms is clamped to MaxStepMs (1000 ms).
        sched.Update(10000, true);
        T.Check("hitch clamped to 1000 ms", sched.ActiveMs, 1000, 0);
        T.Check("gated ran once", gatedRuns, 1, 0);

        // 3 failures within 60 s disable only Flaky.
        sched.Update(10100, true);
        sched.Update(10200, true);
        sched.Update(10300, true);
        T.True("Flaky disabled after 3 errors", sched.IsDisabled("Flaky"));
        T.True("Gated still active", !sched.IsDisabled("Gated"));
        T.Check("Flaky stopped at 3 runs", flakyRuns, 3, 0);
        T.Check("disabled handler called once", disabledCount, 1, 0);
    }

    private static void TestRng()
    {
        T.Section("Rng");
        var a = new Rng(123456789UL);
        int a1 = a.Next(1000), a2 = a.Next(1000);
        ulong saved = a.State;
        int a3 = a.Next(1000), a4 = a.Next(1000);

        var b = new Rng(saved);
        T.Check("saved Rng resumes exact sequence (1)", b.Next(1000), a3, 0);
        T.Check("saved Rng resumes exact sequence (2)", b.Next(1000), a4, 0);
        T.True("first two draws valid", a1 >= 0 && a1 < 1000 && a2 >= 0 && a2 < 1000);
    }

    private static void TestMarkers()
    {
        T.Section("Markers");
        T.True("JG_CUSTOMERS recognized", Markers.IsModGroup(Markers.Hash("JG_CUSTOMERS")));
        T.True("case-insensitive joaat", Markers.Hash("jg_passengers") == Markers.Hash("JG_PASSENGERS"));
        T.True("FR_GUARDS not recognized as JG", !Markers.IsModGroup(Markers.Hash("FR_GUARDS")));

        string plate = Markers.MakePlate(3, Markers.RoleTruck);
        T.Equal("MakePlate format", plate, "JG03TR");
        T.True("IsModPlate accepts JG03TR", Markers.IsModPlate("JG03TR"));
        T.True("IsModPlate trims spaces", Markers.IsModPlate(" JG01DV "));
        T.True("IsModPlate rejects F&R plate", !Markers.IsModPlate("FR03CK"));
        T.True("IsModPlate rejects player plate", !Markers.IsModPlate("FRANKLIN"));
        T.True("IsModPlate rejects short plate", !Markers.IsModPlate("JG1TR"));
    }

    private static void TestFreeRoamRules()
    {
        T.Section("FreeRoamRules");
        var set = new HashSet<string>(FreeRoamRules.Blocking, StringComparer.OrdinalIgnoreCase);
        T.True("blocks taxi_procedural", set.Contains("taxi_procedural"));
        T.True("blocks taxitutorial", set.Contains("taxitutorial"));
        T.True("blocks towing", set.Contains("towing"));
        T.True("blocks traffick_air", set.Contains("traffick_air"));
        T.True("blocks traffick_ground", set.Contains("traffick_ground"));
        T.True("blocks bailbond1", set.Contains("bailbond1"));
        T.True("blocks director_mode", set.Contains("director_mode"));
        T.True("never blocks controller_taxi", !set.Contains("controller_taxi"));
        T.True("never blocks the other golfers", !set.Contains("golf_ai_foursome") && !set.Contains("golf_ai_foursome_putting"));
        T.True("blocks golf", set.Contains("golf"));
        T.True("never blocks taxilauncher", !set.Contains("taxilauncher"));
        T.True("never blocks hunting_ambient", !set.Contains("hunting_ambient"));
        T.Check("3 protagonists", FreeRoamRules.Protagonists.Length, 3, 0);
        T.Check("3 character keys", FreeRoamRules.CharacterKeys.Length, 3, 0);
    }

    private static void TestLang(string repoRoot)
    {
        T.Section("Lang");
        string langDir = Path.Combine(repoRoot, "src", "Content", "lang");
        var en = Lang.Read(Path.Combine(langDir, "en.json"));
        T.True("en.json loaded lines", en.Count >= 40);
        T.Equal("brand.mod", Lang.T("brand.mod"), "Jobs & Gigs");
        T.Equal("brand.delivery", Lang.T("brand.delivery"), "Lukewarm");
        T.Equal("brand.taxi", Lang.T("brand.taxi"), "Strangr");
        T.Equal("gap fill", Lang.T("menu.confirm.switch", "from", "Taxi"), "Go off duty from Taxi?");

        string pseudo = Lang.Pseudo("Hold ~INPUT_CONTEXT~ for {name}");
        T.True("pseudo keeps ~INPUT_CONTEXT~", pseudo.Contains("~INPUT_CONTEXT~"));
        T.True("pseudo keeps {name}", pseudo.Contains("{name}"));

        T.Equal("resolve auto -> en", Lang.Resolve("auto", 0), "en");
        T.Equal("resolve auto -> fr", Lang.Resolve("auto", 1), "fr");
        T.Equal("resolve bad -> en", Lang.Resolve("unknown", 2), "en");
        T.Check("14 supported language codes", Lang.Codes.Length, 14, 0);

        // Validate all 14 language files: parse cleanly, cover every player-facing key, and preserve {gaps} and ~INPUT_...~ tokens.
        for (int c = 0; c < Lang.Codes.Length; c++)
        {
            string code = Lang.Codes[c];
            string file = Path.Combine(langDir, code + ".json");
            T.True(code + ".json exists", File.Exists(file));
            Dictionary<string, string> dict = Lang.Read(file);
            T.True(code + ".json non-empty", dict.Count >= 200);

            int missingKeys = 0;
            int badGaps = 0;
            int badTokens = 0;
            foreach (KeyValuePair<string, string> kv in en)
            {
                if (kv.Key.StartsWith("dev.", StringComparison.Ordinal)) continue;
                string tr;
                if (!dict.TryGetValue(kv.Key, out tr) || string.IsNullOrEmpty(tr))
                {
                    missingKeys++;
                    continue;
                }
                string enGaps = string.Join(",", Lang.Gaps(kv.Value));
                string trGaps = string.Join(",", Lang.Gaps(tr));
                if (enGaps != trGaps) badGaps++;

                List<string> enToks = InputTokens(kv.Value);
                List<string> trToks = InputTokens(tr);
                if (string.Join(",", enToks) != string.Join(",", trToks)) badTokens++;
            }
            T.Check(code + " missing player keys", missingKeys, 0, 0);
            T.Check(code + " mismatched {gaps}", badGaps, 0, 0);
            T.Check(code + " mismatched ~INPUT~ tokens", badTokens, 0, 0);
        }

        // Restore English as active language for any subsequent tests.
        Lang.Load(langDir, "en", null);
    }

    private static List<string> InputTokens(string text)
    {
        var list = new List<string>();
        int i = 0;
        while ((i = text.IndexOf("~INPUT_", i, StringComparison.Ordinal)) >= 0)
        {
            int j = text.IndexOf('~', i + 1);
            if (j < 0) break;
            list.Add(text.Substring(i, j - i + 1));
            i = j + 1;
        }
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    private static void TestNotifyQueue()
    {
        T.Section("NotifyQueue");
        var q = new NotifyQueue();
        q.Enqueue(new Note { Kind = NoteKind.Status, Message = "status" }, 1000);
        q.Enqueue(new Note { Kind = NoteKind.Offer, Message = "offer" }, 1000);

        // Urgent offer comes out before status.
        Note first = q.Next(1000);
        T.Equal("urgent offer dequeued first", first != null ? first.Message : null, "offer");

        // Status waits for minGapMs.
        T.True("status waits for spacing", q.Next(1500, 1500) == null);
        Note second = q.Next(2600, 1500);
        T.Equal("status dequeued after spacing", second != null ? second.Message : null, "status");

        // Pieces never splits a ~INPUT_CONTEXT~ token.
        string text = new string('a', 90) + " ~INPUT_CONTEXT~ tail";
        List<string> pieces = NotifyQueue.Pieces(text, 99, 10);
        T.True("split into 2 pieces", pieces.Count == 2);
        T.True("token kept intact in piece 2", pieces[1].Contains("~INPUT_CONTEXT~"));

        // The game cuts each piece at 99 bytes, and Russian or Japanese letters take 2-3 bytes each.
        string ru = new string('я', 80) + " ~g~$250~s~ " + new string('日', 60);
        pieces = NotifyQueue.Pieces(ru, 99, 10);
        bool small = true, whole = true;
        foreach (string piece in pieces) { small &= System.Text.Encoding.UTF8.GetByteCount(piece) <= 99; whole &= piece.Split('~').Length % 2 == 1; }
        T.True("pieces stay under 99 bytes", small);
        T.True("no colour code is split", whole);
        T.Equal("pieces join back to the text", string.Concat(pieces), ru);

        Lang.Use(new Dictionary<string, string> { { "a", "{restaurant}: ${est}, {cond}% ({count})" }, { "menu.stats.miles", "{miles} mi" } }, null, "en");
        T.Equal("values are coloured", Lang.C("a", "restaurant", "Taco Libre", "est", "60", "cond", 90, "count", 3), "~h~Taco Libre~h~: ~g~$60~s~, 90% (3)");
        T.Equal("an owned place takes its crew's colour", Lang.C("a", "restaurant", "~o~Taco Libre", "est", "60", "cond", 90, "count", 3), "~o~~h~Taco Libre~h~~s~: ~g~$60~s~, 90% (3)");
        const string owners = "25.20,-1391.98,~g~;98.90,-1309.50,~b~;bad;1,2,red;500,500,~s~";
        T.Equal("owner at the door", JobsAndGigs.Rules.PlaceColors.At(owners, 30f, -1390f), "~g~");
        T.Equal("neighbour has no owner", JobsAndGigs.Rules.PlaceColors.At(owners, 46f, -1391f), "");
        T.Equal("white crew is only bold", JobsAndGigs.Rules.PlaceColors.At(owners, 500f, 500f), "");
        T.Equal("no colours without Fronts & Rivals", JobsAndGigs.Rules.PlaceColors.At(25.2f, -1391.98f), "");
        T.Equal("distance", Lang.Miles(2.44), "2.4 mi");
        Lang.Load(Path.Combine(Program.FindRepoRoot(), "src", "Content", "lang"), "en", null);
    }
}
