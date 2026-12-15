// Jobs & Gigs: feed notification queue with priorities, spacing, and safe 99-char chunking
// for GTA's CELL_EMAIL_BCON text command. Pure: no game calls, unit-tested.
using System;
using System.Collections.Generic;

namespace JobsAndGigs.Core
{
    public enum NoteKind
    {
        Offer,      // incoming delivery/taxi offer
        Result,     // job completed, failed or interrupted
        Summary,    // shift summary
        Status,     // duty toggled, cab pause, route set
        System      // error or save recovery notice
    }

    public sealed class Note
    {
        public NoteKind Kind;
        public string Picture, Sender, Subject, Message;
        public long QueuedAt;
    }

    public sealed class NotifyQueue
    {
        public const int MaxQueued = 12;
        public const int DefaultMinGapMs = 1500;
        public const long StaleStatusMs = 60000;

        private readonly List<Note> _queue = new List<Note>();
        private long _lastSent = long.MinValue / 2;

        public int Count { get { return _queue.Count; } }

        /// <summary>0 = urgent (offer, result, system), 1 = normal (summary, status).</summary>
        public static int Priority(NoteKind k)
        {
            switch (k)
            {
                case NoteKind.Offer:
                case NoteKind.Result:
                case NoteKind.System:
                    return 0;
                default:
                    return 1;
            }
        }

        public bool Enqueue(Note n, long nowMs)
        {
            if (n == null || string.IsNullOrEmpty(n.Message)) return false;
            n.QueuedAt = nowMs;
            _queue.Add(n);
            while (_queue.Count > MaxQueued)
            {
                int worst = 0;
                for (int i = 1; i < _queue.Count; i++)
                    if (Priority(_queue[i].Kind) > Priority(_queue[worst].Kind)) worst = i;
                _queue.RemoveAt(worst);
            }
            return true;
        }

        public Note Next(long nowMs, int minGapMs = DefaultMinGapMs)
        {
            for (int i = _queue.Count - 1; i >= 0; i--)
                if (Priority(_queue[i].Kind) > 0 && nowMs - _queue[i].QueuedAt > StaleStatusMs)
                    _queue.RemoveAt(i);
            if (_queue.Count == 0) return null;

            int best = 0;
            for (int i = 1; i < _queue.Count; i++)
            {
                int pi = Priority(_queue[i].Kind), pb = Priority(_queue[best].Kind);
                if (pi < pb || (pi == pb && _queue[i].QueuedAt < _queue[best].QueuedAt)) best = i;
            }

            // Urgent messages (priority 0) bypass spacing so offers and payouts arrive immediately.
            if (Priority(_queue[best].Kind) > 0 && nowMs - _lastSent < Math.Max(0, minGapMs)) return null;

            Note n = _queue[best];
            _queue.RemoveAt(best);
            _lastSent = nowMs;
            return n;
        }

        public void MarkSent(long nowMs) { _lastSent = nowMs; }
        public void Clear() { _queue.Clear(); }

        /// <summary>Splits text into pieces of at most max UTF-8 bytes (the game cuts each piece off at 99), breaking at spaces and never inside a ~x~ code.</summary>
        public static List<string> Pieces(string text, int max, int most)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list;
            int at = 0;
            while (at < text.Length && list.Count < most)
            {
                int len = 0, bytes = 0;
                while (at + len < text.Length)
                {
                    char ch = text[at + len];
                    bytes += ch < 0x80 ? 1 : (ch < 0x800 ? 2 : 3);
                    if (bytes > max) break;
                    len++;
                }
                int fits = len;
                if (at + len < text.Length)
                {
                    int cut = text.LastIndexOf(' ', at + len - 1, len);
                    if (cut > at + len / 2) len = cut - at + 1;
                    int open = text.LastIndexOf('~', at + len - 1, len);
                    if (open >= at && text.Substring(at, open - at + 1).Split('~').Length % 2 == 0) len = open - at;
                }
                if (len <= 0) len = Math.Max(1, fits);
                list.Add(text.Substring(at, len));
                at += len;
            }
            return list;
        }
    }
}
