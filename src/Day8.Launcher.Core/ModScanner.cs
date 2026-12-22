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
        /// <summary>Compiled code the mod brings (DLL, EXE, SO, ...) outside build folders, relative, with forward slashes:
        /// any of them makes it a code mod.</summary>
        public List<string> CodeFiles = new List<string>();
        /// <summary>Every code or script file anywhere in the folder, build folders included: what linking the whole folder into
        /// the game would bring along (the DLL check before a start uses this).</summary>
        public List<string> AnyCodeFiles = new List<string>();
        /// <summary>Build and editor leftovers the game never reads (obj/, bin/, sources, *.pdb, logs, helper scripts): never copied.</summary>
        public List<string> JunkFiles = new List<string>();
        /// <summary>Other mods inside this folder (an optional part shipped inside the main one), relative: scanned on their own.</summary>
        public List<string> NestedMods = new List<string>();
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
        /// <summary>Compiled code: a mod with any of these outside build folders is a code mod.</summary>
        private static readonly string[] BinaryCode = { ".dll", ".exe", ".so", ".dylib", ".pyd", ".jar", ".msi", ".scr", ".com" };
        /// <summary>Build, editor and version-control folders: their content is never part of what the game loads.</summary>
        public static readonly string[] JunkFolders = { "obj", "bin", "__pycache__", ".vs", ".vscode", ".idea", ".git", ".svn" };
        /// <summary>Files the game never reads: sources, project files, debug symbols, logs, helper scripts.</summary>
        public static readonly string[] JunkExtensions = { ".pdb", ".mdb", ".cs", ".csproj", ".sln", ".user", ".suo", ".cache", ".log", ".bat", ".cmd", ".ps1", ".sh", ".py", ".pyc", ".tmp", ".bak", ".orig" };
        public const string GameHarmony = "0_TFP_Harmony";
        public const string Day8CoreName = "Day8Core";
        private static readonly string[] ModletFolders = { "Config", "Resources", "UIAtlases" };

        public static bool IsCodeFile(string path) => CodeExtensions.Contains(Path.GetExtension(path ?? "").ToLowerInvariant());

        /// <summary>True for build and editor leftovers (relative path, forward slashes): inside a build folder, or a file type the game never reads.</summary>
        public static bool IsJunk(string rel)
        {
            var parts = (rel ?? "").Split('/');
            for (int i = 0; i < parts.Length - 1; i++)
                if (JunkFolders.Contains(parts[i], StringComparer.OrdinalIgnoreCase)) return true;
            var name = parts[parts.Length - 1];
            return JunkExtensions.Contains(Path.GetExtension(name).ToLowerInvariant()) || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase) || name == ".DS_Store";
        }

        /// <summary>
        /// The files of a mod that belong to it, relative with forward slashes: without build leftovers and without other mods
        /// inside it. ModInfo.xml is included.
        /// </summary>
        public static IEnumerable<(string rel, string full)> ModFiles(ScannedMod m) =>
            Directory.GetFiles(m.Dir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => (rel: Rel(m.Dir, f), full: f))
                .Where(x => !m.NestedMods.Any(n => x.rel.StartsWith(n + "/", StringComparison.Ordinal)) && !IsJunk(x.rel));

        /// <summary>Folders inside a mod that are mods themselves (ModInfo.xml or resource.lua), up to four levels deep, relative.</summary>
        private static List<string> NestedIn(string dir)
        {
            var found = new List<string>();
            var root = Path.GetFullPath(dir);
            void Walk(string d, int level)
            {
                if (level > 4) return;
                foreach (var s in Directory.GetDirectories(d))
                {
                    var name = Path.GetFileName(s);
                    if (JunkFolders.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                    if (File.Exists(Path.Combine(s, "ModInfo.xml")) || File.Exists(Path.Combine(s, "resource.lua")) || File.Exists(Path.Combine(s, "manifest.lua")))
                    { found.Add(Rel(root, s)); continue; }
                    Walk(s, level + 1);
                }
            }
            try { Walk(root, 1); } catch { }
            return found;
        }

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
            m.NestedMods = NestedIn(dir);
            var tops = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                var rel = Rel(m.Dir, f);
                if (m.NestedMods.Any(n => rel.StartsWith(n + "/", StringComparison.Ordinal))) continue;   // another mod's file
                if (IsCodeFile(f) || BinaryCode.Contains(Path.GetExtension(f).ToLowerInvariant())) m.AnyCodeFiles.Add(rel);
                if (IsJunk(rel)) { m.JunkFiles.Add(rel); continue; }
                if (BinaryCode.Contains(Path.GetExtension(f).ToLowerInvariant())) m.CodeFiles.Add(rel);
                var top = rel.Split('/')[0];
                if (rel.Contains('/')) tops.Add(top);
                if (top.Equals("Config", StringComparison.OrdinalIgnoreCase))
                {
                    if (f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) m.ConfigXml++;
                    else if (Path.GetFileName(f).StartsWith("Localization", StringComparison.OrdinalIgnoreCase)) m.Localization = true;
                }
                else if (top.Equals("UIAtlases", StringComparison.OrdinalIgnoreCase)) m.AtlasImages++;
                else if (top.Equals("Resources", StringComparison.OrdinalIgnoreCase) && (f.EndsWith(".unity3d", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase))) m.Bundles++;
            }
            m.CodeFiles.Sort(StringComparer.Ordinal);
            m.AnyCodeFiles.Sort(StringComparer.Ordinal);
            // Top-level folders that hold files of this mod (build folders and folders holding only other mods do not count).
            foreach (var d in tops.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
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
        /// resources, also optional parts in a folder of their own or inside the main mod. Build folders are skipped.
        /// </summary>
        public static List<string> FindModFolders(string root, int depth = 4)
        {
            var found = new List<string>();
            void Walk(string d, int level)
            {
                if (File.Exists(Path.Combine(d, "ModInfo.xml")) || File.Exists(Path.Combine(d, "resource.lua")) || File.Exists(Path.Combine(d, "manifest.lua"))) found.Add(d);
                if (level >= depth) return;
                foreach (var s in Directory.GetDirectories(d).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    if (!JunkFolders.Contains(Path.GetFileName(s), StringComparer.OrdinalIgnoreCase)) Walk(s, level + 1);
            }
            if (Directory.Exists(root)) Walk(root, 0);
            return found;
        }

        /// <summary>
        /// The mods in a folder or archive the player added. An archive (zip, 7z, rar, tar) is unpacked into the Day8 data
        /// folder (imports/), never next to it; the archive itself is not changed.
        /// </summary>
        public static List<ScannedMod> ScanAdded(string path, string importsDir = null)
        {
            if (Directory.Exists(path))
            {
                var dirs = FindModFolders(path);
                return dirs.Select(d => Classify(d, "added")).ToList();
            }
            if (!File.Exists(path)) throw new FileNotFoundException("not found: " + path);
            var other = OtherArchives.IsOther(path);
            if (!other && !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                throw new Exception($"{Path.GetFileName(path)}: only folders, .zip, .7z, .rar and .tar files can be read; unpack it first");
            var target = Path.Combine(importsDir ?? Path.Combine(Day8Profile.DataDir(), "imports"), SafeFolder(other ? OtherArchives.BaseName(path) : Path.GetFileNameWithoutExtension(path)));
            // .7z, .rar and .tar with a program the PC already has (7-Zip, unrar, tar); a zip by Day8 itself.
            if (other) OtherArchives.Extract(path, target);
            else ExtractZip(path, target);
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
