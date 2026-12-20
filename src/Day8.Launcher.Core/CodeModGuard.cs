using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Day8.Launcher
{
    /// <summary>A mod with code (DLL or scripts) that a start would bring into the game.</summary>
    public sealed class CodeMod
    {
        public string Name;
        /// <summary>"your Mods folder", "the game's user data Mods folder", "the server", ...</summary>
        public string Where;
        /// <summary>The code files (relative), or the server's reason.</summary>
        public List<string> Files = new List<string>();
        /// <summary>The folder on this PC; null for a server's mod (never downloaded).</summary>
        public string Dir;
        /// <summary>True when the mod sits in the game's user data Mods folder: leaving it out means starting with the Day8 profile's own user data folder.</summary>
        public bool InUserData;

        public override string ToString() => $"{Name} ({Where}: {string.Join(", ", Files.Take(3))}{(Files.Count > 3 ? ", …" : "")})";
    }

    /// <summary>
    /// Day8 never loads DLL mods (day8-core docs/SINGLEPLAYER_AND_LEGACY_MODS.md, section 2). Before every start the
    /// launcher lists the mods with code that would reach the game; the player continues without them or stops.
    /// The only code in a Day8 session is Day8Core (checked download) and the game's own 0_TFP_Harmony.
    /// </summary>
    public static class CodeModGuard
    {
        /// <summary>
        /// Code mods among the folders a start links into the Day8 profile's Mods folder, and in the game's user data Mods
        /// folder when the start uses the player's normal user data folder (pass null when it uses the Day8 profile's own).
        /// </summary>
        public static List<CodeMod> Check(IEnumerable<string> modDirsToLink, string userDataModsDir, string userDataLabel = "the game's user data Mods folder")
        {
            var list = new List<CodeMod>();
            foreach (var d in modDirsToLink ?? Enumerable.Empty<string>())
            {
                if (!Directory.Exists(d)) continue;
                var m = ModScanner.Classify(d, "linked");
                // The whole folder is linked into the game: every code file counts, also in build folders.
                if (m.Kind != ModKind.Game && m.AnyCodeFiles.Count > 0)
                    list.Add(new CodeMod { Name = m.Name, Where = "the mods for this start", Files = m.AnyCodeFiles, Dir = m.Dir });
            }
            foreach (var m in ModScanner.ScanModsFolder(userDataModsDir, "userdata"))
                if (m.AnyCodeFiles.Count > 0)
                    list.Add(new CodeMod { Name = m.Name, Where = userDataLabel, Files = m.AnyCodeFiles, Dir = m.Dir, InUserData = true });
            return list;
        }

        /// <summary>The player's own mods (the game's Mods and user data Mods) that have code; 0_TFP_Harmony and Day8Core excepted.</summary>
        public static List<CodeMod> FromPlayerMods(IEnumerable<ScannedMod> mods) =>
            (mods ?? Enumerable.Empty<ScannedMod>()).Where(m => m.Kind == ModKind.Code)
                .Select(m => new CodeMod
                {
                    Name = m.Name, Files = m.CodeFiles, Dir = m.Dir, InUserData = m.Source == "userdata",
                    Where = m.Source == "userdata" ? "the game's user data Mods folder" : "your Mods folder",
                }).ToList();

        /// <summary>
        /// A server's code mods: packs in its manifest that hold code files (never downloaded), and the mods the server
        /// left out itself for containing code (the manifest's skipped list).
        /// </summary>
        public static List<CodeMod> FromServer(ContentManifestInfo manifest)
        {
            var list = new List<CodeMod>();
            if (manifest == null) return list;
            foreach (var p in manifest.Packs)
            {
                var code = p.Files.Where(f => ModScanner.IsCodeFile(f.Path)).Select(f => f.Path).ToList();
                if (code.Count > 0) list.Add(new CodeMod { Name = p.Name, Where = "the server", Files = code });
            }
            foreach (var s in manifest.Skipped)
            {
                if (s?.Name == null || s.Reason == null || s.Name.Contains('/')) continue;   // "res/file": one file of a resource, not a mod
                if (!s.Reason.StartsWith("contains code", StringComparison.OrdinalIgnoreCase)) continue;
                if (list.Any(c => c.Name == s.Name)) continue;
                list.Add(new CodeMod { Name = s.Name, Where = "the server", Files = { s.Reason } });
            }
            return list;
        }

        /// <summary>The question, as plain text (CLI, logs).</summary>
        public static string Describe(IList<CodeMod> mods)
        {
            var lines = new List<string> { "These mods contain code (DLL). Day8 never runs DLL mods:" };
            foreach (var m in mods) lines.Add($"  - {m.Name} ({m.Where}): {string.Join(", ", m.Files.Take(4))}{(m.Files.Count > 4 ? $" and {m.Files.Count - 4} more" : "")}");
            return string.Join("\n", lines);
        }
    }
}
