using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Day8.Launcher
{
    /// <summary>
    /// The libraries .NET unpacks from the launcher's single file at its first start (~/.net/&lt;name&gt;/&lt;version&gt;, on Windows in the
    /// temp folder). .NET only looks whether they are there. After a power cut right after an update they can be there and hold
    /// nothing, and then no window opens any more. So the launcher writes them through to the disk at once, and when one is
    /// empty or cannot be loaded it takes them away and starts itself again: they are unpacked anew.
    /// </summary>
    public static class UnpackedFiles
    {
        private const string Once = "DAY8_UNPACKED_AGAIN";

        /// <summary>The folder of this copy of the launcher; null when nothing was unpacked (a development build).</summary>
        public static string Folder() => Folder((AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string ?? "").Split(Path.PathSeparator));

        public static string Folder(IEnumerable<string> searched)
        {
            foreach (var s in searched)
                try
                {
                    if (string.IsNullOrWhiteSpace(s)) continue;
                    var d = new DirectoryInfo(s.TrimEnd('/', '\\'));
                    if (d.Parent?.Parent?.Name == ".net" && d.Exists) return d.FullName;
                }
                catch { }
            return null;
        }

        /// <summary>The list of the files and their sizes, written once they are safely on the disk.</summary>
        private const string ListName = "day8-unpacked.txt";

        private static IEnumerable<FileInfo> Files(string dir) => new DirectoryInfo(dir).GetFiles().Where(f => f.Name != ListName).OrderBy(f => f.Name, StringComparer.Ordinal);
        private static string ListOf(string dir) => string.Join("\n", Files(dir).Select(f => f.Length + " " + f.Name));

        /// <summary>Puts the files on the disk now and notes their sizes.</summary>
        public static void Keep(string dir)
        {
            foreach (var f in Files(dir)) WriteThrough(f.FullName);
            var list = Path.Combine(dir, ListName);
            File.WriteAllText(list, ListOf(dir));
            WriteThrough(list);
        }

        /// <summary>
        /// Are these the files as they were unpacked? Without a list (it did not reach the disk either) only when they were
        /// written after <paramref name="since"/>: then .NET unpacked them for this very start.
        /// </summary>
        public static bool Whole(string dir, DateTime since)
        {
            var list = Path.Combine(dir, ListName);
            if (File.Exists(list)) return File.ReadAllText(list) == ListOf(dir);
            return Files(dir).All(f => f.Length > 0 && f.LastWriteTimeUtc >= since);
        }

        /// <summary>
        /// Before the first window: true when this copy must stop, because another one was started with whole files.
        /// </summary>
        public static bool Repair(string[] args)
        {
            try
            {
                var dir = Folder();
                if (dir == null) return false;
                bool again = Environment.GetEnvironmentVariable(Once) == "1";
                DateTime started; using (var p = Process.GetCurrentProcess()) started = p.StartTime.ToUniversalTime().AddSeconds(-5);
                if (!again && !Whole(dir, started)) return StartAgain(args);
                if (!File.Exists(Path.Combine(dir, ListName))) Keep(dir);
            }
            catch (Exception e) { LauncherLog.Write("unpacked files: " + e.Message); }
            return false;
        }

        /// <summary>Has the system put a new file on the disk now, so that a power cut cannot leave it empty.</summary>
        public static void WriteThrough(string file)
        {
            try { using var s = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete); s.Flush(true); } catch { }
        }

        /// <summary>After a start that failed: true when it failed on one of these files and a new copy was started.</summary>
        public static bool RepairAfter(Exception e, string[] args)
        {
            for (var x = e; x != null; x = x.InnerException)
                if (x is DllNotFoundException || x is BadImageFormatException) return StartAgain(args);
            return false;
        }

        /// <summary>Takes the files away and starts the launcher anew, once: a second failure is shown as before.</summary>
        private static bool StartAgain(string[] args)
        {
            var dir = Folder();
            if (dir == null || Environment.GetEnvironmentVariable(Once) == "1" || Environment.ProcessPath == null) return false;
            LauncherLog.Write("the unpacked files are damaged (a power cut?) and are unpacked again");
            try
            {
                foreach (var f in Directory.GetFiles(dir)) File.Delete(f);
                var psi = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false };
                foreach (var a in args) psi.ArgumentList.Add(a);
                psi.Environment[Once] = "1";
                return Process.Start(psi) != null;
            }
            catch (Exception e) { LauncherLog.Write("unpacking again failed: " + e.Message); return false; }
        }
    }
}
