// Shared file: day8-launcher (src/Day8.Launcher.Core/Checks) and day8-core (src/Day8Core/Checks) hold the same file.
// Change both together; the local tests of each repository compare the two copies when the other checkout is at hand.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;

namespace Day8.Checks
{
    /// <summary>
    /// What every mod and resource on this PC changes, read once per check: who adds a thing, who mentions a name. Entries
    /// are read when first asked for.
    /// </summary>
    public sealed class ContentIndex
    {
        private readonly ContentCatalog _catalog;
        private readonly Func<string, string> _gameFile;
        private readonly Func<string, bool> _loaded;
        private readonly int[] _game;
        private readonly Dictionary<ContentCatalog.Entry, SourceContent> _read = new Dictionary<ContentCatalog.Entry, SourceContent>();

        public ContentIndex(ContentCatalog catalog, Func<string, string> gameFile, Func<string, bool> loaded, int[] gameVersion)
        {
            _catalog = catalog ?? new ContentCatalog();
            _gameFile = gameFile ?? ModContent.GameFiles(null);
            _loaded = loaded ?? (_ => false);
            _game = gameVersion;
        }

        public ContentCatalog Catalog => _catalog;

        public SourceContent Get(ContentCatalog.Entry e)
        {
            if (e == null) return null;
            lock (_read)
            {
                if (!_read.TryGetValue(e, out var c)) _read[e] = c = ModContent.Read(e, _gameFile, _loaded, _game);
                return c;
            }
        }

        public SourceContent Get(string name) => Get(_catalog.Find(name));

        private readonly Dictionary<string, List<SourceContent>> _adds = new Dictionary<string, List<SourceContent>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<SourceContent>> _mentions = new Dictionary<string, List<SourceContent>>(StringComparer.Ordinal);

        /// <summary>Everything that adds tag:name (resources first, then the player's mods). Asked once per name.</summary>
        public List<SourceContent> WhoAdds(string tag, string name)
        {
            if (string.IsNullOrEmpty(name)) return new List<SourceContent>();
            var key = (tag ?? "") + "\n" + name;
            lock (_adds) if (_adds.TryGetValue(key, out var known)) return new List<SourceContent>(known);
            var found = WhoAddsNow(tag, name);
            lock (_adds) if (_adds.Count < 20000) _adds[key] = found;
            return new List<SourceContent>(found);
        }

        private List<SourceContent> WhoAddsNow(string tag, string name)
        {
            bool Has(HashSet<string> set) => tag != null ? set.Contains(ModContent.Key(tag, name)) : set.Any(d => d.EndsWith(":" + name, StringComparison.Ordinal));
            return _catalog.Entries.OrderBy(e => e.Kind == SourceKind.Resource ? 0 : 1).Select(Get).Where(c => c != null && (Has(c.Defines) || Has(c.MaybeDefines))).ToList();
        }

        /// <summary>Everything whose XML or Lua names <paramref name="token"/>.</summary>
        public List<SourceContent> WhoMentions(string token)
        {
            if (string.IsNullOrEmpty(token)) return new List<SourceContent>();
            lock (_mentions) if (_mentions.TryGetValue(token, out var known)) return new List<SourceContent>(known);
            var found = _catalog.Entries.Select(Get).Where(c => c != null && c.Mentions(token)).ToList();
            lock (_mentions) if (_mentions.Count < 20000) _mentions[token] = found;
            return new List<SourceContent>(found);
        }
    }

    /// <summary>
    /// Before a start: the XML of every mod and resource against each other and against the game (day8 docs/DAY8_PLAN.md
    /// section 3). The changes are applied in load order to the game's own config files, as the game does, while the check
    /// notes who changed what: two mods setting the same value differently, one removing what another adds or changes, two
    /// adding the same thing, a change whose target does not exist (and who would add it), a reference to an item, block or
    /// entity class nothing adds (the game would stop loading), files of a mod that is not on, and files the game refuses.
    /// Only reads; nothing is changed.
    /// </summary>
    public static class ConflictCheck
    {
        /// <summary>
        /// Checks the resources that are on (in <paramref name="loadOrder"/>, else the catalog's order). Off resources and the
        /// player's own mods only answer "who adds it". <paramref name="gameConfigDir"/> is the game's Data/Config.
        /// </summary>
        public static CheckReport Run(ContentCatalog catalog, IList<string> loadOrder, string gameConfigDir, int[] gameVersion, Action betweenFiles = null)
        {
            var report = new CheckReport { What = "before start", Checked = DateTime.UtcNow };
            catalog ??= new ContentCatalog();
            var order = (loadOrder ?? catalog.Entries.Where(e => e.On && e.Kind == SourceKind.Resource).Select(e => e.Name).ToList())
                .Where(n => catalog.Resource(n) != null || catalog.Find(n) != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var loadedSet = new HashSet<string>(order, StringComparer.OrdinalIgnoreCase);
            var index = new ContentIndex(catalog, ModContent.GameFiles(gameConfigDir), n => loadedSet.Contains(n), gameVersion);
            var sources = order.Select(n => index.Get(catalog.Resource(n) ?? catalog.Find(n))).Where(s => s != null).ToList();
            report.Sources = sources.Count(s => s.Ops.Count > 0 || s.Problems.Count > 0 || s.Unsure > 0);
            foreach (var s in sources)
            {
                report.Unsure += s.Unsure;
                foreach (var p in s.Problems) report.Add(Problem(p, s.Entry));
                foreach (var r in s.ModfolderRefs.Where(r => !loadedSet.Contains(r) && !r.Equals("Day8Core", StringComparison.OrdinalIgnoreCase)))
                    report.Add(NeedsMod(s, r, catalog));
            }
            var sim = new Simulation(report, index, order, gameConfigDir, gameVersion);
            foreach (var file in sources.SelectMany(s => s.Ops).Select(o => o.File).Where(f => f != null).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                sim.File(file, sources);
                // A server lets its game breathe between files (the check runs beside the game there).
                betweenFiles?.Invoke();
            }
            sim.References(sources);
            CrashCheck.Collapse(report);
            CrashCheck.PlanFixes(report, catalog);
            return report;
        }

        private static Finding Problem(ContentProblem p, ContentCatalog.Entry e)
        {
            var f = new Finding
            {
                Kind = p.Kind, Source = p.Source, SourceKind = e?.Kind ?? SourceKind.Unknown, File = p.Path, Line = p.Line,
                Thing = (p.Shown ?? "") + ":" + p.Message,
            };
            if (!string.IsNullOrEmpty(p.Shown)) f.Lines.Add(p.Shown + (p.Line > 0 ? $" line {p.Line}" : ""));
            if (p.Kind == FindingKind.BrokenXml)
            {
                f.Severity = Severity.Error;
                f.Title = $"{Path.GetFileName(p.Path ?? p.Shown ?? "A file")} of {p.Source} is not valid XML";
                f.Detail = $"The game refuses the whole file: {p.Message}. Fix it{(p.Line > 0 ? $" at line {p.Line}" : "")}, or turn {p.Source} off.";
            }
            else
            {
                f.Severity = Severity.Warning;
                f.Title = $"{p.Source} has a change the game cannot use";
                f.Detail = Sentence(p.Message) + (p.Line > 0 ? $" ({p.Shown} line {p.Line})" : "");
            }
            return f;
        }

        private static Finding NeedsMod(SourceContent s, string other, ContentCatalog catalog)
        {
            var known = catalog.Find(other);
            return new Finding
            {
                Severity = Severity.Warning, Kind = FindingKind.NeedsMod, Source = s.Name, SourceKind = s.Entry.Kind, Other = other, Missing = other, Thing = other,
                Title = $"{s.Name} needs {other}",
                Detail = $"{s.Name} uses pictures, models or sounds from {other} (@modfolder({other}):), but {other} is not on. " +
                         "Those show up missing: white icons, invisible models, no sound." +
                         (known == null ? $" {other} is not on this PC: get it (and convert it) first." : ""),
            };
        }

        internal static string Sentence(string s)
        {
            s = (s ?? "").Trim();
            if (s.Length == 0) return s;
            // A name or a path at the start stays as it is ("orp-phone/server/main.lua: ..."); words get a capital.
            var first = s.Split(' ')[0];
            if (first.IndexOfAny(new[] { '/', '\\', '-', '_', '.', '@', '[' }) < 0) s = char.ToUpperInvariant(s[0]) + s.Substring(1);
            return s.EndsWith(".") ? s : s + ".";
        }

        // ------------------------------------------------------------------ words for things

        private static readonly Dictionary<string, string> Friendly = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["item"] = "item", ["block"] = "block", ["entity_class"] = "entity class", ["buff"] = "buff", ["lootgroup"] = "loot group",
            ["lootcontainer"] = "loot container", ["recipe"] = "recipe", ["item_modifier"] = "item mod", ["quest"] = "quest",
            ["trader_info"] = "trader", ["entitygroup"] = "entity group", ["SoundDataNode"] = "sound", ["material"] = "material",
            ["perk"] = "perk", ["skill"] = "skill", ["attribute"] = "attribute", ["window"] = "window", ["window_group"] = "window group",
            ["challenge"] = "challenge", ["biome"] = "biome", ["vehicle"] = "vehicle", ["lootprobtemplate"] = "loot chance list",
            ["lootqualitytemplate"] = "loot quality list", ["spawner"] = "spawner", ["entityspawner"] = "spawner", ["ingredient"] = "ingredient",
        };

        public static string Word(string tag) => tag == null ? "thing" : Friendly.TryGetValue(tag, out var w) ? w : tag.Replace('_', ' ');

        private static string Id(XElement e) => (string)e.Attribute("name") ?? (string)e.Attribute("id");

        /// <summary>The outermost named element above (or at) e under the root: the definition it belongs to.</summary>
        internal static XElement DefOf(XElement e)
        {
            XElement best = null, top = e;
            for (var a = e; a != null && a.Parent != null; a = a.Parent)
            {
                if (Id(a) != null) best = a;
                top = a;
            }
            return best ?? top;
        }

        /// <summary>"item gunPistol, property Magazine_items" for an element (and an attribute of it).</summary>
        public static string Describe(XElement e, string attr = null)
        {
            if (e == null) return "?";
            if (e.Parent == null) return "the root of the file" + (attr != null ? $" ({attr})" : "");
            var def = DefOf(e);
            var head = Id(def) != null ? $"{Word(def.Name.LocalName)} {Id(def)}" : Word(def.Name.LocalName);
            var path = e.AncestorsAndSelf().TakeWhile(a => a != def).Reverse()
                .Select(a => a.Name.LocalName == "property" ? "property " + ((string)a.Attribute("name") ?? (string)a.Attribute("class") ?? "") : Word(a.Name.LocalName) + (Id(a) != null ? " " + Id(a) : ""))
                .ToList();
            var s = head + (path.Count > 0 ? ", " + string.Join(", ", path) : "");
            if (attr != null && !(e.Name.LocalName == "property" && attr == "value")) s += $" ({attr})";
            return s;
        }

        public static string Describe(XObject o) => o switch
        {
            XAttribute a => Describe(a.Parent, a.Name.LocalName),
            XElement e => Describe(e),
            XText t => Describe(t.Parent) + " (text)",
            _ => "?",
        };

        private static readonly Regex StepRx = new Regex(@"(?<tag>[A-Za-z_][\w.\-]*)\s*\[\s*@(?<attr>name|id|class)\s*=\s*(?:'(?<v>[^']*)'|""(?<v>[^""]*)"")\s*\]");

        /// <summary>The definition an xpath points into: (tag, name) of its first step with @name/@id, or nulls.</summary>
        public static (string tag, string name) Target(string xpath)
        {
            var m = StepRx.Match(xpath ?? "");
            return m.Success && m.Groups["attr"].Value != "class" ? (m.Groups["tag"].Value, m.Groups["v"].Value) : (null, null);
        }

        /// <summary>An xpath in words: "item gunPistol, property Magazine_items" (else the xpath itself, shortened).</summary>
        public static string DescribeXpath(string xpath)
        {
            var steps = StepRx.Matches(xpath ?? "").Cast<Match>().ToList();
            if (steps.Count == 0 || steps[0].Groups["attr"].Value == "class") return Short(xpath, 90);
            var parts = new List<string> { $"{Word(steps[0].Groups["tag"].Value)} {steps[0].Groups["v"].Value}" };
            foreach (var s in steps.Skip(1))
                parts.Add(s.Groups["tag"].Value == "property" ? "property " + s.Groups["v"].Value : $"{Word(s.Groups["tag"].Value)} {s.Groups["v"].Value}");
            var attr = Regex.Match(xpath, @"/@([\w.\-]+)\s*$");
            var text = string.Join(", ", parts);
            if (attr.Success && !(steps.Last().Groups["tag"].Value == "property" && attr.Groups[1].Value == "value")) text += $" ({attr.Groups[1].Value})";
            return text;
        }

        internal static string Short(string s, int max)
        {
            s = (s ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
            return s.Length > max ? s.Substring(0, max - 1) + "…" : s;
        }

        // ------------------------------------------------------------------ why something is missing

        /// <summary>Why a thing a source needs is missing, the fix, and who it is about. Null when nothing on this PC adds it.</summary>
        public sealed class Why
        {
            public string Text;
            public string Other;
            public Fix Fix;
        }

        public static Why Missing(string tag, string name, string source, IList<string> order, ContentIndex index, string removedBy = null)
        {
            var catalog = index?.Catalog;
            bool sw = catalog?.CanSwitch == true, cv = catalog?.CanConvert == true;
            int Pos(string n) => order == null ? -1 : order.ToList().FindIndex(x => x.Equals(n ?? "", StringComparison.OrdinalIgnoreCase));
            if (removedBy != null)
            {
                var r = catalog?.Resource(removedBy);
                return new Why
                {
                    Text = $": {removedBy} removes it first", Other = removedBy,
                    Fix = r != null && r.On && sw ? new Fix { Kind = FixKind.TurnOff, Target = r.Name, Label = $"Turn {r.Name} off" } : null,
                };
            }
            if (index == null || string.IsNullOrEmpty(name)) return null;
            var adders = index.WhoAdds(tag, name).Where(c => !c.Name.Equals(source ?? "", StringComparison.OrdinalIgnoreCase)).ToList();
            var me = Pos(source);
            var later = adders.FirstOrDefault(c => c.Entry.Kind == SourceKind.Resource && c.Entry.On && Pos(c.Name) > me && me >= 0);
            if (later != null)
            {
                var mine = catalog.Resource(source);
                return new Why
                {
                    Text = $": {later.Name} adds it, but loads after {source}", Other = later.Name,
                    Fix = sw && mine != null ? new Fix { Kind = FixKind.LoadAfter, Target = source, Other = later.Name, Label = $"Load {source} after {later.Name}" } : null,
                };
            }
            var off = adders.FirstOrDefault(c => c.Entry.Kind == SourceKind.Resource && !c.Entry.On);
            if (off != null)
                return new Why { Text = $": {off.Name} adds it, but {off.Name} is off", Other = off.Name, Fix = sw ? new Fix { Kind = FixKind.TurnOn, Target = off.Name, Label = $"Turn {off.Name} on" } : null };
            var mod = adders.FirstOrDefault(c => c.Entry.Kind == SourceKind.Mod && !c.Entry.HasResource);
            if (mod != null)
                return new Why { Text = $": your mod {mod.Name} adds it, but it is not converted yet", Other = mod.Name, Fix = cv ? new Fix { Kind = FixKind.Convert, Target = mod.Name, Label = $"Convert your mod {mod.Name}" } : null };
            return null;
        }

        // ------------------------------------------------------------------ the replay

        /// <summary>Who added an element (an annotation on the copies a mod adds).</summary>
        private sealed class Prov
        {
            public string AddedBy;
            public PatchOp Op;
        }

        private sealed class Change
        {
            public string Source;
            public PatchOp Op;
            public string Value;
            public bool Removes;
        }

        private sealed class Removal
        {
            public XElement El;
            public string By, Thing, AddedBy;
            public PatchOp Op, AddedOp;
            public List<(string source, PatchOp op)> ChangedBy = new List<(string, PatchOp)>();
        }

        private sealed class Simulation
        {
            private readonly CheckReport _r;
            private readonly ContentIndex _index;
            private readonly IList<string> _order;
            private readonly string _gameConfigDir;
            /// <summary>The files after every change: what the reference check reads.</summary>
            private readonly Dictionary<string, XDocument> _final = new Dictionary<string, XDocument>(StringComparer.OrdinalIgnoreCase);
            /// <summary>The files the reference check reads after the replay.</summary>
            private static readonly HashSet<string> Referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "items.xml", "blocks.xml", "entityclasses.xml", "recipes.xml", "materials.xml" };
            // Per file being replayed:
            private Dictionary<XElement, Dictionary<string, List<Change>>> _attrs;
            private Dictionary<XElement, List<Change>> _content;
            private List<Removal> _removals;
            private Dictionary<string, Removal> _removedDefs;
            private List<XElement> _added;

            public Simulation(CheckReport r, ContentIndex index, IList<string> order, string gameConfigDir, int[] gameVersion)
            {
                _r = r; _index = index; _order = order; _gameConfigDir = gameConfigDir;
            }

            private SourceKind KindOf(string source) => _index.Catalog.Find(source)?.Kind ?? SourceKind.Unknown;
            private static string At(PatchOp op) => $"{op.Shown}{(op.Line > 0 ? $" line {op.Line}" : "")}: {op.Patch()}";

            public void File(string file, List<SourceContent> sources)
            {
                var ops = sources.SelectMany(s => s.Ops).Where(o => string.Equals(o.File, file, StringComparison.OrdinalIgnoreCase)).ToList();
                var path = string.IsNullOrEmpty(_gameConfigDir) ? null : Path.Combine(_gameConfigDir, file.Replace('/', Path.DirectorySeparatorChar));
                if (path == null || !System.IO.File.Exists(path)) { _r.Unsure += ops.Count; return; }
                XDocument doc;
                try { doc = XDocument.Load(path); }
                catch (Exception e) { _r.Notes.Add($"the game's {file} could not be read: {e.Message}"); _r.Unsure += ops.Count; return; }
                _attrs = new Dictionary<XElement, Dictionary<string, List<Change>>>();
                _content = new Dictionary<XElement, List<Change>>();
                _removals = new List<Removal>();
                _removedDefs = new Dictionary<string, Removal>(StringComparer.Ordinal);
                _added = new List<XElement>();
                foreach (var op in ops) Apply(doc, op);
                SameValues(file);
                Removals();
                Duplicates(file);
                // Only the files References() reads stay in memory (with who changed what in them); the rest is let go.
                if (Referenced.Contains(file))
                {
                    _final[file] = doc;
                    foreach (var kv in _attrs) _allAttrs[kv.Key] = kv.Value;
                }
                _attrs = null; _content = null; _removals = null; _removedDefs = null; _added = null;
            }

            private void Apply(XDocument doc, PatchOp op)
            {
                object res;
                try { res = doc.XPathEvaluate(op.Xpath); }
                catch (Exception e) when (e is XPathException || e is InvalidOperationException || e is ArgumentException || e is NotSupportedException)
                {
                    _r.Add(new Finding
                    {
                        Severity = Severity.Error, Kind = FindingKind.BadPatch, Source = op.Source, SourceKind = KindOf(op.Source), File = op.Path, Line = op.Line,
                        Thing = op.Xpath, Title = $"{op.Source} has a change the game cannot read",
                        Detail = $"The xpath of a change to {op.File} is not valid: {Sentence(e.Message)} The game logs an error (\"XPath evaluation failed\") and skips the change.",
                        Lines = { At(op) },
                    });
                    return;
                }
                if (!(res is IEnumerable en) || res is string)
                {
                    _r.Add(new Finding
                    {
                        Severity = Severity.Warning, Kind = FindingKind.BadPatch, Source = op.Source, SourceKind = KindOf(op.Source), File = op.Path, Line = op.Line,
                        Thing = op.Xpath, Title = $"{op.Source} has a change that points at nothing",
                        Detail = $"The xpath of a change to {op.File} gives a value, not a part of the file. The game skips it.", Lines = { At(op) },
                    });
                    return;
                }
                var nodes = en.Cast<object>().OfType<XObject>().ToList();
                if (nodes.Count == 0) { Missing(op); return; }
                foreach (var n in nodes)
                {
                    switch (n)
                    {
                        case XAttribute a: OnAttribute(a, op); break;
                        case XElement e: OnElement(e, op); break;
                        case XText t:
                            if (op.Op == "set") t.Value = op.Value ?? "";
                            else if (op.Op == "remove") t.Remove();
                            break;
                    }
                }
            }

            private void Note(XElement el, string attr, string source, PatchOp op, string value, bool removes)
            {
                if (!_attrs.TryGetValue(el, out var byAttr)) _attrs[el] = byAttr = new Dictionary<string, List<Change>>(StringComparer.Ordinal);
                if (!byAttr.TryGetValue(attr, out var list)) byAttr[attr] = list = new List<Change>();
                list.Add(new Change { Source = source, Op = op, Value = value, Removes = removes });
            }

            private void OnAttribute(XAttribute a, PatchOp op)
            {
                var el = a.Parent;
                switch (op.Op)
                {
                    case "set": Note(el, a.Name.LocalName, op.Source, op, op.Value ?? "", false); a.Value = op.Value ?? ""; break;
                    case "append": a.Value += op.Value ?? ""; break;
                    case "prepend": a.Value = (op.Value ?? "") + a.Value; break;
                    case "removeattribute": Note(el, a.Name.LocalName, op.Source, op, null, true); a.Remove(); break;
                    case "csv": a.Value = Csv(a.Value, op); break;
                    default:
                        _r.Add(new Finding
                        {
                            Severity = Severity.Warning, Kind = FindingKind.BadPatch, Source = op.Source, SourceKind = KindOf(op.Source), File = op.Path, Line = op.Line,
                            Thing = op.Xpath, Title = $"{op.Source} has a change the game cannot use",
                            Detail = $"<{op.Op}> points at an attribute ({Describe(a)}); the game only takes that for set, append, prepend, removeattribute and csv, and skips it.",
                            Lines = { At(op) },
                        });
                        break;
                }
            }

            private void OnElement(XElement e, PatchOp op)
            {
                IEnumerable<XElement> Copies() => op.Elements.Select(x =>
                {
                    var c = new XElement(x);
                    c.AddAnnotation(new Prov { AddedBy = op.Source, Op = op });
                    _added.Add(c);
                    return c;
                }).ToList();
                switch (op.Op)
                {
                    case "set":
                        if (!_content.TryGetValue(e, out var list)) _content[e] = list = new List<Change>();
                        list.Add(new Change { Source = op.Source, Op = op, Value = op.Elements.Count > 0 ? string.Concat(op.Elements.Select(x => x.ToString(SaveOptions.DisableFormatting))) : op.Value });
                        e.RemoveNodes();
                        if (op.Elements.Count > 0) e.Add(Copies()); else e.Value = op.Value ?? "";
                        break;
                    case "setattribute":
                        if (string.IsNullOrEmpty(op.Name)) break;
                        Note(e, op.Name, op.Source, op, op.Value ?? "", false);
                        e.SetAttributeValue(op.Name, op.Value ?? "");
                        break;
                    case "append": if (op.Elements.Count > 0) e.Add(Copies()); else if (!string.IsNullOrEmpty(op.Value)) e.Add(new XText(op.Value)); break;
                    case "prepend": if (op.Elements.Count > 0) e.AddFirst(Copies()); break;
                    case "insertbefore": if (e.Parent != null) e.AddBeforeSelf(Copies()); break;
                    case "insertafter": if (e.Parent != null) e.AddAfterSelf(Copies()); break;
                    case "remove": if (e.Parent != null) Remove(e, op); break;
                    case "csv": e.Value = Csv(e.Value, op); break;
                    case "edit":
                        if (!_content.TryGetValue(e, out var edits)) _content[e] = edits = new List<Change>();
                        edits.Add(new Change { Source = op.Source, Op = op, Value = null });
                        break;
                    case "removeattribute":
                        _r.Add(new Finding
                        {
                            Severity = Severity.Warning, Kind = FindingKind.BadPatch, Source = op.Source, SourceKind = KindOf(op.Source), File = op.Path, Line = op.Line,
                            Thing = op.Xpath, Title = $"{op.Source} has a change the game cannot use",
                            Detail = $"<removeattribute> points at {Describe(e)} itself, not at one of its attributes (…/@name). The game skips it.",
                            Lines = { At(op) },
                        });
                        break;
                }
            }

            private static string Csv(string current, PatchOp op)
            {
                var d = string.IsNullOrEmpty(op.Delim) ? ',' : op.Delim[0];
                var have = (current ?? "").Split(d).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                var given = (op.Value ?? "").Split(d).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                if ((op.Name ?? "add").Equals("remove", StringComparison.OrdinalIgnoreCase)) have.RemoveAll(x => given.Contains(x));
                else foreach (var g in given) if (!have.Contains(g)) have.Add(g);
                return string.Join(d.ToString(), have);
            }

            private static string AddedBy(XElement e, out PatchOp op)
            {
                foreach (var a in e.AncestorsAndSelf())
                {
                    var p = a.Annotation<Prov>();
                    if (p != null) { op = p.Op; return p.AddedBy; }
                }
                op = null;
                return null;
            }

            private void Remove(XElement e, PatchOp op)
            {
                var r = new Removal { El = e, By = op.Source, Op = op, Thing = Describe(e) };
                var by = AddedBy(e, out var addedOp);
                if (by != null && !by.Equals(op.Source, StringComparison.OrdinalIgnoreCase)) { r.AddedBy = by; r.AddedOp = addedOp; }
                // Who changed it (or something in it) before: their change is lost.
                foreach (var d in e.DescendantsAndSelf())
                {
                    if (_attrs.TryGetValue(d, out var byAttr))
                        foreach (var c in byAttr.Values.SelectMany(x => x)) r.ChangedBy.Add((c.Source, c.Op));
                    if (_content.TryGetValue(d, out var cs)) foreach (var c in cs) r.ChangedBy.Add((c.Source, c.Op));
                    if (d != e && d.Annotation<Prov>() is Prov p) r.ChangedBy.Add((p.AddedBy, p.Op));
                }
                r.ChangedBy.RemoveAll(c => c.source.Equals(op.Source, StringComparison.OrdinalIgnoreCase) || (r.AddedBy != null && c.source.Equals(r.AddedBy, StringComparison.OrdinalIgnoreCase)));
                _removals.Add(r);
                if (DefOf(e) == e && Id(e) != null) _removedDefs[ModContent.Key(e.Name.LocalName, Id(e))] = r;
                e.Remove();
            }

            private void Missing(PatchOp op)
            {
                var (tag, name) = Target(op.Xpath);
                var removed = tag != null && _removedDefs.TryGetValue(ModContent.Key(tag, name), out var rm) && !rm.By.Equals(op.Source, StringComparison.OrdinalIgnoreCase) ? rm : null;
                var why = ConflictCheck.Missing(tag, name, op.Source, _order, _index, removed?.By);
                var thing = DescribeXpath(op.Xpath);
                var f = new Finding
                {
                    Severity = Severity.Warning, Kind = FindingKind.TargetMissing, Source = op.Source, SourceKind = KindOf(op.Source), Other = why?.Other,
                    File = op.Path, Line = op.Line, Thing = op.File + ":" + thing,
                    Title = op.Op == "edit" ? $"{op.Source} changes something that does not exist" : $"A change in {op.Source} finds nothing to change",
                    Detail = $"{op.Source} changes {thing} in {op.File}, but that does not exist" +
                             (why?.Text ?? " in your game: the mod may be made for another game version, or for a mod you do not have") +
                             $". The game skips this change (\"did not apply\"), so that part of {op.Source} does nothing.",
                    Lines = { At(op) },
                };
                if (removed != null) f.Lines.Add(At(removed.Op));
                if (why?.Fix != null) f.Fixes.Add(why.Fix);
                _r.Add(f);
            }

            private void SameValues(string file)
            {
                foreach (var kv in _attrs)
                {
                    var el = kv.Key;
                    if (el.Document == null) continue;   // removed later: Removals() tells
                    foreach (var at in kv.Value)
                    {
                        var changes = at.Value;
                        if (changes.Select(c => c.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 2) continue;
                        var last = changes[changes.Count - 1];
                        foreach (var g in changes.GroupBy(c => c.Source, StringComparer.OrdinalIgnoreCase))
                        {
                            if (g.Key.Equals(last.Source, StringComparison.OrdinalIgnoreCase)) continue;
                            var mine = g.Last();
                            if (mine.Removes == last.Removes && mine.Value == last.Value) continue;   // the same in the end
                            var thing = Describe(el, at.Key);
                            string Show(Change c) => c.Removes ? "removes it" : $"sets it to '{Short(c.Value, 40)}'";
                            var f = new Finding
                            {
                                Severity = Severity.Warning, Kind = FindingKind.SameValue, Source = mine.Source, SourceKind = KindOf(mine.Source), Other = last.Source,
                                File = mine.Op.Path, Line = mine.Op.Line, Thing = file + ":" + thing,
                                Title = $"{mine.Source} and {last.Source} change the same thing",
                                Detail = $"Both change {thing} in {file}: {mine.Source} {Show(mine)}, {last.Source} {Show(last)}. {last.Source} loads later, so its change is used and the one of {mine.Source} is lost.",
                                Lines = { At(mine.Op), At(last.Op) },
                            };
                            var a = _index.Catalog.Resource(mine.Source);
                            if (_index.Catalog.CanSwitch && a != null && _index.Catalog.Resource(last.Source) != null)
                                f.Fixes.Add(new Fix { Kind = FixKind.LoadAfter, Target = mine.Source, Other = last.Source, Label = $"Use the change of {mine.Source} (load it after {last.Source})" });
                            _r.Add(f);
                        }
                    }
                }
                foreach (var kv in _content)
                {
                    var el = kv.Key;
                    if (el.Document == null) continue;
                    var sets = kv.Value.Where(c => c.Op.Op == "set").ToList();
                    if (sets.Select(c => c.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 2) continue;
                    var last = sets[sets.Count - 1];
                    foreach (var g in sets.GroupBy(c => c.Source, StringComparer.OrdinalIgnoreCase).Where(g => !g.Key.Equals(last.Source, StringComparison.OrdinalIgnoreCase)))
                    {
                        var mine = g.Last();
                        if (mine.Value == last.Value) continue;
                        var thing = Describe(el);
                        var f = new Finding
                        {
                            Severity = Severity.Warning, Kind = FindingKind.SameValue, Source = mine.Source, SourceKind = KindOf(mine.Source), Other = last.Source,
                            File = mine.Op.Path, Line = mine.Op.Line, Thing = file + ":" + thing,
                            Title = $"{mine.Source} and {last.Source} change the same thing",
                            Detail = $"Both replace what is inside {thing} in {file}. {last.Source} loads later, so its version is used and the one of {mine.Source} is lost.",
                            Lines = { At(mine.Op), At(last.Op) },
                        };
                        if (_index.Catalog.CanSwitch && _index.Catalog.Resource(mine.Source) != null && _index.Catalog.Resource(last.Source) != null)
                            f.Fixes.Add(new Fix { Kind = FixKind.LoadAfter, Target = mine.Source, Other = last.Source, Label = $"Use the change of {mine.Source} (load it after {last.Source})" });
                        _r.Add(f);
                    }
                }
            }

            private void Removals()
            {
                foreach (var r in _removals)
                {
                    if (r.AddedBy != null)
                        _r.Add(new Finding
                        {
                            Severity = Severity.Warning, Kind = FindingKind.RemovedChanged, Source = r.AddedBy, SourceKind = KindOf(r.AddedBy), Other = r.By,
                            File = r.AddedOp?.Path, Line = r.AddedOp?.Line ?? 0, Thing = r.Op.File + ":" + r.Thing,
                            Title = $"{r.By} removes what {r.AddedBy} adds",
                            Detail = $"{r.AddedBy} adds {r.Thing} to {r.Op.File} and {r.By}, which loads later, removes it again. What {r.AddedBy} adds there is lost.",
                            Lines = { r.AddedOp != null ? At(r.AddedOp) : r.AddedBy, At(r.Op) },
                        });
                    foreach (var c in r.ChangedBy.GroupBy(x => x.source, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
                        _r.Add(new Finding
                        {
                            Severity = Severity.Warning, Kind = FindingKind.RemovedChanged, Source = c.source, SourceKind = KindOf(c.source), Other = r.By,
                            File = c.op?.Path, Line = c.op?.Line ?? 0, Thing = r.Op.File + ":" + r.Thing,
                            Title = $"{r.By} removes what {c.source} changes",
                            Detail = $"{c.source} changes {r.Thing} in {r.Op.File} and {r.By}, which loads later, removes it. The change of {c.source} is lost.",
                            Lines = { c.op != null ? At(c.op) : c.source, At(r.Op) },
                        });
                }
            }

            private void Duplicates(string file)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var e in _added)
                {
                    if (e.Document == null || e.Parent == null) continue;
                    var id = Id(e);
                    if (id == null || DefOf(e) != e || e.Name.LocalName == "recipe") continue;   // several recipes for one item are normal
                    var same = e.Parent.Elements(e.Name).Where(x => x != e && Id(x) == id).ToList();
                    if (same.Count == 0) continue;
                    var key = file + "|" + e.Name.LocalName + "|" + id;
                    if (!seen.Add(key)) continue;
                    var all = e.Parent.Elements(e.Name).Where(x => Id(x) == id).ToList();
                    var first = all[0];
                    var lastEl = all[all.Count - 1];
                    var firstBy = AddedBy(first, out var firstOp);
                    var lastBy = AddedBy(lastEl, out var lastOp);
                    if (lastBy == null) { lastBy = AddedBy(e, out lastOp); }
                    if (lastBy == null) continue;
                    var kind = Word(e.Name.LocalName);
                    var f = new Finding
                    {
                        Severity = Severity.Warning, Kind = FindingKind.Duplicate, Source = lastBy, SourceKind = KindOf(lastBy), Other = firstBy ?? "the game",
                        File = lastOp?.Path, Line = lastOp?.Line ?? 0, Thing = file + ":" + kind + " " + id,
                        Title = firstBy == null ? $"{lastBy} adds {kind} {id}, which the game already has"
                              : firstBy.Equals(lastBy, StringComparison.OrdinalIgnoreCase) ? $"{lastBy} adds {kind} {id} twice"
                              : $"{firstBy} and {lastBy} both add {kind} {id}",
                        Detail = $"{file} then has two of {kind} {id}. The game keeps only one of them (or refuses the file), so one does not work as meant.",
                    };
                    if (firstOp != null) f.Lines.Add(At(firstOp));
                    if (lastOp != null) f.Lines.Add(At(lastOp));
                    _r.Add(f);
                }
            }

            // ------------------------------------------------------------------ references

            private readonly Dictionary<string, HashSet<string>> _names = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

            /// <summary>The names (or ids) of tag in a game file after every change: the replayed file, else the game's own.</summary>
            private HashSet<string> Names(string file, string tag, string attr, List<SourceContent> sources)
            {
                var key = file + "|" + tag;
                if (_names.TryGetValue(key, out var set)) return set;
                set = new HashSet<string>(StringComparer.Ordinal);
                if (_final.TryGetValue(file, out var doc)) { foreach (var e in doc.Descendants(tag)) if ((string)e.Attribute(attr) is string n) set.Add(n); }
                else
                {
                    var path = string.IsNullOrEmpty(_gameConfigDir) ? null : Path.Combine(_gameConfigDir, file);
                    if (path == null || !System.IO.File.Exists(path)) return _names[key] = null;
                    try
                    {
                        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
                        while (reader.Read())
                            if (reader.NodeType == XmlNodeType.Element && reader.Name == tag && reader.GetAttribute(attr) is string n) set.Add(n);
                    }
                    catch { return _names[key] = null; }
                    // Adds this check could not replay (another file the game never had) still count.
                    foreach (var s in sources) foreach (var d in s.Defines.Concat(s.MaybeDefines)) if (d.StartsWith(tag + ":", StringComparison.Ordinal)) set.Add(d.Substring(tag.Length + 1));
                }
                foreach (var s in sources) foreach (var d in s.MaybeDefines) if (d.StartsWith(tag + ":", StringComparison.Ordinal)) set.Add(d.Substring(tag.Length + 1));
                return _names[key] = set;
            }

            /// <summary>Who is behind an attribute's value: the last mod that changed it, else the mod that added its element (null: the game's own).</summary>
            private string Behind(XAttribute a, out PatchOp op)
            {
                op = null;
                if (a == null) return null;
                if (_allAttrs.TryGetValue(a.Parent, out var byAttr) && byAttr.TryGetValue(a.Name.LocalName, out var list) && list.Count > 0 && !list[list.Count - 1].Removes)
                {
                    op = list[list.Count - 1].Op;
                    return list[list.Count - 1].Source;
                }
                return AddedBy(a.Parent, out op);
            }

            private readonly Dictionary<XElement, Dictionary<string, List<Change>>> _allAttrs = new Dictionary<XElement, Dictionary<string, List<Change>>>();

            /// <summary>
            /// Items, blocks and entity classes that build on (Extends) something nothing adds, and recipes whose item or
            /// ingredient nothing adds: the game stops loading that file and the world does not start. Only what a mod added
            /// or changed is checked.
            /// </summary>
            public void References(List<SourceContent> sources)
            {
                void Check(string file, IEnumerable<(XAttribute a, string what)> refs, Func<string, bool> exists, string tag, string fatal)
                {
                    foreach (var (a, what) in refs)
                    {
                        if (a == null || string.IsNullOrWhiteSpace(a.Value)) continue;
                        var by = Behind(a, out var op);
                        if (by == null) continue;
                        var name = a.Value.Trim();
                        if (exists(name)) continue;
                        var why = ConflictCheck.Missing(tag, name, by, _order, _index);
                        var owner = DefOf(a.Parent);
                        var f = new Finding
                        {
                            Severity = Severity.Error, Kind = FindingKind.MissingReference, Source = by, SourceKind = KindOf(by), Other = why?.Other,
                            File = op?.Path, Line = op?.Line ?? 0, Thing = file + ":" + what + ":" + name,
                            Title = $"{by} uses {Word(tag)} {name}, which does not exist",
                            Detail = $"{Describe(owner)} {what} {Word(tag)} {name}, but nothing adds it" + (why?.Text ?? "") + $". The game stops loading {file}" + (fatal != null ? $" ({fatal})" : "") + " and the world does not start.",
                        };
                        if (op != null) f.Lines.Add(At(op));
                        if (why?.Fix != null) f.Fixes.Add(why.Fix);
                        _r.Add(f);
                    }
                }
                if (_final.TryGetValue("items.xml", out var items))
                {
                    var names = Names("items.xml", "item", "name", sources);
                    if (names != null)
                        Check("items.xml", items.Root?.Elements("item").Select(i => (i.Elements("property").FirstOrDefault(p => (string)p.Attribute("name") == "Extends")?.Attribute("value"), "builds on")) ?? Enumerable.Empty<(XAttribute, string)>(),
                              names.Contains, "item", null);
                }
                if (_final.TryGetValue("blocks.xml", out var blocks))
                {
                    var names = Names("blocks.xml", "block", "name", sources);
                    if (names != null)
                        Check("blocks.xml", blocks.Root?.Elements("block").Select(b => (b.Elements("property").FirstOrDefault(p => (string)p.Attribute("name") == "Extends")?.Attribute("value"), "builds on")) ?? Enumerable.Empty<(XAttribute, string)>(),
                              names.Contains, "block", "\"Could not find Extends block\"");
                }
                if (_final.TryGetValue("entityclasses.xml", out var ents))
                {
                    var names = Names("entityclasses.xml", "entity_class", "name", sources);
                    if (names != null)
                        Check("entityclasses.xml", ents.Root?.Elements("entity_class").Select(e => (e.Attribute("extends"), "builds on")) ?? Enumerable.Empty<(XAttribute, string)>(),
                              names.Contains, "entity_class", "\"Did not find 'extends' entity\"");
                }
                if (_final.TryGetValue("recipes.xml", out var recipes))
                {
                    var itemNames = Names("items.xml", "item", "name", sources);
                    var blockNames = Names("blocks.xml", "block", "name", sources);
                    var materials = Names("materials.xml", "material", "id", sources) ?? new HashSet<string>();
                    if (itemNames != null && blockNames != null)
                    {
                        bool Thing(string n) => itemNames.Contains(n) || blockNames.Contains(n);
                        var rs = recipes.Root?.Elements("recipe").ToList() ?? new List<XElement>();
                        Check("recipes.xml", rs.Select(r => (r.Attribute("name"), "is a recipe for")), Thing, "item", "\"No item/block with name '…' existing\"");
                        Check("recipes.xml", rs.SelectMany(r => r.Elements("ingredient")).Select(i => (i.Attribute("name"), "needs")), n => Thing(n) || materials.Contains(n), "item", "\"No item/block/material with name '…'\"");
                    }
                }
            }
        }
    }
}
