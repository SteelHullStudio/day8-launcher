using System;
using Day8.Checks;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Day8.Launcher
{
    public enum ConvertMode
    {
        /// <summary>The mod's own XML and assets, unchanged, in a legacy 'xml' resource: works with every XML mod.</summary>
        LegacyXml,
        /// <summary>A full port to the Lua content API (content_scripts); refused when the mod uses something Lua cannot express yet.</summary>
        Lua,
    }

    public sealed class ConvertOptions
    {
        public ConvertMode Mode = ConvertMode.LegacyXml;
        /// <summary>The resources folder; the resource goes into &lt;OutDir&gt;/&lt;name&gt;.</summary>
        public string OutDir;
        /// <summary>
        /// major.minor of the game it is converted on ("3.5"). The resource gets game_version '3.5+': it loads on that game
        /// and every newer one, as the game's own modlets do, and its version conditionals hold for all of them. Null: the
        /// oldest game Day8 supports (3.5).
        /// </summary>
        public string GameVersion;
        /// <summary>Replace an earlier conversion of the same mod (only ever a folder this converter made).</summary>
        public bool Overwrite;
        /// <summary>Only report, write nothing.</summary>
        public bool CheckOnly;
        /// <summary>The game's Data/Config folder: a mod's Config file the game has no file for is never read by the game.</summary>
        public string GameConfigDir;
    }

    /// <summary>What a conversion did, and everything a player or server owner should know about it.</summary>
    public sealed class ConvertReport
    {
        public string ModName, ModVersion, ResourceName, Target;
        public ConvertMode Mode;
        public bool Written;
        /// <summary>Why nothing was written.</summary>
        public readonly List<string> Problems = new List<string>();
        /// <summary>The mod was converted, but part of it will not work with Day8 (it needs code Day8 never loads, ...).</summary>
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Notes = new List<string>();
        public int Files, Patches, Texts, Assets, PrefabFiles;
        public long PrefabBytes;
        /// <summary>Conditionals: decided for the game version now, turned into ResourceStarted() checks, kept for the game to decide.</summary>
        public int CondDecided, CondLua, CondGame;
        /// <summary>A code mod whose job Day8 does itself (CodeModReplacements); its DLL is left out.</summary>
        public CodeModReplacements.Replacement Replacement;
        /// <summary>The mod changes nothing the game reads (for this game version): fine, but there is nothing to write.</summary>
        public bool NothingToWrite;
        public bool Ok => Problems.Count == 0;

        public string Summary() => !Ok
            ? $"{ModName}: not converted to {(Mode == ConvertMode.Lua ? "Lua" : "Legacy XML")}: {Problems.Count} problem(s)"
            : NothingToWrite ? $"{ModName}: nothing to convert{(Replacement == null ? "" : Replacement.Options.Count == 0 ? " (the game no longer needs it)" : " (Day8 does this itself)")}" + (Warnings.Count > 0 ? $", {Warnings.Count} warning(s)" : "")
            : $"{ModName} → {ResourceName} ({(Mode == ConvertMode.Lua ? "Lua" : "Legacy XML")}): " +
              (Mode == ConvertMode.Lua ? $"{Patches} patches, {Texts} texts, {Assets} assets" + (PrefabFiles > 0 ? $", {PrefabFiles} prefab files ({PrefabBytes / 1048576.0:0} MB)" : "")
                                         + (Replacement != null ? $", game options {string.Join(", ", Replacement.Options.Select(kv => kv.Key + "=" + kv.Value))}" : "")
                                       : $"{Files} files") +
              (Warnings.Count > 0 ? $", {Warnings.Count} warning(s)" : "") + (Written ? "" : " (not written)");

        /// <summary>DAY8_CONVERSION.md, written next to resource.lua.</summary>
        public string Markdown()
        {
            var sb = new StringBuilder();
            sb.Append("# ").Append(ResourceName).Append("\n\n");
            sb.Append($"Converted by the Day8 Launcher on {DateTime.Now:yyyy-MM-dd} from the mod `{ModName}`{(string.IsNullOrEmpty(ModVersion) ? "" : " " + ModVersion)} ")
              .Append(Mode == ConvertMode.Lua ? "to a Lua content resource (`content_scripts`)." : "to a Legacy XML resource (`legacy 'xml'`): the mod's own files, unchanged, in `game/`.")
              .Append("\nThe original mod was not changed.\n\n");
            sb.Append(Mode == ConvertMode.Lua
                ? $"- {Patches} XML patches, {Texts} texts, {Assets} assets{(PrefabFiles > 0 ? $", {PrefabFiles} prefab files" : "")}.\n"
                : $"- {Files} files copied.\n");
            if (CondDecided + CondLua + CondGame > 0)
                sb.Append($"- Conditionals: {CondDecided} decided (the same on every game this resource is for), {CondLua} checked at every server start in Lua, {CondGame} left for the game to decide.\n");
            if (Replacement != null) sb.Append("- The mod's code is not used: ").Append(Replacement.Instead).Append('\n');
            sb.Append("- To use it on a server: copy this folder into the server's `resources/` folder and add `ensure ").Append(ResourceName).Append("` to `day8.cfg`.\n");
            if (Problems.Count > 0) { sb.Append("\n## Not converted\n\n"); foreach (var p in Problems) sb.Append("- ").Append(p).Append('\n'); }
            if (Warnings.Count > 0) { sb.Append("\n## Will not work with Day8\n\n"); foreach (var p in Warnings) sb.Append("- ").Append(p).Append('\n'); }
            if (Notes.Count > 0) { sb.Append("\n## Notes\n\n"); foreach (var p in Notes) sb.Append("- ").Append(p).Append('\n'); }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Turns a classic XML modlet into a Day8 resource (day8-core docs/SINGLEPLAYER_AND_LEGACY_MODS.md, section 3), in one
    /// of two ways: Legacy XML (the mod's files unchanged, legacy 'xml') or Lua (content_scripts: PatchXml for every XML
    /// patch, Text for localization, Asset for bundles and atlas images). The original mod is only read.
    /// </summary>
    public static class LegacyConverter
    {
        public const string ReportFile = "DAY8_CONVERSION.md";
        /// <summary>The resource.lua key that marks a folder as made by this converter (custom metadata for Day8).</summary>
        public const string MarkerKey = "converted_from";

        /// <summary>Game config files the Lua content API can patch (Day8Core LuaContent.PatchFiles).</summary>
        public static readonly string[] PatchFiles =
        {
            "archetypes.xml", "biomes.xml", "blockplaceholders.xml", "blocks.xml", "buffs.xml", "challenges.xml", "dialogs.xml",
            "entityclasses.xml", "entitygroups.xml", "events.xml", "gameevents.xml", "gamestages.xml", "item_modifiers.xml", "items.xml",
            "loot.xml", "materials.xml", "misc.xml", "nav_objects.xml", "npc.xml", "painting.xml", "physicsbodies.xml", "progression.xml",
            "qualityinfo.xml", "quests.xml", "recipes.xml", "rwgmixer.xml", "shapes.xml", "signs.xml", "sounds.xml", "spawning.xml",
            "traders.xml", "twitch.xml", "twitch_events.xml", "ui_display.xml", "utilityai.xml", "vehicles.xml", "weathersurvival.xml", "worldglobal.xml",
            "XUi_Common/styles.xml", "XUi_Common/templates.xml",
            "XUi_InGame/styles.xml", "XUi_InGame/templates.xml", "XUi_InGame/windows.xml", "XUi_InGame/xui.xml",
            "XUi_Menu/styles.xml", "XUi_Menu/templates.xml", "XUi_Menu/windows.xml", "XUi_Menu/xui.xml",
        };
        /// <summary>The config files of game 3.5 (Data/Config), used when the game's own folder is not at hand.</summary>
        private static readonly string[] GameConfigFiles =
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
        /// <summary>What a prefab folder holds (Day8Core PrefabMirror): block data, sizes and volumes, block names, inside positions, distant meshes.</summary>
        private static readonly string[] PrefabExtensions = { ".tts", ".xml", ".nim", ".ins", ".mesh" };
        /// <summary>Prefab editor thumbnails: only the game's prefab editor shows them; never part of a Lua conversion.</summary>
        private static readonly string[] PrefabThumbnails = { ".jpg", ".jpeg", ".png" };
        /// <summary>The game's patch operations that PatchXml has.</summary>
        private static readonly string[] PatchOps = { "set", "setattribute", "removeattribute", "append", "prepend", "insertBefore", "insertAfter", "remove" };
        /// <summary>Files Asset may copy (Day8Core LuaContent.AssetExtensions).</summary>
        private static readonly string[] AssetExtensions = { ".unity3d", ".bundle", ".png", ".jpg", ".jpeg", ".tga", ".wav", ".ogg", ".mp3", ".txt" };
        private static readonly string[] AtlasExtensions = { ".png", ".jpg", ".jpeg", ".tga" };
        private const long MaxAssetBytes = 300L * 1024 * 1024;
        private const int MaxValue = 65536, MaxText = 2000, MaxDepth = 16, MaxXpath = 1000;
        /// <summary>Localization.csv columns → Day8 Text languages.</summary>
        private static readonly Dictionary<string, string> Languages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["english"] = "en", ["german"] = "de", ["spanish"] = "es", ["french"] = "fr", ["italian"] = "it", ["japanese"] = "ja",
            ["koreana"] = "ko", ["polish"] = "pl", ["brazilian"] = "pt", ["russian"] = "ru", ["turkish"] = "tr", ["schinese"] = "zh",
            ["tchinese"] = "zh-tw", ["dutch"] = "nl",
        };
        private static readonly string[] CsvMeta = { "key", "file", "type", "usedinmainmenu", "notranslate", "keeploaded", "context / alternate text" };
        private static readonly Regex ModNameRx = new Regex("^[0-9a-zA-Z_\\-]+$");
        private static readonly Regex TagRx = new Regex(@"^[A-Za-z_][A-Za-z0-9_.\-]{0,63}$");
        /// <summary>Localization keys as the game takes them (Day8Core Text): POI names have spaces and apostrophes.</summary>
        private static readonly Regex KeyRx = new Regex(@"^[^\x00-\x1f\x7f]{1,200}$");
        private static readonly Regex AttrXpathRx = new Regex(@"/@([A-Za-z_][A-Za-z0-9_.\-]*)$");
        /// <summary>"Some.Class, SomeAssembly": a class from compiled code.</summary>
        private static readonly Regex CodeClassRx = new Regex(@"^\s*([A-Za-z_][A-Za-z0-9_.+]*)\s*,\s*([A-Za-z_][A-Za-z0-9_.\-]*)\s*$");
        private static readonly string[] GameAssemblies = { "Assembly-CSharp", "Assembly-CSharp-firstpass", "UnityEngine", "UnityEngine.CoreModule", "mscorlib", "System" };

        /// <summary>The resource name: the mod's own name (its ModInfo.xml Name), so @modfolder(Name): and mod checks keep finding it.</summary>
        public static string ResourceName(ScannedMod m)
        {
            var n = m?.Name ?? m?.Folder ?? "mod";
            if (!ModNameRx.IsMatch(n)) n = new string(n.Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray());
            if (n.Length > 100) n = n.Substring(0, 100);
            return n.Trim('_').Length == 0 ? "mod" : n;
        }

        /// <summary>Converts one mod. Nothing is written when the report has problems (or with CheckOnly).</summary>
        public static ConvertReport Convert(ScannedMod mod, ConvertOptions o)
        {
            var r = new ConvertReport { ModName = mod.Name, ModVersion = mod.Version, Mode = o.Mode, ResourceName = ResourceName(mod) };
            if (r.ResourceName != mod.Name) r.Notes.Add($"The resource is called `{r.ResourceName}`: `{mod.Name}` has characters a resource name cannot have; `@modfolder({mod.Name}):` paths in other mods will not find it.");
            if (r.ResourceName.StartsWith("d8-", StringComparison.OrdinalIgnoreCase) || r.ResourceName.StartsWith("orp-", StringComparison.OrdinalIgnoreCase))
                r.Notes.Add("The names d8-… and orp-… are reserved for Day8 and Outpost Roleplay; this resource keeps the mod's name anyway.");
            switch (mod.Kind)
            {
                case ModKind.Code:
                    var rep = CodeModReplacements.Find(mod);
                    if (rep == null)
                    {
                        r.Problems.Add($"The mod contains code ({string.Join(", ", mod.CodeFiles.Take(5))}{(mod.CodeFiles.Count > 5 ? ", …" : "")}). Day8 never runs DLL mods, so it cannot be converted.");
                        return r;
                    }
                    r.Replacement = rep;
                    if (rep.Options.Count == 0 || CodeModReplacements.NotNeeded(rep, o.GameVersion))
                    {
                        r.NothingToWrite = true;
                        r.Notes.Add(rep.Instead);
                        return r;
                    }
                    if (o.Mode != ConvertMode.Lua)
                    {
                        r.Problems.Add($"The mod contains code, which Day8 never runs; Day8 does its job itself ({rep.Instead}) Convert it to Lua, which switches that on, or set {string.Join(", ", rep.Options.Select(kv => $"day8_{kv.Key} {kv.Value}"))} in day8.cfg.");
                        return r;
                    }
                    r.Notes.Add("The mod's code is left out: " + rep.Instead);
                    break;
                case ModKind.Day8: r.Problems.Add("This is already a Day8 resource: add it as it is."); return r;
                case ModKind.Game: r.Problems.Add("This is the game's own or Day8's own mod: Day8 brings it by itself."); return r;
                case ModKind.Empty: r.Problems.Add("Nothing in this folder that the game would load (no Config, Localization, UIAtlases or Resources)."); return r;
            }
            if (!string.IsNullOrEmpty(mod.Problem)) r.Notes.Add(mod.Problem);
            if (string.IsNullOrEmpty(o.OutDir) && !o.CheckOnly) { r.Problems.Add("No output folder given."); return r; }
            r.Target = o.OutDir == null ? null : Path.Combine(o.OutDir, r.ResourceName);

            if (mod.JunkFiles.Count > 0)
                r.Notes.Add($"Left out {mod.JunkFiles.Count} build or editor file(s) the game never reads ({string.Join(", ", mod.JunkFiles.Take(4))}{(mod.JunkFiles.Count > 4 ? ", …" : "")}).");
            if (mod.NestedMods.Count > 0)
                r.Notes.Add($"Holds other mods ({string.Join(", ", mod.NestedMods)}): each is a mod of its own and is converted separately.");
            ScanXmlForWarnings(mod, r);
            try { ScanExtends(mod, o.GameConfigDir, r); } catch (Exception e) { r.Notes.Add("Could not check what the mod builds on: " + e.Message); }
            var plan = o.Mode == ConvertMode.Lua ? PlanLua(mod, o, r) : PlanLegacy(mod, o, r);
            if (!r.Ok || o.CheckOnly || r.NothingToWrite) return r;

            // Write: into a fresh folder next to the target, then swap, so a failed write never leaves half a resource.
            if (Directory.Exists(r.Target) || File.Exists(r.Target))
            {
                if (!IsOwnConversion(r.Target)) { r.Problems.Add($"{r.Target} already exists and was not made by the converter; not touching it."); return r; }
                if (!o.Overwrite) { r.Problems.Add($"{r.ResourceName} was converted before ({r.Target}); convert again to replace it."); return r; }
            }
            var tmp = r.Target + ".converting";
            try
            {
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Directory.CreateDirectory(tmp);
                foreach (var (rel, src) in plan.Copies)
                {
                    var dst = Path.Combine(tmp, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(src, dst, false);
                }
                foreach (var (rel, text) in plan.Texts)
                {
                    var dst = Path.Combine(tmp, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.WriteAllText(dst, text, new UTF8Encoding(false));
                }
                File.WriteAllText(Path.Combine(tmp, ReportFile), r.Markdown(), new UTF8Encoding(false));
                if (Directory.Exists(r.Target)) Directory.Delete(r.Target, true);
                Directory.Move(tmp, r.Target);
                r.Written = true;
            }
            catch (Exception e)
            {
                r.Problems.Add("Writing failed: " + e.Message);
                try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
            }
            return r;
        }

        /// <summary>True when the folder holds a resource.lua that this converter wrote.</summary>
        public static bool IsOwnConversion(string dir)
        {
            var f = Path.Combine(dir, "resource.lua");
            return File.Exists(f) && File.ReadAllText(f).Contains("\n" + MarkerKey + " ");
        }

        private sealed class Plan
        {
            /// <summary>Relative path in the resource → source file.</summary>
            public readonly List<(string rel, string src)> Copies = new List<(string, string)>();
            /// <summary>Relative path in the resource → generated text.</summary>
            public readonly List<(string rel, string text)> Texts = new List<(string, string)>();
        }

        // ------------------------------------------------------------------ Legacy XML

        private static Plan PlanLegacy(ScannedMod mod, ConvertOptions o, ConvertReport r)
        {
            var plan = new Plan();
            foreach (var (rel, f) in ModScanner.ModFiles(mod))
            {
                if (rel.Equals("ModInfo.xml", StringComparison.OrdinalIgnoreCase)) continue;
                // Top-level files (readme, licence) stay next to resource.lua: the game never loads them, players never download them.
                plan.Copies.Add((rel.Contains('/') ? "game/" + rel : rel, f));
            }
            if (plan.Copies.Any(c => c.rel.Equals("resource.lua", StringComparison.OrdinalIgnoreCase) || c.rel.Equals(ReportFile, StringComparison.OrdinalIgnoreCase)))
            { r.Problems.Add("The mod has a top-level resource.lua or " + ReportFile + "; convert it by hand."); return plan; }
            r.Files = plan.Copies.Count;
            if (mod.OtherFolders.Count > 0) r.Notes.Add($"Also copied: {string.Join(", ", mod.OtherFolders.Select(d => d + "/"))} (players download all of game/).");
            plan.Texts.Add(("resource.lua", ResourceLua(mod, r, o, legacy: true)));
            return plan;
        }

        // ------------------------------------------------------------------ Lua

        private static Plan PlanLua(ScannedMod mod, ConvertOptions o, ConvertReport r)
        {
            var plan = new Plan();
            // Never code: a code mod only gets here when Day8 does its job itself (CodeModReplacements), and its DLL stays out.
            var mine = new HashSet<string>(ModScanner.ModFiles(mod).Where(x => !ModScanner.IsCodeFile(x.full) && !x.rel.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select(x => x.full), StringComparer.Ordinal);
            IEnumerable<string> Files(string dir, SearchOption o) => Directory.GetFiles(dir, "*", o).Where(mine.Contains).OrderBy(x => x, StringComparer.Ordinal);
            var assets = new StringBuilder();
            void AssetLine(string src, string dest) { assets.Append("Asset(").Append(Lua.Str(src)).Append(", ").Append(Lua.Str(dest)).Append(")\n"); r.Assets++; }

            // Folders the game itself reads from a mod (PathAbstractions: Prefabs, Worlds, Stamps) have no Lua form yet; folders
            // the XML points into with @modfolder: hold assets Asset() can only place under Resources/. Anything else (read-me
            // folders, screenshots, sources) the game never loaded.
            var used = ModfolderPaths(mod);
            foreach (var other in mod.OtherFolders)
            {
                if (other.Equals(PrefabsFolder, StringComparison.OrdinalIgnoreCase))
                {
                    // POIs, RWG tiles, parts: Prefabs/ next to the content scripts, which Day8Core copies into the generated modlet.
                    int thumbs = 0; long thumbBytes = 0;
                    foreach (var f in Files(Path.Combine(mod.Dir, other), SearchOption.AllDirectories))
                    {
                        var rel = PrefabsFolder + "/" + ModScanner.Rel(Path.Combine(mod.Dir, other), f);
                        var ext = Path.GetExtension(f).ToLowerInvariant();
                        if (PrefabThumbnails.Contains(ext)) { thumbs++; thumbBytes += new FileInfo(f).Length; continue; }
                        if (!PrefabExtensions.Contains(ext)) { r.Problems.Add($"{rel}: not a prefab file ({string.Join(" ", PrefabExtensions)}); Day8 does not take it. Use Legacy XML."); continue; }
                        plan.Copies.Add((rel, f));
                        r.PrefabFiles++;
                        r.PrefabBytes += new FileInfo(f).Length;
                    }
                    if (thumbs > 0) r.Notes.Add($"{PrefabsFolder}/: {thumbs} editor thumbnail(s) ({thumbBytes / 1048576.0:0} MB, .jpg) left out: only the game's prefab editor shows them.");
                    if (r.PrefabFiles > 0) r.Notes.Add($"{PrefabsFolder}/: {r.PrefabFiles} prefab files ({r.PrefabBytes / 1048576.0:0} MB). Players download only the distant-POI meshes (.mesh); the rest stays on the server.");
                    continue;
                }
                if (GameFolders.Contains(other, StringComparer.OrdinalIgnoreCase))
                    r.Problems.Add($"`{other}/`: the game loads {other.ToLowerInvariant()} from mods, and the Lua content API has no place for them yet. Use Legacy XML.");
                else if (used.Any(u => u.StartsWith(other + "/", StringComparison.OrdinalIgnoreCase)))
                    r.Problems.Add($"`{other}/`: the XML uses files from it (@modfolder:{other}/...), and Asset() only places files under Resources/. Use Legacy XML.");
                else r.Notes.Add($"`{other}/` left out: the game never loads it (it stays in the original mod).");
            }
            foreach (var f in Files(mod.Dir, SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(f);
                if (name.Equals("ModInfo.xml", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.Equals("resource.lua", StringComparison.OrdinalIgnoreCase) || name.Equals(ReportFile, StringComparison.OrdinalIgnoreCase)) { r.Problems.Add($"The mod has a top-level {name}; convert it by hand."); continue; }
                plan.Copies.Add((name, f));
                r.Notes.Add($"`{name}` is kept next to resource.lua (the game never loaded it).");
            }

            // Config: one content script per patch file, texts from Localization.csv.
            var cfg = Path.Combine(mod.Dir, "Config");
            var unread = 0;
            if (Directory.Exists(cfg))
            {
                foreach (var f in Files(cfg, SearchOption.AllDirectories))
                {
                    var rel = ModScanner.Rel(cfg, f);
                    var name = Path.GetFileName(f);
                    if (name.Equals("Localization.csv", StringComparison.OrdinalIgnoreCase) && !rel.Contains('/'))
                    {
                        var lua = Localization(f, r);
                        if (lua != null) plan.Texts.Add(("content/texts.lua", lua));
                        continue;
                    }
                    // The game (3.5) reads only Config/Localization.csv; Localization.txt and the like are left from older versions.
                    if (name.StartsWith("Localization", StringComparison.OrdinalIgnoreCase)) { r.Notes.Add($"Config/{rel} left out: the game reads only Config/Localization.csv."); continue; }
                    if (!name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) { r.Notes.Add($"Config/{rel} left out: the game does not read it."); continue; }
                    var file = GameFile(rel, o.GameConfigDir);
                    if (file == null)
                    {
                        unread++;
                        r.Notes.Add(rel.StartsWith("XUi/", StringComparison.OrdinalIgnoreCase)
                            ? $"Config/{rel} left out: the game reads XUi patches only from Config/XUi_InGame/, XUi_Menu/ and XUi_Common/, so it never reads this one."
                            : $"Config/{rel} left out: the game has no config file of that name, so it never read it (an optional file to rename?).");
                        continue;
                    }
                    // Every config file of the installed game can be patched (a game update's new ones too), except a few (NotPatchable).
                    if (NotPatchable.Contains(file.ToLowerInvariant()))
                    {
                        r.Problems.Add($"Config/{rel}: the Lua content API cannot patch this file yet (PatchXml does not take {file}). Use Legacy XML.");
                        continue;
                    }
                    var script = PatchFile(f, file, "Config/" + rel, r, o.GameVersion);
                    if (script != null) plan.Texts.Add(("content/" + Path.ChangeExtension(file, null).Replace('/', '_').ToLowerInvariant() + ".lua", script));
                }
            }

            // Asset bundles and other files the XML points at with #@modfolder:. They go to the same place in the generated
            // modlet, so the XML's own paths keep working.
            var res = Path.Combine(mod.Dir, "Resources");
            if (Directory.Exists(res))
                foreach (var f in Files(res, SearchOption.AllDirectories))
                {
                    var rel = "Resources/" + ModScanner.Rel(res, f);
                    var ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext == ".manifest") { r.Notes.Add($"{rel} left out (a Unity build file the game does not read)."); continue; }
                    if (!AssetExtensions.Contains(ext)) { r.Problems.Add($"{rel}: Asset() cannot copy {(ext.Length == 0 ? "files without an extension" : ext + " files")} ({string.Join(" ", AssetExtensions)}). Use Legacy XML."); continue; }
                    if (new FileInfo(f).Length > MaxAssetBytes) { r.Problems.Add($"{rel} is larger than {MaxAssetBytes >> 20} MB, the most Asset() copies. Use Legacy XML."); continue; }
                    plan.Copies.Add((rel, f));
                    AssetLine(rel, rel);
                }

            // UI atlases: the images move to icons/ (a content_scripts resource has no UIAtlases folder) and Asset puts them
            // back into the generated modlet's atlas under the same name.
            var atl = Path.Combine(mod.Dir, "UIAtlases");
            if (Directory.Exists(atl))
                foreach (var f in Files(atl, SearchOption.AllDirectories))
                {
                    var rel = ModScanner.Rel(atl, f);
                    var parts = rel.Split('/');
                    var ext = Path.GetExtension(f).ToLowerInvariant();
                    if (parts.Length != 2) { r.Problems.Add($"UIAtlases/{rel}: an atlas image must sit straight in UIAtlases/<Atlas>/. Use Legacy XML."); continue; }
                    if (!AtlasExtensions.Contains(ext)) { r.Notes.Add($"UIAtlases/{rel} left out (not an image)."); continue; }
                    if (parts[1].Length > 100) { r.Problems.Add($"UIAtlases/{rel}: the file name is too long for Asset()."); continue; }
                    var src = "icons/" + rel;
                    plan.Copies.Add((src, f));
                    AssetLine(src, "UIAtlases/" + rel);
                }
            if (assets.Length > 0) plan.Texts.Add(("content/assets.lua", assets.ToString()));
            if (r.CondDecided + r.CondLua + r.CondGame > 0)
                r.Notes.Add($"Conditionals: {r.CondDecided} give the same answer on every game from {MinGame(o)} on and are decided, {r.CondLua} became Lua checks at server start (GameVersionAtLeast / ResourceStarted), {r.CondGame} stay for the game to decide (PatchXml 'conditional')."
                            + (string.IsNullOrEmpty(o.GameVersion) ? $" The installed game's version is not known: {MinGame(o)} assumed." : ""));
            if (r.Replacement != null && r.Replacement.Options.Count > 0)
            {
                var opt = new StringBuilder("-- Day8 does the job of this mod's code itself (the code is not used):\n-- ").Append(Lua.Comment(r.Replacement.Instead)).Append('\n');
                foreach (var kv in r.Replacement.Options)
                    opt.Append("GameOption(").Append(Lua.Str(kv.Key)).Append(", ").Append(kv.Value == "true" || kv.Value == "false" || double.TryParse(kv.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? kv.Value : Lua.Str(kv.Value)).Append(")\n");
                plan.Texts.Add(("content/options.lua", opt.ToString()));
            }
            if (r.Problems.Count == 0 && plan.Texts.All(t => !t.rel.StartsWith("content/")) && r.PrefabFiles == 0)
            {
                if (unread > 0)
                {
                    r.NothingToWrite = true;
                    r.Warnings.Add($"Nothing in this mod is read by the game{(string.IsNullOrEmpty(o.GameVersion) ? "" : " " + o.GameVersion)}: it changes nothing there, so there is nothing to convert.");
                }
                else r.Problems.Add("Nothing to convert: no patches, texts or assets.");
            }
            plan.Texts.Add(("resource.lua", ResourceLua(mod, r, o, legacy: false)));
            return plan;
        }

        /// <summary>Folders the game loads from every mod by itself (PathAbstractions), besides Config, UIAtlases and Prefabs.</summary>
        private static readonly string[] GameFolders = { "Worlds", "Stamps" };
        public const string PrefabsFolder = "Prefabs";

        /// <summary>Paths the mod's XML points at in its own folder (#@modfolder:Resources/x.unity3d?y → Resources/x.unity3d).</summary>
        private static List<string> ModfolderPaths(ScannedMod mod)
        {
            var list = new List<string>();
            var cfg = Path.Combine(mod.Dir, "Config");
            if (!Directory.Exists(cfg)) return list;
            foreach (var f in Directory.GetFiles(cfg, "*.xml", SearchOption.AllDirectories))
            {
                string text;
                try { text = File.ReadAllText(f); } catch { continue; }
                foreach (Match m in Regex.Matches(text, @"@modfolder:/*([^?""'<>\s]+)")) list.Add(m.Groups[1].Value.Replace('\\', '/'));
            }
            return list;
        }

        /// <summary>major.minor of the oldest game the resource is for: the one it is converted on, else the oldest Day8 supports.</summary>
        public static string MinGame(ConvertOptions o)
        {
            var v = XmlConditions.Human(o?.GameVersion) ?? XmlConditions.OldestGame;
            return v[0] + "." + v[1];
        }

        /// <summary>Game config files PatchXml never takes (Day8Core LuaContent.NotPatchable): read before content resources are in, or never patched.</summary>
        public static readonly string[] NotPatchable = { "dmscontent.xml", "loadingscreen.xml", "music.xml", "sandbox_overrides.xml", "subtitles.xml", "toolbelt.xml", "videos.xml" };

        /// <summary>
        /// The game's own name of a mod config file (its Data/Config, or the 3.5 list): "xui_menu/Windows.xml" →
        /// "XUi_Menu/windows.xml". Null when the game has no such file, so it never reads the mod's one.
        /// </summary>
        private static string GameFile(string rel, string gameConfigDir)
        {
            IEnumerable<string> names = GameConfigFiles;
            if (!string.IsNullOrEmpty(gameConfigDir) && Directory.Exists(gameConfigDir))
                names = Directory.GetFiles(gameConfigDir, "*.xml", SearchOption.AllDirectories).Select(f => ModScanner.Rel(gameConfigDir, f));
            return names.FirstOrDefault(n => n.Equals(rel, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>One modlet patch file → PatchXml calls in the same order. Null (with problems) when any part cannot be expressed.</summary>
        private static string PatchFile(string path, string file, string shown, ConvertReport r, string gameVersion)
        {
            XDocument doc;
            try { doc = XDocument.Load(path, LoadOptions.SetLineInfo); }
            catch (Exception e) { r.Problems.Add($"{shown} is not valid XML ({e.Message}). The game would refuse it too."); return null; }
            var root = doc.Root;
            if (root == null) { r.Notes.Add($"{shown} is empty."); return null; }
            var before = r.Problems.Count;
            var sb = new StringBuilder();
            Ops(root.Nodes(), new PatchCtx { File = file, Shown = shown, R = r, GameVersion = gameVersion }, sb);
            if (r.Problems.Count > before) return null;
            return sb.Length == 0 ? null : sb.ToString();
        }

        private sealed class PatchCtx { public string File, Shown, GameVersion; public ConvertReport R; }

        /// <summary>Patch operations (and comments, and conditionals) in order, as Lua lines.</summary>
        private static void Ops(IEnumerable<XNode> nodes, PatchCtx c, StringBuilder sb)
        {
            var r = c.R;
            foreach (var node in nodes)
            {
                if (node is XComment com)
                {
                    foreach (var line in com.Value.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)) sb.Append("-- ").Append(line.Replace("--", "- -")).Append('\n');
                    continue;
                }
                if (node is XText t)
                {
                    if (!string.IsNullOrWhiteSpace(t.Value)) r.Problems.Add($"{c.Shown}: loose text in the file ('{Short(t.Value)}').");
                    continue;
                }
                if (!(node is XElement op)) continue;
                var at = $"{c.Shown} line {((IXmlLineInfo)op).LineNumber}";
                var tag = op.Name.LocalName;
                if (tag == "conditional") { Conditional(op, at, c, sb); continue; }
                if (!PatchOps.Contains(tag))
                {
                    r.Problems.Add(tag switch
                    {
                        "csv" => $"{at}: <csv> patches have no Lua form yet. Use Legacy XML.",
                        "include" => $"{at}: <include> has no Lua form. Use Legacy XML.",
                        _ => $"{at}: <{tag}> is not a patch operation the converter knows.",
                    });
                    continue;
                }
                var xpath = (string)op.Attribute("xpath");
                if (string.IsNullOrWhiteSpace(xpath)) { r.Problems.Add($"{at}: <{tag}> without an xpath."); continue; }
                xpath = xpath.Trim();
                if (!xpath.StartsWith("/")) { r.Problems.Add($"{at}: the xpath '{Short(xpath)}' does not start with /."); continue; }
                if (xpath.Length > MaxXpath) { r.Problems.Add($"{at}: the xpath is longer than {MaxXpath} characters."); continue; }
                var call = PatchCall(c.File, tag, xpath, op, at, r);
                if (call == null) continue;
                sb.Append(call).Append('\n');
                r.Patches++;
            }
        }

        /// <summary>
        /// A &lt;conditional&gt; block (the first if whose cond holds, else the else). A game version check that gives the same
        /// answer on every game the resource is for (the one it is converted on and all newer ones) is decided now; one a
        /// game update can change becomes GameVersionAtLeast() in Lua; mod_loaded() becomes ResourceStarted(); from the
        /// first branch whose condition only the game can answer (settings, events, xpath probes) the rest stays a
        /// conditional the game evaluates: PatchXml(file, 'conditional', ...).
        /// </summary>
        private static void Conditional(XElement cnd, string at, PatchCtx c, StringBuilder sb)
        {
            var r = c.R;
            if (cnd.HasAttributes) { r.Problems.Add($"{at}: a <conditional> with attributes ({string.Join(", ", cnd.Attributes().Select(a => a.Name.LocalName))}) has no Lua form. Use Legacy XML."); return; }
            var branches = new List<XElement>();
            foreach (var br in cnd.Elements())
            {
                var n = br.Name.LocalName.ToLowerInvariant();
                if (n != "if" && n != "else") { r.Problems.Add($"{at}: <{br.Name.LocalName}> in a <conditional> (only if and else)."); return; }
                if (n == "if" && string.IsNullOrWhiteSpace((string)br.Attribute("cond"))) { r.Problems.Add($"{at}: an <if> without cond."); return; }
                branches.Add(br);
                if (n == "else") break;   // the game takes the first else it meets and never looks further
            }
            string Body(XElement br) { var b = new StringBuilder(); Ops(br.Nodes(), c, b); return b.ToString(); }
            var chain = new List<(string lua, string body)>();
            string final = null;
            for (int i = 0; i < branches.Count; i++)
            {
                var br = branches[i];
                if (br.Name.LocalName.Equals("else", StringComparison.OrdinalIgnoreCase)) { final = Body(br); break; }
                var cond = (string)br.Attribute("cond");
                var res = XmlConditions.Evaluate(cond, c.GameVersion);   // for every game from the converted-on one up
                if (res.Kind == XmlConditions.Kind.False) { r.CondDecided++; continue; }
                if (res.Kind == XmlConditions.Kind.True) { r.CondDecided++; final = Body(br); break; }
                if (res.Kind == XmlConditions.Kind.Lua) { r.CondLua++; chain.Add((res.Lua, Body(br))); continue; }
                r.CondGame++;
                final = GameConditional(branches.Skip(i).ToList(), at, c);
                break;
            }
            if (chain.Count == 0) { if (final != null) sb.Append(final); return; }
            for (int i = 0; i < chain.Count; i++)
                sb.Append(i == 0 ? "if " : "elseif ").Append(chain[i].lua).Append(" then\n").Append(Indent(chain[i].body));
            if (!string.IsNullOrEmpty(final)) sb.Append("else\n").Append(Indent(final));
            sb.Append("end\n");
        }

        private static string Indent(string lua)
        {
            var sb = new StringBuilder();
            foreach (var l in lua.Split('\n')) if (l.Length > 0) sb.Append('\t').Append(l).Append('\n');
            return sb.ToString();
        }

        /// <summary>Branches the game decides itself, as PatchXml(file, 'conditional', { { 'if', cond = ..., patches }, { 'else', ... } }).</summary>
        private static string GameConditional(List<XElement> branches, string at, PatchCtx c)
        {
            var r = c.R;
            var before = r.Problems.Count;
            void CheckOps(XElement parent, int depth)
            {
                foreach (var e in parent.Elements())
                {
                    var n = e.Name.LocalName;
                    if (n == "conditional")
                    {
                        if (depth > 3 || e.HasAttributes) { r.Problems.Add($"{at}: conditionals nested this deep (or with attributes) have no Lua form. Use Legacy XML."); continue; }
                        foreach (var b in e.Elements())
                        {
                            if (b.Name.LocalName != "if" && b.Name.LocalName != "else") r.Problems.Add($"{at}: <{b.Name.LocalName}> in a <conditional> (only if and else).");
                            CheckOps(b, depth + 1);
                        }
                        continue;
                    }
                    if (!PatchOps.Contains(n)) { r.Problems.Add($"{at}: <{n}> inside a conditional the game decides has no Lua form. Use Legacy XML."); continue; }
                    if (!((string)e.Attribute("xpath") ?? "").TrimStart().StartsWith("/")) { r.Problems.Add($"{at}: <{n}> needs an xpath starting with /."); continue; }
                    r.Patches++;
                }
            }
            foreach (var br in branches) CheckOps(br, 0);
            if (r.Problems.Count > before) return null;
            var sb = new StringBuilder("PatchXml(").Append(Lua.Str(c.File)).Append(", 'conditional', {\n");
            foreach (var br in branches)
            {
                var copy = new XElement(br.Name.LocalName.ToLowerInvariant(), br.Attributes().Where(a => a.Name.LocalName == "cond"), br.Nodes().Where(n => !(n is XComment)));
                if (!Element(copy, 1, at, r, sb)) return null;
                sb.Append(",\n");
            }
            return sb.Append("})\n").ToString();
        }

        private static string PatchCall(string file, string tag, string xpath, XElement op, string at, ConvertReport r)
        {
            var head = $"PatchXml({Lua.Str(file)}, {Lua.Str(tag)}, {Lua.Str(xpath)}";
            var onAttribute = AttrXpathRx.IsMatch(xpath);
            var elements = op.Elements().ToList();
            var text = string.Concat(op.Nodes().OfType<XText>().Select(t => t.Value));
            switch (tag)
            {
                case "remove":
                    return head + ")";
                case "removeattribute":
                    // The game removes what the xpath matches (an attribute); PatchXml also wants the attribute's name.
                    var m = AttrXpathRx.Match(xpath);
                    if (!m.Success) { r.Problems.Add($"{at}: <removeattribute> whose xpath does not end in /@name."); return null; }
                    return head + ", " + Lua.Str(m.Groups[1].Value) + ")";
                case "setattribute":
                    var name = (string)op.Attribute("name");
                    if (name == null || !TagRx.IsMatch(name)) { r.Problems.Add($"{at}: <setattribute> without a usable name."); return null; }
                    if (elements.Count > 0) { r.Problems.Add($"{at}: <setattribute> with elements inside."); return null; }
                    return head + ", { name = " + Lua.Str(name) + ", value = " + Lua.Str(Checked(text.Trim(), at, r)) + " })";
                case "set":
                    if (elements.Count == 0) return head + ", " + Lua.Str(Checked(text.Trim(), at, r)) + ")";
                    if (!string.IsNullOrWhiteSpace(text)) { r.Problems.Add($"{at}: <set> with both text and elements."); return null; }
                    break;
                default:   // append, prepend, insertBefore, insertAfter
                    if (elements.Count == 0)
                    {
                        if ((tag == "append" || tag == "prepend") && onAttribute) return head + ", " + Lua.Str(Checked(text.Trim(), at, r)) + ")";
                        r.Notes.Add($"{at}: <{tag}> without elements does nothing; left out.");
                        return null;
                    }
                    break;
            }
            var sb = new StringBuilder(head).Append(", {\n");
            foreach (var e in elements)
            {
                if (!Element(e, 1, at, r, sb)) return null;
                sb.Append(",\n");
            }
            return sb.Append("})").ToString();
        }

        /// <summary>{ 'tag', attr = 'value', { 'child', ... }, 'text' }: the element form PatchXml takes.</summary>
        private static bool Element(XElement e, int depth, string at, ConvertReport r, StringBuilder sb)
        {
            if (depth > MaxDepth) { r.Problems.Add($"{at}: elements nested deeper than {MaxDepth}."); return false; }
            var tag = e.Name.LocalName;
            if (e.Name.Namespace != XNamespace.None || !TagRx.IsMatch(tag)) { r.Problems.Add($"{at}: the element name <{e.Name}> cannot be written in Lua."); return false; }
            var pad = new string('\t', depth);
            sb.Append(pad).Append("{ ").Append(Lua.Str(tag));
            foreach (var a in e.Attributes())
            {
                if (a.IsNamespaceDeclaration) continue;
                if (a.Name.Namespace != XNamespace.None || !TagRx.IsMatch(a.Name.LocalName)) { r.Problems.Add($"{at}: the attribute {a.Name} on <{tag}> cannot be written in Lua."); return false; }
                sb.Append(", ").Append(Lua.Key(a.Name.LocalName)).Append(" = ").Append(Lua.Str(Checked(a.Value, at, r)));
            }
            var kids = e.Nodes().Where(n => n is XElement || (n is XText t && !string.IsNullOrWhiteSpace(t.Value))).ToList();
            if (kids.Count == 0) { sb.Append(" }"); return true; }
            if (kids.Count == 1 && kids[0] is XText only) { sb.Append(", ").Append(Lua.Str(Checked(only.Value.Trim(), at, r))).Append(" }"); return true; }
            sb.Append(",\n");
            foreach (var k in kids)
            {
                if (k is XElement ce) { if (!Element(ce, depth + 1, at, r, sb)) return false; }
                else sb.Append(pad).Append('\t').Append(Lua.Str(Checked(((XText)k).Value.Trim(), at, r)));
                sb.Append(",\n");
            }
            sb.Append(pad).Append('}');
            return true;
        }

        private static string Checked(string v, string at, ConvertReport r)
        {
            if (v.Length > MaxValue) r.Problems.Add($"{at}: a value longer than {MaxValue} characters.");
            return v;
        }

        /// <summary>Config/Localization.csv → Text(key, { en = ..., de = ... }).</summary>
        private static string Localization(string path, ConvertReport r)
        {
            List<List<string>> rows;
            try { rows = Csv.Parse(File.ReadAllText(path)); }
            catch (Exception e) { r.Problems.Add("Config/Localization.csv cannot be read: " + e.Message); return null; }
            if (rows.Count == 0) return null;
            var header = rows[0].Select(h => h.Trim()).ToList();
            var keyCol = header.FindIndex(h => h.Equals("Key", StringComparison.OrdinalIgnoreCase));
            if (keyCol < 0) { r.Problems.Add("Config/Localization.csv has no Key column."); return null; }
            var langs = new List<(int col, string code)>();
            for (int i = 0; i < header.Count; i++)
            {
                if (Languages.TryGetValue(header[i], out var code)) langs.Add((i, code));
                else if (!CsvMeta.Contains(header[i].ToLowerInvariant()) && header[i].Length > 0)
                    r.Notes.Add($"Localization.csv: the column '{header[i]}' has no Day8 language and is left out.");
            }
            if (!langs.Any(l => l.code == "en")) { r.Problems.Add("Config/Localization.csv has no english column."); return null; }
            int Col(string n) => header.FindIndex(h => h.Equals(n, StringComparison.OrdinalIgnoreCase));
            var mainMenu = Col("UsedInMainMenu");
            var texts = new Dictionary<string, List<(string code, string text)>>(StringComparer.Ordinal);
            var order = new List<string>();
            var flagged = new List<string>();
            for (int i = 1; i < rows.Count; i++)
            {
                var row = rows[i];
                string Cell(int c) => c >= 0 && c < row.Count ? row[c] : "";
                var key = Cell(keyCol).Trim();
                if (key.Length == 0) continue;
                if (!KeyRx.IsMatch(key)) { r.Problems.Add($"Localization.csv line {i + 1}: the key '{Short(key)}' is not a name Text() takes (a letter, then letters, digits, _ . : -). Use Legacy XML."); continue; }
                var values = langs.Select(l => (l.code, text: Cell(l.col))).Where(v => v.text.Length > 0).ToList();
                if (!values.Any(v => v.code == "en")) { r.Notes.Add($"Localization.csv: '{key}' has no English text and is left out (the game would show the key)."); continue; }
                foreach (var v in values) if (v.text.Length > MaxText) r.Problems.Add($"Localization.csv: the {v.code} text of '{key}' is longer than {MaxText} characters. Use Legacy XML.");
                if (mainMenu >= 0 && Cell(mainMenu).Trim().Length > 0) flagged.Add(key);
                if (texts.ContainsKey(key)) r.Notes.Add($"Localization.csv: '{key}' is there twice; the last one is used.");
                else order.Add(key);
                texts[key] = values;
            }
            if (flagged.Count > 0) r.Notes.Add($"Localization.csv: {flagged.Count} key(s) are marked UsedInMainMenu ({string.Join(", ", flagged.Take(5))}); Text() has no such flag, so they may show as keys in the main menu.");
            var sb = new StringBuilder();
            foreach (var key in order)
            {
                var v = texts[key];
                sb.Append("Text(").Append(Lua.Str(key)).Append(", { ");
                sb.Append(string.Join(", ", v.Select(x => Lua.Key(x.code) + " = " + Lua.Str(x.text))));
                sb.Append(" })\n");
                r.Texts++;
            }
            return sb.Length == 0 ? null : sb.ToString();
        }

        // ------------------------------------------------------------------ both

        /// <summary>Warnings that hold for both ways: XML that refers to compiled code or to other mods.</summary>
        private static void ScanXmlForWarnings(ScannedMod mod, ConvertReport r)
        {
            var cfg = Path.Combine(mod.Dir, "Config");
            if (!Directory.Exists(cfg)) return;
            var code = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            var refs = new SortedSet<string>(StringComparer.Ordinal);
            var modChecks = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var f in Directory.GetFiles(cfg, "*.xml", SearchOption.AllDirectories))
            {
                string text;
                try { text = File.ReadAllText(f); } catch { continue; }
                foreach (Match m in Regex.Matches(text, @"@modfolder\(([^)]+)\):")) refs.Add(m.Groups[1].Value);
                foreach (Match m in Regex.Matches(text, @"mod_loaded\(\s*'([^']+)'\s*\)")) modChecks.Add(m.Groups[1].Value);
                XDocument doc;
                try { doc = XDocument.Parse(text); } catch { continue; }
                foreach (var a in doc.Descendants().Attributes())
                {
                    var m = CodeClassRx.Match(a.Value);
                    if (!m.Success) continue;
                    var asm = m.Groups[2].Value;
                    if (GameAssemblies.Contains(asm, StringComparer.OrdinalIgnoreCase)) continue;
                    // Only where the game takes a class name: Class properties, actions and requirements.
                    var el = a.Parent;
                    var isClass = (a.Name.LocalName == "value" && (string)el.Attribute("name") == "Class") || a.Name.LocalName == "class"
                                  || (el.Name.LocalName == "triggered_effect" && a.Name.LocalName == "action")
                                  || (el.Name.LocalName == "requirement" && a.Name.LocalName == "name");
                    if (!isClass) continue;
                    if (!code.TryGetValue(asm, out var set)) code[asm] = set = new SortedSet<string>(StringComparer.Ordinal);
                    set.Add(m.Groups[1].Value);
                }
            }
            foreach (var kv in code)
                r.Warnings.Add($"The XML uses classes from compiled code (`{kv.Key}`: {string.Join(", ", kv.Value.Take(6))}{(kv.Value.Count > 6 ? ", …" : "")}). That code comes from a DLL mod, which Day8 never loads, so those parts fail.");
            refs.RemoveWhere(x => x.Equals(mod.Name, StringComparison.Ordinal));
            if (refs.Count > 0) r.Notes.Add($"Uses files of other mods ({string.Join(", ", refs)}): convert and ensure those too, before this one.");
            if (modChecks.Count > 0) r.Notes.Add($"Checks for other mods ({string.Join(", ", modChecks)}); a converted mod counts under its resource name.");
        }

        private static readonly Dictionary<string, HashSet<string>> GameNames = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        /// <summary>Names the game itself defines in one of its config files (items, blocks, entity classes), cached per file.</summary>
        private static HashSet<string> GameDefines(string gameConfigDir, string file, string element)
        {
            var path = Path.Combine(gameConfigDir, file);
            lock (GameNames)
            {
                if (GameNames.TryGetValue(path, out var known)) return known;
                var set = new HashSet<string>(StringComparer.Ordinal);
                if (File.Exists(path))
                    using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore }))
                        while (reader.Read())
                            if (reader.NodeType == XmlNodeType.Element && reader.Name == element && reader.GetAttribute("name") is string n) set.Add(n);
                GameNames[path] = set;
                return set;
            }
        }

        /// <summary>
        /// What the mod builds on (an item or block's Extends, an entity class's extends) that neither the game nor the mod
        /// itself defines: it comes from another mod, which has to be there too (or is a DLL mod Day8 never loads).
        /// </summary>
        private static void ScanExtends(ScannedMod mod, string gameConfigDir, ConvertReport r)
        {
            if (string.IsNullOrEmpty(gameConfigDir) || !Directory.Exists(gameConfigDir)) return;
            var cfg = Path.Combine(mod.Dir, "Config");
            if (!Directory.Exists(cfg)) return;
            var kinds = new[] { ("items.xml", "item"), ("blocks.xml", "block"), ("entityclasses.xml", "entity_class") };
            var missing = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var (file, element) in kinds)
            {
                var f = Path.Combine(cfg, file);
                if (!File.Exists(f)) continue;
                XDocument doc;
                try { doc = XDocument.Load(f); } catch { continue; }
                var own = new HashSet<string>(doc.Descendants(element).Select(e => (string)e.Attribute("name")).Where(n => n != null), StringComparer.Ordinal);
                var used = doc.Descendants(element).SelectMany(e =>
                    e.Elements("property").Where(p => (string)p.Attribute("name") == "Extends").Select(p => (string)p.Attribute("value"))
                     .Concat(new[] { (string)e.Attribute("extends") })).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim());
                var game = GameDefines(gameConfigDir, file, element);
                foreach (var n in used) if (!own.Contains(n) && !game.Contains(n)) missing.Add(n);
            }
            if (missing.Count > 0)
                r.Warnings.Add($"It builds on things neither the game nor this mod defines ({string.Join(", ", missing.Take(6))}{(missing.Count > 6 ? $" and {missing.Count - 6} more" : "")}): another mod provides them. Convert and ensure that one too; if it is a DLL mod, Day8 never loads it and this mod will not work.");
        }

        private static string ResourceLua(ScannedMod mod, ConvertReport r, ConvertOptions o, bool legacy)
        {
            var sb = new StringBuilder();
            sb.Append("-- Converted by the Day8 Launcher from the mod '").Append(Lua.Comment(mod.Name)).Append("'")
              .Append(string.IsNullOrEmpty(mod.Version) ? "" : " " + Lua.Comment(mod.Version)).Append(". See ").Append(ReportFile).Append(".\n");
            sb.Append("name ").Append(Lua.Str(r.ResourceName)).Append('\n');
            sb.Append("version ").Append(Lua.Str(string.IsNullOrWhiteSpace(mod.Version) ? "1.0.0" : mod.Version)).Append('\n');
            if (!string.IsNullOrWhiteSpace(mod.Author)) sb.Append("author ").Append(Lua.Str(mod.Author)).Append('\n');
            var desc = string.IsNullOrWhiteSpace(mod.Description) ? mod.Title : mod.Description;
            if (!string.IsNullOrWhiteSpace(desc)) sb.Append("description ").Append(Lua.Str(desc)).Append('\n');
            // The game it was converted on, and every newer one: content scripts check versions at every start (GameVersionAtLeast).
            sb.Append("game_version ").Append(Lua.Str(MinGame(o) + "+")).Append('\n');
            if (legacy) sb.Append("legacy 'xml'\n");
            else sb.Append("content_scripts { 'content/*.lua' }\n");
            sb.Append(MarkerKey).Append(' ').Append(Lua.Str((mod.Name + " " + (mod.Version ?? "")).Trim())).Append('\n');
            // Credits: where the resource came from, for the launcher (custom metadata, GetResourceMetadata).
            var (license, licenseFile) = DetectLicense(mod);
            sb.Append("source_name ").Append(Lua.Str(mod.Title ?? mod.Name)).Append('\n');
            if (!string.IsNullOrWhiteSpace(mod.Version)) sb.Append("source_version ").Append(Lua.Str(mod.Version)).Append('\n');
            if (!string.IsNullOrWhiteSpace(mod.Author)) sb.Append("source_author ").Append(Lua.Str(mod.Author)).Append('\n');
            if (!string.IsNullOrWhiteSpace(mod.Website)) sb.Append("source_url ").Append(Lua.Str(mod.Website)).Append('\n');
            sb.Append("source_license ").Append(Lua.Str(license)).Append('\n');
            if (licenseFile != null) sb.Append("source_license_file ").Append(Lua.Str(licenseFile)).Append('\n');
            // Whether the author agreed to share this conversion: set by whoever asked them (granted, licence, own), never guessed.
            sb.Append("source_permission 'unknown'\n");
            sb.Append("converted_by ").Append(Lua.Str("Day8 Launcher " + typeof(LegacyConverter).Assembly.GetName().Version?.ToString(3))).Append('\n');
            sb.Append("converted_on ").Append(Lua.Str(DateTime.UtcNow.ToString("yyyy-MM-dd"))).Append('\n');
            if (license == "unknown") r.Notes.Add("No licence found in the mod: ask its author before you share this resource with others.");
            else r.Notes.Add($"Licence: {license}" + (licenseFile != null ? $" ({licenseFile}, kept next to resource.lua)." : ".") + " Check that it allows sharing a converted version.");
            return sb.ToString();
        }

        /// <summary>The mod's licence from a licence file at its top (LICENSE, LICENCE, COPYING, ...): a known name, "see FILE", or "unknown".</summary>
        public static (string license, string file) DetectLicense(ScannedMod mod)
        {
            string file = null;
            try
            {
                file = Directory.GetFiles(mod.Dir, "*", SearchOption.TopDirectoryOnly).Select(Path.GetFileName)
                    .FirstOrDefault(n => Regex.IsMatch(n, @"^(licen[cs]e|copying|unlicense)([._ -].*)?$", RegexOptions.IgnoreCase));
            }
            catch { }
            if (file == null) return ("unknown", null);
            string text;
            try { text = File.ReadAllText(Path.Combine(mod.Dir, file)); } catch { return ("see " + file, file); }
            if (text.Length > 20000) text = text.Substring(0, 20000);
            bool Has(string t) => text.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0;
            string name =
                Has("Permission is hereby granted, free of charge") || Has("MIT License") ? "MIT"
                : Has("Apache License") && Has("Version 2.0") ? "Apache-2.0"
                : Has("GNU LESSER GENERAL PUBLIC LICENSE") ? "LGPL"
                : Has("GNU AFFERO GENERAL PUBLIC LICENSE") ? "AGPL-3.0"
                : Has("GNU GENERAL PUBLIC LICENSE") && Has("Version 3") ? "GPL-3.0"
                : Has("GNU GENERAL PUBLIC LICENSE") && Has("Version 2") ? "GPL-2.0"
                : Has("Mozilla Public License") ? "MPL-2.0"
                : Has("This is free and unencumbered software") ? "Unlicense"
                : Has("Attribution-NonCommercial-ShareAlike") ? "CC-BY-NC-SA"
                : Has("Attribution-NonCommercial-NoDerivatives") || Has("Attribution-NonCommercial-NoDerivs") ? "CC-BY-NC-ND"
                : Has("Attribution-NonCommercial") ? "CC-BY-NC"
                : Has("Attribution-NoDerivatives") || Has("Attribution-NoDerivs") ? "CC-BY-ND"
                : Has("Attribution-ShareAlike") ? "CC-BY-SA"
                : Has("Creative Commons") && Has("Attribution") ? "CC-BY"
                : Has("CC0") ? "CC0"
                : null;
            return (name ?? "see " + file, file);
        }

        private static string Short(string s)
        {
            s = (s ?? "").Trim().Replace('\n', ' ').Replace('\r', ' ');
            return s.Length > 60 ? s.Substring(0, 57) + "..." : s;
        }
    }

    /// <summary>Lua source helpers for generated files.</summary>
    public static class Lua
    {
        private static readonly HashSet<string> Keywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "goto", "if", "in", "local", "nil", "not", "or",
            "repeat", "return", "then", "true", "until", "while",
        };
        private static readonly Regex Ident = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$");

        /// <summary>A Lua string literal in single quotes.</summary>
        public static string Str(string s)
        {
            var sb = new StringBuilder("'");
            foreach (var c in s ?? "")
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\'': sb.Append("\\'"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20 || c == 0x7f) sb.Append('\\').Append(((int)c).ToString("000", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('\'').ToString();
        }

        /// <summary>A table key: name = ... when it is a Lua name, ['x-y'] = ... otherwise.</summary>
        public static string Key(string k) => Ident.IsMatch(k) && !Keywords.Contains(k) ? k : "[" + Str(k) + "]";

        /// <summary>Text safe inside a -- comment line.</summary>
        public static string Comment(string s) => (s ?? "").Replace('\n', ' ').Replace('\r', ' ');
    }

    /// <summary>The CSV the game's Localization.csv uses: commas, double quotes around fields with commas, quotes or line breaks.</summary>
    public static class Csv
    {
        public static List<List<string>> Parse(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            bool quoted = false, any = false;
            if (text.Length > 0 && text[0] == '﻿') text = text.Substring(1);
            for (int i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                        else quoted = false;
                    }
                    else field.Append(c);
                    continue;
                }
                switch (c)
                {
                    case '"': quoted = true; any = true; break;
                    case ',': row.Add(field.ToString()); field.Clear(); any = true; break;
                    case '\r': break;
                    case '\n':
                        row.Add(field.ToString()); field.Clear();
                        if (any || row.Count > 1 || row[0].Length > 0) rows.Add(row);
                        row = new List<string>(); any = false;
                        break;
                    default: field.Append(c); any = true; break;
                }
            }
            if (quoted) throw new FormatException("a quoted field is never closed");
            if (any || field.Length > 0) { row.Add(field.ToString()); rows.Add(row); }
            return rows;
        }
    }
}
