using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Day8.Launcher
{
    /// <summary>How bad a finding is. Lower is worse (sorting).</summary>
    public enum Severity { Crash = 0, Error = 1, Warning = 2, Info = 3 }

    public enum FindingKind
    {
        // After a game: the game's log and the singleplayer server's log.
        Crash, OutOfMemory, PatchNotApplied, PatchFailed, PatchFileBroken, XmlLoadFailed, MissingThing, ModReferenceMissing,
        CodeModLoaded, ModException, ResourceError, ResourceNotLoaded, ResourceContent, Day8Error,
        // Before a start: the XML of every mod and resource against each other and against the game.
        SameValue, RemovedChanged, Duplicate, TargetMissing, MissingReference, NeedsMod, BrokenXml, BadPatch,
    }

    /// <summary>What a finding is about: a Day8 resource, a game mod, Day8 itself, the game, or nobody known.</summary>
    public enum SourceKind { Resource, Mod, Day8, Game, Unknown }

    public enum FixKind
    {
        /// <summary>Switch the resource off for singleplayer (LocalServer.SetResourceOn).</summary>
        TurnOff,
        /// <summary>Switch a resource on that is off.</summary>
        TurnOn,
        /// <summary>Load Target after Other (LoadOrder).</summary>
        LoadAfter,
        /// <summary>Convert the player's mod Target (it is not a resource yet).</summary>
        Convert,
        /// <summary>Convert the source mod of the Legacy XML resource Target again, to Lua.</summary>
        ConvertToLua,
        OpenFile,
        OpenFolder,
        /// <summary>Copy the report: for a server's resource (tell its owner) or Day8 itself (Day8 support).</summary>
        CopyReport,
    }

    /// <summary>Something the player can pick to fix a finding.</summary>
    public sealed class Fix
    {
        public FixKind Kind;
        public string Label;
        /// <summary>The resource or mod the fix acts on.</summary>
        public string Target;
        /// <summary>LoadAfter: the resource Target loads after.</summary>
        public string Other;
        /// <summary>OpenFile / OpenFolder: the path; OpenFile: the line (0: unknown).</summary>
        public string Path;
        public int Line;

        public override string ToString() => Label;
    }

    /// <summary>One problem, in plain words, with the lines that prove it and the fixes the player can pick.</summary>
    public sealed class Finding
    {
        public Severity Severity;
        public FindingKind Kind;
        /// <summary>The mod or resource it is about (the one to blame); empty for the game itself.</summary>
        public string Source = "";
        public SourceKind SourceKind = SourceKind.Unknown;
        /// <summary>The second mod or resource: the other side of a conflict, the one that adds or removes what is missing.</summary>
        public string Other;
        public string Title;
        public string Detail;
        /// <summary>The file to open (full path) and the line in it, when known.</summary>
        public string File;
        public int Line;
        /// <summary>What it is about in words ("item gunPistol, property Magazine_items").</summary>
        public string Thing;
        /// <summary>A name that does not exist (an item, a block, a mod): the fixes look for who adds it.</summary>
        public string Missing;
        /// <summary>How often the same problem was in the log.</summary>
        public int Count = 1;
        /// <summary>The lines that prove it (log lines with their line number, or the patch).</summary>
        public List<string> Lines = new List<string>();
        public List<Fix> Fixes = new List<Fix>();
        /// <summary>Identity: the same problem again is counted, not listed twice; also what "start anyway" remembers.</summary>
        public string Key;
        /// <summary>Several findings of one kind between the same two folded into this one: the other things it is about.</summary>
        public List<string> AlsoAbout = new List<string>();
        /// <summary>The fixes the check itself chose; Fixes is planned from them and from what is on this PC now.</summary>
        public List<Fix> Suggested = new List<Fix>();
        public bool Planned;

        public override string ToString() => $"{Severity} {Kind} {Source}: {Title}";

        /// <summary>The thing without its file ("blocks.xml:block x" → "block x").</summary>
        public string ThingText() => Thing == null ? "" : System.Text.RegularExpressions.Regex.Replace(Thing, @"^[\w/]+\.xml:", "");
    }

    /// <summary>The findings about one mod or resource.</summary>
    public sealed class FindingGroup
    {
        public string Source;
        public SourceKind Kind;
        public Severity Worst;
        public List<Finding> Findings = new List<Finding>();
    }

    /// <summary>What a check found: after a game (its logs) or before a start (the mods' XML).</summary>
    public sealed class CheckReport
    {
        /// <summary>"singleplayer", "server" or "before start".</summary>
        public string What;
        public string ServerName;
        public DateTime Checked;
        public DateTime? GameStarted;
        public bool Crashed;
        /// <summary>The game closed normally (OnApplicationQuit).</summary>
        public bool CleanExit;
        public string CrashReason;
        /// <summary>The logs or files that were read.</summary>
        public List<string> Logs = new List<string>();
        public List<Finding> Findings = new List<Finding>();
        /// <summary>Errors in the log that no mod or resource caused (the game's own, network, ...).</summary>
        public int OtherErrors;
        /// <summary>Changes the check could not judge (conditions only the game decides, Lua it cannot read).</summary>
        public int Unsure;
        /// <summary>Mods and resources whose XML was compared (before a start).</summary>
        public int Sources;

        public bool HasProblems => Crashed || Findings.Any(f => f.Severity <= Severity.Error);
        public int Count(Severity s) => Findings.Count(f => f.Severity == s);

        /// <summary>Findings per mod or resource, the worst first; inside a group the worst first.</summary>
        public List<FindingGroup> Groups()
        {
            return Findings
                .GroupBy(f => (f.Source ?? "").ToLowerInvariant())
                .Select(g =>
                {
                    var list = g.OrderBy(f => f.Severity).ThenByDescending(f => f.Count).ToList();
                    return new FindingGroup { Source = list[0].Source ?? "", Kind = list[0].SourceKind, Worst = list[0].Severity, Findings = list };
                })
                .OrderBy(g => g.Worst).ThenBy(g => g.Kind == SourceKind.Unknown || g.Kind == SourceKind.Game ? 1 : 0).ThenBy(g => g.Source, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>One line for the status bar.</summary>
        public string Summary()
        {
            var errors = Findings.Count(f => f.Severity <= Severity.Error);
            var warnings = Count(Severity.Warning);
            var who = Findings.Where(f => f.Severity <= Severity.Error && !string.IsNullOrEmpty(f.Source)).Select(f => f.Source).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
            var parts = new List<string>();
            if (Crashed) parts.Add("the game crashed");
            if (errors > 0) parts.Add($"{errors} problem(s)" + (who.Count > 0 ? " (" + string.Join(", ", who) + ")" : ""));
            if (warnings > 0) parts.Add($"{warnings} warning(s)");
            return parts.Count == 0 ? "no problems found" : string.Join(", ", parts);
        }

        /// <summary>The whole report as text: what the player copies when they share it on purpose (nothing is sent by itself).</summary>
        public string Text()
        {
            var sb = new StringBuilder();
            sb.Append("Day8 Launcher ").Append(SelfUpdate.CurrentVersion()).Append(" - check of ").Append(What ?? "a game");
            if (!string.IsNullOrEmpty(ServerName)) sb.Append(" (").Append(ServerName).Append(')');
            sb.Append(", ").Append(Checked.ToLocalTime().ToString("yyyy-MM-dd HH:mm")).Append('\n');
            if (Crashed) sb.Append("The game crashed").Append(string.IsNullOrEmpty(CrashReason) ? "" : ": " + CrashReason).Append('\n');
            foreach (var g in Groups())
            {
                sb.Append('\n').Append(GroupTitle(g)).Append('\n');
                foreach (var f in g.Findings)
                {
                    sb.Append("  [").Append(f.Severity).Append("] ").Append(f.Title).Append(f.Count > 1 ? $" ({f.Count}x)" : "").Append('\n');
                    if (!string.IsNullOrEmpty(f.Detail)) sb.Append("    ").Append(f.Detail.Replace("\n", "\n    ")).Append('\n');
                    foreach (var l in f.Lines.Take(8)) sb.Append("    > ").Append(l).Append('\n');
                }
            }
            if (OtherErrors > 0) sb.Append($"\n{OtherErrors} other error line(s) came from the game itself, not from a mod or resource.\n");
            if (Unsure > 0) sb.Append($"{Unsure} change(s) could not be checked (conditions only the game decides).\n");
            if (Logs.Count > 0) sb.Append("\nRead: ").Append(string.Join(", ", Logs)).Append('\n');
            return sb.ToString();
        }

        public static string GroupTitle(FindingGroup g) => g.Kind switch
        {
            SourceKind.Resource => g.Source + " (resource)",
            SourceKind.Mod => g.Source + " (mod)",
            SourceKind.Day8 => "Day8",
            SourceKind.Game => "7 Days to Die",
            _ => string.IsNullOrEmpty(g.Source) ? "Not tied to one mod" : g.Source,
        };

        // ------------------------------------------------------------------ merging repeats

        /// <summary>Adds a finding; the same problem again only raises the count (and keeps the first lines).</summary>
        public void Add(Finding f)
        {
            if (f == null) return;
            f.Key ??= MakeKey(f);
            var same = Findings.FirstOrDefault(x => x.Key == f.Key);
            if (same != null)
            {
                same.Count += f.Count;
                if (f.Severity < same.Severity) same.Severity = f.Severity;
                return;
            }
            Findings.Add(f);
        }

        private static readonly Regex Numbers = new Regex(@"\d+");

        /// <summary>Kind, who, and the message without numbers (a line number or a count makes no new problem).</summary>
        public static string MakeKey(Finding f) =>
            $"{f.Kind}|{(f.Source ?? "").ToLowerInvariant()}|{(f.Other ?? "").ToLowerInvariant()}|{Numbers.Replace(f.Thing ?? f.Title ?? "", "#")}";
    }

    /// <summary>
    /// What is on this PC: the singleplayer server's resources (on or off, converted or not) and the player's own mods. The
    /// checks use it to tie a log line to a resource and to offer fixes: turn a resource off or on, load it after another,
    /// convert a mod.
    /// </summary>
    public sealed class ContentCatalog
    {
        public sealed class Entry
        {
            public string Name;
            public string Dir;
            public SourceKind Kind;
            /// <summary>Loaded in the game being checked (a resource: not switched off; a mod: in the game's Mods folder).</summary>
            public bool On;
            /// <summary>Made by the launcher's converter (resource.lua has converted_from).</summary>
            public bool Converted;
            /// <summary>legacy 'xml': the mod's own XML in game/ (or the resource root).</summary>
            public bool LegacyXml;
            /// <summary>content_scripts: the Lua content API.</summary>
            public bool LuaContent;
            /// <summary>A converted resource: the name of the mod it came from.</summary>
            public string SourceMod;
            /// <summary>A player mod: it is converted already (a resource of the same name exists).</summary>
            public bool HasResource;

            public override string ToString() => $"{Name} ({Kind}{(On ? "" : ", off")})";
        }

        public readonly List<Entry> Entries = new List<Entry>();
        /// <summary>Singleplayer: resources can be switched off, loaded in another order and converted again.</summary>
        public bool Singleplayer;
        /// <summary>The player's load order rules (singleplayer).</summary>
        public List<LoadOrder.Rule> Rules = new List<LoadOrder.Rule>();

        public Entry Find(string name) =>
            string.IsNullOrEmpty(name) ? null : Entries.FirstOrDefault(e => e.Kind == SourceKind.Resource && e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                                                ?? Entries.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        public Entry Resource(string name) => Entries.FirstOrDefault(e => e.Kind == SourceKind.Resource && e.Name.Equals(name ?? "", StringComparison.OrdinalIgnoreCase));

        private static readonly Regex LegacyRx = new Regex(@"^\s*legacy\s*[('""]+\s*xml\s*['"")]+", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        private static readonly Regex ScriptsRx = new Regex(@"^\s*content_scripts\b", RegexOptions.Multiline);
        private static readonly Regex FromRx = new Regex(@"^\s*converted_from\s*\(?\s*'((?:[^'\\]|\\.)*)'", RegexOptions.Multiline);

        /// <summary>A resource folder as the checks see it (resource.lua tells legacy XML, content scripts and the source mod).</summary>
        public static Entry ResourceEntry(string name, string dir, bool on)
        {
            var e = new Entry { Name = name, Dir = dir, Kind = SourceKind.Resource, On = on };
            try
            {
                var f = Path.Combine(dir, "resource.lua");
                if (!File.Exists(f)) f = Path.Combine(dir, "manifest.lua");
                var text = File.Exists(f) ? File.ReadAllText(f) : "";
                e.LegacyXml = LegacyRx.IsMatch(text);
                e.LuaContent = ScriptsRx.IsMatch(text);
                var m = FromRx.Match(text);
                if (m.Success)
                {
                    e.Converted = true;
                    // "ModName 1.2.3": the mod's name is everything before the last space when a version follows.
                    var v = m.Groups[1].Value.Replace("\\'", "'").Trim();
                    var sp = v.LastIndexOf(' ');
                    e.SourceMod = sp > 0 && char.IsDigit(v[sp + 1]) ? v.Substring(0, sp) : v;
                }
            }
            catch { }
            return e;
        }

        /// <summary>The singleplayer server's resources (in load order, the switched-off ones after) and the player's own mods.</summary>
        public static ContentCatalog ForSingleplayer(GameInstall g, IEnumerable<string> loadOrder = null)
        {
            var c = new ContentCatalog { Singleplayer = true, Rules = LoadOrder.Read() };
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

    /// <summary>
    /// The crash and conflict check (day8 docs/DAY8_PLAN.md section 3): after a game the logs, before a start the XML. This
    /// part decides the fixes a finding offers and keeps the last game's report until the player closes it.
    /// </summary>
    public static class CrashCheck
    {
        // ------------------------------------------------------------------ fixes

        /// <summary>
        /// Fills in the fixes of every finding: what the player can do here. In singleplayer a resource can be switched off
        /// or on, loaded after another, or its mod converted again; a server's resource or Day8 itself gets "copy the
        /// report" (to send on purpose); a file or folder can always be opened.
        /// </summary>
        public static void PlanFixes(CheckReport report, ContentCatalog catalog)
        {
            foreach (var f in report.Findings) PlanFixes(f, catalog);
        }

        public static void PlanFixes(Finding f, ContentCatalog catalog)
        {
            var list = new List<Fix>();
            void Add(Fix x) { if (!list.Any(y => y.Kind == x.Kind && y.Target == x.Target && y.Other == x.Other && y.Path == x.Path)) list.Add(x); }
            // The fixes the check itself chose (load order, turning on what adds a missing thing) are kept apart the first
            // time, so planning again later (a saved report, after the player changed something) starts from them, not from
            // fixes that no longer fit.
            if (!f.Planned) { f.Suggested = f.Fixes.ToList(); f.Planned = true; }
            var sp = catalog?.Singleplayer == true;
            foreach (var x in f.Suggested)
            {
                if (catalog != null)
                {
                    var t = catalog.Resource(x.Target);
                    if (x.Kind == FixKind.TurnOn && (!sp || t == null || t.On)) continue;
                    if (x.Kind == FixKind.TurnOff && (!sp || t == null || !t.On)) continue;
                    if (x.Kind == FixKind.LoadAfter && (!sp || t == null || catalog.Resource(x.Other) == null
                        || catalog.Rules.Any(r => r.Later.Equals(x.Target, StringComparison.OrdinalIgnoreCase) && r.Earlier.Equals(x.Other, StringComparison.OrdinalIgnoreCase)))) continue;
                    if (x.Kind == FixKind.Convert && (!sp || catalog.Entries.Any(e => e.Kind == SourceKind.Mod && e.Name.Equals(x.Target ?? "", StringComparison.OrdinalIgnoreCase) && e.HasResource))) continue;
                }
                Add(x);
            }
            var me = catalog?.Find(f.Source);
            var res = me != null && me.Kind == SourceKind.Resource ? me : null;

            // A missing thing that a switched-off resource or an unconverted mod adds.
            if (!string.IsNullOrEmpty(f.Missing) && catalog != null)
            {
                var r = catalog.Resource(f.Missing);
                if (r != null && !r.On && sp) Add(new Fix { Kind = FixKind.TurnOn, Target = r.Name, Label = $"Turn {r.Name} on" });
                var m = catalog.Entries.FirstOrDefault(e => e.Kind == SourceKind.Mod && e.Name.Equals(f.Missing, StringComparison.OrdinalIgnoreCase));
                if (m != null && !m.HasResource && sp) Add(new Fix { Kind = FixKind.Convert, Target = m.Name, Label = $"Convert your mod {m.Name}" });
            }

            if (res != null && sp && f.SourceKind != SourceKind.Day8)
            {
                if (res.On) Add(new Fix { Kind = FixKind.TurnOff, Target = res.Name, Label = $"Turn {res.Name} off" });
                // XML the game cannot read in a Legacy XML resource made from a mod the player still has: converting it to Lua
                // says exactly which part is wrong (and refuses what it cannot express), instead of the game skipping it.
                var xmlKinds = new[] { FindingKind.PatchFailed, FindingKind.PatchFileBroken, FindingKind.BadPatch, FindingKind.BrokenXml };
                if (res.LegacyXml && res.Converted && xmlKinds.Contains(f.Kind) && catalog.Entries.Any(e => e.Kind == SourceKind.Mod && e.Name.Equals(res.SourceMod ?? "", StringComparison.OrdinalIgnoreCase)))
                    Add(new Fix { Kind = FixKind.ConvertToLua, Target = res.Name, Other = res.SourceMod, Label = "Convert it to Lua" });
            }
            // The other side of a conflict can be switched off too.
            var other = catalog?.Resource(f.Other);
            if (other != null && other.On && sp && IsConflict(f.Kind)) Add(new Fix { Kind = FixKind.TurnOff, Target = other.Name, Label = $"Turn {other.Name} off" });

            if (!string.IsNullOrEmpty(f.File) && File.Exists(f.File))
                Add(new Fix { Kind = FixKind.OpenFile, Path = f.File, Line = f.Line, Label = "Open the file" + (f.Line > 0 ? $" (line {f.Line})" : "") });
            else if (me?.Dir != null && Directory.Exists(me.Dir))
                Add(new Fix { Kind = FixKind.OpenFolder, Path = me.Dir, Label = "Open its folder" });

            // Nothing on this PC to change: a server's resource or Day8 itself. The player can share the report on purpose.
            if (f.SourceKind == SourceKind.Day8 || (!sp && f.SourceKind == SourceKind.Resource))
                Add(new Fix { Kind = FixKind.CopyReport, Label = f.SourceKind == SourceKind.Day8 ? "Copy the report (for Day8 support)" : "Copy the report (for the server's owner)" });
            f.Fixes = list;
        }

        public static bool IsConflict(FindingKind k) => k == FindingKind.SameValue || k == FindingKind.RemovedChanged || k == FindingKind.Duplicate;

        /// <summary>
        /// Folds many findings of one kind between the same two (a mod made for another game version misses fifty targets; two
        /// mods that do the same job clash on eighteen blocks) into one finding that lists the things. Fewer than
        /// <paramref name="min"/> stay as they are.
        /// </summary>
        public static void Collapse(CheckReport r, int min = 2)
        {
            var foldable = new[] { FindingKind.SameValue, FindingKind.RemovedChanged, FindingKind.Duplicate, FindingKind.TargetMissing, FindingKind.PatchNotApplied, FindingKind.MissingReference, FindingKind.NeedsMod, FindingKind.ModReferenceMissing };
            var groups = r.Findings.Where(f => foldable.Contains(f.Kind) && f.AlsoAbout.Count == 0)
                .GroupBy(f => (f.Kind, (f.Source ?? "").ToLowerInvariant(), (f.Other ?? "").ToLowerInvariant())).Where(g => g.Count() >= min).ToList();
            foreach (var g in groups)
            {
                var list = g.OrderBy(f => f.Severity).ToList();
                var first = list[0];
                var n = list.Count;
                var all = new Finding
                {
                    Severity = first.Severity, Kind = first.Kind, Source = first.Source, SourceKind = first.SourceKind, Other = first.Other, Missing = first.Missing,
                    File = first.File, Line = first.Line, Thing = first.Thing, Count = list.Sum(f => f.Count), Key = first.Key + "|all",
                    Title = first.Kind switch
                    {
                        FindingKind.SameValue => $"{first.Source} and {first.Other} change the same {n} things",
                        FindingKind.RemovedChanged => $"{first.Other} removes {n} things that {first.Source} adds or changes",
                        FindingKind.Duplicate => first.Other == "the game" ? $"{first.Source} adds {n} things the game already has" : $"{first.Source} adds {n} things that {first.Other} adds too",
                        FindingKind.MissingReference => $"{first.Source} uses {n} things that do not exist",
                        FindingKind.NeedsMod => $"{first.Source} needs {first.Other}",
                        FindingKind.ModReferenceMissing => string.IsNullOrEmpty(first.Source) ? $"Files of {n} mods are missing" : $"{first.Source} needs {n} mods that are not loaded",
                        _ => $"{n} changes in {first.Source} find nothing to change",
                    },
                    Detail = first.Detail + $" The same goes for {n - 1} more: " + string.Join(", ", list.Skip(1).Select(f => f.ThingText()).Distinct().Take(12)) + (n > 13 ? ", …" : "") + ".",
                };
                all.AlsoAbout.AddRange(list.Skip(1).Select(f => f.ThingText()));
                foreach (var f in list) foreach (var l in f.Lines.Take(2)) if (all.Lines.Count < 14 && !all.Lines.Contains(l)) all.Lines.Add(l);
                foreach (var f in list)
                    foreach (var x in f.Planned ? f.Suggested : f.Fixes)
                    {
                        // One file to open is enough (the first); other fixes once each.
                        if ((x.Kind == FixKind.OpenFile || x.Kind == FixKind.OpenFolder) && all.Fixes.Any(y => y.Kind == x.Kind)) continue;
                        if (!all.Fixes.Any(y => y.Kind == x.Kind && y.Target == x.Target && y.Other == x.Other && y.Path == x.Path)) all.Fixes.Add(x);
                    }
                var at = r.Findings.IndexOf(first);
                foreach (var f in list) r.Findings.Remove(f);
                r.Findings.Insert(Math.Min(at, r.Findings.Count), all);
            }
        }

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
