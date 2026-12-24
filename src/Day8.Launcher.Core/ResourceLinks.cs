using System.Collections.Generic;

namespace Day8.Launcher
{
    /// <summary>
    /// Where players get resources for their own world. The launcher never downloads a resource by itself: it says where to
    /// get one and where to put it, and the player does that. Nexus Mods comes first (downloads there support the makers);
    /// the site's resource directory second.
    /// </summary>
    public static class ResourceLinks
    {
        /// <summary>The page of a mod on Nexus Mods (7 Days to Die).</summary>
        public static string Nexus(int id) => $"https://www.nexusmods.com/7daystodie/mods/{id}";

        /// <summary>The site's directory of resources, after Nexus.</summary>
        public const string Directory = "https://day8.steelhullstudio.nl/resources/";
        /// <summary>How a resource takes part in the World generator (world_generator in resource.lua).</summary>
        public const string WorldDocs = "https://day8.steelhullstudio.nl/docs/worlds/#world-generator";

        /// <summary>The official pages on Nexus, in the order they are shown.</summary>
        public static readonly IReadOnlyList<(string Name, string What, int Id)> Official = new[]
        {
            ("Day8 Addons", "Free resources: map, minimap, doors, sitting, crops and more", 14618),
            ("Outpost Roleplay", "A roleplay game mode for Day8", 14633),
            ("Day8", "The launcher and everything about Day8", 8998),
        };
    }
}
