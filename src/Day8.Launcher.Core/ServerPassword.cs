using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Day8.Launcher
{
    /// <summary>
    /// A server's password, asked for in the launcher before anything is downloaded or started. The launcher checks it with
    /// the server's content server (Day8Core 0.7.209+): GET /day8/password gives a nonce, and the proof is
    /// HMAC-SHA256(key = password, message = nonce), so the password itself never travels. The game gets it in a file it
    /// reads once and deletes (-day8passwordfile; never on the command line), and connects with it at once.
    /// </summary>
    public static class ServerPassword
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

        public enum Result
        {
            /// <summary>The server accepted it (or has no password at all).</summary>
            Right,
            /// <summary>The server refused it.</summary>
            Wrong,
            /// <summary>Too many tries from this address: wait a minute.</summary>
            TooMany,
            /// <summary>The server cannot check it here (an older Day8Core, or not reachable): the game checks it when it connects.</summary>
            Unknown,
        }

        /// <summary>HMAC-SHA256 of the nonce with the password as the key, lower-case hex (as Day8Core's ContentServer.PasswordProof).</summary>
        public static string Proof(string password, string nonce)
        {
            using var h = new HMACSHA256(Encoding.UTF8.GetBytes(password ?? ""));
            return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(nonce ?? ""))).ToLowerInvariant();
        }

        /// <summary>Checks a password with the server whose content is at <paramref name="contentUrl"/> (the folder of manifest.json).</summary>
        public static async Task<(Result result, string detail)> CheckAsync(string contentUrl, string password, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(contentUrl)) return (Result.Unknown, "the server has no content address");
            var baseUrl = contentUrl.EndsWith("/") ? contentUrl : contentUrl + "/";
            try
            {
                using var first = await Http.GetAsync(baseUrl + "password", ct).ConfigureAwait(false);
                if (first.StatusCode == HttpStatusCode.NotFound) return (Result.Unknown, "this server's Day8Core cannot check passwords yet");
                if (!first.IsSuccessStatusCode) return (Result.Unknown, $"the server answered {(int)first.StatusCode}");
                using var doc = JsonDocument.Parse(await first.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                if (doc.RootElement.TryGetProperty("password", out var has) && has.ValueKind == JsonValueKind.False) return (Result.Right, "the server has no password");
                if (!doc.RootElement.TryGetProperty("nonce", out var n) || n.GetString() is not string nonce || nonce.Length == 0 || !nonce.All(Uri.IsHexDigit))
                    return (Result.Unknown, "the server's answer had no nonce");
                using var second = await Http.GetAsync($"{baseUrl}password?nonce={nonce}&proof={Proof(password, nonce)}", ct).ConfigureAwait(false);
                switch (second.StatusCode)
                {
                    case HttpStatusCode.OK: return (Result.Right, "accepted");
                    case HttpStatusCode.Forbidden: return (Result.Wrong, "refused");
                    case (HttpStatusCode)429: return (Result.TooMany, "too many tries");
                    default: return (Result.Unknown, $"the server answered {(int)second.StatusCode}");
                }
            }
            catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested))
            {
                return (Result.Unknown, e.Message);
            }
        }

        /// <summary>The file name in a server's folder the game reads the password from (and deletes).</summary>
        public const string FileName = "join-password.txt";

        /// <summary>Writes the password for the game (only this user can read it on Linux) and returns the file's path.</summary>
        public static string WriteForGame(string serverDir, string password)
        {
            Directory.CreateDirectory(serverDir);
            var path = Path.Combine(serverDir, FileName);
            File.WriteAllText(path, password ?? "");
            if (!OperatingSystem.IsWindows())
                try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            return path;
        }

        /// <summary>Password files a game never read (a start that failed) go after 10 minutes, at the launcher's next start.</summary>
        public static int CleanUp(string serversDir, DateTime nowUtc)
        {
            var n = 0;
            if (!Directory.Exists(serversDir)) return 0;
            foreach (var f in Directory.GetFiles(serversDir, FileName, SearchOption.AllDirectories))
                try { if (nowUtc - File.GetLastWriteTimeUtc(f) > TimeSpan.FromMinutes(10)) { File.Delete(f); n++; } } catch { }
            return n;
        }
    }
}
