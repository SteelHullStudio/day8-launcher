using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Day8.Launcher
{
    /// <summary>
    /// Mod downloads that are not zips (.7z, .rar, .tar.*): unpacked with a tool the PC already has: 7-Zip (7z, 7za, 7zz,
    /// or its usual Windows folders), unrar for .rar, or tar (bsdtar, and Windows' own tar.exe, which reads more than zip).
    /// Nothing is downloaded. Before anything is written, the archive's list of names is read and refused when a name is
    /// absolute or leaves the folder (..); after unpacking, a link anywhere in the folder refuses it too.
    /// </summary>
    public static class OtherArchives
    {
        public static readonly string[] Extensions = { ".7z", ".rar", ".tar", ".tar.gz", ".tgz", ".tar.xz", ".txz", ".tar.bz2", ".tbz2" };

        public static bool IsOther(string path) =>
            Extensions.Any(e => (path ?? "").EndsWith(e, StringComparison.OrdinalIgnoreCase));

        /// <summary>The archive's file name without its archive extension(s).</summary>
        public static string BaseName(string path)
        {
            var n = Path.GetFileName(path ?? "");
            var e = Extensions.Where(x => n.EndsWith(x, StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.Length).FirstOrDefault();
            return e != null ? n.Substring(0, n.Length - e.Length) : Path.GetFileNameWithoutExtension(n);
        }

        private sealed class Tool
        {
            public string Exe, Kind;   // Kind: 7z, unrar, tar
        }

        /// <summary>The tools on this PC that can read this archive, best first.</summary>
        private static List<Tool> ToolsFor(string archive)
        {
            var list = new List<Tool>();
            var rar = archive.EndsWith(".rar", StringComparison.OrdinalIgnoreCase);
            var tarOnly = !rar && !archive.EndsWith(".7z", StringComparison.OrdinalIgnoreCase);
            foreach (var n in new[] { "7z", "7zz", "7za" }) { var p = Which(n); if (p != null) list.Add(new Tool { Exe = p, Kind = "7z" }); }
            foreach (var root in new[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)") })
                if (!string.IsNullOrEmpty(root) && File.Exists(Path.Combine(root, "7-Zip", "7z.exe"))) list.Add(new Tool { Exe = Path.Combine(root, "7-Zip", "7z.exe"), Kind = "7z" });
            if (rar) { var p = Which("unrar"); if (p != null) list.Add(new Tool { Exe = p, Kind = "unrar" }); }
            var bsd = Which("bsdtar");
            if (bsd != null) list.Add(new Tool { Exe = bsd, Kind = "tar" });
            var tar = Which("tar");
            // GNU tar reads only tar files; Windows' tar.exe is bsdtar and reads 7z and rar too.
            if (tar != null && (tarOnly || GameInstall.IsWindows)) list.Add(new Tool { Exe = tar, Kind = "tar" });
            return list;
        }

        /// <summary>Unpacks the archive into target (an empty folder, replaced when it exists). Throws with a clear reason.</summary>
        public static void Extract(string archive, string target)
        {
            var tools = ToolsFor(archive);
            var name = Path.GetFileName(archive);
            if (tools.Count == 0)
                throw new Exception($"{name}: no program on this PC unpacks {Path.GetExtension(archive)} files; install 7-Zip, or unpack it yourself and add the folder");
            var errors = new List<string>();
            foreach (var t in tools)
            {
                try
                {
                    var names = List(t, archive, out var listError);
                    if (names == null) { errors.Add($"{Path.GetFileName(t.Exe)}: {listError}"); continue; }
                    var bad = names.FirstOrDefault(n => !SafeName(n));
                    if (bad != null) throw new Exception($"{name}: refused, the name '{bad}' would leave the folder");
                    if (Directory.Exists(target)) Directory.Delete(target, true);
                    Directory.CreateDirectory(target);
                    var args = t.Kind == "7z" ? new[] { "x", "-y", "-o" + target, "--", archive }
                             : t.Kind == "unrar" ? new[] { "x", "-o+", "-y", archive, target + Path.DirectorySeparatorChar }
                             : new[] { "-xf", archive, "-C", target };
                    var (code, output) = Run(t.Exe, args, 600);
                    if (code != 0) { errors.Add($"{Path.GetFileName(t.Exe)}: exit {code}: {Short(output)}"); continue; }
                    var link = Directory.EnumerateFileSystemEntries(target, "*", SearchOption.AllDirectories)
                        .FirstOrDefault(p => (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0);
                    if (link != null) { Directory.Delete(target, true); throw new Exception($"{name}: refused, it holds a link ({ModScanner.Rel(target, link)})"); }
                    return;
                }
                catch (Exception e) when (!e.Message.StartsWith(name + ": refused", StringComparison.Ordinal)) { errors.Add($"{Path.GetFileName(t.Exe)}: {e.Message}"); }
            }
            throw new Exception($"{name}: could not be unpacked ({string.Join("; ", errors.Take(3))})");
        }

        /// <summary>A name in an archive that stays inside the folder it is unpacked into.</summary>
        public static bool SafeName(string n)
        {
            if (string.IsNullOrWhiteSpace(n)) return true;
            var p = n.Replace('\\', '/').Trim();
            if (p.StartsWith("/") || (p.Length > 1 && p[1] == ':')) return false;
            return !p.Split('/').Any(s => s == "..");
        }

        /// <summary>The names in the archive, as the tool lists them; null when the tool cannot read it.</summary>
        private static List<string> List(Tool t, string archive, out string error)
        {
            error = null;
            var args = t.Kind == "7z" ? new[] { "l", "-slt", "--", archive } : t.Kind == "unrar" ? new[] { "lb", archive } : new[] { "-tf", archive };
            var (code, output) = Run(t.Exe, args, 120);
            if (code != 0) { error = $"cannot list it (exit {code}): {Short(output)}"; return null; }
            var lines = output.Replace("\r", "").Split('\n');
            if (t.Kind != "7z") return lines.Where(l => l.Length > 0).ToList();
            // 7z -slt: a header block about the archive, a line of dashes, then "Path = ..." per entry.
            var names = new List<string>();
            var started = false;
            foreach (var l in lines)
            {
                if (!started) { if (l.StartsWith("----------")) started = true; continue; }
                if (l.StartsWith("Path = ")) names.Add(l.Substring(7));
                if (l.StartsWith("Symbolic Link = ") && l.Length > 16) throw new Exception($"{Path.GetFileName(archive)}: refused, it holds a link ({(names.Count > 0 ? names[names.Count - 1] : "?")})");
            }
            return started ? names : null;
        }

        private static (int code, string output) Run(string exe, string[] args, int seconds)
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi) ?? throw new Exception("could not start");
            var sb = new StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            if (!p.WaitForExit(seconds * 1000)) { try { p.Kill(true); } catch { } throw new Exception($"took longer than {seconds} s"); }
            p.WaitForExit();
            lock (sb) return (p.ExitCode, sb.ToString());
        }

        private static string Which(string name)
        {
            var exts = GameInstall.IsWindows ? new[] { ".exe", ".cmd", "" } : new[] { "" };
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                foreach (var e in exts)
                {
                    var p = Path.Combine(dir.Trim(), name + e);
                    if (File.Exists(p)) return p;
                }
            }
            return null;
        }

        private static string Short(string s)
        {
            s = (s ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
            return s.Length > 160 ? s.Substring(0, 157) + "..." : s;
        }
    }
}
