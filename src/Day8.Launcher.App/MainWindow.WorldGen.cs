using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Day8.Launcher.App
{
    /// <summary>
    /// The World generator tab: settings on the left, the map on the right. The world is made by the game itself (the own
    /// world's server, stopped as soon as the world's files are there); packs and add-ons are found in the resources folder,
    /// off until the player switches them on, and never downloaded by the launcher.
    /// </summary>
    public partial class MainWindow
    {
        private string _wgPreset = "classic";
        private string _wgSeed;
        private int _wgSize = 6144;
        private readonly HashSet<string> _wgPacksOn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _wgOptions = new Dictionary<string, string>();
        private string _wgWorld;                 // the world shown on the right
        private CancellationTokenSource _wgCancel;
        private readonly List<(string step, TimeSpan took)> _wgSteps = new List<(string, TimeSpan)>();
        private string _wgStepNow;

        public void ShowWorldGen() => Navigate("worldgen");

        /// <summary>The settings as the code shares them.</summary>
        private Dictionary<string, string> WorldSettings()
        {
            var d = new Dictionary<string, string>(_wgOptions) { ["preset"] = _wgPreset, ["seed"] = _wgSeed, ["size"] = _wgSize.ToString() };
            if (_wgPacksOn.Count > 0) d["packs"] = string.Join(",", _wgPacksOn.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            return d;
        }

        private void ApplySettings(Dictionary<string, string> d)
        {
            if (d.TryGetValue("preset", out var p) && (WorldGen.Data.Presets.Any(x => x.Id == p) || p.Contains(':'))) _wgPreset = p;
            if (d.TryGetValue("seed", out var s) && WorldGen.ValidSeed(s)) _wgSeed = s;
            if (d.TryGetValue("size", out var z) && int.TryParse(z, out var n) && WorldGen.Data.Sizes.Contains(n)) _wgSize = n;
            _wgPacksOn.Clear();
            if (d.TryGetValue("packs", out var packs)) foreach (var x in packs.Split(',', StringSplitOptions.RemoveEmptyEntries)) _wgPacksOn.Add(x);
            _wgOptions.Clear();
            foreach (var o in WorldGen.Data.Options) if (d.TryGetValue(o.Id, out var v)) _wgOptions[o.Id] = v;
            // a pack's own settings: "folder/Field.Path"; checked against the pack when the world is made
            foreach (var kv in d) if (kv.Key.Contains('/') && PackManifest.ValidPath(kv.Key.Substring(kv.Key.IndexOf('/') + 1))) _wgOptions[kv.Key] = kv.Value;
        }

        private static string SizeText(int size) => $"{size / 1024} km ({size})";

        /// <summary>The line under the size: what a size means for the player.</summary>
        private static string SizeHint(int size) => size >= 12288
            ? "12 km is very big: making it takes about 7 GB of free memory and several minutes, and it loads longer."
            : size <= 4096 ? "4 km is small and quick: good for one or two players." : "Bigger worlds take longer to make and to load; 6 km suits one to four players.";

        private Control BuildWorldGen()
        {
            _wgSeed ??= WorldGen.RandomSeed();
            var data = WorldGen.Data;
            var packs = WorldGen.CheckPacks(LocalServer.ResourcesDir());
            // A pack that is not there (any more) cannot stay on.
            _wgPacksOn.RemoveWhere(id => !packs.Any(c => c.Pack.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && c.State == PackState.Found));
            var allPresets = data.Presets.Concat(WorldGen.PackPresets(packs)).ToList();
            if (!allPresets.Any(x => x.Id == _wgPreset)) _wgPreset = "classic";
            var made = WorldGen.Made();
            if (_wgWorld != null && !made.Any(w => w.Name == _wgWorld)) _wgWorld = null;
            _wgWorld ??= made.FirstOrDefault()?.Name;

            var left = new StackPanel { Spacing = 10, Margin = new Thickness(20, 16, 14, 20) };
            left.Children.Add(new TextBlock { Text = "World generator", FontSize = 26, FontWeight = FontWeight.Bold, FontFamily = Heading, Foreground = Fg });
            left.Children.Add(new TextBlock { Text = "Make a world for your own game or your server. The same seed and settings always make the same world.", Foreground = Muted, TextWrapping = TextWrapping.Wrap });

            // 1. Start from
            left.Children.Add(Heading2("Start from"));
            // d8-world not there (yet): one line on what it is and where to get it, with the buttons of its card
            var d8 = packs.FirstOrDefault(c => c.Pack.Id.Equals("d8-world", StringComparison.OrdinalIgnoreCase));
            if (WorldGen.D8WorldHint(d8) is string hint)
            {
                var hintRow = new StackPanel { Spacing = 6 };
                hintRow.Children.Add(new TextBlock { Text = hint, Foreground = d8.State == PackState.NotFound ? Muted : Warn, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                var getIt = GetButtons(d8.Pack);
                if (getIt.Children.Count > 0) hintRow.Children.Add(getIt);
                left.Children.Add(hintRow);
            }
            var presets = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var p in allPresets)
            {
                var missing = p.Needs.Where(n => !packs.Any(c => c.Pack.Id.Equals(n, StringComparison.OrdinalIgnoreCase) && c.State == PackState.Found)).ToList();
                var on = _wgPreset == p.Id;
                var body = new StackPanel { Spacing = 4, Width = 196 };
                body.Children.Add(PresetPicture(p, packs) is Bitmap pic
                    ? new Border { Child = new Image { Source = pic, Stretch = Stretch.UniformToFill, Height = 110 }, CornerRadius = new CornerRadius(2), ClipToBounds = true, Margin = new Thickness(0, 0, 0, 4) }
                    : new Border { Height = 110, Background = Brush.Parse("#0d0a08"), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 0, 4),
                                   Child = new TextBlock { Text = p.PackFolder != null ? "A start from the pack in " + p.PackFolder : "A picture follows with the first world made with it", Foreground = Muted, FontSize = 11, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10) } });
                body.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeight.SemiBold, FontSize = 15, Foreground = Fg });
                body.Children.Add(new TextBlock { Text = p.What, Foreground = Muted, FontSize = 11, TextWrapping = TextWrapping.Wrap });
                if (p.Size is int drawnFor) body.Children.Add(new TextBlock { Text = $"Map of {drawnFor / 1024} km ({drawnFor})", Foreground = Fg, FontSize = 11 });
                else if (p.LuaPreset != null) body.Children.Add(new TextBlock { Text = "Any size", Foreground = Muted, FontSize = 11 });
                if (missing.Count > 0) body.Children.Add(new TextBlock { Text = "Needs " + string.Join(", ", missing), Foreground = Warn, FontSize = 11 });
                var b = new Button
                {
                    Content = body, Padding = new Thickness(12, 10), Margin = new Thickness(0, 0, 8, 8), IsEnabled = missing.Count == 0,
                    Background = on ? Brush.Parse("#2a1d16") : Panel, BorderBrush = on ? Accent : Line, BorderThickness = new Thickness(on ? 2 : 1),
                    VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
                };
                var id = p.Id;
                b.Click += (_, __) =>
                {
                    _wgPreset = id;
                    var chosen = allPresets.First(x => x.Id == id);
                    foreach (var n in chosen.Needs) SwitchPack(packs, n, true);
                    if (chosen.Size is int fixedSize && data.Sizes.Contains(fixedSize)) _wgSize = fixedSize;   // a drawn map has one size
                    Navigate("worldgen");
                };
                presets.Children.Add(b);
            }
            left.Children.Add(presets);
            // the chosen start needs a pack that is switched off: say so (Make world does not start it)
            var needsOff = new TextBlock { Foreground = Warn, FontSize = 12, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
            void ShowNeedsOff() { needsOff.Text = WorldGen.NeedsOff(allPresets.FirstOrDefault(x => x.Id == _wgPreset), _wgPacksOn, packs); needsOff.IsVisible = needsOff.Text != null; }
            ShowNeedsOff();
            left.Children.Add(needsOff);

            // Seed, size
            var seed = new TextBox { Text = _wgSeed, Width = 200, Watermark = "Seed" };
            var code = new TextBox { IsReadOnly = true, FontSize = 11, Foreground = Muted, TextWrapping = TextWrapping.NoWrap, HorizontalAlignment = HorizontalAlignment.Stretch };
            void ShowCode() => code.Text = WorldGen.Code(WorldSettings());
            seed.TextChanged += (_, __) => { var t = (seed.Text ?? "").Trim(); if (WorldGen.ValidSeed(t)) { _wgSeed = t; ShowCode(); } };
            var dice = new Button { Content = "Roll", Padding = new Thickness(12, 5) };
            ToolTip.SetTip(dice, "A new random seed");
            dice.Click += (_, __) => seed.Text = WorldGen.RandomSeed();
            var size = new ComboBox { MinWidth = 150 };
            foreach (var z in data.Sizes) size.Items.Add(SizeText(z));
            size.SelectedIndex = Math.Max(0, data.Sizes.IndexOf(_wgSize));
            var sizeHint = new TextBlock { Text = SizeHint(_wgSize), Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap };
            var chosenPreset = allPresets.FirstOrDefault(x => x.Id == _wgPreset);
            var sizeWrong = new TextBlock { Foreground = Warn, FontSize = 12, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
            void ShowSizeWrong() { sizeWrong.Text = WorldGen.SizeMismatch(chosenPreset, _wgSize); sizeWrong.IsVisible = sizeWrong.Text != null; }
            ShowSizeWrong();
            size.SelectionChanged += (_, __) => { if (size.SelectedIndex >= 0) { _wgSize = data.Sizes[size.SelectedIndex]; sizeHint.Text = SizeHint(_wgSize); sizeHint.Foreground = _wgSize >= 12288 ? Warn : Muted; ShowSizeWrong(); ShowCode(); } };
            if (_wgSize >= 12288) sizeHint.Foreground = Warn;
            Control Field(string label, Control c) => new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 14, 6), Children = { new TextBlock { Text = label, Foreground = Muted, FontSize = 12 }, c } };
            left.Children.Add(new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { Field("Seed", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { seed, dice } }), Field("Size", size) },
            });
            left.Children.Add(sizeHint);
            left.Children.Add(sizeWrong);

            // Make world
            var make = new Button { Content = "Make world", Background = Accent, Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, FontSize = 16, Padding = new Thickness(22, 10), IsEnabled = !_busy, Tag = "play" };
            make.Click += async (_, __) => await MakeWorld();
            _playButtons.Add(make);
            var cancel = new Button { Content = "Cancel", IsVisible = _wgCancel != null };
            cancel.Click += (_, __) => _wgCancel?.Cancel();
            left.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 10, 0, 0), Children = { make, cancel } });
            left.Children.Add(new TextBlock { Text = "The game makes the world on its own server on this PC, without starting the game; the server stops as soon as the world is there.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });

            // Settings code: copy to share, paste to take over
            var copy = new Button { Content = "Copy" };
            copy.Click += async (_, __) => { try { if (Clipboard != null) await Clipboard.SetTextAsync(code.Text); SetStatus("Settings code copied."); } catch { } };
            var paste = new Button { Content = "Paste a code" };
            paste.Click += async (_, __) =>
            {
                var text = Clipboard != null ? await Clipboard.GetTextAsync() : null;
                var d = WorldGen.FromCode(text);
                if (d == null) { SetStatus("The clipboard holds no world settings code (it starts with " + WorldGen.CodePrefix + ").", warn: true); return; }
                ApplySettings(d);
                Navigate("worldgen");
                SetStatus("Settings taken from the code.");
            };
            var share = new StackPanel { Spacing = 4, Children =
            {
                new TextBlock { Text = "Settings code: give it to someone and they make the very same world.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                code,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { copy, paste } },
            } };

            // Advanced: options that the packs bring (data driven)
            var shown = data.Options.Where(o => o.Needs == null || _wgPacksOn.Contains(o.Needs)).ToList();
            var adv = new StackPanel { Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
            adv.Children.Add(new TextBlock { Text = "Share", FontWeight = FontWeight.SemiBold, Foreground = Fg });
            adv.Children.Add(share);
            if (shown.Count == 0)
                adv.Children.Add(new TextBlock { Text = "The game's own generator takes a seed and a size. Land, towns and railway settings appear here when a pack that offers them (d8-world, d8-rails) is switched on.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            // d8-world's settings show the defaults of the map of the chosen start: the map Make world sends (Classic is 'vanilla')
            var map = data.Presets.FirstOrDefault(p => p.Id == _wgPreset)?.LuaPreset ?? "vanilla";
            foreach (var group in shown.GroupBy(o => o.Group ?? "More"))
            {
                adv.Children.Add(new TextBlock { Text = group.Key, FontWeight = FontWeight.SemiBold, Foreground = Fg });
                var row = new WrapPanel { Orientation = Orientation.Horizontal };
                foreach (var o in group) row.Children.Add(Field(o.Label, OptionControl(o, ShowCode, map)));
                adv.Children.Add(row);
            }
            left.Children.Add(new Expander { Header = "Advanced", Content = adv, HorizontalAlignment = HorizontalAlignment.Stretch });

            // Packs and add-ons
            left.Children.Add(Heading2("Packs and add-ons"));
            left.Children.Add(new TextBlock
            {
                Text = "Off unless you switch them on. The launcher never downloads them: get one, unzip it, put its folder (the one with resource.lua) in your resources folder and press Check again.",
                Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            });
            var docs = new Button { Content = "How to add your own", FontSize = 11, Padding = new Thickness(8, 2), VerticalAlignment = VerticalAlignment.Center };
            docs.Click += (_, __) => OpenUrl(ResourceLinks.WorldDocs);
            left.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = {
                new TextBlock { Text = "Every resource here that helps make a world shows up by itself. Yours too: give its resource.lua a world_generator block.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 400, VerticalAlignment = VerticalAlignment.Center }, docs } });
            var resPath = LocalServer.ResourcesDir();
            var copyPath = new Button { Content = "Copy", FontSize = 11, Padding = new Thickness(8, 2) };
            copyPath.Click += async (_, __) => { try { if (Clipboard != null) await Clipboard.SetTextAsync(resPath); SetStatus("Resources folder copied: " + resPath); } catch { } };
            var pathText = new TextBlock { Text = ShortPath(resPath), Foreground = Fg, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 };
            ToolTip.SetTip(pathText, resPath);
            left.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new TextBlock { Text = "Resources folder:", Foreground = Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }, pathText, copyPath } });
            void PacksChanged() { ShowCode(); ShowNeedsOff(); }
            foreach (var c in packs) left.Children.Add(PackCard(c, packs, PacksChanged));
            var check = new Button { Content = "Check again" };
            check.Click += (_, __) => { Navigate("worldgen"); SetStatus("Resources folder read again."); };
            var openRes = new Button { Content = "Open the resources folder" };
            openRes.Click += (_, __) => { Directory.CreateDirectory(LocalServer.ResourcesDir()); OpenFolder(LocalServer.ResourcesDir()); };
            left.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { check, openRes } });

            ShowCode();

            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            var leftScroll = new ScrollViewer { Content = left, Width = Bounds.Width >= 1600 ? 640 : 520, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
            g.Children.Add(leftScroll);
            var right = WorldView(made);
            Grid.SetColumn(right, 1); g.Children.Add(right);
            return g;
        }

        private Control OptionControl(WorldOption o, Action changed, string map = null)
        {
            var value = _wgOptions.TryGetValue(o.Id, out var v) ? v : o.DefaultFor(map);
            Control c;
            if (o.Kind == "switch")
            {
                var cb = new CheckBox { IsChecked = value == "true" };
                cb.IsCheckedChanged += (_, __) => { _wgOptions[o.Id] = cb.IsChecked == true ? "true" : "false"; changed(); };
                c = cb;
            }
            else if (o.Kind == "number")
            {
                // Without a value the map leaves it to the game or to the size of the world: the box stays empty until it is filled in.
                var has = decimal.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d);
                var n = new NumericUpDown { Value = has ? d : (decimal?)null, Watermark = has ? null : "automatic", Minimum = (decimal)(o.Min ?? Math.Min(0, (double)d)), Maximum = (decimal)(o.Max ?? Math.Max(100, Math.Abs((double)d) * 10)), Increment = (o.Max ?? 100) <= 1 ? 0.05m : 1m, Width = 140 };
                n.ValueChanged += (_, __) =>
                {
                    if (n.Value is decimal x) _wgOptions[o.Id] = x.ToString(System.Globalization.CultureInfo.InvariantCulture); else _wgOptions.Remove(o.Id);
                    changed();
                };
                c = n;
            }
            else if (o.Kind == "text")
            {
                var t = new TextBox { Text = value ?? "", Width = 180, MaxLength = 100 };
                t.TextChanged += (_, __) => { var x = (t.Text ?? "").Replace("\"", ""); _wgOptions[o.Id] = x; changed(); };
                c = t;
            }
            else
            {
                var box = new ComboBox { MinWidth = 140 };
                foreach (var ch in o.Choices) box.Items.Add(ch);
                box.SelectedItem = value;
                box.SelectionChanged += (_, __) => { if (box.SelectedItem is string s) { _wgOptions[o.Id] = s; changed(); } };
                c = box;
            }
            if (!string.IsNullOrEmpty(o.Help)) ToolTip.SetTip(c, o.Help);
            return c;
        }

        /// <summary>Switches a pack on or off; on switches the others of its group off (one railway at a time).</summary>
        private void SwitchPack(List<PackCheck> packs, string id, bool on)
        {
            if (!on) { _wgPacksOn.Remove(id); return; }
            var c = packs.FirstOrDefault(x => x.Pack.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (c?.Group != null)
                foreach (var o in packs.Where(o => o != c && string.Equals(o.Group, c.Group, StringComparison.OrdinalIgnoreCase))) _wgPacksOn.Remove(o.Pack.Id);
            _wgPacksOn.Add(id);
        }

        private Control PackCard(PackCheck c, List<PackCheck> packs, Action changed)
        {
            var p = c.Pack;
            var ok = c.State == PackState.Found;
            var sw = new ToggleSwitch { IsChecked = ok && _wgPacksOn.Contains(p.Id), IsEnabled = ok, OnContent = "On", OffContent = "Off", VerticalAlignment = VerticalAlignment.Top };
            var text = new StackPanel { Spacing = 3 };
            text.Children.Add(new TextBlock { Text = c.Name, FontWeight = FontWeight.SemiBold, FontSize = 15, Foreground = Fg });
            if (c.Info != null && c.Resource != null && !c.Name.Equals(c.Resource, StringComparison.OrdinalIgnoreCase))
                text.Children.Add(new TextBlock { Text = "Folder: " + c.Resource, Foreground = Muted, FontSize = 11 });
            if (!string.IsNullOrEmpty(p.What)) text.Children.Add(new TextBlock { Text = p.What, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock { Text = c.Line, FontSize = 12, Foreground = ok ? Good : c.State == PackState.NotFound ? Muted : Warn, TextWrapping = TextWrapping.Wrap });
            if (ok && c.SameGroup.Count > 0)
                text.Children.Add(new TextBlock { Text = $"Does the same job as {string.Join(", ", c.SameGroup)}: one of them can be on.", FontSize = 12, Foreground = Warn, TextWrapping = TextWrapping.Wrap });
            if (ok && c.Switch == null && c.Info != null && c.Info.WorldScripts && !p.Id.Equals("d8-world", StringComparison.OrdinalIgnoreCase))
                text.Children.Add(new TextBlock { Text = "It has no switch for the launcher: when it is on, it decides itself what it adds.", FontSize = 11, Foreground = Muted, TextWrapping = TextWrapping.Wrap });
            if (c.Info != null) foreach (var n in c.Info.Notes.Take(3)) text.Children.Add(new TextBlock { Text = "resource.lua: " + n, FontSize = 11, Foreground = Warn, TextWrapping = TextWrapping.Wrap });

            // its own settings, shown when it is on
            var settings = new WrapPanel { Orientation = Orientation.Horizontal, IsVisible = sw.IsChecked == true };
            if (ok && c.Info != null)
                foreach (var po in c.Info.Options)
                {
                    var wo = new WorldOption { Id = c.Resource + "/" + po.Set, Label = po.Label, Kind = po.Kind, Default = po.Default, Min = po.Min, Max = po.Max, Choices = po.Choices, Help = po.Help };
                    settings.Children.Add(new StackPanel { Spacing = 4, Margin = new Thickness(0, 4, 14, 4), Children = { new TextBlock { Text = po.Label, Foreground = Muted, FontSize = 12 }, OptionControl(wo, changed) } });
                }
            sw.IsCheckedChanged += (_, __) =>
            {
                var on = sw.IsChecked == true;
                var before = _wgPacksOn.ToList();
                SwitchPack(packs, p.Id, on);
                changed();
                if (on && before.Any(x => !_wgPacksOn.Contains(x))) Navigate("worldgen"); else settings.IsVisible = on;
            };
            if (settings.Children.Count > 0) text.Children.Add(settings);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            var get = GetButtons(p);
            if (get.Children.Count > 0) buttons.Children.Add(get);
            else if (!ok && c.Info == null) buttons.Children.Add(new TextBlock { Text = "Not public yet", Foreground = Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var open = new Button { Content = "Open the folder" };
            var dir = c.Dir ?? LocalServer.ResourcesDir();
            open.Click += (_, __) => { Directory.CreateDirectory(dir); OpenFolder(dir); };
            buttons.Children.Add(open);
            text.Children.Add(buttons);
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            g.Children.Add(text);
            Grid.SetColumn(sw, 1); g.Children.Add(sw);
            return Card(g);
        }

        /// <summary>Where to get a pack: its page on Nexus first, its GitHub page second. Links only: the launcher never downloads it.</summary>
        private StackPanel GetButtons(GenPack p)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (p?.Nexus is int id)
            {
                var nexus = new Button { Content = "Get it on Nexus" };
                nexus.Click += (_, __) => OpenUrl(ResourceLinks.Nexus(id));
                row.Children.Add(nexus);
            }
            if (WorldGen.GitHubPage(p) is string page)
            {
                var github = new Button { Content = "GitHub" };
                ToolTip.SetTip(github, page);
                github.Click += (_, __) => OpenUrl(page);
                row.Children.Add(github);
            }
            return row;
        }

        private Control WorldView(List<MadeWorld> made)
        {
            var w = made.FirstOrDefault(x => x.Name == _wgWorld);
            var dock = new DockPanel { Margin = new Thickness(6, 16, 20, 20) };

            var head = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 10) };
            if (made.Count > 0)
            {
                var pick = new ComboBox { MinWidth = 260 };
                foreach (var m in made) pick.Items.Add(m.Name);
                pick.SelectedItem = _wgWorld;
                pick.SelectionChanged += (_, __) => { if (pick.SelectedItem is string s && s != _wgWorld) { _wgWorld = s; Navigate("worldgen"); } };
                head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = "Your worlds", Foreground = Muted, VerticalAlignment = VerticalAlignment.Center }, pick } });
            }
            DockPanel.SetDock(head, Dock.Top); dock.Children.Add(head);

            // Steps of the making, with their times
            if (_wgSteps.Count > 0 || _wgStepNow != null)
            {
                var steps = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 0, 8) };
                foreach (var (step, took) in _wgSteps) steps.Children.Add(new TextBlock { Text = $"✓ {step}  {took.TotalSeconds:0} s", Foreground = Good, FontSize = 12 });
                if (_wgStepNow != null) steps.Children.Add(new TextBlock { Text = "… " + _wgStepNow, Foreground = Fg, FontSize = 12 });
                DockPanel.SetDock(steps, Dock.Top); dock.Children.Add(steps);
            }

            if (w != null)
            {
                var info = new StackPanel { Spacing = 6, Margin = new Thickness(0, 10, 0, 0) };
                info.Children.Add(new TextBlock { Text = w.Name, FontSize = 20, FontWeight = FontWeight.SemiBold, FontFamily = Heading, Foreground = Fg });
                info.Children.Add(new TextBlock { Text = string.Join("  ·  ", new[] { w.Size > 0 ? SizeText(w.Size) : null, w.Seed != null ? "seed " + w.Seed : null, "made " + w.Made.ToLocalTime().ToString("d MMM HH:mm") }.Where(x => x != null)), Foreground = Muted, FontSize = 12 });
                var play = new Button { Content = "Play", Background = Accent, Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, Padding = new Thickness(20, 8), IsEnabled = !_busy, Tag = "play" };
                var name = w.Name;
                play.Click += async (_, __) =>
                {
                    var game = NewGameName(LocalServer.Saves());
                    await PlaySingleplayer(new LocalServerOptions { World = name, GameName = game });
                };
                _playButtons.Add(play);
                var server = new Button { Content = "Use on my server" };
                server.Click += async (_, __) => await UseOnServer(w);
                var another = new Button { Content = "Make another" };
                another.Click += (_, __) => { _wgSeed = WorldGen.RandomSeed(); Navigate("worldgen"); };
                var del = new Button { Content = "Delete", Foreground = Warn };
                del.Click += async (_, __) => await DeleteWorld(w);
                var folder = new Button { Content = "Open the folder" };
                folder.Click += (_, __) => OpenFolder(w.Dir);
                info.Children.Add(new WrapPanel { Orientation = Orientation.Horizontal, Children = { play, Spaced(server), Spaced(another), Spaced(folder), Spaced(del) } });
                DockPanel.SetDock(info, Dock.Bottom); dock.Children.Add(info);
            }

            // The map drawn from the world's own files (kept beside the worlds), and the facts beside it.
            var image = new Image { Stretch = Stretch.Uniform };
            var placeholder = new TextBlock
            {
                Text = w == null ? "No world made yet.\nChoose a start, a seed and a size, and press Make world." : "Drawing the map…",
                Foreground = Muted, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            };
            var facts = new StackPanel { Spacing = 6, Margin = new Thickness(14, 0, 0, 0), Width = 230 };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            grid.Children.Add(new Border { Child = new Panel { Children = { placeholder, image } }, Background = Brush.Parse("#0d0a08"), BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(8) });
            Grid.SetColumn(facts, 1); grid.Children.Add(facts);
            dock.Children.Add(grid);
            if (w != null)
            {
                var dir = w.Dir;
                var madeInfo = WorldGen.ReadMadeInfo().TryGetValue(w.Name, out var mi) ? mi : null;
                Task.Run(() => { try { return WorldMap.Cached(dir); } catch { return (null, null); } }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
                {
                    var (png, f) = t.Result;
                    if (png == null) { placeholder.Text = "This world's files could not be read for a map."; return; }
                    try { image.Source = new Bitmap(png); placeholder.IsVisible = false; } catch { }
                    FillFacts(facts, w, f, madeInfo);
                }));
            }
            return dock;
        }

        private void FillFacts(StackPanel p, MadeWorld w, MapFacts f, Dictionary<string, string> made)
        {
            p.Children.Clear();
            void Fact(string label, string value)
            {
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                g.Children.Add(new TextBlock { Text = label, Foreground = Muted, FontSize = 13 });
                var v = new TextBlock { Text = value, Foreground = Fg, FontSize = 13, FontWeight = FontWeight.SemiBold };
                Grid.SetColumn(v, 1); g.Children.Add(v);
                p.Children.Add(g);
            }
            p.Children.Add(new TextBlock { Text = "In this world", FontWeight = FontWeight.SemiBold, FontSize = 15, Foreground = Fg, FontFamily = Heading });
            if (f.Size > 0) Fact("Size", SizeText(f.Size));
            Fact("Towns", f.Towns.ToString());
            Fact("Buildings", f.Buildings.ToString("N0"));
            Fact("Places in the wild", f.Wilderness.ToString());
            Fact("Traders", f.Traders.ToString());
            if (made != null && made.TryGetValue("seconds", out var sec)) Fact("Made in", sec + " s");
            if (f.TraderSpots.Count > 0)
                p.Children.Add(new TextBlock { Text = string.Join(", ", f.TraderSpots.GroupBy(t => t.Name).OrderByDescending(g => g.Count()).Select(g => $"{char.ToUpperInvariant(g.Key[0])}{g.Key.Substring(1)} {g.Count()}")), Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            p.Children.Add(new TextBlock { Text = "Biomes", FontWeight = FontWeight.SemiBold, Foreground = Fg, Margin = new Thickness(0, 8, 0, 0) });
            foreach (var b in f.Biomes)
            {
                var c = WorldMap.BiomeColours.First(x => x.name == b.Key).muted;
                var bar = new Border { Background = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)), Height = 8, Width = Math.Max(2, 120 * b.Value), HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(1), VerticalAlignment = VerticalAlignment.Center };
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("90,*,Auto") };
                row.Children.Add(new TextBlock { Text = char.ToUpperInvariant(b.Key[0]) + b.Key.Substring(1), Foreground = Muted, FontSize = 12 });
                Grid.SetColumn(bar, 1); row.Children.Add(bar);
                var pct = new TextBlock { Text = (b.Value * 100).ToString("0") + " %", Foreground = Fg, FontSize = 12 };
                Grid.SetColumn(pct, 2); row.Children.Add(pct);
                p.Children.Add(row);
            }
            p.Children.Add(new TextBlock { Text = "On the map", FontWeight = FontWeight.SemiBold, Foreground = Fg, Margin = new Thickness(0, 8, 0, 0) });
            void Key(uint c, string text, bool round)
            {
                var swatch = new Border { Width = round ? 10 : 18, Height = round ? 10 : 4, CornerRadius = new CornerRadius(round ? 5 : 1), Background = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)), VerticalAlignment = VerticalAlignment.Center };
                p.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new Border { Width = 18, Child = swatch }, new TextBlock { Text = text, Foreground = Muted, FontSize = 12 } } });
            }
            Key(WorldMap.Trader, "Trader", true);
            Key(WorldMap.Town, "Building", true);
            Key(WorldMap.Road, "Road", false);
            Key(WorldMap.Water, "Water", false);
            p.Children.Add(new TextBlock { Text = "Counted from the world's own files. Town names are not in them.", Foreground = Muted, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        }

        /// <summary>A short form of a long path: the home folder as ~.</summary>
        private static string ShortPath(string path)
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return !string.IsNullOrEmpty(home) && path.StartsWith(home) ? "~" + path.Substring(home.Length) : path;
        }

        private static readonly Dictionary<string, Bitmap> _presetPictures = new Dictionary<string, Bitmap>();

        /// <summary>
        /// The picture of a preset card: the launcher's own (Assets/presets/&lt;id&gt;.png, made from a real map), else the map
        /// picture d8-world has beside the preset (presets/&lt;name&gt;.png or .jpg), else null.
        /// </summary>
        private static Bitmap PresetPicture(WorldPreset p, List<PackCheck> packs)
        {
            var own = EmbeddedPresetPicture(p.Id);
            if (own != null || p.LuaPreset == null) return own;
            var d8 = packs.FirstOrDefault(c => c.Pack.Id.Equals("d8-world", StringComparison.OrdinalIgnoreCase) && c.State == PackState.Found);
            var file = WorldGen.PresetPictureFile(d8?.Dir, p.LuaPreset);
            if (file == null) return null;
            string key;
            try { key = file + "|" + File.GetLastWriteTimeUtc(file).Ticks; } catch { return null; }
            if (_presetPictures.TryGetValue(key, out var b)) return b;
            try { using var s = File.OpenRead(file); b = Bitmap.DecodeToWidth(s, 392); }   // twice the card's width, never the full picture
            catch { b = null; }
            return _presetPictures[key] = b;
        }

        private static Bitmap EmbeddedPresetPicture(string id)
        {
            if (_presetPictures.TryGetValue(id, out var b)) return b;
            try
            {
                using var s = typeof(MainWindow).Assembly.GetManifestResourceStream("preset-" + id + ".png");
                b = s == null ? null : new Bitmap(s);
            }
            catch { b = null; }
            return _presetPictures[id] = b;
        }

        private static Control Spaced(Control c) { c.Margin = new Thickness(8, 0, 0, 0); return c; }

        private async Task UseOnServer(MadeWorld w)
        {
            var top = TopLevel.GetTopLevel(this);
            var file = top == null ? null : await top.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions { Title = "Save the world as a zip", SuggestedFileName = w.Name + ".zip", DefaultExtension = "zip" });
            var path = file?.TryGetLocalPath();
            if (path == null) return;
            SetStatus("Packing " + w.Name + "…", busyIndicator: true);
            try { await Task.Run(() => WorldGen.Zip(w.Dir, path)); }
            catch (Exception e) { SetStatus("The zip could not be made: " + e.Message, warn: true); return; }
            var lines = WorldGen.ServerLines(w.Name);
            try { if (Clipboard != null) await Clipboard.SetTextAsync(lines); } catch { }
            SetStatus($"Saved {Path.GetFileName(path)}. Unzip it in your server's GeneratedWorlds folder; the lines for day8.cfg are on the clipboard.");
        }

        private async Task DeleteWorld(MadeWorld w)
        {
            var saves = LocalServer.Saves().Where(s => s.World.Equals(w.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            var ask = saves.Count > 0 ? $"{saves.Count} saved game(s) play in {w.Name}; they cannot be played without it. Delete the world anyway?" : $"Delete {w.Name}? This cannot be undone.";
            if (!await AskYesNo("Delete world", ask)) return;
            if (WorldGen.Delete(w.Dir)) { _wgWorld = null; SetStatus("Deleted " + w.Name + "."); }
            else SetStatus("Not deleted: only worlds in the generator's own folder are deleted here.", warn: true);
            Navigate("worldgen");
        }

        private async Task<bool> AskYesNo(string title, string text)
        {
            var tcs = new TaskCompletionSource<bool>();
            var d = new Window { Title = title, Width = 460, SizeToContent = SizeToContent.Height, Background = Bg, WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false };
            var yes = new Button { Content = "Delete", Background = Accent, Foreground = Brushes.White };
            var no = new Button { Content = "Keep it" };
            yes.Click += (_, __) => { tcs.TrySetResult(true); d.Close(); };
            no.Click += (_, __) => { tcs.TrySetResult(false); d.Close(); };
            d.Closed += (_, __) => tcs.TrySetResult(false);
            d.Content = new StackPanel { Margin = new Thickness(20), Spacing = 14, Children = { new TextBlock { Text = text, Foreground = Fg, TextWrapping = TextWrapping.Wrap }, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { no, yes } } } };
            _ = d.ShowDialog(this);
            return await tcs.Task;
        }

        /// <summary>Makes the world with the game's own server (<see cref="WorldGen.MakeAsync"/>): the chosen seed and size, only the packs that are on.</summary>
        private async Task MakeWorld()
        {
            if (_busy) return;
            // What is made must be the chosen start: a drawn map only in the size it is drawn for, and every pack it needs
            // switched on (without it that start is left out and the game makes its own world).
            var packs = WorldGen.CheckPacks(LocalServer.ResourcesDir());
            var allPresets = WorldGen.Data.Presets.Concat(WorldGen.PackPresets(packs)).ToList();
            var chosenStart = allPresets.FirstOrDefault(p => p.Id == _wgPreset);
            if ((WorldGen.SizeMismatch(chosenStart, _wgSize) ?? WorldGen.NeedsOff(chosenStart, _wgPacksOn, packs)) is string wrongStart) { SetStatus(wrongStart, warn: true); return; }
            _game = await Task.Run(() => _settings.Detect());
            if (_game.GameExe == null || (!GameInstall.IsWindows && _game.ProtonPath == null))
            {
                ShowError(new LaunchFailure("you", "7 Days to Die cannot be found yet", string.Join("\n", _game.Problems),
                    _game.Problems.Concat(new[] { "The world is made by the game's own server, so the game must be installed. Settings shows what the launcher found." }).ToArray()), () => MakeWorld());
                return;
            }
            if (!_game.PrefixReady) { SetStatus(GameInstall.PrefixProblem, warn: true); return; }
            if (LocalServer.Running() != null) { SetStatus("Your own world's server still runs: stop it on the Singleplayer page first.", warn: true); return; }
            if (GameStarter.AlreadyRunning()) { SetStatus("7 Days to Die is running: close it first, the world is made with the same game files.", warn: true); return; }
            // d8-world on: its one day8.cfg line, with the preset of the card and only what was changed under Advanced.
            var lines = new List<string>();
            if (_wgPacksOn.Contains("d8-world"))
            {
                var preset = WorldGen.Data.Presets.FirstOrDefault(p => p.Id == _wgPreset)?.LuaPreset ?? "vanilla";
                lines.Add(WorldGen.D8WorldLine(preset, _wgOptions, WorldGen.Data.Options));
            }
            // every other pack that is on: its switch, the start it adds when that one is chosen, and its changed settings
            lines.AddRange(WorldGen.PackLines(packs.Where(c => _wgPacksOn.Contains(c.Pack.Id) && !c.Pack.Id.Equals("d8-world", StringComparison.OrdinalIgnoreCase)), _wgOptions, allPresets.FirstOrDefault(p => p.Id == _wgPreset)));
            var o = WorldGen.MakeOptions(_wgSeed, _wgSize, _wgPacksOn.Select(id => packs.FirstOrDefault(c => c.Pack.Id == id)?.Resource).Where(r => r != null), lines);
            _wgSteps.Clear();
            _wgCancel = new CancellationTokenSource();
            SetBusy(true);
            try
            {
                _wgStepNow = "Getting Day8 ready";
                Navigate("worldgen");
                var sw = Stopwatch.StartNew();
                var (coreDir, coreVersion) = await Day8Profile.EnsureDay8Core(t => Dispatcher.UIThread.Post(() => SetStatus(t, busyIndicator: true)), null, SelfUpdate.NormalizeChannel(_settings.UpdateChannel));
                var shadow = await Task.Run(() => Day8Profile.Prepare(_game, coreDir, new string[0], out _));
                _wgSteps.Add(("Getting Day8 ready", sw.Elapsed));
                var r = await WorldGen.MakeAsync(_game, shadow, o, coreVersion, name => Dispatcher.UIThread.Post(() =>
                {
                    _wgStepNow = name;
                    SetStatus(name + "…", busyIndicator: true);
                    if (_view == "worldgen") Navigate("worldgen");
                }), _wgCancel.Token);
                _wgSteps.AddRange(r.Steps.Select(x => (x.Name, x.Took)));
                _wgStepNow = null;
                if (r.World != null)
                {
                    _wgWorld = r.World;
                    WorldGen.SaveMadeInfo(r.World, r.Total + _wgSteps[0].took, o.WorldGenSeed, _wgPreset);
                    SetStatus($"{r.World} is made, in {(r.Total + _wgSteps[0].took).TotalSeconds:0} s." + (r.Error != null ? " " + r.Error : ""), warn: r.Error != null);
                }
                else SetStatus(r.Cancelled ? "Stopped: no world was made." : "The world was not made: " + r.Error + (r.Log != null ? " (log: " + r.Log + ")" : ""), warn: !r.Cancelled);
            }
            catch (Exception e) { _wgStepNow = null; SetStatus("The world was not made: " + e.Message, warn: true); }
            finally
            {
                _wgCancel = null;
                SetBusy(false);
                if (_view == "worldgen") Navigate("worldgen");
            }
        }
    }
}
