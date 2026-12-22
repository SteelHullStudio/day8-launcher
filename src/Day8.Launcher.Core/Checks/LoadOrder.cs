// Shared file: day8-launcher (src/Day8.Launcher.Core/Checks) and day8-core (src/Day8Core/Checks) hold the same file.
// Change both together; the local tests of each repository compare the two copies when the other checkout is at hand.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Day8.Checks
{
    /// <summary>
    /// Load order rules: "A after B", one a line in load-order.txt next to day8.cfg (a fix the crash and conflict check
    /// offers). Day8Core loads content resources in day8.cfg's ensure order with these rules applied: a resource moves after
    /// the one it must follow, the rest keeps its place. The launcher writes them for singleplayer, the admin panel for a server.
    /// </summary>
    public static partial class LoadOrder
    {
        public const string FileName = "load-order.txt";

        public sealed class Rule
        {
            public string Later, Earlier;
            public override string ToString() => $"{Later} after {Earlier}";
        }

        /// <summary>
        /// One lock for every change of the files next to day8.cfg (day8.cfg itself in day8-core, load-order.txt), so two
        /// changes at the same moment both land.
        /// </summary>
        public static readonly object FileLock = new object();

        private const string Header = "# Load order: each line loads a resource after another (written by the Day8 Launcher or the admin panel).";

        public static List<Rule> Read(string file)
        {
            var list = new List<Rule>();
            try
            {
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return list;
                foreach (var raw in File.ReadAllLines(file))
                {
                    var r = Parse(raw);
                    if (r != null) list.Add(r);
                }
            }
            catch { }
            return list;
        }

        /// <summary>The rule on one line of the file, or null (a comment, an empty line, something else).</summary>
        private static Rule Parse(string raw)
        {
            var l = (raw ?? "").Trim();
            if (l.Length == 0 || l.StartsWith("#")) return null;
            var hash = l.IndexOf('#');   // a note behind the rule ("b after a   # why"); names never hold '#'
            if (hash > 0) l = l.Substring(0, hash).Trim();
            var i = l.IndexOf(" after ", StringComparison.OrdinalIgnoreCase);
            if (i <= 0) return null;
            var r = new Rule { Later = l.Substring(0, i).Trim(), Earlier = l.Substring(i + 7).Trim() };
            return r.Later.Length > 0 && r.Earlier.Length > 0 && !r.Later.Equals(r.Earlier, StringComparison.OrdinalIgnoreCase) ? r : null;
        }

        /// <summary>
        /// Changes the file line by line: the owner's comments, empty lines and other rules stay as they are. Under
        /// <see cref="FileLock"/>; the new text replaces the old file in one step. A file that cannot be read is not written:
        /// the answer is the reason (null when it worked).
        /// </summary>
        private static string Change(string file, Func<List<string>, bool> change)
        {
            lock (FileLock)
            {
                List<string> lines;
                try { lines = File.Exists(file) ? File.ReadAllLines(file).ToList() : new List<string> { Header }; }
                catch (Exception e) { return $"{FileName} could not be read, so it was not changed: {e.Message}"; }
                if (!change(lines)) return null;
                var tmp = file + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
                    File.WriteAllLines(tmp, lines);
                    if (File.Exists(file)) File.Replace(tmp, file, null);
                    else File.Move(tmp, file);
                    return null;
                }
                catch (Exception e) { return $"{FileName} could not be written: {e.Message}"; }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
            }
        }

        /// <summary>
        /// Load <paramref name="later"/> after <paramref name="earlier"/>; the opposite rule, if any, goes. Only those lines
        /// change. Returns null, or why the file was not changed.
        /// </summary>
        public static string SetAfter(string later, string earlier, string file) => Change(file, lines =>
        {
            var at = -1;
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var r = Parse(lines[i]);
                if (r != null && (Same(r, later, earlier) || Same(r, earlier, later))) { lines.RemoveAt(i); at = i; }
            }
            var rule = new Rule { Later = later, Earlier = earlier }.ToString();
            if (at >= 0) lines.Insert(at, rule); else lines.Add(rule);
            return true;
        });

        /// <summary>Takes the one rule out; every other line stays. Returns null, or why the file was not changed.</summary>
        public static string Remove(string later, string earlier, string file) => Change(file, lines =>
            File.Exists(file) && lines.RemoveAll(l => { var r = Parse(l); return r != null && Same(r, later, earlier); }) > 0);

        private static bool Same(Rule r, string later, string earlier) =>
            r.Later.Equals(later ?? "", StringComparison.OrdinalIgnoreCase) && r.Earlier.Equals(earlier ?? "", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The order with the rules applied: each resource after those it must follow, otherwise in its own place (a stable
        /// order). Rules about resources not in the list do nothing; rules that contradict each other give way in their order.
        /// </summary>
        public static List<string> Apply(IList<string> order, IEnumerable<Rule> rules)
        {
            var items = (order ?? new List<string>()).ToList();
            var present = new HashSet<string>(items, StringComparer.OrdinalIgnoreCase);
            var after = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rules ?? Enumerable.Empty<Rule>())
            {
                if (!present.Contains(r.Later) || !present.Contains(r.Earlier)) continue;
                if (!after.TryGetValue(r.Later, out var set)) after[r.Later] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(r.Earlier);
            }
            var result = new List<string>();
            var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var left = new List<string>(items);
            while (left.Count > 0)
            {
                // The first one (in the original order) whose earlier ones are all placed; on a loop the first one left.
                var next = left.FirstOrDefault(n => !after.TryGetValue(n, out var need) || need.All(placed.Contains)) ?? left[0];
                result.Add(next);
                placed.Add(next);
                left.Remove(next);
            }
            return result;
        }

        /// <summary>The rules that apply to a resource ("loads after X"), for the resources list.</summary>
        public static List<string> AfterOf(string name, IEnumerable<Rule> rules) =>
            (rules ?? Enumerable.Empty<Rule>()).Where(r => r.Later.Equals(name ?? "", StringComparison.OrdinalIgnoreCase)).Select(r => r.Earlier).ToList();
    }
}
