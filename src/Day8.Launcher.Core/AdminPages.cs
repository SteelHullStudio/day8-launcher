using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Day8.Launcher
{
    /// <summary>An admin page the player added under My Servers: a name and an address. Kept on this computer only.</summary>
    public sealed class AdminPage
    {
        public string Name { get; set; }
        public string Url { get; set; }
    }

    /// <summary>
    /// The admin pages under My Servers, kept per account on this computer (never sent to the site). An address is checked before it is
    /// kept: http or https, no user name or password in it, and what follows ? or # is dropped.
    /// </summary>
    public static class AdminPages
    {
        public const int MaxPages = 50;
        public const int MaxName = 60;

        /// <summary>The file for one account (by its Steam id), in the account folder only this user can read.</summary>
        public static string FileFor(string steamId, string dir = null) =>
            Path.Combine(dir ?? AccountStore.Dir(), "admin-pages-" + (steamId != null && steamId.All(char.IsAsciiDigit) && steamId.Length <= 20 ? steamId : "account") + ".json");

        /// <summary>
        /// The address as it is kept, or null with the reason in plain words. "192.168.1.20:26910" becomes "http://192.168.1.20:26910/".
        /// </summary>
        public static string Clean(string input, out string why)
        {
            why = null;
            var s = (input ?? "").Trim();
            if (s.Length == 0) { why = "Type the address of the admin page."; return null; }
            if (s.Length > 500) { why = "This address is too long."; return null; }
            if (!s.Contains("://")) s = "http://" + s;
            if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || string.IsNullOrEmpty(u.Host)) { why = "This is not a web address."; return null; }
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) { why = "Only http:// and https:// addresses can be added."; return null; }
            if (!string.IsNullOrEmpty(u.UserInfo)) { why = "Leave the user name and password out of the address: you log in on the page itself."; return null; }
            if (u.Host.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) { why = "This is not a web address."; return null; }
            var b = new UriBuilder(u) { Query = "", Fragment = "" };
            return b.Uri.GetLeftPart(UriPartial.Path);
        }

        /// <summary>
        /// A private address: this computer, the home or office network, or a VPN (10.x, 172.16-31.x, 192.168.x, 100.64-127.x, fd00::, …),
        /// or a name such as server.lan. Plain http to anything else goes over the internet without encryption.
        /// </summary>
        public static bool IsPrivate(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
            var host = u.Host.Trim('[', ']');
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
            if (!IPAddress.TryParse(host, out var ip))
            {
                var h = host.ToLowerInvariant();
                return !h.Contains('.') || h.EndsWith(".lan") || h.EndsWith(".local") || h.EndsWith(".home.arpa") || h.EndsWith(".internal") || h.EndsWith(".localhost");
            }
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (IPAddress.IsLoopback(ip)) return true;
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = ip.GetAddressBytes();
                return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || (b[0] == 169 && b[1] == 254);
            }
            var v6 = ip.GetAddressBytes();
            return (v6[0] & 0xfe) == 0xfc || ip.IsIPv6LinkLocal;
        }

        /// <summary>Shown under an address: plain http over the internet is not encrypted.</summary>
        public static string Note(string url) =>
            url != null && url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !IsPrivate(url)
                ? "Not encrypted: your password for this page goes over the internet as plain text. Use https:// if the server offers it."
                : null;

        public static string CleanName(string name, string url)
        {
            var n = PackManifest.Plain(name, MaxName);
            if (!string.IsNullOrWhiteSpace(n)) return n.Trim();
            return Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Authority : "Admin page";
        }

        public static List<AdminPage> Load(string steamId, string dir = null)
        {
            try
            {
                var file = FileFor(steamId, dir);
                if (!File.Exists(file) || new FileInfo(file).Length > 256 * 1024) return new List<AdminPage>();
                var list = JsonSerializer.Deserialize<List<AdminPage>>(File.ReadAllText(file)) ?? new List<AdminPage>();
                var r = new List<AdminPage>();
                foreach (var p in list.Take(MaxPages))
                {
                    var url = Clean(p?.Url, out _);
                    if (url != null) r.Add(new AdminPage { Name = CleanName(p.Name, url), Url = url });
                }
                return r;
            }
            catch { return new List<AdminPage>(); }
        }

        public static void Save(string steamId, IEnumerable<AdminPage> pages, string dir = null)
        {
            dir ??= AccountStore.Dir();
            Directory.CreateDirectory(dir);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var file = FileFor(steamId, dir);
            var tmp = file + ".new";
            var opts = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var f = new FileStream(tmp, opts))
                JsonSerializer.Serialize(f, pages.Take(MaxPages).Select(p => new AdminPage { Name = p.Name, Url = p.Url }).ToList(), new JsonSerializerOptions { WriteIndented = true });
            File.Move(tmp, file, true);
        }

        /// <summary>Moves the page at <paramref name="index"/> one place up (-1) or down (+1).</summary>
        public static bool Move(List<AdminPage> pages, int index, int by)
        {
            var to = index + by;
            if (index < 0 || index >= pages.Count || to < 0 || to >= pages.Count) return false;
            (pages[index], pages[to]) = (pages[to], pages[index]);
            return true;
        }

        private static readonly HttpClient Probe = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(4) })
        { Timeout = TimeSpan.FromSeconds(6) };

        /// <summary>
        /// Whether the page answers at all (any HTTP answer counts, a login page too, and an https page whose certificate this computer
        /// does not trust: the server is there). Sends nothing but a plain GET: no cookies, no name, no password, and the answer is not read.
        /// </summary>
        public static async Task<bool> AnswersAsync(string url, CancellationToken ct = default)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                using var r = await Probe.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                return true;
            }
            catch (HttpRequestException e) when (e.InnerException is System.Security.Authentication.AuthenticationException) { return true; }
            catch { return false; }
        }

        /// <summary>The address the admin page of an own server has when it uses its default port (the game port + 10).</summary>
        public static string DefaultFor(OwnServer s) =>
            s?.Ip != null && s.Port > 0 && s.Port + 10 <= 65535 ? $"http://{(s.Ip.Contains(':') ? "[" + s.Ip + "]" : s.Ip)}:{s.Port + 10}/" : null;
    }
}
