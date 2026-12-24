using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Day8.Launcher
{
    /// <summary>A saved singleplayer game in the Day8 profile.</summary>
    public sealed class LocalSave
    {
        public string World, Game, Dir;
        public DateTime LastPlayed;
        public override string ToString() => $"{Game} ({World})";
    }

    /// <summary>What the player chose for a singleplayer start.</summary>
    public sealed class LocalServerOptions
    {
        /// <summary>GameWorld: a world folder of the game (Navezgane, Pregen...), a generated world, or "RWG".</summary>
        public string World = "Navezgane";
        /// <summary>GameName: the save; an existing one is continued.</summary>
        public string GameName = "Day8";
        /// <summary>For RWG: the seed and the size (6144, 8192, 10240).</summary>
        public string WorldGenSeed, WorldGenSize;
        /// <summary>Resources the local server ensures, in order (names or [categories]).</summary>
        public List<string> Ensure = new List<string>();
        /// <summary>A fixed game port; 0 = the first free one from <see cref="LocalServer.FirstPort"/>.</summary>
        public int Port;
        /// <summary>Extra game settings by the game's own names (difficulty and the like); they go in day8.cfg as gamepref_ lines.</summary>
        public Dictionary<string, string> Settings = new Dictionary<string, string>();
        /// <summary>Lines for resources in day8.cfg, such as d8-world.Settings from the world generator.</summary>
        public List<string> ResourceLines = new List<string>();
    }

    /// <summary>The running local server (singleplayer/server.json).</summary>
    public sealed class LocalServerState
    {
        public int Pid { get; set; }
        public int Port { get; set; }
        public int ContentPort { get; set; }
        public int TelnetPort { get; set; }
        public string World { get; set; }
        public string Game { get; set; }
        public DateTime Started { get; set; }
        public string Log { get; set; }
        public string Method { get; set; }
        public string Unit { get; set; }
        public string Day8Core { get; set; }
        /// <summary>The ensure lines it started with.</summary>
        public List<string> Ensure { get; set; } = new List<string>();
    }

    /// <summary>
    /// Singleplayer through the launcher (day8-core docs/SINGLEPLAYER_AND_LEGACY_MODS.md, section 1): a Day8 server on this
    /// PC, started from the Day8 profile's game folder, with its saves, resources and settings in the Day8 profile. The
    /// game joins it like any Day8 server: content sync, NUI, live restarts, everything the same.
    /// </summary>
    public static class LocalServer
    {
        public const int FirstPort = 26920;
        public const string ServerName = "Day8 Singleplayer";
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        private static readonly Regex GameNameRx = new Regex(@"^[A-Za-z0-9._\- ]{1,64}$");

        public static string Dir() => Path.Combine(Day8Profile.DataDir(), "singleplayer");
        public static string ResourcesDir() => Path.Combine(Dir(), "resources");
        /// <summary>Where converted mods go: a category, so the server ensures them with one line.</summary>
        public static string LegacyResourcesDir() => Path.Combine(ResourcesDir(), "[legacy]");
        /// <summary>The local server's user data folder: Saves, GeneratedWorlds, serveradmin.xml.</summary>
        public static string UserDataDir() => Path.Combine(Dir(), "userdata");
        /// <summary>The game's user data folder for Day8 singleplayer: settings (prefs.cfg), profiles, the map per server.</summary>
        public static string ProfileDir() => Path.Combine(Day8Profile.DataDir(), "profile");
        public static string LogDir() => Path.Combine(Dir(), "logs");
        public static string ConfigPath() => Path.Combine(Dir(), "serverconfig.xml");
        public static string Day8CfgPath() => Path.Combine(Dir(), "day8.cfg");
        /// <summary>The player's own lines for day8.cfg (day8_map, day8_downed, gamepref_…): read after the launcher's and never written over.</summary>
        public const string OwnCfgName = "my-day8.cfg";
        public static string OwnCfgPath() => Path.Combine(Dir(), OwnCfgName);

        /// <summary>The first text of <see cref="OwnCfgName"/>, made once when it is not there.</summary>
        public const string OwnCfgTemplate =
            "# Your own lines for the singleplayer server: read after day8.cfg (which the launcher writes again at every start),\n" +
            "# so a setting here wins. The launcher never changes this file. A line starting with # does nothing. Examples:\n" +
            "#   day8_downed true            lie downed instead of dying\n" +
            "#   gamepref_GameDifficulty 3   the game's own settings, by the game's names\n" +
            "#   ensure my-resource          start a resource also when it is switched off in the launcher\n";
        public static string StatePath() => Path.Combine(Dir(), "server.json");
        /// <summary>Resources the player switched off in the launcher (one name per line); everything else is ensured.</summary>
        public static string OffListPath() => Path.Combine(Dir(), "resources-off.txt");

        public static bool ValidGameName(string n) => n != null && GameNameRx.IsMatch(n) && n.Trim() == n;

        // ------------------------------------------------------------------ worlds and saves

        /// <summary>Worlds a new game can use: the game's own (Data/Worlds) and the ones generated in the Day8 profile.</summary>
        public static List<string> Worlds(GameInstall g)
        {
            var list = new List<string>();
            void Add(string dir)
            {
                if (!Directory.Exists(dir)) return;
                foreach (var d in Directory.GetDirectories(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    var n = Path.GetFileName(d);
                    if (n.Equals("Empty", StringComparison.OrdinalIgnoreCase) || n.Equals("Playtesting", StringComparison.OrdinalIgnoreCase)) continue;
                    if (File.Exists(Path.Combine(d, "map_info.xml")) && !list.Contains(n, StringComparer.OrdinalIgnoreCase)) list.Add(n);
                }
            }
            if (g?.GameDir != null) Add(Path.Combine(g.GameDir, "Data", "Worlds"));
            Add(Path.Combine(UserDataDir(), "GeneratedWorlds"));
            // Navezgane first: the game's own story map.
            list.Sort((a, b) => a == "Navezgane" ? -1 : b == "Navezgane" ? 1 : string.Compare(a, b, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        /// <summary>Saved games in the Day8 profile, newest first.</summary>
        public static List<LocalSave> Saves()
        {
            var list = new List<LocalSave>();
            var saves = Path.Combine(UserDataDir(), "Saves");
            if (!Directory.Exists(saves)) return list;
            foreach (var w in Directory.GetDirectories(saves))
                foreach (var gdir in Directory.GetDirectories(w))
                {
                    var main = Path.Combine(gdir, "main.ttw");
                    if (!File.Exists(main)) continue;
                    var last = Directory.GetFiles(gdir, "*", SearchOption.TopDirectoryOnly).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(File.GetLastWriteTimeUtc(main)).Max();
                    list.Add(new LocalSave { World = Path.GetFileName(w), Game = Path.GetFileName(gdir), Dir = gdir, LastPlayed = last });
                }
            return list.OrderByDescending(s => s.LastPlayed).ToList();
        }

        // ------------------------------------------------------------------ resources

        /// <summary>Resources in the singleplayer resources folder (also inside [category] folders), with their on/off state.</summary>
        public static List<(string name, string dir, bool on, bool converted)> Resources()
        {
            var off = OffList();
            var list = new List<(string, string, bool, bool)>();
            void Walk(string dir)
            {
                if (!Directory.Exists(dir)) return;
                foreach (var d in Directory.GetDirectories(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    var n = Path.GetFileName(d);
                    if (n.EndsWith(".converting")) continue;
                    if (n.StartsWith("[") && n.EndsWith("]")) { Walk(d); continue; }
                    if (File.Exists(Path.Combine(d, "resource.lua")) || File.Exists(Path.Combine(d, "manifest.lua")))
                        list.Add((n, d, !off.Contains(n), LegacyConverter.IsOwnConversion(d)));
                }
            }
            Walk(ResourcesDir());
            return list;
        }

        /// <summary>
        /// What sits in the resources folder but is no resource, and why: a resource.lua.txt (Windows hides the .txt),
        /// a resource one folder too deep, a game mod, a zip that was not unpacked. Shown on the Singleplayer page.
        /// </summary>
        public static List<(string name, string why)> NotResources()
        {
            var list = new List<(string, string)>();
            var root = ResourcesDir();
            string Rel(string p) => Path.GetRelativePath(root, p).Replace('\\', '/');
            void Walk(string dir)
            {
                if (!Directory.Exists(dir)) return;
                foreach (var d in Directory.GetDirectories(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    var n = Path.GetFileName(d);
                    if (n.EndsWith(".converting") || n.StartsWith(".")) continue;
                    if (n.StartsWith("[") && n.EndsWith("]")) { Walk(d); continue; }
                    if (File.Exists(Path.Combine(d, "resource.lua")) || File.Exists(Path.Combine(d, "manifest.lua"))) continue;
                    string why;
                    if (File.Exists(Path.Combine(d, "resource.lua.txt")))
                        why = "its file is named resource.lua.txt (Windows hides the .txt): rename it to resource.lua";
                    else if (Directory.GetDirectories(d).Any(s => File.Exists(Path.Combine(s, "resource.lua"))))
                        why = "the resource is one folder deeper: move that inner folder into the resources folder";
                    else if (File.Exists(Path.Combine(d, "ModInfo.xml")))
                        why = "this is a game mod, not a Day8 resource: convert it under Your mods";
                    else
                        why = "there is no resource.lua in it";
                    list.Add((Rel(d), why));
                }
                foreach (var f in Directory.GetFiles(dir, "*.zip").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    list.Add((Rel(f), "a zip file: unpack it, so its folder sits in the resources folder"));
            }
            Walk(root);
            return list;
        }

        public static HashSet<string> OffList()
        {
            try { return File.Exists(OffListPath()) ? new HashSet<string>(File.ReadAllLines(OffListPath()).Select(l => l.Trim()).Where(l => l.Length > 0), StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
            catch { return new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
        }

        public static void SetResourceOn(string name, bool on)
        {
            var off = OffList();
            if (on) off.Remove(name); else off.Add(name);
            Directory.CreateDirectory(Dir());
            File.WriteAllLines(OffListPath(), off.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        }

        // ------------------------------------------------------------------ configuration (pure, tested)

        /// <summary>
        /// Settings the game reads before Day8 starts (its launch settings, and TerminalWindowEnabled in GameManager.Awake):
        /// they only work in the config file the start command names, so they stay in the stub instead of day8.cfg.
        /// </summary>
        public static readonly HashSet<string> ConfigFileOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TerminalWindowEnabled", "SkipNewsScreen", "UserDataFolder", "PlayerPrefsFile", "AllowCrossplay", "MapChunkDatabase",
            "LoadSaveGame", "AllowJoinConfigModded", "MaxWorldSizeHost", "MaxWorldSizeClient", "SessionInvite", "EnableProps",
            "GameCoreSaveStorageProvider", "GameCoreBlobCache", "GameCoreBlobCacheProactive", "GameCoreBlobOperationQueueMaxTotalSize",
            "RunAutomation", "SubmissionOverride",
        };

        /// <summary>
        /// The local server's game settings by the game's own names: the game's own serverconfig.xml (the values of the
        /// installed version, such as its gameplay preset) with the singleplayer values set. <paramref name="template"/> is
        /// the game's serverconfig.xml text, or null. UserDataFolder (the command line sets it) and EACEnabled (Day8 always
        /// switches it off) are left out.
        /// </summary>
        public static List<KeyValuePair<string, string>> GameSettings(string template, LocalServerOptions o, int port, int telnetPort)
        {
            var list = new List<KeyValuePair<string, string>>();
            void Set(string name, string value)
            {
                var i = list.FindIndex(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase));
                if (i >= 0) list[i] = new KeyValuePair<string, string>(list[i].Key, value);
                else list.Add(new KeyValuePair<string, string>(name, value));
            }
            XDocument doc;
            try { doc = template != null ? XDocument.Parse(template) : null; } catch { doc = null; }
            foreach (var p in doc?.Root?.Elements("property") ?? Enumerable.Empty<XElement>())
            {
                var name = ((string)p.Attribute("name") ?? "").Trim();
                if (name.Length > 0) Set(name, (string)p.Attribute("value") ?? "");
            }
            Set("ServerName", ServerName);
            Set("ServerDescription", "Singleplayer world of the Day8 Launcher");
            Set("ServerPort", port.ToString());
            Set("ServerVisibility", "0");                    // not in any server list
            Set("ServerPassword", "");
            Set("ServerMaxPlayerCount", "1");
            Set("ServerReservedSlots", "0");
            Set("ServerAdminSlots", "0");
            Set("ServerDisabledNetworkProtocols", "SteamNetworking");
            Set("ServerAllowCrossplay", "false");
            Set("WebDashboardEnabled", "false");
            Set("EnableMapRendering", "false");
            Set("TelnetEnabled", "true");                    // the launcher stops the server with "shutdown"
            Set("TelnetPort", telnetPort.ToString());
            Set("TelnetPassword", "");                       // no password: the game listens on 127.0.0.1 only
            Set("TerminalWindowEnabled", "false");
            Set("PersistentPlayerProfiles", "false");
            Set("GameWorld", o.World);
            Set("GameName", o.GameName);
            if (o.World == "RWG")
            {
                Set("WorldGenSeed", string.IsNullOrWhiteSpace(o.WorldGenSeed) ? o.GameName : o.WorldGenSeed);
                Set("WorldGenSize", string.IsNullOrWhiteSpace(o.WorldGenSize) ? "6144" : o.WorldGenSize);
            }
            foreach (var kv in o.Settings) Set(kv.Key, kv.Value);
            list.RemoveAll(kv => kv.Key.Equals("UserDataFolder", StringComparison.OrdinalIgnoreCase) || kv.Key.Equals("EACEnabled", StringComparison.OrdinalIgnoreCase));
            return list;
        }

        /// <summary>
        /// serverconfig.xml for the local server: a stub, as Day8 keeps a server's settings in day8.cfg. The game's start
        /// command needs the file; it only holds what the game reads before Day8 starts (<see cref="ConfigFileOnly"/>).
        /// </summary>
        public static string ServerConfigXml(IEnumerable<KeyValuePair<string, string>> settings)
        {
            var root = new XElement("ServerSettings", new XAttribute("day8", "stub"));
            foreach (var kv in settings.Where(kv => ConfigFileOnly.Contains(kv.Key)))
                root.Add(new XElement("property", new XAttribute("name", kv.Key), new XAttribute("value", kv.Value ?? "")));
            return "<?xml version=\"1.0\"?>\n<!-- Written by the Day8 Launcher before every singleplayer start: the settings are in day8.cfg. -->\n" + root.ToString() + "\n";
        }

        /// <summary>The local server's serverconfig.xml as before (template plus singleplayer values), now a stub plus day8.cfg settings.</summary>
        public static string ServerConfigXml(string template, LocalServerOptions o, int port, int telnetPort) =>
            ServerConfigXml(GameSettings(template, o, port, telnetPort));

        private static string Quote(string value)
        {
            value = (value ?? "").Replace("\r", " ").Replace("\n", " ").Replace('"', '\'');
            return value.Length == 0 || value.Any(char.IsWhiteSpace) || value.Contains("#") || value.Contains("//") ? "\"" + value + "\"" : value;
        }

        /// <summary>Settings of the own world that the player's own lines cannot change, by both names they have in day8.cfg (either one counts).</summary>
        private static readonly (string pref, string setting)[] Held =
        {
            ("ServerVisibility", "sv_visibility"), ("ServerPort", "sv_port"), ("ServerPassword", "sv_password"), ("TelnetEnabled", "telnet_enabled"),
            ("TelnetPort", "telnet_port"), ("TelnetPassword", "telnet_password"), ("GameWorld", "world"), ("GameName", "game_name"),
        };

        /// <summary>
        /// day8.cfg of the local server: Day8's own lines, the game settings (<paramref name="gameSettings"/>, as
        /// gamepref_ lines; those of <see cref="ConfigFileOnly"/> stay in the stub) and the resources to ensure.
        /// </summary>
        public static string Day8Cfg(IEnumerable<string> ensure, IEnumerable<KeyValuePair<string, string>> gameSettings = null, IEnumerable<string> resourceLines = null)
        {
            var sb = new StringBuilder();
            sb.Append("# Written by the Day8 Launcher before every singleplayer start; changes here are replaced.\n");
            sb.Append("# Your own settings go in ").Append(OwnCfgName).Append(" next to this file: read after these lines, never replaced.\n");
            sb.Append("# Put resources in the resources folder next to this file; switch them on or off in the launcher.\n");
            sb.Append("sv_hostname \"").Append(ServerName).Append("\"\n");
            sb.Append("sv_listed false\n");
            sb.Append("day8_singleplayer true\n");
            // Normal 7 Days to Die (zombies, loot, traders); a resource can still set its own game mode.
            sb.Append("day8_gameMode vanilla\n");
            sb.Append("day8_version off\n");
            sb.Append("day8_syncMods false\n");
            sb.Append("day8_channel stable\n");
            var game = (gameSettings ?? Enumerable.Empty<KeyValuePair<string, string>>())
                .Where(kv => !ConfigFileOnly.Contains(kv.Key) && !kv.Key.Equals("ServerName", StringComparison.OrdinalIgnoreCase)).ToList();
            if (game.Count > 0)
            {
                sb.Append("# The game's settings: its own serverconfig.xml with the singleplayer values (by the game's own names)\n");
                foreach (var kv in game) sb.Append("gamepref_").Append(kv.Key).Append(' ').Append(Quote(kv.Value)).Append('\n');
            }
            foreach (var e in ensure ?? Enumerable.Empty<string>()) sb.Append("ensure ").Append(e).Append('\n');
            // Settings of resources for this start (the world generator's d8-world.Settings); the player's own lines below still win.
            foreach (var l in resourceLines ?? Enumerable.Empty<string>()) sb.Append(l).Append('\n');
            // The player's own lines come last, so they win; only what makes it a server for one player stays as it is.
            sb.Append("# Your own lines (kept at every start): ").Append(OwnCfgName).Append('\n');
            sb.Append("exec_if_exists ").Append(OwnCfgName).Append('\n');
            // Day8Core reads this one by itself after everything, unless it was read before: here nothing in it can win from the lines below.
            sb.Append("exec_if_exists day8.secrets.cfg\n");
            sb.Append("# What the launcher counts on: the world you chose, reachable from this PC only.\n");
            foreach (var (pref, setting) in Held)
            {
                var value = pref == "ServerVisibility" ? "0" : game.Where(kv => kv.Key.Equals(pref, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Value).LastOrDefault();
                if (value == null) continue;
                sb.Append(setting).Append(' ').Append(Quote(value)).Append('\n');
                sb.Append("gamepref_").Append(pref).Append(' ').Append(Quote(value)).Append('\n');
            }
            sb.Append("sv_listed false\n");
            sb.Append("day8_singleplayer true\n");
            return sb.ToString();
        }

        /// <summary>The resources the local server ensures: every resource in the folder that is not switched off, in folder order.</summary>
        public static List<string> EnsureList() => Resources().Where(r => r.on).Select(r => r.name).ToList();

        /// <summary>The game's command line for the local server (without the program itself).</summary>
        public static List<string> ServerArguments(string logFile, string configFile, string userDataDir) => new List<string>
        {
            "-logfile", GameStarter.GamePath(logFile),
            "-quit", "-batchmode", "-nographics",
            "-configfile=" + GameStarter.GamePath(configFile),
            "-UserDataFolder=" + GameStarter.GamePath(userDataDir),
            "-dedicated",   // must be last (the game's own startdedicated.bat)
        };

        /// <summary>The game's arguments that put its settings and saves in the Day8 profile.</summary>
        public static List<string> ProfileArguments() => new List<string> { "-UserDataFolder=" + GameStarter.GamePath(ProfileDir()), "-PlayerPrefsFile=true" };

        // ------------------------------------------------------------------ ports

        /// <summary>The first port P (from <paramref name="first"/>, steps of 10) with P..P+3 free on UDP and P, P+1, P+9 free on TCP.</summary>
        public static (int game, int content, int telnet) PickPorts(int first = FirstPort)
        {
            for (int p = first; p < first + 400; p += 10)
            {
                if (Enumerable.Range(p, 4).All(UdpFree) && TcpFree(p) && TcpFree(p + 1) && TcpFree(p + 9))
                    return (p, p + 1, p + 9);
            }
            throw new Exception($"no free ports for the local server between {first} and {first + 400}");
        }

        private static bool TcpFree(int port)
        {
            try { var l = new TcpListener(IPAddress.Any, port); l.Start(); l.Stop(); return true; }
            catch { return false; }
        }

        private static bool UdpFree(int port)
        {
            try { using var u = new UdpClient(new IPEndPoint(IPAddress.Any, port)); return true; }
            catch { return false; }
        }

        // ------------------------------------------------------------------ running

        /// <summary>The running local server, or null (a stale server.json from a crash is removed).</summary>
        public static LocalServerState Running()
        {
            var s = ReadState();
            if (s == null) return null;
            bool alive;
            // A systemd unit knows best whether its processes still run (also when the launcher cannot see them).
            // It stays active while anything in it runs (the wineserver a game may still use, GameStarter.SharedUnitExit), so
            // after its first minutes the server's own program must be in it too.
            if (!string.IsNullOrEmpty(s.Unit)) alive = UnitActive(s.Unit) && (DateTime.UtcNow - s.Started < StartGrace || ServerInUnit(s.Unit));
            else if (GameInstall.IsWindows) alive = s.Pid > 0 && GameStarter.Alive(s.Pid);
            // Proton: the pid is the wrapper; the server itself may still run.
            else alive = (s.Pid > 0 && GameStarter.Alive(s.Pid)) || GameStarter.ServerProcesses().Any();
            if (alive) return s;
            try { File.Delete(StatePath()); } catch { }
            return null;
        }

        /// <summary>While the server is starting, Proton may not have started the game's program yet: the unit alone counts.</summary>
        public static readonly TimeSpan StartGrace = TimeSpan.FromMinutes(3);

        /// <summary>The pids in a systemd user unit (cgroup v2), or null when that cannot be read.</summary>
        internal static List<int> UnitPids(string unit)
        {
            try
            {
                var psi = new ProcessStartInfo("systemctl") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var a in new[] { "--user", "show", "-p", "ControlGroup", "--value", unit }) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                var cg = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit(5000);
                if (cg.Length == 0) return null;
                var procs = "/sys/fs/cgroup" + cg + "/cgroup.procs";
                if (!File.Exists(procs)) return null;
                return File.ReadAllLines(procs).Select(l => int.TryParse(l.Trim(), out var n) ? n : 0).Where(n => n > 0).ToList();
            }
            catch { return null; }
        }

        /// <summary>True when the game's server program (7DaysToDie.exe -dedicated) runs in the unit; when the unit cannot be read, anywhere.</summary>
        private static bool ServerInUnit(string unit)
        {
            var pids = UnitPids(unit);
            if (pids == null) return GameStarter.ServerProcesses().Any();
            return pids.Any(pid => GameStarter.ArgvOf(pid) is string[] argv && IsServerProgram(argv));
        }

        internal static bool IsServerProgram(string[] argv) =>
            argv.Length > 0 && argv[0].EndsWith("7DaysToDie.exe", StringComparison.OrdinalIgnoreCase) && GameStarter.IsServerArgs(argv);

        /// <summary>
        /// Of the processes in the server's unit, those that are the server's own: its Proton (the unit's main program), Proton's
        /// steam.exe for it and the game's server program. Never the prefix's wineserver or its services (winedevice, explorer,
        /// services, plugplay, rpcss, ...): a running game shares them, and they end by themselves after the last program.
        /// </summary>
        public static List<int> ServerOwn(IEnumerable<(int pid, string[] argv)> procs, int mainPid) =>
            procs.Where(p => p.pid == mainPid
                             || (p.argv != null && p.argv.Length > 0 && (IsServerProgram(p.argv)
                                 || p.argv[0].EndsWith("\\steam.exe", StringComparison.OrdinalIgnoreCase) || p.argv[0].EndsWith("/steam.exe", StringComparison.OrdinalIgnoreCase)
                                 || p.argv.Any(a => a.EndsWith("/proton")) && p.argv.Contains("run"))))
                 .Select(p => p.pid).Distinct().ToList();

        /// <summary>True while the systemd user unit runs. When systemd cannot be asked: true (never stop a server on a guess).</summary>
        private static bool UnitActive(string unit)
        {
            try
            {
                var psi = new ProcessStartInfo("systemctl") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var a in new[] { "--user", "is-active", unit }) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                var o = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit(5000);
                return o == "active" || o == "activating" || o == "reloading" || o == "deactivating";
            }
            catch { return true; }
        }

        /// <summary>Windows: the pid of the local server, so it does not count as "the game is already running".</summary>
        public static int KnownServerPid() => ReadState()?.Pid ?? 0;

        private static LocalServerState ReadState()
        {
            try { return File.Exists(StatePath()) ? JsonSerializer.Deserialize<LocalServerState>(File.ReadAllText(StatePath())) : null; }
            catch { return null; }
        }

        /// <summary>
        /// Writes day8.cfg (every setting) and the serverconfig.xml stub and starts the local server detached. <paramref name="shadow"/> is the Day8
        /// profile's game folder (Day8Profile.Prepare): the server loads the same Day8Core as the game.
        /// </summary>
        public static LocalServerState Start(GameInstall real, GameInstall shadow, LocalServerOptions o, string day8CoreVersion)
        {
            if (!ValidGameName(o.GameName)) throw new Exception("a game name may have letters, digits, spaces, dots, dashes and underscores");
            Directory.CreateDirectory(Dir());
            Directory.CreateDirectory(ResourcesDir());
            Directory.CreateDirectory(UserDataDir());
            Directory.CreateDirectory(LogDir());
            var (port, content, telnet) = o.Port > 0 ? (o.Port, o.Port + 1, o.Port + 9) : PickPorts();
            string template = null;
            try { var t = Path.Combine(real.GameDir, "serverconfig.xml"); if (File.Exists(t)) template = File.ReadAllText(t); } catch { }
            // Day8 keeps a server's settings in day8.cfg: serverconfig.xml is only the stub the start command needs
            var settings = GameSettings(template, o, port, telnet);
            File.WriteAllText(ConfigPath(), ServerConfigXml(settings));
            File.WriteAllText(Day8CfgPath(), Day8Cfg(o.Ensure, settings, o.ResourceLines));
            try { if (!File.Exists(OwnCfgPath())) File.WriteAllText(OwnCfgPath(), OwnCfgTemplate); } catch { }   // a place the player finds
            foreach (var old in Directory.GetFiles(LogDir(), "server-*.log").OrderByDescending(f => f).Skip(9)) { try { File.Delete(old); } catch { } }
            var log = Path.Combine(LogDir(), $"server-{DateTime.Now:yyyyMMdd-HHmmss}.log");

            var env = new Dictionary<string, string>
            {
                ["SteamAppId"] = SteamLocator.AppId,
                ["SteamGameId"] = SteamLocator.AppId,
                // Day8Core: resources/ here, day8.cfg and day8data/ next to it (as the game sees the path).
                ["DAY8_RESOURCES"] = GameStarter.GamePath(ResourcesDir()),
            };
            var args = ServerArguments(log, ConfigPath(), UserDataDir());
            string file;
            if (GameInstall.IsWindows) file = shadow.GameExe;
            else
            {
                if (shadow.ProtonPath == null) throw new InvalidOperationException("Proton was not found");
                file = shadow.ProtonPath;
                args.InsertRange(0, new[] { "run", shadow.GameExe });
                env["STEAM_COMPAT_DATA_PATH"] = shadow.CompatDataPath;
                env["STEAM_COMPAT_CLIENT_INSTALL_PATH"] = shadow.SteamRoot;
            }
            var r = GameStarter.StartProcess(shadow, file, args, env, Path.Combine(LogDir(), "server-start.log"), "day8-local-server", "day8-launcher singleplayer server", ownEnvironment: true, background: true);
            var state = new LocalServerState
            {
                Pid = r.Pid, Port = port, ContentPort = content, TelnetPort = telnet, World = o.World, Game = o.GameName,
                Started = DateTime.UtcNow, Log = log, Method = r.Method, Unit = r.Unit, Day8Core = day8CoreVersion, Ensure = new List<string>(o.Ensure),
            };
            File.WriteAllText(StatePath(), JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
            LauncherLog.Write($"singleplayer: server started ({r.Method}, pid {r.Pid}), port {port}, world {o.World}/{o.GameName}, log {log}");
            return state;
        }

        /// <summary>
        /// A running server can be joined again as it is when it runs the same game, resources and Day8Core (the player
        /// quit and plays on within the idle time); anything else means a restart.
        /// </summary>
        public static bool CanReuse(LocalServerState s, LocalServerOptions o, string day8CoreVersion) =>
            s != null && string.Equals(s.World, o.World, StringComparison.OrdinalIgnoreCase) && string.Equals(s.Game, o.GameName, StringComparison.OrdinalIgnoreCase)
            && s.Day8Core == day8CoreVersion && !OwnCfgChangedSince(s.Started) && (s.Ensure ?? new List<string>()).SequenceEqual(o.Ensure ?? new List<string>(), StringComparer.OrdinalIgnoreCase);

        /// <summary>The player changed their own lines after this moment: only a new start reads them.</summary>
        private static bool OwnCfgChangedSince(DateTime utc)
        {
            try { return File.Exists(OwnCfgPath()) && File.GetLastWriteTimeUtc(OwnCfgPath()) > utc; } catch { return false; }
        }

        /// <summary>The server as a Day8 server entry, for the content sync and the join.</summary>
        public static Day8Server AsServer(LocalServerState s) => new Day8Server
        {
            Id = "local", Name = ServerName, Ip = "127.0.0.1", Port = s.Port, Day8Version = s.Day8Core,
            ContentUrl = $"http://127.0.0.1:{s.ContentPort}/day8/", World = s.World, LocalRoot = Dir(),
        };

        /// <summary>How often <see cref="WaitReady"/> asks the starting server, per 2 seconds.</summary>
        public const int ReadyChecksPer2s = 4;

        /// <summary>
        /// Waits until the server's content manifest answers: Day8Core serves it once the world is loaded and the resources
        /// have started. <paramref name="stage"/> gets the server log's latest step. False (with a reason) when the server
        /// stopped or the time ran out.
        /// </summary>
        public static async Task<(bool ok, string why)> WaitReady(LocalServerState s, TimeSpan timeout, Action<string> stage = null, CancellationToken ct = default)
        {
            var until = DateTime.UtcNow + timeout;
            var url = $"http://127.0.0.1:{s.ContentPort}/day8/manifest.json";
            string last = null;
            var gone = 0;
            while (DateTime.UtcNow < until)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
                    if ((int)resp.StatusCode == 200) return (true, null);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { }
                // The log's tail once per round, for both the step and a fatal line.
                var tail = Tail(s.Log, 400);
                var step = Stage(tail);
                if (step != null && step != last) { last = step; stage?.Invoke(step); }
                var fatal = Fatal(tail);
                if (fatal != null) return (false, fatal);
                gone = Running() == null ? gone + 1 : 0;
                if (gone >= 3 * ReadyChecksPer2s) return (false, "the server stopped while starting" + (last != null ? $" (last step: {last})" : ""));
                // Asked four times in 2 s: the game starts within half a second of the server being ready (it was 2 s, 1 s lost on average).
                await Task.Delay(2000 / ReadyChecksPer2s, ct).ConfigureAwait(false);
            }
            return (false, $"the server was not ready after {timeout.TotalMinutes:0} minutes" + (last != null ? $" (last step: {last})" : ""));
        }

        /// <summary>The latest recognisable step in the server log, in words for the player.</summary>
        public static string Stage(string log) => Stage(Tail(log, 400));

        /// <summary><see cref="Stage(string)"/> for log lines already read.</summary>
        public static string Stage(List<string> lines)
        {
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var l = lines[i];
                if (l.Contains("StartGame done")) return "the world is ready";
                if (l.Contains("[Day8] content")) return "Day8 resources";
                if (l.Contains("WorldGenerator") || l.Contains("RWG")) return "generating the world (this takes several minutes the first time)";
                if (l.Contains("Loading world") || l.Contains("World.Load")) return "loading the world";
                if (l.Contains("[MODS]")) return "loading Day8";
                if (l.Contains("Loading config") || l.Contains("XML loader")) return "reading the game's configuration";
            }
            return lines.Count > 0 && lines.Count < 120 ? "starting" : null;
        }

        /// <summary>A line that means the server will not come up (a port taken, a bad config), or null.</summary>
        public static string Fatal(string log) => Fatal(Tail(log, 400));

        /// <summary><see cref="Fatal(string)"/> for log lines already read.</summary>
        public static string Fatal(List<string> lines)
        {
            foreach (var l in lines)
            {
                if (l.Contains("No server config file loaded")) return "the server could not read its configuration";
                if (l.Contains("GameName is empty or contains invalid characters")) return "the game name has characters the game does not allow";
                if (l.Contains("Address already in use") || l.Contains("Only one usage of each socket address")) return "a port of the local server is in use by another program";
            }
            return null;
        }

        /// <summary>
        /// Stops the local server: "shutdown" over its telnet port (the game saves and quits), then waits; the process is
        /// killed only when it has not ended after <paramref name="grace"/>.
        /// </summary>
        public static async Task<bool> StopAsync(LocalServerState s, TimeSpan grace, Action<string> status = null)
        {
            if (s == null) return true;
            status?.Invoke("Saving and stopping the singleplayer server…");
            try
            {
                using var tcp = new TcpClient();
                var connect = tcp.ConnectAsync("127.0.0.1", s.TelnetPort);
                if (await Task.WhenAny(connect, Task.Delay(3000)).ConfigureAwait(false) == connect && tcp.Connected)
                {
                    var stream = tcp.GetStream();
                    // Read the greeting first, and the answer after: a connection closed with unread data is reset, and the
                    // server can then drop the command before it ran.
                    await ReadFor(stream, 1500, null).ConfigureAwait(false);
                    var cmd = Encoding.ASCII.GetBytes("shutdown\r\n");
                    await stream.WriteAsync(cmd, 0, cmd.Length).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                    var answer = await ReadFor(stream, 5000, "Shutting server down").ConfigureAwait(false);
                    LauncherLog.Write("singleplayer: shutdown sent to the local server" + (answer.Contains("Shutting server down") ? " (it is shutting down)" : ""));
                    try { tcp.Client.Shutdown(SocketShutdown.Send); } catch { }
                }
            }
            catch (Exception e) { LauncherLog.Write("singleplayer: telnet shutdown failed: " + e.Message); }
            var until = DateTime.UtcNow + grace;
            while (DateTime.UtcNow < until)
            {
                if (Running() == null) return true;
                await Task.Delay(1000).ConfigureAwait(false);
            }
            status?.Invoke("The singleplayer server does not stop by itself; ending it…");
            Kill(s);
            await Task.Delay(2000).ConfigureAwait(false);
            return Running() == null;
        }

        /// <summary>Reads what arrives for up to <paramref name="ms"/> milliseconds, or until <paramref name="until"/> was seen.</summary>
        private static async Task<string> ReadFor(NetworkStream stream, int ms, string until)
        {
            var sb = new StringBuilder();
            var buf = new byte[4096];
            using var cts = new CancellationTokenSource(ms);
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var n = await stream.ReadAsync(buf, 0, buf.Length, cts.Token).ConfigureAwait(false);
                    if (n <= 0) break;
                    sb.Append(Encoding.UTF8.GetString(buf, 0, n));
                    if (until != null && sb.ToString().Contains(until)) break;
                }
            }
            catch { }
            return sb.ToString();
        }

        /// <summary>Ends the server process (and on Linux its Proton unit or process group).</summary>
        public static void Kill(LocalServerState s)
        {
            LauncherLog.Write($"singleplayer: killing the local server (pid {s.Pid}, {s.Method})");
            try
            {
                if (GameInstall.IsWindows) { try { Process.GetProcessById(s.Pid).Kill(true); } catch { } }
                else if (!string.IsNullOrEmpty(s.Unit))
                {
                    // A game that still runs uses the prefix's wineserver, which lives in this unit: then only the server's own
                    // programs end (a stop of the unit would end the game with it). No game: the whole unit, as before.
                    if (GameStarter.GameProcesses().Any() && UnitPids(s.Unit) is List<int> pids) KillOwn(s.Unit, pids);
                    else Run("systemctl", "--user", "stop", s.Unit);
                }
                else
                {
                    if (s.Pid > 0) Run("kill", "-TERM", "-" + s.Pid);
                    foreach (var pid in GameStarter.ServerProcesses()) Run("kill", "-TERM", pid.ToString());
                }
            }
            catch (Exception e) { LauncherLog.Write("singleplayer: kill failed: " + e.Message); }
            try { File.Delete(StatePath()); } catch { }
        }

        private static void KillOwn(string unit, List<int> pids)
        {
            var main = 0;
            try
            {
                var psi = new ProcessStartInfo("systemctl") { UseShellExecute = false, RedirectStandardOutput = true };
                foreach (var a in new[] { "--user", "show", "-p", "MainPID", "--value", unit }) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                int.TryParse(p.StandardOutput.ReadToEnd().Trim(), out main);
                p.WaitForExit(3000);
            }
            catch { }
            var own = ServerOwn(pids.Select(pid => (pid, GameStarter.ArgvOf(pid))), main);
            LauncherLog.Write($"singleplayer: a game still runs: ending only the server's own {own.Count} process(es) in {unit}, not the wineserver the game shares");
            foreach (var pid in own) Run("kill", "-TERM", pid.ToString());
            for (int i = 0; i < 20 && own.Any(GameStarter.Alive); i++) Thread.Sleep(500);
            foreach (var pid in own.Where(GameStarter.Alive)) Run("kill", "-KILL", pid.ToString());
        }

        private static void Run(string file, params string[] args)
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            p?.WaitForExit(10000);
        }

        public static List<string> Tail(string file, int lines)
        {
            try
            {
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return new List<string>();
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var start = Math.Max(0, fs.Length - 256 * 1024);
                fs.Seek(start, SeekOrigin.Begin);
                using var sr = new StreamReader(fs);
                var all = sr.ReadToEnd().Split('\n');
                return all.Skip(Math.Max(0, all.Length - lines)).Select(l => l.TrimEnd('\r')).ToList();
            }
            catch { return new List<string>(); }
        }
    }
}
