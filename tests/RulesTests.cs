using System;
using System.Collections.Generic;
using System.IO;
using JobsAndGigs.Core;
using JobsAndGigs.Data;
using JobsAndGigs.Rules;

static class RulesTests
{
    public static void Run(string repoRoot)
    { _repoRoot = repoRoot;
        TestPayRules();
        TestRatingRules();
        TestTemperatureRules();
        TestComfortRules();
        TestCargoRules();
        TestOfferRules();
        TestStopLoader(repoRoot);
        TestStopPicker();
        TestMetro();
        TestRecoveryRules();
        TestTimerRules();
        TestLoadBoard();
        TestJobTable(repoRoot);
        TestDropRules();
        TestStartPrompt();
        TestWorkRules();
        TestWorkRoutes(repoRoot);
        TestRivalSpots(repoRoot);
        TestOpenMenu();
        TestWorkSignal();
    }

    private static string _repoRoot;

    private static void TestWorkSignal()
    {
        T.Section("WorkSignal");
        AppDomain d = AppDomain.CurrentDomain;
        WorkSignal.Update(false, 1000);
        T.True("off work, no signal", d.GetData("GTAV.Working") == null);
        WorkSignal.Update(true, 2000);
        T.True("at work", (string)d.GetData("GTAV.Working") == "JobsAndGigs");
        WorkSignal.Update(false, 2000 + WorkSignal.GraceMs);
        T.True("a minute to walk away", d.GetData("GTAV.Working") != null);
        WorkSignal.Update(false, 2001 + WorkSignal.GraceMs);
        T.True("then it ends", d.GetData("GTAV.Working") == null);
        T.True("without the other mod nothing is reported", !WorkSignal.CrewsKeepPeace && !WorkSignal.AttackedCrewSince(0));
        d.SetData("FrontsAndRivals.CrewAttacked", 5000);
        T.True("only attacks since the job started count", WorkSignal.AttackedCrewSince(4000) && !WorkSignal.AttackedCrewSince(6000));
        d.SetData("FrontsAndRivals.CrewAttacked", null);
        var s = new Stop { NearRivals = true };
        T.True("fronts are avoided without the peace", s.Avoid);
        d.SetData("FrontsAndRivals.WorkPeace", "1");
        T.True("and used with it", !s.Avoid);
        StopDb db = StopLoader.LoadFile(Path.Combine(_repoRoot, "src", "Content", "stops.dat")).Db;
        Stop gang = db.ById("rest_taco_libre");
        gang.NearRivals = true;
        int picked = 0;
        for (int n = 0; n < 300; n++)
            if (new StopPicker().Pick(db, StopType.Restaurant, gang.X, gang.Y, 0, 400, 14, null, false, new Rng((ulong)n + 1)) == gang) picked++;
        T.True("gang restaurants come back (" + picked + " of 300 orders nearby)", picked > 0);
        d.SetData("FrontsAndRivals.WorkPeace", null);
    }

    private static void TestOpenMenu()
    {
        T.Section("OpenMenu");
        var jobs = new OpenMenu("JobsAndGigs");
        var office = new OpenMenu("FrontsAndRivals");
        T.True("alone, ours stays open", !jobs.MustClose(true) && !jobs.MustClose(true));
        T.True("the Office opens on top and stays", !office.MustClose(true));
        T.True("ours closes", jobs.MustClose(true));
        jobs.MustClose(false);
        T.True("the Office keeps its turn", !office.MustClose(true));
        T.True("opened the other way round, ours stays", !jobs.MustClose(true) && office.MustClose(true) && !jobs.MustClose(true));
        office.MustClose(false); jobs.MustClose(false);
        T.True("nothing left behind", AppDomain.CurrentDomain.GetData("GTAV.OpenMenu") == null);
    }

    private static void TestRivalSpots(string repoRoot)
    {
        T.Section("RivalSpots");
        StopDb db = StopLoader.LoadFile(Path.Combine(repoRoot, "src", "Content", "stops.dat")).Db;
        T.Check("without Fronts & Rivals nothing is skipped", RivalSpots.Load(repoRoot).Count, 0, 0);
        Stop door = db.ById("rest_taco_libre");
        string json = "[{\"id\":\"a\",\"tier\":1,\"door\":{\"x\":" + door.X.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"y\":"
            + door.Y.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"z\":6.6,\"h\":0.0},\"posts\":[{\"x\":0.00,\"y\":0.00,\"z\":0.00}]}]";
        var spots = new List<RivalSpots.Spot>();
        RivalSpots.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)), spots);
        T.Check("the door is read, the empty post isn't", spots.Count, 1, 0);
        T.True("the stop at the door is marked", RivalSpots.Mark(db, spots) >= 1 && door.NearRivals);
        T.Check("the usual warning range", RivalSpots.AlertRange(new[] { "[Rivals]", "AlertRange=25" }), 25, 0);
        RivalSpots.Widen(spots, RivalSpots.AlertRange(new[] { "AlertRange = 40 ; metres" }));
        T.Check("a longer warning range widens the gap", spots[0].Gap, RivalSpots.DoorGap + 15, 0.01);
        var board = new LoadBoard();
        foreach (Stop s in db.OfType(StopType.TruckDest)) s.NearRivals = db.OfType(StopType.TruckDest).IndexOf(s) >= 8;
        bool bad = false;
        for (int n = 0; n < 50; n++) { board.RefreshIfNeeded(db, 0, 0, n % 24, new Config(), new Random(n), true); foreach (var l in board.Current) bad |= l.Destination.NearRivals; }
        T.True("truck loads skip fronts", !bad && board.Current.Count > 0);
        int sent = 0;
        for (int n = 0; n < 300; n++)
            if (new StopPicker().Pick(db, StopType.Restaurant, door.X, door.Y, 0, 400, 14, null, false, new Rng((ulong)n + 1)) == door) sent++;
        T.Check("never sent there for food", sent, 0, 0);

        // With the real mod on this PC: every job still has enough places left.
        string scripts = Environment.GetEnvironmentVariable("GTAV_SCRIPTS");
        if (string.IsNullOrEmpty(scripts)) return;
        spots = RivalSpots.Load(scripts);
        T.True("installed fronts.json read (" + spots.Count + " spots)", spots.Count > 29);
        int marked = RivalSpots.Mark(db, spots);
        foreach (StopType t in new[] { StopType.Restaurant, StopType.Business, StopType.Home, StopType.TaxiDest, StopType.TruckDest })
        {
            int left = 0;
            foreach (Stop s in db.OfType(t)) if (!s.NearRivals) left++;
            T.True(t + ": " + left + " of " + db.OfType(t).Count + " left (" + marked + " marked in all)", left >= 20);
        }
        EconomyTests.Run(repoRoot, db);
    }

    private static void TestJobTable(string repoRoot)
    {
        T.Section("JobTable");
        T.Check("12 vehicle jobs", JobTable.Work.Length, 12, 0);
        StopDb all = StopLoader.LoadFile(Path.Combine(repoRoot, "src", "Content", "stops.dat")).Db;
        var seen = new HashSet<string>();
        var save = new CharacterSave();
        save.EnsureDefaults("michael");
        for (int i = 0; i < JobTable.Work.Length; i++)
        {
            JobInfo j = JobTable.Work[i];
            foreach (string m in j.Models) T.True("model listed once: " + m, seen.Add(m));
            foreach (string m in j.BaseModels) T.True("model listed once: " + m, seen.Add(m));
            bool atBase;
            T.True(j.Key + " found from its vehicle", JobTable.ForModel(JobsAndGigs.World.Markers.Hash(j.ParkedModel), out atBase) == j && atBase == (j.Models.Length == 0));
            Stop home = JobTable.NearestBase(all, j, 0, 0);
            T.True(j.Key + " has a base where its vehicle waits", home != null && home.Type == StopType.Base && home.HasFlag(j.Key));
            T.True(j.Key + " has stats", save.ForJob(j.Job) != null);
            T.True(j.Key + " has settings", new Config().Work(j.Job) != null && new Config().IsEnabled(j.Job));
            foreach (string k in new[] { ".name", ".desc" }) T.True("text job." + j.Key + k, Lang.T("job." + j.Key + k) != "job." + j.Key + k);
        }
        bool baseOnly;
        T.True("burrito only counts at the base", JobTable.ForModel(JobsAndGigs.World.Markers.Hash("burrito"), out baseOnly).Job == DutyJob.Courier && baseOnly);
        T.True("a bicycle only counts at the paper stand", JobTable.ForModel(JobsAndGigs.World.Markers.Hash("bmx"), out baseOnly).Job == DutyJob.PaperRoute && baseOnly);
        T.True("a normal car starts nothing", JobTable.ForModel(JobsAndGigs.World.Markers.Hash("premier"), out baseOnly) == null);

        StopDb db = StopLoader.LoadFile(Path.Combine(repoRoot, "src", "Content", "stops.dat")).Db;
        foreach (string[] set in new[] { JobTable.Hospitals, JobTable.Garages, JobTable.Banks })
            foreach (string id in set) T.True("stop exists: " + id, db.ById(id) != null);
    }

    private static void TestStartPrompt()
    {
        T.Section("StartPromptRules");
        var r = new StartPromptRules();
        T.True("shows on getting in", r.Update(7, false, 1000));
        T.True("still showing a minute later", r.Update(7, false, 61000));
        T.True("still showing at a red light", r.Update(7, false, 62000, 9f) && r.Update(7, false, 63000, 0f));
        r.Update(7, false, 64000, 12f);
        T.True("put away after driving off", !r.Update(7, false, 66100, 12f));
        T.True("stays away when slowing down again", !r.Update(7, false, 70000, 0f));
        r.Update(0, false, 71000);
        T.True("shows again on getting back in", r.Update(7, false, 72000));
        r.Update(0, false, 73000);
        T.True("another vehicle shows", r.Update(8, false, 74000));
        r.Stop();
        T.True("gone once started", !r.Update(8, false, 75000));
        var b = new StartPromptRules();
        T.True("hidden while wanted or busy", !b.Update(3, true, 0));
        T.True("shows once that clears", b.Update(3, false, 500));
    }

    private static void TestDropRules()
    {
        T.Section("DropRules");
        T.Check("a 100 m fall on a parachute takes 7.4 s", DropRules.FallSeconds(100), 7.43, 0.02);
        for (double h = 5; h <= 160; h += 31) T.Check("fall time and height agree at " + h + " m", DropRules.Fallen(DropRules.FallSeconds(h)), h, 0.001);
        double lead = DropRules.Drift(DropRules.FallSeconds(80)) * 60;
        T.Check("dropping early enough lands on the marker", DropRules.CrateMiss(lead, 0, 60, 0, 80), 0, 0.001);
        T.Check("dropping right above it overshoots", DropRules.CrateMiss(0, 0, 60, 0, 80), lead, 0.001);
        T.Check("on the marker = 100", DropRules.CrateScore(10), 100, 0);
        T.Check("edge of the zone = 50", DropRules.CrateScore(90), 50, 0);
        T.Check("outside = 0", DropRules.CrateScore(91), 0, 0);
        T.True("the drop prompt stays up for 2 s at 80 m/s", 2 * DropRules.CrateOnTarget / 80 > 2);
        foreach (double dist in new[] { 4.0, 15, 31 })
        {
            double t = DropRules.PaperSeconds(dist), up = DropRules.PaperRise(-1.6, t);
            T.Check("a paper aimed " + dist + " m away comes down there", up * t - 0.5 * DropRules.Gravity * t * t, -1.6, 0.001);
            T.Check("in range it covers the whole way from " + dist + " m", DropRules.PaperShare(dist), 1, 0);
        }
        T.True("a throw at 60 m falls short", DropRules.PaperShare(60) < 0.6);
        var all = new JobsAndGigs.Core.Config();
        int left = 0;
        foreach (DutyJob job in CharacterSave.AllJobs) if (all.IsEnabled(job)) left++;
        T.Check("all 15 jobs are on", left, 15, 0);
        T.True("Forklift is out for now", !new JobsAndGigs.Core.Config().IsEnabled(DutyJob.Forklift) && JobTable.Find(DutyJob.Forklift) == null);
        var cs = new CharacterSave();
        cs.SetOutfit(DutyJob.Tow, new[] { 1, 2 });
        cs.SetOutfit(DutyJob.Tow, new[] { 3 });
        T.True("one outfit per job", cs.Outfits.Count == 1 && cs.OutfitFor(DutyJob.Tow)[0] == 3 && cs.OutfitFor(DutyJob.Bus) == null);
        // How many of each the game has: top, trousers, shoes, over, shirt, hat (from the Clothes Pictures log).
        var most = new System.Collections.Generic.Dictionary<string, int[]> { { "michael", new[] { 32, 30, 22, 24, 7, 29 } }, { "franklin", new[] { 32, 24, 20, 20, 11, 22 } }, { "trevor", new[] { 34, 27, 21, 17, 1, 28 } } };
        bool dressed = true;
        foreach (var who in most)
            foreach (DutyJob j in CharacterSave.AllJobs)
            {
                int[] u = Uniforms.For(who.Key, j);
                if (j == DutyJob.PaperRoute) { dressed &= u == null; continue; }
                dressed &= u != null && u.Length == Uniforms.Length && u[0] < who.Value[0] && u[3] < who.Value[1] && u[9] < who.Value[2] && u[15] < who.Value[3] && u[24] < who.Value[4] && u[27] < who.Value[5];
            }
        T.True("a uniform for every job and character except the paper route, from clothes the game has", dressed);
        T.True("no uniform without a job", Uniforms.For("michael", DutyJob.None) == null && Uniforms.For(null, DutyJob.Tow) == null);
        cs.SetOutfit(DutyJob.Tow, null);
        T.True("and it can be removed", cs.OutfitFor(DutyJob.Tow) == null);
    }

    private static void TestWorkRules()
    {
        T.Section("WorkRules");
        T.Check("1 case = 3 stars", WorkRules.StarsForTheft(1), 3, 0);
        T.Check("2 cases = 4 stars", WorkRules.StarsForTheft(2), 4, 0);
        T.Check("3 cases = 5 stars", WorkRules.StarsForTheft(3), 5, 0);
        T.Check("never above 5", WorkRules.StarsForTheft(9), 5, 0);
        var day = new DateTime(2013, 9, 20, 14, 0, 0);
        long until = WorkRules.BanUntil(day);
        T.True("banned right away", WorkRules.IsBanned(until, day));
        T.True("banned on day 6", WorkRules.IsBanned(until, day.AddDays(6.9)));
        T.True("hired again after 7 days", !WorkRules.IsBanned(until, day.AddDays(7)));
        T.True("older save loaded: no endless ban", !WorkRules.IsBanned(until, day.AddDays(-30)));
        T.True("never robbed: not banned", !WorkRules.IsBanned(0, day));
        T.Check("7 days left at first", WorkRules.BanDaysLeft(until, day), 7, 0);
        T.Check("last hours count as 1 day", WorkRules.BanDaysLeft(until, day.AddDays(6.9)), 1, 0);
        T.Check("scrape is free", WorkRules.CrashLoss(5, 0.2), 0, 0);
        T.Check("crash capped", WorkRules.CrashLoss(900, 0.2), 40, 0);
        T.Check("flames at least 3", WorkRules.FlamesOnArrival(0), 3, 0);
        T.Check("flames at most 8", WorkRules.FlamesOnArrival(999), 8, 0);
        T.Check("the first suspects are alone", WorkRules.VigilanteTier(0).People, 1, 0);
        T.Check("after four catches they come in pairs", WorkRules.VigilanteTier(4).People, 2, 0);
        T.True("each level is faster", WorkRules.VigilanteTier(0).Speed < WorkRules.VigilanteTier(2).Speed && WorkRules.VigilanteTier(2).Speed < WorkRules.VigilanteTier(4).Speed);
        int[] chases = new int[3], scenes = new int[3];
        for (int i = 0; i < 100; i++) { chases[(int)WorkRules.ChaseKind(i)]++; scenes[(int)WorkRules.PatientScene(i)]++; }
        T.True("suspects: 55 cars, 20 bikers, 25 on foot in a hundred", chases[0] == 55 && chases[1] == 20 && chases[2] == 25);
        T.True("patients: 50 in the street, 30 crashes, 20 collapsed in a hundred", scenes[0] == 50 && scenes[1] == 30 && scenes[2] == 20);
        T.Check("vigilante streak tops out", WorkRules.VigilantePay(350, 20), 600, 0);
        T.True("no robbery before the first pickup", !WorkRules.RobberyHappens(0, false, 0, 100));
        T.True("only one robbery a run", !WorkRules.RobberyHappens(2, true, 0, 100));
    }

    /// <summary>Builds hundreds of routes from the shipped stops and checks that every stop suits its job.</summary>
    private static void TestWorkRoutes(string repoRoot)
    {
        T.Section("Work routes");
        StopDb db = StopLoader.LoadFile(Path.Combine(repoRoot, "src", "Content", "stops.dat")).Db;
        var taxi = new[] { StopType.TaxiDest };
        var any = new[] { StopType.TaxiDest, StopType.Home, StopType.Business };
        int vip = 0, bus = 0, air = 0, cash = 0, bad = 0, dup = 0;
        for (int n = 0; n < 200; n++)
        {
            var picker = new StopPicker();
            var rng = new Rng((ulong)n + 1);
            float x = -200 + n % 10 * 60, y = -900 + n / 10 * 60; // around the city centre
            var v = WorkRules.PickRoute(db, picker, any, x, y, 4, 6000, 400, 4500, 14, rng, (i, s) => i == 0 || i == 3 ? StopFit.VipHome(s) : StopFit.VipPlace(s));
            if (v.Count == 4) vip++;
            var b = WorkRules.PickRoute(db, picker, taxi, x, y, 6, 2500, 350, 1800, 12, rng, (i, s) => StopFit.Bus(s));
            if (b.Count >= 3) bus++;
            foreach (Stop s in b) if (s.HasFlag("bar") || s.HasFlag("club")) bad++;
            var a = WorkRules.PickRoute(db, picker, taxi, x, y, 6, 9000, 350, 6000, 12, rng, (i, s) => i == 0 ? StopFit.AirportTerminal(s) : StopFit.AirportRun(s));
            if (a.Count >= 3 && a[0].HasFlag("airport")) air++;
            var c = WorkRules.PickRoute(db, picker, new[] { StopType.Business }, x, y, 3, 3000, 300, 2500, 14, rng, (i, s) => StopFit.Cash(s));
            if (c.Count >= 2) cash++;
            foreach (List<Stop> r in new[] { v, b, a, c }) if (new HashSet<Stop>(r).Count != r.Count) dup++;
        }
        T.Check("chauffeur routes built", vip, 200, 2);
        T.Check("bus routes built", bus, 200, 2);
        T.Check("airport routes built", air, 200, 2);
        T.Check("cash routes built", cash, 200, 2);
        T.Check("no bars or clubs on bus routes", bad, 0, 0);
        T.Check("no stop twice in one route", dup, 0, 0);

        T.True("no cash pickup at a news desk", !StopFit.Cash(db.ById("biz_weazel_news")));
        T.True("no VIP visit to the scrapyard", !StopFit.VipPlace(db.ById("td_land_la_puerta_scrap")));
        T.True("no patient at a hospital", !StopFit.Patient(db.ById("td_office_pillbox_med")));
        T.True("no fire at a fuel station", !StopFit.Fire(db.ById("biz_ltd_grove")));
        T.True("no breakdown at the garage", !StopFit.Tow(db.ById("biz_lsc_burton")));

        var order = new List<Stop> { new Stop { Id = "far", X = 900 }, new Stop { Id = "near", X = 100 }, new Stop { Id = "mid", X = 500 } };
        StopFit.InOrder(order, 0, 0, 0);
        T.Equal("stops in driving order", order[0].Id + order[1].Id + order[2].Id, "nearmidfar");
    }

    private static void TestPayRules()
    {
        T.Section("PayRules");
        // Delivery: base 40 + 25/mi * 2 mi = 90 fare; 30% tip * 1.0 quality = 27 -> total 117
        PayRules.Payout p = PayRules.Compute(40, 25, 2.0, 1.0, 30, 1.0, false);
        T.Check("delivery fare", p.Fare, 90, 0);
        T.Check("delivery tip", p.Tip, 27, 0);
        T.Check("delivery total", p.Total, 117, 0);

        // High rating bonus adds +10% to tip.
        PayRules.Payout hi = PayRules.Compute(40, 25, 2.0, 1.0, 30, 1.0, true);
        T.Check("high rating tip (+10%)", hi.Tip, 30, 0);

        // Surge (rain/night +15%) + Hot Streak (3+ jobs, +10%).
        T.True("23:00 is Night Rush", PayRules.IsNightRush(23));
        T.True("02:00 is Night Rush", PayRules.IsNightRush(2));
        T.True("14:00 is not Night Rush", !PayRules.IsNightRush(14));
        T.Check("TipBonusMultiplier rating+streak+surge = 1.35", PayRules.TipBonusMultiplier(true, 3, true), 1.35, 0.001);
        PayRules.Payout surged = PayRules.Compute(100, 0, 0, 1.0, 40, 1.0, false, 3, true);
        T.Check("surge + streak tip on $100 @ 40% = $50", surged.Tip, 50, 0);

        // PayScale clamped to [0.25, 4.0] and single-run cap at $5,000.
        PayRules.Payout loScale = PayRules.Compute(100, 0, 0, 0.01, 0, 1.0, false);
        T.Check("PayScale clamped min 0.25", loScale.Total, 25, 0);
        PayRules.Payout capped = PayRules.Compute(2000, 500, 20.0, 4.0, 40, 1.0, true);
        T.Check("total capped at $5,000", capped.Total, 5000, 0);

        // Partial pay: half distance = half fare, no tip.
        T.Check("partial pay 50%", PayRules.ComputePartial(200, 500, 1000), 100, 0);
        T.Check("partial pay clamped 100%", PayRules.ComputePartial(200, 1500, 1000), 200, 0);

        // RouteMiles uses GPS meters when >0, else straight * 1.3.
        T.Check("GPS route miles", PayRules.RouteMiles(1609.344, 1000), 1.0, 0.01);
        T.Check("fallback straight x 1.3", PayRules.RouteMiles(0, 1000), 1300 * PayRules.MetersToMiles, 0.01);

        // Cash clamping never overflows int.MaxValue.
        T.Check("AddCashClamped max", PayRules.AddCashClamped(int.MaxValue - 10, 500), int.MaxValue, 0);
        T.Check("AddCashClamped floor 0", PayRules.AddCashClamped(10, -50), 0, 0);
    }

    private static void TestRatingRules()
    {
        T.Section("RatingRules");
        T.Check("0.95 -> 5 stars", RatingRules.QualityToStars(0.95), 5, 0);
        T.Check("0.90 -> 5 stars", RatingRules.QualityToStars(0.90), 5, 0);
        T.Check("0.75 -> 4 stars", RatingRules.QualityToStars(0.75), 4, 0);
        T.Check("0.50 -> 3 stars", RatingRules.QualityToStars(0.50), 3, 0);
        T.Check("0.25 -> 2 stars", RatingRules.QualityToStars(0.25), 2, 0);
        T.Check("0.10 -> 1 star", RatingRules.QualityToStars(0.10), 1, 0);
        T.Check("empty history -> 4.0", RatingRules.RollingAverage(new int[0]), 4.0, 0.001);
        T.True("4.5 has high-rating bonus", RatingRules.HasHighRatingBonus(4.5));
        T.True("4.4 no high-rating bonus", !RatingRules.HasHighRatingBonus(4.4));
        T.Check("low rating (<3.0) gap x1.3", RatingRules.OfferGapMultiplier(2.9), 1.3, 0.001);
        T.Check("normal rating gap x1.0", RatingRules.OfferGapMultiplier(3.5), 1.0, 0.001);
    }

    private static void TestTemperatureRules()
    {
        T.Section("TemperatureRules");
        T.Check("heat at 0s = 1.0", TemperatureRules.HeatFraction(0, 8), 1.0, 0.001);
        T.Check("heat at 4m of 8m = 0.5", TemperatureRules.HeatFraction(240, 8), 0.5, 0.001);
        T.Check("heat at 10m of 8m = 0.0", TemperatureRules.HeatFraction(600, 8), 0.0, 0.001);
        T.Check("care 0 rough = 1.0", TemperatureRules.CareScore(0), 1.0, 0.001);
        T.Check("care 1 rough = 0.67", TemperatureRules.CareScore(1), 0.67, 0.01);
        T.Check("care 3 rough = 0.0", TemperatureRules.CareScore(3), 0.0, 0.001);
        T.Check("quality hot + clean = 1.0", TemperatureRules.Quality(1.0, 0), 1.0, 0.001);
        T.Check("quality cold + clean = 0.4", TemperatureRules.Quality(0.0, 0), 0.4, 0.001);
    }

    private static void TestComfortRules()
    {
        T.Section("ComfortRules");
        // Hurry vs Relaxed collision
        T.Check("Hurry collision -0.15", ComfortRules.Apply(1.0, TaxiMood.Hurry, ComfortEvent.Collision), 0.85, 0.001);
        T.Check("Relaxed collision -0.25", ComfortRules.Apply(1.0, TaxiMood.Relaxed, ComfortEvent.Collision), 0.75, 0.001);
        // High speed fine in Hurry, penalty in Relaxed
        T.Check("Hurry high speed 0", ComfortRules.Apply(0.8, TaxiMood.Hurry, ComfortEvent.HighSpeed10s), 0.8, 0.001);
        T.Check("Relaxed high speed -0.05", ComfortRules.Apply(0.8, TaxiMood.Relaxed, ComfortEvent.HighSpeed10s), 0.75, 0.001);
        // Arrived fast +0.2 in Hurry, capped at 1.0
        T.Check("Hurry arrived fast +0.2", ComfortRules.Apply(0.7, TaxiMood.Hurry, ComfortEvent.ArrivedFast), 0.9, 0.001);
        T.Check("Hurry arrived fast cap 1.0", ComfortRules.Apply(0.95, TaxiMood.Hurry, ComfortEvent.ArrivedFast), 1.0, 0.001);
        // Floor at 0
        T.Check("HitPed floor 0", ComfortRules.Apply(0.2, TaxiMood.Relaxed, ComfortEvent.HitPed), 0.0, 0.001);
        // Threshold bands
        T.True("band Fine", ComfortRules.Band(0.8) == ComfortBand.Fine);
        T.True("band Mild", ComfortRules.Band(0.65) == ComfortBand.Mild);
        T.True("band Strong", ComfortRules.Band(0.35) == ComfortBand.Strong);
        T.True("band BailOut", ComfortRules.Band(0.2) == ComfortBand.BailOut);
    }

    private static void TestCargoRules()
    {
        T.Section("CargoRules");
        double light = CargoRules.ApplyDamageJump(100, 100, CargoWeight.Light);
        double heavy = CargoRules.ApplyDamageJump(100, 100, CargoWeight.Heavy);
        T.True("heavy loses more than light", heavy < light);
        T.Check("jackknife -25%", CargoRules.ApplyJackknifeOrRollover(80), 55, 0.001);
        T.Check("tanker leak 1% per 10s", CargoRules.ApplyTankerLeak(50, 30), 47, 0.001);
        T.Check("quality with under-estimate +0.1 capped 1.0", CargoRules.Quality(95, true), 1.0, 0.001);
        T.Check("quality 70% normal = 0.7", CargoRules.Quality(70, false), 0.7, 0.001);
        T.Check("HeadingDiff wrap-around 350 vs 10 = 20", CargoRules.HeadingDiffDeg(350f, 10f), 20f, 0.01);
        T.Check("HeadingDiff opposite = 180", CargoRules.HeadingDiffDeg(0f, 180f), 180f, 0.01);
    }

    private static void TestOfferRules()
    {
        T.Section("OfferRules");
        var offers = new OfferRules();
        T.True("ignore 1 -> stay on duty", !offers.OnIgnored());
        T.True("ignore 2 -> stay on duty", !offers.OnIgnored());
        T.True("ignore 3 -> off duty", offers.OnIgnored());
        T.Check("counter reset after 3", offers.ConsecutiveIgnores, 0, 0);

        offers.OnIgnored();
        offers.OnAccepted();
        T.Check("accept resets ignores", offers.ConsecutiveIgnores, 0, 0);

        var rng = new Rng(42UL);
        int normalMs = OfferRules.NextDelayMs(30, 30, 4.0, rng);
        int slowMs = OfferRules.NextDelayMs(30, 30, 2.5, rng);
        T.Check("normal delay 30s", normalMs, 30000, 0);
        T.Check("low-rating delay 39s (x1.3)", slowMs, 39000, 0);
    }

    private static void TestStopLoader(string repoRoot)
    {
        T.Section("StopLoader");
        // Shipped v1.0 stops.dat loads with 0 errors, meets all design 9.1 targets, and has 0 restricted-zone overlaps.
        StopLoader.LoadResult shipped = StopLoader.LoadFile(Path.Combine(repoRoot, "src", "Content", "stops.dat"));
        T.Check("shipped stops.dat zero errors", shipped.Errors.Count, 0, 0);
        T.True("shipped depots >= 3", shipped.Db.OfType(StopType.Depot).Count >= 3);
        T.True("shipped restaurants >= 25", shipped.Db.OfType(StopType.Restaurant).Count >= 25);
        T.True("shipped businesses >= 50", shipped.Db.OfType(StopType.Business).Count >= 50);
        T.True("shipped homes >= 90", shipped.Db.OfType(StopType.Home).Count >= 90);
        T.True("shipped taxidests >= 90", shipped.Db.OfType(StopType.TaxiDest).Count >= 90);
        T.True("shipped taxiranks >= 6", shipped.Db.OfType(StopType.TaxiRank).Count >= 6);
        T.True("shipped truckdests >= 20", shipped.Db.OfType(StopType.TruckDest).Count >= 20);

        int restrictedHits = 0;
        var allTypes = new[]
        {
            StopType.Depot, StopType.Restaurant, StopType.Business,
            StopType.Home, StopType.TaxiDest, StopType.TaxiRank, StopType.TruckDest
        };
        for (int ti = 0; ti < allTypes.Length; ti++)
        {
            var list = shipped.Db.OfType(allTypes[ti]);
            for (int si = 0; si < list.Count; si++)
            {
                if (StopPicker.IsRestrictedZone(list[si].X, list[si].Y))
                    restrictedHits++;
            }
        }
        T.Check("shipped stops inside restricted zones", restrictedHits, 0, 0);

        // Verify Port LoadBoard produces 3 live loads from the shipped stops.dat.
        var shippedBoard = new LoadBoard();
        T.True("shipped stops.dat populates 3 port loads",
            shippedBoard.RefreshIfNeeded(shipped.Db, 1172.85f, -3108.62f, 12, new Config(), new Rng(99UL)));
        T.Check("shipped port board count = 3", shippedBoard.Current.Count, 3, 0);

        // Valid lines + bad lines rejected.
        string sample =
            "; comment\n" +
            "restaurant | bs_strawberry | 12.3 | -1500.1 | 29.2 | 140.0 | burgershot | 0-24 | name=Burger Shot,area=Strawberry\n" +
            "home       | vesp_canal_12 | -1100.0 | -1300.0 | 5.0 | 90.0 | nodoorped | |\n" +
            "taxidest   | vinewood_bar  | 300.0 | 200.0 | 104.0 | 180.0 | bar | 20-4 | name=Tequi-la-la\n" +
            "truckdest  | sandy_fuel    | 1700.0 | 3700.0 | 34.0 | 45.0 | tanker | 0-24 | radius=14\n" +
            "badtype    | x1 | 0 | 0 | 10 | 0 | | |\n" +
            "restaurant | bs_strawberry | 10 | 10 | 10 | 0 | | |\n" + // duplicate id
            "home       | oob_home | 99999 | 0 | 10 | 0 | | |\n" +   // out of map bounds
            "truckdest  | bad_rad | 100 | 100 | 10 | 0 | | | radius=-5\n";

        StopLoader.LoadResult res = StopLoader.Parse(sample);
        T.Check("4 valid stops loaded", res.LoadedCount, 4, 0);
        T.Check("4 bad lines rejected", res.Errors.Count, 4, 0);

        Stop bar = res.Db.ById("vinewood_bar");
        T.True("overnight bar open at 23:00", bar.IsOpenAt(23));
        T.True("overnight bar open at 02:00", bar.IsOpenAt(2));
        T.True("overnight bar closed at 12:00", !bar.IsOpenAt(12));

        Stop fuel = res.Db.ById("sandy_fuel");
        T.Check("custom radius=14", fuel.Radius, 14f, 0.01);
        T.True("flag tanker present", fuel.HasFlag("tanker"));
    }

    /// <summary>Thousands of picks from everywhere on the map: no job may leave the town it starts in.</summary>
    private static void TestMetro()
    {
        T.Section("Metro");
        StopDb db = StopLoader.LoadFile(Path.Combine(_repoRoot, "src", "Content", "stops.dat")).Db;
        StopType[] types = { StopType.Restaurant, StopType.Home, StopType.Business, StopType.TaxiDest };
        var rng = new Rng(11UL);
        int picks = 0, astray = 0, cityOnly = 0;
        for (int n = 0; n < 20000; n++)
        {
            float x = -3300 + rng.Next(6600), y = -3500 + rng.Next(10500);
            if (n % 2 == 0) { x = -2300 + rng.Next(3800); y = -3000 + rng.Next(3800); }
            Stop s = new StopPicker().Pick(db, types[n % 4], x, y, 0, 6000, 14, null, false, rng);
            if (s != null)
            {
                picks++;
                Town from = Metro.At(x, y), to = Metro.At(s.X, s.Y);
                if (to == Town.None || from != Town.None && from != to) astray++;
            }
            s = new StopPicker().Pick(db, types[n % 4], x, y, 0, 6000, 14, null, false, rng, Metro.InCity);
            if (s != null && !Metro.City(s.X, s.Y)) cityOnly++;
        }
        T.True("enough picks to mean something (" + picks + ")", picks > 10000);
        T.Check("no job leaves its town", astray, 0, 0);
        T.Check("no delivery or ride leaves Los Santos", cityOnly, 0, 0);

        // Each job from all over the city, round the clock: there is always something, and it always suits the job.
        int noFood = 0, highUp = 0, noRide = 0, shortPaper = 0, lobby = 0, longFood = 0;
        for (int n = 0; n < 2400; n++)
        {
            int hour = n % 24;
            float x = -1500 + rng.Next(2700), y = -1900 + rng.Next(2100);
            var p = new StopPicker();
            Stop rest = p.Pick(db, StopType.Restaurant, x, y, 120, 2000, hour, null, false, rng, Metro.InCity) ?? p.Pick(db, StopType.Restaurant, x, y, 20, 5500, hour, null, false, rng, Metro.InCity);
            Stop door = rest == null ? null : p.Pick(db, StopType.Home, rest.X, rest.Y, 350, 3000, hour, null, true, rng, StopFit.Food);
            if (door == null) noFood++;
            else { if (door.Z > 140) highUp++; if (door.Distance2D(rest.X, rest.Y) > 3000) longFood++; }
            if (p.Pick(db, StopType.TaxiDest, x, y, 500, 5000, hour, null, false, rng, StopFit.Ride) == null) noRide++;
            Stop stand = db.ById(n % 2 == 0 ? "base_paper_vespucci" : "base_paper_davis");
            List<Stop> round = WorkRules.PickRoute(db, p, new[] { StopType.Home }, stand.X, stand.Y, 8, 350, 40, 450, hour, rng, (i, s) => StopFit.House(s));
            if (round.Count < 6) shortPaper++;
            foreach (Stop s in round) if (s.HasFlag("nodoorped")) lobby++;
        }
        T.Check("there is always food to deliver", noFood, 0, 0);
        T.Check("no food goes to the top of the hills", highUp, 0, 0);
        T.Check("no food goes further than 3 km", longFood, 0, 0);
        T.Check("there is always somewhere to ride", noRide, 0, 0);
        T.True("paper rounds have at least 6 houses (" + shortPaper + " of 2400 shorter)", shortPaper < 48);
        T.Check("no paper goes to an apartment lobby", lobby, 0, 0);

        // Every depot outside of trucking and flying is in a town, and has work around it.
        int stranded = 0;
        foreach (Stop b in db.OfType(StopType.Base))
        {
            if (b.HasFlag("aircargo")) continue;
            int homes = 0;
            foreach (Stop h in db.OfType(StopType.Home)) if (Metro.Suits(b.X, b.Y, h) && h.Distance2D(b.X, b.Y) < 5000) homes++;
            if (Metro.At(b.X, b.Y) == Town.None || homes < 8) stranded++;
        }
        T.Check("every depot has work in its own town", stranded, 0, 0);
        Stop sandy = db.ById("base_ambulance_sandy");
        Stop hospital = JobTable.NearestBase(db, JobTable.Find(DutyJob.Paramedic), sandy.X, sandy.Y, true);
        T.True("Sandy Shores patients stay in Sandy Shores", hospital != null && Metro.At(hospital.X, hospital.Y) == Town.SandyShores);
        T.True("Chumash, Harmony and the Tataviam freeway are out of town", Metro.At(-3167, 1089) == Town.None && Metro.At(1175, 2645) == Town.None && Metro.At(2588, 382) == Town.None);
    }

    private static void TestStopPicker()
    {
        T.Section("StopPicker");
        var db = new StopDb();
        db.Add(new Stop { Type = StopType.Home, Id = "h1", X = 200, Y = 0, Z = 10, OpenHour = 0, CloseHour = 24 });
        db.Add(new Stop { Type = StopType.Home, Id = "h2", X = 500, Y = 0, Z = 10, OpenHour = 0, CloseHour = 24 });
        db.Add(new Stop { Type = StopType.Home, Id = "zancudo", X = -2200, Y = 3100, Z = 32, OpenHour = 0, CloseHour = 24 });
        db.Add(new Stop { Type = StopType.Home, Id = "dayonly", X = 300, Y = 0, Z = 10, OpenHour = 9, CloseHour = 17 });

        T.True("Fort Zancudo is restricted", StopPicker.IsRestrictedZone(-2200, 3100));
        T.True("Bolingbroke Prison is restricted", StopPicker.IsRestrictedZone(1690, 2600));
        T.True("Downtown LS not restricted", !StopPicker.IsRestrictedZone(200, -900));

        var picker = new StopPicker();
        var rng = new Rng(7UL);

        // Restricted stop never picked even if in range.
        Stop pZ = picker.Pick(db, StopType.Home, -2200, 3100, 0, 500, 12, null, false, rng);
        T.True("restricted stop excluded", pZ == null);

        // Night hour excludes dayonly; remembering h1 forces h2.
        picker.Remember("h1");
        Stop pNight = picker.Pick(db, StopType.Home, 0, 0, 100, 600, 22, null, false, rng);
        T.Equal("recent h1 and closed dayonly skipped -> h2", pNight != null ? pNight.Id : null, "h2");

        // PreferredTaxiFlag biases nightlife at night and offices/beach/airport by day.
        T.Equal("night roll 0 -> bar", StopPicker.PreferredTaxiFlag(23, null), "bar");
        T.Equal("day roll 0 -> office", StopPicker.PreferredTaxiFlag(10, null), "office");
        T.Equal("evening roll 0 -> hotel", StopPicker.PreferredTaxiFlag(19, null), "hotel");
    }

    private static void TestRecoveryRules()
    {
        T.Section("RecoveryRules");
        T.Check("ToPickup 0km = 5 min", RecoveryRules.ToPickupTimeoutMs(0), 300000, 0);
        T.Check("ToPickup 4km = 11 min", RecoveryRules.ToPickupTimeoutMs(4), 660000, 0);
        T.Check("ToDropoff 4km = 16.5 min", RecoveryRules.ToDropoffTimeoutMs(4), 990000, 0);

        T.True("abandon 2m warns", RecoveryRules.Evaluate(RecoveryEvent.VehicleAbandoned2Min, JobState.ToDropoff).Action == RecoveryAction.Warn);
        T.True("abandon 3m fails", RecoveryRules.Evaluate(RecoveryEvent.VehicleAbandoned3Min, JobState.ToDropoff).Action == RecoveryAction.FailNoPay);
        T.True("destroyed fails", RecoveryRules.Evaluate(RecoveryEvent.VehicleDestroyed, JobState.ToDropoff).Action == RecoveryAction.FailNoPay);
        T.True("wanted continues", RecoveryRules.Evaluate(RecoveryEvent.WantedLevel, JobState.ToDropoff).Action == RecoveryAction.Continue);
        T.True("offroute 2m partial pay", RecoveryRules.Evaluate(RecoveryEvent.OffRoute2Min, JobState.ToDropoff).Action == RecoveryAction.EndPartialPay);
        T.True("mission interrupts partial", RecoveryRules.Evaluate(RecoveryEvent.MissionOrSideJob, JobState.ToDropoff).Action == RecoveryAction.InterruptPartialPay);
        RecoveryOutcome sw = RecoveryRules.Evaluate(RecoveryEvent.CharacterSwitch, JobState.ToDropoff);
        T.True("char switch interrupts & clears duty", sw.Action == RecoveryAction.InterruptPartialPay && sw.ClearDuty);
        T.True("death fails no pay", RecoveryRules.Evaluate(RecoveryEvent.Death, JobState.ToDropoff).Action == RecoveryAction.FailNoPay);
        var en = JobsAndGigs.Core.Lang.Read(Path.Combine(_repoRoot, "src", "Content", "lang", "en.json"));
        foreach (RecoveryEvent ev in new[] { RecoveryEvent.Death, RecoveryEvent.Arrest, RecoveryEvent.CrewAttacked, RecoveryEvent.VehicleDestroyed, RecoveryEvent.VehicleAbandoned3Min })
            T.True(ev + " fails and says why", RecoveryRules.Evaluate(ev, JobState.AtPickup).Action == RecoveryAction.FailNoPay
                && RecoveryRules.FailKey(ev).StartsWith("job.fail.") && en.ContainsKey(RecoveryRules.FailKey(ev)));
        T.True("AtDropoff timeout pays only part", RecoveryRules.Evaluate(RecoveryEvent.TimeoutAtDropoff, JobState.AtDropoff).Action == RecoveryAction.InterruptPartialPay);
        T.True("ToPickup timeout cancels with no rating hit", RecoveryRules.Evaluate(RecoveryEvent.TimeoutToPickup, JobState.ToPickup).Rating == RatingImpact.None);

        // Rockstar's out-of-vehicle rule: no countdown, fails only far from the vehicle, and only after two minutes away.
        T.True("vehicle left behind fails", RecoveryRules.Evaluate(RecoveryEvent.VehicleLeftBehind, JobState.ToDropoff).Action == RecoveryAction.FailNoPay
            && en.ContainsKey(RecoveryRules.FailKey(RecoveryEvent.VehicleLeftBehind)));
        T.True("249 m isn't left behind", !RecoveryRules.LeftBehind(249f, 600000));
        T.True("251 m after 2 min is left behind", RecoveryRules.LeftBehind(251f, 120000));
        T.True("251 m inside 2 min isn't left behind", !RecoveryRules.LeftBehind(251f, 119999));
        T.True("far away inside 2 min isn't left behind", !RecoveryRules.LeftBehind(5000f, 60000));
        T.True("only between stops", RecoveryRules.DrivingState(JobState.ToPickup) && RecoveryRules.DrivingState(JobState.ToDropoff)
            && !RecoveryRules.DrivingState(JobState.AtPickup) && !RecoveryRules.DrivingState(JobState.AtDropoff));
        T.True("stops are walking time for most jobs", !RecoveryRules.TravelState(DutyJob.Delivery, JobState.AtDropoff)
            && !RecoveryRules.TravelState(DutyJob.Taxi, JobState.AtPickup) && RecoveryRules.TravelState(DutyJob.Taxi, JobState.ToDropoff));
        T.True("paper and air cargo stops are all legs", RecoveryRules.TravelState(DutyJob.PaperRoute, JobState.AtDropoff)
            && RecoveryRules.TravelState(DutyJob.PaperRoute, JobState.ToDropoff) && RecoveryRules.TravelState(DutyJob.AirCargo, JobState.AtPickup)
            && RecoveryRules.TravelState(DutyJob.AirCargo, JobState.AtDropoff) && !RecoveryRules.TravelState(DutyJob.PaperRoute, JobState.Offered));

        // Wanted during a call.
        T.True("vigilante ignores wanted", !RecoveryRules.WantedHolds(DutyJob.Vigilante, JobState.ToDropoff));
        T.True("cash transit ignores wanted", !RecoveryRules.WantedHolds(DutyJob.CashTransit, JobState.ToPickup));
        T.True("delivery holds when wanted", RecoveryRules.WantedHolds(DutyJob.Delivery, JobState.ToDropoff));
        T.True("taxi pickup cancels when wanted", RecoveryRules.WantedCancels(DutyJob.Taxi, JobState.ToPickup));
        T.True("chauffeur pickup cancels when wanted", RecoveryRules.WantedCancels(DutyJob.Chauffeur, JobState.ToPickup));
        T.True("taxi with a passenger holds", !RecoveryRules.WantedCancels(DutyJob.Taxi, JobState.ToDropoff));
        RecoveryOutcome wl = RecoveryRules.Evaluate(RecoveryEvent.WantedTooLong, JobState.ToDropoff);
        T.True("wanted 3 min interrupts, no rating hit", wl.Action == RecoveryAction.InterruptPartialPay && wl.Rating == RatingImpact.None);
        RecoveryOutcome wp = RecoveryRules.Evaluate(RecoveryEvent.WantedBeforePickup, JobState.ToPickup);
        T.True("wanted before pickup cancels, no rating hit", wp.Action == RecoveryAction.CancelNoPay && wp.Rating == RatingImpact.None);
        T.Check("wanted ends after 180 s", RecoveryRules.WantedEndMs, 180000, 0);
        foreach (RecoveryEvent ev in new[] { RecoveryEvent.WantedTooLong, RecoveryEvent.WantedBeforePickup, RecoveryEvent.TimeoutToPickup })
            foreach (bool paid in new[] { false, true })
                T.True(ev + (paid ? " paid" : "") + " says why", RecoveryRules.EndKey(ev, paid) != null && en.ContainsKey(RecoveryRules.EndKey(ev, paid)));
    }

    private static void TestTimerRules()
    {
        T.Section("TimerRules");
        T.True("white at 60 s", !TimerRules.IsRed(60000));
        T.True("red under 60 s", TimerRules.IsRed(59999));
        T.Check("no beep at 12 s", TimerRules.BeepSlot(12000), -1, 0);
        T.Check("no beep at 0", TimerRules.BeepSlot(0), -1, 0);
        T.Check("beep slot 11 s", TimerRules.BeepSlot(11000), 11, 0);
        T.Check("beep slot 10.5 s", TimerRules.BeepSlot(10500), 11, 0);
        T.Check("beep slot 5.5 s", TimerRules.BeepSlot(5500), 6, 0);
        T.Check("beep slot 5 s", TimerRules.BeepSlot(5000), 110, 0);
        T.Check("beep slot 4.6 s", TimerRules.BeepSlot(4600), 110, 0);
        T.Check("beep slot 4.5 s", TimerRules.BeepSlot(4500), 109, 0);
        T.Check("beep slot 0.3 s", TimerRules.BeepSlot(300), 101, 0);
        int beeps = 0, last = -1;
        for (int ms = 15000; ms >= -100; ms -= 16)
        {
            int slot = TimerRules.BeepSlot(ms);
            if (slot != last && slot != -1) beeps++;
            last = slot;
        }
        T.Check("beeps from 11 s down: 6 slow + 10 fast", beeps, 16, 0);
        T.Equal("format 0", TimerRules.Format(0), "0:00");
        T.Equal("format 65", TimerRules.Format(65), "1:05");
        T.Equal("format 3725", TimerRules.Format(3725), "1:02:05");
        T.Check("seconds round up", TimerRules.ShownSeconds(1), 1, 0);
        T.Check("seconds at 0", TimerRules.ShownSeconds(0), 0, 0);
    }

    private static void TestLoadBoard()
    {
        T.Section("LoadBoard");
        var db = new StopDb();
        db.Add(new Stop { Type = StopType.TruckDest, Id = "td_fuel", X = 1700, Y = 3700, Z = 34, Flags = new[] { "tanker" } });
        db.Add(new Stop { Type = StopType.TruckDest, Id = "td_cont", X = 800, Y = -2200, Z = 28, Flags = new[] { "container" } });
        db.Add(new Stop { Type = StopType.TruckDest, Id = "td_flat", X = 2100, Y = 4800, Z = 41, Flags = new[] { "flatbed" } });
        db.Add(new Stop { Type = StopType.TruckDest, Id = "td_logs", X = -500, Y = 5300, Z = 70, Flags = new[] { "logs" } });

        var board = new LoadBoard();
        var cfg = new Config();
        var rng = new Rng(123UL);

        T.True("generates 3 loads on first hour", board.RefreshIfNeeded(db, 1200, -3250, 10, cfg, rng));
        T.Check("3 loads created", board.Current.Count, 3, 0);
        T.Equal("slot 0 is fuel tanker", board.Current[0].TrailerModel, "tanker");
        T.True("slot 0 weight heavy", board.Current[0].Weight == CargoWeight.Heavy);
        T.Equal("slot 1 is container docktrailer", board.Current[1].TrailerModel, "docktrailer");
        T.True("slot 1 weight light", board.Current[1].Weight == CargoWeight.Light);
        T.True("same hour does not refresh", !board.RefreshIfNeeded(db, 1200, -3250, 10, cfg, rng));
        T.True("next hour refreshes", board.RefreshIfNeeded(db, 1200, -3250, 11, cfg, rng));
    }
}
