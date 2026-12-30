using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Day8.Launcher
{
    /// <summary>A building on the map of a made world: its middle and its footprint in world metres (x east, z north).</summary>
    public sealed class MapPlace
    {
        public string Id;
        public double X, Z, Width, Depth;
        public bool Trader => Id.StartsWith("trader_", StringComparison.OrdinalIgnoreCase);
        public bool Holds(double x, double z) => Math.Abs(x - X) <= Width / 2 && Math.Abs(z - Z) <= Depth / 2;
    }

    /// <summary>A town with a name: only worlds whose maker wrote them down have those (d8-world).</summary>
    public sealed class MapTown { public string Name; public double X, Z; }

    /// <summary>What the player's own game says about a building: its own files are read, nothing is downloaded.</summary>
    public sealed class PlaceInfo
    {
        public string Id, Title, Picture;
        public int Tier, Width, Height, Depth, SleeperGroups;
        public List<string> Quests = new List<string>(), Townships = new List<string>();
    }

    /// <summary>The buildings of a made world and what the game knows of them, for the launcher's map.</summary>
    public static class WorldPlaces
    {
        private static readonly Regex Decoration = new Regex("name=\"([^\"]+)\"\\s+position=\"(-?\\d+),(-?[\\d.]+),(-?\\d+)\"(?:\\s+rotation=\"(\\d)\")?", RegexOptions.Compiled);
        private static readonly Regex Id = new Regex("^[A-Za-z0-9_-]{1,100}$", RegexOptions.Compiled);

        /// <summary>Every building in the world with its place. The position in prefabs.xml is the corner with the smallest x and z.</summary>
        public static List<MapPlace> Buildings(string worldDir, string gameDir)
        {
            var list = new List<MapPlace>();
            string text;
            try { text = File.ReadAllText(Path.Combine(worldDir, "prefabs.xml")); } catch { return list; }
            var sizes = new Dictionary<string, (int w, int h, int d)>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Decoration.Matches(text))
            {
                var id = m.Groups[1].Value;
                if (!WorldMap.IsBuilding(id)) continue;
                if (!sizes.TryGetValue(id, out var s)) sizes[id] = s = Size(Properties(id, gameDir));
                bool turned = m.Groups[5].Success && (m.Groups[5].Value[0] - '0') % 2 == 1;
                double w = turned ? s.d : s.w, d = turned ? s.w : s.d;
                list.Add(new MapPlace { Id = id, Width = w, Depth = d, X = int.Parse(m.Groups[2].Value) + w / 2, Z = int.Parse(m.Groups[4].Value) + d / 2 });
            }
            return list;
        }

        /// <summary>The building at a point of the map, or the nearest one within <paramref name="reach"/> metres; null without.</summary>
        public static MapPlace At(IEnumerable<MapPlace> places, double x, double z, double reach)
        {
            MapPlace best = null; double far = double.MaxValue;
            foreach (var p in places)
            {
                double d = p.Holds(x, z) ? -1 / (1 + p.Width * p.Depth) : Math.Sqrt((p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z)) - Math.Min(p.Width, p.Depth) / 2;
                if (d <= reach && d < far) { far = d; best = p; }
            }
            return best;
        }

        /// <summary>The towns with their names, as d8-world wrote them with the world (day8_d8world.json); empty for other worlds.</summary>
        public static List<MapTown> Towns(string worldDir)
        {
            var list = new List<MapTown>();
            try
            {
                var f = new FileInfo(Path.Combine(worldDir, "day8_d8world.json"));
                if (!f.Exists || f.Length > 4 * 1024 * 1024) return list;
                using var doc = JsonDocument.Parse(File.ReadAllText(f.FullName));
                if (!doc.RootElement.TryGetProperty("towns", out var towns) || towns.ValueKind != JsonValueKind.Array) return list;
                foreach (var t in towns.EnumerateArray())
                    if (t.ValueKind == JsonValueKind.Object && t.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                        && t.TryGetProperty("x", out var x) && x.ValueKind == JsonValueKind.Number && t.TryGetProperty("z", out var z) && z.ValueKind == JsonValueKind.Number
                        && PackManifest.Plain(n.GetString(), 40) is string name)
                        list.Add(new MapTown { Name = name, X = x.GetDouble(), Z = z.GetDouble() });
            }
            catch { list.Clear(); }
            return list;
        }

        private static string File_(string id, string gameDir, string ext) => gameDir == null || !Id.IsMatch(id) ? null : Path.Combine(gameDir, "Data", "Prefabs", "POIs", id + ext);

        private static Dictionary<string, string> Properties(string id, string gameDir)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var f = File_(id, gameDir, ".xml");
                if (f == null || !File.Exists(f)) return d;
                foreach (var p in System.Xml.Linq.XDocument.Load(f).Root.Elements("property"))
                    if ((string)p.Attribute("name") is string n && (string)p.Attribute("value") is string v) d[n] = v;
            }
            catch { }
            return d;
        }

        private static (int w, int h, int d) Size(Dictionary<string, string> p)
        {
            var n = p.TryGetValue("PrefabSize", out var s) ? s.Split(',').Select(x => int.TryParse(x.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0).ToArray() : new int[0];
            return n.Length == 3 && n.All(v => v > 0) ? (n[0], n[1], n[2]) : (24, 0, 24);          // not one of the game's own: an ordinary house's size
        }

        /// <summary>What the game says about a building.</summary>
        public static PlaceInfo Info(string id, string gameDir)
        {
            var p = Properties(id, gameDir);
            var (w, h, d) = Size(p);
            List<string> Words(string key) => p.TryGetValue(key, out var v) ? v.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList() : new List<string>();
            var pic = File_(id, gameDir, ".jpg");
            return new PlaceInfo
            {
                Id = id, Title = Titles(gameDir).TryGetValue(id, out var t) ? t : Pretty(id), Picture = pic != null && File.Exists(pic) ? pic : null,
                Tier = p.TryGetValue("DifficultyTier", out var tier) && int.TryParse(tier, out var n) ? n : 0,
                Width = p.Count > 0 ? w : 0, Height = h, Depth = p.Count > 0 ? d : 0,
                SleeperGroups = p.TryGetValue("SleeperVolumeSize", out var sl) && sl.Length > 0 ? sl.Split('#').Length : 0,
                Quests = Words("QuestTags").Where(q => Quest.ContainsKey(q)).Select(q => Quest[q]).ToList(), Townships = Words("AllowedTownships"),
            };
        }

        private static readonly Dictionary<string, string> Quest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["clear"] = "clear", ["fetch"] = "fetch", ["hidden_cache"] = "hidden cache", ["restore_power"] = "restore power", ["infested"] = "infested", ["treasure"] = "buried supplies",
        };

        private static string Pretty(string id)
        {
            var s = Regex.Replace(id, @"_\d+$", "").Replace('_', ' ').Trim();
            return s.Length == 0 ? id : char.ToUpperInvariant(s[0]) + s.Substring(1);
        }

        private static readonly Dictionary<string, Dictionary<string, string>> _titles = new Dictionary<string, Dictionary<string, string>>();

        /// <summary>The names players see for buildings, from the game's own Localization.csv (its English column).</summary>
        public static Dictionary<string, string> Titles(string gameDir)
        {
            lock (_titles)
            {
                if (_titles.TryGetValue(gameDir ?? "", out var d)) return d;
                d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    int english = -1;
                    foreach (var line in File.ReadLines(Path.Combine(gameDir ?? "", "Data", "Config", "Localization.csv")))
                    {
                        if (english < 0) { english = Cells(line).FindIndex(c => c.Equals("english", StringComparison.OrdinalIgnoreCase)); if (english < 0) break; continue; }
                        if (!line.Contains(",POIName")) continue;
                        var c = Cells(line);
                        if (c.Count > english && c[english].Length > 0) d[c[0]] = c[english];
                    }
                }
                catch { }
                return _titles[gameDir ?? ""] = d;
            }
        }

        private static List<string> Cells(string line)
        {
            var list = new List<string>(); var b = new System.Text.StringBuilder(); bool q = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (q) { if (c != '"') b.Append(c); else if (i + 1 < line.Length && line[i + 1] == '"') { b.Append('"'); i++; } else q = false; }
                else if (c == '"') q = true;
                else if (c == ',') { list.Add(b.ToString()); b.Clear(); }
                else if (c != '\uFEFF') b.Append(c);
            }
            list.Add(b.ToString());
            return list;
        }
    }
}
