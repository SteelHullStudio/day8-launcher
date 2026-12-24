using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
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
        public static WorldGenData Data => _data ??= Parse(ReadEmbedded());

        private static string ReadEmbedded()
        {
            using var s = typeof(WorldGen).Assembly.GetManifestResourceStream("worldgen.json");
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
        public static readonly string[] WorldFiles = { "map_info.xml", "dtm.raw", "biomes.png", "prefabs.xml", "spawnpoints.xml" };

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
                    w.Seed = P("Generation.Seed") ?? P("Seed");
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
            return true;
        }

        /// <summary>The own world's options for making a world only: the game's generator with the chosen seed and size, and as
        /// resources only the packs that are switched on (nothing else of the player's resources).</summary>
        public static LocalServerOptions MakeOptions(string seed, int size, IEnumerable<string> packs) => new LocalServerOptions
        {
            World = "RWG",
            GameName = "worldgen-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"),
            WorldGenSeed = seed,
            WorldGenSize = size.ToString(),
            Ensure = (packs ?? Enumerable.Empty<string>()).ToList(),
        };
    }
}
