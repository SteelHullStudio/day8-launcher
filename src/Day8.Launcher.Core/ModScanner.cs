using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;

namespace Day8.Launcher
{
    /// <summary>What a mod folder is to Day8 (day8-core docs/SINGLEPLAYER_AND_LEGACY_MODS.md, section 3).</summary>
    public enum ModKind
    {
        /// <summary>The game's own (0_TFP_Harmony) or Day8's own (Day8Core): Day8 brings the right one itself.</summary>
        Game,
        /// <summary>A Day8 resource (resource.lua or manifest.lua).</summary>
        Day8,
        /// <summary>Holds compiled code or scripts: never loaded with Day8, never converted.</summary>
        Code,
        /// <summary>A classic XML modlet (Config, Localization, UIAtlases, Resources): can be converted.</summary>
        Xml,
        /// <summary>Nothing the game would load.</summary>
        Empty,
    }

    /// <summary>One mod folder as the launcher sees it.</summary>
    public sealed class ScannedMod
    {
        public string Dir;
        public string Folder;
        /// <summary>Where it was found: "game" (the game's Mods), "userdata" (the game's user data Mods), "server", "added".</summary>
        public string Source;
        public ModKind Kind;
        public bool HasModInfo;
        /// <summary>From ModInfo.xml; Name falls back to the folder name.</summary>
        public string Name, DisplayName, Version, Author, Description, Website;
        /// <summary>Code files, relative to the mod folder, with forward slashes.</summary>
        public List<string> CodeFiles = new List<string>();
        /// <summary>Config/**/*.xml.</summary>
        public int ConfigXml;
        public bool Localization;
        public int AtlasImages;
        public int Bundles;
        /// <summary>Top-level folders other than Config, Resources and UIAtlases (Prefabs, ...).</summary>
        public List<string> OtherFolders = new List<string>();
        /// <summary>Something wrong with the folder itself (unreadable ModInfo.xml, ...); null when fine.</summary>
        public string Problem;

        public string Title => string.IsNullOrWhiteSpace(DisplayName) ? Name : DisplayName;
        public override string ToString() => $"{Name} ({Kind})";
    }

    /// <summary>
    /// Finds and classifies mods: the game's Mods folder, the game's user data Mods folder, and folders or zips the player
    /// adds. Only reads; nothing is ever changed in a mod folder.
    /// </summary>
    public static class ModScanner
    {
        /// <summary>
        /// Code files. A mod with any of them anywhere inside is a code mod. The same list as Day8Core's content manifest,
        /// plus compiled Python.
        /// </summary>
        public static readonly string[] CodeExtensions = { ".dll", ".exe", ".so", ".dylib", ".bat", ".cmd", ".ps1", ".sh", ".com", ".scr", ".msi", ".jar", ".py", ".pyd", ".pyc" };
        public const string GameHarmony = "0_TFP_Harmony";
        public const string Day8CoreName = "Day8Core";
        private static readonly string[] ModletFolders = { "Config", "Resources", "UIAtlases" };

        public static bool IsCodeFile(string path) => CodeExtensions.Contains(Path.GetExtension(path ?? "").ToLowerInvariant());

        /// <summary>Classifies one mod folder.</summary>
        public static ScannedMod Classify(string dir, string source = null)
        {
            var m = new ScannedMod { Dir = Path.GetFullPath(dir), Folder = Path.GetFileName(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar)), Source = source };
            m.Name = m.Folder;
            var info = Path.Combine(dir, "ModInfo.xml");
            if (File.Exists(info))
            {
                m.HasModInfo = true;
                try { ReadModInfo(info, m); }
                catch (Exception e) { m.Problem = "ModInfo.xml cannot be read: " + e.Message; }
            }
            List<string> files;
            try { files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).ToList(); }
            catch (Exception e) { m.Problem = "the folder cannot be read: " + e.Message; m.Kind = ModKind.Empty; return m; }
            foreach (var f in files)
            {
                var rel = Rel(m.Dir, f);
                if (IsCodeFile(f)) m.CodeFiles.Add(rel);
                var top = rel.Split('/')[0];
                if (top.Equals("Config", StringComparison.OrdinalIgnoreCase))
                {
                    if (f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) m.ConfigXml++;
                    else if (Path.GetFileName(f).StartsWith("Localization", StringComparison.OrdinalIgnoreCase)) m.Localization = true;
                }
                else if (top.Equals("UIAtlases", StringComparison.OrdinalIgnoreCase)) m.AtlasImages++;
                else if (top.Equals("Resources", StringComparison.OrdinalIgnoreCase) && (f.EndsWith(".unity3d", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase))) m.Bundles++;
            }
            m.CodeFiles.Sort(StringComparer.Ordinal);
            foreach (var d in Directory.GetDirectories(dir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                if (!ModletFolders.Any(x => x.Equals(d, StringComparison.OrdinalIgnoreCase)) && !d.StartsWith(".")) m.OtherFolders.Add(d);

            if (m.Folder.Equals(GameHarmony, StringComparison.OrdinalIgnoreCase) || m.Folder.Equals(Day8CoreName, StringComparison.OrdinalIgnoreCase)
                || m.Name.Equals("TFP_Harmony", StringComparison.OrdinalIgnoreCase) || m.Name.Equals(Day8CoreName, StringComparison.OrdinalIgnoreCase))
                m.Kind = ModKind.Game;
            else if (File.Exists(Path.Combine(dir, "resource.lua")) || File.Exists(Path.Combine(dir, "manifest.lua"))) m.Kind = ModKind.Day8;
            else if (m.CodeFiles.Count > 0) m.Kind = ModKind.Code;
            else if (m.HasModInfo && (m.ConfigXml > 0 || m.Localization || m.AtlasImages > 0 || m.Bundles > 0 || m.OtherFolders.Count > 0)) m.Kind = ModKind.Xml;
            else m.Kind = ModKind.Empty;
            return m;
        }

        /// <summary>Every mod in a Mods folder (each subfolder; the game itself only loads those with a ModInfo.xml).</summary>
        public static List<ScannedMod> ScanModsFolder(string modsDir, string source)
        {
            var list = new List<ScannedMod>();
            if (string.IsNullOrEmpty(modsDir) || !Directory.Exists(modsDir)) return list;
            foreach (var d in Directory.GetDirectories(modsDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                if (Path.GetFileName(d).StartsWith(".")) continue;
                list.Add(Classify(d, source));
            }
            return list;
        }

        /// <summary>
        /// Mod folders inside an unpacked download: every folder with a ModInfo.xml (up to four levels deep), or Day8
        /// resources; a folder that is a mod is not searched further.
        /// </summary>
        public static List<string> FindModFolders(string root, int depth = 4)
        {
            var found = new List<string>();
            void Walk(string d, int level)
            {
                if (File.Exists(Path.Combine(d, "ModInfo.xml")) || File.Exists(Path.Combine(d, "resource.lua")) || File.Exists(Path.Combine(d, "manifest.lua"))) { found.Add(d); return; }
                if (level >= depth) return;
                foreach (var s in Directory.GetDirectories(d).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) Walk(s, level + 1);
            }
            if (Directory.Exists(root)) Walk(root, 0);
            return found;
        }

        /// <summary>
        /// The mods in a folder or zip the player added. A zip is unpacked into the Day8 data folder (imports/), never
        /// next to it; the zip itself is not changed.
        /// </summary>
        public static List<ScannedMod> ScanAdded(string path, string importsDir = null)
        {
            if (Directory.Exists(path))
            {
                var dirs = FindModFolders(path);
                return dirs.Select(d => Classify(d, "added")).ToList();
            }
            if (!File.Exists(path)) throw new FileNotFoundException("not found: " + path);
            if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                throw new Exception($"{Path.GetFileName(path)}: only folders and .zip files can be read; unpack other archives first");
            var target = Path.Combine(importsDir ?? Path.Combine(Day8Profile.DataDir(), "imports"), SafeFolder(Path.GetFileNameWithoutExtension(path)));
            ExtractZip(path, target);
            return FindModFolders(target).Select(d => Classify(d, "added")).ToList();
        }

        /// <summary>Unpacks a zip into an empty folder (replaced when it exists), refusing paths that leave it.</summary>
        public static void ExtractZip(string zipPath, string target)
        {
            if (Directory.Exists(target)) Directory.Delete(target, true);
            Directory.CreateDirectory(target);
            var root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var e in zip.Entries)
            {
                var name = e.FullName.Replace('\\', '/');
                var dest = Path.GetFullPath(Path.Combine(target, name));
                if (!dest.StartsWith(root, StringComparison.Ordinal)) throw new Exception($"{Path.GetFileName(zipPath)}: refused path '{e.FullName}'");
                if (name.EndsWith("/")) { Directory.CreateDirectory(dest); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                e.ExtractToFile(dest, true);
            }
        }

        /// <summary>
        /// The game's user data Mods folder: the game loads mods from there as well as from its own Mods folder.
        /// Windows: %APPDATA%\7DaysToDie\Mods. Linux: the same folder inside the game's Proton prefix.
        /// </summary>
        public static string UserDataModsDir(GameInstall g)
        {
            if (GameInstall.IsWindows)
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "7DaysToDie", "Mods");
            if (string.IsNullOrEmpty(g?.CompatDataPath)) return null;
            return Path.Combine(g.CompatDataPath, "pfx", "drive_c", "users", "steamuser", "AppData", "Roaming", "7DaysToDie", "Mods");
        }

        /// <summary>The player's own mods: the game's Mods folder and the game's user data Mods folder.</summary>
        public static List<ScannedMod> PlayerMods(GameInstall g)
        {
            var list = new List<ScannedMod>();
            if (g?.GameDir != null) list.AddRange(ScanModsFolder(Path.Combine(g.GameDir, "Mods"), "game"));
            list.AddRange(ScanModsFolder(UserDataModsDir(g), "userdata"));
            return list;
        }

        /// <summary>ModInfo.xml in the V2 layout (&lt;xml&gt;&lt;Name value=""/&gt;...) or the old V1 layout (&lt;xml&gt;&lt;ModInfo&gt;...).</summary>
        public static void ReadModInfo(string file, ScannedMod m)
        {
            var root = XDocument.Load(file).Root ?? throw new Exception("no root element");
            var info = root.Element("ModInfo") ?? root;
            string V(string n) => info.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(n, StringComparison.OrdinalIgnoreCase))?.Attribute("value")?.Value?.Trim();
            var name = V("Name");
            if (!string.IsNullOrEmpty(name)) m.Name = name;
            m.DisplayName = V("DisplayName");
            m.Version = V("Version");
            m.Author = V("Author");
            m.Description = V("Description");
            m.Website = V("Website");
        }

        internal static string Rel(string root, string full) =>
            Path.GetFullPath(full).Substring(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar).Length + 1).Replace('\\', '/');

        internal static string SafeFolder(string s)
        {
            var t = new string((s ?? "").Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_').ToArray()).Trim('.');
            if (t.Length > 80) t = t.Substring(0, 80);
            return t.Length == 0 ? "mod" : t;
        }
    }
}
