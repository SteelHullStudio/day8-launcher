using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Day8.Launcher
{
    /// <summary>
    /// Code mods whose whole job Day8Core does by itself, with one of its generic game options (day8-core
    /// Content/GameOptions). Day8 never runs the mod's DLL: the Lua conversion leaves the code out and switches the option
    /// on in a content script (GameOption), and converts the rest of the mod (XML, prefabs) as usual. A mod is only
    /// recognised by its ModInfo name together with the name of its DLL, so a different mod of the same name never matches.
    /// </summary>
    public static class CodeModReplacements
    {
        public sealed class Replacement
        {
            /// <summary>ModInfo.xml Name.</summary>
            public string Name;
            /// <summary>File names of the mod's DLL(s), any one of which must be there.</summary>
            public string[] Dlls;
            /// <summary>Day8 game options that do the same: name → value. Empty: the game version it is converted for no longer needs it.</summary>
            public Dictionary<string, string> Options = new Dictionary<string, string>();
            /// <summary>What Day8 does instead, for the report.</summary>
            public string Instead;
            /// <summary>Game versions (major.minor, at least) that no longer need the mod at all; null = always needed.</summary>
            public string NotNeededFrom;
        }

        public static readonly Replacement[] All =
        {
            new Replacement
            {
                Name = "AsylumBlockTriggerFix", Dlls = new[] { "AsylumBlockTriggerFix.dll" },
                Options = { ["poiTriggerChunks"] = "true" },
                Instead = "Day8's game option poiTriggerChunks: a POI's triggers are taken from the chunks loaded when a player enters it, unloaded parts are skipped quietly.",
            },
            new Replacement
            {
                Name = "RoadShapeFix", Dlls = new[] { "RoadShapeFix.dll" },
                NotNeededFrom = "3.0",
                Instead = "Not needed from game 3.0 on: the game gives a town street tile exits only towards tiles of the same town, and every such tile is one of the town's streets (StreetTile.SetExitsToMyTownship), which is what this mod changed.",
            },
            new Replacement
            {
                Name = "Stallionsdens_RwgTileBiomeTags", Dlls = new[] { "StallionsdensRwgTileBiomeTags.dll" },
                Options = { ["rwgStreetTileBiomes"] = "true" },
                Instead = "Day8's game option rwgStreetTileBiomes: street tiles follow the biomeTags of prefab_spawn_adjust in rwgmixer.xml.",
            },
            new Replacement
            {
                Name = "Stallionsdens_DoorTriggerVolumes", Dlls = new[] { "StallionsdensDoorTriggerVolumes.dll" },
                Options = { ["poiDestroyedTriggers"] = "true" },
                Instead = "Day8's game option poiDestroyedTriggers: a door or hatch with a trigger that is destroyed fires its trigger, so the sleepers it guards wake (the mod's ImmediateSpawn mode; its PlaceDoorwayVolume mode has no Day8 form).",
            },
            new Replacement
            {
                Name = "XCP_Stay_Clear", Dlls = new[] { "StayClear.dll" },
                Options = { ["poiStayCleared"] = "true" },
                Instead = "Day8's game option poiStayCleared: a cleared sleeper volume does not fill again by itself (quests still reset POIs).",
            },
            new Replacement
            {
                Name = "xcp_DupesFix_AsylumMods", Dlls = new[] { "compodensityfix.dll" },
                // Its own log text says it keeps half the distance for the pack's POIs (names starting xcp) and a quarter for all others.
                Options = { ["rwgDuplicateDistance"] = "0.25,xcp=0.5" },
                Instead = "Day8's game option rwgDuplicateDistance '0.25,xcp=0.5': when world generation retries a POI spot, the same POI still keeps half of its DuplicateRepeatDistance from itself for the pack's own POIs (names starting xcp) and a quarter for every other POI.",
            },
        };

        /// <summary>The replacement for a code mod, or null. Every DLL of the mod must be one the replacement knows.</summary>
        public static Replacement Find(ScannedMod m)
        {
            if (m == null) return null;
            var dlls = m.AnyCodeFiles.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select(Path.GetFileName).ToList();
            var others = m.AnyCodeFiles.Where(f => !f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !ModScanner.IsJunk(f)).ToList();
            foreach (var r in All)
            {
                if (!string.Equals(r.Name, m.Name, StringComparison.Ordinal)) continue;
                if (dlls.Count == 0 || others.Count > 0) continue;
                if (dlls.All(d => r.Dlls.Contains(d, StringComparer.OrdinalIgnoreCase))) return r;
            }
            return null;
        }

        /// <summary>True when the game version the resource is made for no longer needs the mod.</summary>
        public static bool NotNeeded(Replacement r, string gameVersion)
        {
            if (r?.NotNeededFrom == null) return false;
            var want = System.Text.RegularExpressions.Regex.Match(r.NotNeededFrom, @"(\d+)\.(\d+)");
            var have = System.Text.RegularExpressions.Regex.Match(gameVersion ?? "", @"(\d+)\.(\d+)");
            if (!want.Success || !have.Success) return false;
            var a = (int.Parse(have.Groups[1].Value), int.Parse(have.Groups[2].Value));
            var b = (int.Parse(want.Groups[1].Value), int.Parse(want.Groups[2].Value));
            return a.CompareTo(b) >= 0;
        }
    }
}
