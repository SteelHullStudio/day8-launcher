// Shared file: day8-launcher (src/Day8.Launcher.Core/Checks) and day8-core (src/Day8Core/Checks) hold the same file.
// Change both together; the local tests of each repository compare the two copies when the other checkout is at hand.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Day8.Checks
{
    /// <summary>One change a mod makes to a game config file: a patch of a modlet, or what a Lua content script asks for.</summary>
    public sealed class PatchOp
    {
        /// <summary>The mod or resource.</summary>
        public string Source;
        /// <summary>The game's config file, in the game's spelling ("items.xml", "XUi_InGame/windows.xml").</summary>
        public string File;
        /// <summary>set, setattribute, removeattribute, append, prepend, insertbefore, insertafter, remove, csv; edit (Lua EditItem and the like: the target must exist).</summary>
        public string Op;
        public string Xpath;
        /// <summary>setattribute and removeattribute: the attribute; csv: add or remove.</summary>
        public string Name;
        /// <summary>A text value (set on an attribute, setattribute, append to an attribute, csv).</summary>
        public string Value;
        public List<XElement> Elements = new List<XElement>();
        public string Delim = ",";
        /// <summary>Where it is written: the full path, the same for people ("feel-pokemon/game/Config/items.xml") and the line.</summary>
        public string Path, Shown;
        public int Line;

        public override string ToString() => $"{Source}: {Op} {File} {Xpath}";
        public string Patch() => $"<{Op} xpath=\"{Xpath}\"{(Name != null ? $" name=\"{Name}\"" : "")}>";
    }

    /// <summary>Something wrong with a mod's files themselves (not valid XML, a change the game does not know).</summary>
    public sealed class ContentProblem
    {
        public FindingKind Kind;
        public string Source, Path, Shown, Message;
        public int Line;
    }

    /// <summary>All a mod or resource changes, and what the checks need to know about it.</summary>
    public sealed class SourceContent
    {
        public ContentCatalog.Entry Entry;
        public readonly List<PatchOp> Ops = new List<PatchOp>();
        public readonly List<ContentProblem> Problems = new List<ContentProblem>();
        /// <summary>What it adds: "item:gunFoo", "block:cntFoo" (tag and name or id).</summary>
        public readonly HashSet<string> Defines = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>Defines that sit in a condition the check cannot decide: they may exist.</summary>
        public readonly HashSet<string> MaybeDefines = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>Other mods whose files it uses (@modfolder(Name):).</summary>
        public readonly SortedSet<string> ModfolderRefs = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>All of its XML and Lua as text: who mentions a name.</summary>
        public readonly StringBuilder Text = new StringBuilder();
        /// <summary>Changes the check cannot judge (conditions only the game decides, Lua loops and functions).</summary>
        public int Unsure;

        public string Name => Entry?.Name;

        // The text as one string, made once (again only when Text grew), and the answer per name: a log with thousands of
        // "unknown block" lines asks for the same few names again and again.
        private string _all;
        private int _allLength = -1;
        private readonly Dictionary<string, bool> _mentions = new Dictionary<string, bool>(StringComparer.Ordinal);

        /// <summary>Whether its XML or Lua names <paramref name="token"/> as a whole name (not part of a longer one).</summary>
        public bool Mentions(string token)
        {
            if (string.IsNullOrEmpty(token)) return false;
            lock (_mentions)
            {
                if (_allLength != Text.Length) { _all = Text.ToString(); _allLength = Text.Length; _mentions.Clear(); }
                if (_mentions.TryGetValue(token, out var hit)) return hit;
                hit = Names(_all, token);
                if (_mentions.Count < 20000) _mentions[token] = hit;
                return hit;
            }
        }

        private static bool NamePart(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-';

        private static bool Names(string all, string token)
        {
            for (int i = all.IndexOf(token, StringComparison.Ordinal); i >= 0; i = all.IndexOf(token, i + 1, StringComparison.Ordinal))
            {
                var end = i + token.Length;
                if ((i == 0 || !(NamePart(all[i - 1]) || all[i - 1] == '.')) && (end >= all.Length || !NamePart(all[end]))) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Reads what a mod or resource changes in the game's config: the patches of a modlet's Config folder (a game mod, a
    /// Legacy XML resource's game/ folder) and the PatchXml/Item/Block/... calls of a Lua content resource. Conditions are
    /// decided for the game and the mods at hand where that is possible; the rest counts as unsure. Only reads.
    /// </summary>
    public static class ModContent
    {
        private static readonly string[] Ops = { "set", "setattribute", "removeattribute", "append", "prepend", "insertbefore", "insertafter", "remove", "csv" };
        private static readonly Regex ModfolderRx = new Regex(@"@modfolder\(([^)]+)\):");
        private static readonly Regex ModLoadedRx = new Regex(@"mod_loaded\(\s*'([^']*)'\s*\)", RegexOptions.IgnoreCase);

        /// <summary>Reads one catalog entry. <paramref name="gameFile"/> maps a Config-relative path to the game's file (null: the game never reads it).</summary>
        public static SourceContent Read(ContentCatalog.Entry e, Func<string, string> gameFile, Func<string, bool> loaded, int[] gameVersion)
        {
            var c = new SourceContent { Entry = e };
            if (e?.Dir == null || !Directory.Exists(e.Dir)) return c;
            try
            {
                if (e.Kind == SourceKind.Resource && e.LuaContent && !e.LegacyXml) ReadLua(c, e.Dir, gameFile, loaded, gameVersion);
                else
                {
                    var root = e.Kind == SourceKind.Resource && Directory.Exists(Path.Combine(e.Dir, "game")) ? Path.Combine(e.Dir, "game") : e.Dir;
                    ReadModlet(c, root, gameFile, loaded, gameVersion);
                }
            }
            catch (Exception ex) { c.Problems.Add(new ContentProblem { Kind = FindingKind.BadPatch, Source = e.Name, Message = "could not be read: " + ex.Message }); }
            foreach (Match m in ModfolderRx.Matches(c.Text.ToString()))
            {
                var n = m.Groups[1].Value.Trim();
                if (n.Length > 0 && !n.Equals(e.Name, StringComparison.OrdinalIgnoreCase)) c.ModfolderRefs.Add(n);
            }
            return c;
        }

        /// <summary>The config files of game 3.5 (Data/Config): used when the game's own folder is not at hand.</summary>
        public static readonly string[] GameConfigFiles =
        {
            "archetypes.xml", "biomes.xml", "blockplaceholders.xml", "blocks.xml", "buffs.xml", "challenges.xml", "dialogs.xml", "dmscontent.xml",
            "entityclasses.xml", "entitygroups.xml", "events.xml", "gameevents.xml", "gamestages.xml", "item_modifiers.xml", "items.xml",
            "loadingscreen.xml", "loot.xml", "materials.xml", "misc.xml", "music.xml", "nav_objects.xml", "npc.xml", "painting.xml",
            "physicsbodies.xml", "progression.xml", "qualityinfo.xml", "quests.xml", "recipes.xml", "rwgmixer.xml", "sandbox_overrides.xml",
            "shapes.xml", "signs.xml", "sounds.xml", "spawning.xml", "subtitles.xml", "toolbelt.xml", "traders.xml", "twitch.xml",
            "twitch_events.xml", "ui_display.xml", "utilityai.xml", "vehicles.xml", "videos.xml", "weathersurvival.xml", "worldglobal.xml",
            "XUi_Common/styles.xml", "XUi_Common/templates.xml",
            "XUi_InGame/styles.xml", "XUi_InGame/templates.xml", "XUi_InGame/windows.xml", "XUi_InGame/xui.xml",
            "XUi_Menu/styles.xml", "XUi_Menu/templates.xml", "XUi_Menu/windows.xml", "XUi_Menu/xui.xml",
        };

        /// <summary>A path under root, relative, with forward slashes.</summary>
        public static string Rel(string root, string full) =>
            Path.GetFullPath(full).Substring(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length + 1).Replace('\\', '/');

        /// <summary>The game's config files: from its Data/Config folder, else the list Day8 knows. Maps any spelling to the game's.</summary>
        public static Func<string, string> GameFiles(string gameConfigDir)
        {
            IEnumerable<string> names = GameConfigFiles;
            try
            {
                if (!string.IsNullOrEmpty(gameConfigDir) && Directory.Exists(gameConfigDir))
                    names = Directory.GetFiles(gameConfigDir, "*.xml", SearchOption.AllDirectories).Select(f => Rel(gameConfigDir, f));
            }
            catch { }
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in names) map[n.Replace('\\', '/')] = n.Replace('\\', '/');
            return rel => rel != null && map.TryGetValue(rel.Replace('\\', '/').TrimStart('/'), out var g) ? g : null;
        }

        // ------------------------------------------------------------------ modlets

        private static void ReadModlet(SourceContent c, string root, Func<string, string> gameFile, Func<string, bool> loaded, int[] gameVersion)
        {
            var cfg = Path.Combine(root, "Config");
            if (!Directory.Exists(cfg)) return;
            foreach (var f in Directory.GetFiles(cfg, "*.xml", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
            {
                var rel = Rel(cfg, f);
                var file = gameFile(rel);
                if (file == null) continue;   // the game never reads it (optional_*.xml, a misspelled name)
                ReadPatchFile(c, f, file, Shown(c, f), loaded, gameVersion, 0);
            }
        }

        private static string Shown(SourceContent c, string path)
        {
            try { return c.Entry.Name + "/" + Rel(c.Entry.Dir, path); } catch { return System.IO.Path.GetFileName(path); }
        }

        private static void ReadPatchFile(SourceContent c, string path, string file, string shown, Func<string, bool> loaded, int[] gameVersion, int depth)
        {
            string text;
            try { text = File.ReadAllText(path); }
            catch (Exception e) { c.Problems.Add(new ContentProblem { Kind = FindingKind.BrokenXml, Source = c.Name, Path = path, Shown = shown, Message = "cannot be read: " + e.Message }); return; }
            c.Text.Append(text).Append('\n');
            XDocument doc;
            try { doc = XDocument.Parse(text, LoadOptions.SetLineInfo); }
            catch (XmlException e)
            {
                c.Problems.Add(new ContentProblem { Kind = FindingKind.BrokenXml, Source = c.Name, Path = path, Shown = shown, Line = e.LineNumber, Message = e.Message });
                return;
            }
            if (doc.Root == null) return;
            var ctx = new XmlCtx { C = c, Path = path, File = file, Shown = shown, Loaded = loaded, Game = gameVersion, Depth = depth };
            Walk(doc.Root.Elements(), ctx, sure: true);
        }

        private sealed class XmlCtx
        {
            public SourceContent C;
            public string Path, File, Shown;
            public Func<string, bool> Loaded;
            public int[] Game;
            public int Depth;
        }

        private static int LineOf(XObject o) => o is IXmlLineInfo li && li.HasLineInfo() ? li.LineNumber : 0;

        private static void Walk(IEnumerable<XElement> ops, XmlCtx x, bool sure)
        {
            var c = x.C;
            foreach (var op in ops)
            {
                var tag = op.Name.LocalName.ToLowerInvariant();
                var line = LineOf(op);
                if (tag == "conditional")
                {
                    var taken = Decide(op, x);
                    if (taken == null) { Unsure(c, op.Descendants().Count(d => Ops.Contains(d.Name.LocalName.ToLowerInvariant())), op.Descendants(), x.File); continue; }
                    if (taken.Count > 0) Walk(taken, x, sure);
                    continue;
                }
                if (tag == "include")
                {
                    var name = (string)op.Attribute("filename");
                    var inc = name == null ? null : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(x.Path) ?? "", name.Replace('\\', '/'));
                    if (inc != null && File.Exists(inc) && x.Depth < 4) ReadPatchFile(c, inc, x.File, Shown(c, inc), x.Loaded, x.Game, x.Depth + 1);
                    else c.Problems.Add(new ContentProblem { Kind = FindingKind.BadPatch, Source = c.Name, Path = x.Path, Shown = x.Shown, Line = line, Message = $"<include> of a file that is not there ({name})" });
                    continue;
                }
                if (!Ops.Contains(tag))
                {
                    c.Problems.Add(new ContentProblem { Kind = FindingKind.BadPatch, Source = c.Name, Path = x.Path, Shown = x.Shown, Line = line, Message = $"<{op.Name.LocalName}> is not a change the game knows (set, append, remove, ...): the game skips it" });
                    continue;
                }
                var xpath = ((string)op.Attribute("xpath"))?.Trim();
                if (string.IsNullOrEmpty(xpath))
                {
                    c.Problems.Add(new ContentProblem { Kind = FindingKind.BadPatch, Source = c.Name, Path = x.Path, Shown = x.Shown, Line = line, Message = $"<{op.Name.LocalName}> has no xpath: the game skips it" });
                    continue;
                }
                var p = new PatchOp
                {
                    Source = c.Name, File = x.File, Op = tag, Xpath = xpath, Path = x.Path, Shown = x.Shown, Line = line,
                    Name = tag == "csv" ? (string)op.Attribute("op") : (string)op.Attribute("name"),
                    Delim = (string)op.Attribute("delim") ?? ",",
                };
                var kids = op.Elements().ToList();
                if (tag == "removeattribute")
                {
                    var m = Regex.Match(xpath, @"/@([A-Za-z_][\w.\-]*)$");
                    p.Name = m.Success ? m.Groups[1].Value : p.Name;
                }
                if (kids.Count > 0 && tag != "setattribute" && tag != "csv") p.Elements.AddRange(kids.Select(k => StripLineInfo(k)));
                else p.Value = string.Concat(op.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
                if (sure) Add(c, p); else { c.Unsure++; Defines(c, p, maybe: true); }
            }
        }

        /// <summary>A copy without line info, comments and whitespace-only text: what the game would add.</summary>
        private static XElement StripLineInfo(XElement e) =>
            new XElement(e.Name, e.Attributes().Where(a => !a.IsNamespaceDeclaration), e.Nodes().Where(n => n is XElement || (n is XText t && !string.IsNullOrWhiteSpace(t.Value))).Select(n => n is XElement ce ? (object)StripLineInfo(ce) : new XText(((XText)n).Value)));

        private static void Unsure(SourceContent c, int count, IEnumerable<XElement> nodes, string file)
        {
            c.Unsure += Math.Max(1, count);
            // What sits in an undecided branch may exist: never report it missing.
            foreach (var op in nodes.Where(n => Ops.Contains(n.Name.LocalName.ToLowerInvariant())))
                Defines(c, new PatchOp { Op = op.Name.LocalName.ToLowerInvariant(), File = file, Xpath = (string)op.Attribute("xpath"), Elements = op.Elements().ToList() }, maybe: true);
        }

        /// <summary>The branch of a &lt;conditional&gt; the game takes (the elements in it), or null when only the game can tell.</summary>
        private static List<XElement> Decide(XElement cnd, XmlCtx x)
        {
            foreach (var br in cnd.Elements())
            {
                var n = br.Name.LocalName.ToLowerInvariant();
                if (n == "else") return br.Elements().ToList();
                if (n != "if") return null;
                var r = Condition((string)br.Attribute("cond"), x.Loaded, x.Game);
                if (r == null) return null;
                if (r == true) return br.Elements().ToList();
            }
            return new List<XElement>();
        }

        /// <summary>A modlet condition for this game and these mods: true, false, or null when only the game can tell.</summary>
        public static bool? Condition(string cond, Func<string, bool> loaded, int[] game)
        {
            if (string.IsNullOrWhiteSpace(cond)) return null;
            // mod_loaded('X') is known here: the mods and resources of this game. The rest is the game version (or the game's).
            var c = ModLoadedRx.Replace(cond, m => loaded != null && loaded(m.Groups[1].Value.Trim()) ? "true" : "false");
            if (game == null && Regex.IsMatch(c, @"game_version|version\s*\(", RegexOptions.IgnoreCase)) return null;
            var r = XmlConditions.EvaluateAt(c, game ?? XmlConditions.OldestGame);
            return r.Kind == XmlConditions.Kind.True ? true : r.Kind == XmlConditions.Kind.False ? false : (bool?)null;
        }

        private static void Add(SourceContent c, PatchOp p)
        {
            c.Ops.Add(p);
            Defines(c, p, maybe: false);
        }

        /// <summary>Tags whose elements are definitions other things refer to by name (or id).</summary>
        private static readonly HashSet<string> DefTags = new HashSet<string>(StringComparer.Ordinal)
        {
            "item", "block", "entity_class", "buff", "item_modifier", "lootgroup", "lootcontainer", "recipe", "quest", "entitygroup",
            "SoundDataNode", "material", "trader_info", "challenge", "perk", "skill", "attribute", "book", "crafting_skill", "biome",
            "window", "window_group", "vehicle", "shape", "spawner", "entityspawner", "action_sequence", "dialog",
        };

        public static string Key(string tag, string name) => tag + ":" + name;

        private static void Defines(SourceContent c, PatchOp p, bool maybe)
        {
            if (p.Op != "append" && p.Op != "prepend" && p.Op != "insertbefore" && p.Op != "insertafter") return;
            var set = maybe ? c.MaybeDefines : c.Defines;
            foreach (var e in p.Elements ?? new List<XElement>())
            {
                var id = (string)e.Attribute("name") ?? (string)e.Attribute("id");
                if (id == null) continue;
                // Under the file's root (/items, /blocks...) everything named counts; deeper only the known definition tags.
                if (DefTags.Contains(e.Name.LocalName) || Regex.IsMatch(p.Xpath ?? "", @"^/[A-Za-z_][\w\-]*/?$")) set.Add(Key(e.Name.LocalName, id));
            }
        }

        // ------------------------------------------------------------------ Lua content scripts

        private static readonly Regex ScriptsRx = new Regex(@"content_scripts\s*\(?\s*\{([^}]*)\}", RegexOptions.Singleline);

        private static void ReadLua(SourceContent c, string dir, Func<string, string> gameFile, Func<string, bool> loaded, int[] gameVersion)
        {
            var manifest = Path.Combine(dir, "resource.lua");
            var globs = new List<string>();
            try
            {
                var m = ScriptsRx.Match(File.Exists(manifest) ? File.ReadAllText(manifest) : "");
                if (m.Success) foreach (Match s in Regex.Matches(m.Groups[1].Value, @"'([^']+)'|""([^""]+)""")) globs.Add((s.Groups[1].Success ? s.Groups[1] : s.Groups[2]).Value);
            }
            catch { }
            if (globs.Count == 0) globs.Add("content/*.lua");
            var files = new List<string>();
            foreach (var g in globs)
            {
                var rel = g.Replace('\\', '/');
                var folder = Path.Combine(dir, Path.GetDirectoryName(rel) ?? "");
                var pattern = Path.GetFileName(rel);
                if (!Directory.Exists(folder)) continue;
                foreach (var f in Directory.GetFiles(folder, pattern).OrderBy(x => x, StringComparer.Ordinal))
                    if (!files.Contains(f)) files.Add(f);
            }
            foreach (var f in files)
            {
                string text;
                try { text = File.ReadAllText(f); } catch { continue; }
                c.Text.Append(text).Append('\n');
                new LuaReader(c, f, Shown(c, f), text, gameFile, loaded, gameVersion).Run();
            }
        }

        /// <summary>A placeholder for a Lua value the reader cannot know (a variable, a call).</summary>
        private sealed class Unknown { public static readonly Unknown Value = new Unknown(); }

        private sealed class LuaTable
        {
            public readonly List<object> Array = new List<object>();
            public readonly Dictionary<string, object> Hash = new Dictionary<string, object>(StringComparer.Ordinal);
            public object Get(string k) => Hash.TryGetValue(k, out var v) ? v : null;
        }

        private sealed class Tok
        {
            public char Kind;   // n name, s string, d number, p punctuation
            public string Text;
            public int Line;
            public override string ToString() => Text;
        }

        /// <summary>
        /// Reads a content script well enough to see its PatchXml, Item, Block, EditItem, ... calls with literal arguments,
        /// and the if-blocks around them (GameVersionAtLeast, ResourceStarted). Calls inside loops or functions, or with
        /// arguments only the script knows, count as unsure. Never runs anything.
        /// </summary>
        private sealed class LuaReader
        {
            private readonly SourceContent _c;
            private readonly string _path, _shown;
            private readonly Func<string, string> _gameFile;
            private readonly Func<string, bool> _loaded;
            private readonly int[] _game;
            private readonly List<Tok> _t;
            private int _i;
            /// <summary>Open blocks: whether calls in them run for sure (true), never (false), or maybe (null).</summary>
            private readonly List<Frame> _frames = new List<Frame>();

            private sealed class Frame { public string Kind; public bool? Run; public bool Taken, Unknown; public bool? Parent; }

            public LuaReader(SourceContent c, string path, string shown, string text, Func<string, string> gameFile, Func<string, bool> loaded, int[] game)
            {
                _c = c; _path = path; _shown = shown; _gameFile = gameFile; _loaded = loaded; _game = game;
                _t = Tokenize(text);
            }

            private bool? Running => _frames.Count == 0 ? true : _frames[_frames.Count - 1].Run;
            private Tok Peek(int o = 0) => _i + o < _t.Count ? _t[_i + o] : null;
            private bool Is(Tok t, string s) => t != null && t.Text == s && t.Kind != 's';

            public void Run()
            {
                while (_i < _t.Count)
                {
                    var t = _t[_i];
                    if (t.Kind == 'n')
                    {
                        switch (t.Text)
                        {
                            case "if": _i++; Push("if", Cond("then")); continue;
                            case "elseif":
                            {
                                _i++;
                                var cond = Cond("then");
                                var f = _frames.Count > 0 && _frames[_frames.Count - 1].Kind == "if" ? _frames[_frames.Count - 1] : null;
                                if (f == null) continue;
                                if (f.Taken || f.Parent == false || cond == false) f.Run = false;
                                else if (cond == null || f.Unknown || f.Parent == null) f.Run = null;
                                else { f.Run = f.Parent; f.Taken = true; }
                                if (cond == null) f.Unknown = true;
                                continue;
                            }
                            case "else":
                            {
                                _i++;
                                var f = _frames.Count > 0 && _frames[_frames.Count - 1].Kind == "if" ? _frames[_frames.Count - 1] : null;
                                if (f == null) continue;
                                f.Run = f.Taken || f.Parent == false ? false : f.Unknown || f.Parent == null ? null : f.Parent;
                                continue;
                            }
                            case "end": _i++; if (_frames.Count > 0) _frames.RemoveAt(_frames.Count - 1); continue;
                            case "function": _i++; SkipParams(); Push("function", null); continue;
                            case "for":
                            case "while": _i++; SkipUntil("do"); Push("loop", null); continue;
                            case "do": _i++; Push("do", Running); continue;
                            case "repeat": _i++; Push("repeat", null); continue;
                            case "until": _i++; if (_frames.Count > 0) _frames.RemoveAt(_frames.Count - 1); SkipExpression(); continue;
                        }
                        if (Is(Peek(1), "(") && Calls.Contains(t.Text) && !Is(_i > 0 ? _t[_i - 1] : null, ".") && !Is(_i > 0 ? _t[_i - 1] : null, ":"))
                        {
                            var line = t.Line;
                            _i += 2;
                            var args = Args();
                            Call(t.Text, args, line);
                            continue;
                        }
                    }
                    _i++;
                }
            }

            private static readonly HashSet<string> Calls = new HashSet<string>(StringComparer.Ordinal)
            {
                "PatchXml", "Item", "Block", "EditItem", "EditBlock", "ReplaceItem", "ReplaceBlock", "Recipe", "RemoveRecipe", "LootGroup", "AddLoot",
            };

            private void Push(string kind, bool? cond)
            {
                var parent = Running;
                bool? run = kind == "if" ? (parent == false ? false : cond == null || parent == null ? null : cond == true ? parent : false) : kind == "do" ? parent : (parent == false ? false : null);
                _frames.Add(new Frame { Kind = kind, Run = run, Parent = parent, Taken = kind == "if" && cond == true, Unknown = kind == "if" && cond == null });
            }

            private void SkipParams()
            {
                // function name(params) or function(params): up to the closing parenthesis.
                while (_i < _t.Count && !Is(_t[_i], "(")) _i++;
                var depth = 0;
                while (_i < _t.Count)
                {
                    if (Is(_t[_i], "(")) depth++;
                    else if (Is(_t[_i], ")") && --depth == 0) { _i++; return; }
                    _i++;
                }
            }

            private void SkipUntil(string word)
            {
                while (_i < _t.Count && !(_t[_i].Kind == 'n' && _t[_i].Text == word)) _i++;
                if (_i < _t.Count) _i++;
            }

            private void SkipExpression()
            {
                // until's condition: to the end of the line.
                var line = _i > 0 ? _t[_i - 1].Line : 0;
                while (_i < _t.Count && _t[_i].Line == line) _i++;
            }

            /// <summary>An if-condition up to <paramref name="until"/>: true, false, or null when it cannot be known here.</summary>
            private bool? Cond(string until)
            {
                var start = _i;
                while (_i < _t.Count && !(_t[_i].Kind == 'n' && _t[_i].Text == until)) _i++;
                var toks = _t.GetRange(start, _i - start);
                if (_i < _t.Count) _i++;
                var p = 0;
                try
                {
                    var r = Or(toks, ref p);
                    return p == toks.Count ? r : null;
                }
                catch (FormatException) { return null; }
            }

            private bool? Or(List<Tok> t, ref int p)
            {
                var v = And(t, ref p);
                while (p < t.Count && t[p].Kind == 'n' && t[p].Text == "or") { p++; var r = And(t, ref p); v = v == true || r == true ? true : v == null || r == null ? null : (bool?)false; }
                return v;
            }

            private bool? And(List<Tok> t, ref int p)
            {
                var v = Not(t, ref p);
                while (p < t.Count && t[p].Kind == 'n' && t[p].Text == "and") { p++; var r = Not(t, ref p); v = v == false || r == false ? false : v == null || r == null ? null : (bool?)true; }
                return v;
            }

            private bool? Not(List<Tok> t, ref int p)
            {
                if (p < t.Count && t[p].Kind == 'n' && t[p].Text == "not") { p++; var v = Not(t, ref p); return v == null ? null : !v; }
                return Atom(t, ref p);
            }

            private bool? Atom(List<Tok> t, ref int p)
            {
                if (p >= t.Count) throw new FormatException();
                var a = t[p++];
                if (a.Kind == 'p' && a.Text == "(") { var v = Or(t, ref p); if (p >= t.Count || t[p].Text != ")") throw new FormatException(); p++; return v; }
                if (a.Kind == 'n' && a.Text == "true") return true;
                if (a.Kind == 'n' && a.Text == "false") return false;
                if (a.Kind == 'n' && (a.Text == "GameVersionAtLeast" || a.Text == "ResourceStarted") && p < t.Count && t[p].Text == "(")
                {
                    p++;
                    var args = new List<Tok>();
                    while (p < t.Count && t[p].Text != ")") { if (t[p].Text != ",") args.Add(t[p]); p++; }
                    if (p >= t.Count) throw new FormatException();
                    p++;
                    if (a.Text == "ResourceStarted") return args.Count == 1 && args[0].Kind == 's' && _loaded != null ? _loaded(args[0].Text) : (bool?)null;
                    if (_game == null || args.Count == 0 || args.Any(x => x.Kind != 'd')) return null;
                    var want = args.Select(x => (int)double.Parse(x.Text, CultureInfo.InvariantCulture)).Concat(new[] { 0, 0, 0, 0 }).Take(4).ToArray();
                    for (int i = 0; i < 4; i++) if (_game[i] != want[i]) return _game[i] > want[i];
                    return true;
                }
                // Anything else (GameVersion() comparisons, variables, other calls): only the script knows.
                var depth = 0;
                while (p < t.Count)
                {
                    var x = t[p];
                    if (x.Text == "(" && x.Kind == 'p') depth++;
                    else if (x.Text == ")" && x.Kind == 'p') { if (depth == 0) break; depth--; }
                    else if (depth == 0 && x.Kind == 'n' && (x.Text == "and" || x.Text == "or")) break;
                    p++;
                }
                return null;
            }

            /// <summary>Call arguments up to the closing parenthesis: strings, numbers, booleans, tables; Unknown for anything else.</summary>
            private List<object> Args()
            {
                var list = new List<object>();
                if (Is(Peek(), ")")) { _i++; return list; }
                while (_i < _t.Count)
                {
                    list.Add(Value());
                    if (Is(Peek(), ",")) { _i++; continue; }
                    if (Is(Peek(), ")")) { _i++; break; }
                    // Something this reader does not follow: skip to the end of the call.
                    list.Add(Unknown.Value);
                    SkipBalanced(")");
                    break;
                }
                return list;
            }

            private object Value()
            {
                var v = Primary();
                while (Is(Peek(), ".."))
                {
                    _i++;
                    var r = Primary();
                    v = v is string a && r is string b ? a + b : Unknown.Value;
                }
                if (Peek() != null && !Is(Peek(), ",") && !Is(Peek(), ")") && !Is(Peek(), "}") && !Is(Peek(), ";"))
                {
                    // An operator or an index: only the script knows the value.
                    SkipToSeparator();
                    return Unknown.Value;
                }
                return v;
            }

            private object Primary()
            {
                var t = Peek();
                if (t == null) return Unknown.Value;
                if (t.Kind == 's') { _i++; return t.Text; }
                if (t.Kind == 'd') { _i++; return t.Text; }
                if (Is(t, "{")) { _i++; return Table(); }
                if (t.Kind == 'n' && (t.Text == "true" || t.Text == "false")) { _i++; return t.Text; }
                if (t.Kind == 'n' && t.Text == "nil") { _i++; return null; }
                if (Is(t, "-") && Peek(1)?.Kind == 'd') { _i += 2; return "-" + Peek(-1).Text; }
                SkipToSeparator();
                return Unknown.Value;
            }

            private LuaTable Table()
            {
                var tb = new LuaTable();
                while (_i < _t.Count && !Is(Peek(), "}"))
                {
                    if (Is(Peek(), "[") )
                    {
                        _i++;
                        var k = Value();
                        if (Is(Peek(), "]")) _i++;
                        if (Is(Peek(), "=")) _i++;
                        var v = Value();
                        if (k is string ks) tb.Hash[ks] = v;
                    }
                    else if (Peek().Kind == 'n' && Is(Peek(1), "="))
                    {
                        var k = Peek().Text;
                        _i += 2;
                        tb.Hash[k] = Value();
                    }
                    else tb.Array.Add(Value());
                    if (Is(Peek(), ",") || Is(Peek(), ";")) _i++;
                    else if (!Is(Peek(), "}")) { SkipBalanced("}"); return tb; }
                }
                if (Is(Peek(), "}")) _i++;
                return tb;
            }

            /// <summary>Skips to the next , ) } ; at this depth (not past it).</summary>
            private void SkipToSeparator()
            {
                var depth = 0;
                while (_i < _t.Count)
                {
                    var t = _t[_i];
                    if (t.Kind == 'p')
                    {
                        if (t.Text == "(" || t.Text == "{" || t.Text == "[") depth++;
                        else if (t.Text == ")" || t.Text == "}" || t.Text == "]") { if (depth == 0) return; depth--; }
                        else if ((t.Text == "," || t.Text == ";") && depth == 0) return;
                    }
                    _i++;
                }
            }

            /// <summary>Skips past the closing <paramref name="close"/> of the current level.</summary>
            private void SkipBalanced(string close)
            {
                SkipToSeparator();
                while (_i < _t.Count && !Is(Peek(), close)) { _i++; SkipToSeparator(); }
                if (_i < _t.Count) _i++;
            }

            private void Call(string fn, List<object> a, int line)
            {
                var run = Running;
                string S(int i) => i < a.Count ? a[i] as string : null;
                var unknown = a.Any(x => x is Unknown) || a.OfType<LuaTable>().Any(HasUnknown);
                var p = new PatchOp { Source = _c.Name, Path = _path, Shown = _shown, Line = line };
                switch (fn)
                {
                    case "PatchXml":
                    {
                        var given = S(0);
                        p.File = given == null ? null : _gameFile(given.Trim().Replace('\\', '/'));
                        p.Op = (S(1) ?? "").Trim().ToLowerInvariant();
                        p.Xpath = S(2)?.Trim();
                        if (p.Op == "conditional") { _c.Unsure++; return; }
                        if (given != null && p.File == null)
                        {
                            _c.Problems.Add(new ContentProblem { Kind = FindingKind.BadPatch, Source = _c.Name, Path = _path, Shown = _shown, Line = line, Message = $"PatchXml: '{given}' is not a config file of this game" });
                            return;
                        }
                        if (p.File == null || p.Xpath == null || !Ops.Contains(p.Op)) { _c.Unsure++; return; }
                        var v = a.Count > 3 ? a[3] : null;
                        switch (p.Op)
                        {
                            case "removeattribute": p.Name = v as string ?? Regex.Match(p.Xpath, @"/@([A-Za-z_][\w.\-]*)$").Groups[1].Value; break;
                            case "setattribute":
                                if (v is LuaTable sa) { p.Name = sa.Get("name") as string; p.Value = sa.Get("value") as string; }
                                if (p.Name == null || p.Value == null) unknown = true;
                                break;
                            case "remove": break;
                            default:
                                if (v is string s) p.Value = s;
                                else if (v is LuaTable list) foreach (var el in list.Array) { if (el is LuaTable et && ToElement(et) is XElement x) p.Elements.Add(x); else unknown = true; }
                                else unknown = true;
                                break;
                        }
                        break;
                    }
                    case "Item":
                    case "Block":
                    {
                        var name = S(0);
                        if (name == null) { _c.Unsure++; return; }
                        var tag = fn == "Item" ? "item" : "block";
                        p.File = fn == "Item" ? "items.xml" : "blocks.xml";
                        p.Op = "append"; p.Xpath = "/" + tag + "s";
                        var el = new XElement(tag, new XAttribute("name", name));
                        if (a.Count > 1 && a[1] is LuaTable def && def.Get("extends") is string ext) el.Add(new XElement("property", new XAttribute("name", "Extends"), new XAttribute("value", ext)));
                        p.Elements.Add(el);
                        break;
                    }
                    case "EditItem":
                    case "EditBlock":
                    case "ReplaceItem":
                    case "ReplaceBlock":
                    {
                        var name = S(0);
                        if (name == null) { _c.Unsure++; return; }
                        var item = fn.EndsWith("Item");
                        p.File = item ? "items.xml" : "blocks.xml";
                        p.Op = "edit"; p.Xpath = item ? $"/items/item[@name='{name}']" : $"/blocks/block[@name='{name}']";
                        break;
                    }
                    case "Recipe":
                    {
                        var name = S(0);
                        if (name == null) { _c.Unsure++; return; }
                        p.File = "recipes.xml"; p.Op = "append"; p.Xpath = "/recipes";
                        var r = new XElement("recipe", new XAttribute("name", name));
                        if (a.Count > 1 && a[1] is LuaTable def && def.Get("ingredients") is LuaTable ings)
                            foreach (var i in ings.Array)
                            {
                                var n = i is LuaTable it ? (it.Get("name") ?? it.Get("item") ?? (it.Array.Count > 0 ? it.Array[0] : null)) as string : null;
                                if (n != null) r.Add(new XElement("ingredient", new XAttribute("name", n)));
                            }
                        p.Elements.Add(r);
                        break;
                    }
                    case "RemoveRecipe":
                    {
                        var name = S(0);
                        if (name == null) { _c.Unsure++; return; }
                        p.File = "recipes.xml"; p.Op = "remove"; p.Xpath = $"/recipes/recipe[@name='{name}']";
                        break;
                    }
                    case "LootGroup":
                    {
                        var name = S(0);
                        if (name == null) { _c.Unsure++; return; }
                        p.File = "loot.xml"; p.Op = "append"; p.Xpath = "/lootcontainers";
                        p.Elements.Add(new XElement("lootgroup", new XAttribute("name", name)));
                        break;
                    }
                    case "AddLoot":
                    {
                        var name = S(0);
                        if (name == null) { _c.Unsure++; return; }
                        p.File = "loot.xml"; p.Op = "edit"; p.Xpath = $"/lootcontainers/lootgroup[@name='{name}']";
                        break;
                    }
                    default: return;
                }
                if (run == true && !unknown) Add(_c, p);
                else if (run != false) { _c.Unsure++; Defines(_c, p, maybe: true); }
            }

            private static bool HasUnknown(LuaTable t) => t.Array.Any(x => x is Unknown || (x is LuaTable s && HasUnknown(s))) || t.Hash.Values.Any(x => x is Unknown || (x is LuaTable s && HasUnknown(s)));

            /// <summary>{ 'tag', attr = 'value', { child }, 'text' } → the element.</summary>
            private static XElement ToElement(LuaTable t)
            {
                if (t.Array.Count == 0 || !(t.Array[0] is string tag) || !Regex.IsMatch(tag, @"^[A-Za-z_][\w.\-]*$")) return null;
                var e = new XElement(tag);
                foreach (var kv in t.Hash.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    if (!(kv.Value is string v) || !Regex.IsMatch(kv.Key, @"^[A-Za-z_][\w.\-]*$")) continue;
                    e.SetAttributeValue(kv.Key, v);
                }
                foreach (var k in t.Array.Skip(1))
                {
                    if (k is LuaTable ct) { var ce = ToElement(ct); if (ce == null) return null; e.Add(ce); }
                    else if (k is string s) e.Add(new XText(s));
                    else return null;
                }
                return e;
            }

            private static List<Tok> Tokenize(string s)
            {
                var list = new List<Tok>();
                int i = 0, line = 1;
                while (i < s.Length)
                {
                    var ch = s[i];
                    if (ch == '\n') { line++; i++; continue; }
                    if (char.IsWhiteSpace(ch)) { i++; continue; }
                    if (ch == '-' && i + 1 < s.Length && s[i + 1] == '-')
                    {
                        i += 2;
                        var lvl = LongBracket(s, i);
                        if (lvl >= 0) { i = SkipLong(s, i, lvl, ref line, null); continue; }
                        while (i < s.Length && s[i] != '\n') i++;
                        continue;
                    }
                    if (ch == '[' && LongBracket(s, i) >= 0)
                    {
                        var start = line;
                        var sb = new StringBuilder();
                        i = SkipLong(s, i, LongBracket(s, i), ref line, sb);
                        list.Add(new Tok { Kind = 's', Text = sb.ToString(), Line = start });
                        continue;
                    }
                    if (ch == '\'' || ch == '"')
                    {
                        var sb = new StringBuilder();
                        var start = line;
                        i++;
                        while (i < s.Length && s[i] != ch && s[i] != '\n')
                        {
                            if (s[i] == '\\' && i + 1 < s.Length)
                            {
                                var e = s[i + 1];
                                i += 2;
                                switch (e)
                                {
                                    case 'n': sb.Append('\n'); break;
                                    case 'r': sb.Append('\r'); break;
                                    case 't': sb.Append('\t'); break;
                                    case '\n': sb.Append('\n'); line++; break;
                                    default:
                                        if (char.IsDigit(e))
                                        {
                                            var num = e.ToString();
                                            while (num.Length < 3 && i < s.Length && char.IsDigit(s[i])) num += s[i++];
                                            sb.Append((char)int.Parse(num, CultureInfo.InvariantCulture));
                                        }
                                        else sb.Append(e);
                                        break;
                                }
                                continue;
                            }
                            sb.Append(s[i++]);
                        }
                        i++;
                        list.Add(new Tok { Kind = 's', Text = sb.ToString(), Line = start });
                        continue;
                    }
                    if (char.IsLetter(ch) || ch == '_')
                    {
                        var st = i;
                        while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                        list.Add(new Tok { Kind = 'n', Text = s.Substring(st, i - st), Line = line });
                        continue;
                    }
                    if (char.IsDigit(ch) || (ch == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
                    {
                        var st = i;
                        while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '.')) i++;
                        list.Add(new Tok { Kind = 'd', Text = s.Substring(st, i - st), Line = line });
                        continue;
                    }
                    if (ch == '.' && i + 1 < s.Length && s[i + 1] == '.')
                    {
                        var n = i + 2 < s.Length && s[i + 2] == '.' ? 3 : 2;
                        list.Add(new Tok { Kind = 'p', Text = s.Substring(i, n), Line = line });
                        i += n;
                        continue;
                    }
                    if (i + 1 < s.Length && (s.Substring(i, 2) == "==" || s.Substring(i, 2) == "~=" || s.Substring(i, 2) == "<=" || s.Substring(i, 2) == ">=" || s.Substring(i, 2) == "::"))
                    {
                        list.Add(new Tok { Kind = 'p', Text = s.Substring(i, 2), Line = line });
                        i += 2;
                        continue;
                    }
                    list.Add(new Tok { Kind = 'p', Text = ch.ToString(), Line = line });
                    i++;
                }
                return list;
            }

            /// <summary>The level of a long bracket ([[ = 0, [==[ = 2) starting at i, or -1.</summary>
            private static int LongBracket(string s, int i)
            {
                if (i >= s.Length || s[i] != '[') return -1;
                var j = i + 1;
                while (j < s.Length && s[j] == '=') j++;
                return j < s.Length && s[j] == '[' ? j - i - 1 : -1;
            }

            private static int SkipLong(string s, int i, int level, ref int line, StringBuilder text)
            {
                var close = "]" + new string('=', level) + "]";
                i += level + 2;
                if (i < s.Length && s[i] == '\n') { line++; i++; }
                var end = s.IndexOf(close, i, StringComparison.Ordinal);
                if (end < 0) end = s.Length;
                var body = s.Substring(i, end - i);
                text?.Append(body);
                line += body.Count(c => c == '\n');
                return Math.Min(s.Length, end + close.Length);
            }
        }
    }
}
