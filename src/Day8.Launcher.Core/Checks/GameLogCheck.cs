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
            /// <summary>What the log is of, in the titles: null = "7 Days to Die", or "the singleplayer server" for a server log.</summary>
            public string Subject;
            /// <summary>A log without its normal end means a crash; null: only a game log after the game ended.</summary>
            public bool? EndMeansCrash;
        }

        private sealed class Entry
        {
            public int Line;
            public string Level;
            public string Msg;
            public readonly List<string> More = new List<string>();
            /// <summary>Taken as the reason of the finding before it (the exception after "XML loader: ... failed").</summary>
            public bool Used;
            /// <summary>Chat or a HUD report: what players wrote.</summary>
            public bool Player;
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
        private static readonly Regex ModEventRx = new Regex(@"^(?:\[MODS\] )?(?:ModError: )?(?:\[MODS\] )?Error while executing ModEvent ""(?<ev>[^""]+)"" on mod ""(?<mod>[^""]+)""");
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

        /// <summary>
        /// What players typed (chat) and what their game sent (a HUD report): never proof of anything, whatever it says.
        /// </summary>
        private static readonly string[] PlayerText = { "Chat (from ", "Chat handled by mod ", "[Day8Core] hud report from " };

        internal static bool IsPlayerText(string msg) => msg != null && PlayerText.Any(p => msg.StartsWith(p, StringComparison.Ordinal));

        /// <summary>A line number from the log; a number too big for one (a forged line) counts as no line.</summary>
        private static int Num(string s) => int.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;

        private static readonly string[] CrashMarks = { "Crash!!!", "OUTPUTTING STACK TRACE", "A crash has been intercepted by the crash handler", "Native Crash Reporting", "Got a SIGSEGV", "Got a SIGABRT", "wine: Unhandled page fault", "wine: Unhandled exception" };
        private static readonly string[] MemoryMarks = { "Could not allocate memory", "System out of memory", "OutOfMemoryException", "Out of memory!" };
        /// <summary>Code that is part of every Day8 game: the game's own Harmony and Day8Core.</summary>
        private static readonly string[] OwnCode = { "0_TFP_Harmony", "Day8Core" };

        /// <summary>A log larger than this is read at its start and its end only (mod loading and XML errors; the crash).</summary>
        public const long BigLog = 64L * 1024 * 1024, BigLogPart = 24L * 1024 * 1024;
        /// <summary>The longest line the check looks at: a broken log can hold one line of many MB, of which only the start counts.</summary>
        public const int MaxLine = 16 * 1024;

        /// <summary>One finished log (the game that ended). A very long one is read at its start and its end; the middle is only counted.</summary>
        public static CheckReport Analyze(string file, Options o)
        {
            o ??= new Options();
            if (o.LogName == new Options().LogName) o.LogName = Path.GetFileName(file);
            var scan = new Scanner(o);
            var skipped = false;
            string error = null;
            try
            {
                var reader = new LogReader(file);
                var length = reader.Length();
                if (length > BigLog)
                {
                    reader.Read(scan.Feed, BigLogPart);
                    reader.Count(length - BigLogPart);
                    skipped = true;
                }
                reader.Read(scan.Feed);
                reader.Flush(scan.Feed);
            }
            catch (Exception e) { error = e.Message; }
            var r = scan.Report();
            r.Logs.Add(file + (skipped ? " (start and end; the middle of this very long log was skipped)" : ""));
            if (error != null) r.Notes.Add("could not read " + file + ": " + error);
            return r;
        }

        public static CheckReport Analyze(IList<string> lines, Options o)
        {
            var scan = new Scanner(o);
            var n = 0;
            foreach (var l in lines ?? new List<string>()) scan.Feed(++n, l);
            return scan.Report();
        }

        /// <summary>The lines with their line numbers (a gap in the numbers: lines that were not read).</summary>
        public static CheckReport Analyze(List<(int no, string text)> lines, Options o)
        {
            var scan = new Scanner(o);
            foreach (var (no, text) in lines ?? new List<(int, string)>()) scan.Feed(no, text);
            return scan.Report();
        }

        private const string ResourceManifestName = "resource.lua";

        /// <summary>A resource warning in the game that is really an error (a Lua error with its place, a stopped script).</summary>
        internal static bool LooksLikeError(string text) =>
            LuaWhereRx.IsMatch(text) || Regex.IsMatch(text, @"\b(error|attempt to|nil value|bad argument|stack overflow|ran past its budget|runaway|stopped after|failed|exception|not running)\b", RegexOptions.IgnoreCase);

        /// <summary>A message without numbers and quotes around them: the same error at another place is the same problem.</summary>
        private static string Strip(string s) => Regex.Replace(s ?? "", @"\d+", "#");

        private static string Line(string log, int n, string level, string msg) => $"{log} line {n}: {level} {ConflictCheck.Short(msg, 300)}";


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


        /// <summary>
        /// The check fed line by line: a log read in parts, also one the game is still writing. What it found so far is in
        /// Report(), and it can be fed more after that. Memory stays small: the findings, a few entries of look-ahead, the last
        /// lines before the end, and lines longer than MaxLine are cut.
        /// </summary>
        public sealed class Scanner
        {
            private const int Ahead = 4;
            private readonly Options _o;
            private readonly CheckReport _r;
            private ContentIndex _index;
            private ContentCatalog _catalog;
            private readonly List<Entry> _window = new List<Entry>();
            private Entry _cur;
            private int _lastNo;
            private readonly List<string> _loadedMods = new List<string>();
            private readonly Dictionary<string, string> _asmMod = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, string> _folderName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            private string _folder;
            private readonly List<(int line, string text)> _marks = new List<(int, string)>(), _memory = new List<(int, string)>();
            private readonly List<string> _modules = new List<string>();
            private readonly List<Entry> _lastAny = new List<Entry>(), _lastShown = new List<Entry>();
            private bool _clean, _any;

            /// <summary>Lines fed so far.</summary>
            public long Lines { get; private set; }

            public Scanner(Options o)
            {
                _o = o ?? new Options();
                _index = _o.Index;
                _catalog = _index?.Catalog;
                _r = new CheckReport { What = Subject, Checked = DateTime.UtcNow };
            }

            private string Subject => _o.Subject ?? (_o.Server ? "the singleplayer server" : "7 Days to Die");

            /// <summary>What is on the machine now (resources come and go while a server runs): used for the lines still to come.</summary>
            public void UseIndex(ContentIndex index)
            {
                _index = index;
                _catalog = index?.Catalog;
            }
            private static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

            public void Feed(int no, string text)
            {
                Lines++;
                // Lines after a gap (a skipped middle) never belong to the entry before it.
                if (no != _lastNo + 1) _cur = null;
                _lastNo = no;
                var l = (text ?? "").TrimEnd('\r');
                if (l.Length > MaxLine) l = l.Substring(0, MaxLine);
                var m = HeadRx.Match(l);
                if (m.Success)
                {
                    var e = new Entry { Line = no, Level = m.Groups[3].Value, Msg = m.Groups[4].Value };
                    _any = true;
                    // Chat and HUD reports: what players wrote, so not judged (and nothing after it either, until the next entry).
                    if (IsPlayerText(e.Msg)) { e.Used = true; e.Player = true; }
                    else Context(e);
                    Watch(e);
                    _window.Add(e);
                    _cur = e;
                    // An entry is judged once a few more have come: its own lines (a stack) are complete then, and the
                    // reason that follows it (the exception after "XML loader: ... failed") is in sight.
                    while (_window.Count > Ahead) Step();
                    return;
                }
                if (_cur != null && _cur.Player) return;
                Raw(no, l);
                if (_cur != null && _cur.More.Count < 60 && l.Length > 0) _cur.More.Add(l);
            }

            /// <summary>What was found so far. The scanner can be fed more afterwards (the entries still waiting are judged now).</summary>
            public CheckReport Report()
            {
                while (_window.Count > 0) Step();
                var r = _r.Copy();
                Crash(r);
                CrashCheck.Collapse(r);
                if (_catalog != null) CrashCheck.PlanFixes(r, _catalog);
                return r;
            }

            /// <summary>The mods that loaded, in order, and which mod folder each assembly came from.</summary>
            private void Context(Entry e)
            {
                Match m;
                if ((m = FolderRx.Match(e.Msg)).Success) _folder = m.Groups["folder"].Value;
                else if ((m = LoadedModRx.Match(e.Msg)).Success)
                {
                    var n = m.Groups["name"].Value.Trim();
                    if (!_loadedMods.Contains(n, StringComparer.OrdinalIgnoreCase)) _loadedMods.Add(n);
                    if (_folder != null) _folderName[_folder] = n;
                    _folder = null;
                }
                else if ((m = AssemblyRx.Match(e.Msg)).Success)
                {
                    var f = ModsDirRx.Match(m.Groups["path"].Value.Replace('\\', '/') + "/");
                    _asmMod[m.Groups["asm"].Value] = f.Success ? f.Groups["folder"].Value : _folder ?? "";
                }
            }

            /// <summary>What the end of the log needs: a normal end, crash and memory lines, the last lines before it.</summary>
            private void Watch(Entry e)
            {
                if (e.Msg.Trim() == "OnApplicationQuit") _clean = true;
                // In an entry with a header, crash and memory words count only at error level (and never in what players wrote);
                // the crash handlers themselves write lines without a header (Raw).
                var proof = !e.Player && (e.Level == "ERR" || e.Level == "EXC");
                if (proof && _marks.Count < 5 && CrashMarks.Any(c => e.Msg.Contains(c))) _marks.Add((e.Line, e.Msg));
                if (proof && _memory.Count < 3 && MemoryMarks.Any(c => e.Msg.Contains(c))) _memory.Add((e.Line, e.Msg));
                _lastAny.Add(e);
                if (_lastAny.Count > 20) _lastAny.RemoveAt(0);
                if (!Noise.Any(n => e.Msg.StartsWith(n, StringComparison.Ordinal)))
                {
                    _lastShown.Add(e);
                    if (_lastShown.Count > 6) _lastShown.RemoveAt(0);
                }
            }

            private void Raw(int no, string l)
            {
                if (l.StartsWith("Memory Statistics:", StringComparison.Ordinal)) _clean = true;
                if (_marks.Count < 5 && CrashMarks.Any(c => l.Contains(c))) _marks.Add((no, l));
                if (_memory.Count < 3 && MemoryMarks.Any(c => l.Contains(c))) _memory.Add((no, l));
                var nf = NativeFrameRx.Match(l);
                if (nf.Success && _modules.Count < 12 && !_modules.Contains(nf.Groups["mod"].Value)) _modules.Add(nf.Groups["mod"].Value);
            }

            private void Step()
            {
                var e = _window[0];
                _window.RemoveAt(0);
                // One odd line (a forged one, a format the check does not know) is skipped; the rest of the log is still read.
                if (!e.Used) try { Process(e); } catch { }
            }

            /// <summary>One of the next entries (the window) that passes the test: it becomes this finding's reason, not one of its own.</summary>
            private Entry Next(Func<Entry, bool> test, int within = 4)
            {
                for (int j = 0; j < _window.Count && j < within; j++)
                    if (test(_window[j])) { _window[j].Used = true; return _window[j]; }
                return null;
            }

            private static string Reason(Entry x) => x == null ? null : string.Join(" ", new[] { x.Msg }.Concat(x.More.TakeWhile(l => !FrameRx.IsMatch(l) && !UnityFrameRx.IsMatch(l)).Take(2))).Trim();

            private SourceKind KindOf(string name)
            {
                var c = _catalog?.Find(name);
                if (c != null) return c.Kind;
                return _o.Server || name == null ? SourceKind.Resource : SourceKind.Mod;
            }

            private string Ev(Entry e, string text = null) => Line(_o.LogName, e.Line, e.Level, text ?? e.Msg);

            private void Process(Entry e)
            {
                var msg = e.Msg;
                Match m;

                // ---------------- the game's XML patcher
                if ((m = PatchRx.Match(msg)).Success)
                {
                    var mod = m.Groups["mod"].Value; var file = m.Groups["file"].Value;
                    var xpath = XpathAttrRx.Match(m.Groups["what"].Value).Groups["x"].Value;
                    var (tag, name) = ConflictCheck.Target(xpath);
                    var why = ConflictCheck.Missing(tag, name, mod, _loadedMods, _index);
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
                    (f.File, f.Line) = ModFile(_catalog, mod, file, Num(m.Groups["line"].Value));
                    if (why?.Fix != null) f.Fixes.Add(why.Fix);
                    _r.Add(f);
                    return;
                }
                if ((m = PatchErrRx.Match(msg)).Success)
                {
                    var mod = ModOf(m.Groups["src"].Value, _catalog, _loadedMods);
                    var file = Path.GetFileName(m.Groups["src"].Value.Replace('\\', '/'));
                    var f = new Finding
                    {
                        Severity = Severity.Error, Kind = FindingKind.PatchFailed, Source = mod ?? "", SourceKind = mod == null ? SourceKind.Unknown : KindOf(mod),
                        Thing = file + ":" + m.Groups["what"].Value,
                        Title = mod != null ? $"A change in {mod} is broken" : "A mod has a broken XML change",
                        Detail = $"The game could not use a change to {file}" + (mod != null ? $" from {mod}" : $" ({m.Groups["src"].Value})") + $": {ConflictCheck.Sentence(m.Groups["what"].Value)} It skipped that change.",
                        Lines = { Ev(e) },
                    };
                    if (mod != null) (f.File, f.Line) = ModFile(_catalog, mod, file, Num(m.Groups["line"].Value));
                    _r.Add(f);
                    return;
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
                    (f.File, f.Line) = ModFile(_catalog, mod, file, xl.Success ? Num(xl.Groups["l"].Value) : 0);
                    _r.Add(f);
                    return;
                }
                if ((m = LoadFailRx.Match(msg)).Success)
                {
                    var file = m.Groups["file"].Value;
                    var exc = Next(x => x.Level == "EXC" || x.Level == "ERR");
                    var why = m.Groups["why"].Value.Length > 0 ? m.Groups["why"].Value : Reason(exc) ?? "no reason given";
                    var f = LoadFailed(file, why, _index, _loadedMods, KindOf);
                    f.Lines.Add(Ev(e));
                    if (exc != null) f.Lines.Add(Ev(exc, Reason(exc)));
                    _r.Add(f);
                    return;
                }
                // ---------------- the game's mod loader
                if ((m = ModRefRx.Match(msg)).Success)
                {
                    var missing = m.Groups["mod"].Value;
                    var users = _index == null ? new List<SourceContent>() : _index.Catalog.Entries.Select(_index.Get)
                        .Where(c => c != null && c.ModfolderRefs.Contains(missing) && (_loadedMods.Count == 0 || _loadedMods.Contains(c.Name, StringComparer.OrdinalIgnoreCase))).ToList();
                    var user = users.FirstOrDefault()?.Name;
                    _r.Add(new Finding
                    {
                        Severity = Severity.Error, Kind = FindingKind.ModReferenceMissing, Source = user ?? "", SourceKind = user != null ? KindOf(user) : SourceKind.Unknown,
                        Missing = missing, Other = user != null ? missing : null, Thing = missing,
                        Title = user != null ? $"{user} needs {missing}, which is not loaded" : $"Files of {missing} are missing",
                        Detail = (user != null ? $"{string.Join(", ", users.Select(u => u.Name))} use{(users.Count == 1 ? "s" : "")} pictures, models or sounds from {missing}" : $"A mod uses pictures, models or sounds from {missing}") +
                                 $", but {missing} is not loaded. Those show up missing: white icons, invisible models, no sound.",
                        Lines = { Ev(e) },
                    });
                    return;
                }
                if ((m = AssemblyRx.Match(msg)).Success)
                {
                    var asm = m.Groups["asm"].Value;
                    var dir = _asmMod.TryGetValue(asm, out var d) ? d : "";
                    if (dir.Length == 0 || OwnCode.Contains(dir, StringComparer.OrdinalIgnoreCase)) return;
                    var mod = _folderName.TryGetValue(dir, out var n) ? n : dir;
                    _r.Add(new Finding
                    {
                        Severity = Severity.Error, Kind = FindingKind.CodeModLoaded, Source = mod, SourceKind = SourceKind.Mod, Thing = "code",
                        Title = $"{mod} has code (DLL) and was loaded",
                        Detail = $"Day8 never runs DLL mods, but {asm}.dll from the mod folder {dir} came into the game. Take {dir} out of that Mods folder; with it, the game is not a clean Day8 game.",
                        Lines = { Ev(e) },
                    });
                    return;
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
                    _r.Add(f);
                    return;
                }
                // ---------------- Day8 resources and content
                if ((m = ResRx.Match(msg)).Success)
                {
                    var res = m.Groups["res"].Value; var text = m.Groups["msg"].Value;
                    var client = m.Groups["who"].Value == "Day8";
                    var isError = e.Level == "ERR" || e.Level == "EXC" || (client && e.Level == "WRN" && LooksLikeError(text));
                    if (e.Level == "INF" || e.Level == "LOG") return;
                    var where = LuaWhereRx.Match(text);
                    var f = new Finding
                    {
                        Severity = isError ? Severity.Error : Severity.Info, Kind = text.StartsWith(ResourceManifestName + ":") ? FindingKind.ResourceNotLoaded : FindingKind.ResourceError,
                        Source = res, SourceKind = SourceKind.Resource, Thing = Strip(text),
                        Title = isError ? $"{res} has an error{(client ? " in your game" : _o.Server ? " on " + Subject : "")}" : $"{res}: {ConflictCheck.Short(text, 90)}",
                        Detail = isError
                            ? $"{ConflictCheck.Sentence(text)} {(_o.ServerJoin ? "This resource belongs to the server: tell its owner." : $"Part of {res} may not work.")}"
                            : ConflictCheck.Sentence(text),
                        Lines = { Ev(e) },
                    };
                    if (where.Success)
                    {
                        var entry = _catalog?.Resource(res);
                        var rel = where.Groups["file"].Value;
                        var lineNo = Num(where.Groups["l1"].Success ? where.Groups["l1"].Value : where.Groups["l2"].Value);
                        if (entry?.Dir != null) { f.File = Path.Combine(entry.Dir, rel.Replace('/', Path.DirectorySeparatorChar)); f.Line = lineNo; }
                        f.Detail = $"{ConflictCheck.Sentence(text)} (in {rel}, line {lineNo}). " + (_o.ServerJoin ? "This resource belongs to the server: tell its owner." : $"Part of {res} may not work.");
                    }
                    _r.Add(f);
                    return;
                }
                if ((m = ResMissingRx.Match(msg)).Success || (m = ResLoopRx.Match(msg)).Success)
                {
                    var res = m.Groups["res"].Value;
                    var loop = msg.Contains("dependency loop");
                    _r.Add(new Finding
                    {
                        Severity = Severity.Error, Kind = FindingKind.ResourceNotLoaded, Source = res, SourceKind = SourceKind.Resource, Missing = loop ? null : res, Thing = loop ? "loop" : "missing",
                        Title = loop ? $"{res} was not started: its dependencies go round in a circle" : $"{res} was not started: it is not there",
                        Detail = loop ? $"{res} needs a resource that (through others) needs {res} again, so none of them can start first." : $"day8.cfg asks for {res}, but there is no resource of that name in the resources folder.",
                        Lines = { Ev(e) },
                    });
                    return;
                }
                if ((m = ResDupRx.Match(msg)).Success)
                {
                    var res = m.Groups["res"].Value;
                    _r.Add(new Finding
                    {
                        Severity = Severity.Warning, Kind = FindingKind.ResourceNotLoaded, Source = res, SourceKind = SourceKind.Resource, Thing = "duplicate",
                        Title = $"There are two resources called {res}",
                        Detail = $"The one in {m.Groups["sub"].Value} was ignored. Remove one of the two folders.",
                        Lines = { Ev(e) },
                    });
                    return;
                }
                if (((m = ContentResRx.Match(msg)).Success || (m = ContentRx.Match(msg)).Success) && (e.Level == "ERR" || e.Level == "WRN"))
                {
                    var res = m.Groups["res"].Value;
                    var rest = m.Groups["rest"].Value.TrimStart(':', ' ');
                    var notLoaded = msg.Contains("not loaded") || msg.Contains("refused");
                    _r.Add(new Finding
                    {
                        Severity = e.Level == "ERR" ? Severity.Error : Severity.Warning, Kind = notLoaded ? FindingKind.ResourceNotLoaded : FindingKind.ResourceContent,
                        Source = res, SourceKind = SourceKind.Resource, Thing = Strip(rest),
                        Title = notLoaded ? $"The game content of {res} was not loaded" : $"The game content of {res} has a problem",
                        Detail = ConflictCheck.Sentence(rest),
                        Lines = { Ev(e) },
                    });
                    return;
                }
                if ((m = ContentCheckRx.Match(msg)).Success && e.Level == "WRN")
                {
                    var res = m.Groups["res"].Value;
                    _r.Add(new Finding
                    {
                        Severity = Severity.Warning, Kind = FindingKind.ResourceContent, Source = res, SourceKind = SourceKind.Resource, Thing = Strip(m.Groups["what"].Value),
                        Title = $"Something of {res} did not arrive in the game",
                        Detail = $"{ConflictCheck.Sentence(m.Groups["what"].Value)} It shows up missing (a white icon, a key instead of a text, an invisible model).",
                        Lines = { Ev(e) },
                    });
                    return;
                }
                if ((m = DuplicateRx.Match(msg)).Success && (e.Level == "ERR" || e.Level == "WRN" || e.Level == "EXC"))
                {
                    var name = m.Groups["n"].Value;
                    var tag = m.Groups["what"].Value == "block" ? "block" : m.Groups["what"].Value == "lootlist entry" ? "lootgroup" : null;
                    var adders = _index?.WhoAdds(tag, name).Where(c => _loadedMods.Count == 0 || _loadedMods.Contains(c.Name, StringComparer.OrdinalIgnoreCase)).ToList() ?? new List<SourceContent>();
                    var who = adders.LastOrDefault()?.Name;
                    _r.Add(new Finding
                    {
                        Severity = Severity.Warning, Kind = FindingKind.Duplicate, Source = who ?? "", SourceKind = who != null ? KindOf(who) : SourceKind.Unknown,
                        Other = adders.Count > 1 ? adders[0].Name : null, Thing = name,
                        Title = who != null ? $"{who} adds {m.Groups["what"].Value} {name} a second time" : $"There are two of {m.Groups["what"].Value} {name}",
                        Detail = $"The game found {m.Groups["what"].Value} {name} twice" + (adders.Count > 0 ? $" (added by {string.Join(" and ", adders.Select(a => a.Name))})" : "") + ". It keeps only one, so one of them does not work as meant.",
                        Lines = { Ev(e) },
                    });
                    return;
                }

                // ---------------- exceptions and other errors
                if (e.Level == "EXC" || e.Level == "ERR")
                {
                    if (Noise.Any(n => msg.StartsWith(n, StringComparison.Ordinal))) return;
                    var missing = MissingRx.Select(x => (x.rx.Match(msg + " " + string.Join(" ", e.More.Take(2))), x.tag)).FirstOrDefault(x => x.Item1.Success);
                    if (missing.Item1 != null && missing.Item1.Success)
                    {
                        _r.Add(MissingThing(missing.Item1.Groups["n"].Value, missing.tag, msg, _index, _loadedMods, KindOf, Ev(e)));
                        return;
                    }
                    var frames = e.More.Select(l => FrameRx.Match(l)).Where(x => x.Success).Select(x => x.Groups["sig"].Value)
                        .Concat(e.More.Select(l => UnityFrameRx.Match(l)).Where(x => x.Success).Select(x => x.Groups["sig"].Value)).ToList();
                    string Root(string sig) => sig.Split('.')[0].Split('+')[0].Split('`')[0];
                    var modFrame = frames.FirstOrDefault(s => _asmMod.TryGetValue(Root(s), out var dd) && dd.Length > 0 && !OwnCode.Contains(dd, StringComparer.OrdinalIgnoreCase));
                    if (modFrame != null)
                    {
                        var dir = _asmMod[Root(modFrame)];
                        var mod = _folderName.TryGetValue(dir, out var n) ? n : dir;
                        var f = new Finding
                        {
                            Severity = Severity.Error, Kind = FindingKind.ModException, Source = mod, SourceKind = SourceKind.Mod, Thing = Strip(msg),
                            Title = $"The code of {mod} failed",
                            Detail = $"An error in the game came from the code of {mod} ({modFrame}): {ConflictCheck.Sentence(msg)} Day8 never runs DLL mods: take it out of the Mods folder.",
                            Lines = { Ev(e) },
                        };
                        f.Lines.AddRange(e.More.Take(4).Select(l => "    " + l.Trim()));
                        _r.Add(f);
                        return;
                    }
                    if (frames.Any(s => Root(s) == "Day8Core") || msg.StartsWith("[Day8", StringComparison.Ordinal))
                    {
                        var f = new Finding
                        {
                            Severity = Severity.Warning, Kind = FindingKind.Day8Error, Source = "Day8", SourceKind = SourceKind.Day8, Thing = Strip(msg),
                            Title = "Day8 reported an error",
                            Detail = $"{ConflictCheck.Sentence(msg)} This is in Day8 itself, not in one of your mods: if it keeps coming back, send the report to Day8 support.",
                            Lines = { Ev(e) },
                        };
                        f.Lines.AddRange(e.More.Take(3).Select(l => "    " + l.Trim()));
                        _r.Add(f);
                        return;
                    }
                    _r.OtherErrors++;
                }
                else if (e.Level == "WRN")
                {
                    var missing = MissingRx.Select(x => (x.rx.Match(msg), x.tag)).FirstOrDefault(x => x.Item1.Success);
                    if (missing.Item1 != null && missing.Item1.Success) _r.Add(MissingThing(missing.Item1.Groups["n"].Value, missing.tag, msg, _index, _loadedMods, KindOf, Ev(e)));
                }
            }

            private void Crash(CheckReport r)
            {
                var marks = _marks;
                var memory = _memory;
                r.CleanExit = _clean;
                var ended = !r.CleanExit && (_o.EndMeansCrash ?? (_o.GameEnded && !_o.Server)) && _any;
                r.Crashed = marks.Count > 0 || (memory.Count > 0 && !r.CleanExit) || ended;
                if (memory.Count > 0)
                {
                    var f = new Finding
                    {
                        Severity = r.Crashed ? Severity.Crash : Severity.Error, Kind = FindingKind.OutOfMemory, Source = "", SourceKind = SourceKind.Game, Thing = "memory",
                        Title = Cap(Subject) + " ran out of memory",
                        Detail = _o.Server
                            ? "The machine had no free memory (RAM) left for the server. Lower the number of players or the world size, or turn off resources that add many models or textures."
                            : "The PC had no free memory (RAM) left for the game. Close other programs, lower the texture quality in the game's video settings, " +
                              "or turn off resources that add many models or textures.",
                    };
                    f.Lines.AddRange(memory.Take(3).Select(x => $"{_o.LogName} line {x.line}: {ConflictCheck.Short(x.text, 200)}"));
                    r.Add(f);
                }
                if (!r.Crashed) return;
                // The native frames tell where it crashed: the graphics driver, Day8 NUI, the game's scripts.
                var modules = _modules;
                string where = null;
                if (modules.Any(m => Regex.IsMatch(m, @"^(nvwgf2umx|nvoglv|nvd3dum|nvlddmkm|atiumd|atio6axx|amdxx|amdvlk|igd10|igd11|igd12|igxelp|dxgi|d3d11|d3d12|vulkan-1)", RegexOptions.IgnoreCase)))
                    where = "The crash was in the graphics driver: update it, or lower the game's video settings.";
                else if (modules.Any(m => m.StartsWith("Day8Nui", StringComparison.OrdinalIgnoreCase) || m.StartsWith("libcef", StringComparison.OrdinalIgnoreCase)))
                    where = "The crash was in Day8 NUI, the engine that draws Day8 screens: send the report to Day8 support.";
                else if (modules.Any(m => m.StartsWith("mono", StringComparison.OrdinalIgnoreCase)))
                    where = "The crash was in the game's script engine (Mono): often a mod's code, or memory running out.";
                // What was happening just before: the last resource in the log, the last lines that are not the game's own chatter.
                string last = null;
                foreach (var e in Enumerable.Reverse(_lastAny))
                {
                    var m = ResRx.Match(e.Msg);
                    if (m.Success) { last = m.Groups["res"].Value; break; }
                }
                r.CrashReason = memory.Count > 0 ? "it ran out of memory" : marks.Count > 0 ? (where ?? "a crash in the game") : "it stopped without closing normally";
                var c = new Finding
                {
                    Severity = Severity.Crash, Kind = FindingKind.Crash, Source = "", SourceKind = SourceKind.Game, Thing = "crash", Other = last,
                    Title = Cap(Subject) + (marks.Count > 0 ? " crashed" : " stopped without closing normally"),
                    Detail = (marks.Count > 0 ? "It crashed. " : "It ended without its normal shutdown: it crashed, froze and was ended, or the machine cut it off. ") +
                             (where != null ? where + " " : "") +
                             (last != null ? $"The last thing in the log came from {last}: if it happens again at the same moment, turn {last} off and try again. " : "") +
                             "The last lines before the end are below.",
                };
                c.Lines.AddRange(marks.Take(3).Select(x => $"{_o.LogName} line {x.line}: {ConflictCheck.Short(x.text, 200)}"));
                if (modules.Count > 0) c.Lines.Add("crashed in: " + string.Join(", ", modules.Take(6)));
                c.Lines.AddRange(_lastShown.Select(e => Ev(e, null)));
                var lastRes = _catalog?.Resource(last);
                if (lastRes != null && lastRes.On && _catalog.CanSwitch && !_o.ServerJoin) c.Fixes.Add(new Fix { Kind = FixKind.TurnOff, Target = last, Label = $"Turn {last} off" });
                r.Add(c);
            }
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

    /// <summary>
    /// Reads a log in parts: complete lines (cut at GameLogCheck.MaxLine characters) with their line numbers, from where the
    /// last part ended. Count() steps over a part without decoding it (the middle of a very long log). A file that became
    /// shorter than what was read (a new log in its place) is read again from the start. Never holds more than one block and one line.
    /// </summary>
    public sealed class LogReader
    {
        private readonly byte[] _buf = new byte[64 * 1024];
        private Decoder _decoder = new UTF8Encoding(false, false).GetDecoder();
        private readonly char[] _chars = new char[64 * 1024 + 4];
        private readonly StringBuilder _line = new StringBuilder();
        private bool _cut;

        public readonly string Path;
        /// <summary>Where the next part starts (bytes) and the number of the last complete line.</summary>
        public long Offset { get; private set; }
        public int LineNo { get; private set; }
        /// <summary>The file got shorter than Offset at the last read: it was read again from the start.</summary>
        public bool Restarted { get; private set; }

        public LogReader(string path) { Path = path; }

        public long Length()
        {
            try { return new FileInfo(Path).Length; } catch { return 0; }
        }

        private FileStream Open() => new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        private void Restart()
        {
            Offset = 0; LineNo = 0; _line.Clear(); _cut = false; Restarted = true;
            _decoder = new UTF8Encoding(false, false).GetDecoder();
        }

        /// <summary>
        /// Reads from Offset up to <paramref name="to"/> bytes (or the end): every complete line goes to feed. A line still being
        /// written waits for the next call. <paramref name="pause"/> runs after every block (a server lets its game breathe).
        /// Returns the bytes read.
        /// </summary>
        public long Read(Action<int, string> feed, long to = long.MaxValue, Action pause = null)
        {
            Restarted = false;
            using (var fs = Open())
            {
                if (fs.Length < Offset) Restart();
                fs.Seek(Offset, SeekOrigin.Begin);
                long read = 0;
                while (Offset < to)
                {
                    var want = (int)Math.Min(_buf.Length, to - Offset);
                    var n = fs.Read(_buf, 0, want);
                    if (n <= 0) break;
                    var chars = _decoder.GetChars(_buf, 0, n, _chars, 0);
                    for (int i = 0; i < chars; i++)
                    {
                        var c = _chars[i];
                        if (c == '\n')
                        {
                            LineNo++;
                            feed(LineNo, _line.ToString());
                            _line.Clear();
                            _cut = false;
                        }
                        else if (_line.Length < GameLogCheck.MaxLine) _line.Append(c);
                        else _cut = true;
                    }
                    Offset += n;
                    read += n;
                    pause?.Invoke();
                }
                return read;
            }
        }

        /// <summary>The last line of a finished file (without a line break after it).</summary>
        public void Flush(Action<int, string> feed)
        {
            if (_line.Length == 0 && !_cut) return;
            LineNo++;
            feed(LineNo, _line.ToString());
            _line.Clear();
            _cut = false;
        }

        /// <summary>Steps over the file up to <paramref name="to"/> bytes counting lines only; it stops just after a line break.</summary>
        public void Count(long to, Action pause = null)
        {
            using (var fs = Open())
            {
                if (fs.Length < Offset) Restart();
                fs.Seek(Offset, SeekOrigin.Begin);
                long lastBreak = -1;
                var lines = 0;
                var at = Offset;
                while (at < to)
                {
                    var n = fs.Read(_buf, 0, (int)Math.Min(_buf.Length, to - at));
                    if (n <= 0) break;
                    for (int i = 0; i < n; i++) if (_buf[i] == (byte)'\n') { lines++; lastBreak = at + i; }
                    at += n;
                    pause?.Invoke();
                }
                if (lastBreak < 0) return;
                // A partial line before the first break belongs to the line being read; it is dropped with the rest.
                LineNo += lines;
                Offset = lastBreak + 1;
                _line.Clear();
                _cut = false;
                _decoder = new UTF8Encoding(false, false).GetDecoder();
            }
        }
    }
}
