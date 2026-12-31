using System.Collections.Generic;
using System;
using Day8.Checks;
using System.Linq;
using System.Threading.Tasks;
using Day8.Launcher;

// day8-launcher: command-line version of the Day8 Launcher core (the window version builds on the same core).
internal static class Program
{
    /// <summary>day8-launcher nui [--download] [--channel development]: the Day8 NUI engine on this PC and on the update server.</summary>
    private static async Task<int> Nui(bool download, string channel)
    {
        var info = await NuiPackage.CheckAsync(channel);
        var here = NuiPackage.NewestInstalled();
        Console.WriteLine("Installed: " + (here ?? "none"));
        if (info == null) { Console.WriteLine("No Day8 NUI on this channel."); return 0; }
        Console.WriteLine($"On the update server: Day8 NUI {info.Version} (CEF {info.Cef}), {ContentSync.FormatSize(info.Size)} download{(info.Brotli ? $" (the Brotli package; the zip is {ContentSync.FormatSize(info.ZipSize)})" : "")}, {ContentSync.FormatSize(info.Unpacked)} on disk; " +
                          (NuiPackage.Installed(info) != null ? "installed." : $"{ContentSync.FormatSize(NuiPackage.Remaining(info))} still to download."));
        if (!download || NuiPackage.Installed(info) != null) return 0;
        var exe = await NuiPackage.EnsureAsync(info, NuiConsole());
        Console.WriteLine("Ready: " + exe);
        return 0;
    }

    /// <summary>Progress lines for Day8 NUI: every 5% of the download, the check, then every 5% of the unpacking.</summary>
    private static Action<NuiPackage.Progress> NuiConsole()
    {
        string phase = null; var last = -1;
        return p =>
        {
            if (p.Phase != phase)
            {
                phase = p.Phase; last = -1;
                if (p.Phase == "check") Console.WriteLine("  Day8 NUI is downloaded; checking it…");
            }
            var pct = (int)(p.Fraction * 100);
            if (p.Phase == "check" || pct / 5 == last / 5) return;
            last = pct;
            Console.WriteLine(p.Phase == "unpack"
                ? $"  unpacking Day8 NUI: {ContentSync.FormatSize(p.Done)} of {ContentSync.FormatSize(p.Total)} ({pct}%)"
                : $"  Day8 NUI {ContentSync.FormatSize(p.Done)} of {ContentSync.FormatSize(p.Total)} ({pct}%)");
        };
    }

    /// <summary>The server has HTML pages: make sure Day8 NUI is here (size first, progress, resumes). Null = join without pages.</summary>
    private static async Task<string> EnsureNuiWithConsole(bool skip)
    {
        if (skip) { Console.WriteLine("Joining without Day8 NUI (--no-nui): this server's HTML pages will not show."); return null; }
        NuiPackage.Info info;
        try { info = await NuiPackage.CheckAsync(); }
        catch (Exception e)
        {
            var old = NuiPackage.NewestInstalled();
            Console.WriteLine(old != null ? "Update server not reachable; using the Day8 NUI already here." : "Day8 NUI is not available (" + e.Message + "); joining without HTML pages.");
            return old;
        }
        if (info == null) { Console.WriteLine("No Day8 NUI on your launcher channel yet; joining without HTML pages."); return NuiPackage.NewestInstalled(); }
        var have = NuiPackage.Installed(info);
        if (have != null) return have;
        var left = NuiPackage.Remaining(info);
        Console.WriteLine($"This server has HTML pages: downloading Day8 NUI {info.Version} (the HTML engine, {ContentSync.FormatSize(left)}" +
                          (left < info.Size ? $" left of {ContentSync.FormatSize(info.Size)}" : "") + $", {ContentSync.FormatSize(info.Unpacked)} on disk, once for all servers). Ctrl+C stops; it resumes next time.");
        try
        {
            var exe = await NuiPackage.EnsureAsync(info, NuiConsole());
            Console.WriteLine($"Day8 NUI {info.Version} ready (licences: {NuiPackage.LicensesDir(info.Version)}).");
            return exe;
        }
        catch (Exception e)
        {
            Console.WriteLine("Day8 NUI download failed (" + e.Message + "); joining without HTML pages.");
            return NuiPackage.NewestInstalled();
        }
    }

    private static async Task<int> Main(string[] args)
    {
        if (Elevation.HandleElevatedAction(args) is int code) return code;  // single action with admin rights
        var rc = await Run(args);
        if (OwnConsoleWindow())
        {
            // Started by double-clicking in Explorer: the window would close before anyone can read it.
            if (args.Length == 0)
                Console.WriteLine("\nThis is the command-line version of the Day8 Launcher, for scripts and servers.\n" +
                                  "Looking for the normal launcher with a window? Install it from PowerShell:\n" +
                                  "  irm https://day8.steelhullstudio.nl/win/ | iex\n" +
                                  "or see https://day8.steelhullstudio.nl/launcher/?utm_source=launcher");
            Console.Write("\nPress Enter to close.");
            try { Console.ReadLine(); } catch { }
        }
        return rc;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList(uint[] list, uint count);

    /// <summary>Windows: true when this console window was opened just for us (double-click), not by a terminal.</summary>
    private static bool OwnConsoleWindow()
    {
        if (!GameInstall.IsWindows) return false;
        try { return GetConsoleProcessList(new uint[4], 4) <= 1; } catch { return false; }
    }

    private static async Task<int> Run(string[] args)
    {
        SelfUpdate.CleanupOld();
        if (args.Length > 0 && args[0] is "list" or "join")
        {
            try
            {
                var u = await SelfUpdate.CheckAsync("cli");
                if (u.Available) Console.WriteLine($"(update available: {u.Latest}, run 'day8-launcher update')");
            }
            catch { }
        }
        var cmd = args.Length > 0 ? args[0] : "help";
        try
        {
            switch (cmd)
            {
                case "info": return Info();
                case "update": return await Update();
                case "check": return await CheckVersion(args.Skip(1).FirstOrDefault(a => !a.StartsWith("--")), args.SkipWhile(a => a != "--as").Skip(1).FirstOrDefault());
                case "switch": return await Switch(args.Skip(1).FirstOrDefault(a => !a.StartsWith("--")), args.Contains("--yes"));
                case "selftest-acf": return SelfTestAcf(args.Skip(1).FirstOrDefault(), args.Skip(2).FirstOrDefault());
                case "version": Console.WriteLine($"day8-launcher {SelfUpdate.CurrentVersion()}"); return 0;
                case "nui": return await Nui(args.Contains("--download"), args.SkipWhile(a => a != "--channel").Skip(1).FirstOrDefault());
                case "sync": return await Sync(args.Skip(1).FirstOrDefault(a => !a.StartsWith("--")));
                case "password": return await PasswordCheck(args.Skip(1).FirstOrDefault(a => !a.StartsWith("--")));
                case "selftest-start": return SelfTestStart(args.Skip(1).FirstOrDefault());
                case "list": return await List(args.Contains("--no-ping"));
                case "join": return await Join(args.Skip(1).FirstOrDefault(a => !a.StartsWith("--")), args.Contains("--dry-run"), args.Contains("--force"), args.Contains("--all-mods"));
                case "mods": return Mods(args.Skip(1).FirstOrDefault(a => !a.StartsWith("--")));
                case "solo": return await Solo(args);
                case "worldgen": return await WorldGenCmd(args);
                case "convert": return Convert(args);
                case "diagnose": return Diagnose(args);
                default:
                    Console.WriteLine("day8-launcher info               what was found: Steam, 7 Days to Die, Proton\n" +
                                      "day8-launcher update             install the newest launcher  [--channel stable|development]\n" +
                                      "day8-launcher check <id>         compare your game version with a server's\n" +
                                      "day8-launcher switch <branch>    switch 7 Days to Die to a Steam branch (closes Steam)  [--yes]\n" +
                                      "day8-launcher list               Day8 servers with ping and players\n" +
                                      "day8-launcher sync <id>          download a server's files without starting the game\n" +
                                      "day8-launcher password <id>      check a server's password with the server (asks for it, or DAY8_PASSWORD)\n" +
                                      "day8-launcher join <id|ip:port>  start 7 Days to Die (no EAC) and connect  [--dry-run] [--force] [--all-mods] [--verify] [--no-nui] [--without-code-mods]\n" +
                                      "                                 a server with a password: asked for here (or DAY8_PASSWORD), checked, then the game connects with it\n" +
                                      "day8-launcher nui [--download]   the Day8 NUI HTML engine: installed version, size, download\n" +
                                      "day8-launcher mods [folder|zip]  your mods (or those in a folder or zip): Day8 resource, XML mod, or code (DLL, never loaded)\n" +
                                      "day8-launcher convert <mod|folder|zip> [--lua] [--out <resources dir>] [--check] [--replace] [--game-version 3.5]\n" +
                                      "day8-launcher solo [--name <game>] [--world <world>|RWG] [--server-only] [--dry-run]\n" +
                                      "                                 singleplayer: a Day8 server on this PC, then the game joins it\n" +
                                      "day8-launcher solo status|stop|worlds\n" +
                                      "day8-launcher diagnose [log] [--server-log <file>] [--conflicts] [--all]\n" +
                                      "                                 what went wrong in the last game (crash, mods, resources) and conflicts between your\n" +
                                      "                                 singleplayer resources, with what to do; only files on this PC are read\n" +
                                      "                                 turn an XML mod into a Day8 resource: Legacy XML (default) or Lua");
                    return cmd == "help" ? 0 : 2;
            }
        }
        catch (Exception e) { Console.Error.WriteLine("error: " + e.Message); return 1; }
    }

    private static int Info()
    {
        var g = SteamLocator.Find();
        Console.WriteLine($"Steam:          {g.SteamRoot ?? "not found"}  ({(g.SteamRunning ? "running" : "not running")})");
        Console.WriteLine($"7 Days to Die:  {g.GameDir ?? "not found"}  (build {g.BuildId ?? "?"})");
        if (!GameInstall.IsWindows) Console.WriteLine($"Proton:         {g.ProtonPath ?? "not found"}  (Steam setting: {g.ProtonName})");
        foreach (var p in g.Problems) Console.WriteLine("problem:        " + p);
        Console.WriteLine(g.Ready ? "Ready to play." : "Not ready yet.");
        return g.Ready ? 0 : 1;
    }

    private static async Task<int> List(bool noPing)
    {
        var servers = await ServerList.FetchAsync();
        if (!noPing) await ServerList.PingAll(servers);
        if (servers.Count == 0) { Console.WriteLine("No Day8 servers online right now."); return 0; }
        Console.WriteLine($"{"ID",-14}{"NAME",-34}{"PLAYERS",-9}{"PING",-7}{"LANG",-7}TAGS");
        foreach (var s in servers.OrderByDescending(s => s.Players))
            Console.WriteLine($"{s.Id,-14}{Trim(s.Name, 33),-34}{s.Players + "/" + s.MaxPlayers,-9}{(s.PingMs?.ToString() ?? "-"),-7}{s.Locale,-7}{string.Join(", ", s.Tags)}");
        return 0;
    }

    private static async Task<int> Join(string target, bool dryRun, bool force, bool allMods)
    {
        if (string.IsNullOrEmpty(target)) throw new Exception("which server? use an id from 'list' or ip:port");
        string ip; int port; Day8Server server = null;
        if (target.Contains(':'))
        {
            var parts = target.Split(':'); ip = parts[0]; port = int.Parse(parts[1]);
        }
        else
        {
            var s = (await ServerList.FetchAsync()).FirstOrDefault(x => x.Id == target) ?? throw new Exception($"no server with id {target}");
            server = s;
            ip = s.Ip; port = s.Port;
            Console.WriteLine($"Joining {s.Name} ({s.Address}), resources: {string.Join(", ", s.Resources)}");
        }
        var g = SteamLocator.Find();
        foreach (var p in g.Problems) Console.WriteLine("problem: " + p);
        if (server != null)
        {
            var vc = GameVersion.Check(g, server.GameVersion);
            if (vc.Known && !vc.Match)
            {
                Console.WriteLine($"{vc.Message}\nRun: day8-launcher switch {vc.Needed.Name} --yes   (or add --force to try anyway)");
                if (!force && !dryRun) return 3;
            }
        }
        // A server with a password: asked for and checked before anything is downloaded or started; the game gets it in a
        // file it reads once and deletes (Day8Core 0.7.209+).
        string passwordArg = null;
        if (server != null && server.Password && !dryRun)
        {
            var pw = await AskAndCheckPassword(server);
            if (pw == null) return 5;
            passwordArg = "-day8passwordfile=" + GameStarter.GamePath(ServerPassword.WriteForGame(ContentSync.ServerDir(server.Id ?? server.Address), pw));
        }
        SyncResult content = new SyncResult();
        var profileArgs = new List<string>();
        if (Day8Profile.Supported && g.GameExe != null)
        {
            // Always through the Day8 profile: its Mods folder holds only what Day8 allows (never DLL mods).
            var (coreDir, ver) = await Day8Profile.EnsureDay8Core(Console.WriteLine, server?.Day8Version, server?.Channel);
            content = server == null || dryRun ? new SyncResult() : await SyncWithConsole(server, g.GameDir, ContentSync.GameStreams(server.Day8Version, ver));
            var modDirs = new List<string>(content.ModDirs);
            if (allMods && g.GameDir != null)
                modDirs.AddRange(ModScanner.ScanModsFolder(System.IO.Path.Combine(g.GameDir, "Mods"), "game").Where(m => m.Kind == ModKind.Xml || m.Kind == ModKind.Code).Select(m => m.Dir));
            var code = new List<CodeMod>(content.CodeMods);
            code.AddRange(CodeModGuard.Check(modDirs, ModScanner.UserDataModsDir(g)));
            if (code.Count > 0)
            {
                if (!AskCodeMods(code)) { Console.WriteLine("Stopped: nothing was started."); return 4; }
                modDirs = modDirs.Where(d => !code.Any(c => c.Dir != null && System.IO.Path.GetFullPath(c.Dir) == System.IO.Path.GetFullPath(d))).ToList();
                if (code.Any(c => c.InUserData)) profileArgs.AddRange(LocalServer.ProfileArguments());
            }
            g = Day8Profile.Prepare(g, coreDir, modDirs, out var active);
            Console.WriteLine($"Day8 mod profile: {string.Join(", ", active)} (Day8Core {ver})" + (allMods ? "; your own XML mods are on." : "; your own mods stay off. Use --all-mods to load your XML mods."));
        }
        var shots = Environment.GetCommandLineArgs().Contains("--shots");
        if (Environment.GetCommandLineArgs().Contains("--vanilla")) Environment.SetEnvironmentVariable("DAY8_VANILLA_FLOW", "1");
        var loadscreen = content.Loadscreen ?? GameStarter.FindLoadscreen(content.ResourceDirs);
        var extra = (server?.UiArgs() ?? new List<string>()).Concat(content.GameArgs()).Concat(profileArgs).ToList();
        if (passwordArg != null) extra.Add(passwordArg);
        if (!dryRun)   // Day8 NUI is part of Day8: always
        {
            var nui = await EnsureNuiWithConsole(Environment.GetCommandLineArgs().Contains("--no-nui"));
            if (nui != null) extra.Add(NuiPackage.GameArg(nui));
        }
        if (Environment.GetCommandLineArgs().Contains("--verify")) extra.Add("-day8verify"); // Day8Core checks icons, localization and assets of content resources after spawning
        // Developer hook: extra game arguments, separated by ';' (e.g. DAY8_GAME_ARGS="-day8nui=Z:\...\Day8Nui.exe;-day8nuitest=res/index.html").
        if (Environment.GetEnvironmentVariable("DAY8_GAME_ARGS") is string more)
            extra.AddRange(more.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var (file, cmdArgs, _) = GameStarter.Command(g, ip, port, null, server?.Name, shots, loadscreen, extra);
        Console.WriteLine((dryRun ? "Would run: " : "Starting: ") + GameStarter.Describe(file, cmdArgs));
        if (dryRun) return 0;
        if (!g.Ready) throw new Exception("not ready to start the game (see problems above)");
        if (GameStarter.AlreadyRunning() && !force)
            throw new Exception("7 Days to Die is already running (or still starting). Close it first, or add --force.");

        var r = GameStarter.StartDetached(g, ip, port, null, server?.Name, shots, loadscreen, extra);
        Console.WriteLine($"Started (pid {r.Pid}), log: {r.LogPath}");
        Console.Write("Waiting for 7 Days to Die");
        await GameStarter.WaitForGame(r, 60, _ => Console.Write("."));
        Console.WriteLine();
        if (r.GameRunning)
        {
            Console.WriteLine("7 Days to Die is running and will connect to the server by itself. You can close this window.");
            return 0;
        }
        Console.WriteLine("Problem: " + r.Problem);
        Console.WriteLine("Last lines of the log:");
        foreach (var l in r.LogTail) Console.WriteLine("  " + l);
        return 1;
    }

    /// <summary>
    /// Developer check of the detached start without running the game: starts the given fake "proton"
    /// script exactly like the game would be started, then exits. Check afterwards that it still runs.
    /// </summary>
    private static int SelfTestStart(string fakeProton)
    {
        // A folder of this run's own: two checks at the same time must not share the fake game folder.
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "day8-selftest-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        System.IO.Directory.CreateDirectory(dir);
        var exe = System.IO.Path.Combine(dir, "7DaysToDie.exe");
        System.IO.File.WriteAllText(exe, "");
        var g = new GameInstall { SteamRoot = "/tmp", GameDir = dir, GameExe = exe, CompatDataPath = dir, ProtonPath = fakeProton, SteamRunning = true };
        var r = GameStarter.StartDetached(g, "127.0.0.1", 26900);
        Console.WriteLine($"started via {r.Method}, pid {r.Pid}, log {r.LogPath}");
        return r.Pid > 0 ? 0 : 1;
    }

    private static async Task<int> CheckVersion(string id, string pretendServerVersion)
    {
        var g = SteamLocator.Find();
        string serverVersion = pretendServerVersion;
        if (serverVersion == null)
        {
            var s = (await ServerList.FetchAsync()).FirstOrDefault(x => x.Id == id) ?? throw new Exception($"no server with id {id}");
            serverVersion = s.GameVersion;
        }
        var c = GameVersion.Check(g, serverVersion);
        Console.WriteLine($"Your game:  {c.LocalVersion} (build {c.LocalBuild}, Steam branch '{c.LocalBranch}')");
        Console.WriteLine($"Server:     {serverVersion}");
        if (!c.Known) Console.WriteLine("Result:     " + c.Message);
        else if (c.Match) Console.WriteLine("Result:     same version, you can join.");
        else Console.WriteLine($"Result:     {c.Message}\n            Fix: day8-launcher switch {c.Needed.Name} --yes   (closes Steam, switches the game, Steam downloads it)");
        return c.Match ? 0 : 3;
    }

    private static async Task<int> Switch(string branchName, bool yes)
    {
        var g = SteamLocator.Find();
        var b = GameVersion.Branches(g.SteamRoot).FirstOrDefault(x => x.Name == branchName) ?? throw new Exception($"Steam has no branch '{branchName}' for 7 Days to Die");
        Console.WriteLine($"Switch 7 Days to Die to '{b.Name}' ({b.Description}, build {b.BuildId}). Steam will close and restart, then download the game files.");
        if (!yes) { Console.WriteLine("Add --yes to do it."); return 2; }
        var err = await GameVersion.SwitchAsync(g, b, (t, f) => Console.WriteLine(f > 0 ? $"{t} ({f:P0})" : t));
        if (err == null) return 0;
        Console.WriteLine($"Automatic switch failed: {err}\nDo it in Steam: right-click 7 Days to Die → Properties → Betas → choose '{b.Name}'.");
        GameVersion.OpenSteamGamePage(g);
        return 1;
    }

    /// <summary>Developer check of the app-manifest edit on a copy: selftest-acf <copy of appmanifest_251570.acf> <branch></summary>
    private static int SelfTestAcf(string file, string branch)
    {
        var text = System.IO.File.ReadAllText(file);
        var edited = GameVersion.SetBetaKey(text, branch);
        System.IO.File.WriteAllText(file, edited);
        var st = VdfNode.Parse(edited).Child("AppState");
        Console.WriteLine($"BetaKey now: '{st?.Child("UserConfig")?.Get("BetaKey") ?? "(none = public)"}', language kept: '{st?.Child("UserConfig")?.Get("language")}', keys at top: {st?.Values.Count}");
        return 0;
    }

    private static async Task<int> Update()
    {
        // update --channel development|stable: switch the channel (remembered in the launcher settings)
        var argv = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(argv, "--channel");
        if (i >= 0 && i + 1 < argv.Length)
        {
            var s = LauncherSettings.Load(); s.UpdateChannel = SelfUpdate.NormalizeChannel(argv[i + 1]); s.Save();
            Console.WriteLine($"Update channel: {s.UpdateChannel}");
        }
        var u = await SelfUpdate.CheckAsync("cli");
        if (!u.Available) { Console.WriteLine($"day8-launcher {u.Current} is up to date."); return 0; }
        Console.WriteLine($"Updating {u.Current} -> {u.Latest}…");
        var err = await SelfUpdate.DownloadAsync(u);
        if (err != null && SelfUpdate.NeedsElevation)
        {
            Console.WriteLine(err);
            Console.Write("Allow it now? [y/N] ");
            if ((Console.ReadLine() ?? "").Trim().ToLowerInvariant().StartsWith("y")) err = SelfUpdate.ApplyElevated();
        }
        if (err == null && !SelfUpdate.NeedsElevation)
        {
            // The command line tool ends right after this, so it can swap its own file (the old one stays as .previous).
            try { SelfUpdate.Swap(SelfUpdate.StagedPath, SelfUpdate.InstalledPath); }
            catch (Exception e) { err = e.Message; }
        }
        Console.WriteLine(err == null ? $"Updated to {u.Latest}." : "Update not installed: " + err);
        return err == null ? 0 : 1;
    }

    private static async Task<int> PasswordCheck(string id)
    {
        var s = (await ServerList.FetchAsync()).FirstOrDefault(x => x.Id == id) ?? throw new Exception($"no server with id {id}");
        if (!s.Password) Console.WriteLine($"{s.Name}: the server list says it has no password; checking with the server anyway.");
        return await AskAndCheckPassword(s) != null ? 0 : 5;
    }

    /// <summary>The password from DAY8_PASSWORD or typed here (not shown), checked with the server. Null: none, or not right.</summary>
    private static async Task<string> AskAndCheckPassword(Day8Server s)
    {
        var pw = Environment.GetEnvironmentVariable("DAY8_PASSWORD");
        if (string.IsNullOrEmpty(pw))
        {
            if (Console.IsInputRedirected) { Console.WriteLine($"{s.Name} has a password: set DAY8_PASSWORD."); return null; }
            Console.Write($"{s.Name} has a password: ");
            var sb = new System.Text.StringBuilder();
            for (ConsoleKeyInfo k; (k = Console.ReadKey(true)).Key != ConsoleKey.Enter;)
            {
                if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
                else if (!char.IsControl(k.KeyChar)) sb.Append(k.KeyChar);
            }
            Console.WriteLine();
            pw = sb.ToString();
        }
        var (r, detail) = await ServerPassword.CheckAsync(s.ContentUrl, pw);
        switch (r)
        {
            case ServerPassword.Result.Right: Console.WriteLine($"Password: accepted by the server ({detail})."); return pw;
            case ServerPassword.Result.Unknown: Console.WriteLine($"Password: the server cannot check it here ({detail}); the game checks it when it connects."); return pw;
            case ServerPassword.Result.TooMany: Console.WriteLine("Password: too many tries, wait a minute."); return null;
            default: Console.WriteLine("Password: not right."); return null;
        }
    }

    private static async Task<int> Sync(string id)
    {
        var s = (await ServerList.FetchAsync()).FirstOrDefault(x => x.Id == id) ?? throw new Exception($"no server with id {id}");
        var r = await SyncWithConsole(s, SteamLocator.Find().GameDir);
        Console.WriteLine($"{r.Packs} pack(s): {string.Join(", ", r.ModDirs.Select(System.IO.Path.GetFileName))}");
        return 0;
    }

    private static async Task<SyncResult> SyncWithConsole(Day8Server s, string gameDir = null, bool gameStreams = false)
    {
        if (string.IsNullOrEmpty(s.ContentUrl)) { Console.WriteLine("This server has no files to download."); return new SyncResult(); }
        Console.WriteLine($"Checking the server's files ({ContentSync.FormatSize(s.ContentSize)})…");
        var last = DateTime.MinValue;
        var started = DateTime.UtcNow;
        var r = await ContentSync.SyncAsync(s, p =>
        {
            if ((DateTime.UtcNow - last).TotalMilliseconds < 1000 && p.DoneFiles < p.TotalFiles) return;
            last = DateTime.UtcNow;
            Console.WriteLine($"  {p.DoneFiles}/{p.TotalFiles} files, {ContentSync.FormatSize(p.DoneBytes)} of {ContentSync.FormatSize(p.TotalBytes)} ({p.Fraction:P0})");
        }, gameDir: gameDir, gameStreams: gameStreams);
        if (r.WorldCheck != null) Console.WriteLine("World check: " + r.WorldCheck + ".");
        var secs = (DateTime.UtcNow - started).TotalSeconds;
        Console.WriteLine(r.DownloadedBytes == 0 ? "Server files are up to date." : $"Downloaded {ContentSync.FormatSize(r.DownloadedBytes)} in {secs:0} s ({r.DownloadedBytes / 1048576.0 / Math.Max(1, secs):0.0} MB/s).");
        if (r.World != null) Console.WriteLine($"World: {r.World} came with the files (the game finds it and does not download it).");
        if (r.DemandFiles > 0)
            Console.WriteLine($"On demand: {r.DemandFiles} bundle(s), {ContentSync.FormatSize(r.DemandBytes)} ({r.DemandCached} already in the cache); the game fetches the others when they are needed.");
        var limitGb = LauncherSettings.Load().CacheLimitGB;
        if (limitGb > 0) Housekeeping.TrimCache(limitGb * (1L << 30), r.JoinShas);
        return r;
    }

    /// <summary>Day8 never runs DLL mods: list them and ask (or --without-code-mods). True: continue without them.</summary>
    private static bool AskCodeMods(IList<CodeMod> mods)
    {
        Console.WriteLine(CodeModGuard.Describe(mods));
        if (Environment.GetCommandLineArgs().Contains("--without-code-mods")) { Console.WriteLine("Continuing without them (--without-code-mods)."); return true; }
        if (Console.IsInputRedirected) { Console.WriteLine("Add --without-code-mods to continue without them."); return false; }
        Console.Write("Continue without these mods? [y/N] ");
        return (Console.ReadLine() ?? "").Trim().ToLowerInvariant().StartsWith("y");
    }

    /// <summary>
    /// day8-launcher worldgen --seed S [--size 6144] [--prefix DIR] [--pack name]...: makes a world with the game's own
    /// server, as the World generator tab does, and prints each step with its time. Ctrl+C cancels (the server ends, a half
    /// made world is removed). --prefix uses another Proton prefix than the game's own (for tests).
    /// </summary>
    private static async Task<int> WorldGenCmd(string[] args)
    {
        string Opt(string n) => args.SkipWhile(a => a != n).Skip(1).FirstOrDefault();
        var seed = Opt("--seed") ?? WorldGen.RandomSeed();
        var size = int.TryParse(Opt("--size"), out var z) ? z : 6144;
        if (!WorldGen.ValidSeed(seed) || !WorldGen.Data.Sizes.Contains(size)) throw new Exception("a seed without quotes, and a size of " + string.Join(", ", WorldGen.Data.Sizes));
        var g = LauncherSettings.Load().Detect();
        if (Opt("--prefix") is string prefix) { System.IO.Directory.CreateDirectory(prefix); g.CompatDataPath = System.IO.Path.GetFullPath(prefix); }
        if (g.GameExe == null || (!GameInstall.IsWindows && g.ProtonPath == null)) throw new Exception("the game (and Proton) were not found: " + string.Join("; ", g.Problems));
        if (!g.PrefixReady) throw new Exception(GameInstall.PrefixProblem + " (prefix " + g.CompatDataPath + ")");
        if (LocalServer.Running() != null) throw new Exception("the own world's server still runs: 'day8-launcher solo stop' first");
        var packs = args.Select((a, i) => (a, i)).Where(x => x.a == "--pack").Select(x => args.ElementAtOrDefault(x.i + 1)).Where(x => x != null).ToList();
        var o = WorldGen.MakeOptions(seed, size, packs);
        Console.WriteLine($"World: seed {seed}, size {size}, packs {(packs.Count == 0 ? "none" : string.Join(", ", packs))}, prefix {g.CompatDataPath}");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (coreDir, ver) = await Day8Profile.EnsureDay8Core(_ => { }, null, SelfUpdate.NormalizeChannel(LauncherSettings.Load().UpdateChannel));
        var shadow = Day8Profile.Prepare(g, coreDir, new string[0], out _);
        Console.WriteLine($"  {sw.Elapsed.TotalSeconds,6:0.0} s  Getting Day8 ready (Day8Core {ver})");
        using var cts = new System.Threading.CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; Console.WriteLine("  cancelling…"); cts.Cancel(); };
        var started = DateTime.Now;
        var r = await WorldGen.MakeAsync(g, shadow, o, ver, n => Console.WriteLine($"  {DateTime.Now:HH:mm:ss} {n}…"), cts.Token);
        foreach (var st in r.Steps) Console.WriteLine($"  {st.Took.TotalSeconds,6:0.0} s  {st.Name}");
        Console.WriteLine($"  {r.Total.TotalSeconds,6:0.0} s  in all (server log {r.Log})");
        if (r.World == null) { Console.WriteLine(r.Cancelled ? "Cancelled: no world was made." : "Not made: " + r.Error); return r.Cancelled ? 130 : 1; }
        WorldGen.SaveMadeInfo(r.World, sw.Elapsed, seed, "classic");
        var dir = System.IO.Path.Combine(WorldGen.GeneratedDir(), r.World);
        Console.WriteLine($"Made: {r.World} in {dir}" + (r.Error != null ? " (" + r.Error + ")" : ""));
        foreach (var f in new System.IO.DirectoryInfo(dir).GetFiles().OrderBy(f => f.Name)) Console.WriteLine($"  {f.Length,12:N0}  {f.Name}");
        return 0;
    }

    /// <summary>day8-launcher solo ...: singleplayer through a local Day8 server.</summary>
    private static async Task<int> Solo(string[] args)
    {
        string Opt(string n) => args.SkipWhile(a => a != n).Skip(1).FirstOrDefault();
        var sub = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--") && args.Skip(1).TakeWhile(x => x != a).LastOrDefault() is not ("--name" or "--world" or "--port" or "--seed" or "--size"));
        var g = LauncherSettings.Load().Detect();
        switch (sub)
        {
            case "status":
            {
                var s = LocalServer.Running();
                Console.WriteLine(s == null ? "The singleplayer server is not running." : $"Running: {s.Game} ({s.World}), port {s.Port}, content {s.ContentPort}, since {s.Started.ToLocalTime():HH:mm:ss}, Day8Core {s.Day8Core}, log {s.Log}");
                return s == null ? 1 : 0;
            }
            case "stop":
            {
                var s = LocalServer.Running();
                if (s == null) { Console.WriteLine("The singleplayer server is not running."); return 0; }
                var stopped = await LocalServer.StopAsync(s, TimeSpan.FromSeconds(60), Console.WriteLine);
                Console.WriteLine(stopped ? "Stopped." : "It did not stop.");
                return stopped ? 0 : 1;
            }
            case "worlds":
            {
                Console.WriteLine("Saved games (" + System.IO.Path.Combine(LocalServer.UserDataDir(), "Saves") + "):");
                foreach (var sv in LocalServer.Saves()) Console.WriteLine($"  {sv.Game,-28} {sv.World,-20} {sv.LastPlayed.ToLocalTime():yyyy-MM-dd HH:mm}");
                Console.WriteLine("Worlds for a new game: " + string.Join(", ", LocalServer.Worlds(g)) + ", RWG");
                Console.WriteLine("Resources (" + LocalServer.ResourcesDir() + "): " + string.Join(", ", LocalServer.Resources().Select(r => r.name + (r.on ? "" : " (off)"))));
                return 0;
            }
            case null: break;
            default: throw new Exception($"unknown: solo {sub} (status, stop, worlds, or options to start)");
        }

        var o = new LocalServerOptions
        {
            GameName = Opt("--name") ?? LocalServer.Saves().FirstOrDefault()?.Game ?? "My Day8 World",
            World = Opt("--world") ?? LocalServer.Saves().FirstOrDefault(sv => sv.Game == (Opt("--name") ?? sv.Game))?.World ?? "Navezgane",
            WorldGenSeed = Opt("--seed"), WorldGenSize = Opt("--size"),
        };
        if (int.TryParse(Opt("--port"), out var port)) o.Port = port;
        if (!LocalServer.ValidGameName(o.GameName)) throw new Exception("a game name may have letters, digits, spaces, dots, dashes and underscores");
        var serverOnly = args.Contains("--server-only");
        // The server alone needs the game files (and Proton on Linux), not a running Steam.
        foreach (var p in g.Problems.Where(p => !(serverOnly && p.Contains("Steam is not running")))) Console.WriteLine("problem: " + p);
        var canStart = serverOnly ? g.GameExe != null && (GameInstall.IsWindows || (g.ProtonPath != null && g.PrefixReady)) : g.Ready;
        if (!canStart && !args.Contains("--dry-run")) throw new Exception("not ready to start " + (serverOnly ? "the server" : "the game") + " (see problems above)");
        var code = CodeModGuard.Check(new string[0], System.IO.Path.Combine(LocalServer.ProfileDir(), "Mods"), "the Day8 profile's Mods folder")
            .Concat(CodeModGuard.Check(new string[0], System.IO.Path.Combine(LocalServer.UserDataDir(), "Mods"), "the singleplayer server's Mods folder")).ToList();
        if (code.Count > 0) { Console.WriteLine(CodeModGuard.Describe(code)); Console.WriteLine("Remove them from the Day8 profile first."); return 4; }

        var (coreDir, ver) = await Day8Profile.EnsureDay8Core(Console.WriteLine, null, SelfUpdate.NormalizeChannel(LauncherSettings.Load().UpdateChannel));
        // The player's load order rules (picked as fixes in the launcher's conflict check) apply here too.
        o.Ensure = LoadOrder.Apply(LocalServer.EnsureList(), LoadOrder.Read());
        var old = LocalServer.Running();
        var reuse = LocalServer.CanReuse(old, o, ver);
        if (old != null && !reuse) { Console.WriteLine("A singleplayer server still runs with another game or other resources; stopping it first."); await LocalServer.StopAsync(old, TimeSpan.FromSeconds(60), Console.WriteLine); }
        Console.WriteLine($"Singleplayer: {o.GameName} ({o.World}), Day8Core {ver}, resources: {(o.Ensure.Count == 0 ? "none" : string.Join(", ", o.Ensure))}");
        if (args.Contains("--dry-run"))
        {
            var settings = LocalServer.GameSettings(null, o, LocalServer.FirstPort, LocalServer.FirstPort + 9);
            Console.WriteLine("serverconfig.xml (a stub, the settings are in day8.cfg): " + System.Text.RegularExpressions.Regex.Replace(LocalServer.ServerConfigXml(settings), @"\s+", " "));
            Console.WriteLine("day8.cfg:\n" + LocalServer.Day8Cfg(o.Ensure, settings));
            Console.WriteLine("server: 7DaysToDie.exe " + string.Join(" ", LocalServer.ServerArguments("<log>", LocalServer.ConfigPath(), LocalServer.UserDataDir())));
            Console.WriteLine("game:   " + string.Join(" ", LocalServer.ProfileArguments()));
            return 0;
        }
        var shadow = Day8Profile.Prepare(g, coreDir, new string[0], out _);
        var state = reuse ? old : LocalServer.Start(g, shadow, o, ver);
        Console.WriteLine(reuse ? $"The server of this game still runs (port {state.Port}): joining it again." : $"Server started (pid {state.Pid}, {state.Method}), port {state.Port}, log {state.Log}");
        var (ok, why) = await LocalServer.WaitReady(state, TimeSpan.FromMinutes(o.World == "RWG" ? 30 : 10), st => Console.WriteLine("  server: " + st));
        if (!ok)
        {
            Console.WriteLine("The server did not start: " + why);
            foreach (var l in LocalServer.Tail(state.Log, 15)) Console.WriteLine("  " + l);
            if (LocalServer.Running() is LocalServerState s) LocalServer.Kill(s);
            return 1;
        }
        Console.WriteLine("The server is ready.");
        if (serverOnly) { Console.WriteLine("Left running (--server-only); 'day8-launcher solo stop' stops it."); return 0; }

        var server = LocalServer.AsServer(state);
        var sync = await SyncWithConsole(server);
        Day8Profile.AddMods(shadow, sync.ModDirs.Where(d => CodeModGuard.Check(new[] { d }, null).Count == 0));   // the world: read from this PC
        var extra = server.UiArgs().Concat(sync.GameArgs()).Concat(LocalServer.ProfileArguments()).ToList();
        var nui = await EnsureNuiWithConsole(args.Contains("--no-nui"));
        if (nui != null) extra.Add(NuiPackage.GameArg(nui));
        var loadscreen = sync.Loadscreen ?? GameStarter.FindLoadscreen(sync.ResourceDirs);
        if (GameStarter.AlreadyRunning()) throw new Exception("7 Days to Die is already running. Close it first.");
        var r = GameStarter.StartDetached(shadow, "127.0.0.1", state.Port, null, o.GameName + " (singleplayer)", false, loadscreen, extra);
        Console.WriteLine($"Game started (pid {r.Pid}), log: {r.LogPath}");
        await GameStarter.WaitForGame(r, 90, _ => Console.Write("."));
        Console.WriteLine();
        Console.WriteLine(r.GameRunning ? "7 Days to Die is running and joins your world. The server stops by itself after you quit." : "Problem: " + r.Problem);
        return r.GameRunning ? 0 : 1;
    }

    /// <summary>day8-launcher mods [folder|zip]: what each mod is to Day8.</summary>
    private static int Mods(string path)
    {
        List<ScannedMod> mods;
        if (path != null) mods = ModScanner.ScanAdded(path);
        else
        {
            var g = LauncherSettings.Load().Detect();
            mods = ModScanner.PlayerMods(g);
            Console.WriteLine($"Game Mods:      {(g.GameDir != null ? System.IO.Path.Combine(g.GameDir, "Mods") : "-")}");
            Console.WriteLine($"User data Mods: {ModScanner.UserDataModsDir(g) ?? "-"}");
        }
        if (mods.Count == 0) { Console.WriteLine("No mods found."); return 0; }
        Console.WriteLine($"{"MOD",-34}{"KIND",-10}{"FROM",-10}DETAILS");
        foreach (var m in mods)
        {
            var details = m.Kind switch
            {
                ModKind.Code => "code: " + string.Join(", ", m.CodeFiles.Take(3)) + (m.CodeFiles.Count > 3 ? $" (+{m.CodeFiles.Count - 3})" : "") + "; never loaded with Day8",
                ModKind.Xml => $"{m.ConfigXml} XML, {(m.Localization ? "localization, " : "")}{m.AtlasImages} icons, {m.Bundles} bundles" + (m.OtherFolders.Count > 0 ? ", " + string.Join(", ", m.OtherFolders) : "") + "; can be converted",
                ModKind.Day8 => "a Day8 resource",
                ModKind.Game => "the game's or Day8's own",
                _ => m.Problem ?? "nothing the game loads",
            };
            Console.WriteLine($"{Trim(m.Name, 33),-34}{m.Kind.ToString().ToLowerInvariant(),-10}{m.Source,-10}{details}");
        }
        return 0;
    }

    /// <summary>
    /// day8-launcher diagnose [log] [--server-log file] [--conflicts] [--all]: the crash and conflict check. Without a log: the
    /// game's newest log (and the singleplayer server's, when the last game was singleplayer), then the conflict check of the
    /// singleplayer resources that are on. --conflicts: only that. --all: also notes. Exit code 1 when something is wrong.
    /// </summary>
    private static int Diagnose(string[] args)
    {
        string Opt(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
        var log = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--") && a != Opt("--server-log"));
        var serverLog = Opt("--server-log");
        var onlyConflicts = args.Contains("--conflicts");
        var all = args.Contains("--all");
        var g = LauncherSettings.Load().Detect();
        var order = LoadOrder.Apply(LocalServer.EnsureList(), LoadOrder.Read());
        var catalog = ContentCatalog.ForSingleplayer(g, order);
        var bad = false;
        void Print(CheckReport r, string heading)
        {
            Console.WriteLine($"== {heading}: {r.Summary()}");
            foreach (var grp in r.Groups())
            {
                var shown = grp.Findings.Where(f => all || f.Severity <= Severity.Warning).ToList();
                if (shown.Count == 0) continue;
                Console.WriteLine();
                Console.WriteLine(CheckReport.GroupTitle(grp));
                foreach (var f in shown)
                {
                    Console.WriteLine($"  [{f.Severity.ToString().ToUpperInvariant()}] {f.Title}{(f.Count > 1 && f.AlsoAbout.Count == 0 ? $" ({f.Count}x)" : "")}");
                    if (!string.IsNullOrEmpty(f.Detail)) Console.WriteLine("    " + f.Detail);
                    foreach (var l in f.Lines.Take(4)) Console.WriteLine("    > " + l);
                    var fixes = f.Fixes.Where(x => x.Kind != FixKind.CopyReport).Select(x => x.Kind == FixKind.OpenFile || x.Kind == FixKind.OpenFolder ? $"{x.Label}: {x.Path}" : x.Label).ToList();
                    if (fixes.Count > 0) Console.WriteLine("    what you can do: " + string.Join(" | ", fixes));
                }
            }
            if (r.OtherErrors > 0) Console.WriteLine($"\n{r.OtherErrors} other error line(s) came from the game itself, not from a mod or resource.");
            if (r.Unsure > 0) Console.WriteLine($"{r.Unsure} change(s) depend on things only the game knows and were not checked.");
            Console.WriteLine();
            bad |= r.HasProblems;
        }
        if (!onlyConflicts)
        {
            CheckReport r;
            if (log != null || serverLog != null)
            {
                var on = new HashSet<string>(catalog.Entries.Where(e => e.On).Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
                var cfg = g.GameDir != null ? System.IO.Path.Combine(g.GameDir, "Data", "Config") : null;
                var index = new ContentIndex(catalog, ModContent.GameFiles(cfg), on.Contains, XmlConditions.Human(GameVersion.MajorMinor(g)));
                var running = GameStarter.GameProcesses().Any();
                r = log != null ? GameLogCheck.Analyze(log, new GameLogCheck.Options { Index = index, GameEnded = !running }) : null;
                if (serverLog != null) r = GameLogCheck.Merge(r, GameLogCheck.Analyze(serverLog, new GameLogCheck.Options { Server = true, Index = index, GameEnded = !running }));
                CrashCheck.Collapse(r);
                CrashCheck.PlanFixes(r, catalog);
            }
            else
            {
                // The last game the launcher started (or, without one, the newest log of the last half day).
                var s = CrashCheck.PendingSession() ?? LastSession() ?? new CrashCheck.Session { What = "the last game", Started = DateTime.UtcNow - TimeSpan.FromHours(12) };
                r = GameLogs.CheckGame(g, s, s.What == "singleplayer" ? catalog : new ContentCatalog(), ended: !GameStarter.GameProcesses().Any());
            }
            if (r == null) Console.WriteLine("No game log found for the last game (none written in the last 12 hours).\n");
            else Print(r, "The last game (" + string.Join(", ", r.Logs.Select(System.IO.Path.GetFileName)) + ")");
        }
        var c = ConflictCheck.Run(catalog, order, g.GameDir != null ? System.IO.Path.Combine(g.GameDir, "Data", "Config") : null, XmlConditions.Human(GameVersion.MajorMinor(g)));
        Print(c, $"Conflicts between the {c.Sources} singleplayer resource(s) with game content that are on");
        return bad ? 1 : 0;
    }

    /// <summary>The last game the launcher noted, also when it was checked already.</summary>
    private static CrashCheck.Session LastSession()
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<CrashCheck.Session>(System.IO.File.ReadAllText(CrashCheck.SessionPath())); }
        catch { return null; }
    }

    /// <summary>day8-launcher convert &lt;mod|folder|zip&gt; [--lua] [--out dir] [--check] [--replace]</summary>
    private static int Convert(string[] args)
    {
        string Opt(string n) => args.SkipWhile(a => a != n).Skip(1).FirstOrDefault();
        var outDir = Opt("--out");
        var target = args.Skip(1).Where((a, i) => !a.StartsWith("--") && args.Skip(1).ElementAtOrDefault(i - 1) != "--out" && args.Skip(1).ElementAtOrDefault(i - 1) != "--game-version").FirstOrDefault();
        if (target == null) throw new Exception("which mod? give a folder, a zip, or the name of a mod in your Mods folder ('day8-launcher mods' lists them)");
        var g = LauncherSettings.Load().Detect();
        List<ScannedMod> mods;
        if (System.IO.Directory.Exists(target) || System.IO.File.Exists(target)) mods = ModScanner.ScanAdded(target);
        else
        {
            var m = ModScanner.PlayerMods(g).FirstOrDefault(x => string.Equals(x.Name, target, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Folder, target, StringComparison.OrdinalIgnoreCase))
                    ?? throw new Exception($"no mod '{target}' in your Mods folders ('day8-launcher mods' lists them)");
            mods = new List<ScannedMod> { m };
        }
        if (mods.Count == 0) throw new Exception("no mods found there (a mod folder has a ModInfo.xml)");
        var o = new ConvertOptions
        {
            Mode = args.Contains("--lua") ? ConvertMode.Lua : ConvertMode.LegacyXml,
            OutDir = outDir ?? LocalServer.LegacyResourcesDir(),
            // The game the resource is made for (game_version, and the version conditionals decided for it): the installed game, or --game-version 3.5.
            GameVersion = Opt("--game-version") ?? GameVersion.MajorMinor(g),
            Overwrite = args.Contains("--replace"),
            CheckOnly = args.Contains("--check"),
            GameConfigDir = g.GameDir != null ? System.IO.Path.Combine(g.GameDir, "Data", "Config") : null,
        };
        var failed = 0;
        foreach (var m in mods)
        {
            var r = LegacyConverter.Convert(m, o);
            Console.WriteLine(r.Summary());
            foreach (var p in r.Problems) Console.WriteLine("  problem: " + p);
            foreach (var w in r.Warnings) Console.WriteLine("  warning: " + w);
            foreach (var n in r.Notes) Console.WriteLine("  note:    " + n);
            if (r.Written) Console.WriteLine("  written: " + r.Target);
            if (!r.Ok) failed++;
        }
        return failed == 0 ? 0 : 3;
    }

    private static string Trim(string s, int n) => string.IsNullOrEmpty(s) ? "" : s.Length <= n ? s : s.Substring(0, n - 1) + "…";
}
