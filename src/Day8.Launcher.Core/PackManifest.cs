using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MoonSharp.Interpreter;

namespace Day8.Launcher
{
    /// <summary>A setting a pack offers on the World generator page (world_generator { options = { ... } }).</summary>
    public sealed class PackOption
    {
        /// <summary>The Config field it sets, e.g. World.MainLine.Every (always in the pack's own Config).</summary>
        public string Set, Label, Help;
        /// <summary>number, choice, switch or text.</summary>
        public string Kind;
        public string Default;
        public double? Min, Max;
        public List<string> Choices = new List<string>();
    }

    /// <summary>A start a pack adds beside the launcher's own presets.</summary>
    public sealed class PackPreset
    {
        public string Id, Name, About;
        /// <summary>The world sizes it is made for (size = 12288, or sizes = { 4096, 6144 }); empty: any size.</summary>
        public List<int> Sizes = new List<int>();
        public Dictionary<string, string> Set = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>What a resource says about itself in resource.lua, read without running anything but that file.</summary>
    public sealed class ResourceInfo
    {
        /// <summary>The folder name: what the core calls the resource, and the start of its day8.cfg lines.</summary>
        public string Folder, Dir;
        public string Name, Version, Description;
        public List<string> Dependencies = new List<string>();
        public bool WorldScripts, Prefabs, HasConfig;
        /// <summary>world_generator { ... }; null when the resource has none.</summary>
        public string Title, About, Switch, Kind;
        public bool Declared;
        public List<PackOption> Options = new List<PackOption>();
        public List<PackPreset> Presets = new List<PackPreset>();
        /// <summary>Why the file could not be read (plain words), or null.</summary>
        public string Error;
        /// <summary>Things in world_generator that were left out, in plain words.</summary>
        public List<string> Notes = new List<string>();

        /// <summary>It helps make the world: world scripts, prefabs or its own world_generator block.</summary>
        public bool TakesPart => WorldScripts || Prefabs || Declared;
    }

    /// <summary>
    /// Reads resource.lua as Lua, the way the core reads it, but for a stranger's file: no Lua libraries at all, at most
    /// 64 KB, a limit on instructions and on memory, texts cut to a plain length, and settings only as paths of the
    /// resource's own Config. One broken file gives its own message and never breaks the page.
    /// </summary>
    public static class PackManifest
    {
        public const int MaxBytes = 64 * 1024;
        public const int MaxInstructions = 200_000;
        public const long MaxMemory = 48L * 1024 * 1024;
        public const int MaxOptions = 24, MaxPresets = 8;

        private static readonly Regex PathRx = new Regex(@"^[A-Za-z_][A-Za-z0-9_]{0,40}(\.[A-Za-z_][A-Za-z0-9_]{0,40}){0,5}$", RegexOptions.Compiled);
        private static readonly Regex IdRx = new Regex(@"^[a-z0-9][a-z0-9_-]{0,40}$", RegexOptions.Compiled);
        /// <summary>A folder name that can start a day8.cfg line without quotes.</summary>
        public static readonly Regex FolderRx = new Regex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}$", RegexOptions.Compiled);

        public static bool ValidPath(string p) => p != null && PathRx.IsMatch(p);

        /// <summary>Plain text: no control characters, spaces folded, at most <paramref name="max"/> characters.</summary>
        public static string Plain(string s, int max)
        {
            if (s == null) return null;
            var b = new StringBuilder();
            foreach (var c in s) b.Append(char.IsControl(c) ? ' ' : c);
            var t = Regex.Replace(b.ToString(), @"\s+", " ").Trim();
            if (t.Length > max) t = t.Substring(0, max - 1).TrimEnd() + "…";
            return t.Length == 0 ? null : t;
        }

        public static ResourceInfo Read(string dir)
        {
            var info = new ResourceInfo { Dir = dir, Folder = Path.GetFileName(dir) };
            info.Name = info.Folder;
            info.Prefabs = Directory.Exists(Path.Combine(dir, "Prefabs")) || Directory.Exists(Path.Combine(dir, "prefabs"));
            var path = Path.Combine(dir, "resource.lua");
            try
            {
                var len = new FileInfo(path).Length;
                if (len > MaxBytes) { info.Error = $"resource.lua is {len / 1024} KB; the launcher reads at most {MaxBytes / 1024} KB of it."; return info; }
                Run(File.ReadAllText(path), info);
            }
            catch (InterpreterException e) { info.Error = "resource.lua has a mistake: " + Plain(e.DecoratedMessage ?? e.Message, 200); }
            catch (Exception e) { info.Error = "resource.lua could not be read: " + Plain(e.Message, 200); }
            if (!FolderRx.IsMatch(info.Folder) && info.TakesPart && info.Error == null)
                info.Error = "Its folder name has spaces or signs day8.cfg cannot take: rename the folder to letters, digits, - and _.";
            return info;
        }

        private static void Run(string source, ResourceInfo info)
        {
            var script = new Script(CoreModules.None);
            var g = script.Globals;
            string Str(DynValue v) => v.Type == DataType.String ? v.String : v.Type == DataType.Number ? v.Number.ToString(CultureInfo.InvariantCulture) : null;
            DynValue One(Action<string> set) => DynValue.NewCallback((ctx, a) => { if (a.Count > 0 && Str(a[0]) is string s) set(s); return DynValue.Nil; });
            DynValue Many(Action<string> each) => DynValue.NewCallback((ctx, a) =>
            {
                if (a.Count == 0) return DynValue.Nil;
                if (Str(a[0]) is string s) each(s);
                else if (a[0].Type == DataType.Table) foreach (var v in a[0].Table.Values) if (Str(v) is string t) each(t);
                return DynValue.Nil;
            });
            g["name"] = One(s => info.Name = Plain(s, 60) ?? info.Folder);
            g["version"] = One(s => info.Version = Plain(s, 30));
            g["description"] = One(s => info.Description = Plain(s, 300));
            g["config"] = One(s => info.HasConfig = true);
            foreach (var k in new[] { "dependencies", "dependency" }) g[k] = Many(s => { var d = Plain(s, 64); if (d != null && !info.Dependencies.Contains(d, StringComparer.OrdinalIgnoreCase)) info.Dependencies.Add(d); });
            foreach (var k in new[] { "world_scripts", "world_script" }) g[k] = Many(s => info.WorldScripts = true);
            foreach (var k in new[] { "prefabs", "world_prefabs" }) g[k] = Many(s => info.Prefabs = true);
            g["world_generator"] = DynValue.NewCallback((ctx, a) =>
            {
                if (a.Count == 0 || a[0].Type != DataType.Table) { info.Notes.Add("world_generator needs a table: world_generator { title = '...', ... }"); return DynValue.Nil; }
                WorldGenerator(a[0].Table, info);
                return DynValue.Nil;
            });
            // Any other key (author, files, client_scripts, the resource's own) is taken and ignored, as the core does.
            var ignore = DynValue.NewCallback((ctx, a) => DynValue.Nil);
            var mt = new Table(script);
            mt["__index"] = DynValue.NewCallback((ctx, a) => ignore);
            g.MetaTable = mt;

            var fn = script.LoadString(source, null, "resource.lua");
            var co = script.CreateCoroutine(fn);
            co.Coroutine.AutoYieldCounter = 10;
            long start = GC.GetTotalMemory(false), steps = 0;
            var r = co.Coroutine.Resume();
            while (co.Coroutine.State == CoroutineState.ForceSuspended)
            {
                steps += 10;
                if (steps > MaxInstructions) throw new InvalidDataException("resource.lua runs too long (an endless loop?); the launcher stopped reading it.");
                if (GC.GetTotalMemory(false) - start > MaxMemory) throw new InvalidDataException("resource.lua uses too much memory; the launcher stopped reading it.");
                r = co.Coroutine.Resume();
            }
        }

        private static string S(Table t, string key, int max) => t.Get(key) is DynValue v && v.Type == DataType.String ? Plain(v.String, max) : null;

        private static void WorldGenerator(Table t, ResourceInfo info)
        {
            info.Declared = true;
            info.Title = S(t, "title", 60);
            info.About = S(t, "about", 300);
            var sw = S(t, "switch", 120);
            if (sw != null) { if (ValidPath(sw)) info.Switch = sw; else info.Notes.Add($"switch '{sw}' is not a Config field such as World.Enabled"); }
            var kind = S(t, "kind", 40)?.ToLowerInvariant();
            if (kind != null) { if (IdRx.IsMatch(kind)) info.Kind = kind; else info.Notes.Add($"kind '{kind}' takes letters, digits, - and _"); }

            if (t.Get("options") is DynValue ov && ov.Type == DataType.Table)
                foreach (var o in ov.Table.Values)
                {
                    if (o.Type != DataType.Table) continue;
                    if (info.Options.Count >= MaxOptions) { info.Notes.Add($"more than {MaxOptions} options; the rest is left out"); break; }
                    var opt = Option(o.Table, info.Notes);
                    if (opt != null && !info.Options.Any(x => x.Set == opt.Set)) info.Options.Add(opt);
                }
            if (t.Get("presets") is DynValue pv && pv.Type == DataType.Table)
                foreach (var p in pv.Table.Values)
                {
                    if (p.Type != DataType.Table) continue;
                    if (info.Presets.Count >= MaxPresets) { info.Notes.Add($"more than {MaxPresets} presets; the rest is left out"); break; }
                    var id = S(p.Table, "id", 41)?.ToLowerInvariant();
                    if (id == null || !IdRx.IsMatch(id)) { info.Notes.Add("a preset needs an id of letters, digits, - and _"); continue; }
                    var pr = new PackPreset { Id = id, Name = S(p.Table, "name", 40) ?? id, About = S(p.Table, "about", 200) };
                    Sizes(p.Table, pr, info.Notes);
                    if (p.Table.Get("set") is DynValue sv && sv.Type == DataType.Table)
                        foreach (var kv in sv.Table.Pairs)
                        {
                            var k = kv.Key.Type == DataType.String ? kv.Key.String : null;
                            var v = Value(kv.Value);
                            if (k == null || !ValidPath(k) || v == null) { info.Notes.Add($"preset {id}: '{k}' is not a Config field with a number, text or true/false"); continue; }
                            pr.Set[k] = v;
                        }
                    if (!info.Presets.Any(x => x.Id == id)) info.Presets.Add(pr);
                }
        }

        /// <summary>
        /// The world sizes of a start: size = 12288 for one, sizes = { 4096, 6144 } for more. The map packs of d8-world up to
        /// 0.15.0 only say it in the name, "Great lake (size 12288)" or "(size 4096 to 10240)": that is taken over as well,
        /// and the name is shown without it.
        /// </summary>
        private static void Sizes(Table t, PackPreset pr, List<string> notes)
        {
            void Add(DynValue v)
            {
                if (v.Type == DataType.Number && v.Number >= 1024 && v.Number <= 16384 && v.Number % 1024 == 0) { if (!pr.Sizes.Contains((int)v.Number) && pr.Sizes.Count < 16) pr.Sizes.Add((int)v.Number); }
                else notes.Add($"preset {pr.Id}: a size is a number of metres such as 6144 or 12288");
            }
            if (t.Get("size") is DynValue one && one.Type != DataType.Nil) Add(one);
            if (t.Get("sizes") is DynValue more && more.Type == DataType.Table) foreach (var v in more.Table.Values.Take(16)) Add(v);
            var said = Regex.Match(pr.Name, @"\s*\(size (\d{4,5})(?: to (\d{4,5}))?\)$");
            if (!said.Success) return;
            if (pr.Name.Length > said.Length) pr.Name = pr.Name.Substring(0, said.Index);
            if (pr.Sizes.Count > 0) return;
            int from = int.Parse(said.Groups[1].Value), to = said.Groups[2].Success ? int.Parse(said.Groups[2].Value) : from;
            for (int z = from; z <= to && z <= 16384 && pr.Sizes.Count < 16; z += 2048) if (z >= 1024 && z % 1024 == 0) pr.Sizes.Add(z);
        }

        /// <summary>A value as day8.cfg takes it: a number, true/false or a short text without double quotes.</summary>
        public static string Value(DynValue v) => v.Type switch
        {
            DataType.Number => v.Number.ToString("R", CultureInfo.InvariantCulture),
            DataType.Boolean => v.Boolean ? "true" : "false",
            DataType.String when v.String.Length <= 100 && !v.String.Any(c => c == '"' || char.IsControl(c)) => v.String,
            _ => null,
        };

        private static PackOption Option(Table t, List<string> notes)
        {
            var set = S(t, "set", 250);
            if (!ValidPath(set)) { notes.Add($"option '{set}': set must be a Config field such as World.MainLine.Every"); return null; }
            var o = new PackOption { Set = set, Label = S(t, "label", 60) ?? set, Help = S(t, "help", 200) };
            double? Num(string k) => t.Get(k) is DynValue v && v.Type == DataType.Number ? v.Number : (double?)null;
            if (t.Get("number") is DynValue n && n.Type == DataType.Number)
            {
                o.Kind = "number"; o.Default = Value(n); o.Min = Num("min"); o.Max = Num("max");
                if (o.Min > o.Max) (o.Min, o.Max) = (o.Max, o.Min);
            }
            else if (t.Get("switch") is DynValue b && b.Type == DataType.Boolean) { o.Kind = "switch"; o.Default = Value(b); }
            else if (t.Get("choice") is DynValue c && c.Type == DataType.Table)
            {
                o.Kind = "choice";
                foreach (var x in c.Table.Values) if (Value(x) is string s && o.Choices.Count < 20 && !o.Choices.Contains(s)) o.Choices.Add(s);
                if (o.Choices.Count == 0) { notes.Add($"option {set}: choice has no values"); return null; }
                var d = t.Get("value"); o.Default = d.IsNil() ? o.Choices[0] : Value(d);
                if (!o.Choices.Contains(o.Default)) o.Default = o.Choices[0];
            }
            else if (t.Get("text") is DynValue x2 && x2.Type == DataType.String)
            {
                o.Kind = "text"; o.Default = Value(x2);
                if (o.Default == null) { notes.Add($"option {set}: text is too long or has double quotes"); return null; }
            }
            else { notes.Add($"option {set}: give it number = ..., switch = true/false, choice = {{ ... }} or text = '...'"); return null; }
            return o;
        }

        /// <summary>
        /// The day8.cfg lines for a pack that is on: its switch to true, then each setting that differs from the pack's own
        /// default, all as <c>folder.Field.Path value</c>. Only the pack's own Config can be named: the folder is always first.
        /// </summary>
        public static List<string> CfgLines(ResourceInfo r, IReadOnlyDictionary<string, string> values, PackPreset preset = null)
        {
            var lines = new List<string>();
            if (r == null || !FolderRx.IsMatch(r.Folder)) return lines;
            var set = new Dictionary<string, string>(StringComparer.Ordinal);
            if (r.Switch != null) set[r.Switch] = "true";
            if (preset != null) foreach (var kv in preset.Set) set[kv.Key] = kv.Value;
            foreach (var o in r.Options)
                if (values != null && values.TryGetValue(o.Set, out var v) && v != null && v != o.Default && Allowed(o, v)) set[o.Set] = v;
            foreach (var kv in set)
                lines.Add($"{r.Folder}.{kv.Key} " + (kv.Value == "true" || kv.Value == "false" || double.TryParse(kv.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? kv.Value : "\"" + kv.Value + "\""));
            return lines;
        }

        /// <summary>A value the option takes (within min/max, one of the choices, a plain text).</summary>
        public static bool Allowed(PackOption o, string v)
        {
            switch (o.Kind)
            {
                case "number":
                    return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && !double.IsNaN(d) && (o.Min == null || d >= o.Min) && (o.Max == null || d <= o.Max);
                case "switch": return v == "true" || v == "false";
                case "choice": return o.Choices.Contains(v);
                default: return v.Length <= 100 && !v.Any(c => c == '"' || char.IsControl(c));
            }
        }
    }
}
