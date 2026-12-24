using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Day8.Launcher
{
    /// <summary>
    /// The own world's server is on this PC: its files come into the cache from where they are, not over HTTP. Day8Core
    /// (playing alone) writes day8data/content-local.txt, "sha256 TAB path" relative to the singleplayer folder. A file is
    /// taken only when its bytes have the SHA-256 the server's file list gives: as strict as a download. Anything not listed,
    /// not found or not matching is downloaded as for any server.
    ///
    /// Linked or copied: a hard link makes the player's file, the cache file and (on Windows) the file in the game's mod folder
    /// one and the same file. An editor that saves in place would then change it under a running game, a program that has it
    /// open on Windows could keep the player from saving it, and anything that ever wrote into the mod folder would write into
    /// the player's own resource. So only what nobody edits is linked, and that is where the gain is: the world (userdata/
    /// GeneratedWorlds), what the server makes itself (day8data: converted mods, the world pack's ModInfo) and any file of
    /// <see cref="LinkFrom"/> or more (model bundles, height maps). Everything smaller (scripts, pages, XML, pictures) is
    /// copied. A link needs the cache on the same disk; on another disk everything is copied.
    ///
    /// A link shares the file with the server: if that file is later changed in place, the cache would change with it. So
    /// every link is remembered (cache/linked.txt, with the file's time and size); a linked file whose time or size moved is
    /// taken out of the cache before it is used again, and fetched anew. The launcher never writes to a linked file (no
    /// access times are set on it either).
    /// </summary>
    public static class LocalFiles
    {
        public const string FileName = "content-local.txt";
        public enum Taken { No, Linked, Copied }

        /// <summary>Files this size or larger are linked (a copy of a small file costs next to nothing).</summary>
        public const long LinkFrom = 4L << 20;

        /// <summary>True when <paramref name="full"/> (inside <paramref name="root"/>) may be a link rather than a copy.</summary>
        public static bool Linkable(string root, string full, long size)
        {
            if (size >= LinkFrom) return true;
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(full)) return false;
            var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            bool Under(params string[] parts) => full.StartsWith(r + Path.Combine(parts) + Path.DirectorySeparatorChar, PathCase);
            return Under("userdata", "GeneratedWorlds") || Under("day8data");
        }

        private static StringComparison PathCase => GameInstall.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>sha256 to full path, from <paramref name="root"/>/day8data/content-local.txt; only paths inside root.</summary>
        public static Dictionary<string, string> Read(string root)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(root)) return map;
            var file = Path.Combine(root, "day8data", FileName);
            string[] lines;
            try { if (!File.Exists(file)) return map; lines = File.ReadAllLines(file); } catch { return map; }
            var full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var line in lines)
            {
                if (line.Length < 66 || line[0] == '#') continue;
                var tab = line.IndexOf('\t');
                if (tab != 64) continue;
                var sha = line.Substring(0, 64).ToLowerInvariant();
                var rel = line.Substring(65);
                if (!sha.All(Uri.IsHexDigit) || rel.Length == 0 || rel.StartsWith("/") || rel.Contains('\\') || rel.Contains(':')) continue;
                if (rel.Split('/').Any(s => s.Length == 0 || s == "." || s == "..")) continue;
                string p;
                try { p = Path.GetFullPath(Path.Combine(full, rel.Replace('/', Path.DirectorySeparatorChar))); } catch { continue; }
                if (!p.StartsWith(full, PathCase)) continue;
                map[sha] = p;
            }
            return map;
        }

        /// <summary>
        /// Puts <paramref name="src"/> into the cache at <paramref name="cachePath"/> when its bytes have <paramref name="sha"/>:
        /// a hard link when <paramref name="mayLink"/> and it can be one, a copy otherwise. No: the file is not there, differs,
        /// or could not be taken.
        /// </summary>
        public static Taken Take(string src, long size, string sha, string cachePath, bool mayLink = true)
        {
            sha = sha.ToLowerInvariant();
            try
            {
                var fi = new FileInfo(src);
                var symbolic = fi.LinkTarget != null;
                var real = symbolic ? fi.ResolveLinkTarget(true) as FileInfo : fi;
                if (real == null || !real.Exists || real.Length != size) return Taken.No;
                Directory.CreateDirectory(Path.GetDirectoryName(cachePath));
                var tmp = cachePath + ".local-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                // A symbolic link in the server's folder could point anywhere and change: only ever copied.
                if (mayLink && !symbolic && Link(src, tmp))
                {
                    var before = new FileInfo(tmp);
                    var ticks = before.LastWriteTimeUtc.Ticks;
                    var ok = before.Length == size && HashOf(tmp) == sha;
                    var after = new FileInfo(tmp);
                    if (ok && after.Length == size && after.LastWriteTimeUtc.Ticks == ticks)
                    {
                        File.Move(tmp, cachePath, true);
                        Remember(sha, ticks, size);
                        return Taken.Linked;
                    }
                    TryDelete(tmp);
                    return Taken.No;   // it differs, or it changed while it was read
                }
                TryDelete(tmp);
                // Another disk (or no links there): a copy, hashed as it is written.
                using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    long have = 0;
                    using (var from = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
                    using (var to = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                    {
                        var buf = new byte[1 << 20];
                        int n;
                        while ((n = from.Read(buf, 0, buf.Length)) > 0)
                        {
                            have += n;
                            if (have > size) break;
                            to.Write(buf, 0, n);
                            hasher.AppendData(buf, 0, n);
                        }
                    }
                    if (have != size || Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant() != sha) { TryDelete(tmp); return Taken.No; }
                }
                File.Move(tmp, cachePath, true);
                return Taken.Copied;
            }
            catch { return Taken.No; }
        }

        /// <summary>
        /// Takes linked cache files whose file was changed since (time or size) out of the cache, so they are fetched again;
        /// <paramref name="shas"/> are the files about to be used. Returns how many went.
        /// </summary>
        public static int DropChanged(IEnumerable<string> shas, Func<string, string> cachePath)
        {
            var linked = Linked();
            if (linked.Count == 0) return 0;
            var gone = 0;
            foreach (var sha in shas.Select(s => s.ToLowerInvariant()).Distinct())
            {
                if (!linked.TryGetValue(sha, out var l)) continue;
                var c = cachePath(sha);
                try
                {
                    var fi = new FileInfo(c);
                    if (!fi.Exists) continue;
                    if (fi.Length != l.size || fi.LastWriteTimeUtc.Ticks != l.ticks) { File.Delete(c); gone++; Forget(sha); }
                }
                catch { }
            }
            return gone;
        }

        /// <summary>True for a cache file that is a link to an own world's file (no access time is set on those).</summary>
        public static bool IsLinked(string sha) => Linked().ContainsKey(sha.ToLowerInvariant());

        private static string LinkedFile() => Path.Combine(ContentSync.CacheDir(), "linked.txt");
        private static readonly object Gate = new object();
        private static Dictionary<string, (long ticks, long size)> _linked;
        private static string _linkedFrom;

        private static Dictionary<string, (long ticks, long size)> Linked()
        {
            lock (Gate)
            {
                var file = LinkedFile();
                if (_linked != null && _linkedFrom == file) return _linked;
                var d = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
                try
                {
                    if (File.Exists(file))
                        foreach (var line in File.ReadAllLines(file))
                        {
                            var p = line.Split(' ');
                            if (p.Length == 3 && p[0].Length == 64 && long.TryParse(p[1], out var t) && long.TryParse(p[2], out var s)) d[p[0]] = (t, s);
                        }
                }
                catch { }
                _linkedFrom = file;
                return _linked = d;
            }
        }

        private static void Remember(string sha, long ticks, long size)
        {
            lock (Gate)
            {
                var d = Linked();
                d[sha] = (ticks, size);
                try { File.AppendAllText(LinkedFile(), $"{sha} {ticks} {size}\n"); } catch { }
            }
        }

        /// <summary>The cache file is no link any more (it went): whatever comes in its place is not one either.</summary>
        private static void Forget(string sha)
        {
            lock (Gate)
            {
                var d = Linked();
                if (!d.Remove(sha)) return;
                try { File.WriteAllLines(LinkedFile(), d.Select(kv => $"{kv.Key} {kv.Value.ticks} {kv.Value.size}")); } catch { }
            }
        }

        private static string HashOf(string path)
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
            return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
        }

        private static bool Link(string existing, string at)
        {
            try
            {
                if (GameInstall.IsWindows) return CreateHardLink(at, existing, IntPtr.Zero);
                return link(existing, at) == 0;
            }
            catch { return false; }
        }

        private static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch { } }

        [DllImport("libc", SetLastError = true)]
        private static extern int link(string oldpath, string newpath);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
    }
}
