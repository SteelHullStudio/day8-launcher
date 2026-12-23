using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Day8Core.Content;

namespace Day8.Launcher
{
    /// <summary>
    /// The download before a join, held back while others play on that server, the same way the game holds back its own
    /// downloads (Day8Core's LinePacer, shared unchanged in Shared/LinePacer.cs). A server at home often has a slow upload:
    /// a player who joins at full speed fills it, and everybody who is playing there feels it (trains, seats, voice).
    ///
    /// Twice a second, while files come, a TCP connect to the content server is timed. Its answer leaves the server through
    /// the same upload as the files, so a queue there shows as a longer round trip, and the downloads slow down until it is
    /// gone. With nobody else on the server nothing is timed or held back: full speed, as before. The player count is asked
    /// again every half minute during a long download, so the downloads follow players who come or go.
    /// </summary>
    public sealed class JoinPacing : IDisposable
    {
        /// <summary>Timing one connect, in ms (NaN: no answer). Tests put a line model here; null = a real TCP connect.</summary>
        public static Func<string, double> Probe;
        /// <summary>The players on the server now (null: not known, the last count stays). Tests replace it; null = asking the server (A2S).</summary>
        public static Func<Day8Server, CancellationToken, Task<int?>> PlayersNow;
        public static int ProbeEveryMs = 500, ProbeGapMs = 200, ProbeTimeoutMs = 2000, PlayersEveryMs = 30_000;

        /// <summary>The speed the downloads go back to (bytes a second) when somebody comes while they fill the line.</summary>
        public const long StepBack = 128 * 1024;

        private volatile LinePacer _pacer = new LinePacer();
        private int _begun;
        /// <summary>Goes up when somebody comes while the downloads fill the line. What is underway then (up to megabytes in the
        /// receive buffers) would keep the line full long after the reading slows down, so a download that sees another number
        /// lets its connection go and resumes on a new one.</summary>
        public int Begun => Volatile.Read(ref _begun);
        private readonly string _url;
        private readonly Day8Server _server;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly object _rateLock = new object();
        private readonly Task _loop;
        private volatile int _players;
        private volatile bool _unpaced;
        private long _bytes;
        private DateTime _rateStart = DateTime.UtcNow;
        private long _rateBytes, _rateMax;
        private IPEndPoint _probeEnd;
        private bool _probeAnswered;

        /// <summary>Probes made (for the log and the tests).</summary>
        public int Probes { get; private set; }
        public LinePacer Pacer => _pacer;
        /// <summary>Somebody else is playing there now: the downloads are held back.</summary>
        public bool Holding => _players > 0 && !_unpaced;
        /// <summary>The speed the downloads may have now (bytes a second); 0 = no limit.</summary>
        public long Rate => Holding ? _pacer.Rate : 0;

        public JoinPacing(Day8Server server, string baseUrl)
        {
            _server = server;
            _url = baseUrl;
            _players = Math.Max(0, server?.Players ?? 0);
            _loop = Task.Run(Loop);
        }

        /// <summary>How much to read at once: held back, about 10 ms of the speed, so the server's upload gets no burst.</summary>
        public int ReadSize(int buffer)
        {
            var max = Rate;
            return max <= 0 ? buffer : (int)Math.Max(4 * 1024, Math.Min(buffer, max / 100));
        }

        /// <summary>After n bytes came: waits as long as all downloads together are ahead of the speed (no wait when nobody else plays).</summary>
        public Task Pass(int n, CancellationToken ct)
        {
            Interlocked.Add(ref _bytes, n);
            var max = Rate;
            if (max <= 0 || n <= 0) return Task.CompletedTask;
            TimeSpan wait;
            lock (_rateLock)
            {
                var now = DateTime.UtcNow;
                // A new speed starts afresh, and so does a pause: no credit from before (it would come as a burst).
                if (max != _rateMax || now > _rateStart.AddSeconds((double)_rateBytes / max + 0.05)) { _rateStart = now; _rateBytes = 0; _rateMax = max; }
                _rateBytes += n;
                wait = _rateStart.AddSeconds((double)_rateBytes / max) - now;
            }
            if (wait <= TimeSpan.Zero) return Task.CompletedTask;
            return Task.Delay(wait.TotalMilliseconds > 2000 ? TimeSpan.FromMilliseconds(2000) : wait, ct);
        }

        private async Task Loop()
        {
            var ct = _stop.Token;
            long lastBytes = 0, lastMs = 0, nextPlayers = PlayersEveryMs;
            int failed = 0;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var started = _clock.ElapsedMilliseconds;
                    if (started >= nextPlayers)
                    {
                        nextPlayers = started + PlayersEveryMs;
                        try
                        {
                            var n = await (PlayersNow ?? AskServer)(_server, ct).ConfigureAwait(false);
                            if (n.HasValue)
                            {
                                // Nobody was there, so the downloads filled the line, and a round trip timed now waits in
                                // their own queue: that is not the line's own. First back to a slow speed, so the queue runs
                                // empty and the line shows what it really does; then up again from there.
                                if (_players == 0 && n.Value > 0 && Interlocked.Read(ref _bytes) > 0)
                                {
                                    _pacer = new LinePacer { StartRate = StepBack };
                                    failed = 0;
                                    _unpaced = false;
                                    _players = n.Value;
                                    Interlocked.Increment(ref _begun);
                                }
                                _players = Math.Max(0, n.Value);
                            }
                        }
                        catch (Exception) when (!ct.IsCancellationRequested) { }
                    }
                    if (_players > 0)
                    {
                        double rtt;
                        try { rtt = Probe != null ? Probe(_url) : await ConnectTime(ct).ConfigureAwait(false); }
                        catch (Exception) when (!ct.IsCancellationRequested) { rtt = double.NaN; }
                        Probes++;
                        var nowMs = _clock.ElapsedMilliseconds;
                        var bytes = Interlocked.Read(ref _bytes);
                        // As in the game: a connect that timed out is a full queue, but at the slowest speed ten in a row are a
                        // firewall that drops them, and the downloads go on unheld until one gets through again.
                        if (!double.IsNaN(rtt) && !(rtt >= ProbeTimeoutMs && _pacer.AtFloor))
                        {
                            failed = 0;
                            _unpaced = false;
                            _pacer.Sample(rtt, nowMs, nowMs > lastMs ? (bytes - lastBytes) * 1000.0 / (nowMs - lastMs) : 0);
                        }
                        else if (++failed >= 10) _unpaced = true;
                        lastBytes = bytes;
                        lastMs = nowMs;
                    }
                    else { lastBytes = Interlocked.Read(ref _bytes); lastMs = _clock.ElapsedMilliseconds; }
                    var rest = ProbeEveryMs - (int)(_clock.ElapsedMilliseconds - started);
                    await Task.Delay(Math.Max(ProbeGapMs, rest), ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        }

        private static async Task<int?> AskServer(Day8Server s, CancellationToken ct)
        {
            if (s == null || string.IsNullOrEmpty(s.Ip) || s.Port <= 0) return null;
            var r = await A2s.InfoAsync(s.Ip, s.Port, 1500).ConfigureAwait(false);
            return r?.players;
        }

        /// <summary>A TCP connect to the content server, timed in ms, closed with a reset (as the game's probe).</summary>
        private async Task<double> ConnectTime(CancellationToken ct)
        {
            if (_probeEnd == null)
            {
                var u = new Uri(_url);
                IPAddress address = null;
                foreach (var a in await Dns.GetHostAddressesAsync(u.Host, ct).ConfigureAwait(false))
                    if (address == null || (a.AddressFamily == AddressFamily.InterNetwork && address.AddressFamily != AddressFamily.InterNetwork)) address = a;
                if (address == null) return double.NaN;
                _probeEnd = new IPEndPoint(address, u.Port);
            }
            using var s = new Socket(_probeEnd.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            s.LingerState = new LingerOption(true, 0);
            var clock = Stopwatch.StartNew();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ProbeTimeoutMs);
            try { await s.ConnectAsync(_probeEnd, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return _probeAnswered ? ProbeTimeoutMs : double.NaN; }
            _probeAnswered = true;
            return clock.Elapsed.TotalMilliseconds;
        }

        /// <summary>Stops the probes (the loop ends on its own; nothing waits for it).</summary>
        public void Dispose() => _stop.Cancel();
    }
}
