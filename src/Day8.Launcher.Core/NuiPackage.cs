using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Day8.Launcher
{
    /// <summary>
    /// "Day8 NUI": the HTML engine (Chromium through CEF) that draws server pages in the game. It is a separate
    /// download, fetched only when a server has a resource with a ui_page, kept once for all servers in
    /// &lt;data&gt;/nui/&lt;version&gt;/ and handed to the game with -day8nui.
    /// Trust: versions.json and the package come from the Day8 update server over HTTPS; the package's SHA-256 is
    /// checked before anything is unpacked. An interrupted download resumes. The previous version stays for rollback.
    /// Two packages of the same files: the zip, which every launcher knows, and (from Day8 NUI 0.1.9) a smaller one, a
    /// tar stream packed with Brotli, which .NET unpacks by itself. A launcher takes the Brotli one when versions.json
    /// lists it; older launchers do not know that field and keep taking the zip.
    /// </summary>
    public static class NuiPackage
    {
        public const string ReleaseUrl = "https://day8.steelhullstudio.nl/downloads/nui/";
        private static readonly HttpClient Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        static NuiPackage() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Day8Launcher/0.5");

        public sealed class Info
        {
            /// <summary>File, Sha256 and Size are those of the package this launcher downloads: the Brotli one when the version has it, else the zip.</summary>
            public string Version, File, Sha256, Cef;
            public long Size, Unpacked;
            /// <summary>True when File is the Brotli package (a tar stream through Brotli), false for the zip.</summary>
            public bool Brotli;
            /// <summary>
            /// What an installed engine of this version keeps in its .sha256 file: the zip's SHA-256, whichever package was
            /// unpacked (both hold the same files), so that an older launcher, which only knows the zip, finds it installed too.
            /// </summary>
            public string Mark;
            /// <summary>The zip's size, for comparison in messages (the same as Size when the zip is what comes).</summary>
            public long ZipSize;
        }

        public sealed class Progress
        {
            /// <summary>"download", then "check" (the SHA-256), then "unpack". Done and Total count the bytes of the current phase.</summary>
            public string Phase = "download";
            public long Done, Total;
            public double Fraction => Total == 0 ? 0 : Math.Min(1, (double)Done / Total);
        }

        /// <summary>&lt;data&gt;/nui (tests point the data folder elsewhere with ContentSync.DataRoot, as for the server files).</summary>
        public static string Root() => Path.Combine(ContentSync.DataRoot ?? Day8Profile.DataDir(), "nui");
        public static string Dir(string version) => Path.Combine(Root(), version);
        public static string Exe(string version) => Path.Combine(Dir(version), "Day8Nui.exe");
        public static string LicensesDir(string version) => Path.Combine(Dir(version), "licenses");

        /// <summary>The game argument that hands the engine to Day8Core.</summary>
        public static string GameArg(string exe) => "-day8nui=" + GameStarter.GamePath(exe);

        private static readonly Regex UiPage = new Regex(@"^\s*ui_page\s*[\(""'{]", RegexOptions.Multiline);

        /// <summary>Does any of the server's resources (synced folders) have a ui_page?</summary>
        public static bool Needed(IEnumerable<string> resourceDirs)
        {
            foreach (var d in resourceDirs ?? Enumerable.Empty<string>())
                foreach (var name in new[] { "resource.lua", "manifest.lua" })
                {
                    var f = Path.Combine(d, name);
                    try { if (System.IO.File.Exists(f) && UiPage.IsMatch(System.IO.File.ReadAllText(f))) return true; }
                    catch (IOException) { }
                }
            return false;
        }

        /// <summary>The version on the player's launcher channel (stable or development); null when there is none.</summary>
        public static async Task<Info> CheckAsync(string channel = null, CancellationToken ct = default)
        {
            channel = SelfUpdate.NormalizeChannel(channel ?? LauncherSettings.Load()?.UpdateChannel);
            var json = await Http.GetStringAsync(ReleaseUrl + "versions.json", ct).ConfigureAwait(false);
            return Parse(json, channel);
        }

        /// <summary>The entry of the channel's version in versions.json; the Brotli package when it is listed and well-formed.</summary>
        public static Info Parse(string json, string channel)
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("channels", out var chs) || !chs.TryGetProperty(channel, out var v) || v.ValueKind != JsonValueKind.String) return null;
            var version = v.GetString();
            foreach (var e in doc.RootElement.GetProperty("versions").EnumerateArray())
            {
                if (e.GetProperty("version").GetString() != version) continue;
                var info = new Info
                {
                    Version = version,
                    File = e.GetProperty("file").GetString(),
                    Sha256 = e.GetProperty("sha256").GetString(),
                    Size = e.TryGetProperty("size", out var s) ? s.GetInt64() : 0,
                    Unpacked = e.TryGetProperty("unpacked", out var u) ? u.GetInt64() : 0,
                    Cef = e.TryGetProperty("cef", out var c) ? c.GetString() : "",
                };
                info.Mark = info.Sha256;
                info.ZipSize = info.Size;
                if (e.TryGetProperty("brotli", out var b) && b.ValueKind == JsonValueKind.Object
                    && b.TryGetProperty("file", out var bf) && bf.ValueKind == JsonValueKind.String && PlainName.IsMatch(bf.GetString() ?? "") && bf.GetString().EndsWith(".tar.br", StringComparison.Ordinal)
                    && b.TryGetProperty("sha256", out var bs) && bs.ValueKind == JsonValueKind.String && Sha.IsMatch(bs.GetString() ?? "")
                    && b.TryGetProperty("size", out var bz) && bz.ValueKind == JsonValueKind.Number && bz.TryGetInt64(out var size) && size > 0)
                {
                    info.File = bf.GetString();
                    info.Sha256 = bs.GetString().ToLowerInvariant();
                    info.Size = size;
                    info.Brotli = true;
                }
                return info;
            }
            return null;
        }

        private static readonly Regex PlainName = new Regex(@"^[A-Za-z0-9][A-Za-z0-9._-]*$");
        private static readonly Regex Sha = new Regex(@"^[0-9a-fA-F]{64}$");

        /// <summary>
        /// The engine's size for messages: the real one from versions.json when it is known (download, and on disk), else
        /// the size the engines have had so far.
        /// </summary>
        public static string SizeText(Info info) =>
            info != null && info.Size > 0
                ? ContentSync.FormatSize(info.Size) + (info.Unpacked > 0 ? $", {ContentSync.FormatSize(info.Unpacked)} on disk" : "")
                : "about 210 MB, about 490 MB on disk";

        /// <summary>The engine of this version when it is fully installed (its hash file matches), else null.</summary>
        public static string Installed(Info info)
        {
            var dir = Dir(info.Version);
            var mark = Path.Combine(dir, ".sha256");
            return System.IO.File.Exists(mark) && System.IO.File.ReadAllText(mark).Trim() == (info.Mark ?? info.Sha256) && System.IO.File.Exists(Exe(info.Version)) ? Exe(info.Version) : null;
        }

        /// <summary>The newest fully installed engine (offline, or the update server is down).</summary>
        public static string NewestInstalled()
        {
            if (!Directory.Exists(Root())) return null;
            return Directory.GetDirectories(Root())
                .Where(d => System.IO.File.Exists(Path.Combine(d, ".sha256")) && System.IO.File.Exists(Path.Combine(d, "Day8Nui.exe")))
                .OrderByDescending(d => ParseVersion(Path.GetFileName(d)))
                .Select(d => Path.Combine(d, "Day8Nui.exe")).FirstOrDefault();
        }

        /// <summary>Bytes still to download for this version (0 when installed; less than the size when a download was interrupted).</summary>
        public static long Remaining(Info info)
        {
            if (Installed(info) != null) return 0;
            var part = PartFile(info);
            var have = System.IO.File.Exists(part) ? new FileInfo(part).Length : 0;
            return Math.Max(0, info.Size - have);
        }

        private static string PartFile(Info info) => Path.Combine(Root(), info.File + ".part");

        /// <summary>
        /// Downloads (resuming a .part file), checks the SHA-256, unpacks into a fresh folder and only then makes it
        /// current. Returns the path of Day8Nui.exe. Cancelling keeps the .part file for next time.
        /// </summary>
        public static async Task<string> EnsureAsync(Info info, Action<Progress> progress = null, CancellationToken ct = default)
        {
            var done = Installed(info);
            if (done != null) return done;
            Directory.CreateDirectory(Root());
            var part = PartFile(info);
            await Download(info, part, progress, ct).ConfigureAwait(false);

            progress?.Invoke(new Progress { Phase = "check", Total = info.Size });
            string got;
            using (var f = System.IO.File.OpenRead(part)) got = Convert.ToHexString(await SHA256.HashDataAsync(f, ct).ConfigureAwait(false)).ToLowerInvariant();
            if (got != info.Sha256.ToLowerInvariant())
            {
                System.IO.File.Delete(part);   // a damaged file must not be resumed
                throw new Exception($"the Day8 NUI download is damaged (sha256 {got}, expected {info.Sha256}); try again");
            }

            var target = Dir(info.Version);
            var fresh = target + ".new";
            if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
            Directory.CreateDirectory(fresh);
            var unpacked = new Progress { Phase = "unpack", Total = info.Unpacked };
            var last = DateTime.MinValue;
            await Task.Run(() => Unpack(part, info.Brotli, fresh, n =>
            {
                unpacked.Done += n;
                if ((DateTime.UtcNow - last).TotalMilliseconds > 150) { last = DateTime.UtcNow; progress?.Invoke(unpacked); }
            }, ct), ct).ConfigureAwait(false);
            progress?.Invoke(unpacked);
            if (!System.IO.File.Exists(Path.Combine(fresh, "Day8Nui.exe"))) throw new Exception("the Day8 NUI package has no Day8Nui.exe");
            System.IO.File.WriteAllText(Path.Combine(fresh, ".sha256"), info.Mark ?? info.Sha256);
            if (Directory.Exists(target)) Directory.Delete(target, true);
            Directory.Move(fresh, target);
            System.IO.File.Delete(part);
            Cleanup(info.Version);
            return Exe(info.Version);
        }

        /// <summary>
        /// Unpacks a package into dir: the zip, or the Brotli package (a tar stream). Only files and folders, and only
        /// inside dir: a path that leads out of it, a link or anything else stops the unpacking. onBytes gets the bytes written.
        /// </summary>
        public static void Unpack(string package, bool brotli, string dir, Action<long> onBytes = null, CancellationToken ct = default)
        {
            var root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
            string Dest(string name)
            {
                var dest = Path.GetFullPath(Path.Combine(dir, name));
                if (!dest.StartsWith(root, StringComparison.Ordinal)) throw new Exception("bad path in the Day8 NUI package: " + name);
                return dest;
            }
            if (!brotli)
            {
                using var zip = ZipFile.OpenRead(package);
                foreach (var e in zip.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    var dest = Dest(e.FullName);
                    if (e.FullName.EndsWith("/")) { Directory.CreateDirectory(dest); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    e.ExtractToFile(dest, true);
                    onBytes?.Invoke(e.Length);
                }
                return;
            }
            using var fs = System.IO.File.OpenRead(package);
            using var br = new BrotliStream(fs, CompressionMode.Decompress);
            using var tar = new TarReader(br);
            var buf = new byte[1 << 20];
            TarEntry t;
            while ((t = tar.GetNextEntry()) != null)
            {
                ct.ThrowIfCancellationRequested();
                if (t.EntryType == TarEntryType.GlobalExtendedAttributes) continue;   // metadata for the whole stream, no file
                var dest = Dest(t.Name);
                if (t.EntryType == TarEntryType.Directory) { Directory.CreateDirectory(dest); continue; }
                if (t.EntryType != TarEntryType.RegularFile && t.EntryType != TarEntryType.V7RegularFile)
                    throw new Exception($"the Day8 NUI package holds something that is not a file: {t.Name} ({t.EntryType})");
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                using var o = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                if (t.DataStream == null) continue;
                int n;
                while ((n = t.DataStream.Read(buf, 0, buf.Length)) > 0) { o.Write(buf, 0, n); onBytes?.Invoke(n); }
            }
        }

        private static async Task Download(Info info, string part, Action<Progress> progress, CancellationToken ct)
        {
            var have = System.IO.File.Exists(part) ? new FileInfo(part).Length : 0;
            if (info.Size > 0 && have >= info.Size) return;
            using var req = new HttpRequestMessage(HttpMethod.Get, ReleaseUrl + info.File);
            if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (have > 0 && resp.StatusCode != HttpStatusCode.PartialContent) have = 0;   // the server ignored the range: start over
            resp.EnsureSuccessStatusCode();
            var total = info.Size > 0 ? info.Size : have + (resp.Content.Headers.ContentLength ?? 0);
            using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var dst = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
            var buf = new byte[1 << 16];
            var p = new Progress { Done = have, Total = total };
            var last = DateTime.MinValue;
            int n;
            while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                p.Done += n;
                if ((DateTime.UtcNow - last).TotalMilliseconds > 150) { last = DateTime.UtcNow; progress?.Invoke(p); }
            }
            progress?.Invoke(p);
        }

        /// <summary>Keeps the current and the previous version (rollback); removes older ones and stray parts.</summary>
        public static void Cleanup(string current)
        {
            var dirs = Directory.GetDirectories(Root())
                .Where(d => System.IO.File.Exists(Path.Combine(d, ".sha256")))
                .OrderByDescending(d => ParseVersion(Path.GetFileName(d))).ToList();
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { current };
            foreach (var d in dirs.Select(Path.GetFileName).Where(v => v != current))
            {
                if (ParseVersion(d) < ParseVersion(current)) { keep.Add(d); break; }   // the newest one below the current
            }
            foreach (var d in dirs)
            {
                if (keep.Contains(Path.GetFileName(d))) continue;
                try { Directory.Delete(d, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            foreach (var p in Directory.GetFiles(Root(), "*.part"))
                if (!Path.GetFileName(p).StartsWith("Day8Nui-" + current, StringComparison.Ordinal)) try { System.IO.File.Delete(p); } catch (IOException) { }
        }

        private static Version ParseVersion(string s) => System.Version.TryParse(s, out var v) ? v : new Version(0, 0);
    }
}
