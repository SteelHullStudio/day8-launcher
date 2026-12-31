using System;
using Day8.Checks;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Day8.Launcher.App
{
    /// <summary>
    /// Singleplayer (a local Day8 server the game joins), the player's mods (convert XML mods to Day8 resources), and the
    /// question before every start when mods with code would come along (day8-core docs/SINGLEPLAYER_AND_LEGACY_MODS.md).
    /// </summary>
    public sealed partial class MainWindow
    {
        private readonly List<ScannedMod> _addedMods = new List<ScannedMod>();
        private ComboBox _soloWorld;
        private TextBox _soloName;

        public void ShowSingleplayer() => Navigate("solo");

        /// <summary>For --screenshot --codemods: how the question about code mods looks.</summary>
        public void ShowSampleCodeMods() => _ = AskCodeMods(new List<CodeMod>
        {
            new CodeMod { Name = "SomeFramework", Where = "the game's user data Mods folder", Files = { "SomeFramework.dll", "Harmony/Patches.dll" } },
            new CodeMod { Name = "ServerTools", Where = "the server", Files = { "contains code (ServerTools.dll); Day8 never sends code to players" } },
        });

        /// <summary>For --screenshot --report: a conversion report with problems.</summary>
        public void ShowSampleReport()
        {
            var r = new ConvertReport { ModName = "SampleMod", ResourceName = "SampleMod", Mode = ConvertMode.Lua };
            r.Problems.Add("Config/XUi_InGame/windows.xml: the Lua content API cannot patch this file yet (XUi windows, controls and styles). Use Legacy XML.");
            r.Problems.Add("Config/blocks.xml line 12: <csv> patches have no Lua form yet. Use Legacy XML.");
            r.Notes.Add("Localization.csv: the column 'latam' has no Day8 language and is left out.");
            ShowConvertReport(new ScannedMod { Name = "SampleMod", DisplayName = "Sample Mod", Kind = ModKind.Xml }, r);
        }

        // ---------------------------------------------------------------- the page

        /// <summary>A world started from the game's own menu (Continue, New Game) runs without Day8: said once, under the title.</summary>
        internal const string MenuWorldsNote =
            "A world you start from the game's own menu (Continue, New Game) has no Day8 resources or converted mods. The worlds on this page have them all.";

        private Control BuildSingleplayer()
        {
            var g = _game ?? new GameInstall();
            var page = new StackPanel { Spacing = 16, Margin = new Thickness(28, 22), MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Left };
            page.Children.Add(new TextBlock { Text = "Singleplayer", FontSize = 28, FontWeight = FontWeight.Bold, FontFamily = Heading, Foreground = Fg });
            page.Children.Add(new TextBlock
            {
                Text = "Your own world on a Day8 server on this PC: your resources and converted mods work exactly as on a server. Saves and settings stay in the Day8 profile, apart from your normal game.",
                Foreground = Muted, TextWrapping = TextWrapping.Wrap, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left,
            });
            page.Children.Add(new TextBlock
            {
                Text = MenuWorldsNote,
                Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left,
            });

            // The local server that still runs (the game was closed less than half a minute ago, or something went wrong)
            var running = LocalServer.Running();
            if (running != null)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                row.Children.Add(new TextBlock { Text = $"The singleplayer server runs: {running.Game} ({running.World}), port {running.Port}, since {running.Started.ToLocalTime():HH:mm}.", Foreground = Fg, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
                var stop = new Button { Content = "Stop the server" };
                stop.Click += async (_, __) => { stop.IsEnabled = false; await LocalServer.StopAsync(running, TimeSpan.FromSeconds(60), t => Dispatcher.UIThread.Post(() => SetStatus(t, busyIndicator: true))); SetStatus("The singleplayer server is stopped."); Navigate("solo"); };
                Grid.SetColumn(stop, 1); row.Children.Add(stop);
                page.Children.Add(Card(row, accentEdge: true));
            }

            // What the last game's logs say (a crash, a mod or resource with errors), until the player closes it
            if (LastGameCard() is Control lastGame) page.Children.Add(lastGame);

            // Continue a saved game
            var saves = LocalServer.Saves();
            page.Children.Add(Heading2("Your worlds"));
            if (saves.Count == 0) page.Children.Add(new TextBlock { Text = "No singleplayer games yet: start a new one below.", Foreground = Muted });
            else
            {
                var list = new StackPanel { Spacing = 6 };
                foreach (var s in saves.Take(8))
                {
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
                    row.Children.Add(new TextBlock { Text = s.Game, Foreground = Fg, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                    var info = new TextBlock { Text = $"{s.World}  ·  played {Ago(s.LastPlayed)}", Foreground = Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0) };
                    Grid.SetColumn(info, 1); row.Children.Add(info);
                    var play = new Button { Content = "Continue", Background = Accent, Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, IsEnabled = !_busy, Tag = "play" };
                    var save = s;
                    play.Click += async (_, __) => await PlaySingleplayer(new LocalServerOptions { World = save.World, GameName = save.Game });
                    _playButtons.Add(play);
                    Grid.SetColumn(play, 2); row.Children.Add(play);
                    list.Children.Add(new Border { Child = row, Background = Panel, Padding = new Thickness(12, 8), BorderBrush = Line, BorderThickness = new Thickness(1) });
                }
                page.Children.Add(list);
            }

            // New game
            var worlds = LocalServer.Worlds(g);
            _soloWorld = new ComboBox { MinWidth = 220 };
            foreach (var w in worlds) _soloWorld.Items.Add(w);
            _soloWorld.Items.Add("New random world (RWG)");
            _soloWorld.SelectedIndex = 0;
            _soloName = new TextBox { Width = 220, Text = NewGameName(saves), Watermark = "Name of the game" };
            var start = new Button { Content = "Start new game", Background = Accent, Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, IsEnabled = !_busy, Tag = "play" };
            start.Click += async (_, __) =>
            {
                var name = (_soloName.Text ?? "").Trim();
                if (!LocalServer.ValidGameName(name)) { SetStatus("A game name may have letters, digits, spaces, dots, dashes and underscores.", warn: true); return; }
                var world = _soloWorld.SelectedItem as string ?? "Navezgane";
                var rwg = world.StartsWith("New random world");
                if (saves.Any(x => x.Game.Equals(name, StringComparison.OrdinalIgnoreCase) && (rwg || x.World.Equals(world, StringComparison.OrdinalIgnoreCase))))
                { SetStatus($"There is already a game called {name} in that world: continue it above, or choose another name.", warn: true); return; }
                await PlaySingleplayer(new LocalServerOptions { World = rwg ? "RWG" : world, GameName = name, WorldGenSeed = rwg ? name : null, WorldGenSize = rwg ? "6144" : null });
            };
            _playButtons.Add(start);
            var form = new WrapPanel { Orientation = Orientation.Horizontal };
            void Field(string label, Control c) => form.Children.Add(new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 16, 8), Children = { new TextBlock { Text = label, Foreground = Muted, FontSize = 12 }, c } });
            Field("World", _soloWorld);
            Field("Game name", _soloName);
            form.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 8), Children = { start } });
            page.Children.Add(Heading2("New game"));
            page.Children.Add(Card(new StackPanel { Spacing = 6, Children =
            {
                form,
                new TextBlock { Text = "A new random world is generated by the server the first time; that takes several minutes.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap },
            } }));

            // Resources of the local server
            page.Children.Add(Heading2("Resources"));
            var resDir = LocalServer.ResourcesDir();
            page.Children.Add(new TextBlock
            {
                Text = $"The launcher never downloads resources by itself. Get them on Nexus Mods (the buttons below), unzip them, put each folder (the one with resource.lua in it) in {resDir}, press Reload and tick them to turn them on.",
                Foreground = Muted, TextWrapping = TextWrapping.Wrap, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left,
            });
            var resPanel = new StackPanel { Spacing = 4 };
            var resList = new StackPanel { Spacing = 4 };
            // The list as the folder is now; Reload reads it again (after adding or removing resources).
            int FillResources()
            {
                resList.Children.Clear();
                var res = LocalServer.Resources();
                var rules = LoadOrder.Read();
                if (res.Count == 0) resList.Children.Add(new TextBlock { Text = "No resources yet. Convert one of your mods below, or put Day8 resources in the resources folder.", Foreground = Muted, TextWrapping = TextWrapping.Wrap });
                foreach (var r in res)
                {
                    // A TextBlock, not a string: a string's first "_" would be taken as a keyboard shortcut marker.
                    var cb = new CheckBox { Content = new TextBlock { Text = r.name + (r.converted ? "  (converted mod)" : ""), Foreground = Fg }, IsChecked = r.on };
                    var n = r.name;
                    cb.IsCheckedChanged += (_, __) => { LocalServer.SetResourceOn(n, cb.IsChecked == true); RefreshConflicts(); };
                    var after = LoadOrder.AfterOf(n, rules);
                    if (after.Count == 0) { resList.Children.Add(cb); continue; }
                    // A load order rule the player picked as a fix: shown with a way back.
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { cb } };
                    foreach (var a in after)
                    {
                        row.Children.Add(new TextBlock { Text = "loads after " + a, Foreground = Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                        var undo = new Button { Content = "Undo", FontSize = 11, Padding = new Thickness(8, 1), VerticalAlignment = VerticalAlignment.Center };
                        ToolTip.SetTip(undo, $"Load {n} in its own place again");
                        var earlier = a;
                        undo.Click += (_, __) =>
                        {
                            var err = LoadOrder.Remove(n, earlier);
                            if (err != null) { SetStatus(err, warn: true); return; }
                            FillResources(); RefreshConflicts();
                        };
                        row.Children.Add(undo);
                    }
                    resList.Children.Add(row);
                }
                // what is in the folder but is no resource, and what to do about it
                foreach (var (name, why) in LocalServer.NotResources())
                    resList.Children.Add(new TextBlock { Text = $"Not a resource: {name}: {why}", Foreground = Warn, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                return res.Count;
            }
            FillResources();
            resPanel.Children.Add(resList);
            var reload = new Button { Content = "Reload" };
            ToolTip.SetTip(reload, "Read the resources folder again, after you added or removed a resource");
            reload.Click += (_, __) =>
            {
                var count = FillResources();
                RefreshConflicts();
                SetStatus($"Resources folder read again: {count} resource(s).");
            };
            var openRes = new Button { Content = "Open the resources folder" };
            openRes.Click += (_, __) => OpenFolder(resDir);
            resPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { reload, openRes } });
            // Where to get resources: Nexus first, the site's directory second. Only links: nothing is downloaded here.
            var get = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            get.Children.Add(new TextBlock { Text = "Find resources:", Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 6) });
            foreach (var (name, what, id) in ResourceLinks.Official)
            {
                var b = new Button { Content = name + " on Nexus", Margin = new Thickness(0, 0, 8, 6) };
                ToolTip.SetTip(b, what);
                var url = ResourceLinks.Nexus(id);
                b.Click += (_, __) => OpenUrl(url);
                get.Children.Add(b);
            }
            var dirRes = new Button { Content = "More in the resource directory", Margin = new Thickness(0, 0, 8, 6) };
            dirRes.Click += (_, __) => OpenUrl(ResourceLinks.Directory);
            get.Children.Add(dirRes);
            resPanel.Children.Add(get);
            page.Children.Add(Card(resPanel));

            // The resources' XML against each other and against the game, before the next start
            page.Children.Add(Heading2("Conflicts"));
            page.Children.Add(new TextBlock
            {
                Text = "The launcher compares what the resources that are on change in the game: two changing the same thing, a change that finds nothing, something one needs that nothing adds. Only files on this PC are read; nothing is sent anywhere.",
                Foreground = Muted, TextWrapping = TextWrapping.Wrap, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left,
            });
            page.Children.Add(ConflictsSection());

            // The player's own mods
            page.Children.Add(Heading2("Your mods"));
            page.Children.Add(new TextBlock
            {
                Text = "Day8 does not load mods from the game's Mods folder. XML mods can be converted into Day8 resources: to Lua (recommended: a full port to Day8's Lua content API) or to Legacy XML (the mod's own files, unchanged). The original mod is never changed. Mods with code (DLL) are never loaded with Day8.",
                Foreground = Muted, TextWrapping = TextWrapping.Wrap, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left,
            });
            page.Children.Add(new TextBlock
            {
                Text = "Never delete the game's built-in base mods (such as 0_TFP_Harmony) from the game's Mods folder.",
                Foreground = Warn, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left,
            });
            var mods = ModScanner.PlayerMods(g).Concat(_addedMods).Where(m => m.Kind != ModKind.Game && m.Kind != ModKind.Empty).ToList();
            var modList = new StackPanel { Spacing = 6 };
            if (mods.Count == 0) modList.Children.Add(new TextBlock { Text = "No mods found in your game's Mods folders.", Foreground = Muted });
            var converted = new HashSet<string>(LocalServer.Resources().Where(r => r.converted).Select(r => r.name), StringComparer.OrdinalIgnoreCase);
            foreach (var m in mods) modList.Children.Add(ModRow(m, converted.Contains(LegacyConverter.ResourceName(m))));
            var modActions = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            var add = new Button { Content = "Add a mod (folder or zip)…", Margin = new Thickness(0, 0, 8, 6) };
            add.Click += async (_, __) => await AddMod();
            modActions.Children.Add(add);
            var gameModsDir = g.GameDir != null ? Path.Combine(g.GameDir, "Mods") : null;
            if (!string.IsNullOrEmpty(gameModsDir) && Directory.Exists(gameModsDir))
            {
                var openGameMods = new Button { Content = "Open game Mods folder", Margin = new Thickness(0, 0, 8, 6) };
                openGameMods.Click += (_, __) => OpenFolder(gameModsDir);
                modActions.Children.Add(openGameMods);
            }
            var userModsDir = ModScanner.UserDataModsDir(g);
            if (!string.IsNullOrEmpty(userModsDir) && Directory.Exists(userModsDir))
            {
                var openUserMods = new Button { Content = "Open AppData Mods folder", Margin = new Thickness(0, 0, 8, 6) };
                openUserMods.Click += (_, __) => OpenFolder(userModsDir);
                modActions.Children.Add(openUserMods);
            }
            modList.Children.Add(modActions);
            page.Children.Add(modList);
            return new ScrollViewer { Content = page };
        }

        private static string NewGameName(List<LocalSave> saves)
        {
            for (int i = 1; ; i++)
            {
                var n = i == 1 ? "My Day8 World" : $"My Day8 World {i}";
                if (!saves.Any(s => s.Game.Equals(n, StringComparison.OrdinalIgnoreCase))) return n;
            }
        }

        private Control ModRow(ScannedMod m, bool converted)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock { Text = m.Title + (string.IsNullOrEmpty(m.Version) ? "" : "  " + m.Version), Foreground = Fg, FontWeight = FontWeight.SemiBold });
            var where = m.Source == "userdata" ? "the game's user data Mods folder" : m.Source == "added" ? "added by you" : "the game's Mods folder";
            var detail = m.Kind switch
            {
                ModKind.Code => $"Contains code ({string.Join(", ", m.CodeFiles.Take(3))}{(m.CodeFiles.Count > 3 ? ", …" : "")}): never loaded with Day8, cannot be converted.",
                ModKind.Day8 => "A Day8 resource: copy it into the resources folder to use it.",
                _ => $"XML mod: {m.ConfigXml} XML file(s){(m.Localization ? ", texts" : "")}{(m.AtlasImages > 0 ? $", {m.AtlasImages} icon(s)" : "")}{(m.Bundles > 0 ? $", {m.Bundles} model bundle(s)" : "")}" +
                     (converted ? ". Converted: it is in your resources." : "."),
            };
            text.Children.Add(new TextBlock { Text = detail + "  ·  " + where, Foreground = m.Kind == ModKind.Code ? Warn : Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            row.Children.Add(text);
            if (m.Kind == ModKind.Xml)
            {
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                buttons.Children.Add(new TextBlock { Text = converted ? "Convert again to:" : "Convert to:", Foreground = Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                var lua = new Button { Content = "Lua (recommended)", Background = Accent, Foreground = Brushes.White, FontWeight = FontWeight.SemiBold };
                ToolTip.SetTip(lua, new TextBlock
                {
                    MaxWidth = 420, TextWrapping = TextWrapping.Wrap,
                    Text = "Recommended. A full port to Day8's Lua content API: the mod becomes Lua content scripts that make exactly the same game data. " +
                           "This is the way forward for Day8 resources. If the mod uses something Lua cannot do yet (XUi windows, POIs, <csv> patches), " +
                           "nothing is written and the report says what: then choose Legacy XML.",
                });
                lua.Click += async (_, __) => await ConvertMod(m, ConvertMode.Lua);
                var legacy = new Button { Content = "Legacy XML" };
                ToolTip.SetTip(legacy, new TextBlock
                {
                    MaxWidth = 420, TextWrapping = TextWrapping.Wrap,
                    Text = "The mod's own XML and files, unchanged, in a Day8 resource (legacy 'xml'). Works with every XML mod, but stays the old way: " +
                           "it cannot be mixed with Lua. Use it when the Lua conversion reports problems.",
                });
                legacy.Click += async (_, __) => await ConvertMod(m, ConvertMode.LegacyXml);
                buttons.Children.Add(lua); buttons.Children.Add(legacy);
                Grid.SetColumn(buttons, 1); row.Children.Add(buttons);
            }
            return new Border { Child = row, Background = Panel, Padding = new Thickness(12, 8), BorderBrush = m.Kind == ModKind.Code ? Brush.Parse("#5a3a22") : Line, BorderThickness = new Thickness(1) };
        }

        private async Task AddMod()
        {
            try
            {
                var top = TopLevel.GetTopLevel(this);
                if (top?.StorageProvider == null) return;
                var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "A mod (.zip, .7z, .rar)", AllowMultiple = true,
                    FileTypeFilter = new[] { new FilePickerFileType("Mod archives") { Patterns = new[] { "*.zip", "*.7z", "*.rar", "*.tar", "*.tar.gz", "*.tgz", "*.tar.xz" } }, FilePickerFileTypes.All },
                });
                var paths = files.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToList();
                if (paths.Count == 0)
                {
                    var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "A mod folder", AllowMultiple = true });
                    paths = folders.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToList();
                }
                foreach (var p in paths)
                {
                    SetStatus("Reading " + Path.GetFileName(p) + "…", busyIndicator: true);
                    var found = await Task.Run(() => ModScanner.ScanAdded(p));
                    _addedMods.RemoveAll(a => found.Any(f => f.Name == a.Name));
                    _addedMods.AddRange(found);
                    SetStatus(found.Count == 0 ? $"No mod found in {Path.GetFileName(p)} (a mod folder has a ModInfo.xml)." : $"Added {string.Join(", ", found.Select(f => f.Name))}.", warn: found.Count == 0);
                }
                Navigate("solo");
            }
            catch (Exception e) { SetStatus("Could not read that mod: " + e.Message, warn: true); }
        }

        // ---------------------------------------------------------------- converting

        private async Task ConvertMod(ScannedMod mod, ConvertMode mode, bool replace = false)
        {
            var g = _game ?? new GameInstall();
            var o = new ConvertOptions
            {
                Mode = mode, OutDir = LocalServer.LegacyResourcesDir(), GameVersion = GameVersion.MajorMinor(g), Overwrite = replace,
                GameConfigDir = g.GameDir != null ? Path.Combine(g.GameDir, "Data", "Config") : null,
            };
            SetStatus($"Converting {mod.Name}…", busyIndicator: true);
            var r = await Task.Run(() => LegacyConverter.Convert(mod, o));
            LauncherLog.Write("convert: " + r.Summary());
            if (!r.Ok && !replace && r.Problems.Any(p => p.Contains("converted before")))
            {
                // An earlier conversion of the same mod: replace it (only ever a folder the converter made).
                await ConvertMod(mod, mode, replace: true);
                return;
            }
            SetStatus(r.Summary(), warn: !r.Ok);
            ShowConvertReport(mod, r);
        }

        private void ShowConvertReport(ScannedMod mod, ConvertReport r)
        {
            var body = new StackPanel { Spacing = 10 };
            body.Children.Add(new TextBlock
            {
                Text = r.Ok ? $"{mod.Title} is now the Day8 resource {r.ResourceName}" : $"{mod.Title} was not converted to {(r.Mode == ConvertMode.Lua ? "Lua" : "Legacy XML")}",
                FontSize = 22, FontWeight = FontWeight.Bold, FontFamily = Heading, Foreground = Fg, TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(new TextBlock
            {
                Text = r.Ok
                    ? (r.Mode == ConvertMode.Lua ? $"Lua: {r.Patches} XML patches, {r.Texts} texts and {r.Assets} files became content scripts." : $"Legacy XML: {r.Files} files of the mod, unchanged.")
                      + " It is switched on for singleplayer. To use it on a server, copy its folder into the server's resources folder and add 'ensure " + r.ResourceName + "' to day8.cfg."
                    : "Nothing was written. The reasons are below.",
                Foreground = Muted, TextWrapping = TextWrapping.Wrap,
            });
            void Section(string title, IBrush color, List<string> lines, int max)
            {
                if (lines.Count == 0) return;
                body.Children.Add(new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = color, Margin = new Thickness(0, 6, 0, 0) });
                foreach (var l in lines.Take(max)) body.Children.Add(new TextBlock { Text = "•  " + l, Foreground = Fg, TextWrapping = TextWrapping.Wrap, FontSize = 13 });
                if (lines.Count > max) body.Children.Add(new TextBlock { Text = $"…and {lines.Count - max} more (see {LegacyConverter.ReportFile} or launcher.log)", Foreground = Muted, FontSize = 12 });
            }
            Section("CANNOT BE CONVERTED", Warn, r.Problems, 8);
            Section("WILL NOT WORK WITH DAY8", Warn, r.Warnings, 6);
            Section("GOOD TO KNOW", Muted, r.Notes, 6);
            foreach (var l in r.Problems.Concat(r.Warnings).Concat(r.Notes)) LauncherLog.Write("convert " + mod.Name + ": " + l);
            var buttons = new List<(string, bool, Action)>();
            if (!r.Ok && r.Mode == ConvertMode.Lua && mod.Kind == ModKind.Xml)
                buttons.Add(("Convert as Legacy XML", true, async () => await ConvertMod(mod, ConvertMode.LegacyXml)));
            if (r.Written) buttons.Add(("Open the folder", false, () => OpenFolder(r.Target)));
            buttons.Add(("Close", r.Ok, () => Navigate(_view)));
            ShowDialog(body, r.Ok ? Good : Warn, buttons.ToArray());
        }

        // ---------------------------------------------------------------- dialogs

        /// <summary>A dialog over the window (the same layer as the error screen): a body and buttons; any button closes it.</summary>
        private void ShowDialog(Control body, IBrush edge, params (string label, bool primary, Action click)[] buttons)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            foreach (var (label, primary, click) in buttons)
            {
                var b = new Button { Content = label };
                if (primary) { b.Background = Accent; b.Foreground = Brushes.White; b.FontWeight = FontWeight.SemiBold; b.Padding = new Thickness(18, 6); }
                b.Click += (_, __) => { _errorLayer.IsVisible = false; click?.Invoke(); };
                row.Children.Add(b);
            }
            var content = new StackPanel { Spacing = 4, Children = { body, row } };
            _errorLayer.Child = new Border
            {
                Width = 700, MaxHeight = 640, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Background = Panel, BorderBrush = edge, BorderThickness = new Thickness(1, 3, 1, 1), CornerRadius = new CornerRadius(2),
                Padding = new Thickness(28, 24), Child = new ScrollViewer { Content = content },
            };
            _errorLayer.IsVisible = true;
        }

        /// <summary>
        /// The question before a start when mods with code would come along. True: continue without them; false: stop.
        /// </summary>
        private Task<bool> AskCodeMods(IList<CodeMod> mods)
        {
            var tcs = new TaskCompletionSource<bool>();
            LauncherLog.Write("code mods found: " + string.Join(" | ", mods));
            var body = new StackPanel { Spacing = 10 };
            body.Children.Add(new TextBlock { Text = "These mods contain code (DLL)", FontSize = 22, FontWeight = FontWeight.Bold, FontFamily = Heading, Foreground = Fg });
            body.Children.Add(new TextBlock { Text = "Day8 never runs DLL mods. You can play without them, or stop.", Foreground = Muted, TextWrapping = TextWrapping.Wrap });
            foreach (var m in mods.Take(12))
                body.Children.Add(new StackPanel
                {
                    Spacing = 1,
                    Children =
                    {
                        new TextBlock { Text = m.Name, Foreground = Fg, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = $"{m.Where}: {string.Join(", ", m.Files.Take(3))}{(m.Files.Count > 3 ? ", …" : "")}", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                    },
                });
            if (mods.Count > 12) body.Children.Add(new TextBlock { Text = $"…and {mods.Count - 12} more.", Foreground = Muted });
            if (mods.Any(m => m.Where == "the server"))
                body.Children.Add(new TextBlock { Text = "The server's own code mods never come to your PC. If the server needs them in your game too, parts of it may not work.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            ShowDialog(body, Warn, ("Stop", false, () => tcs.TrySetResult(false)), ("Continue without these mods", true, () => tcs.TrySetResult(true)));
            return tcs.Task;
        }

        // ---------------------------------------------------------------- playing

        private async Task PlaySingleplayer(LocalServerOptions o)
        {
            if (_busy) return;
            _game = await Task.Run(() => _settings.Detect());
            Func<Task> retry = () => PlaySingleplayer(o);
            if (!_game.Ready)
            {
                ShowError(new LaunchFailure("you", "7 Days to Die cannot start yet", string.Join("\n", _game.Problems),
                    _game.Problems.Concat(new[] { "Fix that, then press Retry. Settings shows what the launcher found." }).ToArray()), retry);
                return;
            }
            SetBusy(true);
            try
            {
                if (GameStarter.AlreadyRunning())
                {
                    SetStatus("7 Days to Die is already running. Close it first: two copies break each other.", warn: true);
                    return;
                }

                // No DLL mods: the Day8 profile's own Mods folders (the player's own mods are never linked in singleplayer).
                var code = CodeModGuard.Check(new string[0], Path.Combine(LocalServer.ProfileDir(), "Mods"), "the Day8 profile's Mods folder")
                    .Concat(CodeModGuard.Check(new string[0], Path.Combine(LocalServer.UserDataDir(), "Mods"), "the singleplayer server's Mods folder")).ToList();
                if (code.Count > 0)
                {
                    if (!await AskCodeMods(code)) { SetStatus("Stopped: nothing was started."); return; }
                    foreach (var c in code.Where(c => c.Dir != null))
                    {
                        // Day8's own folders: the mods move aside (to Mods-off next to them), nothing is deleted.
                        var off = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(c.Dir)), "Mods-off");
                        Directory.CreateDirectory(off);
                        Directory.Move(c.Dir, Path.Combine(off, Path.GetFileName(c.Dir) + "-" + DateTime.Now.ToString("yyyyMMddHHmmss")));
                    }
                }

                // The resources' XML against each other and the game: what would break the game is asked about first.
                SetStatus("Checking your resources…", busyIndicator: true);
                if (!await CheckBeforeStart(_game)) { SetStatus("Stopped: nothing was started. The fixes are on this page."); return; }

                SetStatus("Getting Day8 ready…", busyIndicator: true);
                string coreDir, coreVersion;
                try { (coreDir, coreVersion) = await Day8Profile.EnsureDay8Core(t => Dispatcher.UIThread.Post(() => SetStatus(t, busyIndicator: true)), null, SelfUpdate.NormalizeChannel(_settings.UpdateChannel)); }
                catch (Exception e)
                {
                    throw new LaunchFailure("day8", "Day8Core could not be downloaded", e.Message,
                        "Check your internet connection and press Retry.", "Day8Core is downloaded once; after that singleplayer also starts without internet.");
                }
                o.Ensure = SoloOrder();
                // A server left from before: the same game is joined again as it is; anything else is stopped first.
                var old = LocalServer.Running();
                var reuse = LocalServer.CanReuse(old, o, coreVersion);
                if (old != null && !reuse) await LocalServer.StopAsync(old, TimeSpan.FromSeconds(60), t => Dispatcher.UIThread.Post(() => SetStatus(t, busyIndicator: true)));
                var shadow = await Task.Run(() => Day8Profile.Prepare(_game, coreDir, new string[0], out _));
                SetStatus(reuse ? $"The server of {o.GameName} still runs: joining it again…" : $"Starting the singleplayer server ({o.GameName})…", busyIndicator: true);
                var state = reuse ? old : await Task.Run(() => LocalServer.Start(_game, shadow, o, coreVersion));
                var (ok, why) = await LocalServer.WaitReady(state, TimeSpan.FromMinutes(o.World == "RWG" ? 30 : 10),
                    stage => Dispatcher.UIThread.Post(() => SetStatus("Singleplayer server: " + stage + "…", busyIndicator: true)));
                if (!ok)
                {
                    var tail = string.Join("\n", LocalServer.Tail(state.Log, 12));
                    if (LocalServer.Running() is LocalServerState s) LocalServer.Kill(s);
                    throw new LaunchFailure("server", "The singleplayer server did not start", $"{why}\nLog: {state.Log}\n{tail}",
                        "Press Retry: a first start can take long while the game prepares the world.",
                        "Still not? Press Open log folder: the newest server log says why. Send it to Day8 support if the reason is not clear.");
                }

                // From here on exactly as joining any Day8 server: its files, Day8 NUI, the game.
                var server = LocalServer.AsServer(state);
                SetStatus("Getting the world's files…", busyIndicator: true);
                SyncResult sync;
                try { sync = await ContentSync.SyncAsync(server); }
                catch (Exception e)
                {
                    throw new LaunchFailure("server", "The singleplayer server's files could not be read", e.Message,
                        "Press Retry: the server may still have been starting.",
                        "If it keeps failing, a resource in your singleplayer resources folder may be broken: the details say which file. On the Singleplayer page press \"Open the resources folder\", move that resource out of it, press Reload, then Retry.");
                }
                // The world the server runs, as the mod it comes in: the game reads it from this PC instead of fetching it (no code comes along).
                var packMods = sync.ModDirs.Where(d => CodeModGuard.Check(new[] { d }, null).Count == 0).ToList();
                var linked = await Task.Run(() => Day8Profile.AddMods(shadow, packMods));
                if (linked.Count > 0) LauncherLog.Write("singleplayer: linked into the game: " + string.Join(", ", linked));
                var extra = server.UiArgs();
                extra.AddRange(sync.GameArgs());
                extra.AddRange(LocalServer.ProfileArguments());
                var nui = await EnsureNui();
                if (nui == null)
                    throw new LaunchFailure("day8", "Day8 NUI could not be downloaded", "Day8 NUI draws Day8's own screens in the game (menus, HUD, maps). It is not on this PC yet and could not be downloaded.",
                        "Check your internet connection and press Retry.", $"It is downloaded once ({NuiPackage.SizeText(_nuiInfo)}); after that singleplayer also starts without internet.");
                extra.Add(NuiPackage.GameArg(nui));
                var loadscreen = sync.Loadscreen ?? GameStarter.FindLoadscreen(sync.ResourceDirs);
                // Its logs are checked once it has ended (the crash and conflict check).
                CrashCheck.StartSession("singleplayer", o.GameName);
                var r = await Task.Run(() => GameStarter.StartDetached(shadow, "127.0.0.1", state.Port, null, $"{o.GameName} (singleplayer)", false, loadscreen, extra));
                await GameStarter.WaitForGame(r, 90, sec => Dispatcher.UIThread.Post(() => SetStatus($"Waiting for 7 Days to Die… {sec + 1} s", busyIndicator: true)));
                if (!r.GameRunning)
                {
                    _ = LocalServer.StopAsync(state, TimeSpan.FromSeconds(60));
                    ShowError(new LaunchFailure("you", "7 Days to Die did not start", $"{r.Problem}\nLog: {r.LogPath}",
                        "Check that Steam is running and that you are logged in.",
                        "Start 7 Days to Die once from Steam, close it, and press Retry.",
                        "Still not? Press Open log folder and send game-start.log to Day8 support."), retry);
                    return;
                }
                SetStatus("Your singleplayer world is starting. You can close the launcher: the server stops by itself after you quit.");
                _ = WatchSingleplayer(state);
            }
            catch (LaunchFailure f) { ShowError(f, retry); }
            catch (Exception e) { ShowError(new LaunchFailure("day8", "Something went wrong while starting", e.ToString(), "Press Retry.", "If it keeps happening, open the log folder and send launcher.log to Day8 support."), retry); }
            finally { SetBusy(false); }
        }

        /// <summary>
        /// While the launcher stays open: once the game has ended, the local server gets a minute to stop by itself (Day8Core
        /// does that with day8_singleplayer); after that the launcher stops it.
        /// </summary>
        private async Task WatchSingleplayer(LocalServerState state)
        {
            try
            {
                while (GameStarter.GameProcesses().Any()) await Task.Delay(5000);
                for (int i = 0; i < 60 && LocalServer.Running() != null; i++) await Task.Delay(1000);
                if (LocalServer.Running() is LocalServerState s && s.Started == state.Started)
                    await LocalServer.StopAsync(s, TimeSpan.FromSeconds(60));
                // The game's and the server's logs, now that both have ended: crashes and errors, per mod or resource.
                if (CrashCheck.PendingSession() is CrashCheck.Session played && played.What == "singleplayer") await CheckAfterGame(played);
                Dispatcher.UIThread.Post(() => { if (_view == "solo") Navigate("solo"); });
            }
            catch (Exception e) { LauncherLog.Write("singleplayer watch: " + e.Message); }
        }
    }
}
