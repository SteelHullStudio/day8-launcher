using System;
using System.Collections.Generic;
using System.Linq;

namespace Day8.Launcher
{
    /// <summary>
    /// What is still to come before the game can start, in one line for the player: the parts still coming (the server's
    /// files, Day8 NUI, …), how much is left of all of them together and, once the speed is known, about how long that
    /// takes at the speed of the last seconds. Times are seconds from any fixed start (the window's clock, or a test's).
    /// </summary>
    public sealed class DownloadsLeft
    {
        private readonly List<string> _order = new List<string>();
        private readonly Dictionary<string, (long done, long total, long high)> _parts = new Dictionary<string, (long, long, long)>();
        private readonly LinkedList<(double t, long moved)> _samples = new LinkedList<(double, long)>();
        private readonly object _gate = new object();
        private long _moved;   // bytes that came since the parts were added, each once (what was already there is no speed)

        /// <summary>Seconds of history for the speed.</summary>
        public double Window = 6;

        /// <summary>
        /// A part's state: bytes done (already there counts as done) of its total. A count can go back: a file that broke
        /// off is counted back until its next try resumes it, and of downloads at the same time an older count can come in
        /// after a newer one. Only bytes beyond the furthest count so far are taken for speed, so none counts twice.
        /// </summary>
        public void Set(string part, long done, long total, double now)
        {
            lock (_gate)
            {
                done = Math.Max(0, done); total = Math.Max(0, total);
                var reached = Math.Min(done, total);
                if (_parts.TryGetValue(part, out var was))
                {
                    var high = was.total == total ? was.high : reached;   // another total: another download, counted from here
                    _moved += Math.Max(0, reached - high);
                    reached = Math.Max(reached, high);
                }
                else _order.Add(part);
                _parts[part] = (done, total, reached);
                _samples.AddLast((now, _moved));
                while (_samples.Count > 2 && _samples.First.Value.t < now - Window) _samples.RemoveFirst();
            }
        }

        /// <summary>A part that has fully come (its total stays in the sum).</summary>
        public void Complete(string part, double now)
        {
            if (!Has(part)) return;
            var total = TotalOf(part);
            Set(part, total, total, now);
        }

        public long TotalOf(string part) { lock (_gate) return _parts.TryGetValue(part, out var p) ? p.total : 0; }

        /// <summary>A part that no longer comes (a new join starts over).</summary>
        public void Remove(string part)
        {
            lock (_gate) { _parts.Remove(part); _order.Remove(part); }
        }

        public bool Has(string part) { lock (_gate) return _parts.ContainsKey(part); }

        /// <summary>Bytes still to come, all parts together.</summary>
        public long Left { get { lock (_gate) return _parts.Values.Sum(p => Math.Max(0, p.total - p.done)); } }

        public long Total { get { lock (_gate) return _parts.Values.Sum(p => p.total); } }

        public long LeftOf(string part) { lock (_gate) return _parts.TryGetValue(part, out var p) ? Math.Max(0, p.total - p.done) : 0; }

        /// <summary>Of the last seconds, how many show a change of speed on their own.</summary>
        public double RecentWindow = 2;
        /// <summary>
        /// Bytes per second over the last seconds; 0 while that is not known yet (less than 1.5 s of history). When the last
        /// two seconds (and the last one) differ from that by more than 30% the speed has changed (a download held back for the players on a
        /// server speeds up, a line gets busy) and those count, so the time left follows the new speed at once; small ups and
        /// downs keep the calm average of the whole window.
        /// </summary>
        public double Rate
        {
            get
            {
                lock (_gate)
                {
                    if (_samples.Count < 2) return 0;
                    var a = _samples.First.Value; var b = _samples.Last.Value;
                    if (b.t - a.t < 1.5) return 0;
                    var whole = (b.moved - a.moved) / (b.t - a.t);
                    double Since(double back)
                    {
                        for (var n = _samples.Last; n != null; n = n.Previous)
                            if (n.Value.t <= b.t - back) return n.Value.t > a.t ? (b.moved - n.Value.moved) / (b.t - n.Value.t) : double.NaN;
                        return double.NaN;
                    }
                    // A change only when the last second says the same: one late count is no new speed.
                    var two = Since(RecentWindow); var one = Since(RecentWindow / 2);
                    if (!double.IsNaN(two) && !double.IsNaN(one) && Math.Abs(two - whole) > 0.3 * whole
                        && Math.Sign(one - whole) == Math.Sign(two - whole) && Math.Abs(one - whole) > 0.15 * whole) return two;
                    return whole;
                }
            }
        }

        /// <summary>
        /// "Downloading for this server: 152 MB left of 210 MB (Day8 NUI 140 MB, the server's files 12 MB), about 25 s".
        /// With one part left only that part is named, with its own size; without a known speed there is no time. Null when
        /// nothing is left.
        /// </summary>
        public string Text()
        {
            List<(string name, long left)> coming; long left, total; double rate;
            lock (_gate)
            {
                coming = _order.Select(n => (n, Math.Max(0, _parts[n].total - _parts[n].done))).Where(p => p.Item2 > 0).ToList();
                left = coming.Sum(p => p.left);
                total = coming.Count == 1 ? _parts[coming[0].Item1].total : _parts.Values.Sum(p => p.total);
            }
            if (coming.Count == 0) return null;
            rate = Rate;
            var head = coming.Count == 1
                ? $"Downloading {coming[0].name}: {ContentSync.FormatSize(left)} left of {ContentSync.FormatSize(total)}"
                : $"Downloading for this server: {ContentSync.FormatSize(left)} left of {ContentSync.FormatSize(total)} ({string.Join(", ", coming.Select(p => p.name + " " + ContentSync.FormatSize(p.left)))})";
            var eta = Eta(left, rate);
            return eta == null ? head : head + ", " + eta;
        }

        /// <summary>"about 25 s", "about 3 min" (rounded up: never sooner than the line does it); null when the speed is not known.</summary>
        public static string Eta(long left, double rate)
        {
            if (rate <= 0 || left <= 0) return null;
            var s = left / rate;
            if (s < 10) return "a few seconds";
            if (s < 60) return $"about {Math.Ceiling(s / 5) * 5:0} s";
            if (s < 3600) return $"about {Math.Ceiling(s / 60):0} min";
            return "more than an hour";
        }
    }
}
