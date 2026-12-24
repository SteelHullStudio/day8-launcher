using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Day8.Launcher
{
    public sealed class StartResult
    {
        public int Pid;
        public string LogPath;
        public string Command;
        /// <summary>A 7DaysToDie.exe process was seen running at the end of the check.</summary>
        public bool GameRunning;
        public string Problem;
        /// <summary>How the game was started: "systemd-run", "setsid" or "windows".</summary>
        public string Method;
        /// <summary>Linux with systemd: the transient user unit it runs in.</summary>
        public string Unit;
        public List<string> LogTail = new List<string>();
    }

    /// <summary>
    /// Starts 7 Days to Die without EasyAntiCheat and connects it to a server, fully detached from the
    /// launcher: the game keeps running when the launcher (or the terminal it ran in) closes.
    /// Windows: the game exe directly (Steam must run; steam_appid.txt in the game folder ties it to Steam).
    /// Linux: the same Windows build through the Proton version Steam uses, in its own session (setsid),
    /// with Proton's output in ~/.local/share/day8/logs/game-start.log.
    /// </summary>
    public static class GameStarter
    {
        /// <summary>
        /// Start arguments. -skipintro is the game's own switch to skip the TFP splash scene. With a server,
        /// -day8join/-day8name put Day8Core's client boot in charge: no menu, no news, straight to the server,
        /// automatic spawn, Day8 loading screen. Without a server the game just starts to its menu, faster.
        /// </summary>
        public static List<string> GameArguments(string ip, int port, string userDataFolder = null, string serverName = null, bool screenshots = false, string loadscreenDir = null, IEnumerable<string> extra = null)
        {
            if (Environment.GetEnvironmentVariable("DAY8_VANILLA_FLOW") == "1")
            {
                // Comparison runs only: the game's own flow (splash, menu, invite join, spawn dialog); Day8Core just measures.
                var v = new List<string> { "-day8measure" };
                if (!string.IsNullOrEmpty(ip) && port > 0) v.Add($"-SessionInvite=STM{ip}:{port}");
                return v;
            }
            var a = new List<string> { "-skipintro", "-SkipNewsScreen=true" };
            if (!string.IsNullOrEmpty(ip) && port > 0)
            {
                a.Add($"-day8join={ip}:{port}");
                if (!string.IsNullOrEmpty(serverName)) a.Add($"-day8name={serverName.Replace("\"", "'")}");
                a.Add("-AllowJoinConfigModded=true");
            }
            if (!string.IsNullOrEmpty(loadscreenDir)) a.Add($"-day8loadscreen={(loadscreenDir == "off" ? "off" : GamePath(loadscreenDir))}");
            if (screenshots) a.Add("-day8shots");
            if (!string.IsNullOrEmpty(userDataFolder)) a.Add($"-UserDataFolder={userDataFolder}");
            if (extra != null) a.AddRange(extra);
            return a;
        }

        /// <summary>A path as the (Windows) game sees it: on Linux through Proton that is the Z: drive.</summary>
        public static string GamePath(string path) => GameInstall.IsWindows ? path : "Z:" + path.Replace('/', '\\');

        /// <summary>The first server resource with a loading screen theme (loadscreen/config.json), if any.</summary>
        public static string FindLoadscreen(IEnumerable<string> resourceDirs) =>
            resourceDirs?.Select(d => Path.Combine(d, "loadscreen")).FirstOrDefault(d => File.Exists(Path.Combine(d, "config.json")));

        public static string LogDir()
        {
            var baseDir = GameInstall.IsWindows
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Day8")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "day8");
            return Path.Combine(baseDir, "logs");
        }

        /// <summary>The command that runs the game (without the detaching wrapper), for display and tests.</summary>
        public static (string file, List<string> args, Dictionary<string, string> env) Command(GameInstall g, string ip, int port, string userDataFolder = null, string serverName = null, bool screenshots = false, string loadscreenDir = null, IEnumerable<string> extra = null)
        {
            if (g.GameExe == null) throw new InvalidOperationException("7 Days to Die was not found");
            var env = new Dictionary<string, string> { ["SteamAppId"] = SteamLocator.AppId, ["SteamGameId"] = SteamLocator.AppId };
            var args = new List<string>();
            string file;
            if (GameInstall.IsWindows) file = g.GameExe;
            else
            {
                if (g.ProtonPath == null) throw new InvalidOperationException("Proton was not found");
                file = g.ProtonPath;
                args.Add("run"); args.Add(g.GameExe);
                env["STEAM_COMPAT_DATA_PATH"] = g.CompatDataPath;
                env["STEAM_COMPAT_CLIENT_INSTALL_PATH"] = g.SteamRoot;
            }
            args.AddRange(GameArguments(ip, port, userDataFolder, serverName, screenshots, loadscreenDir, extra));
            return (file, args, env);
        }

        public static string Describe(string file, IEnumerable<string> args) =>
            string.Join(" ", new[] { file }.Concat(args).Select(s => s.Contains(' ') ? $"\"{s}\"" : s));

        /// <summary>Starts the game detached and returns at once (use <see cref="WaitForGame"/> to check it came up).</summary>
        public static StartResult StartDetached(GameInstall g, string ip, int port, string userDataFolder = null, string serverName = null, bool screenshots = false, string loadscreenDir = null, IEnumerable<string> extra = null)
        {
            var (file, args, env) = Command(g, ip, port, userDataFolder, serverName, screenshots, loadscreenDir, extra);
            Directory.CreateDirectory(LogDir());
            if (!GameProcesses().Any()) StopLeftoverNui();
            return StartProcess(g, file, args, env, Path.Combine(LogDir(), "game-start.log"), "day8-7dtd", "day8-launcher start");
        }

        /// <summary>
        /// systemd: the unit ends when everything in it has ended, not when its first program does. Without it systemd ends
        /// what is left in the unit (the wineserver too) as soon as the server's Proton has ended. Needs systemd 250 or newer;
        /// an older one refuses it, and the unit is then made without (as before).
        /// </summary>
        public const string SharedUnitExit = "ExitType=cgroup";

        /// <summary>
        /// Starts a program of the game install detached from the launcher (the game, or the game as a local server) and
        /// returns at once. Its output (on Linux Proton's too) goes to <paramref name="log"/>. <paramref name="ownEnvironment"/>:
        /// on Windows the variables go to this process only, not to the launcher (and so not to later starts).
        /// <paramref name="background"/>: a program that works for the game on the same PC (the singleplayer server) gives way
        /// to it. On Windows its process runs below normal priority; it still gets all the processor time the game leaves.
        /// On Linux nothing is lowered: under Proton the server and the game share one prefix and so one wineserver (and its
        /// services), started by whichever program comes first, the server. Lowered with the server, the game would wait for a
        /// slower wineserver; no lower priority is better than a slower game. For the same reason the server's unit lives as long
        /// as anything in it runs (<see cref="SharedUnitExit"/>): the shared wineserver was born there, and a game that still
        /// uses it (at its main menu after the player left) must not lose it when the server stops.
        /// </summary>
        public static StartResult StartProcess(GameInstall g, string file, List<string> args, Dictionary<string, string> env, string log, string unitPrefix, string title, bool ownEnvironment = false, bool background = false)
        {
            var r = new StartResult { LogPath = log, Command = Describe(file, args) };
            Directory.CreateDirectory(Path.GetDirectoryName(log));
            File.AppendAllText(log, $"\n===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} {title} =====\n{r.Command}\n");

            ProcessStartInfo psi;
            if (GameInstall.IsWindows)
            {
                if (ownEnvironment)
                {
                    // Not through the shell: these variables are for this process only. It still outlives the launcher.
                    psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = g.GameDir };
                    foreach (var a in args) psi.ArgumentList.Add(a);
                    foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
                }
                else
                {
                    // ShellExecute starts the game as an independent process; it is not tied to this console.
                    psi = new ProcessStartInfo(file) { UseShellExecute = true, WorkingDirectory = g.GameDir };
                    foreach (var a in args) psi.ArgumentList.Add(a);
                    foreach (var kv in env) Environment.SetEnvironmentVariable(kv.Key, kv.Value); // inherited by the child
                }
                var p = Process.Start(psi);
                r.Pid = p?.Id ?? 0;
                r.Method = "windows";
                if (background && p != null)
                {
                    try { p.PriorityClass = ProcessPriorityClass.BelowNormal; File.AppendAllText(log, "(priority: below normal, the game comes first)\n"); }
                    catch (Exception e) { File.AppendAllText(log, "(priority could not be lowered: " + e.Message + ")\n"); }
                }
                return r;
            }

            // Linux, preferred: a transient systemd user unit. The game then belongs to the user's systemd,
            // not to the launcher, a terminal or a distrobox-host-exec session.
            if (SystemdRunAvailable())
            {
                var unit = $"{unitPrefix}-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
                (int code, string err) Unit(bool shared)
                {
                    var sr = new ProcessStartInfo("systemd-run") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                    foreach (var a in new[] { "--user", $"--unit={unit}", "--collect", "--quiet", $"--working-directory={g.GameDir}",
                                              "-p", $"StandardOutput=append:{log}", "-p", $"StandardError=append:{log}" })
                        sr.ArgumentList.Add(a);
                    if (shared) { sr.ArgumentList.Add("-p"); sr.ArgumentList.Add(SharedUnitExit); }
                    foreach (var kv in env) sr.ArgumentList.Add($"--setenv={kv.Key}={kv.Value}");
                    foreach (var kv in DisplayEnvironment(env, ManagerEnvironment(), Environment.GetEnvironmentVariable, File.Exists)) sr.ArgumentList.Add($"--setenv={kv.Key}={kv.Value}");
                    sr.ArgumentList.Add(file);
                    foreach (var a in args) sr.ArgumentList.Add(a);
                    using var p = Process.Start(sr);
                    var e = p.StandardError.ReadToEnd();
                    p.WaitForExit(10000);
                    return (p.ExitCode, e);
                }
                var (code, err) = Unit(background);
                if (code != 0 && background)
                {
                    File.AppendAllText(log, $"systemd-run refused {SharedUnitExit} ({err.Trim()}): started without it\n");
                    (code, err) = Unit(false);
                }
                if (code == 0)
                {
                    r.Method = "systemd-run";
                    r.Unit = unit;
                    r.Pid = MainPid(unit);
                    File.AppendAllText(log, $"(started as systemd user unit {unit})\n");
                    return r;
                }
                File.AppendAllText(log, $"systemd-run failed ({code}): {err.Trim()} - falling back to setsid\n");
            }

            // Linux fallback: new session (setsid) so closing the launcher, its terminal or a distrobox-host-exec
            // session does not take Proton down; output goes to the log; the shell prints the pid and exits.
            psi = new ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardInput = false,
                WorkingDirectory = g.GameDir,
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("setsid \"$@\" >>\"$DAY8_LOG\" 2>&1 </dev/null & echo $!");
            psi.ArgumentList.Add("day8-start");
            psi.ArgumentList.Add(file);
            foreach (var a in args) psi.ArgumentList.Add(a);
            foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
            psi.Environment["DAY8_LOG"] = log;
            using (var sh = Process.Start(psi))
            {
                var pidText = sh.StandardOutput.ReadLine();
                sh.WaitForExit(5000);
                int.TryParse(pidText, out r.Pid);
            }
            r.Method = "setsid";
            return r;
        }

        /// <summary>The variables that say where the screen is.</summary>
        public static readonly string[] DisplayVariables = { "DISPLAY", "WAYLAND_DISPLAY", "XAUTHORITY" };

        /// <summary>
        /// What a unit needs besides <paramref name="env"/> to find the screen. A unit gets the environment of the user's
        /// systemd, not the launcher's, and after a restart that one can lack the screen (seen on 24 December: the game and
        /// the own world's server then end at once with "Failed to create batch mode window"). The user's systemd is kept
        /// when it has a value: the desktop session updates it at every login, the launcher's own copy can be from an older
        /// one. Only what it lacks comes from the launcher, and an XAUTHORITY file that is gone is never passed on.
        /// </summary>
        public static List<KeyValuePair<string, string>> DisplayEnvironment(IDictionary<string, string> env, IDictionary<string, string> manager,
            Func<string, string> own, Func<string, bool> fileExists)
        {
            var list = new List<KeyValuePair<string, string>>();
            foreach (var v in DisplayVariables)
            {
                if (env.ContainsKey(v)) continue;
                if (manager != null && manager.TryGetValue(v, out var m) && !string.IsNullOrEmpty(m)) continue;
                var value = own(v);
                if (string.IsNullOrEmpty(value)) continue;
                if (v == "XAUTHORITY" && !fileExists(value)) continue;
                list.Add(new KeyValuePair<string, string>(v, value));
            }
            return list;
        }

        /// <summary>The user's systemd environment (systemctl --user show-environment), read at each start; null when it cannot be read.</summary>
        internal static Dictionary<string, string> ManagerEnvironment()
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo("systemctl") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, ArgumentList = { "--user", "show-environment" } });
                var text = p.StandardOutput.ReadToEnd();
                p.WaitForExit(5000);
                if (p.ExitCode != 0) return null;
                return ParseEnvironment(text);
            }
            catch { return null; }
        }

        /// <summary>NAME=value lines; systemd quotes values with special characters as $'...'.</summary>
        public static Dictionary<string, string> ParseEnvironment(string text)
        {
            var d = new Dictionary<string, string>();
            foreach (var line in (text ?? "").Split('\n'))
            {
                var i = line.IndexOf('=');
                if (i <= 0) continue;
                var v = line.Substring(i + 1).TrimEnd('\r');
                if (v.StartsWith("$'") && v.EndsWith("'")) v = v.Substring(2, v.Length - 3);
                d[line.Substring(0, i)] = v;
            }
            return d;
        }

        private static bool SystemdRunAvailable()
        {
            if (GameInstall.IsWindows) return false;
            if (Environment.GetEnvironmentVariable("DAY8_NO_SYSTEMD") == "1") return false;
            var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':');
            if (!path.Any(d => File.Exists(Path.Combine(d, "systemd-run")))) return false;
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            return !string.IsNullOrEmpty(runtime) && Directory.Exists(Path.Combine(runtime, "systemd"));
        }

        private static int MainPid(string unit)
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo("systemctl") { UseShellExecute = false, RedirectStandardOutput = true, ArgumentList = { "--user", "show", "-p", "MainPID", "--value", unit } });
                var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(3000);
                return int.TryParse(o.Trim(), out var pid) ? pid : 0;
            }
            catch { return 0; }
        }

        /// <summary>
        /// Watches for up to <paramref name="seconds"/>: done as soon as 7DaysToDie.exe runs; reports a
        /// problem when the started process ends first. Fills the last log lines for the player.
        /// </summary>
        public static async Task WaitForGame(StartResult r, int seconds = 45, Action<int> tick = null, CancellationToken ct = default)
        {
            for (int s = 0; s < seconds && !ct.IsCancellationRequested; s++)
            {
                if (GameProcesses().Any()) { r.GameRunning = true; break; }
                if (r.Pid > 0 && !Alive(r.Pid)) { r.Problem = "the game process stopped right after starting"; break; }
                tick?.Invoke(s);
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
            if (!r.GameRunning && r.Problem == null) r.Problem = $"7DaysToDie.exe did not appear within {seconds} s";
            try { r.LogTail = File.ReadLines(r.LogPath).Reverse().Take(15).Reverse().ToList(); } catch { }
        }

        /// <summary>
        /// Running game processes. On Linux only the Wine process whose program is 7DaysToDie.exe counts,
        /// not Proton's python script or its steam.exe wrapper.
        /// </summary>
        public static IEnumerable<int> GameProcesses()
        {
            if (GameInstall.IsWindows)
            {
                var server = LocalServer.KnownServerPid();
                return Process.GetProcessesByName("7DaysToDie").Select(p => p.Id).Where(id => id != server).ToList();
            }
            var list = new List<int>();
            foreach (var (pid, argv) in LinuxProcesses())
                if (argv.Length > 0 && argv[0].EndsWith("7DaysToDie.exe", StringComparison.OrdinalIgnoreCase) && !IsServerArgs(argv)) list.Add(pid);
            return list;
        }

        /// <summary>The game started as a dedicated server (the singleplayer server): -dedicated is its last argument.</summary>
        internal static bool IsServerArgs(string[] argv) => argv.Any(a => a.Equals("-dedicated", StringComparison.OrdinalIgnoreCase));

        /// <summary>Linux: processes of the game running as a dedicated server (from this or any other install).</summary>
        public static IEnumerable<int> ServerProcesses()
        {
            if (GameInstall.IsWindows) return Enumerable.Empty<int>();
            return LinuxProcesses().Where(p => p.argv.Length > 0 && p.argv[0].EndsWith("7DaysToDie.exe", StringComparison.OrdinalIgnoreCase) && IsServerArgs(p.argv))
                .Select(p => p.pid).ToList();
        }

        /// <summary>Linux: Proton runs for this game (any `proton run .../7DaysToDie.exe`), even before the game itself appears.</summary>
        public static IEnumerable<int> ProtonRuns()
        {
            if (GameInstall.IsWindows) return Enumerable.Empty<int>();
            return LinuxProcesses()
                .Where(p => p.argv.Length >= 3 && p.argv.Any(a => a.EndsWith("/proton")) && p.argv.Contains("run") && p.argv.Any(a => a.EndsWith("7DaysToDie.exe")) && !IsServerArgs(p.argv))
                .Select(p => p.pid).ToList();
        }

        /// <summary>
        /// True when 7 Days to Die (or a Proton start of it) is already running; a second copy in the same Proton prefix breaks both.
        /// A Proton start older than two minutes without a game process is not counted: Proton's wrapper waits until every
        /// program in the prefix has ended, so after the game quit it lingers while the singleplayer server still runs.
        /// </summary>
        public static bool AlreadyRunning() => GameProcesses().Any() || ProtonRuns().Any(pid => AgeSeconds(pid) < 120);

        /// <summary>Linux: how long a process has run (from /proc), or 0 when unknown.</summary>
        internal static double AgeSeconds(int pid)
        {
            try
            {
                var stat = File.ReadAllText($"/proc/{pid}/stat");
                var fields = stat.Substring(stat.LastIndexOf(')') + 2).Split(' ');
                var startTicks = double.Parse(fields[19], System.Globalization.CultureInfo.InvariantCulture);   // field 22: starttime
                var uptime = double.Parse(File.ReadAllText("/proc/uptime").Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
                return Math.Max(0, uptime - startTicks / 100.0);   // USER_HZ is 100 on Linux
            }
            catch { return 0; }
        }

        /// <summary>Linux: the program and arguments of a process, or null when it is gone.</summary>
        internal static string[] ArgvOf(int pid)
        {
            try
            {
                var raw = File.ReadAllText($"/proc/{pid}/cmdline");
                return raw.Length == 0 ? null : raw.TrimEnd('\0').Split('\0');
            }
            catch { return null; }
        }

        private static IEnumerable<(int pid, string[] argv)> LinuxProcesses()
        {
            foreach (var d in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(d), out var pid)) continue;
                string raw;
                try { raw = File.ReadAllText(Path.Combine(d, "cmdline")); } catch { continue; }
                if (raw.Length == 0) continue;
                yield return (pid, raw.TrimEnd('\0').Split('\0'));
            }
        }

        /// <summary>
        /// Ends Day8 NUI engines (Day8Nui.exe and its Chromium processes from the launcher's nui folder) that are still
        /// running while no game runs: a game that froze or was killed while the engine was hung must not leave its pages
        /// holding memory into the next start. Only call it when no game is running: a running game owns its engine.
        /// Returns how many processes were ended.
        /// </summary>
        public static int StopLeftoverNui()
        {
            var stopped = 0;
            foreach (var pid in LeftoverNui())
            {
                try { using var p = Process.GetProcessById(pid); p.Kill(); stopped++; }
                catch (Exception) { }
            }
            if (stopped > 0) LauncherLog.Write($"stopped {stopped} leftover NUI engine process(es)");
            return stopped;
        }

        /// <summary>Running Day8Nui.exe and CefSharp.BrowserSubprocess.exe processes whose program is in the launcher's nui folder.</summary>
        public static List<int> LeftoverNui()
        {
            var root = NuiPackage.Root();
            var list = new List<int>();
            if (GameInstall.IsWindows)
            {
                foreach (var name in new[] { "Day8Nui", "CefSharp.BrowserSubprocess" })
                    foreach (var p in Process.GetProcessesByName(name))
                        using (p)
                        {
                            string path = null;
                            try { path = p.MainModule?.FileName; } catch { }
                            if (path != null && IsNuiProgram(path, root)) list.Add(p.Id);
                        }
                return list;
            }
            foreach (var (pid, argv) in LinuxProcesses())
                if (argv.Length > 0 && IsNuiProgram(argv[0], root)) list.Add(pid);
            return list;
        }

        /// <summary>
        /// A program of the NUI package: Day8Nui.exe or CefSharp.BrowserSubprocess.exe inside <paramref name="nuiRoot"/>.
        /// Under Proton the program is a Windows path (Z:\home\...), so both separators and the Z: drive are accepted.
        /// </summary>
        internal static bool IsNuiProgram(string program, string nuiRoot)
        {
            if (string.IsNullOrEmpty(program) || string.IsNullOrEmpty(nuiRoot)) return false;
            var prog = program.Replace('\\', '/');
            if (prog.Length > 2 && prog[1] == ':' && (prog[0] == 'Z' || prog[0] == 'z') && !GameInstall.IsWindows) prog = prog.Substring(2);
            var name = prog.Substring(prog.LastIndexOf('/') + 1);
            if (!name.Equals("Day8Nui.exe", StringComparison.OrdinalIgnoreCase) && !name.Equals("CefSharp.BrowserSubprocess.exe", StringComparison.OrdinalIgnoreCase)) return false;
            var dir = nuiRoot.Replace('\\', '/').TrimEnd('/') + "/";
            return prog.StartsWith(dir, GameInstall.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        internal static bool Alive(int pid)
        {
            if (!GameInstall.IsWindows) return Directory.Exists($"/proc/{pid}");
            try { return !Process.GetProcessById(pid).HasExited; } catch { return false; }
        }
    }
}
