// Shared file: day8-launcher (src/Day8.Launcher.Core/Checks) and day8-core (src/Day8Core/Checks) hold the same file.
// Change both together; the local tests of each repository compare the two copies when the other checkout is at hand.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Day8.Checks
{
    /// <summary>
    /// The crash and conflict check: after a game the logs, before a start the XML. This part decides the fixes a finding
    /// offers and folds repeats; each side (the launcher, a server's admin panel) keeps and shows the reports itself.
    /// </summary>
    public static partial class CrashCheck
    {
        /// <summary>
        /// Fills in the fixes of every finding: what can be done here. Where resources can be switched (CanSwitch) a resource
        /// can be turned off or on and loaded after another; where mods can be converted (CanConvert) a mod or a Legacy XML
        /// resource can be converted (again); Day8 itself gets "copy the report" (to send on purpose), and so does a resource
        /// nobody here can switch (a server's, seen from a player's game); a file or folder can always be opened.
        /// </summary>
        public static void PlanFixes(CheckReport report, ContentCatalog catalog)
        {
            foreach (var f in report.Findings) PlanFixes(f, catalog);
        }

        public static void PlanFixes(Finding f, ContentCatalog catalog)
        {
            var list = new List<Fix>();
            void Add(Fix x) { if (!list.Any(y => y.Kind == x.Kind && y.Target == x.Target && y.Other == x.Other && y.Path == x.Path)) list.Add(x); }
            // The fixes the check itself chose (load order, turning on what adds a missing thing) are kept apart the first
            // time, so planning again later (a saved report, after something changed) starts from them, not from fixes that
            // no longer fit.
            if (!f.Planned) { f.Suggested = f.Fixes.ToList(); f.Planned = true; }
            bool sw = catalog?.CanSwitch == true, cv = catalog?.CanConvert == true;
            foreach (var x in f.Suggested)
            {
                if (catalog != null)
                {
                    var t = catalog.Resource(x.Target);
                    if (x.Kind == FixKind.TurnOn && (!sw || t == null || t.On)) continue;
                    if (x.Kind == FixKind.TurnOff && (!sw || t == null || !t.On)) continue;
                    if (x.Kind == FixKind.LoadAfter && (!sw || t == null || catalog.Resource(x.Other) == null
                        || catalog.Rules.Any(r => r.Later.Equals(x.Target, StringComparison.OrdinalIgnoreCase) && r.Earlier.Equals(x.Other, StringComparison.OrdinalIgnoreCase)))) continue;
                    if (x.Kind == FixKind.Convert && (!cv || catalog.Entries.Any(e => e.Kind == SourceKind.Mod && e.Name.Equals(x.Target ?? "", StringComparison.OrdinalIgnoreCase) && e.HasResource))) continue;
                    if (x.Kind == FixKind.ConvertToLua && !cv) continue;
                }
                Add(x);
            }
            var me = catalog?.Find(f.Source);
            var res = me != null && me.Kind == SourceKind.Resource ? me : null;

            // A mod that is not loaded: a switched-off resource or an unconverted mod of that name.
            if (!string.IsNullOrEmpty(f.Missing) && catalog != null)
            {
                var r = catalog.Resource(f.Missing);
                if (r != null && !r.On && sw) Add(new Fix { Kind = FixKind.TurnOn, Target = r.Name, Label = $"Turn {r.Name} on" });
                var m = catalog.Entries.FirstOrDefault(e => e.Kind == SourceKind.Mod && e.Name.Equals(f.Missing, StringComparison.OrdinalIgnoreCase));
                if (m != null && !m.HasResource && cv) Add(new Fix { Kind = FixKind.Convert, Target = m.Name, Label = $"Convert your mod {m.Name}" });
            }

            if (res != null && f.SourceKind != SourceKind.Day8)
            {
                if (res.On && sw) Add(new Fix { Kind = FixKind.TurnOff, Target = res.Name, Label = $"Turn {res.Name} off" });
                // XML the game cannot read in a Legacy XML resource made from a mod still at hand: converting it to Lua says
                // exactly which part is wrong (and refuses what it cannot express), instead of the game skipping it.
                var xmlKinds = new[] { FindingKind.PatchFailed, FindingKind.PatchFileBroken, FindingKind.BadPatch, FindingKind.BrokenXml };
                if (cv && res.LegacyXml && res.Converted && xmlKinds.Contains(f.Kind) && catalog.Entries.Any(e => e.Kind == SourceKind.Mod && e.Name.Equals(res.SourceMod ?? "", StringComparison.OrdinalIgnoreCase)))
                    Add(new Fix { Kind = FixKind.ConvertToLua, Target = res.Name, Other = res.SourceMod, Label = "Convert it to Lua" });
            }
            // The other side of a conflict can be switched off too.
            var other = catalog?.Resource(f.Other);
            if (other != null && other.On && sw && IsConflict(f.Kind)) Add(new Fix { Kind = FixKind.TurnOff, Target = other.Name, Label = $"Turn {other.Name} off" });

            if (!string.IsNullOrEmpty(f.File) && File.Exists(f.File))
                Add(new Fix { Kind = FixKind.OpenFile, Path = f.File, Line = f.Line, Label = "Open the file" + (f.Line > 0 ? $" (line {f.Line})" : "") });
            else if (me?.Dir != null && Directory.Exists(me.Dir))
                Add(new Fix { Kind = FixKind.OpenFolder, Path = me.Dir, Label = "Open its folder" });

            // Nothing here to change: Day8 itself, or a resource nobody here can switch. The report can be shared on purpose.
            if (f.SourceKind == SourceKind.Day8 || (!sw && f.SourceKind == SourceKind.Resource))
                Add(new Fix { Kind = FixKind.CopyReport, Label = f.SourceKind == SourceKind.Day8 ? "Copy the report (for Day8 support)" : "Copy the report (for the server's owner)" });
            f.Fixes = list;
        }

        public static bool IsConflict(FindingKind k) => k == FindingKind.SameValue || k == FindingKind.RemovedChanged || k == FindingKind.Duplicate;

        /// <summary>
        /// Folds many findings of one kind between the same two (a mod made for another game version misses fifty targets; two
        /// mods that do the same job clash on eighteen blocks) into one finding that lists the things. Fewer than
        /// <paramref name="min"/> stay as they are.
        /// </summary>
        public static void Collapse(CheckReport r, int min = 2)
        {
            var foldable = new[] { FindingKind.SameValue, FindingKind.RemovedChanged, FindingKind.Duplicate, FindingKind.TargetMissing, FindingKind.PatchNotApplied, FindingKind.MissingReference, FindingKind.NeedsMod, FindingKind.ModReferenceMissing };
            var groups = r.Findings.Where(f => foldable.Contains(f.Kind) && f.AlsoAbout.Count == 0)
                .GroupBy(f => (f.Kind, (f.Source ?? "").ToLowerInvariant(), (f.Other ?? "").ToLowerInvariant())).Where(g => g.Count() >= min).ToList();
            foreach (var g in groups)
            {
                var list = g.OrderBy(f => f.Severity).ToList();
                var first = list[0];
                var n = list.Count;
                string title;
                switch (first.Kind)
                {
                    case FindingKind.SameValue: title = $"{first.Source} and {first.Other} change the same {n} things"; break;
                    case FindingKind.RemovedChanged: title = $"{first.Other} removes {n} things that {first.Source} adds or changes"; break;
                    case FindingKind.Duplicate: title = first.Other == "the game" ? $"{first.Source} adds {n} things the game already has" : $"{first.Source} adds {n} things that {first.Other} adds too"; break;
                    case FindingKind.MissingReference: title = $"{first.Source} uses {n} things that do not exist"; break;
                    case FindingKind.NeedsMod: title = $"{first.Source} needs {first.Other}"; break;
                    case FindingKind.ModReferenceMissing: title = string.IsNullOrEmpty(first.Source) ? $"Files of {n} mods are missing" : $"{first.Source} needs {n} mods that are not loaded"; break;
                    default: title = $"{n} changes in {first.Source} find nothing to change"; break;
                }
                var all = new Finding
                {
                    Severity = first.Severity, Kind = first.Kind, Source = first.Source, SourceKind = first.SourceKind, Other = first.Other, Missing = first.Missing,
                    File = first.File, Line = first.Line, Thing = first.Thing, Count = list.Sum(f => f.Count), Key = first.Key + "|all", Title = title,
                    Detail = first.Detail + $" The same goes for {n - 1} more: " + string.Join(", ", list.Skip(1).Select(f => f.ThingText()).Distinct().Take(12)) + (n > 13 ? ", …" : "") + ".",
                };
                all.AlsoAbout.AddRange(list.Skip(1).Select(f => f.ThingText()));
                foreach (var f in list) foreach (var l in f.Lines.Take(2)) if (all.Lines.Count < 14 && !all.Lines.Contains(l)) all.Lines.Add(l);
                foreach (var f in list)
                    foreach (var x in f.Planned ? f.Suggested : f.Fixes)
                    {
                        // One file to open is enough (the first); other fixes once each.
                        if ((x.Kind == FixKind.OpenFile || x.Kind == FixKind.OpenFolder) && all.Fixes.Any(y => y.Kind == x.Kind)) continue;
                        if (!all.Fixes.Any(y => y.Kind == x.Kind && y.Target == x.Target && y.Other == x.Other && y.Path == x.Path)) all.Fixes.Add(x);
                    }
                var at = r.Findings.IndexOf(first);
                foreach (var f in list) r.Findings.Remove(f);
                r.Findings.Insert(Math.Min(at, r.Findings.Count), all);
            }
        }
    }
}
