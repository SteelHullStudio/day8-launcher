using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Day8.Launcher
{
    public sealed class Day8Server
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("ip")] public string Ip { get; set; }
        [JsonPropertyName("port")] public int Port { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("description")] public string Description { get; set; }
        [JsonPropertyName("tags")] public List<string> Tags { get; set; } = new List<string>();
        [JsonPropertyName("locale")] public string Locale { get; set; }
        [JsonPropertyName("players")] public int Players { get; set; }
        [JsonPropertyName("maxPlayers")] public int MaxPlayers { get; set; }
        /// <summary>The player limit a queue resource set (SetListedMaxPlayers); 0 = the game's own maximum.</summary>
        [JsonPropertyName("slots")] public int Slots { get; set; }
        /// <summary>Players held at the login by the server's resources (a queue).</summary>
        [JsonPropertyName("waiting")] public int Waiting { get; set; }
        [JsonPropertyName("world")] public string World { get; set; }
        [JsonPropertyName("gameVersion")] public string GameVersion { get; set; }
        [JsonPropertyName("day8Version")] public string Day8Version { get; set; }
        [JsonPropertyName("requireLauncher")] public bool RequireLauncher { get; set; }
        /// <summary>True when the server asks a password to join (only that there is one, never the password).</summary>
        [JsonPropertyName("password")] public bool Password { get; set; }
        /// <summary>"none" when the server switched off the game's HUD (day8_hud).</summary>
        [JsonPropertyName("hud")] public string Hud { get; set; }
        /// <summary>"none" when the server switched off the game's gameplay windows (day8_menus).</summary>
        [JsonPropertyName("menus")] public string Menus { get; set; }
        /// <summary>The server's Day8Core release channel (stable or development).</summary>
        [JsonPropertyName("channel")] public string Channel { get; set; }

        /// <summary>Game arguments that carry this server's UI choice to Day8Core.</summary>
        public List<string> UiArgs()
        {
            var a = new List<string>();
            if (Hud == "none") a.Add("-day8hud=none");
            if (Menus == "none") a.Add("-day8menus=none");
            // Day8Core compares it with its own version and warns on the loading screen when they differ.
            if (!string.IsNullOrEmpty(Day8Version)) a.Add("-day8serverversion=" + Day8Version);
            return a;
        }
        [JsonPropertyName("contentUrl")] public string ContentUrl { get; set; }
        /// <summary>The own world's folder on this PC (never from the list): its files are taken from there (LocalFiles).</summary>
        [JsonIgnore] public string LocalRoot { get; set; }
        [JsonPropertyName("contentHash")] public string ContentHash { get; set; }
        [JsonPropertyName("contentSize")] public long ContentSize { get; set; }
        [JsonPropertyName("resources")] public List<string> Resources { get; set; } = new List<string>();
        [JsonPropertyName("playerList")] public List<string> PlayerList { get; set; } = new List<string>();
        /// <summary>Who is online, from the server's heartbeat: the Day8 forum name when their Steam account is linked, else the Steam name.</summary>
        [JsonPropertyName("playersOnline")] public List<OnlinePlayer> PlayersOnline { get; set; } = new List<OnlinePlayer>();
        /// <summary>How the host wants the server shown (logo, banner, background, accent colour, links); images are copies on the Day8 site.</summary>
        [JsonPropertyName("branding")] public ServerBranding Branding { get; set; } = new ServerBranding();

        /// <summary>Filled by <see cref="ServerList.PingAll"/>: round trip of a Steam A2S query, null when it did not answer.</summary>
        [JsonIgnore] public int? PingMs { get; set; }
        [JsonIgnore] public string Address => $"{Ip}:{Port}";
    }

    public sealed class ServerBranding
    {
        [JsonPropertyName("logo")] public string Logo { get; set; }
        [JsonPropertyName("banner")] public string Banner { get; set; }
        [JsonPropertyName("background")] public string Background { get; set; }
        [JsonPropertyName("accentColor")] public string AccentColor { get; set; }
        [JsonPropertyName("links")] public Dictionary<string, string> Links { get; set; } = new Dictionary<string, string>();
    }

    /// <summary>Reads the Day8 server list and measures ping/players with Steam A2S queries.</summary>
    public static class ServerList
    {
        public const string DefaultUrl = "https://day8.steelhullstudio.nl/api/v1/servers";
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        static ServerList() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Day8Launcher/0.1");

        public static async Task<List<Day8Server>> FetchAsync(string url = null, CancellationToken ct = default)
        {
            var json = await Http.GetStringAsync(url ?? DefaultUrl, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.GetProperty("servers").Deserialize<List<Day8Server>>() ?? new List<Day8Server>();
        }

        public static async Task PingAll(IEnumerable<Day8Server> servers, int timeoutMs = 1500)
        {
            await Task.WhenAll(servers.Select(async s =>
            {
                var r = await A2s.InfoAsync(s.Ip, s.Port, timeoutMs).ConfigureAwait(false);
                if (r == null) { s.PingMs = null; return; }
                s.PingMs = r.Value.pingMs; s.Players = r.Value.players; s.MaxPlayers = s.Slots > 0 ? s.Slots : r.Value.max;
            })).ConfigureAwait(false);
        }
    }

    /// <summary>Steam A2S_INFO, the query the in-game browser uses too.</summary>
    public static class A2s
    {
        public static async Task<(int pingMs, int players, int max, string name)?> InfoAsync(string ip, int port, int timeoutMs)
        {
            try
            {
                using var udp = new UdpClient();
                udp.Connect(IPAddress.Parse(ip), port);
                var q = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x54 }.Concat(Encoding.ASCII.GetBytes("Source Engine Query\0")).ToArray();
                var sw = Stopwatch.StartNew();
                await udp.SendAsync(q, q.Length).ConfigureAwait(false);
                var d = await Receive(udp, timeoutMs).ConfigureAwait(false);
                if (d == null) return null;
                if (d.Length >= 9 && d[4] == 0x41) // challenge
                {
                    var q2 = q.Concat(d.Skip(5).Take(4)).ToArray();
                    await udp.SendAsync(q2, q2.Length).ConfigureAwait(false);
                    d = await Receive(udp, timeoutMs).ConfigureAwait(false);
                    if (d == null) return null;
                }
                var ping = (int)sw.ElapsedMilliseconds;
                if (d.Length < 6 || d[4] != 0x49) return null;
                int p = 6;
                string Str() { var e = Array.IndexOf(d, (byte)0, p); if (e < 0) e = d.Length; var v = Encoding.UTF8.GetString(d, p, e - p); p = e + 1; return v; }
                var name = Str(); Str(); Str(); Str();
                p += 2;
                if (p + 2 > d.Length) return null;
                return (ping, d[p], d[p + 1], name);
            }
            catch { return null; }
        }

        public static async Task<List<(string name, int score, int durationSec)>> PlayersAsync(string ip, int port, int timeoutMs = 1500)
        {
            try
            {
                using var udp = new UdpClient();
                udp.Connect(IPAddress.Parse(ip), port);
                var q = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x55, 0xFF, 0xFF, 0xFF, 0xFF };
                await udp.SendAsync(q, q.Length).ConfigureAwait(false);
                var d = await Receive(udp, timeoutMs).ConfigureAwait(false);
                if (d == null) return null;
                if (d.Length >= 9 && d[4] == 0x41) // challenge
                {
                    var q2 = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x55, d[5], d[6], d[7], d[8] };
                    await udp.SendAsync(q2, q2.Length).ConfigureAwait(false);
                    d = await Receive(udp, timeoutMs).ConfigureAwait(false);
                    if (d == null) return null;
                }
                if (d.Length < 6 || d[4] != 0x44) return null;
                int count = d[5];
                int p = 6;
                var list = new List<(string, int, int)>(count);
                for (int i = 0; i < count && p < d.Length; i++)
                {
                    p++; // index byte
                    var end = Array.IndexOf(d, (byte)0, p);
                    if (end < 0) break;
                    var name = Encoding.UTF8.GetString(d, p, end - p);
                    p = end + 1;
                    if (p + 8 > d.Length) break;
                    int score = BitConverter.ToInt32(d, p);
                    float dur = BitConverter.ToSingle(d, p + 4);
                    p += 8;
                    list.Add((name, score, Math.Max(0, (int)dur)));
                }
                return list;
            }
            catch { return null; }
        }

        private static async Task<byte[]> Receive(UdpClient udp, int timeoutMs)
        {
            var t = udp.ReceiveAsync();
            if (await Task.WhenAny(t, Task.Delay(timeoutMs)).ConfigureAwait(false) != t) return null;
            return t.Result.Buffer;
        }
    }

    public sealed class OnlinePlayer
    {
        [JsonPropertyName("name")] public string Name { get; set; }
        /// <summary>Play time on this server so far.</summary>
        [JsonPropertyName("seconds")] public int Seconds { get; set; }
        /// <summary>True when <see cref="Name"/> is a Day8 forum name.</summary>
        [JsonPropertyName("forum")] public bool Forum { get; set; }
    }

    public sealed class ForumNewsItem
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("title")] public string Title { get; set; }
        [JsonPropertyName("category")] public string Category { get; set; }
        [JsonPropertyName("slug")] public string Slug { get; set; }
        [JsonPropertyName("author")] public string Author { get; set; }
        [JsonPropertyName("updated")] public long Updated { get; set; }
        [JsonPropertyName("replies")] public int Replies { get; set; }
        [JsonPropertyName("excerpt")] public string Excerpt { get; set; }
        [JsonPropertyName("url")] public string Url { get; set; }
    }

    public static class ForumNews
    {
        public const string DefaultUrl = "https://day8.steelhullstudio.nl/api/v1/news";
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };

        static ForumNews() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Day8Launcher/0.6");

        public static async Task<List<ForumNewsItem>> FetchAsync(string url = null, CancellationToken ct = default)
        {
            var json = await Http.GetStringAsync(url ?? DefaultUrl, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.GetProperty("news").Deserialize<List<ForumNewsItem>>() ?? new List<ForumNewsItem>();
        }
    }
}
