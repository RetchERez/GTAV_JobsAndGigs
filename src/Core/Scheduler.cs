// Jobs & Gigs: runs each system at its own rate on one free-roam clock.
// - Gated systems only run while the pause gate is open, and their timers freeze while it's closed.
// - Every system runs inside try/catch. 3 failures within 60 s switches that system off for the session.
// Pure: no game calls (the caller passes the time in), so it is unit-tested.
using System;
using System.Collections.Generic;

namespace JobsAndGigs.Core
{
    public sealed class Scheduler
    {
        /// <summary>Longest step the free-roam clock takes in one tick, so a hitch or pause menu can't fast-forward timers.</summary>
        public const int MaxStepMs = 1000;

        public delegate void FailureHandler(string jobName, string displayName, Exception error, bool disabledNow);

        private sealed class TaskEntry
        {
            public string Name;
            public string DisplayName;
            public int PeriodMs;
            public long NextAt;
            public Action Run;
            public bool RunWhilePaused;
            public bool Disabled;
            public readonly FailureWindow Failures = new FailureWindow();
        }

        /// <summary>Told the name and time of a system that held up a frame. Dev tools only; null = nothing is measured.</summary>
        public Action<string, double> OnSlow;
        private const double SlowMs = 30;
        private readonly System.Diagnostics.Stopwatch _watch = new System.Diagnostics.Stopwatch();

        private readonly List<TaskEntry> _tasks = new List<TaskEntry>();
        private readonly FailureHandler _onFailure;
        private long _activeMs;
        private int _lastRealMs;
        private bool _hasLast;

        public Scheduler(FailureHandler onFailure)
        {
            _onFailure = onFailure;
        }

        /// <summary>Milliseconds of open-gate time since the script started. Frozen while paused.</summary>
        public long ActiveMs { get { return _activeMs; } }

        /// <param name="name">Log name, e.g. "Duty".</param>
        /// <param name="displayName">What the player reads if it switches off, e.g. "offers".</param>
        /// <param name="periodMs">0 = every tick.</param>
        /// <param name="runWhilePaused">UI tasks run even while the gate is closed, so menus never freeze.</param>
        public void Add(string name, string displayName, int periodMs, Action run, bool runWhilePaused = false)
        {
            _tasks.Add(new TaskEntry
            {
                Name = name,
                DisplayName = displayName,
                PeriodMs = periodMs,
                Run = run,
                RunWhilePaused = runWhilePaused,
                NextAt = 0
            });
        }

        public bool IsDisabled(string name)
        {
            for (int i = 0; i < _tasks.Count; i++)
                if (_tasks[i].Name == name) return _tasks[i].Disabled;
            return false;
        }

        /// <summary>Call once per tick.</summary>
        public void Update(int realNowMs, bool gateOpen)
        {
            if (_hasLast && gateOpen)
            {
                int step = realNowMs - _lastRealMs;
                if (step < 0) step = 0;
                if (step > MaxStepMs) step = MaxStepMs;
                _activeMs += step;
            }
            _lastRealMs = realNowMs;
            _hasLast = true;

            for (int i = 0; i < _tasks.Count; i++)
            {
                TaskEntry task = _tasks[i];
                if (task.Disabled) continue;

                if (task.RunWhilePaused)
                {
                    if (task.PeriodMs > 0 && realNowMs < task.NextAt) continue;
                    if (task.PeriodMs > 0) task.NextAt = realNowMs + task.PeriodMs;
                }
                else
                {
                    if (!gateOpen) continue;
                    if (_activeMs < task.NextAt) continue;
                    task.NextAt = _activeMs + task.PeriodMs;
                }

                try
                {
                    if (OnSlow != null) _watch.Restart();
                    task.Run();
                    if (OnSlow != null && _watch.Elapsed.TotalMilliseconds >= SlowMs) OnSlow(task.Name, _watch.Elapsed.TotalMilliseconds);
                }
                catch (Exception ex)
                {
                    bool disable = task.Failures.Record(realNowMs);
                    if (disable) task.Disabled = true;
                    if (_onFailure != null)
                    {
                        try { _onFailure(task.Name, task.DisplayName, ex, disable); } catch { }
                    }
                }
            }
        }
    }
}
