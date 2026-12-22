using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Day8.Launcher;

namespace Day8.Checks
{
    // The launcher's own parts of the shared check classes (Checks/ holds the parts day8-core has too).

    public sealed partial class ContentCatalog
    {
        /// <summary>The singleplayer server's resources (in load order, the switched-off ones after) and the player's own mods.</summary>
        public static ContentCatalog ForSingleplayer(GameInstall g, IEnumerable<string> loadOrder = null)
        {
            var c = new ContentCatalog { CanSwitch = true, CanConvert = true, Rules = LoadOrder.Read() };
            List<(string name, string dir, bool on, bool converted)> res;
            try { res = LocalServer.Resources(); } catch { res = new List<(string, string, bool, bool)>(); }
            var order = (loadOrder ?? res.Where(r => r.on).Select(r => r.name)).ToList();
            foreach (var r in res.OrderBy(r => { var i = order.FindIndex(n => n.Equals(r.name, StringComparison.OrdinalIgnoreCase)); return i < 0 ? int.MaxValue : i; }))
                c.Entries.Add(ResourceEntry(r.name, r.dir, r.on));
            try
            {
                foreach (var m in ModScanner.PlayerMods(g).Where(m => m.Kind == ModKind.Xml))
                {
                    if (c.Entries.Any(e => e.Kind == SourceKind.Mod && e.Name.Equals(m.Name, StringComparison.OrdinalIgnoreCase))) continue;
                    var resName = LegacyConverter.ResourceName(m);
                    c.Entries.Add(new Entry
                    {
                        Name = m.Name, Dir = m.Dir, Kind = SourceKind.Mod, On = false, LegacyXml = true,
                        HasResource = c.Entries.Any(e => e.Kind == SourceKind.Resource && e.Name.Equals(resName, StringComparison.OrdinalIgnoreCase)),
                    });
                }
            }
            catch { }
            return c;
        }
    }

    public static partial class LoadOrder
    {
        /// <summary>Singleplayer: next to the local server's day8.cfg, where Day8Core reads it too.</summary>
        public static string FilePath() => Path.Combine(LocalServer.Dir(), FileName);
        public static List<Rule> Read() => Read(FilePath());
        /// <summary>Null when it worked, else why load-order.txt was not changed.</summary>
        public static string SetAfter(string later, string earlier) => SetAfter(later, earlier, FilePath());
        /// <summary>Null when it worked, else why load-order.txt was not changed.</summary>
        public static string Remove(string later, string earlier) => Remove(later, earlier, FilePath());
    }

    /// <summary>The launcher keeps the last game's report and the game being played, and what "start anyway" accepted.</summary>
    public static partial class CrashCheck
    {
        // ------------------------------------------------------------------ the last game's report

        public static string LastReportPath() => Path.Combine(GameStarter.LogDir(), "last-game-check.json");
        public static string SessionPath() => Path.Combine(GameStarter.LogDir(), "last-game.json");

        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            IncludeFields = true, WriteIndented = true, Converters = { new JsonStringEnumConverter() },
        };

        public static string Serialize(CheckReport r) => JsonSerializer.Serialize(r, Json);
        public static CheckReport Deserialize(string json) => JsonSerializer.Deserialize<CheckReport>(json, Json);

        /// <summary>Keeps the report of the last game (shown on the Singleplayer page until the player closes it).</summary>
        public static void SaveLast(CheckReport r)
        {
            try { Directory.CreateDirectory(GameStarter.LogDir()); File.WriteAllText(LastReportPath(), Serialize(r)); }
            catch (Exception e) { LauncherLog.Write("crash check: could not save the report: " + e.Message); }
        }

        public static CheckReport LoadLast()
        {
            try { return File.Exists(LastReportPath()) ? Deserialize(File.ReadAllText(LastReportPath())) : null; }
            catch { return null; }
        }

        public static void DismissLast() { try { File.Delete(LastReportPath()); } catch { } }

        // ------------------------------------------------------------------ the game being played

        /// <summary>A game the launcher started: checked once it has ended (also at the next launcher start).</summary>
        public sealed class Session
        {
            /// <summary>"singleplayer" or "server".</summary>
            public string What { get; set; }
            public string ServerName { get; set; }
            public DateTime Started { get; set; }
            public bool Checked { get; set; }
        }

        public static void StartSession(string what, string serverName)
        {
            try
            {
                Directory.CreateDirectory(GameStarter.LogDir());
                File.WriteAllText(SessionPath(), JsonSerializer.Serialize(new Session { What = what, ServerName = serverName, Started = DateTime.UtcNow }));
            }
            catch (Exception e) { LauncherLog.Write("crash check: could not note the game: " + e.Message); }
        }

        public static Session PendingSession()
        {
            try
            {
                if (!File.Exists(SessionPath())) return null;
                var s = JsonSerializer.Deserialize<Session>(File.ReadAllText(SessionPath()));
                return s == null || s.Checked ? null : s;
            }
            catch { return null; }
        }

        public static void MarkChecked(Session s)
        {
            if (s == null) return;
            s.Checked = true;
            try { File.WriteAllText(SessionPath(), JsonSerializer.Serialize(s)); } catch { }
        }

        // ------------------------------------------------------------------ acknowledged conflicts

        /// <summary>Conflicts the player chose to start with anyway: the question before a start does not come back for them.</summary>
        public static string AcknowledgedPath() => Path.Combine(LocalServer.Dir(), "checks-accepted.txt");

        public static HashSet<string> Acknowledged()
        {
            try { return File.Exists(AcknowledgedPath()) ? new HashSet<string>(File.ReadAllLines(AcknowledgedPath()).Where(l => l.Length > 0)) : new HashSet<string>(); }
            catch { return new HashSet<string>(); }
        }

        public static void Acknowledge(IEnumerable<Finding> findings)
        {
            try
            {
                var set = Acknowledged();
                foreach (var f in findings) set.Add(f.Key ?? CheckReport.MakeKey(f));
                Directory.CreateDirectory(LocalServer.Dir());
                File.WriteAllLines(AcknowledgedPath(), set.OrderBy(x => x, StringComparer.Ordinal).Take(2000));
            }
            catch { }
        }
    }
}
