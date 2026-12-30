using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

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

        /// <summary>
        /// A page of the Day8 site or a mod page on Nexus gets utm_source=launcher when it is opened from here, so the site can count
        /// which visits come from the launcher. Files, the api and every other address stay as they are.
        /// </summary>
        public static string FromLauncher(string url)
        {
            if (url == null || url.Contains("utm_source=") || !Regex.IsMatch(url,
                @"^https://(day8\.steelhullstudio\.nl(/(?!downloads/|api/|win(/|$))|$)|www\.nexusmods\.com/7daystodie/mods/\d+(?=[/?#]|$))")) return url;
            int at = url.IndexOf('#'); string page = at < 0 ? url : url.Substring(0, at), anchor = at < 0 ? "" : url.Substring(at);
            if (page.IndexOf('/', "https://".Length) < 0) page += "/";
            return page + (page.Contains('?') ? "&" : "?") + "utm_source=launcher" + anchor;
        }

        /// <summary>The site's directory of resources, after Nexus.</summary>
        public const string Directory = "https://day8.steelhullstudio.nl/resources/";
        /// <summary>How a resource takes part in the World generator (world_generator in resource.lua).</summary>
        public const string WorldDocs = "https://day8.steelhullstudio.nl/docs/worlds/#world-generator";

        /// <summary>The official pages on Nexus, in the order they are shown.</summary>
        public static readonly IReadOnlyList<(string Name, string What, int Id)> Official = new[]
        {
            ("Day8 Addons", "Free resources: map, minimap, doors, sitting, crops and more", 3126),
            ("Outpost Roleplay", "A roleplay game mode for Day8", 2717),
            ("Day8", "The launcher and everything about Day8", 956),
        };
    }
}
