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

        public static List<Rule> Read(string file)
        {
            var list = new List<Rule>();
            try
            {
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return list;
                foreach (var raw in File.ReadAllLines(file))
                {
                    var l = raw.Trim();
                    if (l.Length == 0 || l.StartsWith("#")) continue;
                    var i = l.IndexOf(" after ", StringComparison.OrdinalIgnoreCase);
                    if (i <= 0) continue;
                    var r = new Rule { Later = l.Substring(0, i).Trim(), Earlier = l.Substring(i + 7).Trim() };
                    if (r.Later.Length > 0 && r.Earlier.Length > 0 && !r.Later.Equals(r.Earlier, StringComparison.OrdinalIgnoreCase)) list.Add(r);
                }
            }
            catch { }
            return list;
        }

        private static void Write(List<Rule> rules, string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
            File.WriteAllLines(file, new[] { "# Load order: each line loads a resource after another (written by the Day8 Launcher or the admin panel)." }.Concat(rules.Select(r => r.ToString())));
        }

        /// <summary>Load <paramref name="later"/> after <paramref name="earlier"/>; the opposite rule, if any, goes.</summary>
        public static void SetAfter(string later, string earlier, string file)
        {
            var rules = Read(file);
            rules.RemoveAll(r => Same(r, later, earlier) || Same(r, earlier, later));
            rules.Add(new Rule { Later = later, Earlier = earlier });
            Write(rules, file);
        }

        public static void Remove(string later, string earlier, string file)
        {
            var rules = Read(file);
            if (rules.RemoveAll(r => Same(r, later, earlier)) > 0) Write(rules, file);
        }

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
