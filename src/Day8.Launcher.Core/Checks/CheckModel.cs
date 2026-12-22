// Shared file: day8-launcher (src/Day8.Launcher.Core/Checks) and day8-core (src/Day8Core/Checks) hold the same file.
// Change both together; the local tests of each repository compare the two copies when the other checkout is at hand.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Day8.Checks
{
    /// <summary>How bad a finding is. Lower is worse (sorting).</summary>
    public enum Severity { Crash = 0, Error = 1, Warning = 2, Info = 3 }

    public enum FindingKind
    {
        // After a game: the game's log and the server's log.
        Crash, OutOfMemory, PatchNotApplied, PatchFailed, PatchFileBroken, XmlLoadFailed, MissingThing, ModReferenceMissing,
        CodeModLoaded, ModException, ResourceError, ResourceNotLoaded, ResourceContent, Day8Error,
        // Before a start: the XML of every mod and resource against each other and against the game.
        SameValue, RemovedChanged, Duplicate, TargetMissing, MissingReference, NeedsMod, BrokenXml, BadPatch,
    }

    /// <summary>What a finding is about: a Day8 resource, a game mod, Day8 itself, the game, or nobody known.</summary>
    public enum SourceKind { Resource, Mod, Day8, Game, Unknown }

    public enum FixKind
    {
        /// <summary>Switch the resource off (the launcher's singleplayer, or a server's day8.cfg).</summary>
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

    /// <summary>Something the player or server owner can pick to fix a finding.</summary>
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

    /// <summary>One problem, in plain words, with the lines that prove it and the fixes that can be picked.</summary>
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
        /// <summary>A mod that is not loaded: the fixes look for it (turn it on, convert it).</summary>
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
        /// <summary>The fixes the check itself chose; Fixes is planned from them and from what is on this machine now.</summary>
        public List<Fix> Suggested = new List<Fix>();
        public bool Planned;

        public override string ToString() => $"{Severity} {Kind} {Source}: {Title}";

        /// <summary>The thing without its file ("blocks.xml:block x" → "block x").</summary>
        public string ThingText() => Thing == null ? "" : Regex.Replace(Thing, @"^[\w/]+\.xml:", "");

        /// <summary>A copy with its own lists (the fixes themselves are never changed, so they are shared).</summary>
        public Finding Copy()
        {
            var f = (Finding)MemberwiseClone();
            f.Lines = new List<string>(Lines);
            f.Fixes = new List<Fix>(Fixes);
            f.AlsoAbout = new List<string>(AlsoAbout);
            f.Suggested = new List<Fix>(Suggested);
            return f;
        }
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
        /// <summary>What was checked: "singleplayer", "server", "before start", "the server", ...</summary>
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
        /// <summary>What the check itself could not do (a file it could not read), for the curious.</summary>
        public List<string> Notes = new List<string>();

        public bool HasProblems => Crashed || Findings.Any(f => f.Severity <= Severity.Error);
        public int Count(Severity s) => Findings.Count(f => f.Severity == s);

        /// <summary>A copy with copies of its findings.</summary>
        public CheckReport Copy()
        {
            var r = (CheckReport)MemberwiseClone();
            r.Logs = new List<string>(Logs);
            r.Findings = Findings.Select(f => f.Copy()).ToList();
            r.Notes = new List<string>(Notes);
            return r;
        }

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

        /// <summary>One line for a status bar.</summary>
        public string Summary()
        {
            var errors = Findings.Count(f => f.Severity <= Severity.Error);
            var warnings = Count(Severity.Warning);
            var who = Findings.Where(f => f.Severity <= Severity.Error && !string.IsNullOrEmpty(f.Source)).Select(f => f.Source).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
            var parts = new List<string>();
            if (Crashed) parts.Add("it crashed");
            if (errors > 0) parts.Add($"{errors} problem(s)" + (who.Count > 0 ? " (" + string.Join(", ", who) + ")" : ""));
            if (warnings > 0) parts.Add($"{warnings} warning(s)");
            return parts.Count == 0 ? "no problems found" : string.Join(", ", parts);
        }

        /// <summary>
        /// The whole report as text: what someone copies when they share it on purpose (nothing is sent by itself).
        /// <paramref name="by"/> names what made it ("Day8 Launcher 0.6.18").
        /// </summary>
        public string Text(string by = null)
        {
            var sb = new StringBuilder();
            sb.Append(by ?? "Day8").Append(" - check of ").Append(What ?? "a game");
            if (!string.IsNullOrEmpty(ServerName)) sb.Append(" (").Append(ServerName).Append(')');
            sb.Append(", ").Append(Checked.ToLocalTime().ToString("yyyy-MM-dd HH:mm")).Append('\n');
            if (Crashed) sb.Append("It crashed").Append(string.IsNullOrEmpty(CrashReason) ? "" : ": " + CrashReason).Append('\n');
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

        public static string GroupTitle(FindingGroup g)
        {
            switch (g.Kind)
            {
                case SourceKind.Resource: return g.Source + " (resource)";
                case SourceKind.Mod: return g.Source + " (mod)";
                case SourceKind.Day8: return "Day8";
                case SourceKind.Game: return "7 Days to Die";
                default: return string.IsNullOrEmpty(g.Source) ? "Not tied to one mod" : g.Source;
            }
        }

        // ------------------------------------------------------------------ merging repeats

        /// <summary>Adds a finding; the same problem again only raises the count (and keeps the first lines).</summary>
        public void Add(Finding f)
        {
            if (f == null) return;
            if (f.Key == null) f.Key = MakeKey(f);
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
    /// What is on this machine: resources (on or off, converted or not) and mods. The checks use it to tie a log line to a
    /// resource and to offer fixes: switch a resource off or on, load it after another (CanSwitch: the launcher's
    /// singleplayer, a server's admin panel), convert a mod (CanConvert: the launcher).
    /// </summary>
    public sealed partial class ContentCatalog
    {
        public sealed class Entry
        {
            public string Name;
            public string Dir;
            public SourceKind Kind;
            /// <summary>Loaded in the game being checked (a resource: started or ensured; a mod: in the game's Mods folder).</summary>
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
        /// <summary>Resources can be switched off and on and loaded after another here.</summary>
        public bool CanSwitch;
        /// <summary>Mods can be converted here (the launcher).</summary>
        public bool CanConvert;
        /// <summary>The load order rules in force (LoadOrder), so a fix already made is not offered again.</summary>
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
                var info = File.Exists(f) ? new FileInfo(f) : null;
                // A resource.lua is small; one that is not (a broken or strange file) is only read at its start.
                var text = info == null ? "" : info.Length <= 256 * 1024 ? File.ReadAllText(f) : ReadStart(f, 256 * 1024);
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

        private static string ReadStart(string path, int bytes)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var buf = new byte[bytes];
                var n = fs.Read(buf, 0, buf.Length);
                return Encoding.UTF8.GetString(buf, 0, n);
            }
        }
    }
}
