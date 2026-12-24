using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Day8.Launcher
{
    /// <summary>One resource of the site's public list. All text is from members: plain and cut.</summary>
    public sealed class DirectoryEntry
    {
        public int Id;
        public string Title, Summary, Author, Version, Category, CategoryName, KindName, Thumbnail, Page;
        public double? Rating;
        public int Ratings;
        /// <summary>The links that may be opened, in the fixed order: Nexus, CurseForge, GitHub, then the Day8 page.</summary>
        public List<(string label, string url)> Buttons = new List<(string, string)>();
    }

    public sealed class DirectoryPage
    {
        public List<DirectoryEntry> Items = new List<DirectoryEntry>();
        public int Total, Page = 1, Pages = 1;
        /// <summary>id → shown name, in the site's order.</summary>
        public List<KeyValuePair<string, string>> Categories = new List<KeyValuePair<string, string>>(), Sorts = new List<KeyValuePair<string, string>>();
        /// <summary>When the site made it (UTC); when it was kept, the time it was saved.</summary>
        public DateTime Generated;
    }

    /// <summary>
    /// The site's resources list (GET /api/v1/resources), for the Resources tab. The launcher only shows it and opens links in the
    /// browser: it downloads no resource. Links are opened only with https on the hosts below; pictures only from the site (ImageCache).
    /// </summary>
    public static class ResourceDirectory
    {
        public const string DefaultUrl = "https://day8.steelhullstudio.nl/api/v1/resources";
        public static readonly string[] LinkHosts = { "nexusmods.com", "curseforge.com", "github.com", "day8.steelhullstudio.nl" };
        private static readonly (string key, string label)[] LinkOrder = { ("nexus", "Nexus Mods"), ("curseforge", "CurseForge"), ("github", "GitHub") };
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

        /// <summary>The list on the same site as the server list (when that is set to another site).</summary>
        public static string UrlFor(string serverListUrl)
        {
            const string servers = "/api/v1/servers";
            if (!string.IsNullOrEmpty(serverListUrl) && serverListUrl.EndsWith(servers, StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(serverListUrl, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.IsLoopback))
                return serverListUrl.Substring(0, serverListUrl.Length - servers.Length) + "/api/v1/resources";
            return DefaultUrl;
        }

        /// <summary>A link the launcher opens: https, no user name or password, on one of <see cref="LinkHosts"/> (or a part of it).</summary>
        public static bool SafeLink(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || url.Length > 500 || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
            if (u.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(u.UserInfo) || !u.IsDefaultPort) return false;
            var host = u.IdnHost.ToLowerInvariant().TrimEnd('.');
            return LinkHosts.Any(h => host == h || host.EndsWith("." + h, StringComparison.Ordinal));
        }

        public static DirectoryPage Parse(string json)
        {
            var p = new DirectoryPage();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return p;
            string S(JsonElement e, string k, int max) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v)
                ? PackManifest.Plain(v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null, max) : null;
            int I(JsonElement e, string k, int def) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : def;
            p.Total = Math.Max(0, I(root, "total", 0)); p.Page = Math.Max(1, I(root, "page", 1)); p.Pages = Math.Max(p.Page, I(root, "pages", 1));
            if (root.TryGetProperty("generated", out var g) && g.ValueKind == JsonValueKind.Number && g.TryGetInt64(out var unix) && unix > 0 && unix < 32503680000)
                p.Generated = DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
            void Names(string key, List<KeyValuePair<string, string>> into)
            {
                if (!root.TryGetProperty(key, out var o) || o.ValueKind != JsonValueKind.Object) return;
                foreach (var kv in o.EnumerateObject().Take(40))
                    if (kv.Value.ValueKind == JsonValueKind.String && kv.Name.Length <= 40 && PackManifest.Plain(kv.Value.GetString(), 40) is string n) into.Add(new KeyValuePair<string, string>(kv.Name, n));
            }
            Names("categories", p.Categories); Names("sorts", p.Sorts);
            if (!root.TryGetProperty("resources", out var list) || list.ValueKind != JsonValueKind.Array) return p;
            foreach (var r in list.EnumerateArray().Take(100))
            {
                if (r.ValueKind != JsonValueKind.Object) continue;
                var e = new DirectoryEntry
                {
                    Id = I(r, "id", 0), Title = S(r, "title", 60), Summary = S(r, "summary", 160), Author = S(r, "author", 40), Version = S(r, "version", 20),
                    Category = S(r, "category", 40), CategoryName = S(r, "categoryName", 40), KindName = S(r, "kindName", 40),
                    Ratings = Math.Max(0, I(r, "ratings", 0)),
                };
                if (e.Title == null) continue;
                if (r.TryGetProperty("rating", out var rt) && rt.ValueKind == JsonValueKind.Number && rt.TryGetDouble(out var rv) && rv > 0 && rv <= 5) e.Rating = rv;
                var thumb = r.TryGetProperty("thumbnail", out var th) && th.ValueKind == JsonValueKind.String ? th.GetString() : null;
                e.Thumbnail = thumb != null && thumb.StartsWith(ImageCache.AllowedPrefix, StringComparison.Ordinal) ? thumb : null;
                if (r.TryGetProperty("links", out var links) && links.ValueKind == JsonValueKind.Object)
                    foreach (var (key, label) in LinkOrder)
                        if (links.TryGetProperty(key, out var l) && l.ValueKind == JsonValueKind.String && SafeLink(l.GetString())) e.Buttons.Add((label, l.GetString()));
                var page = r.TryGetProperty("page", out var pg) && pg.ValueKind == JsonValueKind.String ? pg.GetString() : null;
                if (SafeLink(page)) { e.Page = page; e.Buttons.Add(("Page on the Day8 site", page)); }
                p.Items.Add(e);
            }
            return p;
        }

        /// <summary>The address of one page of the list.</summary>
        public static string Query(string baseUrl, string q, string category, string sort, int page)
        {
            string E(string s) => Uri.EscapeDataString(s ?? "");
            return $"{baseUrl}?q={E((q ?? "").Trim())}&category={E(category)}&kind=&sort={E(sort)}&page={Math.Max(1, page)}";
        }

        public static string KeptFile() => Path.Combine(Day8Profile.DataDir(), "resources-list.json");

        /// <summary>
        /// One page of the list. On success the unfiltered first page is kept for when there is no connection; without a connection
        /// that kept list comes back (kept = true), or null when there is none.
        /// </summary>
        public static async Task<(DirectoryPage page, bool kept)> LoadAsync(string baseUrl, string q, string category, string sort, int page, CancellationToken ct = default, Func<string, CancellationToken, Task<string>> get = null, string keptFile = null)
        {
            keptFile ??= KeptFile();
            get ??= (u, c) => Http.GetStringAsync(u, c);
            try
            {
                var json = await get(Query(baseUrl, q, category, sort, page), ct).ConfigureAwait(false);
                var p = Parse(json);
                if (page == 1 && string.IsNullOrWhiteSpace(q) && string.IsNullOrEmpty(category) && string.IsNullOrEmpty(sort))
                    try { Directory.CreateDirectory(Path.GetDirectoryName(keptFile)); File.WriteAllText(keptFile, json); } catch { }
                return (p, false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                LauncherLog.Write("resources list: " + e.Message);
                try
                {
                    if (!File.Exists(keptFile)) return (null, false);
                    var p = Parse(File.ReadAllText(keptFile));
                    if (p.Generated == default) p.Generated = File.GetLastWriteTimeUtc(keptFile);
                    return (p, true);
                }
                catch { return (null, false); }
            }
        }
    }
}
