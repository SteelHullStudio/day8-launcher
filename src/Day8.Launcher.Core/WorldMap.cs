using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;

namespace Day8.Launcher
{
    public sealed class TraderSpot { public string Name; public int X, Z; }

    /// <summary>What a made world holds, counted from its own files (prefabs.xml, biomes.png).</summary>
    public sealed class MapFacts
    {
        public int Size, Towns, Buildings, Traders, Wilderness;
        /// <summary>Biome name → share of the land, 0 to 1.</summary>
        public Dictionary<string, double> Biomes = new Dictionary<string, double>();
        /// <summary>Trader positions in world metres (x east, z north; 0,0 the middle).</summary>
        public List<TraderSpot> TraderSpots = new List<TraderSpot>();
        /// <summary>The railway a resource laid while the world was made (day8_rails.json): its length and its stations; 0 without one.</summary>
        public double RailKm;
        public int Stations;
        /// <summary>Which drawing of the map this is (<see cref="WorldMap.Drawing"/>): a kept picture of an older one is drawn again.</summary>
        public int Drawing;
    }

    /// <summary>The railway of a made world: each line's points and the stations, in world metres (x east, z north).</summary>
    public sealed class MapRails
    {
        public double Km;
        public List<List<(double x, double z)>> Lines = new List<List<(double x, double z)>>();
        public List<(double x, double z)> Stations = new List<(double x, double z)>();
    }

    /// <summary>
    /// Draws a made world as the launcher shows it: muted biome colours with the light from the height map, water, roads,
    /// towns and trader marks, all read from the world's own files. Nothing is invented: no town names (the files have none).
    /// </summary>
    public static class WorldMap
    {
        // ------------------------------------------------------------------ PNG, read row by row (8-bit grey/RGB/RGBA)

        /// <summary>Reads a PNG row by row and gives each row (as RGBA) to <paramref name="row"/>; no whole picture in memory.</summary>
        public static (int w, int h) ReadPng(string path, Action<int, byte[]> row)
        {
            using var f = File.OpenRead(path);
            var sig = new byte[8]; f.ReadExactly(sig);
            int w = 0, h = 0, ct = 0, depth = 0;
            var idat = new MemoryStream();
            var head = new byte[8];
            while (true)
            {
                if (f.Read(head, 0, 8) < 8) break;
                int len = (head[0] << 24) | (head[1] << 16) | (head[2] << 8) | head[3];
                var type = System.Text.Encoding.ASCII.GetString(head, 4, 4);
                var data = new byte[len]; f.ReadExactly(data); f.Seek(4, SeekOrigin.Current);
                if (type == "IHDR") { w = (data[0] << 24) | (data[1] << 16) | (data[2] << 8) | data[3]; h = (data[4] << 24) | (data[5] << 16) | (data[6] << 8) | data[7]; depth = data[8]; ct = data[9]; }
                else if (type == "IDAT") idat.Write(data, 0, len);
                else if (type == "IEND") break;
            }
            if (depth != 8 || data_interlaced(ct)) throw new InvalidDataException("unsupported PNG: " + path);
            int bpp = ct switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => throw new InvalidDataException("unsupported PNG colour type " + ct) };
            idat.Position = 2; // zlib header
            using var z = new DeflateStream(idat, CompressionMode.Decompress);
            int stride = w * bpp;
            var prev = new byte[stride]; var cur = new byte[stride]; var rgba = new byte[w * 4];
            var ft = new byte[1];
            for (int y = 0; y < h; y++)
            {
                z.ReadExactly(ft); z.ReadExactly(cur);
                int fl = ft[0];
                for (int x = 0; x < stride; x++)
                {
                    int a = x >= bpp ? cur[x - bpp] : 0, b = prev[x], c = x >= bpp ? prev[x - bpp] : 0;
                    int p = fl switch
                    {
                        1 => a, 2 => b, 3 => (a + b) >> 1,
                        4 => Paeth(a, b, c),
                        _ => 0,
                    };
                    cur[x] = (byte)(cur[x] + p);
                }
                for (int x = 0; x < w; x++)
                {
                    int o = x * bpp;
                    if (bpp >= 3) { rgba[x * 4] = cur[o]; rgba[x * 4 + 1] = cur[o + 1]; rgba[x * 4 + 2] = cur[o + 2]; rgba[x * 4 + 3] = bpp == 4 ? cur[o + 3] : (byte)255; }
                    else { rgba[x * 4] = rgba[x * 4 + 1] = rgba[x * 4 + 2] = cur[o]; rgba[x * 4 + 3] = bpp == 2 ? cur[o + 1] : (byte)255; }
                }
                row(y, rgba);
                (prev, cur) = (cur, prev);
            }
            return (w, h);
        }

        private static bool data_interlaced(int ct) => false;

        private static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }

        /// <summary>A PNG of an RGBA picture (for the cached map and the preset pictures).</summary>
        public static void WritePng(string path, byte[] rgba, int w, int h)
        {
            using var f = File.Create(path);
            void Chunk(string type, byte[] data)
            {
                var t = System.Text.Encoding.ASCII.GetBytes(type);
                f.Write(new[] { (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length });
                f.Write(t); f.Write(data);
                var crc = Crc(t.Concat(data).ToArray());
                f.Write(new[] { (byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc });
            }
            f.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            Chunk("IHDR", new byte[] { (byte)(w >> 24), (byte)(w >> 16), (byte)(w >> 8), (byte)w, (byte)(h >> 24), (byte)(h >> 16), (byte)(h >> 8), (byte)h, 8, 6, 0, 0, 0 });
            var raw = new MemoryStream();
            using (var z = new ZLibStream(raw, CompressionLevel.Optimal, true))
                for (int y = 0; y < h; y++) { z.WriteByte(0); z.Write(rgba, y * w * 4, w * 4); }
            Chunk("IDAT", raw.ToArray());
            Chunk("IEND", new byte[0]);
        }

        private static uint[] _crc;
        private static uint Crc(byte[] d)
        {
            if (_crc == null) { _crc = new uint[256]; for (uint n = 0; n < 256; n++) { var c = n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; _crc[n] = c; } }
            uint r = 0xFFFFFFFF; foreach (var b in d) r = _crc[(r ^ b) & 0xFF] ^ (r >> 8);
            return r ^ 0xFFFFFFFF;
        }

        // ------------------------------------------------------------------ the world's files, at the map's size

        /// <summary>Per map pixel, the highest value of each channel over the block it covers (so a thin road stays visible).</summary>
        public static byte[] BlockMax(string png, int px)
        {
            var o = new byte[px * px * 4];
            int w = 0;
            ReadPng(png, (y, row) =>
            {
                if (w == 0) w = row.Length / 4;
                if (px > w)
                {
                    // a picture smaller than the map (biomes.png is one dot for 8 m): each map pixel takes the dot it lies in
                    for (int yy = (int)(((long)y * px + w - 1) / w); yy < px && (long)yy * w / px == y; yy++)
                        for (int xx = 0; xx < px; xx++) Array.Copy(row, (int)((long)xx * w / px) * 4, o, (yy * px + xx) * 4, 4);
                    return;
                }
                int oy = (int)((long)y * px / w);
                if (oy >= px) return;
                for (int x = 0; x < w; x++)
                {
                    int ox = (int)((long)x * px / w), i = (oy * px + ox) * 4, s = x * 4;
                    for (int c = 0; c < 4; c++) if (row[s + c] > o[i + c]) o[i + c] = row[s + c];
                }
            });
            return o;
        }

        /// <summary>Heights in metres at the map's size, from dtm.raw (16 bits a point, the first row in the file is the south).</summary>
        public static float[] Heights(string dtm, int size, int px)
        {
            var hs = new float[px * px];
            using var f = File.OpenRead(dtm);
            var row = new byte[size * 2];
            for (int oy = 0; oy < px; oy++)
            {
                int sy = (int)((oy + 0.5) * size / px);
                f.Seek((long)sy * size * 2, SeekOrigin.Begin); f.ReadExactly(row);
                for (int ox = 0; ox < px; ox++)
                {
                    int sx = (int)((ox + 0.5) * size / px);
                    hs[oy * px + ox] = (row[sx * 2] | (row[sx * 2 + 1] << 8)) / 256f;
                }
            }
            return hs;
        }

        /// <summary>The decorations of prefabs.xml: name and position (x east, z north, metres from the middle).</summary>
        public static List<(string name, int x, int z)> Prefabs(string xml)
        {
            var list = new List<(string, int, int)>();
            foreach (Match m in Regex.Matches(File.ReadAllText(xml), "name=\"([^\"]+)\"\\s+position=\"(-?\\d+),(-?[\\d.]+),(-?\\d+)\""))
                list.Add((m.Groups[1].Value, int.Parse(m.Groups[2].Value), int.Parse(m.Groups[4].Value)));
            return list;
        }

        /// <summary>A building someone would call one: not a road or town tile (rwg_), not a part of another, not rubble.</summary>
        public static bool IsBuilding(string n) => !n.StartsWith("part_") && !n.StartsWith("rwg_") && !n.StartsWith("remnant_") && !n.StartsWith("rubble_") && !n.StartsWith("lot_") && !n.StartsWith("deco_");

        /// <summary>Wilderness places: what stands alone, far from town tiles.</summary>
        public static readonly string[] WildPrefixes = { "cave_", "wilderness_", "cabin_", "ranger_", "survivor_", "army_", "bombshelter_", "site_", "quarry_", "mine_", "bunker_", "installation_", "sawmill_", "roadside_", "farm_", "trailer_" };

        /// <summary>Towns: groups of town tiles (rwg_) and buildings close together (cells of 150 m that touch), at least 6 of them.</summary>
        public static int CountTowns(List<(string name, int x, int z)> prefabs)
        {
            const int cell = 150;
            var cells = new Dictionary<(int, int), int>();
            foreach (var p in prefabs.Where(p => p.name.StartsWith("rwg_") || (IsBuilding(p.name) && !WildPrefixes.Any(w => p.name.StartsWith(w)) && !p.name.StartsWith("trader_"))))
            {
                var k = ((int)Math.Floor(p.x / (double)cell), (int)Math.Floor(p.z / (double)cell));
                cells[k] = cells.TryGetValue(k, out var c) ? c + 1 : 1;
            }
            var seen = new HashSet<(int, int)>();
            int towns = 0;
            foreach (var start in cells.Keys)
            {
                if (!seen.Add(start)) continue;
                int count = 0; var q = new Queue<(int, int)>(); q.Enqueue(start);
                while (q.Count > 0)
                {
                    var (cx, cz) = q.Dequeue(); count += cells[(cx, cz)];
                    for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++)
                    {
                        var n = (cx + dx, cz + dz);
                        if (cells.ContainsKey(n) && seen.Add(n)) q.Enqueue(n);
                    }
                }
                if (count >= 6) towns++;
            }
            return towns;
        }

        /// <summary>
        /// The railway of a world, from day8_rails.json in its folder (d8-rails and its copies write it while the world is
        /// made): a line is a row of places of four numbers (x, y, z, direction). Null without one, or when it cannot be read.
        /// </summary>
        public static MapRails Rails(string worldDir)
        {
            try
            {
                var f = new FileInfo(Path.Combine(worldDir, "day8_rails.json"));
                if (!f.Exists || f.Length > 64L * 1024 * 1024) return null;
                using var s = f.OpenRead();
                using var doc = System.Text.Json.JsonDocument.Parse(s);
                var r = new MapRails();
                bool Is(System.Text.Json.JsonElement e, string name, System.Text.Json.JsonValueKind kind, out System.Text.Json.JsonElement v) =>
                    e.TryGetProperty(name, out v) && v.ValueKind == kind;
                if (Is(doc.RootElement, "lines", System.Text.Json.JsonValueKind.Array, out var lines))
                    foreach (var l in lines.EnumerateArray())
                    {
                        if (l.ValueKind != System.Text.Json.JsonValueKind.Object || !Is(l, "places", System.Text.Json.JsonValueKind.Array, out var places)) continue;
                        var n = places.EnumerateArray().Select(v => v.GetDouble()).ToArray();
                        var line = new List<(double x, double z)>();
                        for (int i = 0; i + 3 < n.Length; i += 4) line.Add((n[i], n[i + 2]));
                        if (line.Count < 2) continue;
                        r.Lines.Add(line);
                        r.Km += (Is(l, "length", System.Text.Json.JsonValueKind.Number, out var len) ? len.GetDouble()
                                 : line.Skip(1).Zip(line, (a, b) => Math.Sqrt((a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z))).Sum()) / 1000;
                    }
                if (Is(doc.RootElement, "stations", System.Text.Json.JsonValueKind.Array, out var stations))
                    foreach (var st in stations.EnumerateArray())
                        if (st.ValueKind == System.Text.Json.JsonValueKind.Object && Is(st, "x", System.Text.Json.JsonValueKind.Number, out var x) && Is(st, "z", System.Text.Json.JsonValueKind.Number, out var z))
                        {
                            // a station's own track begins at its place and runs its length on in its direction; the lines go from there
                            double sx = x.GetDouble(), sz = z.GetDouble(), long_ = Is(st, "length", System.Text.Json.JsonValueKind.Number, out var sl) ? sl.GetDouble() : 0;
                            if (long_ > 0 && long_ < 2000 && Is(st, "yaw", System.Text.Json.JsonValueKind.Number, out var yaw))
                            {
                                double a = yaw.GetDouble() * Math.PI / 180, ex = sx + Math.Sin(a) * long_, ez = sz + Math.Cos(a) * long_;
                                r.Lines.Add(new List<(double x, double z)> { (sx, sz), (ex, ez) });
                                r.Km += long_ / 1000; sx = (sx + ex) / 2; sz = (sz + ez) / 2;
                            }
                            r.Stations.Add((sx, sz));
                        }
                return r.Lines.Count > 0 ? r : null;
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ colours

        /// <summary>The game's biome colours in biomes.png → the launcher's muted ones.</summary>
        public static readonly (string name, byte r, byte g, byte b, uint muted)[] BiomeColours =
        {
            ("forest", 0, 64, 0, 0x45563C), ("burnt forest", 186, 0, 255, 0x574A50), ("desert", 255, 228, 119, 0x9A8A62),
            ("snow", 255, 255, 255, 0xB9BCB8), ("wasteland", 255, 168, 0, 0x7A644A),
        };
        public const uint Water = 0x3A5868, Road = 0xD8C8A8, Town = 0xE9DDCB, Trader = 0xE3561A, Rail = 0x14100D, RailLight = 0xF4EEE2, Station = 0xF2C14E;

        /// <summary>Goes up when the map is drawn in another way: pictures kept by an older launcher are then drawn again.</summary>
        public const int Drawing = 2;

        /// <summary>The map's width: enough to zoom in on a town of a 12 km world.</summary>
        public const int Pixels = 2048;

        public static string BiomeOf(byte r, byte g, byte b) => BiomeColours[BiomeIndex(r, g, b)].name;

        private static int BiomeIndex(byte r, byte g, byte b)
        {
            int best = 0, bd = int.MaxValue;
            for (int k = 0; k < BiomeColours.Length; k++) { var c = BiomeColours[k]; int d = Math.Abs(c.r - r) + Math.Abs(c.g - g) + Math.Abs(c.b - b); if (d < bd) { bd = d; best = k; } }
            return best;
        }

        /// <summary>
        /// The map of a made world, px by px, as RGBA (north up), and its facts. Water is where splat4 has blue; roads
        /// are where splat3 has a road; the light comes from the north-west over the height map.
        /// </summary>
        public static (byte[] rgba, MapFacts facts) Render(string worldDir, int px = Pixels, bool marks = true)
        {
            var facts = new MapFacts { Drawing = Drawing };
            int size = 0;
            try
            {
                var x = System.Xml.Linq.XDocument.Load(Path.Combine(worldDir, "map_info.xml"));
                var v = x.Descendants("property").FirstOrDefault(e => (string)e.Attribute("name") == "HeightMapSize")?.Attribute("value")?.Value;
                int.TryParse(v?.Split(',')[0], out size);
            }
            catch { }
            var dtm = Path.Combine(worldDir, "dtm.raw");
            if (size <= 0 && File.Exists(dtm)) size = (int)Math.Sqrt(new FileInfo(dtm).Length / 2);
            facts.Size = size;
            // The four files are read side by side: of a 12 km world the largest alone takes seconds.
            byte[] Layer(string file) { var f = Path.Combine(worldDir, file); return File.Exists(f) ? BlockMax(f, px) : null; }
            var roads = System.Threading.Tasks.Task.Run(() => Layer("splat3.png")); var waters = System.Threading.Tasks.Task.Run(() => Layer("splat4.png"));
            var biomes = BlockMax(Path.Combine(worldDir, "biomes.png"), px);          // biomes.png has no in-between colours: a block's top value is the colour itself
            var heights = File.Exists(dtm) && size > 0 ? Heights(dtm, size, px) : new float[px * px];
            var splat3 = roads.GetAwaiter().GetResult(); var splat4 = waters.GetAwaiter().GetResult();
            var counts = new long[BiomeColours.Length];
            var rgba = new byte[px * px * 4];
            double metresPerPx = size > 0 ? size / (double)px : 8;
            System.Threading.Tasks.Parallel.For(0, px, () => new long[BiomeColours.Length], (y, _, mine) =>
            {
                for (int xx = 0; xx < px; xx++)
                {
                    int i = y * px + xx, o = i * 4;
                    // picture rows: the first is the north; the height map's first row is the south
                    int hy = px - 1 - y;
                    int b0 = BiomeIndex(biomes[o], biomes[o + 1], biomes[o + 2]);
                    mine[b0]++;
                    uint col = BiomeColours[b0].muted;
                    float h = heights[hy * px + xx];
                    float hw = heights[hy * px + Math.Max(0, xx - 1)], hn = heights[Math.Min(px - 1, hy + 1) * px + xx];
                    double shade = 1 + Math.Clamp(((h - hw) + (h - hn)) / metresPerPx * 0.6, -0.28, 0.28);
                    // splat4: water is a faint blue (30 in a 6144 world of 24 December), nothing in red or green
                    bool water = splat4 != null && splat4[o + 2] > 0 && splat4[o] < 16 && splat4[o + 1] < 16;
                    bool road = splat3 != null && (splat3[o] > 128 || splat3[o + 1] > 128);
                    if (water) { col = Water; shade = 1; }
                    double r = ((col >> 16) & 255) * shade, g = ((col >> 8) & 255) * shade, b = (col & 255) * shade;
                    if (road && !water) { r = r * 0.35 + ((Road >> 16) & 255) * 0.65; g = g * 0.35 + ((Road >> 8) & 255) * 0.65; b = b * 0.35 + (Road & 255) * 0.65; }
                    rgba[o] = (byte)Math.Clamp(r, 0, 255); rgba[o + 1] = (byte)Math.Clamp(g, 0, 255); rgba[o + 2] = (byte)Math.Clamp(b, 0, 255); rgba[o + 3] = 255;
                }
                return mine;
            }, mine => { lock (counts) for (int k = 0; k < counts.Length; k++) counts[k] += mine[k]; });
            long total = Math.Max(1, counts.Sum());
            foreach (var k in Enumerable.Range(0, counts.Length).Where(k => counts[k] > 0).OrderByDescending(k => counts[k])) facts.Biomes[BiomeColours[k].name] = counts[k] / (double)total;

            int ToPx(int metres) => (int)((metres + size / 2.0) * px / size);
            double scale = px / 768.0;                       // marks keep their size on the page, whatever the picture's width
            int Mark(double r) => Math.Max(1, (int)Math.Round(r * scale));
            void Dot(int cx, int cy, int rad, uint c, double a)
            {
                for (int dy = -rad; dy <= rad; dy++) for (int dx = -rad; dx <= rad; dx++)
                {
                    int X = cx + dx, Y = cy + dy;
                    if (X < 0 || Y < 0 || X >= px || Y >= px || dx * dx + dy * dy > rad * rad) continue;
                    int o = (Y * px + X) * 4;
                    rgba[o] = (byte)(rgba[o] * (1 - a) + ((c >> 16) & 255) * a); rgba[o + 1] = (byte)(rgba[o + 1] * (1 - a) + ((c >> 8) & 255) * a); rgba[o + 2] = (byte)(rgba[o + 2] * (1 - a) + (c & 255) * a);
                }
            }
            // The railway as maps show one: a dark line with light sleepers, and a square for each station.
            void DrawRails()
            {
                if (size <= 0 || !(Rails(worldDir) is MapRails rails)) return;
                facts.RailKm = Math.Round(rails.Km, 1); facts.Stations = rails.Stations.Count;
                if (!marks) return;
                double Px(double metres) => (metres + size / 2.0) * px / size;
                foreach (var light in new[] { false, true })
                    foreach (var line in rails.Lines)
                    {
                        double along = 0;
                        for (int i = 1; i < line.Count; i++)
                        {
                            double x0 = Px(line[i - 1].x), y0 = px - 1 - Px(line[i - 1].z), x1 = Px(line[i].x), y1 = px - 1 - Px(line[i].z);
                            double len = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
                            if (len > px / 8.0) continue;                      // a jump in the file is no track
                            int steps = Math.Max(1, (int)Math.Ceiling(len * 2));
                            for (int k = 0; k < steps; k++)
                            {
                                double t = k / (double)steps, at = along + len * t;
                                if (light && at % (9 * scale) > 4.5 * scale) continue;
                                Dot((int)Math.Round(x0 + (x1 - x0) * t), (int)Math.Round(y0 + (y1 - y0) * t), (int)Math.Round((light ? 1 : 2) * scale), light ? RailLight : Rail, 1);
                            }
                            along += len;
                        }
                    }
                void Square(int cx, int cy, int half, uint c)
                {
                    for (int y = Math.Max(0, cy - half); y <= Math.Min(px - 1, cy + half); y++)
                        for (int x = Math.Max(0, cx - half); x <= Math.Min(px - 1, cx + half); x++)
                        { int o = (y * px + x) * 4; rgba[o] = (byte)(c >> 16); rgba[o + 1] = (byte)(c >> 8); rgba[o + 2] = (byte)c; }
                }
                foreach (var st in rails.Stations)
                {
                    int sx = (int)Math.Round(Px(st.x)), sy = (int)Math.Round(px - 1 - Px(st.z));
                    Square(sx, sy, (int)Math.Round(6 * scale), Rail); Square(sx, sy, (int)Math.Round(4 * scale), Station);
                }
            }

            var prefabsXml = Path.Combine(worldDir, "prefabs.xml");
            if (File.Exists(prefabsXml) && size > 0)
            {
                var prefabs = Prefabs(prefabsXml);
                facts.Buildings = prefabs.Count(p => IsBuilding(p.name));
                facts.Wilderness = prefabs.Count(p => WildPrefixes.Any(w => p.name.StartsWith(w)));
                facts.Towns = CountTowns(prefabs);
                if (marks) foreach (var p in prefabs.Where(p => IsBuilding(p.name) && !p.name.StartsWith("trader_")))
                    Dot(ToPx(p.x), px - 1 - ToPx(p.z), Mark(1), Town, 0.55);
                DrawRails();
                foreach (var p in prefabs.Where(p => p.name.StartsWith("trader_")))
                {
                    facts.TraderSpots.Add(new TraderSpot { Name = p.name.Substring("trader_".Length), X = p.x, Z = p.z });
                    if (!marks) continue;
                    Dot(ToPx(p.x), px - 1 - ToPx(p.z), Mark(6), 0x1A1512, 0.9);
                    Dot(ToPx(p.x), px - 1 - ToPx(p.z), Mark(4), Trader, 1);
                }
                facts.Traders = facts.TraderSpots.Count;
            }
            else DrawRails();
            return (rgba, facts);
        }

        /// <summary>The land of a made world as a picture (PNG), without the marks the page draws over it, and the facts; drawn once and kept beside the worlds; drawn again when
        /// the world's files are newer than the kept picture.</summary>
        public static (string png, MapFacts facts) Cached(string worldDir, int px = Pixels)
        {
            var png = CachePath(worldDir);
            var json = Path.ChangeExtension(png, ".json");
            var newest = WorldGen.LastWrite(worldDir);
            if (File.Exists(png) && File.Exists(json) && File.GetLastWriteTimeUtc(png) >= newest)
            {
                try { var kept = System.Text.Json.JsonSerializer.Deserialize<MapFacts>(File.ReadAllText(json), JsonOptions); if (kept.Drawing == Drawing) return (png, kept); } catch { }
            }
            var (rgba, facts) = Render(worldDir, px, marks: false);
            Directory.CreateDirectory(Path.GetDirectoryName(png));
            WritePng(png, rgba, px, px);
            File.WriteAllText(json, System.Text.Json.JsonSerializer.Serialize(facts, JsonOptions));
            return (png, facts);
        }

        private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new System.Text.Json.JsonSerializerOptions { IncludeFields = true };

        /// <summary>Removes the kept map of a world (when the world is deleted).</summary>
        public static void Forget(string worldDir)
        {
            var png = CachePath(worldDir);
            try { File.Delete(png); File.Delete(Path.ChangeExtension(png, ".json")); } catch { }
        }

        /// <summary>Where the map of a world is kept: beside the worlds, never in the world's own folder.</summary>
        public static string CachePath(string worldDir) =>
            Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(worldDir)) ?? "", "worldgen-maps", Path.GetFileName(worldDir) + ".png");
    }
}
