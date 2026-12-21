using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
    }

    public sealed class SyncProgress
    {
        public long DoneBytes, TotalBytes, DownloadBytes;
        public int DoneFiles, TotalFiles;
        public string Current;
        public double Fraction => TotalBytes == 0 ? 1 : Math.Min(1, (double)DoneBytes / TotalBytes);
    }

    public sealed class SyncResult
    {
        public List<string> ModDirs = new List<string>();        // linked into the Day8 profile's Mods
        public List<string> ResourceDirs = new List<string>();   // client files of Day8 resources (for Day8Core client mode)
        public long TotalBytes, DownloadedBytes;
        public int Packs;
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

        /// <summary>The game argument that hands the content resources to Day8Core.</summary>
        public List<string> GameArgs()
        {
            var a = new List<string>();
            if (ContentDir != null) a.Add("-day8content=" + GameStarter.GamePath(ContentDir));
            if (PauseMenu != null) a.Add("-day8pausemenu=" + GameStarter.GamePath(PauseMenu));
            return a;
        }
    }

    /// <summary>
    /// Downloads what a server needs (its content manifest) into a cache shared by all servers, then builds
    /// this server's pack folders out of links to that cache. Trust chain: the manifest must match the hash
    /// the server list (HTTPS) reports, and every file must match its SHA-256 in the manifest. A pack with code
    /// files (DLL, EXE, ...) is never downloaded or linked, even if a server lists it: it is reported in
    /// <see cref="SyncResult.CodeMods"/> so the player can continue without it or stop.
    /// </summary>
    public static class ContentSync
    {
        // gzip: a Day8Core server that has it sends the manifest and files that compress well (prefab meshes, XML)
        // gzipped; the handler unpacks them, so sizes, progress and SHA-256 checks are always of the real file.
        private static readonly HttpClient Http = new HttpClient(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.GZip }) { Timeout = TimeSpan.FromMinutes(30) };
        static ContentSync() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Day8Launcher/0.3");

        public static string CacheDir() => Path.Combine(Day8Profile.DataDir(), "cache");
        public static string ServerDir(string serverId) => Path.Combine(Day8Profile.DataDir(), "servers", Safe(serverId));
        public static string CachePath(string sha) => Path.Combine(CacheDir(), sha.Substring(0, 2), sha);

        /// <summary>The server's files changed while we were reading them (it rebuilt its file list).</summary>
        public sealed class StaleContentException : Exception { public StaleContentException(string m) : base(m) { } }

        /// <summary>
        /// Syncs a server's files. When the server changes its files halfway (a mod update), this starts over
        /// with the new file list by itself instead of failing: up to three more rounds, waiting for the
        /// server list to report the new list.
        /// </summary>
        public static async Task<SyncResult> SyncAsync(Day8Server server, Action<SyncProgress> progress = null, CancellationToken ct = default)
        {
            for (int round = 1; ; round++)
            {
                try { return await SyncOnce(server, progress, ct).ConfigureAwait(false); }
                catch (StaleContentException) when (round < 4 && !ct.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(round == 1 ? 3 : 15), ct).ConfigureAwait(false);
                    try
                    {
                        var fresh = (await ServerList.FetchAsync(ct: ct).ConfigureAwait(false)).FirstOrDefault(s => s.Id == server.Id);
                        if (fresh != null) { server.ContentHash = fresh.ContentHash; server.ContentUrl = fresh.ContentUrl ?? server.ContentUrl; }
                    }
                    catch { }
                }
            }
        }

        private static async Task<SyncResult> SyncOnce(Day8Server server, Action<SyncProgress> progress, CancellationToken ct)
        {
            var result = new SyncResult();
            if (string.IsNullOrEmpty(server.ContentUrl)) return result;
            var baseUrl = server.ContentUrl.EndsWith("/") ? server.ContentUrl : server.ContentUrl + "/";

            var raw = await Http.GetByteArrayAsync(baseUrl + "manifest.json", ct).ConfigureAwait(false);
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

            // 1. Download what is not in the cache yet (each unique file once).
            var unique = manifest.Packs.SelectMany(p => p.Files).GroupBy(f => f.Sha256.ToLowerInvariant()).Select(g => g.First()).ToList();
            var prog = new SyncProgress { TotalBytes = unique.Sum(f => f.Size), TotalFiles = unique.Count };
            var missing = new ConcurrentQueue<ContentFileInfo>();
            foreach (var f in unique)
            {
                var c = CachePath(f.Sha256.ToLowerInvariant());
                if (File.Exists(c) && new FileInfo(c).Length == f.Size) { prog.DoneBytes += f.Size; prog.DoneFiles++; }
                else missing.Enqueue(f);
            }
            prog.DownloadBytes = missing.Sum(f => f.Size);
            progress?.Invoke(prog);
            var gate = new object();
            var workers = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
            {
                while (missing.TryDequeue(out var f))
                {
                    ct.ThrowIfCancellationRequested();
                    lock (gate) prog.Current = f.Path;
                    await Download(baseUrl, f, n => { lock (gate) { prog.DoneBytes += n; } progress?.Invoke(prog); }, ct).ConfigureAwait(false);
                    lock (gate) prog.DoneFiles++;
                    progress?.Invoke(prog);
                }
            }, ct)).ToArray();
            await Task.WhenAll(workers).ConfigureAwait(false);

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
                    Directory.CreateDirectory(Path.GetDirectoryName(at));
                    var cached = CachePath(f.Sha256.ToLowerInvariant());
                    if (GameInstall.IsWindows) File.Copy(cached, at, true); // Windows: links need extra rights; copy for now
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
            result.TotalBytes = prog.TotalBytes;
            result.DownloadedBytes = prog.DownloadBytes;
            result.Packs = manifest.Packs.Count;
            return result;
        }

        private static async Task Download(string baseUrl, ContentFileInfo f, Action<long> onBytes, CancellationToken ct)
        {
            var sha = f.Sha256.ToLowerInvariant();
            var target = CachePath(sha);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            var part = target + ".part" + Environment.ProcessId;
            for (int attempt = 1; ; attempt++)
            {
                long counted = 0;
                try
                {
                    using (var resp = await Http.GetAsync(baseUrl + "files/" + sha, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        var code = (int)resp.StatusCode;
                        if (code == 404 || code == 409 || code == 410)
                            throw new StaleContentException($"{f.Path} is no longer on the server (its files changed); try again");
                        resp.EnsureSuccessStatusCode();
                        using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        using var dst = File.Create(part);
                        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        var buf = new byte[256 * 1024];
                        int n;
                        while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                        {
                            await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                            hasher.AppendData(buf, 0, n);
                            counted += n; onBytes(n);
                        }
                        var got = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
                        if (got != sha || dst.Length != f.Size) throw new IOException($"{f.Path}: download damaged (hash mismatch)");
                    }
                    File.Move(part, target, true);
                    return;
                }
                catch (Exception e) when (attempt < 3 && !ct.IsCancellationRequested && e is not StaleContentException)
                {
                    onBytes(-counted);
                    try { File.Delete(part); } catch { }
                    await Task.Delay(1000 * attempt, ct).ConfigureAwait(false);
                }
                catch
                {
                    try { File.Delete(part); } catch { }
                    throw;
                }
            }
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
