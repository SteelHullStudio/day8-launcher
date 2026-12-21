using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Day8.Launcher
{
    /// <summary>
    /// Reads a 7 Days to Die log after a game (the game's Player.log, or the singleplayer server's log) and finds what went
    /// wrong, in plain words, with the lines that prove it: a crash or running out of memory, XML changes of a mod that did
    /// not apply or broke, a config file the game could not load (and the item, block or entity class that was missing),
    /// files of a mod that is not loaded, a mod with code, exceptions in a mod's code, and errors of Day8 resources. The
    /// messages are the game's own (its XmlPatcher and loaders) and Day8Core's ([Day8Core] [resource] on the server,
    /// [Day8] [resource] in the game). Nothing is sent anywhere.
    /// </summary>
    public static class GameLogCheck
    {
        public sealed class Options
        {
            /// <summary>Shown in the lines that prove a finding ("Player.log").</summary>
            public string LogName = "the game's log";
            /// <summary>The player's game (a log without a normal end means it crashed) or the singleplayer server.</summary>
            public bool Server;
            /// <summary>The game has ended: a game log without its normal end means a crash (or the game was killed).</summary>
            public bool GameEnded = true;
            /// <summary>Joined someone else's server: its resources are the server owner's, not the player's.</summary>
            public bool ServerJoin;
            /// <summary>The player's resources and mods: who adds or mentions a name. May be null.</summary>
            public ContentIndex Index;
        }

        private sealed class Entry
        {
            public int Line;
            public string Level;
            public string Msg;
            public readonly List<string> More = new List<string>();
        }

        private static readonly Regex HeadRx = new Regex(@"^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d) +(\d+(?:\.\d+)?) +([A-Z]{3}) (.*)$");
        // The game's XML patcher and loader (Assembly-CSharp, XmlPatcher and WorldStaticData).
        private static readonly Regex PatchRx = new Regex(@"^XML patch for ""(?<file>[^""]+)"" from mod ""(?<mod>[^""]+)"" did not apply: (?<what>.*?) \(line (?<line>\d+) at pos (?<pos>\d+)\)\s*$");
        private static readonly Regex PatchErrRx = new Regex(@"^XML\.Patch \((?<src>.+?), line (?<line>\d+) at pos (?<pos>\d+)\): (?<what>.*)$");
        private static readonly Regex PatchingRx = new Regex(@"^XML loader: Patching '(?<file>[^']+)' from mod '(?<mod>[^']+)' failed:?\s*(?<why>.*)$");
        private static readonly Regex PatchFileRx = new Regex(@"^XML loader: Loading XML patch file '(?<file>[^']+)' from mod '(?<mod>[^']+)' failed:?\s*(?<why>.*)$");
        private static readonly Regex LoadFailRx = new Regex(@"^XML loader: Loading and parsing '(?<file>[^']+)' failed:?\s*(?<why>.*)$");
        private static readonly Regex XpathAttrRx = new Regex(@"xpath\s*=\s*(?:""(?<x>[^""]*)""|'(?<x>[^']*)')");
        private static readonly Regex XmlLineRx = new Regex(@"[Ll]ine (?<l>\d+), position (?<p>\d+)");
        // The game's mod loader.
        private static readonly Regex ModRefRx = new Regex(@"\[MODS\] Mod reference for a mod that is not loaded: '(?<mod>[^']+)'");
        private static readonly Regex ModEventRx = new Regex(@"Error while executing ModEvent ""(?<ev>[^""]+)"" on mod ""(?<mod>[^""]+)""");
        private static readonly Regex FolderRx = new Regex(@"^\[MODS\]\s+Trying to load from folder: '(?<folder>[^']+)'");
        private static readonly Regex AssemblyRx = new Regex(@"^\[MODS\]\s+Loaded assembly (?<asm>\S+) \(in (?<path>.+)\)\s*$");
        private static readonly Regex LoadedModRx = new Regex(@"^\[MODS\]\s+Loaded Mod: (?<name>.+?) \((?<ver>[^)]*)\)\s*$");
        private static readonly Regex ModsDirRx = new Regex(@"[\\/]Mods[\\/](?<folder>[^\\/]+)[\\/]");
        // Day8Core: resources on the server ([Day8Core] [name]) and in the game ([Day8] [name]), content resources.
        private static readonly Regex ResRx = new Regex(@"^\[(?<who>Day8Core|Day8)\] \[(?<res>[A-Za-z0-9_.\-]+)\] (?<msg>.*)$");
        private static readonly Regex ResMissingRx = new Regex(@"^\[Day8Core\] resource '(?<res>[^']+)' not found");
        private static readonly Regex ResDupRx = new Regex(@"^\[Day8Core\] duplicate resource name '(?<res>[^']+)' in (?<sub>.+?), ignored");
        private static readonly Regex ResLoopRx = new Regex(@"^\[Day8Core\] dependency loop at '(?<res>[^']+)'");
        private static readonly Regex ContentRx = new Regex(@"^\[Day8\] content: (?<res>[A-Za-z0-9_.\-]+)(?<rest>(?::| refused| has| says).*)$");
        private static readonly Regex ContentResRx = new Regex(@"^\[Day8\] content resource (?<res>[A-Za-z0-9_.\-]+)(?<rest>(?::| is made| not loaded).*)$");
        private static readonly Regex ContentCheckRx = new Regex(@"^\[Day8\] content check (?<res>[A-Za-z0-9_.\-]+): (?<what>.*)$");
        private static readonly Regex LuaWhereRx = new Regex(@"@?(?<res>[A-Za-z0-9_.\-]+)/(?<file>[^:()\s]+\.lua):(?:\((?<l1>\d+)[,)]|(?<l2>\d+):)");
        // Stack frames: Mono ("  at Ns.Type.Method (...)") and Unity ("Ns.Type:Method(...)").
        private static readonly Regex FrameRx = new Regex(@"^\s*at (?:\(wrapper [^)]*\) )?(?<sig>[^\s(]+)");
        private static readonly Regex UnityFrameRx = new Regex(@"^(?<sig>[A-Za-z_<][\w.`+<>\[\],]*):(?<m>[\w<>`.|]+)\s?\(");
        private static readonly Regex NativeFrameRx = new Regex(@"^\s*0x[0-9A-Fa-f]+ \((?<mod>[^)]+)\)");

        /// <summary>Names the game reports missing, and what kind of thing they are (the tag the mods' XML uses).</summary>
        private static readonly (Regex rx, string tag)[] MissingRx =
        {
            (new Regex(@"No item/block with name '(?<n>[^']+)' existing"), "item"),
            (new Regex(@"No item/block/material with name '(?<n>[^']+)'"), "item"),
            (new Regex(@"Could not find Extends block (?<n>[^\s'""]+)"), "block"),
            (new Regex(@"Did not find 'extends' entity '(?<n>[^']+)'"), "entity_class"),
            (new Regex(@"Element with name ""(?<n>[^""]+)"" not found \(referencing"), null),
            (new Regex(@"No item class '(?<n>[^']+)'"), "item"),
            (new Regex(@"Block ""(?<n>[^""]+)"" \(\d+\) used in prefab is unknown"), "block"),
            (new Regex(@"Block (?<n>\S+) used in prefab not found in loaded XMLs"), "block"),
        };
        private static readonly Regex DuplicateRx = new Regex(@"Duplicate (?<what>block|lootlist entry|dialog entry|npc entry) with (?:name|id) '?(?<n>[^\s']+)'?");

        /// <summary>The game's own chatter: never a mod's problem, never counted.</summary>
        private static readonly string[] Noise =
        {
            "[EOS", "[HResult]", "[Discord]", "[XBL]", "[Platform]", "[BACKTRACE]", "[Steamworks", "[Party]", "[Twitch]", "[GameSense]", "[EAC]",
            "[Auth]", "[Kraken]", "[PlayerDataStorage]", "[Achievements]", "Command line argument", "[NET] ", "[Web]", "[PROPS]",
        };

        private static readonly string[] CrashMarks = { "Crash!!!", "OUTPUTTING STACK TRACE", "A crash has been intercepted by the crash handler", "Native Crash Reporting", "Got a SIGSEGV", "Got a SIGABRT", "wine: Unhandled page fault", "wine: Unhandled exception" };
        private static readonly string[] MemoryMarks = { "Could not allocate memory", "System out of memory", "OutOfMemoryException", "Out of memory!" };
        /// <summary>Code that is part of every Day8 game: the game's own Harmony and Day8Core.</summary>
        private static readonly string[] OwnCode = { ModScanner.GameHarmony, ModScanner.Day8CoreName };

        /// <summary>A log larger than this is read at its start and its end only (mod loading and XML errors; the crash).</summary>
        public const long BigLog = 64L * 1024 * 1024, BigLogPart = 24L * 1024 * 1024;

        public static CheckReport Analyze(string file, Options o)
        {
            var lines = new List<(int, string)>();
            var skipped = false;
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var length = fs.Length;
                using var sr = new StreamReader(fs);
                string l;
                long at = 0;
                var n = 0;
                while ((l = sr.ReadLine()) != null)
                {
                    n++;
                    // A long session can leave hundreds of MB: the middle is only counted (line numbers stay right).
                    if (length > BigLog && at > BigLogPart && at < length - BigLogPart) { skipped = true; at += l.Length + 1; continue; }
                    at += l.Length + 1;
                    lines.Add((n, l));
                }
            }
            catch (Exception e) { LauncherLog.Write("crash check: could not read " + file + ": " + e.Message); }
            o ??= new Options();
            if (o.LogName == new Options().LogName) o.LogName = Path.GetFileName(file);
            var r = Analyze(lines, o);
            r.Logs.Add(file + (skipped ? " (start and end; the middle of this very long log was skipped)" : ""));
            return r;
        }

        public static CheckReport Analyze(IList<string> lines, Options o) => Analyze((lines ?? new List<string>()).Select((l, i) => (i + 1, l)).ToList(), o);

        /// <summary>The lines with their line numbers (a gap in the numbers: lines that were not read).</summary>
        public static CheckReport Analyze(List<(int no, string text)> lines, Options o)
        {
            o ??= new Options();
            var r = new CheckReport { What = o.Server ? "the singleplayer server" : "the game", Checked = DateTime.UtcNow };
            var entries = Parse(lines, out var raw);
            if (entries.Count == 0 && raw.Count == 0) return r;

            // The mods that loaded, in order, and which mod folder each assembly came from.
            var loadedMods = new List<string>();
            var asmMod = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var folderName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string folder = null;
            foreach (var e in entries)
            {
                Match m;
                if ((m = FolderRx.Match(e.Msg)).Success) folder = m.Groups["folder"].Value;
                else if ((m = LoadedModRx.Match(e.Msg)).Success)
                {
                    var n = m.Groups["name"].Value.Trim();
                    if (!loadedMods.Contains(n, StringComparer.OrdinalIgnoreCase)) loadedMods.Add(n);
                    if (folder != null) folderName[folder] = n;
                    folder = null;
                }
                else if ((m = AssemblyRx.Match(e.Msg)).Success)
                {
                    var f = ModsDirRx.Match(m.Groups["path"].Value.Replace('\\', '/') + "/");
                    asmMod[m.Groups["asm"].Value] = f.Success ? f.Groups["folder"].Value : folder ?? "";
                }
            }
            var index = o.Index;
            var catalog = index?.Catalog;
            SourceKind KindOf(string name)
            {
                var c = catalog?.Find(name);
                if (c != null) return c.Kind;
                return o.Server || name == null ? SourceKind.Resource : SourceKind.Mod;
            }
            string Ev(Entry e, string text = null) => Line(o.LogName, e.Line, e.Level, text ?? e.Msg);

            // Lines already used as the reason of another finding (the exception after "XML loader: ... failed").
            var used = new HashSet<Entry>();
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (used.Contains(e)) continue;
                var msg = e.Msg;
                Match m;
                Entry Next(Func<Entry, bool> test, int within = 4)
                {
                    for (int j = i + 1; j < entries.Count && j <= i + within; j++)
                        if (test(entries[j])) { used.Add(entries[j]); return entries[j]; }
                    return null;
                }
                string Reason(Entry x) => x == null ? null : string.Join(" ", new[] { x.Msg }.Concat(x.More.TakeWhile(l => !FrameRx.IsMatch(l) && !UnityFrameRx.IsMatch(l)).Take(2))).Trim();

                // ---------------- the game's XML patcher
                if ((m = PatchRx.Match(msg)).Success)
                {
                    var mod = m.Groups["mod"].Value; var file = m.Groups["file"].Value;
                    var xpath = XpathAttrRx.Match(m.Groups["what"].Value).Groups["x"].Value;
                    var (tag, name) = ConflictCheck.Target(xpath);
                    var why = ConflictCheck.Missing(tag, name, mod, loadedMods, index);
                    var thing = xpath.Length > 0 ? ConflictCheck.DescribeXpath(xpath) : "something";
                    var f = new Finding
                    {
                        Severity = Severity.Warning, Kind = FindingKind.PatchNotApplied, Source = mod, SourceKind = KindOf(mod), Other = why?.Other,
                        Thing = file + ":" + thing, Title = $"A change in {mod} found nothing to change",
                        Detail = $"{mod} changes {thing} in {file}, but that did not exist" +
                                 (why?.Text ?? " in your game: the mod may be made for another game version, or for a mod you do not have") +
                                 $". The game skipped this change, so that part of {mod} does nothing.",
                        Lines = { Ev(e) },
                    };
                    (f.File, f.Line) = ModFile(catalog, mod, file, int.Parse(m.Groups["line"].Value));
                    if (why?.Fix != null) f.Fixes.Add(why.Fix);
                    r.Add(f);
                    continue;
                }
                if ((m = PatchErrRx.Match(msg)).Success)
                {
                    var mod = ModOf(m.Groups["src"].Value, catalog, loadedMods);
                    var file = Path.GetFileName(m.Groups["src"].Value.Replace('\\', '/'));
                    var f = new Finding
                    {
                        Severity = Severity.Error, Kind = FindingKind.PatchFailed, Source = mod ?? "", SourceKind = mod == null ? SourceKind.Unknown : KindOf(mod),
                        Thing = file + ":" + m.Groups["what"].Value,
                        Title = mod != null ? $"A change in {mod} is broken" : "A mod has a broken XML change",
                        Detail = $"The game could not use a change to {file}" + (mod != null ? $" from {mod}" : $" ({m.Groups["src"].Value})") + $": {ConflictCheck.Sentence(m.Groups["what"].Value)} It skipped that change.",
                        Lines = { Ev(e) },
                    };
                    if (mod != null) (f.File, f.Line) = ModFile(catalog, mod, file, int.Parse(m.Groups["line"].Value));
                    r.Add(f);
                    continue;
                }
                if ((m = PatchingRx.Match(msg)).Success || (m = PatchFileRx.Match(msg)).Success)
                {
                    var broken = msg.Contains("Loading XML patch file");
                    var mod = m.Groups["mod"].Value; var file = m.Groups["file"].Value;
                    var exc = Next(x => x.Level == "EXC" || x.Level == "ERR");
                    var why = m.Groups["why"].Value.Length > 0 ? m.Groups["why"].Value : Reason(exc) ?? "no reason given";
                    var f = new Finding
                    {
                        Severity = Severity.Error, Kind = broken ? FindingKind.PatchFileBroken : FindingKind.PatchFailed, Source = mod, SourceKind = KindOf(mod),
                        Thing = file, Title = broken ? $"{file} of {mod} is not valid XML" : $"{mod} broke {file}",
                        Detail = broken
                            ? $"The game could not read {mod}'s {file} and skipped all of it: {ConflictCheck.Sentence(why)}"
                            : $"Applying {mod}'s changes to {file} failed: {ConflictCheck.Sentence(why)} The rest of its changes to {file} were not made.",
                        Lines = { Ev(e) },
                    };
                    if (exc != null) f.Lines.Add(Ev(exc, Reason(exc)));
                    var xl = XmlLineRx.Match(why);
                    (f.File, f.Line) = ModFile(catalog, mod, file, xl.Success ? int.Parse(xl.Groups["l"].Value) : 0);
                    r.Add(f);
                    continue;
                }
                if ((m = LoadFailRx.Match(msg)).Success)
                {
                    var file = m.Groups["file"].Value;
                    var exc = Next(x => x.Level == "EXC" || x.Level == "ERR");
                    var why = m.Groups["why"].Value.Length > 0 ? m.Groups["why"].Value : Reason(exc) ?? "no reason given";
                    var f = LoadFailed(file, why, index, loadedMods, KindOf);
                    f.Lines.Add(Ev(e));
                    if (exc != null) f.Lines.Add(Ev(exc, Reason(exc)));
                    r.Add(f);
                    continue;
                }
                // ---------------- the game's mod loader
                if ((m = ModRefRx.Match(msg)).Success)
                {
                    var missing = m.Groups["mod"].Value;
                    var users = index == null ? new List<SourceContent>() : index.Catalog.Entries.Select(index.Get)
                        .Where(c => c != null && c.ModfolderRefs.Contains(missing) && (loadedMods.Count == 0 || loadedMods.Contains(c.Name, StringComparer.OrdinalIgnoreCase))).ToList();
                    var user = users.FirstOrDefault()?.Name;
                    r.Add(new Finding
                    {
                        Severity = Severity.Error, Kind = FindingKind.ModReferenceMissing, Source = user ?? "", SourceKind = user != null ? KindOf(user) : SourceKind.Unknown,
                        Missing = missing, Other = user != null ? missing : null, Thing = missing,
                        Title = user != null ? $"{user} needs {missing}, which is not loaded" : $"Files of {missing} are missing",
                        Detail = (user != null ? $"{string.Join(", ", users.Select(u => u.Name))} use{(users.Count == 1 ? "s" : "")} pictures, models or sounds from {missing}" : $"A mod uses pictures, models or sounds from {missing}") +
                                 $", but {missing} is not loaded. Those show up missing: white icons, invisible models, no sound.",
                        Lines = { Ev(e) },
                    });
                    continue;
                }
                if ((m = AssemblyRx.Match(msg)).Success)
                {
                    var asm = m.Groups["asm"].Value;
                    var dir = asmMod.TryGetValue(asm, out var d) ? d : "";
                    if (dir.Length == 0 || OwnCode.Contains(dir, StringComparer.OrdinalIgnoreCase)) continue;
                    var mod = folderName.TryGetValue(dir, out var n) ? n : dir;
                    r.Add(new Finding
                    {
                        Severity = Severity.Error, Kind = FindingKind.CodeModLoaded, Source = mod, SourceKind = SourceKind.Mod, Thing = "code",
                        Title = $"{mod} has code (DLL) and was loaded",
                        Detail = $"Day8 never runs DLL mods, but {asm}.dll from the mod folder {dir} came into the game. Take {dir} out of that Mods folder; with it, the game is not a clean Day8 game.",
                        Lines = { Ev(e) },
                    });
                    continue;
                }
                if ((m = ModEventRx.Match(msg)).Success)
                {
                    var mod = m.Groups["mod"].Value;
                    var f = new Finding
                    {
                        Severity = Severity.Error, Kind = FindingKind.ModException, Source = mod, SourceKind = SourceKind.Mod, Thing = m.Groups["ev"].Value,
                        Title = $"The code of {mod} failed",
                        Detail = $"{mod} ran into an error in its code ({m.Groups["ev"].Value}): {ConflictCheck.Sentence(e.More.FirstOrDefault() ?? "no reason given")} " +
                                 "Day8 never runs DLL mods: take it out of the Mods folder.",
                        Lines = { Ev(e) },
                    };
                    f.Lines.AddRange(e.More.Take(5).Select(l => "    " + l.Trim()));
                    r.Add(f);
                    continue;
                }
                // ---------------- Day8 resources and content
                if ((m = ResRx.Match(msg)).Success)
                {
                    var res = m.Groups["res"].Value; var text = m.Groups["msg"].Value;
                    var client = m.Groups["who"].Value == "Day8";
                    var isError = e.Level == "ERR" || e.Level == "EXC" || (client && e.Level == "WRN" && LooksLikeError(text));
                    if (e.Level == "INF" || e.Level == "LOG") continue;
                    var where = LuaWhereRx.Match(text);
                    var f = new Finding
                    {
                        Severity = isError ? Severity.Error : Severity.Info, Kind = text.StartsWith(ResourceManifestName + ":") ? FindingKind.ResourceNotLoaded : FindingKind.ResourceError,
                        Source = res, SourceKind = SourceKind.Resource, Thing = Strip(text),
                        Title = isError ? $"{res} has an error{(client ? " in your game" : o.Server ? " on the singleplayer server" : "")}" : $"{res}: {ConflictCheck.Short(text, 90)}",
                        Detail = isError
                            ? $"{ConflictCheck.Sentence(text)} {(o.ServerJoin ? "This resource belongs to the server: tell its owner." : $"Part of {res} may not work.")}"
                            : ConflictCheck.Sentence(text),
                        Lines = { Ev(e) },
                    };
                    if (where.Success)
                    {
                        var entry = catalog?.Resource(res);
                        var rel = where.Groups["file"].Value;
                        var lineNo = int.Parse(where.Groups["l1"].Success ? where.Groups["l1"].Value : where.Groups["l2"].Value);
                        if (entry?.Dir != null) { f.File = Path.Combine(entry.Dir, rel.Replace('/', Path.DirectorySeparatorChar)); f.Line = lineNo; }
                        f.Detail = $"{ConflictCheck.Sentence(text)} (in {rel}, line {lineNo}). " + (o.ServerJoin ? "This resource belongs to the server: tell its owner." : $"Part of {res} may not work.");
                    }
                    r.Add(f);
                    continue;
                }
                if ((m = ResMissingRx.Match(msg)).Success || (m = ResLoopRx.Match(msg)).Success)
                {
                    var res = m.Groups["res"].Value;
                    var loop = msg.Contains("dependency loop");
                    r.Add(new Finding
                    {
                        Severity = Severity.Error, Kind = FindingKind.ResourceNotLoaded, Source = res, SourceKind = SourceKind.Resource, Missing = loop ? null : res, Thing = loop ? "loop" : "missing",
                        Title = loop ? $"{res} was not started: its dependencies go round in a circle" : $"{res} was not started: it is not there",
                        Detail = loop ? $"{res} needs a resource that (through others) needs {res} again, so none of them can start first." : $"day8.cfg asks for {res}, but there is no resource of that name in the resources folder.",
                        Lines = { Ev(e) },
                    });
                    continue;
                }
                if ((m = ResDupRx.Match(msg)).Success)
                {
                    var res = m.Groups["res"].Value;
                    r.Add(new Finding
                    {
                        Severity = Severity.Warning, Kind = FindingKind.ResourceNotLoaded, Source = res, SourceKind = SourceKind.Resource, Thing = "duplicate",
                        Title = $"There are two resources called {res}",
                        Detail = $"The one in {m.Groups["sub"].Value} was ignored. Remove one of the two folders.",
                        Lines = { Ev(e) },
                    });
                    continue;
                }
                if (((m = ContentResRx.Match(msg)).Success || (m = ContentRx.Match(msg)).Success) && (e.Level == "ERR" || e.Level == "WRN"))
                {
                    var res = m.Groups["res"].Value;
                    var rest = m.Groups["rest"].Value.TrimStart(':', ' ');
                    var notLoaded = msg.Contains("not loaded") || msg.Contains("refused");
                    r.Add(new Finding
                    {
                        Severity = e.Level == "ERR" ? Severity.Error : Severity.Warning, Kind = notLoaded ? FindingKind.ResourceNotLoaded : FindingKind.ResourceContent,
                        Source = res, SourceKind = SourceKind.Resource, Thing = Strip(rest),
                        Title = notLoaded ? $"The game content of {res} was not loaded" : $"The game content of {res} has a problem",
                        Detail = ConflictCheck.Sentence(rest),
                        Lines = { Ev(e) },
                    });
                    continue;
                }
                if ((m = ContentCheckRx.Match(msg)).Success && e.Level == "WRN")
                {
                    var res = m.Groups["res"].Value;
                    r.Add(new Finding
                    {
                        Severity = Severity.Warning, Kind = FindingKind.ResourceContent, Source = res, SourceKind = SourceKind.Resource, Thing = Strip(m.Groups["what"].Value),
                        Title = $"Something of {res} did not arrive in the game",
                        Detail = $"{ConflictCheck.Sentence(m.Groups["what"].Value)} It shows up missing (a white icon, a key instead of a text, an invisible model).",
                        Lines = { Ev(e) },
                    });
                    continue;
                }
                if ((m = DuplicateRx.Match(msg)).Success && (e.Level == "ERR" || e.Level == "WRN" || e.Level == "EXC"))
                {
                    var name = m.Groups["n"].Value;
                    var tag = m.Groups["what"].Value == "block" ? "block" : m.Groups["what"].Value == "lootlist entry" ? "lootgroup" : null;
                    var adders = index?.WhoAdds(tag, name).Where(c => loadedMods.Count == 0 || loadedMods.Contains(c.Name, StringComparer.OrdinalIgnoreCase)).ToList() ?? new List<SourceContent>();
                    var who = adders.LastOrDefault()?.Name;
                    r.Add(new Finding
                    {
                        Severity = Severity.Warning, Kind = FindingKind.Duplicate, Source = who ?? "", SourceKind = who != null ? KindOf(who) : SourceKind.Unknown,
                        Other = adders.Count > 1 ? adders[0].Name : null, Thing = name,
                        Title = who != null ? $"{who} adds {m.Groups["what"].Value} {name} a second time" : $"There are two of {m.Groups["what"].Value} {name}",
                        Detail = $"The game found {m.Groups["what"].Value} {name} twice" + (adders.Count > 0 ? $" (added by {string.Join(" and ", adders.Select(a => a.Name))})" : "") + ". It keeps only one, so one of them does not work as meant.",
                        Lines = { Ev(e) },
                    });
                    continue;
                }

                // ---------------- exceptions and other errors
                if (e.Level == "EXC" || e.Level == "ERR")
                {
                    if (Noise.Any(n => msg.StartsWith(n, StringComparison.Ordinal))) continue;
                    var missing = MissingRx.Select(x => (x.rx.Match(msg + " " + string.Join(" ", e.More.Take(2))), x.tag)).FirstOrDefault(x => x.Item1.Success);
                    if (missing.Item1 != null && missing.Item1.Success)
                    {
                        r.Add(MissingThing(missing.Item1.Groups["n"].Value, missing.tag, msg, index, loadedMods, KindOf, Ev(e)));
                        continue;
                    }
                    var frames = e.More.Select(l => FrameRx.Match(l)).Where(x => x.Success).Select(x => x.Groups["sig"].Value)
                        .Concat(e.More.Select(l => UnityFrameRx.Match(l)).Where(x => x.Success).Select(x => x.Groups["sig"].Value)).ToList();
                    string Root(string sig) => sig.Split('.')[0].Split('+')[0].Split('`')[0];
                    var modFrame = frames.FirstOrDefault(s => asmMod.TryGetValue(Root(s), out var dd) && dd.Length > 0 && !OwnCode.Contains(dd, StringComparer.OrdinalIgnoreCase));
                    if (modFrame != null)
                    {
                        var dir = asmMod[Root(modFrame)];
                        var mod = folderName.TryGetValue(dir, out var n) ? n : dir;
                        var f = new Finding
                        {
                            Severity = Severity.Error, Kind = FindingKind.ModException, Source = mod, SourceKind = SourceKind.Mod, Thing = Strip(msg),
                            Title = $"The code of {mod} failed",
                            Detail = $"An error in the game came from the code of {mod} ({modFrame}): {ConflictCheck.Sentence(msg)} Day8 never runs DLL mods: take it out of the Mods folder.",
                            Lines = { Ev(e) },
                        };
                        f.Lines.AddRange(e.More.Take(4).Select(l => "    " + l.Trim()));
                        r.Add(f);
                        continue;
                    }
                    if (frames.Any(s => Root(s) == ModScanner.Day8CoreName) || msg.StartsWith("[Day8", StringComparison.Ordinal))
                    {
                        var f = new Finding
                        {
                            Severity = Severity.Warning, Kind = FindingKind.Day8Error, Source = "Day8", SourceKind = SourceKind.Day8, Thing = Strip(msg),
                            Title = "Day8 reported an error",
                            Detail = $"{ConflictCheck.Sentence(Strip(msg).Trim())} This is in Day8 itself, not in one of your mods: if it keeps coming back, send the report to Day8 support.",
                            Lines = { Ev(e) },
                        };
                        f.Lines.AddRange(e.More.Take(3).Select(l => "    " + l.Trim()));
                        r.Add(f);
                        continue;
                    }
                    r.OtherErrors++;
                }
                else if (e.Level == "WRN")
                {
                    var missing = MissingRx.Select(x => (x.rx.Match(msg), x.tag)).FirstOrDefault(x => x.Item1.Success);
                    if (missing.Item1 != null && missing.Item1.Success) r.Add(MissingThing(missing.Item1.Groups["n"].Value, missing.tag, msg, index, loadedMods, KindOf, Ev(e)));
                }
            }

            Crash(r, entries, raw, o, loadedMods, catalog, Ev);
            CrashCheck.Collapse(r);
            if (catalog != null) CrashCheck.PlanFixes(r, catalog);
            return r;
        }

        private const string ResourceManifestName = "resource.lua";

        /// <summary>A resource warning in the game that is really an error (a Lua error with its place, a stopped script).</summary>
        internal static bool LooksLikeError(string text) =>
            LuaWhereRx.IsMatch(text) || Regex.IsMatch(text, @"\b(error|attempt to|nil value|bad argument|stack overflow|ran past its budget|runaway|stopped after|failed|exception|not running)\b", RegexOptions.IgnoreCase);

        /// <summary>A message without numbers and quotes around them: the same error at another place is the same problem.</summary>
        private static string Strip(string s) => Regex.Replace(s ?? "", @"\d+", "#");

        private static string Line(string log, int n, string level, string msg) => $"{log} line {n}: {level} {ConflictCheck.Short(msg, 300)}";

        private static List<Entry> Parse(List<(int no, string text)> lines, out List<(int line, string text)> raw)
        {
            var list = new List<Entry>();
            raw = new List<(int, string)>();
            Entry cur = null;
            var last = 0;
            foreach (var (no, text) in lines)
            {
                // Lines after a gap (a skipped middle) never belong to the entry before it.
                if (no != last + 1) cur = null;
                last = no;
                var l = (text ?? "").TrimEnd('\r');
                var m = HeadRx.Match(l);
                if (m.Success)
                {
                    cur = new Entry { Line = no, Level = m.Groups[3].Value, Msg = m.Groups[4].Value };
                    list.Add(cur);
                    continue;
                }
                raw.Add((no, l));
                if (cur != null && cur.More.Count < 60 && l.Length > 0) cur.More.Add(l);
            }
            return list;
        }

        /// <summary>The mod named in an XML.Patch line: the mod itself, or the folder under Mods/ or the resources folder in a path.</summary>
        private static string ModOf(string src, ContentCatalog catalog, List<string> loadedMods)
        {
            src = (src ?? "").Trim();
            if (catalog?.Find(src) != null || loadedMods.Contains(src, StringComparer.OrdinalIgnoreCase)) return src;
            var p = "/" + src.Replace('\\', '/').TrimStart('/');
            foreach (var rx in new[] { @"/Mods/(?<n>[^/]+)/", @"/resources/(?:\[[^\]]+\]/)*(?<n>[^/\[\]]+)/", @"/content/(?<n>[^/]+)/Config/" })
            {
                var m = Regex.Match(p, rx);
                if (m.Success) return folderToName(m.Groups["n"].Value);
            }
            return null;
            string folderToName(string f) => loadedMods.FirstOrDefault(x => x.Equals(f, StringComparison.OrdinalIgnoreCase)) ?? f;
        }

        /// <summary>The file of a mod's change: its Config XML (line as the game gave it), or for a Lua resource the content script.</summary>
        private static (string file, int line) ModFile(ContentCatalog catalog, string mod, string file, int line)
        {
            var e = catalog?.Find(mod);
            if (e?.Dir == null) return (null, 0);
            var rel = (file ?? "").Replace('/', Path.DirectorySeparatorChar);
            if (e.Kind == SourceKind.Resource && e.LuaContent && !e.LegacyXml)
            {
                var lua = Path.Combine(e.Dir, "content", Path.ChangeExtension(file ?? "", null).Replace('/', '_').ToLowerInvariant() + ".lua");
                return File.Exists(lua) ? (lua, 0) : (null, 0);
            }
            foreach (var root in new[] { Path.Combine(e.Dir, "game", "Config"), Path.Combine(e.Dir, "Config") })
            {
                var f = Path.Combine(root, rel);
                if (File.Exists(f)) return (f, line);
            }
            return (null, 0);
        }

        private static Finding LoadFailed(string file, string why, ContentIndex index, List<string> loadedMods, Func<string, SourceKind> kindOf)
        {
            var missing = MissingRx.Select(x => (x.rx.Match(why ?? ""), x.tag)).FirstOrDefault(x => x.Item1.Success);
            var f = new Finding
            {
                Severity = Severity.Error, Kind = FindingKind.XmlLoadFailed, Source = "", SourceKind = SourceKind.Game, Thing = file + ":" + Strip(why),
                Title = $"The game could not load {file}",
                Detail = $"After all mods changed it, {file} has an error: {ConflictCheck.Sentence(why)} The world cannot load like this.",
            };
            if (missing.Item1 != null && missing.Item1.Success)
            {
                var name = missing.Item1.Groups["n"].Value;
                var m = MissingThing(name, missing.tag, why, index, loadedMods, kindOf, null);
                f.Source = m.Source; f.SourceKind = m.SourceKind; f.Other = m.Other; f.Fixes.AddRange(m.Fixes);
                f.Detail = $"After all mods changed it, {file} has an error: {ConflictCheck.Sentence(why)} {m.Detail} The world cannot load like this.";
            }
            else
            {
                var dup = DuplicateRx.Match(why ?? "");
                if (dup.Success && index != null)
                {
                    var adders = index.WhoAdds(dup.Groups["what"].Value == "block" ? "block" : null, dup.Groups["n"].Value)
                        .Where(c => loadedMods.Count == 0 || loadedMods.Contains(c.Name, StringComparer.OrdinalIgnoreCase)).ToList();
                    if (adders.Count > 0)
                    {
                        f.Source = adders.Last().Name; f.SourceKind = kindOf(f.Source);
                        f.Detail += $" {string.Join(" and ", adders.Select(a => a.Name))} add {dup.Groups["n"].Value}.";
                    }
                }
            }
            return f;
        }

        /// <summary>A name the game could not find: who uses it (the one to blame) and who would add it (turn on, convert).</summary>
        private static Finding MissingThing(string name, string tag, string msg, ContentIndex index, List<string> loadedMods, Func<string, SourceKind> kindOf, string evidence)
        {
            var users = index?.WhoMentions(name).Where(c => (loadedMods.Count == 0 || loadedMods.Contains(c.Name, StringComparer.OrdinalIgnoreCase)) && !c.Defines.Contains(ModContent.Key(tag ?? "", name))).ToList()
                        ?? new List<SourceContent>();
            var user = users.FirstOrDefault(u => u.Entry.Kind == SourceKind.Resource)?.Name ?? users.FirstOrDefault()?.Name;
            var why = ConflictCheck.Missing(tag, name, user, loadedMods, index);
            var word = tag == null ? "the entry" : ConflictCheck.Word(tag);
            var f = new Finding
            {
                Severity = Severity.Error, Kind = FindingKind.MissingThing, Source = user ?? "", SourceKind = user != null ? kindOf(user) : SourceKind.Game, Other = why?.Other,
                Thing = (tag ?? "") + ":" + name,
                Title = user != null ? $"{user} uses {word} {name}, which does not exist" : $"{(tag == null ? "Something" : char.ToUpperInvariant(word[0]) + word.Substring(1))} {name} is missing",
                Detail = $"{(user != null ? $"{string.Join(", ", users.Select(u => u.Name).Distinct())} use{(users.Count == 1 ? "s" : "")}" : "Something uses")} {word} {name}, but nothing adds it" +
                         (why?.Text ?? (user != null ? ": maybe it comes from a mod you do not have, or it was renamed in this game version" : "")) + ".",
            };
            if (evidence != null) f.Lines.Add(evidence);
            if (why?.Fix != null) f.Fixes.Add(why.Fix);
            return f;
        }

        private static void Crash(CheckReport r, List<Entry> entries, List<(int line, string text)> raw, Options o, List<string> loadedMods, ContentCatalog catalog, Func<Entry, string, string> ev)
        {
            var marks = raw.Where(x => CrashMarks.Any(c => x.text.Contains(c))).ToList();
            marks.AddRange(entries.Where(e => CrashMarks.Any(c => e.Msg.Contains(c))).Select(e => (e.Line, e.Msg)));
            var memory = entries.Where(e => MemoryMarks.Any(c => e.Msg.Contains(c)) || e.More.Take(3).Any(l => MemoryMarks.Any(c => l.Contains(c)))).Select(e => (line: e.Line, text: e.Msg))
                .Concat(raw.Where(x => MemoryMarks.Any(c => x.text.Contains(c)))).ToList();
            r.CleanExit = entries.Any(e => e.Msg.Trim() == "OnApplicationQuit") || raw.Any(x => x.text.StartsWith("Memory Statistics:"));
            var ended = !r.CleanExit && o.GameEnded && !o.Server && entries.Count > 0;
            r.Crashed = marks.Count > 0 || (memory.Count > 0 && !r.CleanExit) || ended;
            if (memory.Count > 0)
            {
                var f = new Finding
                {
                    Severity = r.Crashed ? Severity.Crash : Severity.Error, Kind = FindingKind.OutOfMemory, Source = "", SourceKind = SourceKind.Game, Thing = "memory",
                    Title = o.Server ? "The singleplayer server ran out of memory" : "7 Days to Die ran out of memory",
                    Detail = "The PC had no free memory (RAM) left for the game. Close other programs, lower the texture quality in the game's video settings, " +
                             "or turn off resources that add many models or textures.",
                };
                f.Lines.AddRange(memory.Take(3).Select(x => $"{o.LogName} line {x.line}: {ConflictCheck.Short(x.text, 200)}"));
                r.Add(f);
            }
            if (!r.Crashed) return;
            // The native frames tell where it crashed: the graphics driver, Day8 NUI, the game's scripts.
            var modules = raw.Select(x => NativeFrameRx.Match(x.text)).Where(m => m.Success).Select(m => m.Groups["mod"].Value).Distinct().Take(12).ToList();
            string where = null;
            if (modules.Any(m => Regex.IsMatch(m, @"^(nvwgf2umx|nvoglv|nvd3dum|nvlddmkm|atiumd|atio6axx|amdxx|amdvlk|igd10|igd11|igd12|igxelp|dxgi|d3d11|d3d12|vulkan-1)", RegexOptions.IgnoreCase)))
                where = "The crash was in the graphics driver: update it, or lower the game's video settings.";
            else if (modules.Any(m => m.StartsWith("Day8Nui", StringComparison.OrdinalIgnoreCase) || m.StartsWith("libcef", StringComparison.OrdinalIgnoreCase)))
                where = "The crash was in Day8 NUI, the engine that draws Day8 screens: send the report to Day8 support.";
            else if (modules.Any(m => m.StartsWith("mono", StringComparison.OrdinalIgnoreCase)))
                where = "The crash was in the game's script engine (Mono): often a mod's code, or memory running out.";
            // What was happening just before: the last lines that are not the game's own chatter.
            var lastIdx = entries.Count - 1;
            var tail = entries.Where(e => !Noise.Any(n => e.Msg.StartsWith(n, StringComparison.Ordinal))).Skip(Math.Max(0, entries.Count(e => !Noise.Any(n => e.Msg.StartsWith(n, StringComparison.Ordinal))) - 6)).ToList();
            string last = null;
            foreach (var e in entries.Skip(Math.Max(0, lastIdx - 20)).Reverse())
            {
                var m = ResRx.Match(e.Msg);
                if (m.Success) { last = m.Groups["res"].Value; break; }
            }
            r.CrashReason = memory.Count > 0 ? "it ran out of memory" : marks.Count > 0 ? (where ?? "a crash in the game") : "it stopped without closing normally";
            var c = new Finding
            {
                Severity = Severity.Crash, Kind = FindingKind.Crash, Source = "", SourceKind = SourceKind.Game, Thing = "crash", Other = last,
                Title = marks.Count > 0 ? (o.Server ? "The singleplayer server crashed" : "7 Days to Die crashed") : "7 Days to Die stopped without closing normally",
                Detail = (marks.Count > 0 ? "The game crashed. " : "The game ended without its normal shutdown: it crashed, froze and was ended, or the PC cut it off. ") +
                         (where != null ? where + " " : "") +
                         (last != null ? $"The last thing in the log came from {last}: if it happens again at the same moment, turn {last} off and try again. " : "") +
                         "The last lines before the end are below.",
            };
            c.Lines.AddRange(marks.Take(3).Select(x => $"{o.LogName} line {x.line}: {ConflictCheck.Short(x.text, 200)}"));
            if (modules.Count > 0) c.Lines.Add("crashed in: " + string.Join(", ", modules.Take(6)));
            c.Lines.AddRange(tail.Select(e => ev(e, null)));
            var lastRes = catalog?.Resource(last);
            if (lastRes != null && lastRes.On && catalog.Singleplayer && !o.ServerJoin) c.Fixes.Add(new Fix { Kind = FixKind.TurnOff, Target = last, Label = $"Turn {last} off" });
            r.Add(c);
        }

        /// <summary>The reports of the game's log and the server's log as one (the game's crash counts).</summary>
        public static CheckReport Merge(CheckReport game, CheckReport server)
        {
            if (server == null) return game;
            if (game == null) return server;
            foreach (var f in server.Findings) game.Add(f);
            game.Logs.AddRange(server.Logs);
            game.OtherErrors += server.OtherErrors;
            game.Crashed |= server.Crashed;
            game.CrashReason ??= server.CrashReason;
            return game;
        }
    }
}
