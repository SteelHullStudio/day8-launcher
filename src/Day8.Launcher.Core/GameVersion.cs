using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Day8.Launcher
{
    public sealed class SteamBranch
    {
        public string Name;          // "public", "v3.5.0", "alpha21.2", ...
        public long BuildId;
        public string Description;   // "Version 3.5.0 Stable"
        public bool PasswordRequired;
    }

    public sealed class VersionCheck
    {
        public bool Match = true;           // false: the server runs a different game build
        public bool Known = true;           // false: we cannot tell (unknown branch); joining is allowed
        public string LocalBranch, LocalVersion, ServerVersion;
        public long LocalBuild;
        public SteamBranch Needed;          // branch to switch to when !Match
        public string Message;
    }

    /// <summary>
    /// Which 7 Days to Die version the player has, which version a server runs, and switching the game
    /// to the right Steam branch ("Betas") automatically:
    ///   close Steam → set the branch in the game's app manifest (backup kept) → start Steam → follow the download.
    /// Fallback when that fails: Steam's own branch setting, with clear instructions.
    /// Data: the branch list from Steam's appcache/appinfo.vdf (binary KeyValues), the installed build from
    /// steamapps/appmanifest_251570.acf.
    /// </summary>
    public static class GameVersion
    {
        // ---------------------------------------------------------------- reading

        private static (string path, DateTime mtime, List<SteamBranch> list) _cache;

        public static List<SteamBranch> Branches(string steamRoot, uint appId = 251570)
        {
            var path = Path.Combine(steamRoot ?? "", "appcache", "appinfo.vdf");
            if (!File.Exists(path)) return new List<SteamBranch>();
            var mtime = File.GetLastWriteTimeUtc(path);
            if (_cache.list != null && _cache.path == path && _cache.mtime == mtime) return _cache.list;
            var result = ReadBranches(path, appId);
            _cache = (path, mtime, result);
            return result;
        }

        private static List<SteamBranch> ReadBranches(string path, uint appId)
        {
            var d = File.ReadAllBytes(path);
            var info = AppInfoReader.Read(d, appId);
            var list = new List<SteamBranch>();
            var branches = Get(info, "appinfo", "depots", "branches") ?? Get(info, "depots", "branches");
            if (branches == null) return list;
            foreach (var kv in branches)
            {
                if (!(kv.Value is Dictionary<string, object> b)) continue;
                list.Add(new SteamBranch
                {
                    Name = kv.Key,
                    BuildId = b.TryGetValue("buildid", out var id) ? Convert.ToInt64(id is string s ? (object)long.Parse(s) : id) : 0,
                    Description = b.TryGetValue("description", out var desc) ? desc as string ?? "" : "",
                    PasswordRequired = b.TryGetValue("pwdrequired", out var pw) && pw?.ToString() == "1",
                });
            }
            return list;
        }

        private static Dictionary<string, object> Get(Dictionary<string, object> o, params string[] path)
        {
            foreach (var p in path)
            {
                if (o == null || !o.TryGetValue(p, out var v)) return null;
                o = v as Dictionary<string, object>;
            }
            return o;
        }

        public static (long build, string betaKey) Installed(GameInstall g)
        {
            if (g?.AppManifest == null || !File.Exists(g.AppManifest)) return (0, null);
            var st = VdfNode.Parse(File.ReadAllText(g.AppManifest)).Child("AppState");
            long.TryParse(st?.Get("buildid"), out var build);
            var beta = st?.Child("UserConfig")?.Get("BetaKey");
            return (build, string.IsNullOrEmpty(beta) ? "public" : beta);
        }

        /// <summary>"V 3.5.0 (b16)" → "v3.5.0"; "Alpha 21.2 (b30)" → "alpha21.2".</summary>
        public static string BranchNameFor(string gameVersion)
        {
            if (string.IsNullOrWhiteSpace(gameVersion)) return null;
            var m = Regex.Match(gameVersion, @"^\s*V\s*([0-9]+(?:\.[0-9]+)*)", RegexOptions.IgnoreCase);
            if (m.Success) return "v" + m.Groups[1].Value;
            m = Regex.Match(gameVersion, @"^\s*Alpha\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.IgnoreCase);
            if (m.Success) return "alpha" + m.Groups[1].Value;
            return null;
        }

        public static string VersionOfBuild(List<SteamBranch> branches, long build)
        {
            var b = branches.Where(x => x.BuildId == build && x.Name != "public" && x.Name != "latest_experimental")
                            .OrderByDescending(x => x.Name.StartsWith("v") ? 1 : 0).FirstOrDefault();
            if (b != null) return b.Description.Replace(" Stable", "");
            if (branches.Any(x => x.Name == "latest_experimental" && x.BuildId == build)) return "latest experimental";
            return build > 0 ? $"build {build}" : "unknown";
        }

        /// <summary>The installed game's major.minor ("3.5"), for game_version in converted resources; null when unknown.</summary>
        public static string MajorMinor(GameInstall g)
        {
            try
            {
                var v = VersionOfBuild(Branches(g?.SteamRoot), Installed(g).build);
                var m = Regex.Match(v ?? "", @"(\d+)\.(\d+)");
                return m.Success ? m.Groups[1].Value + "." + m.Groups[2].Value : null;
            }
            catch { return null; }
        }

        public static VersionCheck Check(GameInstall g, string serverGameVersion)
        {
            var c = new VersionCheck { ServerVersion = serverGameVersion };
            var branches = Branches(g?.SteamRoot);
            var (build, beta) = Installed(g);
            c.LocalBuild = build; c.LocalBranch = beta;
            c.LocalVersion = VersionOfBuild(branches, build);
            var want = BranchNameFor(serverGameVersion);
            var needed = want == null ? null
                : branches.FirstOrDefault(b => b.Name.Equals(want, StringComparison.OrdinalIgnoreCase))
                  ?? branches.Where(b => b.Name.StartsWith(want + ".", StringComparison.OrdinalIgnoreCase) || want.StartsWith(b.Name + ".", StringComparison.OrdinalIgnoreCase))
                             .OrderByDescending(b => b.BuildId).FirstOrDefault();
            if (needed == null || build == 0)
            {
                c.Known = false;
                c.Message = $"Could not compare versions (server {serverGameVersion}, yours {c.LocalVersion}).";
                return c;
            }
            c.Match = needed.BuildId == build;
            if (!c.Match)
            {
                // Prefer the default branch when it carries the same build (no beta needed).
                var pub = branches.FirstOrDefault(b => b.Name == "public");
                c.Needed = pub != null && pub.BuildId == needed.BuildId ? pub : needed;
                c.Message = $"This server runs {needed.Description.Replace(" Stable", "")}; your game is {c.LocalVersion}.";
            }
            return c;
        }

        // ---------------------------------------------------------------- switching

        /// <summary>Sets the branch in the app manifest text (Steam must be closed). "public" removes BetaKey.</summary>
        public static string SetBetaKey(string acfText, string branch)
        {
            var nl = acfText.Contains("\r\n") ? "\r\n" : "\n";
            var block = Regex.Match(acfText, "(\\n\\t\"UserConfig\"\\s*\\n\\t\\{)([\\s\\S]*?)(\\n\\t\\})");
            if (!block.Success)
            {
                // No UserConfig yet: add one before the closing brace of AppState.
                var insert = $"{nl}\t\"UserConfig\"{nl}\t{{{(branch == "public" ? "" : $"{nl}\t\t\"BetaKey\"\t\t\"{branch}\"")}{nl}\t}}";
                var end = acfText.LastIndexOf('}');
                return acfText.Substring(0, end).TrimEnd() + insert + nl + "}" + nl;
            }
            var inner = Regex.Replace(block.Groups[2].Value, "\\n\\t\\t\"BetaKey\"\\s*\"[^\"]*\"", "");
            if (branch != "public") inner += $"{nl}\t\t\"BetaKey\"\t\t\"{branch}\"";
            return acfText.Substring(0, block.Index) + block.Groups[1].Value + inner + block.Groups[3].Value + acfText.Substring(block.Index + block.Length);
        }

        public static string SteamExe(GameInstall g) =>
            GameInstall.IsWindows ? Path.Combine(g.SteamRoot, "steam.exe") : (File.Exists("/usr/bin/steam") ? "/usr/bin/steam" : "steam");

        /// <summary>
        /// Switches the installed game to <paramref name="branch"/> and lets Steam download it.
        /// status reports each step; returns null on success, else what went wrong (then use the manual fallback).
        /// </summary>
        public static async Task<string> SwitchAsync(GameInstall g, SteamBranch branch, Action<string, double> status, CancellationToken ct = default)
        {
            if (branch.PasswordRequired) return $"the branch {branch.Name} needs a password; set it in Steam yourself";
            try
            {
                status("Closing Steam…", 0);
                Run(SteamExe(g), "-shutdown");
                for (int i = 0; i < 60 && SteamLocator.IsSteamRunning(); i++) await Task.Delay(1000, ct);
                if (SteamLocator.IsSteamRunning()) return "Steam did not close";

                status($"Switching 7 Days to Die to {branch.Name}…", 0);
                if (Elevation.CanWrite(g.AppManifest))
                {
                    var text = File.ReadAllText(g.AppManifest);
                    File.WriteAllText(g.AppManifest + $".day8-backup-{DateTime.Now:yyyyMMdd-HHmmss}", text);
                    File.WriteAllText(g.AppManifest, SetBetaKey(text, branch.Name));
                }
                else
                {
                    if (!GameInstall.IsWindows) return Elevation.Explain(g.AppManifest, "Switching the game's Steam branch");
                    status(Elevation.Explain(g.AppManifest, "Switching the game's Steam branch") + " Windows asks for permission now.", 0);
                    var err = Elevation.RunElevated("--set-beta", g.AppManifest, branch.Name);
                    if (err != null) return err;
                }

                status("Starting Steam…", 0);
                if (GameInstall.IsWindows) Process.Start(new ProcessStartInfo(SteamExe(g), "-silent") { UseShellExecute = true });
                else Process.Start(new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", "setsid \"$0\" -silent >/dev/null 2>&1 </dev/null &", SteamExe(g) }, UseShellExecute = false });

                // Steam downloads the branch; follow the app manifest until the build matches.
                for (int i = 0; i < 3600; i++)
                {
                    await Task.Delay(2000, ct);
                    VdfNode st;
                    try { st = VdfNode.Parse(File.ReadAllText(g.AppManifest)).Child("AppState"); } catch { continue; }
                    long.TryParse(st?.Get("buildid"), out var build);
                    long.TryParse(st?.Get("BytesDownloaded"), out var done);
                    long.TryParse(st?.Get("BytesToDownload"), out var total);
                    if (build == branch.BuildId && st?.Get("StateFlags") == "4") { status($"7 Days to Die is now {branch.Description}.", 1); return null; }
                    status(total > 0 ? $"Steam is downloading {branch.Name}: {ContentSync.FormatSize(done)} of {ContentSync.FormatSize(total)}" : "Waiting for Steam to start the download…", total > 0 ? (double)done / total : 0);
                    if (i == 90 && total == 0 && build != branch.BuildId) return "Steam did not start the download within 3 minutes";
                }
                return "Steam did not finish the download in time";
            }
            catch (Exception e) { return e.Message; }
        }

        /// <summary>Manual fallback: open the game in Steam; the player picks the branch under Properties → Betas.</summary>
        public static void OpenSteamGamePage(GameInstall g)
        {
            try { Process.Start(new ProcessStartInfo(GameInstall.IsWindows ? "explorer" : "xdg-open", "steam://nav/games/details/251570") { UseShellExecute = false }); } catch { }
        }

        private static void Run(string exe, string args)
        {
            try { using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false }); } catch { }
        }
    }

    /// <summary>Reader for Steam's binary appcache/appinfo.vdf (formats 0x27/0x28 and 0x29 with a key string table).</summary>
    internal static class AppInfoReader
    {
        public static Dictionary<string, object> Read(byte[] d, uint appId)
        {
            int pos = 8;
            List<string> strings = null;
            var magic = BitConverter.ToUInt32(d, 0);
            if (magic == 0x07564429)
            {
                var off = BitConverter.ToInt64(d, 8);
                pos = 16;
                var count = BitConverter.ToUInt32(d, (int)off);
                int p = (int)off + 4;
                strings = new List<string>((int)count);
                for (int i = 0; i < count; i++) { var e = Array.IndexOf(d, (byte)0, p); strings.Add(Encoding.UTF8.GetString(d, p, e - p)); p = e + 1; }
            }
            int header = magic == 0x07564427 ? 4 + 4 + 8 + 20 + 4 : 4 + 4 + 8 + 20 + 4 + 20;
            while (pos + 8 <= d.Length)
            {
                var id = BitConverter.ToUInt32(d, pos);
                if (id == 0) break;
                var size = BitConverter.ToInt32(d, pos + 4);
                var start = pos + 8;
                if (id == appId)
                {
                    int p = start + header;
                    return Parse(d, ref p, strings);
                }
                pos = start + size;
            }
            return new Dictionary<string, object>();
        }

        private static Dictionary<string, object> Parse(byte[] d, ref int p, List<string> strings)
        {
            var obj = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            while (p < d.Length)
            {
                var t = d[p++];
                if (t == 8) return obj;
                string key;
                if (strings != null) { key = strings[BitConverter.ToInt32(d, p)]; p += 4; }
                else { var e = Array.IndexOf(d, (byte)0, p); key = Encoding.UTF8.GetString(d, p, e - p); p = e + 1; }
                switch (t)
                {
                    case 0: obj[key] = Parse(d, ref p, strings); break;
                    case 1: { var e = Array.IndexOf(d, (byte)0, p); obj[key] = Encoding.UTF8.GetString(d, p, e - p); p = e + 1; break; }
                    case 2: obj[key] = (long)BitConverter.ToUInt32(d, p); p += 4; break;
                    case 7: obj[key] = (long)BitConverter.ToUInt64(d, p); p += 8; break;
                    default: throw new InvalidDataException($"appinfo: unknown type {t}");
                }
            }
            return obj;
        }
    }
}
