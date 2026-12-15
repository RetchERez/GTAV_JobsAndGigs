using System;
using System.Collections.Generic;
using System.IO;
using JobsAndGigs.Core;
using JobsAndGigs.Data;
using JobsAndGigs.Rules;

/// <summary>Plays long shifts of every job with the shipped stops and default pay, and checks that no job earns far more or less
/// per hour than planned (DESIGN 10.1). The times are estimates: 80 s a mile by car, as the mod's own timers use.</summary>
static class EconomyTests
{
    private const double CarMile = 80, TruckMile = 95; // seconds
    private const int Runs = 3000;

    private sealed class Trek { public double Miles, PaidMiles, Seconds; public int Stops; public float X, Y; }

    private static StopDb _db;
    private static readonly StopType[] Doors = { StopType.Home, StopType.Business };
    private static readonly StopType[] Any = { StopType.TaxiDest, StopType.Home, StopType.Business };

    public static void Run(string repoRoot, StopDb db = null)
    {
        T.Section(db != null ? "Pay per hour beside Fronts & Rivals" : "Pay per hour");
        _db = db ?? StopLoader.LoadFile(Path.Combine(repoRoot, "src", "Content", "stops.dat")).Db;
        var c = new Config();

        // job, hourly low-high, single run low-high (the middle 80% of runs must fall inside)
        Job("Delivery", 2300, 3300, 100, 400, Delivery, r => Pay(c.DeliveryBase, c.DeliveryPerMile, 0, c.DeliveryMaxTip, r));
        Job("Taxi", 2600, 3600, 100, 450, Taxi, r => Pay(c.TaxiBase, c.TaxiPerMile, 0, c.TaxiMaxTip, r));
        Job("Courier", 3300, 4300, 400, 900, (x, y, p, g) => Route(x, y, p, g, 3 + g.Next(3), 2500, 250, 2200, 45, null), r => Work(c, DutyJob.Courier, r) + HardCall(c.Work(DutyJob.Courier), r));
        Job("Garbage", 3300, 4300, 400, 900, (x, y, p, g) => Route(x, y, p, g, 5 + g.Next(3), 2500, 100, 900, 35, null), r => Work(c, DutyJob.Garbage, r));
        Job("Bus", 3300, 4300, 400, 900, Bus, r => Work(c, DutyJob.Bus, r));
        Job("Tow", 3800, 4900, 250, 650, Tow, r => Work(c, DutyJob.Tow, r) * 0.9);
        Job("Paramedic", 3800, 4900, 250, 650, Paramedic, r => Work(c, DutyJob.Paramedic, r) + HardCall(c.Work(DutyJob.Paramedic), r));
        Job("Firefighter", 3800, 4900, 250, 650, Fire, r => Work(c, DutyJob.Firefighter, r));
        Job("Trucking", 4300, 5800, 450, 3000, Trucking, r => Pay(c.TruckingBase, c.TruckingPerMile, 0, 0, r) * 0.92);
        Job("Chauffeur", 4300, 5800, 600, 1500, Chauffeur, r => Work(c, DutyJob.Chauffeur, r));
        Job("CashTransit", 4700, 6300, 500, 1400, Cash, r => Work(c, DutyJob.CashTransit, r) * 0.92 + 80);
        Job("Vigilante", 4700, 6300, 200, 450, Chase, r => WorkRules.VigilantePay(c.Work(DutyJob.Vigilante).Base, 2) + WorkRules.ArrestBonus * 0.5);
        Job("Mechanic", 3800, 4900, 200, 650, Mechanic, r => Work(c, DutyJob.Mechanic, r));
        Job("AirCargo", 4300, 5800, 450, 1100, Air, r => Work(c, DutyJob.AirCargo, r));
        Job("PaperRoute", 2300, 3300, 200, 500, Paper, r => Work(c, DutyJob.PaperRoute, r));
        LoadChoice(c);
    }

    /// <summary>You choose the load yourself, so no distance may be the obvious one to repeat all day.</summary>
    private static void LoadChoice(Config c)
    {
        double near = LoadPerHour(c, 1.0), far = LoadPerHour(c, 8.0);
        T.True("trucking: a 1 mi load ($" + (int)near + "/h) and an 8 mi load ($" + (int)far + "/h) are both worth taking", near < far * 1.4 && far < near * 1.4);
    }

    private static double LoadPerHour(Config c, double miles)
    {
        return PayRules.Compute(c.TruckingBase, c.TruckingPerMile, miles, 1.0, 0, 1, false).Total * 0.92 / (120 + miles * (TruckMile + CarMile)) * 3600;
    }

    private static void Job(string name, double lo, double hi, double runLo, double runHi, Func<float, float, StopPicker, Rng, Trek> play, Func<Trek, double> pay)
    {
        var rng = new Rng(77);
        var picker = new StopPicker();
        var pays = new List<double>();
        double time = 0, total = 0, miles = 0;
        float x = -100, y = -900;
        for (int n = 0; n < Runs; n++)
        {
            if (n % 10 == 0) { x = -300 + rng.Next(900); y = -1500 + rng.Next(1500); } // a new shift, in the city
            Trek r = play(x, y, picker, rng);
            if (r == null) { n--; x = -100; y = -900; continue; }
            double p = pay(r);
            pays.Add(p);
            total += p;
            time += r.Seconds;
            miles += r.PaidMiles;
            x = r.X; y = r.Y;
        }
        pays.Sort();
        double perHour = total / time * 3600, p10 = pays[Runs / 10], p90 = pays[Runs * 9 / 10];
        string line = name + ": $" + (int)perHour + "/h, a run $" + (int)p10 + "-" + (int)p90 + " (average $" + (int)(total / Runs) + ", "
            + (time / Runs / 60).ToString("0.0") + " min, " + (miles / Runs).ToString("0.0") + " mi)";
        T.True(line + " | planned $" + lo + "-" + hi + "/h", perHour >= lo && perHour <= hi);
        T.True(name + " runs stay in $" + runLo + "-" + runHi, p10 >= runLo && p90 <= runHi);
    }

    private static double Pay(int b, int mile, int stop, int tip, Trek r) { return PayRules.Compute(b + stop * r.Stops, mile, r.PaidMiles, 1.0, tip, 0.85, false).Total; }
    private static double Work(Config c, DutyJob j, Trek r) { var w = c.Work(j); return Pay(w.Base, w.PerMile, w.PerStop, w.MaxTip, r); }
    private static double Miles(Stop s, float x, float y) { return PayRules.RouteMiles(0, s.Distance2D(x, y)); }

    /// <summary>Wait for the offer (60 s on average), drive to the pickup, then to the drop-off.</summary>
    private static Trek Trip(float x, float y, Stop a, Stop b, double handling, double mile = CarMile)
    {
        if (a == null || b == null) return null;
        double paid = Miles(b, a.X, a.Y);
        return new Trek { PaidMiles = paid, Seconds = 60 + (Miles(a, x, y) + paid) * mile + handling, X = b.X, Y = b.Y };
    }

    private static Trek Delivery(float x, float y, StopPicker p, Rng g)
    {
        Stop a = p.Pick(_db, StopType.Restaurant, x, y, 120, 2000, 14, null, false, g, Metro.InCity) ?? p.Pick(_db, StopType.Restaurant, x, y, 20, 5500, 14, null, false, g, Metro.InCity);
        if (a == null) return null;
        p.Remember(a.Id);
        return Trip(x, y, a, p.Pick(_db, g.Next(3) == 0 ? StopType.Business : StopType.Home, a.X, a.Y, 350, 3000, 14, null, false, g, StopFit.Food), 60);
    }

    private static Trek Taxi(float x, float y, StopPicker p, Rng g)
    {
        var a = new Stop { X = x + 150 + g.Next(250), Y = y };
        return Trip(x, y, a, p.Pick(_db, StopType.TaxiDest, a.X, a.Y, 500, 5000, 14, null, false, g, StopFit.Ride), 30);
    }

    private static Trek Route(float x, float y, StopPicker p, Rng g, int count, float first, float min, float max, double perStop, Func<int, Stop, bool> fits, StopType[] types = null)
    {
        List<Stop> r = WorkRules.PickRoute(_db, p, types ?? Doors, x, y, count, first, min, max, 14, g, fits);
        if (r.Count < 3) return null;
        StopFit.InOrder(r, 0, x, y);
        return Legs(x, y, r, 0, perStop);
    }

    private static Trek Legs(float x, float y, List<Stop> r, int paidFrom, double perStop)
    {
        var run = new Trek { Stops = r.Count - paidFrom, Seconds = 60 + r.Count * perStop };
        for (int i = 0; i < r.Count; i++)
        {
            double m = Miles(r[i], x, y);
            run.Seconds += m * CarMile;
            if (i >= paidFrom) run.PaidMiles += m;
            x = r[i].X; y = r[i].Y;
        }
        run.X = x; run.Y = y;
        return run;
    }

    /// <summary>What the harder calls add, averaged over all of them.</summary>
    private static double HardCall(Config.WorkSettings w, Trek r) { return (w.Base + w.PerStop * r.Stops) * (WorkRules.HardCallWorth - 1) * WorkRules.HardCallPercent / 100.0; }

    private static Trek Bus(float x, float y, StopPicker p, Rng g)
    {
        return Route(x, y, p, g, 5 + g.Next(3), 2500, 350, 1800, 17, (i, s) => StopFit.Bus(s), new[] { StopType.TaxiDest });
    }

    private static Trek Cash(float x, float y, StopPicker p, Rng g)
    {
        List<Stop> r = WorkRules.PickRoute(_db, p, new[] { StopType.Business }, x, y, 3, 3000, 300, 2500, 14, g, (i, s) => StopFit.Cash(s));
        if (r.Count < 3) return null;
        StopFit.InOrder(r, 0, x, y);
        r.Add(JobTable.NearestOf(_db, JobTable.Banks, r[2].X, r[2].Y));
        Trek run = Legs(x, y, r, 0, 45);
        run.Stops = 3;
        return run;
    }

    private static Trek Chauffeur(float x, float y, StopPicker p, Rng g)
    {
        int count = 3 + g.Next(2);
        List<Stop> r = WorkRules.PickRoute(_db, p, Any, x, y, count, 6000, 400, 4500, 14, g, (i, s) => i == 0 || i == count - 1 ? StopFit.VipHome(s) : StopFit.VipPlace(s));
        return r.Count < count ? null : Legs(x, y, r, 1, 40);
    }

    private static Trek Tow(float x, float y, StopPicker p, Rng g)
    {
        Predicate<Stop> fits = s => StopFit.Tow(s) && StopFit.FarFrom(_db, JobTable.Garages, s);
        Stop a = p.Pick(_db, Doors[g.Next(2)], x, y, 350, 2500, 14, null, false, g, fits) ?? p.Pick(_db, StopType.Home, x, y, 200, 5000, 14, null, false, g, fits);
        if (a == null) return null;
        p.Remember(a.Id);
        return Trip(x, y, a, JobTable.NearestOf(_db, JobTable.Garages, a.X, a.Y), 75);
    }

    private static Trek Paramedic(float x, float y, StopPicker p, Rng g)
    {
        Predicate<Stop> fits = s => StopFit.Patient(s) && StopFit.FarFrom(_db, JobTable.Hospitals, s);
        Stop a = p.Pick(_db, g.Next(2) == 0 ? StopType.Home : StopType.TaxiDest, x, y, 400, 2500, 14, null, false, g, fits) ?? p.Pick(_db, StopType.Home, x, y, 200, 5000, 14, null, false, g, fits);
        if (a == null) return null;
        p.Remember(a.Id);
        return Trip(x, y, a, JobTable.NearestOf(_db, JobTable.Hospitals, a.X, a.Y), 50);
    }

    private static Trek Fire(float x, float y, StopPicker p, Rng g)
    {
        Stop a = p.Pick(_db, g.Next(3) == 0 ? StopType.Business : StopType.Home, x, y, 400, 2500, 14, null, false, g, StopFit.Fire) ?? p.Pick(_db, StopType.Home, x, y, 200, 5000, 14, null, false, g, StopFit.Fire);
        if (a == null) return null;
        p.Remember(a.Id);
        double m = Miles(a, x, y);
        return new Trek { PaidMiles = m, Seconds = 60 + m * CarMile + 80, X = a.X, Y = a.Y };
    }

    private static Trek Mechanic(float x, float y, StopPicker p, Rng g)
    {
        Predicate<Stop> fits = s => StopFit.Tow(s) && StopFit.FarFrom(_db, JobTable.Garages, s);
        Stop a = p.Pick(_db, Doors[g.Next(2)], x, y, 350, 2500, 14, null, false, g, fits) ?? p.Pick(_db, StopType.Home, x, y, 200, 5000, 14, null, false, g, fits);
        if (a == null) return null;
        p.Remember(a.Id);
        double m = Miles(a, x, y);
        return new Trek { PaidMiles = m, Seconds = 60 + m * CarMile + 95, X = a.X, Y = a.Y };
    }

    /// <summary>About 50 m/s in a small plane, plus taking off, lining up and landing.</summary>
    private static Trek Air(float x, float y, StopPicker p, Rng g)
    {
        Stop field = _db.ById(g.Next(2) == 0 ? "base_air_sandy" : "base_air_grapeseed");
        List<Stop> r = WorkRules.PickRoute(_db, p, new[] { StopType.TruckDest }, field.X, field.Y, 3, 4500, 900, 4500, 14, g, (i, s) => StopFit.AirDrop(s), true);
        if (r.Count < 3) return null;
        r.Add(field);
        Trek t = Legs(field.X, field.Y, r, 0, 0);
        t.Stops = 3;
        t.Seconds = 60 + t.PaidMiles * 32 + 3 * 20 + 90;
        t.X = x; t.Y = y;
        return t;
    }

    private static Trek Paper(float x, float y, StopPicker p, Rng g)
    {
        Stop stand = _db.ById(g.Next(2) == 0 ? "base_paper_vespucci" : "base_paper_davis");
        List<Stop> r = WorkRules.PickRoute(_db, p, new[] { StopType.Home }, stand.X, stand.Y, 8, 350, 40, 450, 14, g, (i, s) => StopFit.House(s));
        if (r.Count < 4) return null;
        StopFit.InOrder(r, 0, stand.X, stand.Y);
        Trek t = Legs(stand.X, stand.Y, r, 0, 0);
        t.Seconds = 60 + t.PaidMiles * 150 + r.Count * 8;
        t.X = x; t.Y = y;
        return t;
    }

    /// <summary>Out with the load, and back to the port for the next one.</summary>
    private static Trek Trucking(float x, float y, StopPicker p, Rng g)
    {
        Stop port = _db.ById("port_ls_trailer");
        var board = new LoadBoard();
        board.RefreshIfNeeded(_db, port.X, port.Y, 14, new Config(), g, true);
        Stop d = board.Current[g.Next(board.Current.Count)].Destination;
        double m = Miles(d, port.X, port.Y);
        return new Trek { PaidMiles = m, Seconds = 120 + m * (TruckMile + CarMile), X = x, Y = y };
    }

    private static Trek Chase(float x, float y, StopPicker p, Rng g)
    {
        // The next one comes at once; now and then one gets away, and it takes a while before the next call.
        return new Trek { Seconds = 5 + 15 + 80 + g.Next(120) + 25 + (g.Next(5) == 0 ? 75 : 0), X = x, Y = y };
    }
}
