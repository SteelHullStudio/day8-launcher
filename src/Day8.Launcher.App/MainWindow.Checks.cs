using System;
using Day8.Checks;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Day8.Launcher.App
{
    /// <summary>
    /// The crash and conflict check on the Singleplayer page (day8 docs/DAY8_PLAN.md section 3): after a game the logs say
    /// what went wrong and which mod or resource caused it; before a start the resources' XML is compared. Every finding has
    /// fixes the player can pick (turn off, turn on, load after, convert, open the file). Nothing is sent anywhere; the
    /// player can copy the report to share it on purpose.
    /// </summary>
    public sealed partial class MainWindow
    {
        private static readonly IBrush CrashColor = Brush.Parse("#ff6b5a");
        private static readonly IBrush NoteColor = Brush.Parse("#d8c27a");
        private StackPanel _conflictsHost;
        private CheckReport _conflicts;
        private string _conflictsKey;
        private int _conflictsRun;
        private readonly object _conflictsLock = new object();

        // ---------------------------------------------------------------- what is checked

        /// <summary>The resources the singleplayer server ensures, in load order (the player's load order rules applied).</summary>
        private static List<string> SoloOrder() => LoadOrder.Apply(LocalServer.EnsureList(), LoadOrder.Read());

        private static string GameConfigDir(GameInstall g) => g?.GameDir != null ? Path.Combine(g.GameDir, "Data", "Config") : null;

        /// <summary>
        /// The conflict check of the singleplayer resources that are on. The result is kept while nothing changed (the
        /// resources, their files, on/off, the load order), so building the page again does not read everything again.
        /// </summary>
        private CheckReport SoloConflicts(GameInstall g, bool force = false)
        {
            var order = SoloOrder();
            var key = ConflictsKey(g, order);
            lock (_conflictsLock)
                if (!force && _conflicts != null && key == _conflictsKey) return _conflicts;
            var sw = Stopwatch.StartNew();
            var catalog = ContentCatalog.ForSingleplayer(g, order);
            var r = ConflictCheck.Run(catalog, order, GameConfigDir(g), XmlConditions.Human(GameVersion.MajorMinor(g)));
            LauncherLog.Write($"conflict check: {r.Sources} resource(s), {r.Summary()}, {r.Unsure} unsure, {sw.ElapsedMilliseconds} ms");
            lock (_conflictsLock) { _conflicts = r; _conflictsKey = key; }
            return r;
        }

        /// <summary>What the conflict check depends on: the load order, on/off, the rules, and when each resource's files last changed.</summary>
        private static string ConflictsKey(GameInstall g, List<string> order)
        {
            var parts = new List<string> { g?.GameDir ?? "", string.Join(",", order), string.Join(";", LoadOrder.Read()) };
            try
            {
                foreach (var (name, dir, on, _) in LocalServer.Resources())
                {
                    var newest = DateTime.MinValue;
                    var n = 0;
                    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        var t = File.GetLastWriteTimeUtc(f);
                        if (t > newest) newest = t;
                        if (++n > 20000) break;
                    }
                    parts.Add($"{name}:{on}:{newest.Ticks}:{n}");
                }
            }
            catch { parts.Add(Guid.NewGuid().ToString()); }
            return string.Join("|", parts);
        }

        // ---------------------------------------------------------------- the page

        /// <summary>The report of the last game, while the player has not closed it: crashes and problems with their fixes.</summary>
        private Control LastGameCard()
        {
            var r = CrashCheck.LoadLast();
            if (r == null || (!r.Crashed && r.Findings.All(f => f.Severity == Severity.Info))) return null;
            // The fixes as things are now (a resource switched off since is not offered again).
            try { CrashCheck.PlanFixes(r, r.What == "singleplayer" ? ContentCatalog.ForSingleplayer(_game ?? new GameInstall(), SoloOrder()) : new ContentCatalog()); }
            catch (Exception e) { LauncherLog.Write("crash check: planning fixes failed: " + e.Message); }
            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var title = new StackPanel { Spacing = 2 };
            title.Children.Add(new TextBlock
            {
                Text = r.Crashed ? "7 Days to Die crashed in your last game" : r.HasProblems ? "Your last game had problems" : "Your last game had warnings",
                FontSize = 18, FontWeight = FontWeight.SemiBold, FontFamily = Heading, Foreground = r.Crashed ? CrashColor : Fg, TextWrapping = TextWrapping.Wrap,
            });
            var what = r.What == "server" ? "on " + (string.IsNullOrEmpty(r.ServerName) ? "a server" : r.ServerName) : r.What == "singleplayer" ? "singleplayer" + (string.IsNullOrEmpty(r.ServerName) ? "" : $" ({r.ServerName})") : r.What;
            title.Children.Add(new TextBlock { Text = $"{what}  ·  played {Ago(r.GameStarted ?? r.Checked)}  ·  {r.Summary()}", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            head.Children.Add(title);
            var close = new Button { Content = "Close", VerticalAlignment = VerticalAlignment.Top };
            ToolTip.SetTip(close, "Hide this report (the game's log stays where it is)");
            close.Click += (_, __) => { CrashCheck.DismissLast(); Navigate("solo"); };
            Grid.SetColumn(close, 1); head.Children.Add(close);
            var body = new StackPanel { Spacing = 10, Children = { head, ReportView(r, 5) } };
            body.Children.Add(ReportFooter(r));
            return Card(body, accentEdge: true);
        }

        /// <summary>The conflict check's place on the page: filled in the background.</summary>
        private Control ConflictsSection()
        {
            _conflictsHost = new StackPanel { Spacing = 10 };
            RefreshConflicts();
            return Card(_conflictsHost);
        }

        /// <summary>Checks again (in the background) and shows the result; an older run that ends later is ignored.</summary>
        private void RefreshConflicts(bool force = false)
        {
            var host = _conflictsHost;
            if (host == null) return;
            var run = ++_conflictsRun;
            host.Children.Clear();
            host.Children.Add(new TextBlock { Text = "Comparing the XML of your resources…", Foreground = Muted });
            var g = _game ?? new GameInstall();
            Task.Run(() => SoloConflicts(g, force)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                if (run != _conflictsRun || host != _conflictsHost) return;
                host.Children.Clear();
                if (t.IsFaulted)
                {
                    LauncherLog.Write("conflict check failed: " + t.Exception?.GetBaseException());
                    host.Children.Add(new TextBlock { Text = "The check could not run: " + t.Exception?.GetBaseException().Message, Foreground = Warn, TextWrapping = TextWrapping.Wrap });
                    return;
                }
                FillConflicts(host, t.Result);
            }));
        }

        private void FillConflicts(StackPanel host, CheckReport r)
        {
            var shown = r.Findings.Where(f => f.Severity <= Severity.Warning).ToList();
            var line = r.Sources == 0
                ? "No resources with game content are on, so there is nothing to compare."
                : shown.Count == 0
                    ? $"No conflicts between the {r.Sources} resource(s) with game content that are on."
                    : $"{r.Sources} resource(s) compared: {r.Summary()}.";
            if (r.Unsure > 0) line += $" {r.Unsure} change(s) depend on things only the game knows and were not checked.";
            host.Children.Add(new TextBlock { Text = line, Foreground = shown.Count == 0 ? Good : Fg, TextWrapping = TextWrapping.Wrap });
            if (shown.Count > 0) host.Children.Add(ReportView(r, 6));
            var again = new Button { Content = "Check again" };
            ToolTip.SetTip(again, "Compare the resources again (after you changed a file yourself)");
            again.Click += (_, __) => RefreshConflicts(force: true);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { again } };
            if (shown.Count > 0)
            {
                var copy = new Button { Content = "Copy report" };
                ToolTip.SetTip(copy, "Copy the findings as text, to share them on purpose (nothing is sent by itself)");
                copy.Click += async (_, __) => await CopyReport(r);
                row.Children.Add(copy);
            }
            host.Children.Add(row);
        }

        /// <summary>Findings per mod or resource, the worst first, with their fixes and the lines that prove them.</summary>
        private Control ReportView(CheckReport r, int perGroup)
        {
            var list = new StackPanel { Spacing = 12 };
            var groups = r.Groups().Select(g => { g.Findings = g.Findings.Where(f => f.Severity <= Severity.Warning || g.Findings.All(x => x.Severity == Severity.Info)).ToList(); return g; })
                .Where(g => g.Findings.Count > 0).ToList();
            foreach (var g in groups.Take(12))
            {
                var box = new StackPanel { Spacing = 8 };
                box.Children.Add(new TextBlock { Text = CheckReport.GroupTitle(g), FontWeight = FontWeight.SemiBold, FontSize = 15, Foreground = Fg });
                foreach (var f in g.Findings.Take(perGroup)) box.Children.Add(FindingView(f, r));
                if (g.Findings.Count > perGroup)
                    box.Children.Add(new TextBlock { Text = $"…and {g.Findings.Count - perGroup} more (Copy report shows all).", Foreground = Muted, FontSize = 12 });
                list.Children.Add(new Border { Child = box, Background = Panel, Padding = new Thickness(12, 10), BorderBrush = Line, BorderThickness = new Thickness(1) });
            }
            if (groups.Count > 12) list.Children.Add(new TextBlock { Text = $"…and {groups.Count - 12} more mods or resources (Copy report shows all).", Foreground = Muted, FontSize = 12 });
            var notes = r.Findings.Count(f => f.Severity == Severity.Info);
            if (notes > 0 && groups.Count > 0) list.Children.Add(new TextBlock { Text = $"{notes} smaller note(s) are only in the copied report.", Foreground = Muted, FontSize = 12 });
            return list;
        }

        private Control FindingView(Finding f, CheckReport r)
        {
            var color = f.Severity == Severity.Crash ? CrashColor : f.Severity == Severity.Error ? Warn : f.Severity == Severity.Warning ? NoteColor : Muted;
            var label = f.Severity == Severity.Crash ? "CRASH" : f.Severity == Severity.Error ? "PROBLEM" : f.Severity == Severity.Warning ? "WARNING" : "NOTE";
            var v = new StackPanel { Spacing = 4 };
            var head = new WrapPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new Border
            {
                BorderBrush = color, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(6, 1), Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = label, FontSize = 10, FontWeight = FontWeight.SemiBold, Foreground = color },
            });
            head.Children.Add(new TextBlock { Text = f.Title + (f.Count > 1 && f.AlsoAbout.Count == 0 ? $"  ({f.Count}×)" : ""), Foreground = Fg, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            v.Children.Add(head);
            if (!string.IsNullOrEmpty(f.Detail))
                v.Children.Add(new TextBlock { Text = f.Detail, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left });
            if (f.Fixes.Count > 0)
            {
                var fixes = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
                foreach (var x in f.Fixes)
                {
                    // A TextBlock, not a string: a string's first "_" (resource names have them) would be taken as a keyboard shortcut marker.
                    var b = new Button { Content = new TextBlock { Text = x.Label, FontSize = 12 }, Padding = new Thickness(10, 3), Margin = new Thickness(0, 0, 6, 4) };
                    ToolTip.SetTip(b, FixTip(x));
                    var fix = x;
                    b.Click += async (_, __) => await ApplyFix(fix, r, b);
                    fixes.Children.Add(b);
                }
                v.Children.Add(fixes);
            }
            if (f.Lines.Count > 0)
            {
                // The proof, folded away: a small link-like button, then the lines as they are in the log or the file.
                var lines = new TextBox { Text = string.Join("\n", f.Lines), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace"), FontSize = 11, MaxHeight = 160, IsVisible = false };
                var show = new Button
                {
                    Content = "Show the lines that prove it", FontSize = 11, Foreground = Muted, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    Padding = new Thickness(0, 2), HorizontalAlignment = HorizontalAlignment.Left,
                };
                show.Click += (_, __) =>
                {
                    lines.IsVisible = !lines.IsVisible;
                    show.Content = lines.IsVisible ? "Hide the lines" : "Show the lines that prove it";
                };
                v.Children.Add(show);
                v.Children.Add(lines);
            }
            return v;
        }

        private static string FixTip(Fix x) => x.Kind switch
        {
            FixKind.TurnOff => $"Switch {x.Target} off for singleplayer (it stays in the resources folder; switch it on again under Resources)",
            FixKind.TurnOn => $"Switch {x.Target} on for singleplayer",
            FixKind.LoadAfter => $"From the next start {x.Target} loads after {x.Other}; undo it under Resources",
            FixKind.Convert => $"Convert your mod {x.Target} to a Day8 resource (Lua)",
            FixKind.ConvertToLua => $"Convert the mod {x.Other} again, to Lua: Day8 then reports each change it cannot make, at every start",
            FixKind.OpenFile => x.Path + (x.Line > 0 ? $" (line {x.Line})" : ""),
            FixKind.OpenFolder => x.Path,
            FixKind.CopyReport => "Copy the report as text, to send it on purpose (nothing is sent by itself)",
            _ => x.Label,
        };

        private Control ReportFooter(CheckReport r)
        {
            var row = new WrapPanel { Orientation = Orientation.Horizontal };
            var copy = new Button { Content = "Copy report", Margin = new Thickness(0, 0, 8, 6) };
            ToolTip.SetTip(copy, "Copy the findings as text, to share them on purpose (nothing is sent by itself)");
            copy.Click += async (_, __) => await CopyReport(r);
            row.Children.Add(copy);
            var log = r.Logs.FirstOrDefault(l => File.Exists(l));
            if (log != null)
            {
                var open = new Button { Content = "Open the game's log", Margin = new Thickness(0, 0, 8, 6) };
                ToolTip.SetTip(open, log);
                open.Click += (_, __) => OpenPath(log);
                row.Children.Add(open);
            }
            var panel = new StackPanel { Spacing = 4, Children = { row } };
            if (r.OtherErrors > 0)
                panel.Children.Add(new TextBlock { Text = $"{r.OtherErrors} other error line(s) in the log came from the game itself, not from a mod or resource.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            return panel;
        }

        // ---------------------------------------------------------------- fixes

        private async Task ApplyFix(Fix x, CheckReport r, Button b)
        {
            try
            {
                switch (x.Kind)
                {
                    case FixKind.TurnOff:
                    case FixKind.TurnOn:
                        LocalServer.SetResourceOn(x.Target, x.Kind == FixKind.TurnOn);
                        Done(b, x.Kind == FixKind.TurnOn ? $"{x.Target} is on" : $"{x.Target} is off");
                        SetStatus(x.Kind == FixKind.TurnOn ? $"{x.Target} is switched on for singleplayer." : $"{x.Target} is switched off for singleplayer; switch it on again under Resources.");
                        LauncherLog.Write($"crash check fix: {x.Kind} {x.Target}");
                        AfterFix();
                        break;
                    case FixKind.LoadAfter:
                        var orderErr = LoadOrder.SetAfter(x.Target, x.Other);
                        if (orderErr != null) { SetStatus(orderErr, warn: true); LauncherLog.Write("crash check fix failed: " + orderErr); break; }
                        Done(b, $"{x.Target} loads after {x.Other}");
                        SetStatus($"From the next start {x.Target} loads after {x.Other}.");
                        LauncherLog.Write($"crash check fix: {x.Target} after {x.Other}");
                        AfterFix();
                        break;
                    case FixKind.Convert:
                    case FixKind.ConvertToLua:
                    {
                        var name = x.Kind == FixKind.Convert ? x.Target : x.Other;
                        var g = _game ?? new GameInstall();
                        var mod = await Task.Run(() => ModScanner.PlayerMods(g).Concat(_addedMods).FirstOrDefault(m => m.Kind == ModKind.Xml && m.Name.Equals(name ?? "", StringComparison.OrdinalIgnoreCase)));
                        if (mod == null) { SetStatus($"The mod {name} is not in your game's Mods folders any more.", warn: true); return; }
                        await ConvertMod(mod, ConvertMode.Lua);
                        break;
                    }
                    case FixKind.OpenFile:
                    case FixKind.OpenFolder:
                        OpenPath(x.Path);
                        if (x.Line > 0) SetStatus($"Opened {Path.GetFileName(x.Path)}: look at line {x.Line}.");
                        break;
                    case FixKind.CopyReport:
                        await CopyReport(r);
                        break;
                }
            }
            catch (Exception e) { SetStatus("That did not work: " + e.Message, warn: true); LauncherLog.Write("crash check fix failed: " + e); }
        }

        private static void Done(Button b, string text)
        {
            if (b == null) return;
            b.Content = new TextBlock { Text = "✓ " + text, FontSize = 12 };
            b.IsEnabled = false;
        }

        /// <summary>After a fix that changes what loads: the resources list and the conflict check show the new state.</summary>
        private void AfterFix()
        {
            // The page shows the new state (a dialog over it stays open); its conflict check runs again.
            if (_view == "solo") Navigate("solo");
        }

        private async Task CopyReport(CheckReport r)
        {
            try
            {
                if (Clipboard != null) await Clipboard.SetTextAsync(r.Text("Day8 Launcher " + SelfUpdate.CurrentVersion()));
                SetStatus("Report copied: paste it where you want to share it. Nothing was sent anywhere.");
            }
            catch (Exception e) { SetStatus("Could not copy the report: " + e.Message, warn: true); }
        }

        /// <summary>Opens a file with the program the system uses for it, or a folder.</summary>
        private static void OpenPath(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return;
                if (GameInstall.IsWindows) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                else Process.Start(new ProcessStartInfo("xdg-open", path) { UseShellExecute = false });
            }
            catch (Exception e) { LauncherLog.Write("open " + path + ": " + e.Message); }
        }

        // ---------------------------------------------------------------- before a start

        /// <summary>
        /// Before a singleplayer start: problems that would break the game (XML the game refuses, something nothing adds) are
        /// asked about once; warnings stay on the page. True: start; false: stop.
        /// </summary>
        private async Task<bool> CheckBeforeStart(GameInstall g)
        {
            CheckReport r;
            try { r = await Task.Run(() => SoloConflicts(g)); }
            catch (Exception e) { LauncherLog.Write("conflict check before start failed: " + e.Message); return true; }
            var seen = CrashCheck.Acknowledged();
            var blocking = r.Findings.Where(f => f.Severity <= Severity.Error && !seen.Contains(f.Key ?? CheckReport.MakeKey(f))).ToList();
            if (blocking.Count == 0) return true;
            var tcs = new TaskCompletionSource<bool>();
            var body = new StackPanel { Spacing = 10 };
            body.Children.Add(new TextBlock { Text = "Your resources have problems", FontSize = 22, FontWeight = FontWeight.Bold, FontFamily = Heading, Foreground = Fg });
            body.Children.Add(new TextBlock
            {
                Text = "The game would stop loading its config or skip whole files with these. Fix them first (the fixes are on the Singleplayer page), or start anyway.",
                Foreground = Muted, TextWrapping = TextWrapping.Wrap,
            });
            foreach (var f in blocking.Take(6))
                body.Children.Add(new StackPanel
                {
                    Spacing = 1,
                    Children =
                    {
                        new TextBlock { Text = (string.IsNullOrEmpty(f.Source) ? "" : f.Source + ": ") + f.Title, Foreground = Fg, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = f.Detail, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                    },
                });
            if (blocking.Count > 6) body.Children.Add(new TextBlock { Text = $"…and {blocking.Count - 6} more.", Foreground = Muted });
            LauncherLog.Write("conflict check before start: " + string.Join(" | ", blocking.Select(f => f.Source + ": " + f.Title)));
            ShowDialog(body, Warn,
                ("Show the fixes", false, () => { tcs.TrySetResult(false); Navigate("solo"); }),
                ("Start anyway", true, () => { CrashCheck.Acknowledge(blocking); tcs.TrySetResult(true); }));
            return await tcs.Task;
        }

        // ---------------------------------------------------------------- after a game

        /// <summary>Reads the logs of the game that just ended and keeps the report; a crash or a config that failed to load also opens it.</summary>
        private async Task CheckAfterGame(CrashCheck.Session s)
        {
            if (s == null) return;
            try
            {
                var g = _game ?? await Task.Run(() => _settings.Detect());
                var report = await Task.Run(() =>
                {
                    ContentCatalog catalog;
                    if (s.What == "singleplayer") catalog = ContentCatalog.ForSingleplayer(g, SoloOrder());
                    else
                    {
                        // A server: the player's own mods came along unless "Day8 mods only" is on; the server's resources are its owner's.
                        catalog = new ContentCatalog();
                        foreach (var m in ModScanner.ScanModsFolder(g.GameDir != null ? Path.Combine(g.GameDir, "Mods") : null, "game").Where(m => m.Kind == ModKind.Xml))
                            catalog.Entries.Add(new ContentCatalog.Entry { Name = m.Name, Dir = m.Dir, Kind = SourceKind.Mod, On = !_settings.Day8ModsOnly, LegacyXml = true });
                    }
                    return GameLogs.CheckGame(g, s, catalog, ended: true);
                });
                CrashCheck.MarkChecked(s);
                if (report == null) { LauncherLog.Write("crash check: no log of the last game was found"); return; }
                LauncherLog.Write($"crash check after the game: {report.Summary()} ({string.Join(", ", report.Logs)})");
                if (!report.Crashed && report.Findings.All(f => f.Severity == Severity.Info)) { CrashCheck.DismissLast(); return; }
                CrashCheck.SaveLast(report);
                Dispatcher.UIThread.Post(() =>
                {
                    SetStatus("Your last game: " + report.Summary() + ". The Singleplayer page shows what to do.", warn: report.HasProblems);
                    if (report.Crashed || report.Findings.Any(f => f.Kind == FindingKind.XmlLoadFailed)) ShowGameReport(report);
                    else if (_view == "solo") Navigate("solo");
                });
            }
            catch (Exception e) { LauncherLog.Write("crash check after the game failed: " + e); }
        }

        /// <summary>The report as a dialog right after a crash: what happened, who caused it, the fixes.</summary>
        private void ShowGameReport(CheckReport r)
        {
            var body = new StackPanel { Spacing = 10 };
            body.Children.Add(new TextBlock
            {
                Text = r.Crashed ? "7 Days to Die crashed" : "Your game could not load its config",
                FontSize = 22, FontWeight = FontWeight.Bold, FontFamily = Heading, Foreground = r.Crashed ? CrashColor : Fg,
            });
            body.Children.Add(new TextBlock
            {
                Text = "The launcher read the game's log on this PC. Below is what it found, per mod or resource, with what you can do. Nothing was sent anywhere.",
                Foreground = Muted, TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(ReportView(r, 3));
            body.Children.Add(ReportFooter(r));
            ShowDialog(body, r.Crashed ? CrashColor : Warn, ("Close", true, () => Navigate(_view)));
        }

        /// <summary>
        /// Once the game has ended (the launcher still open), its log is checked. <paramref name="what"/>: only a game of that
        /// kind ("server"); null: any (the launcher was closed while it ran, so no other watch is running).
        /// </summary>
        private async Task WatchGameEnd(string what = null)
        {
            try
            {
                await Task.Delay(10000);
                while (GameStarter.GameProcesses().Any()) await Task.Delay(5000);
                await Task.Delay(2000);
                var s = CrashCheck.PendingSession();
                if (s != null && (what == null || s.What == what)) await CheckAfterGame(s);
            }
            catch (Exception e) { LauncherLog.Write("game watch: " + e.Message); }
        }

        /// <summary>At the launcher's start: a game the launcher started before it was closed is checked now (or when it ends).</summary>
        private async Task CheckPendingGame()
        {
            var s = CrashCheck.PendingSession();
            if (s == null || DateTime.UtcNow - s.Started > TimeSpan.FromDays(3)) return;
            if (await Task.Run(() => GameStarter.GameProcesses().Any())) { _ = WatchGameEnd(); return; }
            await CheckAfterGame(s);
        }

        // ---------------------------------------------------------------- samples (--screenshot)

        /// <summary>For --screenshot --checks: the report after a crash, with fixes.</summary>
        public void ShowSampleChecks()
        {
            var r = new CheckReport { What = "singleplayer", ServerName = "My Day8 World", Checked = DateTime.UtcNow, GameStarted = DateTime.UtcNow.AddMinutes(-42), Crashed = true, CrashReason = "the graphics driver", OtherErrors = 3 };
            r.Add(new Finding
            {
                Severity = Severity.Crash, Kind = FindingKind.Crash, SourceKind = SourceKind.Game, Other = "d8-tv", Title = "7 Days to Die crashed",
                Detail = "The game crashed. The crash was in the graphics driver: update it, or lower the game's video settings. The last thing in the log came from d8-tv: if it happens again at the same moment, turn d8-tv off and try again.",
                Lines = { "Player.log line 5121: Crash!!!", "crashed in: nvwgf2umx, UnityPlayer", "Player.log line 5108: INF [Day8] [d8-tv] screen 3 playing" },
                Fixes = { new Fix { Kind = FixKind.TurnOff, Target = "d8-tv", Label = "Turn d8-tv off" } },
            });
            r.Add(new Finding
            {
                Severity = Severity.Error, Kind = FindingKind.MissingThing, Source = "feel-pokemon", SourceKind = SourceKind.Resource, Other = "pokeballs",
                Title = "feel-pokemon uses item pokeballRed, which does not exist", Detail = "feel-pokemon uses item pokeballRed, but nothing adds it: pokeballs adds it, but pokeballs is off.",
                Lines = { "Player.log line 2210: EXC No item/block with name 'pokeballRed' existing" },
                Fixes = { new Fix { Kind = FixKind.TurnOn, Target = "pokeballs", Label = "Turn pokeballs on" }, new Fix { Kind = FixKind.TurnOff, Target = "feel-pokemon", Label = "Turn feel-pokemon off" }, new Fix { Kind = FixKind.ConvertToLua, Target = "feel-pokemon", Other = "feel-pokemon", Label = "Convert it to Lua" } },
            });
            r.Add(new Finding
            {
                Severity = Severity.Warning, Kind = FindingKind.PatchNotApplied, Source = "KaarSittableFurniture", SourceKind = SourceKind.Resource, Other = "RW_LaPoopoo", Count = 3,
                Title = "A change in KaarSittableFurniture found nothing to change", Detail = "KaarSittableFurniture changes item toiletSeat, property Stacknumber in items.xml, but that did not exist: RW_LaPoopoo adds it, but loads after KaarSittableFurniture. The game skipped this change, so that part of KaarSittableFurniture does nothing.",
                Lines = { "Player.log line 811: WRN XML patch for \"items.xml\" from mod \"KaarSittableFurniture\" did not apply: <set xpath=\"/items/item[@name='toiletSeat']/property[@name='Stacknumber']/@value\"> (line 14 at pos 4)" },
                Fixes = { new Fix { Kind = FixKind.LoadAfter, Target = "KaarSittableFurniture", Other = "RW_LaPoopoo", Label = "Load KaarSittableFurniture after RW_LaPoopoo" }, new Fix { Kind = FixKind.OpenFile, Path = "/tmp/items.xml", Line = 14, Label = "Open the file (line 14)" } },
            });
            r.Add(new Finding
            {
                Severity = Severity.Error, Kind = FindingKind.ResourceError, Source = "orp-phone", SourceKind = SourceKind.Resource, Count = 12,
                Title = "orp-phone has an error on the singleplayer server", Detail = "Attempt to index a nil value (field 'player') (in server/main.lua, line 42). Part of orp-phone may not work.",
                Lines = { "server-20261221-204216.log line 977: ERR [Day8Core] [orp-phone] orp-phone/server/main.lua:(42,8-20): attempt to index a nil value (field 'player')" },
                Fixes = { new Fix { Kind = FixKind.OpenFile, Path = "/tmp/main.lua", Line = 42, Label = "Open the file (line 42)" }, new Fix { Kind = FixKind.TurnOff, Target = "orp-phone", Label = "Turn orp-phone off" } },
            });
            ShowGameReport(r);
        }
    }
}
