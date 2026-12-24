using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Day8.Launcher
{
    /// <summary>Launcher settings, kept in ~/.config/day8/launcher.json (Windows: %APPDATA%\Day8\launcher.json).</summary>
    public sealed class LauncherSettings
    {
        public string SteamRootOverride { get; set; }
        public string GameDirOverride { get; set; }
        public string ProtonOverride { get; set; }
        public string MasterUrl { get; set; } = ServerList.DefaultUrl;
        public string LastServerId { get; set; }
        public List<string> RecentDirect { get; set; } = new List<string>();
        /// <summary>Start through the Day8 profile: only Harmony + Day8Core (+ server content), the player's own mods stay off.</summary>
        public bool Day8ModsOnly { get; set; } = true;

        /// <summary>
        /// "Faster joining (experimental)", off by default: the game signs in to Steam and EOS as soon as its UI is ready
        /// instead of after its start data (Day8Core's -day8earlylogin).
        /// </summary>
        public bool FasterJoining { get; set; }

        /// <summary>The first Day8Core whose early login keeps the game's menu (older ones forget a login done while the start
        /// data loads, and the join never starts).</summary>
        public const string FirstEarlyLoginCore = "0.7.231";

        /// <summary>
        /// The game arguments of the experimental settings that are switched on (none by default), for the Day8Core version
        /// this join starts the game with. Faster joining only with <see cref="FirstEarlyLoginCore"/> or newer; otherwise it is
        /// left out and the log says why.
        /// </summary>
        public List<string> ExperimentalGameArgs(string coreVersion, Action<string> log = null)
        {
            var args = new List<string>();
            if (FasterJoining)
            {
                if (ContentSync.AtLeast(coreVersion, FirstEarlyLoginCore)) args.Add("-day8earlylogin");
                else log?.Invoke(string.IsNullOrEmpty(coreVersion)
                    ? $"join: faster joining left out: the Day8Core version of this join is not known (it needs {FirstEarlyLoginCore} or newer)"
                    : ContentSync.AtLeast(coreVersion, "0.0.0")
                        ? $"join: faster joining left out: Day8Core {coreVersion} is older than {FirstEarlyLoginCore}, where a join could stop while signing in"
                        : $"join: faster joining left out: Day8Core \"{coreVersion}\" is no version number (it needs {FirstEarlyLoginCore} or newer)");
            }
            return args;
        }

        /// <summary>Which launcher builds to update to: stable (default, tested releases) or development (newest, less tested).</summary>
        public string UpdateChannel { get; set; } = "stable";

        /// <summary>Open maximised (the full-screen client); false opens a normal window.</summary>
        public bool StartMaximized { get; set; } = true;
        /// <summary>The download cache (servers' files, bundles on demand) stays under this many GB; the least recently used go first. 0 = no limit.</summary>
        public int CacheLimitGB { get; set; } = 20;
        /// <summary>Server ids the player starred.</summary>
        public List<string> Favorites { get; set; } = new List<string>();
        /// <summary>Servers the player joined, newest first.</summary>
        public List<HistoryEntry> History { get; set; } = new List<HistoryEntry>();
        /// <summary>Server passwords the player asked the launcher to remember, by server id (this file is the player's own).</summary>
        public Dictionary<string, string> Passwords { get; set; } = new Dictionary<string, string>();

        public sealed class HistoryEntry
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public string Address { get; set; }
            public DateTime When { get; set; }
        }

        public bool IsFavorite(string id) => !string.IsNullOrEmpty(id) && Favorites.Contains(id);

        public void ToggleFavorite(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (!Favorites.Remove(id)) Favorites.Add(id);
        }

        public void RememberJoin(string id, string name, string address)
        {
            History.RemoveAll(h => (id != null && h.Id == id) || h.Address == address);
            History.Insert(0, new HistoryEntry { Id = id, Name = name, Address = address, When = DateTime.UtcNow });
            if (History.Count > 30) History = History.Take(30).ToList();
        }

        public static string FilePath()
        {
            var dir = GameInstall.IsWindows
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Day8")
                : Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is string x && x.Length > 0 ? x
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "day8");
            return Path.Combine(dir, "launcher.json");
        }

        public static LauncherSettings Load()
        {
            try
            {
                var p = FilePath();
                if (File.Exists(p)) return JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(p)) ?? new LauncherSettings();
            }
            catch { }
            return new LauncherSettings();
        }

        public void Save()
        {
            var p = FilePath();
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }

        public void RememberDirect(string address)
        {
            RecentDirect.Remove(address);
            RecentDirect.Insert(0, address);
            if (RecentDirect.Count > 8) RecentDirect = RecentDirect.Take(8).ToList();
        }

        /// <summary>Detection with the user's overrides applied.</summary>
        public GameInstall Detect()
        {
            var g = SteamLocator.Find(string.IsNullOrWhiteSpace(SteamRootOverride) ? null : SteamRootOverride);
            if (!string.IsNullOrWhiteSpace(GameDirOverride))
            {
                var exe = Path.Combine(GameDirOverride, "7DaysToDie.exe");
                if (File.Exists(exe))
                {
                    g.GameDir = GameDirOverride; g.GameExe = exe;
                    g.Problems.RemoveAll(p => p.Contains("not installed through Steam"));
                    if (g.CompatDataPath == null && g.SteamRoot != null) g.CompatDataPath = Path.Combine(g.SteamRoot, "steamapps", "compatdata", SteamLocator.AppId);
                }
                else g.Problems.Add($"The 7 Days to Die folder chosen in Settings has no 7DaysToDie.exe ({GameDirOverride}). Choose the folder the game is in, or empty the field so the launcher finds the game itself.");
            }
            if (!GameInstall.IsWindows && !string.IsNullOrWhiteSpace(ProtonOverride))
            {
                if (File.Exists(ProtonOverride)) { g.ProtonPath = ProtonOverride; g.ProtonName = Path.GetFileName(Path.GetDirectoryName(ProtonOverride)); g.Problems.RemoveAll(p => p.StartsWith("Proton was not found")); }
                else g.Problems.Add($"The Proton chosen in Settings is not there any more ({ProtonOverride}). Choose another one in Settings, or \"Same as Steam\".");
            }
            if (!GameInstall.IsWindows && g.GameExe != null && !g.PrefixReady && !g.Problems.Contains(GameInstall.PrefixProblem)) g.Problems.Add(GameInstall.PrefixProblem);
            return g;
        }
    }
}
