using System;
using Day8.Checks;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Day8.Launcher
{
    /// <summary>
    /// Where 7 Days to Die writes its logs. Started by the launcher (not by the game's own launcher) the game writes Unity's
    /// Player.log (Player-prev.log the time before) in LocalLow\The Fun Pimps\7 Days To Die, and keeps copies in
    /// %APPDATA%\7DaysToDie\BacktraceLogs; started by its own launcher it writes %APPDATA%\7DaysToDie\logs\output_log_client__*.txt.
    /// A crash leaves a folder in %TEMP%\The Fun Pimps\7 Days To Die\Crashes. On Linux all of these sit in the game's Proton
    /// prefix (compatdata/251570/pfx/drive_c/users/steamuser). The singleplayer server writes singleplayer/logs/server-*.log.
    /// </summary>
    public static class GameLogs
    {
        /// <summary>The Windows user folder the game sees: the real one, or the Proton prefix's steamuser.</summary>
        public static string GameUserDir(GameInstall g)
        {
            if (GameInstall.IsWindows) return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return string.IsNullOrEmpty(g?.CompatDataPath) ? null : Path.Combine(g.CompatDataPath, "pfx", "drive_c", "users", "steamuser");
        }

        /// <summary>Unity's log folder of the game (Player.log, Player-prev.log).</summary>
        public static string PlayerLogDir(GameInstall g)
        {
            var u = GameUserDir(g);
            return u == null ? null : Path.Combine(u, "AppData", "LocalLow", "The Fun Pimps", "7 Days To Die");
        }

        /// <summary>The game's own user data folder (%APPDATA%\7DaysToDie).</summary>
        public static string GameDataDir(GameInstall g)
        {
            if (GameInstall.IsWindows) return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "7DaysToDie");
            var u = GameUserDir(g);
            return u == null ? null : Path.Combine(u, "AppData", "Roaming", "7DaysToDie");
        }

        /// <summary>Where Unity puts crash reports (one folder per crash).</summary>
        public static string CrashesDir(GameInstall g)
        {
            if (GameInstall.IsWindows) return Path.Combine(Path.GetTempPath(), "The Fun Pimps", "7 Days To Die", "Crashes");
            var u = GameUserDir(g);
            return u == null ? null : Path.Combine(u, "AppData", "Local", "Temp", "The Fun Pimps", "7 Days To Die", "Crashes");
        }

        /// <summary>Every log the game may have written, newest first.</summary>
        public static List<string> ClientLogs(GameInstall g)
        {
            var list = new List<string>();
            void Add(string dir, string pattern)
            {
                try { if (dir != null && Directory.Exists(dir)) list.AddRange(Directory.GetFiles(dir, pattern)); } catch { }
            }
            var unity = PlayerLogDir(g);
            if (unity != null) { Add(unity, "Player.log"); Add(unity, "Player-prev.log"); }
            var data = GameDataDir(g);
            if (data != null) { Add(Path.Combine(data, "BacktraceLogs"), "Player-*.log"); Add(Path.Combine(data, "logs"), "output_log*.txt"); }
            // Started with the Day8 profile as its user data folder (singleplayer, or to leave code mods out).
            Add(Path.Combine(LocalServer.ProfileDir(), "BacktraceLogs"), "Player-*.log");
            Add(Path.Combine(LocalServer.ProfileDir(), "logs"), "output_log*.txt");
            return list.Distinct().OrderByDescending(f => { try { return File.GetLastWriteTimeUtc(f); } catch { return DateTime.MinValue; } }).ToList();
        }

        /// <summary>
        /// The log of the game that started at <paramref name="startedUtc"/>: Player.log when it was written since then, else
        /// the newest other one written since then. Null when the game wrote nothing since (another log would be another game).
        /// </summary>
        public static string ClientLogSince(GameInstall g, DateTime startedUtc)
        {
            var since = startedUtc - TimeSpan.FromMinutes(2);
            // Written since then, and a Day8 game (not one started from Steam later): Day8Core loaded, or Day8's own arguments.
            bool Fresh(string f) { try { return File.GetLastWriteTimeUtc(f) >= since && IsDay8Log(f); } catch { return false; } }
            var all = ClientLogs(g);
            var player = all.FirstOrDefault(f => Path.GetFileName(f).Equals("Player.log", StringComparison.OrdinalIgnoreCase));
            if (player != null && Fresh(player)) return player;
            return all.FirstOrDefault(Fresh);
        }

        /// <summary>True when the log is of a game with Day8 (its start: Day8Core loaded, or the launcher's -day8 arguments).</summary>
        public static bool IsDay8Log(string file)
        {
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var buf = new byte[Math.Min(fs.Length, 512 * 1024)];
                var n = fs.Read(buf, 0, buf.Length);
                var head = System.Text.Encoding.UTF8.GetString(buf, 0, n);
                return head.Contains("Loaded Mod: Day8Core") || head.Contains("-day8join=") || head.Contains("-day8content=") || head.Contains("[Day8]");
            }
            catch { return false; }
        }

        /// <summary>The singleplayer server's newest log written since <paramref name="startedUtc"/>, or null.</summary>
        public static string ServerLogSince(DateTime startedUtc)
        {
            try
            {
                var dir = LocalServer.LogDir();
                if (!Directory.Exists(dir)) return null;
                var since = startedUtc - TimeSpan.FromMinutes(2);
                return Directory.GetFiles(dir, "server-*.log").Where(f => !Path.GetFileName(f).StartsWith("server-start"))
                    .Select(f => (f, t: File.GetLastWriteTimeUtc(f))).Where(x => x.t >= since).OrderByDescending(x => x.t).Select(x => x.f).FirstOrDefault();
            }
            catch { return null; }
        }

        /// <summary>A crash report folder Unity made since <paramref name="startedUtc"/>, or null.</summary>
        public static string CrashReportSince(GameInstall g, DateTime startedUtc)
        {
            try
            {
                var dir = CrashesDir(g);
                if (dir == null || !Directory.Exists(dir)) return null;
                return Directory.GetDirectories(dir).Select(d => (d, t: Directory.GetLastWriteTimeUtc(d)))
                    .Where(x => x.t >= startedUtc - TimeSpan.FromMinutes(1)).OrderByDescending(x => x.t).Select(x => x.d).FirstOrDefault();
            }
            catch { return null; }
        }

        /// <summary>
        /// The check after a game: the game's log (and the singleplayer server's log), read against the player's resources
        /// and mods. <paramref name="ended"/>: the game is not running any more. Null when there is no log of that game.
        /// </summary>
        public static CheckReport CheckGame(GameInstall g, CrashCheck.Session s, ContentCatalog catalog, bool ended)
        {
            var started = s?.Started ?? DateTime.UtcNow - TimeSpan.FromHours(12);
            var client = ClientLogSince(g, started);
            var server = s?.What == "singleplayer" ? ServerLogSince(started) : null;
            if (client == null && server == null) return null;
            ContentIndex index = null;
            if (catalog != null)
            {
                var on = new HashSet<string>(catalog.Entries.Where(e => e.On).Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
                var cfg = g?.GameDir != null ? Path.Combine(g.GameDir, "Data", "Config") : null;
                index = new ContentIndex(catalog, ModContent.GameFiles(cfg), on.Contains, XmlConditions.Human(GameVersion.MajorMinor(g)));
            }
            var join = s?.What == "server";
            CheckReport report = null;
            if (client != null)
                report = GameLogCheck.Analyze(client, new GameLogCheck.Options { GameEnded = ended, Index = index, ServerJoin = join });
            if (server != null)
                report = GameLogCheck.Merge(report, GameLogCheck.Analyze(server, new GameLogCheck.Options { Server = true, GameEnded = ended, Index = index }));
            var crash = CrashReportSince(g, started);
            if (crash != null && report != null)
            {
                report.Logs.Add(crash);
                if (!report.Crashed)
                {
                    report.Crashed = true;
                    report.CrashReason ??= "Unity wrote a crash report";
                    report.Add(new Finding
                    {
                        Severity = Severity.Crash, Kind = FindingKind.Crash, Source = "", SourceKind = SourceKind.Game, Thing = "crash",
                        Title = "7 Days to Die crashed", Detail = "The game wrote a crash report. Its folder holds the details (crash.dmp, error.log).",
                        Fixes = { new Fix { Kind = FixKind.OpenFolder, Path = crash, Label = "Open the crash report" } },
                    });
                }
            }
            if (report == null) return null;
            report.What = s?.What ?? "the last game";
            report.ServerName = s?.ServerName;
            report.GameStarted = s?.Started;
            report.Checked = DateTime.UtcNow;
            CrashCheck.Collapse(report);
            if (catalog != null) CrashCheck.PlanFixes(report, catalog);
            return report;
        }
    }
}
