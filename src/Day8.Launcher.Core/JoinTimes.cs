using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace Day8.Launcher
{
    /// <summary>
    /// The steps of one join between Play and the game's start, with their times in milliseconds, for launcher.log. They
    /// show what a join waits for in the launcher, and which steps ran side by side.
    /// </summary>
    public sealed class JoinTimes
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly List<(string Name, long From, long To, bool Failed)> _steps = new List<(string, long, long, bool)>();

        public long Now => _clock.ElapsedMilliseconds;

        public async Task<T> Step<T>(string name, Func<Task<T>> work)
        {
            var from = Now;
            var failed = true;
            try { var r = await work().ConfigureAwait(false); failed = false; return r; }
            finally { Add(name, from, Now, failed); }
        }

        public async Task Step(string name, Func<Task> work)
        {
            var from = Now;
            var failed = true;
            try { await work().ConfigureAwait(false); failed = false; }
            finally { Add(name, from, Now, failed); }
        }

        /// <summary>A step timed from outside (for example the wait for the player's answer).</summary>
        public void Add(string name, long from, long to, bool failed = false)
        {
            lock (_steps) _steps.Add((name, from, Math.Max(from, to), failed));
        }

        /// <summary>The steps in the order they began, "name from-to", marked where they overlapped another step.</summary>
        public string Summary(string end = "game started")
        {
            List<(string Name, long From, long To, bool Failed)> s;
            lock (_steps) s = _steps.OrderBy(x => x.From).ThenBy(x => x.To).ToList();
            var parts = s.Select((x, i) =>
            {
                var side = s.Where((o, j) => j != i).Any(o => o.From < x.To && x.From < o.To);
                return $"{x.Name} {x.From}-{x.To}{(side ? " (side by side)" : "")}{(x.Failed ? " (failed)" : "")}";
            });
            return $"join times in ms after Play: {string.Join(", ", parts)}; {end} at {Now}";
        }
    }
}
