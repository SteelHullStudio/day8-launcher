using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Day8.Launcher
{
    /// <summary>A start for a world: the game's own generator, or a preset of a resource (d8-world).</summary>
    public sealed class WorldPreset
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("what")] public string What { get; set; }
        /// <summary>Packs that must be found and switched on for this preset.</summary>
        [JsonPropertyName("needs")] public List<string> Needs { get; set; } = new List<string>();
        /// <summary>The preset's name inside d8-world (presets/*.lua); empty for the game's own generator.</summary>
        [JsonPropertyName("luaPreset")] public string LuaPreset { get; set; }
    }

    /// <summary>
    /// A setting of the generator, described by data so that a new option of d8-world needs no new page: a group (Land,
    /// Towns, Railway...), a kind (choice, number, switch), its default and the pack it needs. Its value goes to Lua under
    /// <see cref="Lua"/> (a dotted path in the options of d8-world), never to a generator of the launcher's own.
    /// </summary>
    public sealed class WorldOption
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("group")] public string Group { get; set; }
        [JsonPropertyName("label")] public string Label { get; set; }
        [JsonPropertyName("help")] public string Help { get; set; }
        [JsonPropertyName("kind")] public string Kind { get; set; } = "choice";
        [JsonPropertyName("default")] public string Default { get; set; }
        [JsonPropertyName("choices")] public List<string> Choices { get; set; } = new List<string>();
        [JsonPropertyName("min")] public double? Min { get; set; }
        [JsonPropertyName("max")] public double? Max { get; set; }
        [JsonPropertyName("advanced")] public bool Advanced { get; set; }
        [JsonPropertyName("needs")] public string Needs { get; set; }
        [JsonPropertyName("lua")] public string Lua { get; set; }
    }

    /// <summary>
    /// A pack or add-on for the generator: what it adds and where it comes from. Whether the player has it is read from the
    /// resources folder (its resource.lua: name, version, dependencies); the launcher never downloads one by itself.
    /// </summary>
    public sealed class GenPack
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        /// <summary>Shown name; a pack with <see cref="HiddenUntilFound"/> takes the name from its own resource.lua.</summary>
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("what")] public string What { get; set; }
        /// <summary>Its page on Nexus Mods; none means it is not public yet.</summary>
        [JsonPropertyName("nexus")] public int? Nexus { get; set; }
        [JsonPropertyName("minVersion")] public string MinVersion { get; set; }
        /// <summary>"prefabs": any resource with prefabs in it is this pack, whatever its name.</summary>
        [JsonPropertyName("kind")] public string Kind { get; set; }
        /// <summary>No card at all until its folder is there.</summary>
        [JsonPropertyName("hiddenUntilFound")] public bool HiddenUntilFound { get; set; }
    }

    public sealed class WorldGenData
    {
        [JsonPropertyName("presets")] public List<WorldPreset> Presets { get; set; } = new List<WorldPreset>();
        [JsonPropertyName("sizes")] public List<int> Sizes { get; set; } = new List<int>();
        [JsonPropertyName("options")] public List<WorldOption> Options { get; set; } = new List<WorldOption>();
        [JsonPropertyName("packs")] public List<GenPack> Packs { get; set; } = new List<GenPack>();
    }

    public enum PackState { NotFound, Found, TooOld, NeedsOther }

    /// <summary>What the resources folder says about a pack.</summary>
    public sealed class PackCheck
    {
        public GenPack Pack;
        public PackState State;
        /// <summary>The resource's folder name (what goes in day8.cfg as ensure), its shown name and version.</summary>
        public string Resource, Name, Version, Dir;
        /// <summary>Resources it depends on that are not in the folder.</summary>
        public List<string> Missing = new List<string>();
        public string Line => State switch
        {
            PackState.NotFound => "Not found",
            PackState.Found => "Found" + (Version != null ? ", version " + Version : ""),
            PackState.TooOld => $"Too old: version {Version}, needs {Pack.MinVersion} or newer",
            _ => "Needs " + string.Join(", ", Missing) + " first",
        };
    }

    /// <summary>A world in the own world's GeneratedWorlds folder.</summary>
    public sealed class MadeWorld
    {
        public string Name, Dir, Seed;
        public int Size;
        public DateTime Made;
        /// <summary>The best picture of it there is: Day8's own map picture, else the game's biome map.</summary>
        public string Picture;
    }

    /// <summary>
    /// The world generator tab's logic. The world itself is made by the game (the own world's server, with only the packs
    /// the player switched on); this class holds the settings, the settings code, the packs' state and the made worlds.
    /// </summary>
    public static class WorldGen
    {
        private static WorldGenData _data;

        /// <summary>The presets, sizes, options and packs (worldgen.json in the launcher).</summary>
        public static WorldGenData Data => _data ??= Load();

        private static WorldGenData Load()
        {
            var d = Parse(ReadEmbedded("worldgen.json"));
            d.Options.AddRange(D8WorldOptions(ReadEmbedded("d8-world-options.json")));
            return d;
        }

        /// <summary>
        /// The options of d8-world (its own list, d8-world-options.json, as the World generator session writes it) as settings of
        /// the page, shown when d8-world is on. Lists (mountains, towns.allow.*) are not offered on the page yet.
        /// </summary>
        public static List<WorldOption> D8WorldOptions(string json)
        {
            var list = new List<WorldOption>();
            using var doc = JsonDocument.Parse(json);
            foreach (var o in doc.RootElement.EnumerateArray())
            {
                var path = o.GetProperty("path").GetString();
                var kind = o.GetProperty("kind").GetString();
                if (kind != "number" && kind != "choice" && kind != "yes") continue;
                string def = null;
                if (o.TryGetProperty("default", out var dv) && dv.ValueKind == JsonValueKind.Object && dv.TryGetProperty("green-island", out var gi) && gi.ValueKind != JsonValueKind.Null)
                    def = gi.ValueKind == JsonValueKind.String ? gi.GetString() : gi.GetRawText();
                var parts = path.Split('.');
                var w = new WorldOption
                {
                    Id = path, Lua = path, Needs = "d8-world", Kind = kind == "yes" ? "switch" : kind, Default = def,
                    Group = char.ToUpperInvariant(parts[0][0]) + parts[0].Substring(1),
                    Label = string.Join(" ", parts.Skip(1)).Replace('_', ' ') is string l && l.Length > 0 ? char.ToUpperInvariant(l[0]) + l.Substring(1) : parts[0],
                    Help = o.TryGetProperty("text", out var t) ? t.GetString() : null,
                    Advanced = true,
                };
                if (o.TryGetProperty("low", out var lo) && lo.ValueKind == JsonValueKind.Number) w.Min = lo.GetDouble();
                if (o.TryGetProperty("high", out var hi) && hi.ValueKind == JsonValueKind.Number) w.Max = hi.GetDouble();
                if (o.TryGetProperty("choices", out var ch) && ch.ValueKind == JsonValueKind.Array) w.Choices = ch.EnumerateArray().Select(c => c.ToString()).ToList();
                list.Add(w);
            }
            return list;
        }

        /// <summary>
        /// The one day8.cfg line d8-world reads: d8-world.Settings "&lt;base64 of {preset, change}&gt;". Only what the player
        /// changed goes in, nested by its path, typed by its kind; always between double quotes (base64 can hold //).
        /// </summary>
        public static string D8WorldLine(string preset, IDictionary<string, string> changed, IEnumerable<WorldOption> options)
        {
            var change = new Dictionary<string, object>();
            foreach (var o in options.Where(o => o.Lua != null && changed.ContainsKey(o.Id)))
            {
                var raw = changed[o.Id];
                object v = o.Kind == "switch" ? raw == "true"
                         : o.Kind == "number" ? (object)double.Parse(raw, System.Globalization.CultureInfo.InvariantCulture)
                         : raw;
                if (v is double dbl && dbl == Math.Floor(dbl)) v = (long)dbl;
                var node = change;
                var parts = o.Lua.Split('.');
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    if (!(node.TryGetValue(parts[i], out var next) && next is Dictionary<string, object> nd)) { nd = new Dictionary<string, object>(); node[parts[i]] = nd; }
                    node = nd;
                }
                node[parts[^1]] = v;
            }
            var root = new Dictionary<string, object>();
            if (!string.IsNullOrEmpty(preset)) root["preset"] = preset;
            if (change.Count > 0) root["change"] = change;
            return "d8-world.Settings \"" + Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(root))) + "\"";
        }

        private static string ReadEmbedded(string name)
        {
            using var s = typeof(WorldGen).Assembly.GetManifestResourceStream(name);
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }

        public static WorldGenData Parse(string json) =>
            JsonSerializer.Deserialize<WorldGenData>(json, new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) ?? new WorldGenData();

        public static string GeneratedDir() => Path.Combine(LocalServer.UserDataDir(), "GeneratedWorlds");

        // ------------------------------------------------------------------ seed and settings code

        private const string Letters = "abcdefghjkmnpqrstuvwxyz";

        /// <summary>A new seed for the dice: two short words' worth of letters, easy to read out and type.</summary>
        public static string RandomSeed(Random rnd = null)
        {
            rnd ??= new Random();
            var sb = new StringBuilder();
            for (int i = 0; i < 9; i++) { if (i == 4) sb.Append('-'); sb.Append(Letters[rnd.Next(Letters.Length)]); }
            return sb.ToString();
        }

        public static bool ValidSeed(string s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 64 && s.Trim() == s && !s.Any(char.IsControl) && !s.Contains('"');

        public const string CodePrefix = "D8W1-";

        /// <summary>
        /// The settings as one line to share: the same line always means the same world. Keys are sorted, so the same
        /// settings always give the same code, whatever order they were set in.
        /// </summary>
        public static string Code(IDictionary<string, string> settings)
        {
            var json = JsonSerializer.Serialize(new SortedDictionary<string, string>(settings.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value), StringComparer.Ordinal));
            return CodePrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>The settings in a code, or null when it is no settings code.</summary>
        public static Dictionary<string, string> FromCode(string code)
        {
            code = code?.Trim();
            if (code == null || !code.StartsWith(CodePrefix, StringComparison.Ordinal)) return null;
            try
            {
                var b = code.Substring(CodePrefix.Length).Replace('-', '+').Replace('_', '/');
                b = b.PadRight(b.Length + (4 - b.Length % 4) % 4, '=');
                return JsonSerializer.Deserialize<Dictionary<string, string>>(Encoding.UTF8.GetString(Convert.FromBase64String(b)));
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ packs

        /// <summary>name, version and dependencies from a resource.lua (the lines the resource says about itself).</summary>
        public static (string name, string version, List<string> deps, bool prefabs) ReadResource(string dir)
        {
            var lua = Path.Combine(dir, "resource.lua");
            if (!File.Exists(lua)) return (null, null, new List<string>(), false);
            var text = File.ReadAllText(lua);
            string One(string key)
            {
                var m = Regex.Match(text, @"^\s*" + key + @"\s*\(?\s*['""]([^'""]*)['""]", RegexOptions.Multiline);
                return m.Success ? m.Groups[1].Value : null;
            }
            var deps = new List<string>();
            foreach (Match m in Regex.Matches(text, @"^\s*dependenc(?:y|ies)\s*\(?\s*(\{[^}]*\}|['""][^'""]*['""])", RegexOptions.Multiline))
                foreach (Match q in Regex.Matches(m.Groups[1].Value, @"['""]([^'""]+)['""]")) deps.Add(q.Groups[1].Value);
            var prefabs = Directory.Exists(Path.Combine(dir, "Prefabs")) || Directory.Exists(Path.Combine(dir, "prefabs"))
                          || Regex.IsMatch(text, @"^\s*(world_)?prefabs\b", RegexOptions.Multiline);
            return (One("name"), One("version"), deps.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), prefabs);
        }

        /// <summary>Compares dotted versions: 0.10.0 is newer than 0.9.2.</summary>
        public static int CompareVersions(string a, string b)
        {
            int[] P(string v) => (v ?? "0").Split('.', '-', '+').Select(x => int.TryParse(x, out var n) ? n : 0).ToArray();
            var x = P(a); var y = P(b);
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                var c = (i < x.Length ? x[i] : 0).CompareTo(i < y.Length ? y[i] : 0);
                if (c != 0) return c;
            }
            return 0;
        }

        /// <summary>Every pack against the resources folder: found or not, version, what it needs first.</summary>
        public static List<PackCheck> CheckPacks(string resourcesDir, WorldGenData data = null)
        {
            data ??= Data;
            var found = new List<(string folder, string dir, string name, string version, List<string> deps, bool prefabs)>();
            if (Directory.Exists(resourcesDir))
                foreach (var d in Directory.GetDirectories(resourcesDir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    var (name, version, deps, prefabs) = ReadResource(d);
                    if (File.Exists(Path.Combine(d, "resource.lua"))) found.Add((Path.GetFileName(d), d, name ?? Path.GetFileName(d), version, deps, prefabs));
                }
            var names = new HashSet<string>(found.Select(f => f.folder).Concat(found.Select(f => f.name)), StringComparer.OrdinalIgnoreCase);
            var list = new List<PackCheck>();
            foreach (var p in data.Packs)
            {
                var hit = p.Kind == "prefabs"
                    ? found.FirstOrDefault(f => f.prefabs && !data.Packs.Any(o => o.Kind != "prefabs" && (o.Id.Equals(f.folder, StringComparison.OrdinalIgnoreCase) || o.Id.Equals(f.name, StringComparison.OrdinalIgnoreCase))))
                    : found.FirstOrDefault(f => f.folder.Equals(p.Id, StringComparison.OrdinalIgnoreCase) || f.name.Equals(p.Id, StringComparison.OrdinalIgnoreCase));
                var c = new PackCheck { Pack = p, Name = p.Name };
                if (hit.dir == null) { c.State = PackState.NotFound; if (!p.HiddenUntilFound) list.Add(c); continue; }
                c.Resource = hit.folder; c.Dir = hit.dir; c.Version = hit.version;
                if (p.HiddenUntilFound || string.IsNullOrEmpty(c.Name)) c.Name = hit.name;
                c.Missing = hit.deps.Where(x => !names.Contains(x)).ToList();
                c.State = c.Missing.Count > 0 ? PackState.NeedsOther
                        : p.MinVersion != null && (hit.version == null || CompareVersions(hit.version, p.MinVersion) < 0) ? PackState.TooOld
                        : PackState.Found;
                list.Add(c);
            }
            return list;
        }

        // ------------------------------------------------------------------ made worlds

        /// <summary>The files the game writes for a world; with all of them there (and quiet for a moment) the world is made.</summary>
        public static readonly string[] WorldFiles = { "map_info.xml", "dtm.raw", "biomes.png", "radiation.png", "splat3.png", "splat4.png", "prefabs.xml", "spawnpoints.xml" };

        public static bool Complete(string dir) => WorldFiles.All(f => File.Exists(Path.Combine(dir, f)));

        /// <summary>The newest time anything in a world folder changed.</summary>
        public static DateTime LastWrite(string dir) =>
            Directory.Exists(dir) ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max() : DateTime.MinValue;

        public static List<MadeWorld> Made(string generatedDir = null)
        {
            generatedDir ??= GeneratedDir();
            var list = new List<MadeWorld>();
            if (!Directory.Exists(generatedDir)) return list;
            foreach (var d in Directory.GetDirectories(generatedDir))
            {
                if (!File.Exists(Path.Combine(d, "map_info.xml"))) continue;
                var w = new MadeWorld { Name = Path.GetFileName(d), Dir = d, Made = Directory.GetLastWriteTimeUtc(d), Picture = Picture(d) };
                try
                {
                    var x = XDocument.Load(Path.Combine(d, "map_info.xml"));
                    string P(string n) => x.Descendants("property").FirstOrDefault(e => (string)e.Attribute("name") == n)?.Attribute("value")?.Value;
                    var size = P("HeightMapSize")?.Split(',')[0];
                    int.TryParse(size, out w.Size);
                    // the seed as typed is in <property class="Generation"><property name="Seed">; the top Seed is the game's number for it
                    w.Seed = x.Descendants("property").FirstOrDefault(e => (string)e.Attribute("class") == "Generation")?.Elements("property")
                                 .FirstOrDefault(e => (string)e.Attribute("name") == "Seed")?.Attribute("value")?.Value ?? P("Generation.Seed") ?? P("Seed");
                }
                catch { }
                list.Add(w);
            }
            return list.OrderByDescending(w => w.Made).ToList();
        }

        /// <summary>Day8's picture of the finished world (day8_worldPictures) if there is one, else the game's biome map.</summary>
        public static string Picture(string worldDir)
        {
            var name = Path.GetFileName(worldDir);
            var stage = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(worldDir)) ?? "", "worldstage", name + " ready.png");
            if (File.Exists(stage)) return stage;
            var biomes = Path.Combine(worldDir, "biomes.png");
            return File.Exists(biomes) ? biomes : null;
        }

        /// <summary>A world folder that appeared since <paramref name="before"/> and is complete.</summary>
        public static string NewWorld(string generatedDir, ICollection<string> before) =>
            !Directory.Exists(generatedDir) ? null
            : Directory.GetDirectories(generatedDir).FirstOrDefault(d => !before.Contains(Path.GetFileName(d)) && Complete(d));

        public static HashSet<string> Names(string generatedDir) =>
            new HashSet<string>(Directory.Exists(generatedDir) ? Directory.GetDirectories(generatedDir).Select(Path.GetFileName) : Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        /// <summary>The world as a zip whose top folder is the world (for a server's GeneratedWorlds folder).</summary>
        public static void Zip(string worldDir, string zipPath)
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
            ZipFile.CreateFromDirectory(worldDir, zipPath, CompressionLevel.Optimal, includeBaseDirectory: true);
        }

        /// <summary>What a server owner puts in day8.cfg (or serverconfig.xml) to use the world.</summary>
        public static string ServerLines(string worldName) =>
            $"# day8.cfg\ngamepref_GameWorld \"{worldName}\"\n\n# or in serverconfig.xml\n<property name=\"GameWorld\" value=\"{worldName}\" />";

        /// <summary>Deletes a made world: only a folder right inside the GeneratedWorlds folder, never anything else.</summary>
        public static bool Delete(string worldDir, string generatedDir = null)
        {
            generatedDir ??= GeneratedDir();
            var full = Path.GetFullPath(worldDir).TrimEnd(Path.DirectorySeparatorChar);
            var parent = Path.GetFullPath(generatedDir).TrimEnd(Path.DirectorySeparatorChar);
            if (!string.Equals(Path.GetDirectoryName(full), parent, StringComparison.Ordinal) || !Directory.Exists(full) || !File.Exists(Path.Combine(full, "map_info.xml"))) return false;
            Directory.Delete(full, true);
            WorldMap.Forget(full);
            return true;
        }

        /// <summary>
        /// The made world with this seed and size, or null. The game gives a world its name from seed and size alone, so it
        /// would open that one again, also when other packs or settings are on now.
        /// </summary>
        public static MadeWorld AlreadyMade(IEnumerable<MadeWorld> made, string seed, string size) =>
            made.FirstOrDefault(w => w.Seed == seed && w.Size.ToString() == size);

        private static string AlreadyText(string name) =>
            (name == null ? "a world with the same name is there already" : $"{name} has the same seed and size") + "; the game would open that one again. Use another seed or size, or delete that world first.";

        /// <summary>One step of making a world, and how long it took.</summary>
        public sealed class MakeStep { public string Name; public TimeSpan Took; }

        /// <summary>What making a world gave: its name (null when it was not made), the steps and why it failed.</summary>
        public sealed class MakeResult { public string World, Error, Log; public bool Cancelled; public List<MakeStep> Steps = new List<MakeStep>(); public TimeSpan Total; }

        /// <summary>
        /// Makes a world with the game's own server: starts the own world's server with these options, waits until a new
        /// world folder is complete and nothing in it has been written for <see cref="Quiet"/>, then stops the server and
        /// removes the throw-away game it started in that world (Saves/&lt;world&gt;/&lt;game&gt;, that one folder only).
        /// On cancel or failure the server is ended as well. <paramref name="step"/> gets the name of each new step.
        /// </summary>
        public static async Task<MakeResult> MakeAsync(GameInstall real, GameInstall shadow, LocalServerOptions o, string coreVersion, Action<string> step = null, CancellationToken ct = default, TimeSpan? limit = null)
        {
            var r = new MakeResult();
            var dir = GeneratedDir();
            if (AlreadyMade(Made(dir), o.WorldGenSeed, o.WorldGenSize) is MadeWorld there)
                return new MakeResult { Error = AlreadyText(there.Name) };
            var before = Names(dir);
            var all = System.Diagnostics.Stopwatch.StartNew();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string now = null;
            void Next(string name)
            {
                if (now != null) r.Steps.Add(new MakeStep { Name = now, Took = sw.Elapsed });
                sw.Restart(); now = name;
                if (name != null) step?.Invoke(name);
            }
            LocalServerState state = null;
            try
            {
                Next("Starting the game's server");
                state = await Task.Run(() => LocalServer.Start(real, shadow, o, coreVersion)).ConfigureAwait(false);
                r.Log = state.Log;
                var until = DateTime.UtcNow + (limit ?? TimeSpan.FromMinutes(30));
                var generating = false;
                string done = null;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    if (DateTime.UtcNow > until) throw new TimeoutException("the world was not made within " + (limit ?? TimeSpan.FromMinutes(30)).TotalMinutes + " minutes");
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    var tail = LocalServer.Tail(state.Log, 400);
                    if (LocalServer.Fatal(tail) is string fatal) throw new Exception(fatal);
                    if (!generating && (LocalServer.Stage(tail) ?? "").StartsWith("generating")) { generating = true; Next("Making the world"); }
                    done ??= NewWorld(dir, before);
                    if (done != null && now != "Writing the files") Next("Writing the files");
                    if (done != null && DateTime.UtcNow - LastWrite(done) > Quiet) break;
                    // The game names a world after its seed and size. Up without a new folder: it opened one that was there already.
                    if (done == null && tail.Any(l => l.Contains("StartGame done"))) throw new Exception(AlreadyText(null));
                    if (LocalServer.Running() == null && done == null) throw new Exception("the server stopped before the world was made");
                }
                r.World = Path.GetFileName(done);
                Next("Stopping the server");
                // The world is made: whatever goes wrong while stopping, it is kept.
                try { await StopAndClean(state, r.World, o.GameName).ConfigureAwait(false); }
                catch (Exception e) { r.Error = "the world is made, but the server did not stop cleanly: " + e.Message; if (LocalServer.Running() is LocalServerState s) LocalServer.Kill(s); }
                Next(null);
            }
            catch (Exception e)
            {
                r.Cancelled = e is OperationCanceledException;
                r.Error = r.Cancelled ? null : e.Message;
                Next(null);
                if (state != null)
                {
                    if (LocalServer.Running() is LocalServerState s) LocalServer.Kill(s);
                    // A world that was half made when it was cancelled is not a world: its folder goes too (only a new one).
                    foreach (var d in Names(dir).Where(n => !before.Contains(n))) try { Directory.Delete(Path.Combine(dir, d), true); } catch { }
                    foreach (var d in Directory.Exists(Path.Combine(LocalServer.UserDataDir(), "Saves")) ? Directory.GetDirectories(Path.Combine(LocalServer.UserDataDir(), "Saves")) : new string[0])
                        try { var save = Path.Combine(d, o.GameName); if (Directory.Exists(save)) Directory.Delete(save, true); } catch { }
                }
                r.World = null;
            }
            r.Total = all.Elapsed;
            return r;
        }

        private static string MadeInfoPath() => Path.Combine(LocalServer.UserDataDir(), "worldgen-made.json");

        /// <summary>How a world was made (time, seed, preset), kept beside the worlds, not in them: a world's own folder stays as the game wrote it.</summary>
        public static void SaveMadeInfo(string world, TimeSpan took, string seed, string preset)
        {
            var all = ReadMadeInfo();
            all[world] = new Dictionary<string, string> { ["seconds"] = ((int)took.TotalSeconds).ToString(), ["seed"] = seed, ["preset"] = preset };
            try { Directory.CreateDirectory(LocalServer.UserDataDir()); File.WriteAllText(MadeInfoPath(), JsonSerializer.Serialize(all)); } catch { }
        }

        public static Dictionary<string, Dictionary<string, string>> ReadMadeInfo()
        {
            try { return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(MadeInfoPath())) ?? new Dictionary<string, Dictionary<string, string>>(); }
            catch { return new Dictionary<string, Dictionary<string, string>>(); }
        }

        /// <summary>How long a world folder must be quiet before it counts as made.</summary>
        public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(3);

        private static async Task StopAndClean(LocalServerState state, string world, string game)
        {
            await LocalServer.StopAsync(state, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            if (LocalServer.Running() is LocalServerState s) LocalServer.Kill(s);
            var save = Path.Combine(LocalServer.UserDataDir(), "Saves", world, game);
            if (Directory.Exists(save)) Directory.Delete(save, true);
            var parent = Path.GetDirectoryName(save);
            if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
        }

        /// <summary>The own world's options for making a world only: the game's generator with the chosen seed and size, and as
        /// resources only the packs that are switched on (nothing else of the player's resources).</summary>
        public static LocalServerOptions MakeOptions(string seed, int size, IEnumerable<string> packs, IEnumerable<string> resourceLines = null) => new LocalServerOptions
        {
            ResourceLines = (resourceLines ?? Enumerable.Empty<string>()).ToList(),
            World = "RWG",
            GameName = "worldgen-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"),
            WorldGenSeed = seed,
            WorldGenSize = size.ToString(),
            Ensure = (packs ?? Enumerable.Empty<string>()).ToList(),
        };
    }
}
