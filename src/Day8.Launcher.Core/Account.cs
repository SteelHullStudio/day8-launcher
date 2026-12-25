using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Day8.Launcher
{
    /// <summary>The signed-in account, as GET /api/v1/launcher/me says.</summary>
    public sealed class AccountInfo
    {
        public string Name, Picture, SteamId;
    }

    /// <summary>A server on the account's own server keys (GET /api/v1/launcher/servers).</summary>
    public sealed class OwnServer
    {
        public string Id, Label, Name, Ip, Day8Version, GameVersion;
        public int Port, Players, MaxPlayers;
        public bool Online, Listed;
        public DateTime LastSeen;
        public string Address => Online && !string.IsNullOrEmpty(Ip) && Port > 0 ? $"{Ip}:{Port}" : null;
    }

    /// <summary>
    /// The token of the signed-in account, in a file of its own that only this user can read (on Windows also encrypted for this user
    /// with DPAPI). Never in launcher.json, the log or a bug report.
    /// </summary>
    public static class AccountStore
    {
        public static string Dir() => Path.Combine(Day8Profile.DataDir(), "account");
        public static string TokenFile(string dir = null) => Path.Combine(dir ?? Dir(), "session");

        public static void Save(string token, string dir = null)
        {
            dir ??= Dir();
            Directory.CreateDirectory(dir);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var file = TokenFile(dir);
            var tmp = file + ".new";
            var bytes = Encoding.UTF8.GetBytes(token);
            if (OperatingSystem.IsWindows()) bytes = Dpapi(bytes, true);
            // made with only the owner's read and write from the first moment (no window where others could read it)
            var opts = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var f = new FileStream(tmp, opts)) f.Write(bytes);
            File.Move(tmp, file, true);
        }

        public static string Load(string dir = null)
        {
            try
            {
                var file = TokenFile(dir);
                if (!File.Exists(file)) return null;
                var bytes = File.ReadAllBytes(file);
                if (OperatingSystem.IsWindows()) bytes = Dpapi(bytes, false);
                var t = Encoding.UTF8.GetString(bytes).Trim();
                return t.StartsWith(AccountClient.TokenPrefix, StringComparison.Ordinal) && t.Length < 200 ? t : null;
            }
            catch { return null; }
        }

        /// <summary>Signing out forgets the token and the kept name; admin pages stay (they are per account).</summary>
        public static void Clear(string dir = null)
        {
            try { File.Delete(TokenFile(dir)); } catch { }
            try { File.Delete(MeFile(dir)); } catch { }
        }

        public static string MeFile(string dir = null) => Path.Combine(dir ?? Dir(), "account.json");

        /// <summary>Name, picture and Steam id from the last time the site answered, so the launcher shows them without a connection.</summary>
        public static void SaveMe(AccountInfo me, string dir = null)
        {
            try
            {
                dir ??= Dir();
                Directory.CreateDirectory(dir);
                var json = JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = me.Name, ["picture"] = me.Picture, ["steamId"] = me.SteamId });
                var opts = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
                if (!OperatingSystem.IsWindows()) opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                var tmp = MeFile(dir) + ".new";
                using (var f = new FileStream(tmp, opts)) f.Write(Encoding.UTF8.GetBytes(json));
                File.Move(tmp, MeFile(dir), true);
            }
            catch { }
        }

        public static AccountInfo LoadMe(string dir = null)
        {
            try
            {
                var f = MeFile(dir);
                if (!File.Exists(f) || new FileInfo(f).Length > 8192) return null;
                using var d = JsonDocument.Parse(File.ReadAllText(f));
                return AccountClient.ParseMe(d.RootElement);
            }
            catch { return null; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Blob { public int Size; public IntPtr Data; }
        [DllImport("crypt32.dll", SetLastError = true)]
        private static extern bool CryptProtectData(ref Blob input, string desc, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob output);
        [DllImport("crypt32.dll", SetLastError = true)]
        private static extern bool CryptUnprotectData(ref Blob input, IntPtr desc, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob output);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr h);

        /// <summary>DPAPI for the current user (Windows): only this Windows user on this PC can read it back.</summary>
        private static byte[] Dpapi(byte[] data, bool protect)
        {
            var input = new Blob { Size = data.Length, Data = Marshal.AllocHGlobal(Math.Max(1, data.Length)) };
            var output = new Blob();
            try
            {
                Marshal.Copy(data, 0, input.Data, data.Length);
                const int uiForbidden = 0x1;
                var ok = protect ? CryptProtectData(ref input, "Day8 Launcher", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, uiForbidden, ref output)
                                 : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, uiForbidden, ref output);
                if (!ok) throw new CryptographicException("DPAPI " + Marshal.GetLastWin32Error());
                var r = new byte[output.Size];
                Marshal.Copy(output.Data, r, 0, output.Size);
                return r;
            }
            finally
            {
                Marshal.FreeHGlobal(input.Data);
                if (output.Data != IntPtr.Zero) LocalFree(output.Data);
            }
        }
    }

    /// <summary>
    /// Signing in through the browser (day8-core docs/research/launcher-account.md): a secret on this PC, a listener on 127.0.0.1 for five
    /// minutes, the site's page in the normal browser, and the code that comes back swapped for a token. Nothing is typed over, so a link
    /// someone else sends cannot sign anyone in.
    /// </summary>
    public static class AccountClient
    {
        public const string TokenPrefix = "d8lt_";
        public const string DefaultSite = "https://day8.steelhullstudio.nl";
        public static readonly TimeSpan Wait = TimeSpan.FromMinutes(5);
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        /// <summary>The site of the server list (when that is set to another one), else the Day8 site.</summary>
        public static string SiteBase(string serverListUrl)
        {
            const string servers = "/api/v1/servers";
            if (!string.IsNullOrEmpty(serverListUrl) && serverListUrl.EndsWith(servers, StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(serverListUrl, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.IsLoopback))
                return serverListUrl.Substring(0, serverListUrl.Length - servers.Length);
            return DefaultSite;
        }

        public static string B64u(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        public static string Challenge(string secret) => B64u(SHA256.HashData(Encoding.ASCII.GetBytes(secret)));
        public static string DeviceName() => "Day8 Launcher on " + (OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux");

        /// <summary>The page the browser opens.</summary>
        public static string SignInUrl(string site, string challenge, int port, string state) =>
            $"{site}/account/launcher/?challenge={challenge}&port={port}&state={state}";

        /// <summary>
        /// Signs in: opens the browser (through <paramref name="open"/>) and waits up to five minutes for the site to send it back here.
        /// Returns the token (also saved), or null when cancelled or the time ran out. Throws with a plain message when the site refuses.
        /// </summary>
        public static async Task<string> SignInAsync(string site, Action<string> open, CancellationToken ct, string storeDir = null,
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send = null)
        {
            var secret = B64u(RandomNumberGenerator.GetBytes(32));
            var state = B64u(RandomNumberGenerator.GetBytes(16));
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                open(SignInUrl(site, Challenge(secret), port, state));
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(Wait);
                string code;
                try { code = await WaitForCode(listener, state, timeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return null; }
                var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["code"] = code, ["verifier"] = secret, ["port"] = port, ["state"] = state, ["name"] = DeviceName() });
                var req = new HttpRequestMessage(HttpMethod.Post, site + "/api/v1/launcher/token") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                using var resp = await (send ?? Http.SendAsync)(req, ct).ConfigureAwait(false);
                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                string token = null;
                try { using var d = JsonDocument.Parse(json); if (d.RootElement.TryGetProperty("token", out var t) && t.ValueKind == JsonValueKind.String) token = t.GetString(); } catch { }
                if (!resp.IsSuccessStatusCode || token == null || !token.StartsWith(TokenPrefix, StringComparison.Ordinal))
                    throw new InvalidOperationException("The site did not accept this sign-in. Press Sign in again.");
                AccountStore.Save(token, storeDir);
                return token;
            }
            finally { listener.Stop(); }
        }

        /// <summary>
        /// Waits for the browser's GET /?code=…&amp;state=… on the listener. A request with another state, or without a code, gets a plain
        /// page and the wait goes on (a stray request cannot end it).
        /// </summary>
        public static async Task<string> WaitForCode(TcpListener listener, string state, CancellationToken ct)
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                client.ReceiveTimeout = 5000;
                using var stream = client.GetStream();
                var line = await ReadRequestLine(stream, ct).ConfigureAwait(false);
                var (code, gotState) = ParseCallback(line);
                bool ok = code != null && gotState != null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(gotState), Encoding.ASCII.GetBytes(state));
                var page = ok ? "<h1>Signed in</h1><p>The Day8 Launcher is signed in. You can close this tab.</p>"
                              : "<h1>Day8 Launcher</h1><p>This is not the sign-in the launcher waits for. Go back to the launcher.</p>";
                var html = "<!doctype html><meta charset=utf-8><title>Day8 Launcher</title><body style=\"font-family:sans-serif;background:#120e0c;color:#f5ebe2;padding:40px\">" + page + "</body>";
                var bytes = Encoding.UTF8.GetBytes(html);
                var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {(ok ? "200 OK" : "400 Bad Request")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n");
                try { await stream.WriteAsync(head, ct).ConfigureAwait(false); await stream.WriteAsync(bytes, ct).ConfigureAwait(false); } catch { }
                if (ok) return code;
            }
        }

        private static async Task<string> ReadRequestLine(NetworkStream s, CancellationToken ct)
        {
            var buf = new byte[1];
            var sb = new StringBuilder();
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
            t.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                while (sb.Length < 2048 && await s.ReadAsync(buf, t.Token).ConfigureAwait(false) == 1)
                {
                    if (buf[0] == '\n') break;
                    if (buf[0] != '\r') sb.Append((char)buf[0]);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            return sb.ToString();
        }

        /// <summary>code and state from "GET /?code=…&amp;state=… HTTP/1.1"; nulls for anything else.</summary>
        public static (string code, string state) ParseCallback(string requestLine)
        {
            var parts = (requestLine ?? "").Split(' ');
            if (parts.Length < 2 || parts[0] != "GET" || !parts[1].StartsWith("/?", StringComparison.Ordinal)) return (null, null);
            string code = null, state = null;
            foreach (var kv in parts[1].Substring(2).Split('&'))
            {
                var i = kv.IndexOf('=');
                if (i <= 0) continue;
                var v = Uri.UnescapeDataString(kv.Substring(i + 1));
                if (v.Length > 200 || v.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))) continue;
                if (kv.StartsWith("code=")) code = v; else if (kv.StartsWith("state=")) state = v;
            }
            return (code, state);
        }

        private static HttpRequestMessage Authed(HttpMethod m, string url, string token)
        {
            var r = new HttpRequestMessage(m, url);
            r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return r;
        }

        /// <summary>Thrown when the site says the token no longer works (signed out on the site, 90 days unused, banned).</summary>
        public sealed class SignedOutException : Exception { public SignedOutException() : base("Signed out") { } }

        private static async Task<JsonDocument> Get(string url, string token, CancellationToken ct, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        {
            using var resp = await (send ?? Http.SendAsync)(Authed(HttpMethod.Get, url, token), ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new SignedOutException();
            resp.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }

        private static string Str(JsonElement e, string k, int max) =>
            e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? PackManifest.Plain(v.GetString(), max) : null;
        private static int Int(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? Math.Max(0, n) : 0;
        private static bool Bool(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;

        public static AccountInfo ParseMe(JsonElement r) => new AccountInfo
        {
            Name = Str(r, "name", 40) ?? "Player",
            Picture = Str(r, "picture", 500) is string p && p.StartsWith("https://", StringComparison.Ordinal) ? p : null,
            SteamId = Str(r, "steamId", 20) is string s && s.Length == 17 && s.All(char.IsAsciiDigit) ? s : null,
        };

        public static List<OwnServer> ParseServers(JsonElement r)
        {
            var list = new List<OwnServer>();
            if (!r.TryGetProperty("servers", out var a) || a.ValueKind != JsonValueKind.Array) return list;
            foreach (var s in a.EnumerateArray().Take(50))
            {
                if (s.ValueKind != JsonValueKind.Object) continue;
                var ip = Str(s, "ip", 64);
                var o = new OwnServer
                {
                    Id = Str(s, "id", 40), Label = Str(s, "label", 60), Name = Str(s, "name", 80), Day8Version = Str(s, "day8Version", 20), GameVersion = Str(s, "gameVersion", 20),
                    Ip = ip != null && IPAddress.TryParse(ip, out _) ? ip : null, Port = Int(s, "port"), Players = Int(s, "players"), MaxPlayers = Int(s, "maxPlayers"),
                    Online = Bool(s, "online"), Listed = Bool(s, "listed"),
                };
                if (o.Port > 65535) o.Port = 0;
                var seen = Int(s, "lastSeen");
                if (seen > 0) o.LastSeen = DateTimeOffset.FromUnixTimeSeconds(seen).UtcDateTime;
                list.Add(o);
            }
            return list;
        }

        public static async Task<AccountInfo> MeAsync(string site, string token, CancellationToken ct = default, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send = null)
        {
            using var d = await Get(site + "/api/v1/launcher/me", token, ct, send).ConfigureAwait(false);
            return ParseMe(d.RootElement);
        }

        /// <summary>
        /// Whether the list of own servers is asked again: never asked, or more than a minute ago. A failed try counts as asked, so a
        /// launcher without a connection does not keep asking.
        /// </summary>
        public static bool ServersStale(DateTime lastAsked, DateTime now) => lastAsked == default || now - lastAsked > TimeSpan.FromMinutes(1);

        public static async Task<List<OwnServer>> ServersAsync(string site, string token, CancellationToken ct = default, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send = null)
        {
            using var d = await Get(site + "/api/v1/launcher/servers", token, ct, send).ConfigureAwait(false);
            return ParseServers(d.RootElement);
        }

        /// <summary>Signs out on the site (best effort) and forgets the token on this PC either way.</summary>
        public static async Task SignOutAsync(string site, string token, string storeDir = null, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send = null)
        {
            try { using var r = await (send ?? Http.SendAsync)(Authed(HttpMethod.Post, site + "/api/v1/launcher/signout", token), CancellationToken.None).ConfigureAwait(false); } catch { }
            AccountStore.Clear(storeDir);
        }
    }
}
