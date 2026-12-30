using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Day8.Launcher
{
    public sealed class UpdateInfo
    {
        public Version Current, Latest;
        public string Url, Sha256, File;
        public bool Available => Latest != null && Current != null && Latest > Current;
    }

    /// <summary>
    /// The launcher keeps itself on the newest version of the player's channel (stable, or development).
    /// The window app runs this as a gate before its main window opens (UpdateWindow); the CLI on 'update'.
    ///
    /// 1. Download next to the launcher as .&lt;name&gt;.update and check the SHA-256 from latest.json.
    /// 2. Start that new file as a helper (--apply-update) and close. The running launcher never replaces its own
    ///    file: a .NET single-file app can still read code from its file on disk, and replacing it under a running
    ///    copy crashes that copy (Linux: SIGBUS).
    /// 3. The helper waits until the old launcher has exited, keeps the old file as &lt;name&gt;.previous, copies itself
    ///    over the launcher and starts it with --updated &lt;token&gt;. The new version writes the token once its
    ///    window is up (ConfirmStarted).
    /// 4. No token within the wait, or the new version exits first: the helper puts &lt;name&gt;.previous back and starts
    ///    it again. That exact build is remembered as failed (KnownBroken), so a broken release never loops; the
    ///    next release is installed as normal.
    /// </summary>
    public static class SelfUpdate
    {
        public const string DefaultManifestUrl = "https://day8.steelhullstudio.nl/downloads/launcher/latest.json";
        /// <summary>DAY8_UPDATE_MANIFEST overrides the address, for testing the update flow against a local copy.</summary>
        public static string ManifestUrl => Environment.GetEnvironmentVariable("DAY8_UPDATE_MANIFEST") is string s && s.Length > 0 ? s : DefaultManifestUrl;
        public const string UpdatedArg = "--updated";
        public static readonly TimeSpan StartWait = TimeSpan.FromSeconds(60);
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };

        public static string Rid => (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "win" : "linux") + "-x64";
        public static string ExePath => Environment.ProcessPath;
        public static string BackupPath => ExePath + ".previous";
        public static bool RunningFromSource => string.IsNullOrEmpty(ExePath) || ExePath.EndsWith("dotnet") || ExePath.EndsWith("dotnet.exe");

        public static Version CurrentVersion() => typeof(SelfUpdate).Assembly.GetName().Version is Version v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);

        private static string UpdateDir() { var d = Path.Combine(Day8Profile.DataDir(), "update"); Directory.CreateDirectory(d); return d; }

        /// <summary>Removes what an earlier update left behind: the previous version (once the new one started) and the old .old file.</summary>
        public static void CleanupOld()
        {
            TryDelete(ExePath + ".old");
            TryDelete(BackupPath);
            TryDelete(StagedPath);
        }

        /// <summary>stable or development; null = the player's setting.</summary>
        public static async Task<UpdateInfo> CheckAsync(string kind, Version current = null, string channel = null, CancellationToken ct = default)
        {
            channel ??= SettingsChannel();
            var url = ManifestUrl;
            using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            // latest.json: the top level is the stable release; "channels" holds one entry per channel.
            var root = doc.RootElement;
            if (root.TryGetProperty("channels", out var chs) && chs.TryGetProperty(channel, out var ch)) root = ch;
            var latest = Version.Parse(root.GetProperty("version").GetString());
            var entry = root.GetProperty("files").GetProperty($"{kind}-{Rid}");
            var file = entry.GetProperty("file").GetString();
            var sha = entry.GetProperty("sha256").GetString()?.ToLowerInvariant();
            if (string.IsNullOrEmpty(sha) || sha.Length != 64) throw new InvalidDataException("the update list has no valid checksum");
            return new UpdateInfo
            {
                Current = current ?? CurrentVersion(), Latest = latest, File = file,
                Url = new Uri(new Uri(url), file).ToString(), Sha256 = sha,
            };
        }

        public static string NormalizeChannel(string c) => string.Equals((c ?? "").Trim(), "development", StringComparison.OrdinalIgnoreCase) ? "development" : "stable";

        private static string SettingsChannel()
        {
            try { return NormalizeChannel(LauncherSettings.Load()?.UpdateChannel); } catch { return "stable"; }
        }

        // ------------------------------------------------------------------ a build that did not start

        private static string FailedFile => Path.Combine(UpdateDir(), "failed.txt");

        /// <summary>True when this exact build (version + checksum) was installed before and did not start; it is not tried again.</summary>
        public static bool KnownBroken(UpdateInfo u)
        {
            try { return File.Exists(FailedFile) && File.ReadAllText(FailedFile).Trim() == $"{u.Latest} {u.Sha256}"; } catch { return false; }
        }

        public static void MarkBroken(UpdateInfo u) { try { File.WriteAllText(FailedFile, $"{u.Latest} {u.Sha256}\n"); } catch { } }

        // ------------------------------------------------------------------ download and swap

        /// <summary>The verified new launcher waits here (next to the launcher) until the helper installs it.</summary>
        public static string StagedPath => Path.Combine(Path.GetDirectoryName(InstalledPath) ?? ".", "." + Path.GetFileName(InstalledPath) + ".update");

        /// <summary>Downloads the update next to the launcher and checks it. Null on success (then HandOverAsync), else a reason.</summary>
        public static async Task<string> DownloadAsync(UpdateInfo u, Action<double> progress = null, CancellationToken ct = default)
        {
            var exe = ExePath;
            if (RunningFromSource) return "running from source (dotnet run); nothing to update";
            var dir = Path.GetDirectoryName(exe);
            var direct = Elevation.CanWrite(exe);
            var tmp = direct ? StagedPath : Path.Combine(UpdateDir(), Path.GetFileName(exe));
            try
            {
                using (var resp = await Http.GetAsync(u.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    var total = resp.Content.Headers.ContentLength ?? 0;
                    using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    using var dst = File.Create(tmp);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buf = new byte[256 * 1024]; long done = 0; int n;
                    while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                    {
                        await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                        hash.AppendData(buf, 0, n); done += n;
                        if (total > 0) progress?.Invoke((double)done / total);
                    }
                    if (Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant() != u.Sha256)
                        throw new IOException("the download is damaged (checksum mismatch); nothing was changed");
                }
                if (!direct)
                {
                    if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) { TryDelete(tmp); return Elevation.Explain(exe, "Updating the launcher here"); }
                    NeedsElevation = true;
                    PendingFile = tmp;
                    return Elevation.Explain(exe, "Updating the launcher in this folder");
                }
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) File.SetUnixFileMode(tmp, (UnixFileMode)0b111_101_101);
                return null;
            }
            catch (UnauthorizedAccessException) { TryDelete(tmp); return $"no permission to write in {dir}"; }
            catch (OperationCanceledException) { TryDelete(tmp); return "the download took too long"; }
            catch (Exception e) { TryDelete(tmp); return e.Message; }
        }

        /// <summary>Puts newFile in place of target and keeps target as target.previous. Used here and by the elevated helper.</summary>
        public static void Swap(string newFile, string target)
        {
            var backup = target + ".previous";
            if (File.Exists(backup)) File.Delete(backup);
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                UnpackedFiles.WriteThrough(newFile);
                File.Move(target, backup);          // renaming a running exe is allowed on Windows
                try { File.Move(newFile, target); }
                catch { File.Move(backup, target); throw; }
            }
            else
            {
                UnpackedFiles.WriteThrough(newFile);
                File.Copy(target, backup);          // the backup keeps the old mode bits
                File.SetUnixFileMode(newFile, (UnixFileMode)0b111_101_101); // rwxr-xr-x
                File.Move(newFile, target, true);   // atomic; the running copy keeps its old inode
            }
        }

        /// <summary>Set when DownloadAsync stopped because the launcher's folder needs administrator rights (Windows).</summary>
        public static bool NeedsElevation { get; private set; }
        private static string PendingFile;

        /// <summary>Windows: installs the downloaded update with one administrator prompt. Null on success.</summary>
        public static string ApplyElevated()
        {
            if (PendingFile == null) return "no downloaded update";
            var err = Elevation.RunElevated("--install-update", PendingFile, ExePath);
            if (err == null) NeedsElevation = false;
            return err;
        }

        // ------------------------------------------------------------------ hand over to the new version

        /// <summary>The installed launcher file (a helper or a renamed copy may run from elsewhere).</summary>
        public static string InstalledPath => ExePath.EndsWith(".previous") ? ExePath.Substring(0, ExePath.Length - ".previous".Length) : ExePath;

        public const string ApplyArg = "--apply-update";
        public static readonly TimeSpan HelperWait = TimeSpan.FromSeconds(20);

        /// <summary>
        /// Starts the downloaded launcher as the install helper and waits until it is alive. True: this process must
        /// exit now (the helper waits for that, then installs). False: the helper did not run; nothing was changed.
        /// </summary>
        public static async Task<bool> HandOverAsync(UpdateInfo u, Action<string> log = null)
        {
            var token = NewToken();
            var alive = Path.Combine(UpdateDir(), "helper-" + token);
            TryDelete(alive);
            Process p;
            try
            {
                var psi = new ProcessStartInfo(StagedPath) { UseShellExecute = false };
                foreach (var a in new[] { ApplyArg, InstalledPath, Environment.ProcessId.ToString(), token, u.Latest.ToString(), u.Sha256 }) psi.ArgumentList.Add(a);
                p = Process.Start(psi);
            }
            catch (Exception e) { log?.Invoke("could not start the new version: " + e.Message); MarkBroken(u); TryDelete(StagedPath); return false; }
            var until = DateTime.UtcNow + HelperWait;
            while (DateTime.UtcNow < until)
            {
                if (File.Exists(alive)) { TryDelete(alive); return true; }
                if (p.HasExited) break;
                await Task.Delay(100).ConfigureAwait(false);
            }
            log?.Invoke(p.HasExited ? $"the new version stopped right away (exit code {p.ExitCode})" : "the new version did not answer");
            try { if (!p.HasExited) p.Kill(true); p.WaitForExit(5000); } catch { }
            MarkBroken(u);
            TryDelete(StagedPath);
            return false;
        }

        /// <summary>
        /// The install helper (the new version, started from the staged file by HandOverAsync). Runs before any window.
        /// Returns an exit code, or null when the arguments are a normal start.
        /// </summary>
        public static int? HandleHelper(string[] args)
        {
            if (args.Length != 6 || args[0] != ApplyArg) return null;
            string target = args[1], token = args[3], version = args[4], sha = args[5];
            int.TryParse(args[2], out var oldPid);
            if (!IsHex(token) || token.Length != 24) return 2;
            var u = new UpdateInfo { Latest = Version.TryParse(version, out var v) ? v : null, Sha256 = sha };
            void Log(string m) => LauncherLog.Write("update helper: " + m);
            try { File.WriteAllText(Path.Combine(UpdateDir(), "helper-" + token), version); } catch { return 3; }

            // 1. Wait until the old launcher has closed.
            var until = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < until && IsRunning(oldPid)) Thread.Sleep(100);
            if (IsRunning(oldPid)) { Log("the old launcher did not close; nothing changed"); StartPlain(target); return 4; }

            // 2. Keep the old version, put this one in place.
            var backup = target + ".previous";
            try
            {
                TryDelete(backup);
                File.Move(target, backup);
                File.Copy(ExePath, target, true);
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) File.SetUnixFileMode(target, (UnixFileMode)0b111_101_101);
            }
            catch (Exception e)
            {
                Log("installing failed: " + e.Message);
                Restore(target, backup, Log);
                MarkBroken(u);
                StartPlain(target);
                return 5;
            }

            // 3. Start it and wait for its window.
            var started = NewToken();
            var ok = Path.Combine(UpdateDir(), "started-" + started);
            Process p = null;
            try
            {
                var psi = new ProcessStartInfo(target) { UseShellExecute = false };
                psi.ArgumentList.Add(UpdatedArg); psi.ArgumentList.Add(started);
                p = Process.Start(psi);
                var wait = DateTime.UtcNow + StartWait;
                while (DateTime.UtcNow < wait)
                {
                    if (File.Exists(ok)) { TryDelete(ok); Log($"{version} installed and started"); return 0; }
                    if (p.HasExited) break;
                    Thread.Sleep(200);
                }
                Log(p.HasExited ? $"{version} stopped right away (exit code {p.ExitCode})" : $"{version} did not open its window within {StartWait.TotalSeconds} s");
            }
            catch (Exception e) { Log($"{version} could not be started: " + e.Message); }
            try { if (p != null && !p.HasExited) { p.Kill(true); p.WaitForExit(5000); } } catch { }

            // 4. Did not start: the previous version goes back, and runs again.
            Restore(target, backup, Log);
            MarkBroken(u);
            StartPlain(target);
            return 6;
        }

        private static void Restore(string target, string backup, Action<string> log)
        {
            try
            {
                if (!File.Exists(backup)) { log("no previous version to put back"); return; }
                TryDelete(target);
                File.Move(backup, target);
                log("previous version put back");
            }
            catch (Exception e) { log("putting the previous version back failed: " + e.Message); }
        }

        private static bool IsRunning(int pid)
        {
            if (pid <= 0) return false;
            try { using var p = Process.GetProcessById(pid); return !p.HasExited; } catch { return false; }
        }

        private static void StartPlain(string exe)
        {
            try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false }); } catch { }
        }

        private static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

        /// <summary>The new version, once its window is up: tells the helper it started. Returns the token, or null.</summary>
        public static string ConfirmStarted(string[] args)
        {
            var i = Array.IndexOf(args, UpdatedArg);
            if (i < 0 || i + 1 >= args.Length) return null;
            var token = args[i + 1];
            if (token.Length != 24 || !IsHex(token)) return null;
            try { File.WriteAllText(Path.Combine(UpdateDir(), "started-" + token), CurrentVersion().ToString()); } catch { }
            return token;
        }

        public static string[] StripUpdated(string[] args)
        {
            var list = new System.Collections.Generic.List<string>(args);
            var i = list.IndexOf(UpdatedArg);
            if (i >= 0) list.RemoveRange(i, Math.Min(2, list.Count - i));
            return list.ToArray();
        }

        public static void Restart(string[] args)
        {
            var psi = new ProcessStartInfo(InstalledPath) { UseShellExecute = false };
            foreach (var a in StripUpdated(args)) psi.ArgumentList.Add(a);
            Process.Start(psi);
        }

        private static bool IsHex(string s) { foreach (var c in s) if (!Uri.IsHexDigit(c)) return false; return true; }
        private static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }
    }
}
