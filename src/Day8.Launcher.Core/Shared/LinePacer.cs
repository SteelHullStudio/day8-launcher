using System;
using System.Collections.Generic;

namespace Day8Core.Content
{
    /// <summary>
    /// Keeps the file downloads of a player's game below the line's speed, so they never queue in front of the game's
    /// own traffic: a train, a seat or a voice must not wait behind a model. A download at full speed fills the buffer of
    /// the router or the modem, and every game packet then waits for that buffer to empty, often 100 to 500 ms.
    ///
    /// Delay-based, as the background downloads of operating systems do it: twice a second the fetcher times a TCP connect
    /// to the content server (<see cref="BundleFetcher"/>), whose answer comes back through the same buffers as the
    /// downloads. The quietest round trip of the last two minutes is the line's own; anything above it is a queue. Above
    /// <see cref="TargetMs"/> the downloads slow down, well below it they speed up again: they take what the line has to
    /// spare and no more. They never go slower than <see cref="Floor"/>, so models keep arriving.
    ///
    /// On Wi-Fi and mobile lines round trips differ by themselves, and now and then one is late or lost. So the target moves
    /// with those differences (up to <see cref="MaxTargetMs"/>), and one late probe is only a small step down. Two in a row
    /// that are far above the target are a real queue: then the speed goes down at once, up to <see cref="HardCut"/>.
    /// </summary>
    public sealed class LinePacer
    {
        /// <summary>The queue the downloads may cause on top of the line's own round trip.</summary>
        public double TargetMs = 20;
        /// <summary>The most it becomes on a line whose round trips vary (three and a half times the usual difference between two probes).</summary>
        public double MaxTargetMs = 40;
        /// <summary>One step down (a part of what got through), and the most of them at once with a large queue twice in a row.</summary>
        public double Cut = 0.1;
        public int HardCut = 4;
        /// <summary>How fast the speed grows with no queue at all, per probe: until the line first shows a queue, then after.</summary>
        public double StartGain = 0.25, Gain = 0.09;
        /// <summary>The slowest the downloads get (bytes a second): a quarter of the best speed seen on this line, but within
        /// these two. While somebody else fills the line a 20 MB model still comes in 80 seconds, and a slow line stays usable.</summary>
        public long MinRate = 64 * 1024, MinRateFast = 256 * 1024;
        /// <summary>The speed before the line is known.</summary>
        public long StartRate = 1024 * 1024;
        public long MaxRate = 1L << 30;
        /// <summary>How long the quietest round trip counts as the line's own.</summary>
        public long BaseWindowMs = 120_000;

        private readonly object _lock = new object();
        private readonly LinkedList<KeyValuePair<long, double>> _mins = new LinkedList<KeyValuePair<long, double>>();
        private long _rate;
        private bool _congested;
        private double _last = double.NaN, _differ, _lastQueue, _best;

        /// <summary>The downloads' speed limit now, in bytes a second.</summary>
        public long Rate { get { lock (_lock) return _rate > 0 ? _rate : StartRate; } }
        /// <summary>The line's own round trip (ms), once a probe came back.</summary>
        public double BaseMs { get; private set; } = double.NaN;
        /// <summary>The queue in front of the line at the last probe (ms).</summary>
        public double QueueMs { get; private set; }
        public int Samples { get; private set; }
        public long Floor { get { lock (_lock) return FloorNow; } }
        private long FloorNow => Math.Max(MinRate, (long)Math.Min(MinRateFast, _best / 4));
        /// <summary>The downloads are as slow as they get.</summary>
        public bool AtFloor { get { lock (_lock) return _rate > 0 && _rate <= FloorNow; } }

        /// <summary>
        /// One probe: its round trip in ms at <paramref name="nowMs"/>, and how fast the downloads went since the last probe
        /// (bytes a second): only a speed that is used grows, a slow server is no free line.
        /// </summary>
        public void Sample(double rttMs, long nowMs, double downloadRate)
        {
            if (double.IsNaN(rttMs) || double.IsInfinity(rttMs) || rttMs < 0) return;
            lock (_lock)
            {
                Samples++;
                if (_rate <= 0) _rate = StartRate;
                // The line's own round trip: the lowest of the last two minutes, kept per 10 seconds.
                var bucket = nowMs / 10000;
                if (_mins.Count == 0 || _mins.Last.Value.Key != bucket) _mins.AddLast(new KeyValuePair<long, double>(bucket, rttMs));
                else if (rttMs < _mins.Last.Value.Value) _mins.Last.Value = new KeyValuePair<long, double>(bucket, rttMs);
                while (_mins.Count > 1 && _mins.First.Value.Key < bucket - BaseWindowMs / 10000) _mins.RemoveFirst();
                var lowest = double.MaxValue;
                foreach (var m in _mins) lowest = Math.Min(lowest, m.Value);
                BaseMs = lowest;
                QueueMs = Math.Max(0, rttMs - lowest);
                if (!double.IsNaN(_last)) _differ += (Math.Min(100, Math.Abs(rttMs - _last)) - _differ) / 16;
                _last = rttMs;
                _best = Math.Max(_best, downloadRate);
                var target = Math.Min(MaxTargetMs, Math.Max(TargetMs, 3.5 * _differ));
                // 1 with no queue, 0 at the target, below 0 above it.
                var off = Math.Min(1, (target - QueueMs) / target);
                if (off < 0)
                {
                    // Too much: down from what got through (with a queue, that is the line's speed), the further above the more.
                    _congested = true;
                    var used = downloadRate > 0 && downloadRate < _rate ? downloadRate : _rate;
                    var twice = (Math.Min(QueueMs, _lastQueue) - target) / target;
                    _rate = (long)(used * (1 - Cut * Math.Min(HardCut, Math.Max(Math.Min(1, -off), twice))));
                }
                else if (downloadRate >= _rate * 0.7)
                    _rate = (long)(_rate * (1 + (_congested ? Gain : StartGain) * off));   // only a speed that is used grows
                _lastQueue = QueueMs;
                _rate = Math.Max(FloorNow, Math.Min(MaxRate, _rate));
            }
        }
    }
}
