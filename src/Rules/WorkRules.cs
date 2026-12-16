// Jobs & Gigs: numbers and timing for the vehicle jobs (ALL_JOBS_v1.0.md). Pure, unit-tested.
using System;
using System.Collections.Generic;
using JobsAndGigs.Data;

namespace JobsAndGigs.Rules
{
    /// <summary>Decides when the "hold to start" prompt shows: every time the player sits in a work vehicle, for as long as they
    /// stay in it, never while wanted or busy. Driving off without starting puts it away until they next get in.</summary>
    public sealed class StartPromptRules
    {
        public const float DriveOffSpeed = 8f;  // m/s, about 18 mph
        public const int DriveOffMs = 2000;

        private int _vehicle, _fastSince;
        private bool _dismissed;

        /// <summary>vehicle = handle of a matching work vehicle being driven, or 0. blocked = wanted, job running, menu open.</summary>
        public bool Update(int vehicle, bool blocked, int now, float speed = 0f)
        {
            if (vehicle != _vehicle) { _vehicle = vehicle; _dismissed = false; _fastSince = 0; }
            if (vehicle == 0 || blocked) return false;
            if (speed > DriveOffSpeed)
            {
                if (_fastSince == 0) _fastSince = now;
                else if (now - _fastSince >= DriveOffMs) _dismissed = true;
            }
            else _fastSince = 0;
            return !_dismissed;
        }

        public void Stop() { _dismissed = true; }
    }

    public static class WorkRules
    {
        // Cash Transit: taking the money for yourself.
        public const int StolenCashPerCase = 1500;
        public const int BanDays = 7;

        public static int StarsForTheft(int cases) { return cases <= 0 ? 0 : Math.Min(5, 2 + cases); }
        public static int StolenCash(int cases) { return Math.Max(0, cases) * StolenCashPerCase; }
        public static long BanUntil(DateTime gameNow) { return gameNow.AddDays(BanDays).Ticks; }

        /// <summary>False once the date has passed, or if the game clock went far back (an older save was loaded).</summary>
        public static bool IsBanned(long until, DateTime gameNow)
        {
            return until > gameNow.Ticks && until - gameNow.Ticks <= TimeSpan.FromDays(BanDays + 1).Ticks;
        }

        public static int BanDaysLeft(long until, DateTime gameNow)
        {
            return Math.Max(1, (int)Math.Ceiling((until - gameNow.Ticks) / (double)TimeSpan.TicksPerDay));
        }

        /// <summary>Condition lost for a drop in the vehicle's body health (0-1000 scale). Small scrapes are free.</summary>
        public static double CrashLoss(double healthDrop, double scale)
        {
            if (healthDrop < 12 || double.IsNaN(healthDrop)) return 0;
            return Math.Min(40.0, healthDrop * scale);
        }

        public static double Clamp100(double v) { return double.IsNaN(v) || v < 0 ? 0 : (v > 100 ? 100 : v); }

        /// <summary>Patient condition lost per second: an on-time drive costs about 18, so a slow one can still lose them.</summary>
        public static double PatientLossPerSecond(double estimatedSeconds) { return 18.0 / Math.Max(90.0, estimatedSeconds); }

        /// <summary>Flames at the scene: 3 when the call comes in, one more every 25 s, 8 at most.</summary>
        public static int FlamesOnArrival(double secondsSinceCall)
        {
            return Math.Max(3, Math.Min(8, 3 + (int)(secondsSinceCall / 25.0)));
        }

        public const int ArrestBonus = 50;

        // One call in five is a harder one: fragile parcels, a patient in critical condition.
        public const int HardCallPercent = 20;
        public const double HardCallWorth = 1.25;

        public struct ChaseTier { public int Cars, People, Fights; public float Speed; }

        /// <summary>What a suspect is like after so many catches in a row: two easy ones, two in faster cars who often shoot, then two people at a time.</summary>
        public static ChaseTier VigilanteTier(int caught)
        {
            if (caught < 2) return new ChaseTier { Cars = 0, People = 1, Fights = 15, Speed = 28f };
            if (caught < 4) return new ChaseTier { Cars = 1, People = 1, Fights = 45, Speed = 32f };
            return new ChaseTier { Cars = 2, People = 2, Fights = 60, Speed = 36f };
        }

        public enum Chase { Car, Bikers, OnFoot }

        /// <summary>One suspect in four runs on foot and one in five rides a motorcycle.</summary>
        public static Chase ChaseKind(int roll100) { return roll100 < 25 ? Chase.OnFoot : roll100 < 45 ? Chase.Bikers : Chase.Car; }

        public enum Scene { Street, Crash, Collapse }

        /// <summary>The critical patients are the ones who collapsed; three in ten calls are car crashes.</summary>
        public static Scene PatientScene(int roll100)
        {
            return roll100 < HardCallPercent ? Scene.Collapse : roll100 < HardCallPercent + 30 ? Scene.Crash : Scene.Street;
        }

        public static int VigilantePay(int basePay, int streak) { return basePay + 50 * Math.Max(0, Math.Min(5, streak)); }

        public static bool RobberyHappens(int stopsDone, bool alreadyHappened, int roll100, int chance)
        {
            return stopsDone >= 1 && !alreadyHappened && roll100 < chance; // rolled on each trip after the first stop; 13% each is about 1 run in 3
        }

        /// <summary>Picks a chain of stops, each within [min, max] metres of the one before. Fewer than count if the area runs out.</summary>
        /// <summary>The first stop of a route is at least this far from the player when one can be found.</summary>
        public const float FirstStopMin = 100f;

        public static List<Stop> PickRoute(StopDb db, StopPicker picker, StopType[] types, float x, float y, int count,
            float firstMax, float min, float max, int hour, Random rng, Func<int, Stop, bool> fits = null, bool anywhere = false)
        {
            var route = new List<Stop>(count);
            for (int i = 0; i < count; i++)
            {
                Stop next = null;
                int at = i;
                int start = rng.Next(types.Length);
                // The first stop is never right beside the player (Rockstar's calls start 100 m or more away);
                // only when nothing else is in range does a closer one do.
                float firstMin = Math.Min(min, 150f);
                for (int pass = i == 0 && firstMin < FirstStopMin ? 0 : 1; pass < 2 && next == null; pass++)
                {
                    float lo = i == 0 ? (pass == 0 ? Math.Min(FirstStopMin, firstMax * 0.5f) : firstMin) : min;
                    for (int t = 0; t < types.Length && next == null; t++)
                    {
                        Stop s = picker.Pick(db, types[(start + t) % types.Length], x, y, lo, i == 0 ? firstMax : max, hour, null, false, rng,
                            c => !route.Contains(c) && (fits == null || fits(at, c)), anywhere);
                        if (s != null) next = s;
                    }
                }
                if (next == null) break;
                route.Add(next);
                picker.Remember(next.Id);
                x = next.X;
                y = next.Y;
            }
            return route;
        }
    }
}
