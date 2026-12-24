using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Day8.Launcher
{
    /// <summary>What the launcher found on this PC.</summary>
    public sealed class GameInstall
    {
        public string SteamRoot;
        public string LibraryPath;
        public string GameDir;
        public string GameExe;
        public string AppManifest;
        public string BuildId;
        public string CompatDataPath;   // Linux only
        public string ProtonPath;       // Linux only
        public string ProtonName;       // Linux only
        public bool SteamRunning;
        public List<string> Problems = new List<string>();
        public bool Ready => GameExe != null && SteamRunning && (IsWindows || (ProtonPath != null && PrefixReady));

        /// <summary>
        /// Linux: Steam has started the game in its Proton prefix at least once. Proton then has Steam's own folders in the
        /// prefix (steamapps, config). In a prefix that Proton made outside Steam, its steam.exe stops at once with a Wine
        /// window "Assertion failed ... src-lsteamclient/steamclient_main.c" (seen on 24 December), for the game and for the
        /// own world's server alike. True on Windows and when there is nothing to check yet.
        /// </summary>
        public bool PrefixReady => IsWindows || string.IsNullOrEmpty(CompatDataPath) || PrefixMadeBySteam(CompatDataPath);

        public static bool PrefixMadeBySteam(string compatData) =>
            Directory.Exists(Path.Combine(compatData, "pfx", "drive_c", "Program Files (x86)", "Steam", "steamapps"));

        public const string PrefixProblem = "7 Days to Die has not been started from Steam on this PC yet. Start it once from Steam (until its main menu), close it, and try again: before that, Proton cannot start it outside Steam.";
        public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
    }

    /// <summary>
    /// Finds Steam, the Steam library that holds 7 Days to Die (app 251570) and, on Linux, the Proton
    /// version Steam uses for it. Only Steam installs count: the game must come with a Steam app manifest.
    /// (The real ownership check happens on the Day8 server through Steam; this is for a friendly start.)
    /// </summary>
    public static class SteamLocator
    {
        public const string AppId = "251570";

        public static GameInstall Find(string steamRootOverride = null)
        {
            var g = new GameInstall();
            g.SteamRoot = steamRootOverride ?? SteamRoots().FirstOrDefault(r => File.Exists(Path.Combine(r, "steamapps", "libraryfolders.vdf")));
            if (g.SteamRoot == null) { g.Problems.Add("Steam was not found. Install Steam and 7 Days to Die."); return g; }

            foreach (var lib in Libraries(g.SteamRoot))
            {
                var acf = Path.Combine(lib, "steamapps", $"appmanifest_{AppId}.acf");
                if (!File.Exists(acf)) continue;
                var state = VdfNode.Parse(File.ReadAllText(acf)).Child("AppState");
                var dir = Path.Combine(lib, "steamapps", "common", state?.Get("installdir") ?? "7 Days To Die");
                var exe = Path.Combine(dir, "7DaysToDie.exe");
                if (!File.Exists(exe)) continue;
                g.LibraryPath = lib; g.GameDir = dir; g.GameExe = exe; g.AppManifest = acf; g.BuildId = state?.Get("buildid");
                g.CompatDataPath = Path.Combine(lib, "steamapps", "compatdata", AppId);
                break;
            }
            if (g.GameExe == null) g.Problems.Add("7 Days to Die is not installed through Steam on this PC. Install it in Steam, or choose its folder under Settings → 7 Days to Die folder.");

            if (!GameInstall.IsWindows) FindProton(g);
            g.SteamRunning = IsSteamRunning();
            if (!g.SteamRunning) g.Problems.Add("Steam is not running. Start Steam and log in first.");
            return g;
        }

        public static IEnumerable<string> SteamRoots()
        {
            if (OperatingSystem.IsWindows())
            {
                var reg = RegistrySteamPath();
                if (reg != null) yield return reg;
                yield return @"C:\Program Files (x86)\Steam";
                yield break;
            }
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return Path.Combine(home, ".local", "share", "Steam");
            yield return Path.Combine(home, ".steam", "steam");
            yield return Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"); // Flatpak
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private static string RegistrySteamPath()
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                return (k?.GetValue("SteamPath") as string)?.Replace('/', '\\');
            }
            catch { return null; }
        }

        public static IEnumerable<string> Libraries(string steamRoot)
        {
            var seen = new HashSet<string>();
            var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            var libs = new List<string> { steamRoot };
            if (File.Exists(vdf))
            {
                var root = VdfNode.Parse(File.ReadAllText(vdf)).Child("libraryfolders");
                if (root != null)
                    foreach (var c in root.Children.Values)
                        if (c.Get("path") is string p) libs.Add(p);
            }
            foreach (var l in libs)
                if (Directory.Exists(l) && seen.Add(Path.GetFullPath(l))) yield return l;
        }

        private static void FindProton(GameInstall g)
        {
            string tool = null;
            var cfg = Path.Combine(g.SteamRoot, "config", "config.vdf");
            if (File.Exists(cfg))
                tool = VdfNode.Parse(File.ReadAllText(cfg)).Child("InstallConfigStore", "Software", "Valve", "Steam", "CompatToolMapping", AppId)?.Get("name");
            g.ProtonName = string.IsNullOrEmpty(tool) ? "proton_experimental" : tool;

            var candidates = new List<string>();
            var common = Libraries(g.SteamRoot).Select(l => Path.Combine(l, "steamapps", "common")).ToList();
            var custom = Path.Combine(g.SteamRoot, "compatibilitytools.d");
            if (Directory.Exists(custom)) candidates.AddRange(Directory.GetDirectories(custom));
            foreach (var c in common.Where(Directory.Exists))
                candidates.AddRange(Directory.GetDirectories(c).Where(d => Path.GetFileName(d).StartsWith("Proton", StringComparison.OrdinalIgnoreCase)));

            string Norm(string s) => new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            var want = Norm(g.ProtonName);
            var match = candidates.FirstOrDefault(d => Norm(Path.GetFileName(d)) == want)
                     ?? candidates.FirstOrDefault(d => Norm(Path.GetFileName(d)).Contains(want.Replace("proton", "")) && want != "proton")
                     ?? candidates.FirstOrDefault(d => Path.GetFileName(d) == "Proton - Experimental")
                     ?? candidates.Where(d => File.Exists(Path.Combine(d, "proton"))).OrderByDescending(d => d).FirstOrDefault();
            if (match != null && File.Exists(Path.Combine(match, "proton"))) g.ProtonPath = Path.Combine(match, "proton");
            else g.Problems.Add($"Proton was not found (Steam uses '{g.ProtonName}' for 7 Days to Die). Start the game once from Steam so Steam installs it.");
        }

        /// <summary>All Proton versions found (Steam's own and compatibilitytools.d), as (name, path to the proton script).</summary>
        public static List<(string name, string path)> ListProtons(string steamRoot)
        {
            var list = new List<(string, string)>();
            if (GameInstall.IsWindows || steamRoot == null) return list;
            var dirs = new List<string>();
            var custom = Path.Combine(steamRoot, "compatibilitytools.d");
            if (Directory.Exists(custom)) dirs.AddRange(Directory.GetDirectories(custom));
            foreach (var c in Libraries(steamRoot).Select(l => Path.Combine(l, "steamapps", "common")).Where(Directory.Exists))
                dirs.AddRange(Directory.GetDirectories(c).Where(d => Path.GetFileName(d).StartsWith("Proton", StringComparison.OrdinalIgnoreCase)));
            foreach (var d in dirs.Distinct())
                if (File.Exists(Path.Combine(d, "proton"))) list.Add((Path.GetFileName(d), Path.Combine(d, "proton")));
            return list.OrderBy(x => x.Item1).ToList();
        }

        public static bool IsSteamRunning()
        {
            try
            {
                return Process.GetProcesses().Any(p =>
                {
                    try { var n = p.ProcessName.ToLowerInvariant(); return n == "steam" || n == "steam.exe" || n == "steamwebhelper"; }
                    catch { return false; }
                });
            }
            catch { return true; } // cannot tell: do not block the player
        }
    }
}
