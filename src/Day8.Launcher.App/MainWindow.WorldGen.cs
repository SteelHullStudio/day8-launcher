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
        private MakeProgress _wgProgress;        // while a world is made: how far it is
        private Action _wgTick;                  // brings the page's own bar and lines up to date

        /// <summary>For --screenshot --worldgen as well: "making" shows the page while a world is made, another word the map zoomed in on that building.</summary>
        public void ShowWorldGen(string sample = null)
        {
            _wgSample = sample;
            if (sample != null)
            {
                var packs = WorldGen.PagePacks(WorldGen.CheckPacks(LocalServer.ResourcesDir()));
                if (WorldGen.Starts(packs).FirstOrDefault(p => p.Name == "Great lake") is WorldPreset great) ChooseStart(great, packs);
            }
            if (sample == "making")
            {
                _wgProgress = new MakeProgress(12288, true, "d8-rails"); _wgMaking = "Making Great lake, 12 km (12288), seed dbtb-qfngt";
                _wgProgress.Next("land", 9); _wgProgress.Next("towns", 60); _wgProgress.Next("buildings", 110); _wgProgress.Next("finish", 117); _wgProgress.Feed(null, 170);
            }
            Navigate("worldgen");
        }
        private string _wgSample;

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
            var packs = WorldGen.PagePacks(WorldGen.CheckPacks(LocalServer.ResourcesDir()));
            // A pack that is not there (any more) cannot stay on.
            _wgPacksOn.RemoveWhere(id => !packs.Any(c => c.Pack.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && c.State == PackState.Found));
            var allPresets = WorldGen.Starts(packs);
            _wgPreset = WorldGen.StartId(_wgPreset, allPresets) ?? "classic";
            var chosenPreset = allPresets.FirstOrDefault(x => x.Id == _wgPreset);
            if (chosenPreset?.Size != null) _wgSize = WorldGen.FitSize(chosenPreset, _wgSize);      // a drawn map has one size, whatever was kept or pasted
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
                body.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeight.SemiBold, FontSize = 15, Foreground = Fg, TextWrapping = TextWrapping.Wrap });
                body.Children.Add(new TextBlock { Text = p.What, Foreground = Muted, FontSize = 11, TextWrapping = TextWrapping.Wrap });
                if (p.Size is int drawnFor) body.Children.Add(new TextBlock { Text = $"Map of {drawnFor / 1024} km ({drawnFor})", Foreground = Fg, FontSize = 11 });
                else if (p.Sizes.Count > 0) body.Children.Add(new TextBlock { Text = $"{p.Sizes.Min() / 1024} to {p.Sizes.Max() / 1024} km", Foreground = Muted, FontSize = 11 });
                else if (p.LuaPreset != null) body.Children.Add(new TextBlock { Text = "Any size", Foreground = Muted, FontSize = 11 });
                if (missing.Count > 0) body.Children.Add(new TextBlock { Text = "Needs " + string.Join(", ", missing), Foreground = Warn, FontSize = 11 });
                var b = new Button
                {
                    Content = body, Padding = new Thickness(12, 10), Margin = new Thickness(0, 0, 8, 8), IsEnabled = missing.Count == 0,
                    Background = on ? Brush.Parse("#2a1d16") : Panel, BorderBrush = on ? Accent : Line, BorderThickness = new Thickness(on ? 2 : 1),
                    VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
                };
                var id = p.Id;
                b.Click += (_, __) => { ChooseStart(allPresets.First(x => x.Id == id), packs); Navigate("worldgen"); };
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
            if (chosenPreset?.Size != null) { size.IsEnabled = false; ToolTip.SetTip(size, chosenPreset.Name + " is a drawn map: it has this one size."); ToolTip.SetShowOnDisabled(size, true); }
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
            var map = chosenPreset?.LuaPreset ?? "vanilla";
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

        /// <summary>Takes a start: what it needs goes on, another map goes off, and the size becomes one it is made for.</summary>
        private void ChooseStart(WorldPreset chosen, List<PackCheck> packs)
        {
            _wgPreset = chosen.Id;
            var on = WorldGen.PacksFor(chosen, _wgPacksOn, packs);
            _wgPacksOn.Clear();
            foreach (var x in on) _wgPacksOn.Add(x);
            _wgSize = WorldGen.FitSize(chosen, _wgSize);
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
                // a map pack that goes on is a start that is chosen: with its size and with d8-world
                if (on && "map".Equals(c.Group, StringComparison.OrdinalIgnoreCase) && WorldGen.Starts(packs).FirstOrDefault(x => x.PackFolder == c.Resource) is WorldPreset its)
                {
                    ChooseStart(its, packs); Navigate("worldgen");
                    return;
                }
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

            // While a world is made: how far it is, in the place of the map
            if (_wgProgress != null)
            {
                dock.Children.Add(ProgressView(_wgProgress));
                return dock;
            }
            _wgTick = null;
            // The steps of the last making, with their times
            if (_wgSteps.Count > 0)
            {
                var steps = new TextBlock { Text = "✓ " + string.Join("  ·  ", _wgSteps.Where(x => x.took.TotalSeconds >= 0.5).Select(x => $"{x.step} {x.took.TotalSeconds:0} s")), Foreground = Good, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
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
            var map = new MapView();
            var placeholder = new TextBlock
            {
                Text = w == null ? "No world made yet.\nChoose a start, a seed and a size, and press Make world." : "Drawing the map…",
                Foreground = Muted, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            };
            var facts = new StackPanel { Spacing = 6 };
            var place = new StackPanel { Spacing = 6, IsVisible = false, Margin = new Thickness(0, 0, 0, 12) };
            var side = new ScrollViewer { Content = new StackPanel { Children = { place, facts } }, Margin = new Thickness(14, 0, 0, 0), Width = 250, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            Button Small(string text, string tip, Action does) { var z = new Button { Content = text, Padding = new Thickness(11, 4), Background = Panel }; ToolTip.SetTip(z, tip); z.Click += (_, __) => does(); return z; }
            var zoom = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, IsVisible = false,
                Children = { Small("+", "Zoom in (or turn the mouse wheel)", () => map.Zoom(1.8)), Small("−", "Zoom out", () => map.Zoom(1 / 1.8)), Small("Whole map", "Show the whole map again", map.Whole) },
            };
            grid.Children.Add(new Border { Child = new Panel { Children = { placeholder, map, zoom } }, Background = Brush.Parse("#0d0a08"), BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(8) });
            Grid.SetColumn(side, 1); grid.Children.Add(side);
            dock.Children.Add(grid);
            if (w != null)
            {
                var dir = w.Dir;
                var madeInfo = WorldGen.ReadMadeInfo().TryGetValue(w.Name, out var mi) ? mi : null;
                Task.Run(() => { try { return WorldMap.Cached(dir); } catch { return (null, null); } }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
                {
                    var (png, f) = t.Result;
                    if (png == null) { placeholder.Text = "This world's files could not be read for a map."; return; }
                    try { map.Show(new Bitmap(png), f.Size); placeholder.IsVisible = false; zoom.IsVisible = true; } catch { }
                    FillFacts(facts, w, f, madeInfo);
                }));
                // the buildings and the towns, to point at: from the world's files and the player's own game
                var game = _game?.GameDir;
                map.Picked += x => FillPlace(place, x, game);
                Task.Run(() => { try { return (WorldPlaces.Buildings(dir, game), WorldPlaces.Towns(dir), WorldMap.Rails(dir), WorldPlaces.Titles(game)); } catch { return (new List<MapPlace>(), new List<MapTown>(), null, new Dictionary<string, string>()); } })
                    .ContinueWith(t => Dispatcher.UIThread.Post(() =>
                    {
                        var (places, towns, rails, titles) = t.Result;
                        map.TitleOf = x => titles.TryGetValue(x.Id, out var name) ? name : x.Id;
                        map.Show(places, towns, rails);
                        if (_wgSample != null) map.ShowSample(_wgSample, 14);
                    }));
            }
            return dock;
        }

        /// <summary>The making of a world: the bar, what is going on, how long it still takes, and every step.</summary>
        private Control ProgressView(MakeProgress m)
        {
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 10, Foreground = Accent, HorizontalAlignment = HorizontalAlignment.Stretch };
            var part = new TextBlock { FontSize = 34, FontWeight = FontWeight.Bold, FontFamily = Heading, Foreground = Fg };
            var now = new TextBlock { FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = Fg, TextWrapping = TextWrapping.Wrap };
            var time = new TextBlock { FontSize = 13, Foreground = Muted };
            var list = new StackPanel { Spacing = 5, Margin = new Thickness(0, 14, 0, 0) };
            var rows = m.Stages.Select(x => { var t = new TextBlock { FontSize = 13 }; list.Children.Add(t); return t; }).ToList();
            _wgTick = () =>
            {
                bar.Value = m.Part; part.Text = $"{m.Part * 100:0} %";
                now.Text = m.At < m.Stages.Count ? m.Stages[m.At].Name + "…" : "The world is ready";
                time.Text = string.Join("  ·  ", new[] { MakeProgress.LeftText(m.Left), MakeProgress.Clock(m.Seconds) + " so far" }.Where(x => x != null));
                for (int i = 0; i < rows.Count; i++)
                {
                    var x = m.Stages[i];
                    rows[i].Text = (i < m.At ? "✓  " : i == m.At ? "▸  " : "·   ") + x.Name + (x.Took is double t ? $"   {t:0} s" : "");
                    rows[i].Foreground = i < m.At ? Good : i == m.At ? Fg : Muted;
                    rows[i].FontWeight = i == m.At ? FontWeight.SemiBold : FontWeight.Normal;
                }
            };
            _wgTick();
            return new Border
            {
                Background = Brush.Parse("#0d0a08"), BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(30),
                Child = new StackPanel
                {
                    Spacing = 8, MaxWidth = 560, VerticalAlignment = VerticalAlignment.Center,
                    Children = { new TextBlock { Text = _wgMaking ?? "Making your world", FontSize = 14, Foreground = Muted, TextWrapping = TextWrapping.Wrap }, part, bar, now, time, list },
                },
            };
        }

        private string _wgMaking;                // what is being made, in one line

        /// <summary>What the player's own game says about the building that was picked on the map.</summary>
        private void FillPlace(StackPanel p, MapPlace x, string game)
        {
            p.Children.Clear();
            p.IsVisible = x != null;
            if (x == null) return;
            var i = WorldPlaces.Info(x.Id, game);
            if (i.Picture != null)
                try
                {
                    using var f = File.OpenRead(i.Picture);
                    p.Children.Add(new Border { Child = new Image { Source = Bitmap.DecodeToWidth(f, 480), Stretch = Stretch.UniformToFill, Height = 140 }, CornerRadius = new CornerRadius(2), ClipToBounds = true });
                }
                catch { }
            p.Children.Add(new TextBlock { Text = i.Title, FontWeight = FontWeight.SemiBold, FontSize = 16, Foreground = Fg, FontFamily = Heading, TextWrapping = TextWrapping.Wrap });
            void Fact(string label, string value)
            {
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                g.Children.Add(new TextBlock { Text = label, Foreground = Muted, FontSize = 13, Margin = new Thickness(0, 0, 10, 0) });
                var v = new TextBlock { Text = value, Foreground = Fg, FontSize = 13, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right };
                Grid.SetColumn(v, 1); g.Children.Add(v);
                p.Children.Add(g);
            }
            if (i.Tier > 0) Fact("Difficulty", new string('★', Math.Min(6, i.Tier)) + $"  tier {i.Tier}");
            if (i.Width > 0) Fact("Size", $"{i.Width} × {i.Depth} m, {i.Height} high");
            if (i.SleeperGroups > 0) Fact("Zombies", i.SleeperGroups == 1 ? "in 1 place" : $"in {i.SleeperGroups} places");
            if (i.Quests.Count > 0) Fact("Quests", string.Join(", ", i.Quests));
            Fact("Place", $"{Math.Abs(x.X):0} {(x.X < 0 ? "W" : "E")}, {Math.Abs(x.Z):0} {(x.Z < 0 ? "S" : "N")}");
            var id = new TextBox { Text = x.Id, IsReadOnly = true, FontSize = 11, Foreground = Muted };
            ToolTip.SetTip(id, "Its name in the game's files");
            p.Children.Add(id);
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
            if (f.RailKm > 0) { Fact("Railway", f.RailKm.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " km"); Fact("Stations", f.Stations.ToString()); }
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
            if (f.RailKm > 0) { Key(WorldMap.RailLight, "Railway", false); Key(WorldMap.Station, "Station", true); }
            p.Children.Add(new TextBlock { Text = "Turn the mouse wheel to zoom in, drag to move, click a building to see what it is.", Foreground = Muted, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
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
            var packs = WorldGen.PagePacks(WorldGen.CheckPacks(LocalServer.ResourcesDir()));
            var allPresets = WorldGen.Starts(packs);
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
            var o = WorldGen.MakeOptions(_wgSeed, _wgSize, WorldGen.InOrder(packs.Where(c => _wgPacksOn.Contains(c.Pack.Id))).Select(c => c.Resource).Where(r => r != null), lines);
            var railway = packs.FirstOrDefault(c => _wgPacksOn.Contains(c.Pack.Id) && "railway".Equals(c.Group, StringComparison.OrdinalIgnoreCase))?.Resource;
            _wgMaking = $"Making {(chosenStart == null || chosenStart.Id == "classic" ? "a world" : chosenStart.Name)}, {SizeText(_wgSize)}, seed {_wgSeed}";
            _wgSteps.Clear();
            _wgCancel = new CancellationTokenSource();
            SetBusy(true);
            try
            {
                _wgProgress = new MakeProgress(_wgSize, o.Ensure.Count > 0, railway, await Task.Run(() => WorldGen.LastPace()));
                Navigate("worldgen");
                var sw = Stopwatch.StartNew();
                var (coreDir, coreVersion) = await Day8Profile.EnsureDay8Core(t => Dispatcher.UIThread.Post(() => SetStatus(t, busyIndicator: true)), null, SelfUpdate.NormalizeChannel(_settings.UpdateChannel));
                var shadow = await Task.Run(() => Day8Profile.Prepare(_game, coreDir, new string[0], out _));
                _wgSteps.Add(("Getting Day8 ready", sw.Elapsed));
                var r = await WorldGen.MakeAsync(_game, shadow, o, coreVersion, null, _wgCancel.Token, progress: _wgProgress, tick: m => Dispatcher.UIThread.Post(() =>
                {
                    if (_wgProgress != m) return;                    // it ended in the meantime
                    _wgTick?.Invoke();
                    SetStatus($"Making the world: {m.Part * 100:0} %" + (MakeProgress.LeftText(m.Left) is string left ? ", " + left : ""), busyIndicator: true);
                }));
                _wgProgress = null;
                _wgSteps.AddRange(r.Steps.Select(x => (x.Name, x.Took)));
                if (r.World != null)
                {
                    _wgWorld = r.World;
                    WorldGen.SaveMadeInfo(r.World, r.Total + _wgSteps[0].took, o.WorldGenSeed, _wgPreset);
                    SetStatus($"{r.World} is made, in {(r.Total + _wgSteps[0].took).TotalSeconds:0} s." + (r.Error != null ? " " + r.Error : ""), warn: r.Error != null);
                }
                else SetStatus(r.Cancelled ? "Stopped: no world was made." : "The world was not made: " + r.Error + (r.Log != null ? " (log: " + r.Log + ")" : ""), warn: !r.Cancelled);
            }
            catch (Exception e) { SetStatus("The world was not made: " + e.Message, warn: true); }
            finally
            {
                _wgCancel = null; _wgProgress = null; _wgTick = null;
                SetBusy(false);
                if (_view == "worldgen") Navigate("worldgen");
            }
        }
    }
}
