using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Day8.Launcher
{
    public sealed class ContentFileInfo
    {
        [JsonPropertyName("path")] public string Path { get; set; }
        [JsonPropertyName("size")] public long Size { get; set; }
        [JsonPropertyName("sha256")] public string Sha256 { get; set; }
        /// <summary>
        /// An asset bundle on demand (Day8Core resource.lua on_demand, docs/ASSET_STREAMING.md in day8-core): not downloaded at the
        /// join; the player's game fetches it into the same cache the first time something needs it.
        /// </summary>
        [JsonPropertyName("demand")] public bool Demand { get; set; }
        /// <summary>
        /// Game content on demand (a block model the game loads itself; day8-core docs/ASSET_STREAMING.md, phase 2): only a game
        /// with that Day8Core fetches it later, so it is left out of the join only when the Day8Core about to start is the
        /// server's own version (<see cref="ContentSync.SyncAsync"/> gameStreams). Otherwise it comes at the join like any file.
        /// </summary>
        [JsonPropertyName("demandGame")] public bool DemandGame { get; set; }
        /// <summary>
        /// A smaller copy the server also has of this file, in this format (a world's height map: "dtm16"),
        /// at packed/&lt;sha256&gt;, with its size. A launcher that knows the format downloads that and unpacks it; the result
        /// is checked against <see cref="Sha256"/> like any download. Otherwise the file itself comes.
        /// </summary>
        [JsonPropertyName("packed")] public string Packed { get; set; }
        [JsonPropertyName("packedSize")] public long PackedSize { get; set; }
    }

    public sealed class ContentPackInfo
    {
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("kind")] public string Kind { get; set; }
        /// <summary>A content resource: game content Day8Core registers with the game (Day8Core 0.6+).</summary>
        [JsonPropertyName("content")] public bool Content { get; set; }
        /// <summary>UI pages from the resource's resource.lua (Day8Core 0.7.2+).</summary>
        [JsonPropertyName("loadscreen")] public string Loadscreen { get; set; }
        [JsonPropertyName("loadscreenDefault")] public string LoadscreenDefault { get; set; }
        [JsonPropertyName("pausemenu")] public string PauseMenu { get; set; }
        [JsonPropertyName("size")] public long Size { get; set; }
        [JsonPropertyName("files")] public List<ContentFileInfo> Files { get; set; } = new List<ContentFileInfo>();
    }

    /// <summary>A mod or file the server did not offer to players, and why (Day8Core: mods with code are never sent).</summary>
    public sealed class ContentSkippedInfo
    {
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("reason")] public string Reason { get; set; }
    }

    public sealed class ContentManifestInfo
    {
        [JsonPropertyName("format")] public int Format { get; set; }
        [JsonPropertyName("packs")] public List<ContentPackInfo> Packs { get; set; } = new List<ContentPackInfo>();
        [JsonPropertyName("skipped")] public List<ContentSkippedInfo> Skipped { get; set; } = new List<ContentSkippedInfo>();
        /// <summary>The server's world when the game ships it (Day8Core 0.7.210+): checked against the player's copy, fetched only when it differs.</summary>
        [JsonPropertyName("builtInWorld")] public BuiltInWorldInfo BuiltInWorld { get; set; }
    }

    /// <summary>A world every player has from the game (Navezgane, the game's pregenerated worlds), as the server has it.</summary>
    public sealed class BuiltInWorldInfo
    {
        [JsonPropertyName("name")] public string Name { get; set; }
        /// <summary>The files the game checks, by name in the world's folder, with size and SHA-256 (downloadable by hash).</summary>
        [JsonPropertyName("files")] public List<ContentFileInfo> Files { get; set; } = new List<ContentFileInfo>();
    }

    public sealed class SyncProgress
    {
        public long DoneBytes, TotalBytes, DownloadBytes;
        public int DoneFiles, TotalFiles;
        public string Current;
        /// <summary>The server's world, when this download includes it (Day8Core sends worlds the game does not ship as the pack Day8World).</summary>
        public string World;
        public double Fraction => TotalBytes == 0 ? 1 : Math.Min(1, (double)DoneBytes / TotalBytes);
    }

    public sealed class SyncResult
    {
        public List<string> ModDirs = new List<string>();        // linked into the Day8 profile's Mods
        public List<string> ResourceDirs = new List<string>();   // client files of Day8 resources (for Day8Core client mode)
        public long TotalBytes, DownloadedBytes;
        // The own world: files taken from this PC instead of downloaded (LocalFiles), and how.
        public long LocalBytes;
        public int LocalLinked, LocalCopied;
        public int Packs;
        /// <summary>The server's world that came with the files (the game finds it in Mods/Day8World/Worlds and does not download it), or null.</summary>
        public string World;
        /// <summary>
        /// The check of a world the game ships against the server's (Navezgane, …), in words for the player, or null when the
        /// server's world is not one of those: the same as the server's, or how many files differ (then the server's copy came).
        /// </summary>
        public string WorldCheck;
        /// <summary>True when the player's own copy of the server's built-in world matched it file for file.</summary>
        public bool WorldSame;
        /// <summary>Folder with the content resources and content-order.txt (null when the server has none).</summary>
        public string ContentDir;
        public List<string> ContentResources = new List<string>();
        /// <summary>The server's loading screen page (full path), "off", or null for the Day8 default.</summary>
        public string Loadscreen;
        /// <summary>The server's pause menu page (full path) or null.</summary>
        public string PauseMenu;
        /// <summary>The server's mods with code: never downloaded or linked (Day8 never runs DLL mods); the player is asked before the start.</summary>
        public List<CodeMod> CodeMods = new List<CodeMod>();
        /// <summary>SHA-256 of the manifest that was synced.</summary>
        public string ManifestHash;
        /// <summary>Bundles on demand: how many, their size (each file once), and how many of them the cache already has.</summary>
        public int DemandFiles, DemandCached;
        public long DemandBytes;
        /// <summary>The join's files by SHA-256 (never removed by the cache cleanup before this game starts).</summary>
        public HashSet<string> JoinShas = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>Where the game fetches bundles on demand from (the server's content URL) and into (the shared cache).</summary>
        public string ContentUrl, CacheDir;

        /// <summary>The game arguments that hand the content resources to Day8Core (and, for bundles on demand, the cache and the server's content URL).</summary>
        public List<string> GameArgs()
        {
            var a = new List<string>();
            if (ContentDir != null) a.Add("-day8content=" + GameStarter.GamePath(ContentDir));
            if (PauseMenu != null) a.Add("-day8pausemenu=" + GameStarter.GamePath(PauseMenu));
            if (ContentDir != null && CacheDir != null) a.Add("-day8cache=" + GameStarter.GamePath(CacheDir));
            if (ContentDir != null && !string.IsNullOrEmpty(ContentUrl)) a.Add("-day8contenturl=" + ContentUrl);
            return a;
        }
    }

    /// <summary>
    /// Downloads what a server needs (its content manifest) into a cache shared by all servers, then builds
    /// this server's pack folders out of links to that cache. Trust chain: the manifest must match the hash
    /// the server list (HTTPS) reports, and every file must match its SHA-256 in the manifest. A pack with code
    /// files (DLL, EXE, ...) is never downloaded or linked, even if a server lists it: it is reported in
    /// <see cref="SyncResult.CodeMods"/> so the player can continue without it or stop.
    ///
    /// Files a server marks on demand ("demand": true; day8-core docs/ASSET_STREAMING.md) are not downloaded or linked here:
    /// the game fetches them by SHA-256 into the same cache when it needs them. A broken download keeps its part file
    /// (&lt;sha256&gt;.part, opened by one writer at a time) and resumes with an HTTP range on the next try.
    /// </summary>
    public static class ContentSync
    {
        // gzip: a Day8Core server that has it sends the manifest and files that compress well (prefab meshes, XML)
        // gzipped; the handler unpacks them, so sizes, progress and SHA-256 checks are always of the real file.
        private static readonly HttpClient Http = new HttpClient(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.GZip }) { Timeout = TimeSpan.FromMinutes(30) };
        static ContentSync() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Day8Launcher/0.3");

        /// <summary>The launcher's data folder for downloads (tests point it elsewhere); null = Day8Profile.DataDir().</summary>
        public static string DataRoot;
        private static string Root => DataRoot ?? Day8Profile.DataDir();
        /// <summary>How long the waits between tries are (tests shorten them); 1 = 1, 2 and 3 seconds.</summary>
        public static double RetryWaits = 1;
        /// <summary>Seconds between two asks for a place at a server that sends as many files as it can (503), and how long one
        /// file keeps asking before that counts as a failed try.</summary>
        public static double BusyWaits = 1.5, BusyPatience = 600;
        public static string CacheDir() => Path.Combine(Root, "cache");
        public static string ServerDir(string serverId) => Path.Combine(Root, "servers", Safe(serverId));
        public static string CachePath(string sha) => Path.Combine(CacheDir(), sha.Substring(0, 2), sha);

        /// <summary>The server's files changed while we were reading them (it rebuilt its file list).</summary>
        public sealed class StaleContentException : Exception { public StaleContentException(string m) : base(m) { } }
        /// <summary>503: the server sends 16 files at a time and a launcher asks for 8, so the third player who joins at the same
        /// moment finds no place. That is not a failed try: one comes free.</summary>
        private sealed class NoPlaceException : IOException { public NoPlaceException(string m) : base(m) { } }

        /// <summary>Is this the server saying that it has no place now, or that it makes its list again (it restarted)? In its own
        /// words: a proxy in between that refuses with 503 is no reason to wait.</summary>
        private static async Task<bool> NoPlace(HttpResponseMessage resp, CancellationToken ct)
        {
            if ((int)resp.StatusCode != 503 || !(resp.Content.Headers.ContentLength is > 0 and < 200)) return false;
            var says = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return says.StartsWith("busy", StringComparison.Ordinal) || says.Contains("still being built");
        }

        /// <summary>Somebody came while this download filled the server's line: it goes on from here on a new connection, slowly.</summary>
        private sealed class SlowDownException : IOException { public SlowDownException() : base("somebody came on") { } }

        private static Task WaitForPlace(CancellationToken ct) =>
            Task.Delay(TimeSpan.FromSeconds(BusyWaits * (0.7 + 0.6 * Random.Shared.NextDouble())), ct);

        /// <summary>
        /// Syncs a server's files. When the server changes its files halfway (a mod update), this starts over
        /// with the new file list by itself instead of failing: up to three more rounds, waiting for the
        /// server list to report the new list.
        /// </summary>
        /// <param name="gameDir">The game's folder: a world the game ships is checked against its copy there (null: not checked; the game checks it itself).</param>
        /// <summary>The first Day8Core that fetches game content on demand itself (block models, far views of POIs).</summary>
        public const string FirstGameStreamingCore = "0.7.218";

        /// <summary>
        /// Whether the Day8Core about to start fetches game content on demand itself: only when it is the server's own version
        /// (the launcher falls back to another one when the server's is not in the release channel, or offline), and one that
        /// can (0.7.218 or newer): the server list may still name the version a server ran before its update, while its file
        /// list already marks game content.
        /// </summary>
        /// <summary>
        /// Files downloaded at the same time. Most of a server's files are small (Outpost Roleplay: 624 of its 669 join files
        /// are under 64 kB) and each costs a round trip plus the server's own time, about 66 ms from Germany even over a
        /// kept connection; with 4 at a time its 47 MB took 12.5 s on a line that does 30 MB/s. The game server answers
        /// every request on its thread pool, not on the game's main thread.
        /// </summary>
        public const int ParallelDownloads = 8;

        public static bool GameStreams(string serverVersion, string coreVersion) =>
            !string.IsNullOrEmpty(serverVersion) && !string.IsNullOrEmpty(coreVersion)
            && string.Equals(Day8Profile.Normalize(serverVersion), Day8Profile.Normalize(coreVersion), StringComparison.OrdinalIgnoreCase)
            && AtLeast(coreVersion, FirstGameStreamingCore);

        /// <summary>Whether a version ("0.7.218", "0.7.218.1", "v0.7.218") is at least min; one that is no version is not.</summary>
        internal static bool AtLeast(string version, string min)
        {
            int[] Parts(string v)
            {
                var parts = (v ?? "").Trim().TrimStart('v', 'V').Split('.');
                var r = new int[parts.Length];
                for (int i = 0; i < parts.Length; i++)
                {
                    var digits = new string(parts[i].TakeWhile(char.IsDigit).ToArray());
                    if (digits.Length == 0 || !int.TryParse(digits, out r[i])) return null;
                }
                return r;
            }
            var a = Parts(version);
            var b = Parts(min);
            if (a == null || b == null) return false;
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                int x = i < a.Length ? a[i] : 0, y = i < b.Length ? b[i] : 0;
                if (x != y) return x > y;
            }
            return true;
        }

        /// <param name="gameStreams">The Day8Core about to start is the server's own version, so it fetches game content on demand
        /// itself ("demandGame"); false: those files come at the join, which works with every Day8Core.</param>
        public static async Task<SyncResult> SyncAsync(Day8Server server, Action<SyncProgress> progress = null, CancellationToken ct = default, string gameDir = null, bool gameStreams = false)
        {
            for (int round = 1; ; round++)
            {
                try { return await SyncOnce(server, progress, ct, gameDir, gameStreams).ConfigureAwait(false); }
                catch (StaleContentException) when (round < 4 && !ct.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds((round == 1 ? 3 : 15) * RetryWaits), ct).ConfigureAwait(false);
                    try
                    {
                        var fresh = (await ServerList.FetchAsync(ct: ct).ConfigureAwait(false)).FirstOrDefault(s => s.Id == server.Id);
                        if (fresh != null)
                        {
                            server.ContentHash = fresh.ContentHash;
                            server.ContentUrl = fresh.ContentUrl ?? server.ContentUrl;
                            // The server moved to another Day8Core meanwhile: the one about to start is no longer its own.
                            if (gameStreams && !string.IsNullOrEmpty(fresh.Day8Version)
                                && !string.Equals(Day8Profile.Normalize(fresh.Day8Version), Day8Profile.Normalize(server.Day8Version), StringComparison.OrdinalIgnoreCase))
                                gameStreams = false;
                        }
                    }
                    catch { }
                }
            }
        }

        private static async Task<SyncResult> SyncOnce(Day8Server server, Action<SyncProgress> progress, CancellationToken ct, string gameDir = null, bool gameStreams = false)
        {
            var result = new SyncResult();
            // Files the game fetches later: models of the Day8 natives always, game content only with the server's own Day8Core.
            bool Later(ContentFileInfo f) => f.Demand || (f.DemandGame && gameStreams);
            if (string.IsNullOrEmpty(server.ContentUrl)) return result;
            var baseUrl = server.ContentUrl.EndsWith("/") ? server.ContentUrl : server.ContentUrl + "/";

            byte[] raw;
            try { raw = await Http.GetByteArrayAsync(baseUrl + "manifest.json", ct).ConfigureAwait(false); }
            catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable)
            {
                // it just started and still reads its files (or packs its world): SyncAsync waits and asks again
                throw new StaleContentException("the server is still getting its files ready; try again in a minute");
            }
            var hash = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
            if (!string.IsNullOrEmpty(server.ContentHash) && hash != server.ContentHash)
                throw new StaleContentException("the server's file list does not match what the Day8 server list reports (it just changed); refresh and try again");
            var manifest = JsonSerializer.Deserialize<ContentManifestInfo>(raw) ?? new ContentManifestInfo();

            // Mods with code never come to this PC: the whole pack stays out (its XML would only fail without its code).
            result.CodeMods = CodeModGuard.FromServer(manifest);
            result.ManifestHash = hash;
            manifest.Packs.RemoveAll(p => p.Files.Any(f => ModScanner.IsCodeFile(f.Path)));
            foreach (var p in manifest.Packs)
            {
                if (!SafeName(p.Name)) throw new Exception($"refused pack name '{p.Name}'");
                foreach (var f in p.Files)
                {
                    if (!SafeRelPath(f.Path)) throw new Exception($"refused file path '{p.Name}/{f.Path}'");
                    if (f.Sha256 == null || f.Sha256.Length != 64 || !f.Sha256.All(Uri.IsHexDigit)) throw new Exception($"bad hash for '{p.Name}/{f.Path}'");
                }
            }

            // 0. A world the game ships (Navezgane, …): the player's own copy is checked against the server's files. Only when it
            //    differs does the server's copy come, as the mod Day8World, which the game finds before its own copy. The game
            //    checks the world again itself, so nothing here can make it use a wrong one.
            if (manifest.BuiltInWorld?.Files?.Count > 0)
            {
                var bw = manifest.BuiltInWorld;
                if (!SafeWorldName(bw.Name) || bw.Files.Any(f => !SafeRelPath(f.Path) || f.Path.Contains('/') || f.Sha256 == null || f.Sha256.Length != 64 || !f.Sha256.All(Uri.IsHexDigit)))
                    throw new Exception($"refused world '{bw.Name}'");
                if (manifest.Packs.Any(p => p.Name == WorldPackName)) { }   // a server that sends its world anyway: that one is used
                else if (string.IsNullOrEmpty(gameDir)) result.WorldCheck = $"{bw.Name}: not checked here (the game folder is not known); the game checks it itself";
                else
                {
                    var local = Path.Combine(gameDir, "Data", "Worlds", bw.Name);
                    var differ = await Task.Run(() => bw.Files.Where(f => !LocalMatches(Path.Combine(local, f.Path), f.Size, f.Sha256)).Select(f => f.Path).ToList(), ct).ConfigureAwait(false);
                    if (differ.Count == 0) { result.WorldCheck = $"{bw.Name}: the same as the server's"; result.WorldSame = true; }
                    else
                    {
                        result.WorldCheck = $"{bw.Name}: {differ.Count} of {bw.Files.Count} file(s) differ from the server's ({string.Join(", ", differ.Take(3))}{(differ.Count > 3 ? ", …" : "")}); the server's copy comes with its files";
                        manifest.Packs.Add(BuiltInWorldPack(bw));
                    }
                }
            }

            // 1. Download what is not in the cache yet (each unique file once). Files on demand wait for the game; a file
            //    one pack needs at the join comes now, even when another pack has it on demand.
            var unique = manifest.Packs.SelectMany(p => p.Files).Where(f => !Later(f)).GroupBy(f => f.Sha256.ToLowerInvariant()).Select(g => g.First()).ToList();
            foreach (var f in unique) result.JoinShas.Add(f.Sha256.ToLowerInvariant());
            foreach (var f in manifest.Packs.SelectMany(p => p.Files).Where(f => Later(f)).GroupBy(f => f.Sha256.ToLowerInvariant()).Select(g => g.First()))
            {
                if (result.JoinShas.Contains(f.Sha256.ToLowerInvariant())) continue;
                result.DemandFiles++;
                result.DemandBytes += f.Size;
                var c = CachePath(f.Sha256.ToLowerInvariant());
                if (File.Exists(c) && new FileInfo(c).Length == f.Size) result.DemandCached++;
            }
            // A cache file linked to an own world's file that was changed since goes first (LocalFiles): it is fetched anew.
            var dropped = LocalFiles.DropChanged(manifest.Packs.SelectMany(p => p.Files).Select(f => f.Sha256), CachePath);
            if (dropped > 0) LauncherLog.Write($"cache: {dropped} file(s) linked to an own world changed there since; they are fetched again");
            var prog = new SyncProgress { TotalBytes = unique.Sum(f => f.Size), TotalFiles = unique.Count };
            var missing = new ConcurrentQueue<ContentFileInfo>();
            foreach (var f in unique)
            {
                var c = CachePath(f.Sha256.ToLowerInvariant());
                if (File.Exists(c) && new FileInfo(c).Length == f.Size) { prog.DoneBytes += f.Size; prog.DoneFiles++; }
                else missing.Enqueue(f);
            }
            // The own world (same PC): what its server lists is taken from where it is, a link or a copy, each by its SHA-256.
            if (!missing.IsEmpty && !string.IsNullOrEmpty(server.LocalRoot))
            {
                var map = LocalFiles.Read(server.LocalRoot);
                if (map.Count > 0)
                {
                    var sw = Stopwatch.StartNew();
                    var rest = new ConcurrentQueue<ContentFileInfo>();
                    Parallel.ForEach(missing.ToList(), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, f =>
                    {
                        var sha = f.Sha256.ToLowerInvariant();
                        var how = map.TryGetValue(sha, out var src) ? LocalFiles.Take(src, f.Size, sha, CachePath(sha), LocalFiles.Linkable(server.LocalRoot, src, f.Size)) : LocalFiles.Taken.No;
                        if (how == LocalFiles.Taken.No) { rest.Enqueue(f); return; }
                        lock (result)
                        {
                            if (how == LocalFiles.Taken.Linked) result.LocalLinked++; else result.LocalCopied++;
                            result.LocalBytes += f.Size;
                            prog.DoneBytes += f.Size; prog.DoneFiles++;
                        }
                    });
                    missing = rest;
                    LauncherLog.Write($"own world: {result.LocalLinked + result.LocalCopied} file(s), {FormatSize(result.LocalBytes)} taken from this PC " +
                                      $"({result.LocalLinked} linked, {result.LocalCopied} copied, each checked by its SHA-256) in {sw.ElapsedMilliseconds} ms; {rest.Count} to download");
                }
            }
            prog.DownloadBytes = missing.Sum(f => f.Size);
            // The server's world (Day8Core 0.7.209+): a mod pack with Worlds/<name>/, which the game finds instead of downloading it.
            var worldPack = manifest.Packs.FirstOrDefault(p => p.Name == WorldPackName && p.Kind != "resource");
            result.World = WorldName(worldPack);
            var missingShas = new HashSet<string>(missing.Select(f => f.Sha256.ToLowerInvariant()), StringComparer.Ordinal);
            if (result.World != null && worldPack.Files.Any(f => missingShas.Contains(f.Sha256.ToLowerInvariant()))) prog.World = result.World;
            progress?.Invoke(prog);
            var gate = new object();
            // While others play on this server its upload is shared with them: the downloads stay below its speed (JoinPacing).
            // Nobody else on it: nothing is timed or held back.
            var pace = missing.IsEmpty ? null : new JoinPacing(server, baseUrl);
            try
            {
                var workers = Enumerable.Range(0, ParallelDownloads).Select(_ => Task.Run(async () =>
                {
                    while (missing.TryDequeue(out var f))
                    {
                        ct.ThrowIfCancellationRequested();
                        lock (gate) prog.Current = f.Path;
                        await Download(baseUrl, f, n => { lock (gate) { prog.DoneBytes += n; } progress?.Invoke(prog); }, ct, pace).ConfigureAwait(false);
                        lock (gate) prog.DoneFiles++;
                        progress?.Invoke(prog);
                    }
                }, ct)).ToArray();
                await Task.WhenAll(workers).ConfigureAwait(false);
            }
            finally { pace?.Dispose(); }
            if (pace != null && pace.Probes > 0)
                LauncherLog.Write($"download: held below the server's upload while others played ({pace.Probes} probes, line {pace.Pacer.BaseMs:0} ms, last limit {FormatSize(pace.Pacer.Rate)}/s)");

            // 2. Build this server's pack folders from links to the cache.
            var serverDir = ServerDir(server.Id ?? server.Address);
            var packsDir = Path.Combine(serverDir, "packs");
            Directory.CreateDirectory(serverDir); // also for a server without any files (bare)
            if (Directory.Exists(packsDir)) Directory.Delete(packsDir, true); // only links and folders made by us
            foreach (var p in manifest.Packs)
            {
                var dir = Path.Combine(packsDir, p.Kind == "resource" ? "resources" : "mods", p.Name);
                foreach (var f in p.Files)
                {
                    var at = Path.Combine(dir, f.Path.Replace('/', Path.DirectorySeparatorChar));
                    // The folders of a file that comes later too: a resource whose game files all stream (only bundles that other
                    // resources name with @modfolder(name):) is still found by its folders, so the game registers it.
                    Directory.CreateDirectory(Path.GetDirectoryName(at));
                    if (Later(f) && !result.JoinShas.Contains(f.Sha256.ToLowerInvariant())) continue;
                    var cached = CachePath(f.Sha256.ToLowerInvariant());
                    // Windows: a hard link (no extra rights, same drive as the cache) instead of a copy, so a world or a POI pack is
                    // not copied again at every join; a copy when that fails. Elsewhere a symbolic link.
                    if (GameInstall.IsWindows) { if (!HardLink(at, cached)) File.Copy(cached, at, true); }
                    else File.CreateSymbolicLink(at, cached);
                }
                if (p.Kind == "resource") result.ResourceDirs.Add(dir); else result.ModDirs.Add(dir);
            }
            // Content resources (a game/ folder, docs/CONTENT_RESOURCES.md in day8-core): Day8Core registers them with
            // the game in this order, from -day8content=<packs/resources>.
            var content = manifest.Packs.Where(p => p.Kind == "resource" && (p.Content || p.Files.Any(f => f.Path.StartsWith("game/", StringComparison.Ordinal)))).Select(p => p.Name).ToList();
            var resDir = Path.Combine(packsDir, "resources");
            var orderFile = Path.Combine(resDir, "content-order.txt");
            if (content.Count > 0)
            {
                Directory.CreateDirectory(resDir);
                File.WriteAllLines(orderFile, content);
                result.ContentResources = content;
            }
            else if (File.Exists(orderFile)) File.Delete(orderFile);   // the server no longer has content resources
            // The same folder is the NUI root (ui_page, loading screen and pause menu pages): passed whenever the server
            // has resources, also without content resources.
            if (manifest.Packs.Any(p => p.Kind == "resource"))
            {
                Directory.CreateDirectory(resDir);
                result.ContentDir = resDir;
            }
            // UI pages: the first resource that declares a loading screen (or switches the default off) wins.
            foreach (var p in manifest.Packs.Where(p => p.Kind == "resource"))
            {
                var dir = Path.Combine(packsDir, "resources", p.Name);
                if (result.Loadscreen == null && !string.IsNullOrEmpty(p.Loadscreen) && File.Exists(Path.Combine(dir, p.Loadscreen)))
                    result.Loadscreen = Path.Combine(dir, p.Loadscreen.Replace('/', Path.DirectorySeparatorChar));
                else if (result.Loadscreen == null && p.LoadscreenDefault == "off")
                    result.Loadscreen = "off";
                if (result.PauseMenu == null && !string.IsNullOrEmpty(p.PauseMenu) && File.Exists(Path.Combine(dir, p.PauseMenu)))
                    result.PauseMenu = Path.Combine(dir, p.PauseMenu.Replace('/', Path.DirectorySeparatorChar));
            }
            File.WriteAllBytes(Path.Combine(serverDir, "manifest.json"), raw);
            // The join's files are in use: the cache cleanup removes the least recently used files first.
            // Not on a link to an own world's file: that time is the server's file's own.
            foreach (var sha in result.JoinShas) if (!LocalFiles.IsLinked(sha)) MarkUsed(CachePath(sha));
            result.CacheDir = CacheDir();
            result.ContentUrl = baseUrl;
            result.TotalBytes = prog.TotalBytes;
            result.DownloadedBytes = prog.DownloadBytes;
            result.Packs = manifest.Packs.Count;
            return result;
        }

        /// <summary>Marks a cached file as used now (its last access time, set on purpose: also on disks without access times).</summary>
        public static void MarkUsed(string path)
        {
            try { if (File.Exists(path)) File.SetLastAccessTimeUtc(path, DateTime.UtcNow); } catch { }
        }

        /// <summary>The part file of a download, opened by this process alone (null: another program is writing it).</summary>
        private static FileStream OpenPart(string part)
        {
            try { return new FileStream(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { return null; }
        }

        private static async Task Download(string baseUrl, ContentFileInfo f, Action<long> onBytes, CancellationToken ct, JoinPacing pace = null)
        {
            var sha = f.Sha256.ToLowerInvariant();
            var target = CachePath(sha);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            // One part file per file, kept when a download breaks off: the next try (or the next join) resumes it.
            var part = target + ".part";
            // A packed copy (a world's height map) when this launcher knows its format and it leaves fewer bytes to come
            // than resuming the file itself; when the server has none after all, or it does not unpack to this very file,
            // the file itself comes.
            if (HeightMapUnpacker.Knows(f.Packed) && f.PackedSize > 0 && f.PackedSize < f.Size)
            {
                if (f.PackedSize - LengthOf(PackedPart(target, f)) < f.Size - LengthOf(part))
                {
                    if (await DownloadPacked(baseUrl, f, onBytes, ct, pace).ConfigureAwait(false)) return;
                }
                else TryDelete(PackedPart(target, f));   // the file's own part file is further along
            }
            Stopwatch noPlace = null;
            for (int attempt = 1; ; attempt++)
            {
                long counted = 0;
                try
                {
                    bool good;
                    var begun = pace?.Begun ?? 0;
                    using (var dst = OpenPart(part) ?? throw new IOException($"{f.Path}: another program is downloading this file"))
                    using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                    {
                        var buf = new byte[256 * 1024];
                        // What the part already holds counts (hash and progress); a part longer than the file is stale.
                        if (dst.Length > f.Size) dst.SetLength(0);
                        long have = 0;
                        dst.Position = 0;
                        int n;
                        while (have < dst.Length && (n = await dst.ReadAsync(buf, 0, (int)Math.Min(buf.Length, dst.Length - have), ct).ConfigureAwait(false)) > 0)
                        {
                            hasher.AppendData(buf, 0, n);
                            have += n;
                        }
                        counted += have; onBytes(have);
                        if (have < f.Size)
                        {
                            using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + "files/" + sha);
                            if (have > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
                            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                            var code = (int)resp.StatusCode;
                            if (code == 404 || code == 409 || code == 410)
                                throw new StaleContentException($"{f.Path} is no longer on the server (its files changed); try again");
                            if (code == 416) { dst.SetLength(0); throw new IOException($"{f.Path}: the server refused to resume; starting over"); }
                            if (await NoPlace(resp, ct).ConfigureAwait(false)) throw new NoPlaceException($"{f.Path}: the server is busy sending files to other players");
                            resp.EnsureSuccessStatusCode();
                            noPlace = null;
                            if (have > 0 && !(code == 206 && resp.Content.Headers.ContentRange?.From == have))
                            {
                                // A server without ranges (an older Day8Core) sent the whole file: start over.
                                if (code != 200) throw new IOException($"{f.Path}: the server answered {code} to a resume");
                                onBytes(-have); counted -= have;
                                have = 0;
                                dst.SetLength(0);
                                hasher.GetHashAndReset();
                            }
                            dst.Position = have;
                            using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                            while ((n = await src.ReadAsync(buf, 0, pace?.ReadSize(buf.Length) ?? buf.Length, ct).ConfigureAwait(false)) > 0)
                            {
                                if (have + n > f.Size) throw new IOException($"{f.Path}: the server sent more than its file list says");
                                await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                                hasher.AppendData(buf, 0, n);
                                have += n;
                                counted += n; onBytes(n);
                                if (pace != null) await pace.Pass(n, ct).ConfigureAwait(false);
                                if (pace != null && pace.Begun != begun && have < f.Size) throw new SlowDownException();
                            }
                        }
                        if (dst.Length < f.Size) throw new IOException($"{f.Path}: the download broke off at {dst.Length} of {f.Size} bytes");
                        good = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant() == sha;
                        if (!good) dst.SetLength(0);   // damaged: the next try starts over
                    }
                    if (!good) throw new IOException($"{f.Path}: download damaged (hash mismatch)");
                    try { File.Move(part, target, true); }
                    catch (IOException) when (File.Exists(target) && new FileInfo(target).Length == f.Size) { try { File.Delete(part); } catch { } }
                    if (!string.IsNullOrEmpty(f.Packed) && HeightMapUnpacker.Knows(f.Packed)) TryDelete(PackedPart(target, f));
                    return;
                }
                catch (SlowDownException) when (!ct.IsCancellationRequested) { onBytes(-counted); attempt--; }
                catch (NoPlaceException) when (!ct.IsCancellationRequested && (noPlace ??= Stopwatch.StartNew()).Elapsed.TotalSeconds < BusyPatience)
                {
                    onBytes(-counted);
                    attempt--;
                    await WaitForPlace(ct).ConfigureAwait(false);
                }
                catch (Exception e) when (attempt < 3 && !ct.IsCancellationRequested && e is not StaleContentException)
                {
                    // The part file stays: the next try resumes where this one stopped.
                    onBytes(-counted);
                    await Task.Delay(TimeSpan.FromSeconds(attempt * RetryWaits), ct).ConfigureAwait(false);
                }
            }
        }

        private static string PackedPart(string target, ContentFileInfo f) => target + "." + f.Packed + ".part";
        private static long LengthOf(string path) { try { return File.Exists(path) ? new FileInfo(path).Length : 0; } catch { return 0; } }
        private static void TryDelete(string path) { try { File.Delete(path); } catch { } }

        /// <summary>
        /// The packed copy of a file (<see cref="ContentFileInfo.Packed"/>): downloaded into its own part file (resumed like
        /// any download), unpacked into the file's part file and kept only when that has the file's SHA-256. Progress counts in
        /// the file's own bytes, as with any download. False: the server has no packed copy after all, or it did not unpack to
        /// this file; the caller downloads the file itself then.
        /// </summary>
        private static async Task<bool> DownloadPacked(string baseUrl, ContentFileInfo f, Action<long> onBytes, CancellationToken ct, JoinPacing pace = null)
        {
            var sha = f.Sha256.ToLowerInvariant();
            var target = CachePath(sha);
            var packedPart = PackedPart(target, f);
            long reported = 0;
            void Report(long have)
            {
                var now = have >= f.PackedSize ? f.Size : have * f.Size / f.PackedSize;
                onBytes(now - reported);
                reported = now;
            }
            Stopwatch noPlace = null;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    var begun = pace?.Begun ?? 0;
                    using var dst = OpenPart(packedPart) ?? throw new IOException($"{f.Path}: another program is downloading this file");
                    if (dst.Length > f.PackedSize) dst.SetLength(0);
                    long have = dst.Length;
                    Report(have);
                    if (have < f.PackedSize)
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + "packed/" + sha);
                        if (have > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
                        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                        var code = (int)resp.StatusCode;
                        if (code == 404)
                        {
                            // no packed copy on the server (any more): the file itself comes
                            dst.SetLength(0);
                            Report(0);
                            dst.Dispose();
                            TryDelete(packedPart);
                            return false;
                        }
                        if (code == 409 || code == 410) throw new StaleContentException($"{f.Path} is no longer on the server (its files changed); try again");
                        if (code == 416) { dst.SetLength(0); throw new IOException($"{f.Path}: the server refused to resume; starting over"); }
                        if (await NoPlace(resp, ct).ConfigureAwait(false)) throw new NoPlaceException($"{f.Path}: the server is busy sending files to other players");
                        resp.EnsureSuccessStatusCode();
                        noPlace = null;
                        if (have > 0 && !(code == 206 && resp.Content.Headers.ContentRange?.From == have))
                        {
                            if (code != 200) throw new IOException($"{f.Path}: the server answered {code} to a resume");
                            have = 0;
                            dst.SetLength(0);
                            Report(0);
                        }
                        dst.Position = have;
                        using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        var buf = new byte[256 * 1024];
                        int n;
                        while ((n = await src.ReadAsync(buf, 0, pace?.ReadSize(buf.Length) ?? buf.Length, ct).ConfigureAwait(false)) > 0)
                        {
                            if (have + n > f.PackedSize) throw new IOException($"{f.Path}: the server sent more than its file list says");
                            await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                            have += n;
                            Report(have);
                            if (pace != null) await pace.Pass(n, ct).ConfigureAwait(false);
                            if (pace != null && pace.Begun != begun && have < f.PackedSize) throw new SlowDownException();
                        }
                    }
                    if (dst.Length < f.PackedSize) throw new IOException($"{f.Path}: the download broke off at {dst.Length} of {f.PackedSize} bytes");
                    break;
                }
                catch (SlowDownException) when (!ct.IsCancellationRequested) { Report(0); attempt--; }
                catch (NoPlaceException) when (!ct.IsCancellationRequested && (noPlace ??= Stopwatch.StartNew()).Elapsed.TotalSeconds < BusyPatience)
                {
                    Report(0);
                    attempt--;
                    await WaitForPlace(ct).ConfigureAwait(false);
                }
                catch (Exception e) when (attempt < 3 && !ct.IsCancellationRequested && e is not StaleContentException)
                {
                    // The part file stays: the next try resumes where this one stopped.
                    Report(0);
                    await Task.Delay(TimeSpan.FromSeconds(attempt * RetryWaits), ct).ConfigureAwait(false);
                }
                catch (Exception e) when (!ct.IsCancellationRequested && e is not StaleContentException)
                {
                    // A copy cut off on the server's disk, a proxy that refuses it: the file itself may well come. The part
                    // file stays for a next join (a lost connection), and goes when the file itself is in.
                    LauncherLog.Write($"download: the packed copy of {f.Path} did not come ({e.Message}); downloading the file itself");
                    Report(0);
                    return false;
                }
            }

            // Unpack into the file's own part file; only the exact file is kept.
            var part = target + ".part";
            bool good;
            try
            {
                using (var packed = new FileStream(packedPart, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var dst = OpenPart(part) ?? throw new IOException($"{f.Path}: another program is downloading this file"))
                {
                    dst.SetLength(0);
                    await Task.Run(() => HeightMapUnpacker.Unpack(packed, dst, ct), ct).ConfigureAwait(false);
                    dst.Position = 0;
                    good = dst.Length == f.Size && Convert.ToHexString(await SHA256.HashDataAsync(dst, ct).ConfigureAwait(false)).ToLowerInvariant() == sha;
                    if (!good) dst.SetLength(0);
                }
            }
            catch (InvalidDataException) { good = false; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // another program is in the way (a virus scanner reads the new file): the plain download tries again and
                // goes on from what is there, checked as always
                LauncherLog.Write($"download: unpacking {f.Path} was interrupted ({e.Message}); downloading the file itself");
                Report(0);
                return false;
            }
            TryDelete(packedPart);
            if (!good)
            {
                LauncherLog.Write($"download: the packed copy of {f.Path} did not unpack to the server's file; downloading the file itself");
                TryDelete(part);   // half of a wrong file is nothing to resume from
                Report(0);
                return false;
            }
            try { File.Move(part, target, true); }
            catch (IOException) when (File.Exists(target) && new FileInfo(target).Length == f.Size) { TryDelete(part); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // still being read by a virus scanner: the plain download finds it complete, checks it and moves it, with its own tries
                Report(0);
                return false;
            }
            return true;
        }

        /// <summary>The pack a server's world comes in (Day8Core's ContentManifest.WorldPackName).</summary>
        public const string WorldPackName = "Day8World";

        /// <summary>A world name that is safe as one folder name on every system (Day8Core's ContentManifest.SafeWorldName).</summary>
        public static bool SafeWorldName(string name) =>
            !string.IsNullOrWhiteSpace(name) && name.Length <= 100 && name.Trim() == name && name != "." && name != ".."
            && name.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) < 0 && name.All(c => c >= ' ');

        /// <summary>
        /// The server's copy of a built-in world as the pack Day8World: a ModInfo.xml (made here, kept in the cache by its hash
        /// like any file) and Worlds/&lt;name&gt;/&lt;file&gt;, downloaded by hash.
        /// </summary>
        private static ContentPackInfo BuiltInWorldPack(BuiltInWorldInfo bw)
        {
            var w = System.Security.SecurityElement.Escape(bw.Name);
            var xml = System.Text.Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" ?>\n<xml>\n" +
                $"  <Name value=\"{WorldPackName}\" />\n  <DisplayName value=\"Day8: the server's world ({w})\" />\n  <Version value=\"1.0.0\" />\n" +
                $"  <Description value=\"The server's copy of {w}: yours differs from it. The Day8 Launcher downloaded it with the server's files.\" />\n" +
                "  <Author value=\"Day8\" />\n  <Website value=\"https://day8.steelhullstudio.nl\" />\n</xml>\n");
            var sha = Convert.ToHexString(SHA256.HashData(xml)).ToLowerInvariant();
            var at = CachePath(sha);
            if (!File.Exists(at) || new FileInfo(at).Length != xml.Length)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(at));
                File.WriteAllBytes(at, xml);
            }
            var pack = new ContentPackInfo { Name = WorldPackName, Kind = "mod" };
            pack.Files.Add(new ContentFileInfo { Path = "ModInfo.xml", Size = xml.Length, Sha256 = sha });
            foreach (var f in bw.Files) pack.Files.Add(new ContentFileInfo { Path = "Worlds/" + bw.Name + "/" + f.Path, Size = f.Size, Sha256 = f.Sha256.ToLowerInvariant() });
            return pack;
        }

        private static readonly object LocalHashLock = new object();
        private static Dictionary<string, (long size, long ticks, string sha)> _localHashes;
        private static string LocalHashFile() => Path.Combine(Root, "local-hashes.txt");

        /// <summary>The player's own file has this size and SHA-256 (hashed once; kept with its size and time, like the game's own check).</summary>
        internal static bool LocalMatches(string path, long size, string sha)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length != size) return false;
                return string.Equals(LocalSha(fi), sha, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static string LocalSha(FileInfo fi)
        {
            var ticks = fi.LastWriteTimeUtc.Ticks;
            lock (LocalHashLock)
            {
                if (_localHashes == null)
                {
                    _localHashes = new Dictionary<string, (long, long, string)>(StringComparer.Ordinal);
                    try
                    {
                        if (File.Exists(LocalHashFile()))
                            foreach (var line in File.ReadAllLines(LocalHashFile()))
                            {
                                var p = line.Split('\t');
                                if (p.Length == 4 && long.TryParse(p[1], out var sz) && long.TryParse(p[2], out var tk)) _localHashes[p[3]] = (sz, tk, p[0]);
                            }
                    }
                    catch { }
                }
                if (_localHashes.TryGetValue(fi.FullName, out var e) && e.size == fi.Length && e.ticks == ticks) return e.sha;
            }
            string sha;
            using (var s = fi.OpenRead()) sha = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
            lock (LocalHashLock)
            {
                _localHashes[fi.FullName] = (fi.Length, ticks, sha);
                try
                {
                    Directory.CreateDirectory(Root);
                    File.WriteAllLines(LocalHashFile(), _localHashes.Select(kv => $"{kv.Value.sha}\t{kv.Value.size}\t{kv.Value.ticks}\t{kv.Key}"));
                }
                catch { }
            }
            return sha;
        }

        /// <summary>The world's name in a world pack (its files are Worlds/&lt;name&gt;/…), or null.</summary>
        public static string WorldName(ContentPackInfo pack)
        {
            var f = pack?.Files.Select(x => x.Path).FirstOrDefault(p => p.StartsWith("Worlds/", StringComparison.Ordinal) && p.IndexOf('/', 7) > 7);
            return f == null ? null : f.Substring(7, f.IndexOf('/', 7) - 7);
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        private static bool HardLink(string at, string existing)
        {
            try { if (File.Exists(at)) File.Delete(at); return CreateHardLink(at, existing, IntPtr.Zero); }
            catch { return false; }
        }

        private static bool SafeName(string n) => !string.IsNullOrEmpty(n) && n.Length <= 100 && n.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.') && n != "." && n != "..";

        private static bool SafeRelPath(string p) =>
            !string.IsNullOrEmpty(p) && !p.StartsWith("/") && !p.Contains('\\') && !p.Contains(':') &&
            p.Split('/').All(s => s.Length > 0 && s != "." && s != "..");

        private static string Safe(string s) => new string((s ?? "server").Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray());

        public static string FormatSize(long bytes) =>
            bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0} MB" : $"{bytes / 1024.0:0} KB";
    }
}
