using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Day8.Launcher
{
    /// <summary>
    /// Server images (logos, banners) from the Day8 site, kept on disk so the list shows them at once next time.
    /// Only https addresses on the Day8 site are loaded; the site checked and copied them from the host.
    /// </summary>
    public static class ImageCache
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        private static readonly ConcurrentDictionary<string, Task<byte[]>> Pending = new ConcurrentDictionary<string, Task<byte[]>>();
        public const string AllowedPrefix = "https://day8.steelhullstudio.nl/media/";

        public static string Dir() => Path.Combine(Day8Profile.DataDir(), "images");

        /// <summary>Pictures come only from the Day8 site's media, or (an account picture) over https from a Steel Hull Studio address.</summary>
        public static bool Allowed(string url)
        {
            if (string.IsNullOrEmpty(url) || url.Length > 500) return false;
            if (url.StartsWith(AllowedPrefix, StringComparison.Ordinal)) return true;
            return Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(u.UserInfo) && u.IsDefaultPort
                && (u.Host.Equals("steelhullstudio.nl", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".steelhullstudio.nl", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The image's bytes (from disk, else downloaded), or null.</summary>
        public static Task<byte[]> GetAsync(string url)
        {
            if (!Allowed(url)) return Task.FromResult<byte[]>(null);
            return Pending.GetOrAdd(url, Load);
        }

        /// <summary>The image as a file on disk (downloaded first when needed), for the game's loading screen; null when not available.</summary>
        public static async Task<string> FileAsync(string url)
        {
            if (await GetAsync(url) == null) return null;
            var file = FileFor(url);
            return File.Exists(file) ? file : null;
        }

        private static string FileFor(string url)
        {
            var ext = Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant();
            if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".webp") ext = "";
            return Path.Combine(Dir(), Hash(url) + ext);
        }

        private static async Task<byte[]> Load(string url)
        {
            var file = FileFor(url);
            try { if (File.Exists(file)) return await File.ReadAllBytesAsync(file); } catch { }
            try
            {
                var bytes = await Http.GetByteArrayAsync(url);
                if (bytes.Length == 0 || bytes.Length > 4 * 1024 * 1024) return null;
                Directory.CreateDirectory(Dir());
                await File.WriteAllBytesAsync(file, bytes);
                return bytes;
            }
            catch (Exception e)
            {
                LauncherLog.Write($"image {url}: {e.Message}");
                Pending.TryRemove(url, out _);
                return null;
            }
        }

        private static string Hash(string s)
        {
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Substring(0, 32).ToLowerInvariant();
        }
    }
}
