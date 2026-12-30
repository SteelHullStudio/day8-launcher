using System;
using Day8.Checks;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Day8.Launcher.App
{
    /// <summary>
    /// The Day8 Launcher window: server browser, server details with Play, direct connect,
    /// play without a server, and settings. Built in code (no XAML) to keep it small.
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        private static readonly IBrush Bg = Brush.Parse("#130f0c");
        private static readonly IBrush Panel = Brush.Parse("#1a1512");
        private static readonly IBrush Line = Brush.Parse("#2a231e");
        private static readonly IBrush Muted = Brush.Parse("#a89c90");
        private static readonly IBrush Fg = Brush.Parse("#f5ebe2");
        private static readonly IBrush Accent = Brush.Parse("#e3561a");
        private static readonly IBrush Good = Brush.Parse("#8fcf3c");
        private static readonly IBrush Warn = Brush.Parse("#f0a46a");
        // DAY8 Minimal Dark (day8-core branding/day8.css): Space Grotesk for headings, Inter for the rest.
        public static readonly FontFamily Heading = new FontFamily("avares://Day8Launcher/Assets/Fonts#Space Grotesk");

        private readonly LauncherSettings _settings = LauncherSettings.Load();
        private GameInstall _game;
        private List<Day8Server> _servers = new List<Day8Server>();
        private Day8Server _selected;
        private bool _busy;

        private readonly TextBlock _setupStatus = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 13, MaxWidth = 340, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Button _updateButton = new Button { IsVisible = false };
        private bool _updateChecked;
        private readonly TextBox _search = new TextBox { Watermark = "Search servers, tags, language…", Width = 280 };
        private readonly ListBox _list = new ListBox { Background = Brushes.Transparent };
        private readonly TextBlock _listInfo = new TextBlock { Foreground = Muted, FontSize = 12, Margin = new Thickness(4, 6) };
        private readonly StackPanel _details = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 12, 0) };
        private readonly ContentControl _playSlot = new ContentControl();
        private TextBlock _filesText = new TextBlock();
        private ProgressBar _filesBar = new ProgressBar();
        private readonly TextBox _direct = new TextBox { Watermark = "IP:port, e.g. 203.0.113.10:26900", Width = 260 };
        private readonly TextBlock _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 520, Foreground = Muted };
        private readonly ProgressBar _progress = new ProgressBar { IsIndeterminate = true, Width = 140, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
        // Day8 NUI coming in the background (from the moment the launcher opens), shown until a join shows it in its own line.
        private readonly TextBlock _nuiLine = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, IsVisible = false };
        private readonly Button _startAnyway = new Button { Content = "Start anyway", IsVisible = false };
        private readonly ContentControl _main = new ContentControl();
        private Control _browserView, _settingsView, _homeView;
        private readonly ContentControl _homeSlot = new ContentControl();
        private readonly List<Button> _navButtons = new List<Button>();
        private string _view = "home";
        // Server list: which tab, filters and sort order
        private string _tab = "all";
        private readonly List<Button> _tabButtons = new List<Button>();
        private readonly CheckBox _hideEmpty = new CheckBox { Content = "Hide empty" };
        private readonly CheckBox _hideFull = new CheckBox { Content = "Hide full" };
        private readonly ComboBox _lang = new ComboBox { MinWidth = 150 };
        private readonly WrapPanel _tagsPanel = new WrapPanel();
        private readonly HashSet<string> _tagFilter = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string _sort = "players";
        private bool _sortDesc = true;
        private const string RowColumns = "34,44,*,90,80,70";
        private readonly Grid _colHead = new Grid { ColumnDefinitions = new ColumnDefinitions(RowColumns), Margin = new Thickness(12, 0, 12, 4) };
        private bool _filling;
        private readonly Border _errorLayer = new Border { IsVisible = false, Background = new SolidColorBrush(Color.FromArgb(200, 8, 6, 5)) };
        private readonly List<Button> _playButtons = new List<Button>();
        private string _pendingAfterWarning;
        private List<ForumNewsItem> _news = new List<ForumNewsItem>();
        private bool _newsLoaded;

        public new bool Loaded { get; private set; }

        public MainWindow()
        {
            Title = "Day8 Launcher";
            Width = 1120; Height = 700; MinWidth = 930; MinHeight = 560;
            Background = Bg;
            try
            {
                using var s = typeof(MainWindow).Assembly.GetManifestResourceStream("day8.png");
                if (s != null) Icon = new WindowIcon(s);
            }
            catch { }

            _browserView = BuildBrowser();
            _settingsView = new Border();
            _homeView = new ScrollViewer { Content = _homeSlot };
            _main.Content = _homeView;
            if (_settings.StartMaximized) WindowState = WindowState.Maximized;

            var root = new DockPanel();
            var top = BuildTopBar(); DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
            StartAccount();
            var bottom = BuildBottomBar(); DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
            root.Children.Add(_main);
            var layers = new Grid();
            layers.Children.Add(root);
            layers.Children.Add(_errorLayer);
            Content = layers;

            _search.TextChanged += (_, __) => FillList();
            _hideEmpty.IsCheckedChanged += (_, __) => FillList();
            _hideFull.IsCheckedChanged += (_, __) => FillList();
            _lang.SelectionChanged += (_, __) => { if (!_filling) FillList(); };
            _list.SelectionChanged += (_, __) => { _selected = _list.SelectedItem as Day8Server; ShowDetails(); };
            _startAnyway.Click += async (_, __) => { _startAnyway.IsVisible = false; await Launch(_pendingAfterWarning, force: true, server: _selected?.Address == _pendingAfterWarning ? _selected : null); };
            Opened += async (_, __) =>
            {
                LauncherLog.Write("window opened");
                _ = UpdateNui().ContinueWith(_ => Housekeeping.CleanOldVersions());
                // Password files a game never read (a start that failed) do not stay behind.
                _ = System.Threading.Tasks.Task.Run(() => ServerPassword.CleanUp(System.IO.Path.Combine(Day8Profile.DataDir(), "servers"), DateTime.UtcNow));
                _ = CheckPendingGame();   // a game started before the launcher was closed: its logs are checked now
                await Refresh();
            };
            Dispatcher.UIThread.UnhandledException += (_, e) => { LauncherLog.Write("UI error: " + e.Exception); SetStatus("Something went wrong: " + e.Exception.Message + " (see launcher.log)", warn: true); e.Handled = true; };
            if (!IsVisible) Dispatcher.UIThread.Post(async () => await Refresh());
            ShowDetails();
            BuildHome();
            Navigate("home");
        }

        // ---------------------------------------------------------------- layout

        private Control BuildTopBar()
        {
            var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            Control wordmark = null;
            try
            {
                using var ws = typeof(MainWindow).Assembly.GetManifestResourceStream("day8-wordmark.png");
                if (ws != null) wordmark = new Image { Source = new Avalonia.Media.Imaging.Bitmap(ws), Height = 52, Stretch = Stretch.Uniform };
            }
            catch { }
            if (wordmark != null) brand.Children.Add(wordmark);
            else
            {
                brand.Children.Add(new TextBlock { Text = "Day", FontSize = 30, FontWeight = FontWeight.Bold, Foreground = Fg });
                brand.Children.Add(new TextBlock { Text = "8", FontSize = 30, FontWeight = FontWeight.Bold, Foreground = Accent });
            }
            _brandWord = new TextBlock { Text = "  Launcher", FontSize = 16, Foreground = Muted, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 5) };
            brand.Children.Add(_brandWord);

            var refresh = _refresh = new Button { Content = "Refresh" };
            ToolTip.SetTip(refresh, "Refresh the server list");
            refresh.Click += async (_, __) => await Refresh();

            var nav = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(36, 0, 0, 0) };
            foreach (var (key, label) in new[] { ("home", "Home"), ("servers", "Servers"), ("myservers", "My Servers"), ("solo", "Singleplayer"), ("worldgen", "World generator"), ("resources", "Resources"), ("settings", "Settings") })
            {
                var b = new Button { Content = label, Tag = key, FontFamily = Heading, FontSize = 16, FontWeight = FontWeight.SemiBold, Background = Brushes.Transparent, Padding = new Thickness(14, 8), CornerRadius = new CornerRadius(0), BorderThickness = new Thickness(0, 0, 0, 2) };
                b.Click += (_, __) => Navigate(key);
                _navButtons.Add(b);
                nav.Children.Add(b);
            }
            brand.Children.Add(nav);

            // The status line gives way first when the window is narrow; an update that waits, Refresh and the account always stay in view.
            var right = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            _updateButton.Click += (_, __) =>
            {
                // A fresh start runs the update window, which installs the new version before anything else.
                SelfUpdate.Restart(Environment.GetCommandLineArgs().Skip(1).ToArray());
                Environment.Exit(0);
            };
            _setupStatus.HorizontalAlignment = HorizontalAlignment.Right;
            right.Children.Add(_setupStatus);
            var stays = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            stays.Children.Add(_updateButton); stays.Children.Add(refresh); stays.Children.Add(_accountSlot);
            Grid.SetColumn(stays, 1); right.Children.Add(stays);

            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            g.Children.Add(brand);
            Grid.SetColumn(right, 1); g.Children.Add(right);
            (_brand, _nav, _stays) = (brand, nav, stays);
            var bar = new Border { Child = g, Padding = new Thickness(20, 12), BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1) };
            bar.SizeChanged += (_, e) => { if (e.WidthChanged) { _barWidth = e.NewSize.Width; FitHeader(); } };
            return bar;
        }

        private StackPanel _brand, _nav, _stays;
        private TextBlock _brandWord;
        private Button _refresh;
        private double _barWidth;
        private int _headerFit;      // 0: everything as it is, 1: closer together, 2: small

        /// <summary>Keeps every tab, Refresh and the account button in view: in a narrower window they stand closer together, then get smaller.</summary>
        private void FitHeader()
        {
            if (_barWidth <= 0 || _stays == null) return;
            for (int fit = 0; fit <= 2; fit++)
            {
                _headerFit = fit;
                _brandWord.IsVisible = fit == 0;
                _nav.Spacing = fit == 0 ? 4 : 0;
                _nav.Margin = new Thickness(fit == 0 ? 36 : 14, 0, 0, 0);
                foreach (var b in _navButtons) { b.Padding = new Thickness(fit == 0 ? 14 : fit == 1 ? 9 : 6, 8); b.FontSize = fit == 2 ? 14 : 16; }
                _refresh.Content = fit == 0 ? "Refresh" : new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M 13.2 8 A 5.2 5.2 0 1 1 11.2 3.9 M 11.7 0.7 L 11.4 4.2 L 7.9 3.9"), Stroke = Fg, StrokeThickness = 1.6, Width = 16, Height = 16 };
                FitAccount();
                if (fit == 2) return;
                var any = new Size(double.PositiveInfinity, double.PositiveInfinity);
                _brand.InvalidateMeasure(); _stays.InvalidateMeasure(); _brand.Measure(any); _stays.Measure(any);
                if (_brand.DesiredSize.Width + _stays.DesiredSize.Width + 16 <= _barWidth - 40) return;
            }
        }

        private Control BuildBrowser()
        {
            _list.ItemTemplate = new FuncDataTemplate<Day8Server>((s, _) => ServerRow(s), supportsRecycling: false);

            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            foreach (var (key, label) in new[] { ("all", "All servers"), ("fav", "★ Favourites"), ("history", "History") })
            {
                var b = new Button { Content = label, Tag = key, Padding = new Thickness(12, 6), CornerRadius = new CornerRadius(0), BorderThickness = new Thickness(0, 0, 0, 2) };
                b.Click += (_, __) => { _tab = key; StyleTabs(); FillList(); };
                _tabButtons.Add(b); tabs.Children.Add(b);
            }
            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(tabs);
            Grid.SetColumn(_search, 1); head.Children.Add(_search);

            var filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(0, 0, 0, 6) };
            filters.Children.Add(_hideEmpty); filters.Children.Add(_hideFull);
            filters.Children.Add(new TextBlock { Text = "Language", Foreground = Muted, VerticalAlignment = VerticalAlignment.Center });
            filters.Children.Add(_lang);
            var filterBox = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 8) };
            filterBox.Children.Add(filters);
            filterBox.Children.Add(_tagsPanel);

            void SortHead(int col, string text, string key)
            {
                var b = new Button { Content = text, Tag = key, Background = Brushes.Transparent, Padding = new Thickness(0), FontSize = 11, Foreground = Muted, BorderThickness = new Thickness(0) };
                b.Click += (_, __) => { if (_sort == key) _sortDesc = !_sortDesc; else { _sort = key; _sortDesc = key != "name"; } FillList(); };
                Grid.SetColumn(b, col); _colHead.Children.Add(b);
            }
            SortHead(2, "NAME", "name"); SortHead(3, "LANGUAGE", "lang"); SortHead(4, "PLAYERS", "players"); SortHead(5, "PING", "ping");
            var colHead = _colHead;
            StyleTabs();

            var left = new DockPanel { Margin = new Thickness(20, 16, 10, 12) };
            DockPanel.SetDock(head, Dock.Top); left.Children.Add(head);
            DockPanel.SetDock(filterBox, Dock.Top); left.Children.Add(filterBox);
            DockPanel.SetDock(colHead, Dock.Top); left.Children.Add(colHead);
            DockPanel.SetDock(_listInfo, Dock.Bottom); left.Children.Add(_listInfo);
            left.Children.Add(new Border { Child = _list, Background = Panel, CornerRadius = new CornerRadius(2), BorderBrush = Line, BorderThickness = new Thickness(1) });

            var rightDock = new DockPanel();
            DockPanel.SetDock(_playSlot, Dock.Bottom);
            rightDock.Children.Add(_playSlot);
            rightDock.Children.Add(new ScrollViewer { Content = _details });
            var right = new Border
            {
                Child = rightDock,
                Background = Panel, CornerRadius = new CornerRadius(2), BorderBrush = Line, BorderThickness = new Thickness(1),
                Padding = new Thickness(18), Margin = new Thickness(10, 16, 20, 12),
            };

            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,400") };
            g.Children.Add(left);
            Grid.SetColumn(right, 1); g.Children.Add(right);
            return g;
        }

        private Control BuildBottomBar()
        {
            var connect = new Button { Content = "Connect" };
            connect.Click += async (_, __) => await Launch(_direct.Text?.Trim(), false);
            _playButtons.Add(connect);

            var leftSide = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            leftSide.Children.Add(new TextBlock { Text = "Direct connect", Foreground = Muted, VerticalAlignment = VerticalAlignment.Center });
            leftSide.Children.Add(_direct); leftSide.Children.Add(connect);

            var rightSide = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
            _nuiLine.Foreground = Muted;
            rightSide.Children.Add(_nuiLine); rightSide.Children.Add(_progress); rightSide.Children.Add(_status); rightSide.Children.Add(_startAnyway);

            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            g.Children.Add(leftSide);
            Grid.SetColumn(rightSide, 1); g.Children.Add(rightSide);
            if (_settings.RecentDirect.Count > 0) _direct.Text = _settings.RecentDirect[0];
            return new Border { Child = g, Padding = new Thickness(20, 10), BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0) };
        }

        private Control ServerRow(Day8Server s)
        {
            if (s == null) return new TextBlock();
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions(RowColumns), Margin = new Thickness(2, 4) };
            var fav = _settings.IsFavorite(s.Id);
            var star = new Button { Content = fav ? "★" : "☆", Foreground = fav ? Accent : Muted, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 0), FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(star, fav ? "Remove from favourites" : "Add to favourites");
            star.Click += (_, e) => { _settings.ToggleFavorite(s.Id); try { _settings.Save(); } catch { } FillList(); e.Handled = true; };
            g.Children.Add(star);
            var logo = Logo(s, 34);
            Grid.SetColumn(logo, 1); g.Children.Add(logo);
            var name = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            var title = new TextBlock { Text = s.Name, FontWeight = FontWeight.SemiBold, Foreground = Fg, TextTrimming = TextTrimming.CharacterEllipsis };
            if (s.Password)
            {
                var line = new DockPanel();
                var padlock = LockIcon(12);
                padlock.Margin = new Thickness(0, 0, 6, 0);
                ToolTip.SetTip(padlock, "This server asks a password to join");
                DockPanel.SetDock(padlock, Dock.Left);
                line.Children.Add(padlock); line.Children.Add(title);
                name.Children.Add(line);
            }
            else name.Children.Add(title);
            var sub = string.Join("  ·  ", new[] { string.Join(", ", s.Tags ?? new List<string>()), s.World }.Where(x => !string.IsNullOrEmpty(x)));
            name.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(name, 2); g.Children.Add(name);
            var lang = new TextBlock { Text = s.Locale ?? "–", Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
            Grid.SetColumn(lang, 3); g.Children.Add(lang);
            var full = s.MaxPlayers > 0 && s.Players >= s.MaxPlayers;
            var players = new TextBlock { Text = s.Waiting > 0 ? $"{s.Players}/{s.MaxPlayers} +{s.Waiting}" : $"{s.Players}/{s.MaxPlayers}", Foreground = full ? Warn : Fg, VerticalAlignment = VerticalAlignment.Center };
            if (s.Waiting > 0) ToolTip.SetTip(players, $"{s.Waiting} waiting in the queue");
            Grid.SetColumn(players, 4); g.Children.Add(players);
            var ping = new TextBlock { Text = s.PingMs.HasValue ? $"{s.PingMs} ms" : "–", VerticalAlignment = VerticalAlignment.Center,
                                       Foreground = !s.PingMs.HasValue ? Muted : s.PingMs < 80 ? Good : s.PingMs < 160 ? Fg : Warn };
            Grid.SetColumn(ping, 5); g.Children.Add(ping);
            return g;
        }

        /// <summary>A small padlock, drawn (an emoji can show as a box on some systems).</summary>
        private static Control LockIcon(double size) => new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M5,8 V5.5 A3,3 0 0 1 11,5.5 V8 M3,8 H13 V15 H3 Z"),
            Stroke = Muted, StrokeThickness = 1.6, Width = size, Height = size * 1.15, Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
        };

        // ---------------------------------------------------------------- branding

        private static readonly Dictionary<string, Avalonia.Media.Imaging.Bitmap> Bitmaps = new Dictionary<string, Avalonia.Media.Imaging.Bitmap>();

        /// <summary>An image from the Day8 site, filled in when it has loaded (cached in memory and on disk).</summary>
        private static Image RemoteImage(string url, double width, double height, Stretch stretch)
        {
            var img = new Image { Width = width, Height = height, Stretch = stretch };
            if (string.IsNullOrEmpty(url)) return img;
            if (Bitmaps.TryGetValue(url, out var hit)) { img.Source = hit; return img; }
            ImageCache.GetAsync(url).ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                if (t.Result == null) return;
                try
                {
                    if (!Bitmaps.TryGetValue(url, out var bmp)) { using var ms = new MemoryStream(t.Result); bmp = new Avalonia.Media.Imaging.Bitmap(ms); Bitmaps[url] = bmp; }
                    img.Source = bmp;
                }
                catch (Exception e) { LauncherLog.Write($"image {url}: {e.Message}"); }
            }));
            return img;
        }

        /// <summary>The server's logo, or its first letter on its accent colour.</summary>
        private Control Logo(Day8Server s, double size)
        {
            var color = AccentOf(s) ?? Brush.Parse("#2a1d16");
            var letter = new TextBlock { Text = string.IsNullOrEmpty(s.Name) ? "?" : s.Name.Substring(0, 1).ToUpperInvariant(), FontFamily = Heading, FontWeight = FontWeight.Bold, FontSize = size * 0.5, Foreground = Fg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var host = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            host.Children.Add(new Border { Background = color, CornerRadius = new CornerRadius(2), Child = letter });
            if (!string.IsNullOrEmpty(s.Branding?.Logo)) host.Children.Add(new Border { CornerRadius = new CornerRadius(2), ClipToBounds = true, Child = RemoteImage(s.Branding.Logo, size, size, Stretch.UniformToFill) });
            return host;
        }

        private static IBrush AccentOf(Day8Server s)
        {
            var c = s?.Branding?.AccentColor;
            return c != null && System.Text.RegularExpressions.Regex.IsMatch(c, "^#[0-9a-fA-F]{6}$") ? Brush.Parse(c) : null;
        }

        private static Control Banner(Day8Server s, double height)
        {
            if (string.IsNullOrEmpty(s?.Branding?.Banner)) return null;
            return new Border { Height = height, ClipToBounds = true, CornerRadius = new CornerRadius(2), Child = RemoteImage(s.Branding.Banner, double.NaN, height, Stretch.UniformToFill) };
        }

        private void ShowDetails()
        {
            _details.Children.Clear();
            _playSlot.Content = null;
            _playButtons.RemoveAll(b => b.Tag as string == "play");
            var s = _selected;
            if (s == null)
            {
                _details.Children.Add(new TextBlock { Text = "Pick a server", FontSize = 20, FontWeight = FontWeight.SemiBold, FontFamily = Heading, Foreground = Fg });
                _details.Children.Add(new TextBlock { Text = "Day8 servers run sandboxed Lua resources: roleplay, jobs, minigames. The launcher installs what a server needs and starts 7 Days to Die for you.", TextWrapping = TextWrapping.Wrap, Foreground = Muted });
                return;
            }
            var fav = _settings.IsFavorite(s.Id);
            var favBtn = new Button { Content = fav ? "★ Favourite" : "☆ Add to favourites", Foreground = fav ? Accent : Fg, FontSize = 12, Padding = new Thickness(10, 4) };
            favBtn.Click += (_, __) => { _settings.ToggleFavorite(s.Id); try { _settings.Save(); } catch { } FillList(); ShowDetails(); };
            var title = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            title.Children.Add(new TextBlock { Text = s.Name, FontSize = 22, FontWeight = FontWeight.Bold, FontFamily = Heading, Foreground = Fg, TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(favBtn, 1); favBtn.VerticalAlignment = VerticalAlignment.Top; title.Children.Add(favBtn);
            if (Banner(s, 140) is Control banner) _details.Children.Add(banner);
            _details.Children.Add(title);
            if (!string.IsNullOrEmpty(s.Description))
                _details.Children.Add(new TextBlock { Text = s.Description, TextWrapping = TextWrapping.Wrap, Foreground = Muted });

            var facts = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,Auto") };
            void Fact(int row, string k, string v)
            {
                var a = new TextBlock { Text = k, Foreground = Muted, Margin = new Thickness(0, 2) }; Grid.SetRow(a, row); facts.Children.Add(a);
                var b = new TextBlock { Text = v, Foreground = Fg, Margin = new Thickness(0, 2), TextWrapping = TextWrapping.Wrap }; Grid.SetRow(b, row); Grid.SetColumn(b, 1); facts.Children.Add(b);
            }
            Fact(0, "Players", $"{s.Players} / {s.MaxPlayers}" + (s.Waiting > 0 ? $"  ·  {s.Waiting} waiting in the queue" : ""));
            Fact(1, "Ping", s.PingMs.HasValue ? $"{s.PingMs} ms" : "no answer");
            Fact(2, "Address", s.Address);
            Fact(3, "World", s.World);
            var vc = _game?.GameExe != null ? GameVersion.Check(_game, s.GameVersion) : null;
            Fact(4, "Game", s.GameVersion + (vc == null || !vc.Known ? "" : vc.Match ? "  ✓ same as yours" : ""));
            Fact(5, "Day8", s.Day8Version);
            if (s.Password) Fact(6, "Password", "Needed to join: the launcher asks for it");
            _details.Children.Add(facts);

            if (vc != null && vc.Known && !vc.Match) _details.Children.Add(VersionBox(vc));
            if (s.Tags?.Count > 0) _details.Children.Add(Chips(s.Tags, Line));
            if (s.Branding?.Links?.Count > 0)
            {
                var links = new WrapPanel();
                foreach (var kv in s.Branding.Links.Take(6))
                {
                    if (!kv.Value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;
                    var b = new Button { Content = char.ToUpperInvariant(kv.Key[0]) + kv.Key.Substring(1) + "  ↗", FontSize = 12, Padding = new Thickness(10, 4), Margin = new Thickness(0, 0, 6, 6) };
                    var url = kv.Value;
                    ToolTip.SetTip(b, url);
                    b.Click += (_, __) => OpenUrl(url);
                    links.Children.Add(b);
                }
                _details.Children.Add(links);
            }
            var filesIndex = _details.Children.Count;
            _details.Children.Add(new TextBlock { Text = "RESOURCES", FontSize = 11, Foreground = Muted, Margin = new Thickness(0, 6, 0, 0) });
            _details.Children.Add(s.Resources?.Count > 0 ? Chips(s.Resources, Brush.Parse("#2a1d16")) : new TextBlock { Text = "none listed", Foreground = Muted });

            _details.Children.Add(new TextBlock { Text = "PLAYERS", FontSize = 11, Foreground = Muted, Margin = new Thickness(0, 6, 0, 0) });
            var playersHost = new StackPanel { Spacing = 4 };
            _details.Children.Add(playersHost);
            if (s.PlayersOnline?.Count > 0)
            {
                // Names from the server's heartbeat (Day8Core 0.7.191+): forum name when linked, else the Steam name.
                playersHost.Children.Add(Chips(s.PlayersOnline.Select(p => $"{p.Name} · {FormatDuration(p.Seconds)}"), Brush.Parse("#211a16")));
            }
            else if (s.PlayerList?.Count > 0)
            {
                playersHost.Children.Add(Chips(s.PlayerList, Brush.Parse("#211a16")));
            }
            else if (s.Players == 0)
            {
                playersHost.Children.Add(new TextBlock { Text = "No players online", Foreground = Muted, FontSize = 12 });
            }
            else
            {
                playersHost.Children.Add(new TextBlock { Text = "Loading player list…", Foreground = Muted, FontSize = 12 });
                _ = LoadPlayersAsync(s, playersHost);
            }

            var own = Day8Profile.PlayerMods(_game).Where(m => !Day8Profile.AlwaysFromGame.Contains(m)).ToList();
            var modsText = !_settings.Day8ModsOnly
                ? $"Your own XML mods load too ({own.Count}); mods with code (DLL) never do: the launcher asks before it starts without them."
                : $"Day8 mods only: 0_TFP_Harmony, Day8Core{(string.IsNullOrEmpty(s.ContentUrl) ? "" : " + this server's mods")}{(own.Count > 0 ? $". Your {own.Count} own mod(s) stay off for this server and are not changed." : ".")}";
            _details.Children.Add(new TextBlock { Text = "MODS", FontSize = 11, Foreground = Muted, Margin = new Thickness(0, 6, 0, 0) });
            _details.Children.Add(new TextBlock { Text = modsText, TextWrapping = TextWrapping.Wrap, Foreground = Fg, FontSize = 12 });

            // Server files (T2.4): what this server needs, downloaded before the game starts.
            // New controls each time: a control can only sit in one panel.
            _filesText = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Muted, FontSize = 12 };
            _filesBar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 6, IsVisible = false };
            var cached = File.Exists(Path.Combine(ContentSync.ServerDir(s.Id ?? s.Address), "manifest.json"));
            _filesText.Text = string.IsNullOrEmpty(s.ContentUrl)
                ? "This server needs no extra downloads."
                : $"This server uses mods and files ({ContentSync.FormatSize(s.ContentSize)}). " +
                  (cached ? "Checked again when you press Play; only changes are downloaded." : "They are downloaded when you press Play (first time only), into a cache shared by all servers.");
            _filesBar.IsVisible = false;
            var content = new Border
            {
                Background = Brush.Parse("#17120f"), BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(12),
                Child = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = "Server files", FontWeight = FontWeight.SemiBold, Foreground = Fg },
                        _filesText,
                        _filesBar,
                    },
                },
            };
            _details.Children.Insert(filesIndex, content);

            var play = new Button
            {
                Content = "PLAY", Tag = "play", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
                FontSize = 20, FontWeight = FontWeight.Bold, FontFamily = Heading, Padding = new Thickness(0, 14), CornerRadius = new CornerRadius(2), Background = AccentOf(s) ?? Accent, Foreground = Brushes.White, Margin = new Thickness(0, 8, 0, 0),
                IsEnabled = !_busy,
            };
            play.Click += async (_, __) => await Launch(s.Address, false, s);
            _playButtons.Add(play);
            _playSlot.Content = play;
        }

        /// <summary>Orange box with a one-click (confirmed) switch of the game's Steam branch.</summary>
        private Control VersionBox(VersionCheck vc)
        {
            var text = new TextBlock { Text = $"{vc.Message} Joining needs the same version.", TextWrapping = TextWrapping.Wrap, Foreground = Fg, FontSize = 12 };
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 6, IsVisible = false };
            var btn = new Button { Content = $"Switch my game to {vc.Needed.Description.Replace(" Stable", "")}", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            var confirm = false;
            btn.Click += async (_, __) =>
            {
                if (!confirm)
                {
                    confirm = true;
                    btn.Content = "Steam closes, switches the game and downloads it. Click again to go on";
                    return;
                }
                btn.IsEnabled = false; bar.IsVisible = true; SetBusy(true);
                var err = await GameVersion.SwitchAsync(_game, vc.Needed, (t, f) => Dispatcher.UIThread.Post(() => { text.Text = t; bar.Value = f; SetStatus(t, busyIndicator: f < 1); }));
                SetBusy(false);
                if (err == null) { text.Text = $"Done: your game is now {vc.Needed.Description}."; SetStatus("Game switched. Press Play."); await Refresh(); return; }
                text.Text = $"Automatic switch failed ({err}). In Steam: right-click 7 Days to Die → Properties → Betas → choose '{vc.Needed.Name}'. Steam opens the game page for you.";
                SetStatus("Switch the game in Steam (see the server panel).", warn: true);
                GameVersion.OpenSteamGamePage(_game);
                btn.IsEnabled = true; confirm = false; btn.Content = $"Try again: switch to {vc.Needed.Name}";
            };
            return new Border
            {
                Background = Brush.Parse("#3a2a14"), BorderBrush = Warn, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(12),
                Child = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = "Different game version", FontWeight = FontWeight.SemiBold, Foreground = Warn }, text, bar, btn } },
            };
        }

        // ---------------------------------------------------------------- errors

        /// <summary>Where a join failed: on the player's side (you), in Day8's own downloads (day8), or at the server.</summary>
        private sealed class LaunchFailure : Exception
        {
            public readonly string Step, Title;
            public readonly string[] Todo;
            public readonly string Details;
            public LaunchFailure(string step, string title, string details, params string[] todo) : base(title) { Step = step; Title = title; Details = details; Todo = todo; }
        }

        /// <summary>For --screenshot --error: how the error screen looks.</summary>
        public void ShowSampleError() => ShowError(new LaunchFailure("server", "The server's files could not be downloaded",
            "orp-items/content/items/weapons.lua: download damaged (hash mismatch) after 3 attempts",
            "The server may be restarting or busy: wait a minute and press Retry.", "Check your internet connection.",
            "If it keeps failing, tell the server's owner: the details below say which file."), () => Task.CompletedTask);

        /// <summary>Error screen: the three steps with the one that failed, what to do, the details and Retry.</summary>
        private void ShowError(LaunchFailure f, Func<Task> retry)
        {
            LauncherLog.Write($"join failed at {f.Step}: {f.Title} | {f.Details}");
            SetStatus(f.Title, warn: true);
            var order = new[] { ("you", "You", "Your PC: Steam and the game"), ("day8", "Day8", "Day8's own downloads"), ("server", "Server", "The server and its files") };
            var failedAt = Array.FindIndex(order, o => o.Item1 == f.Step);
            var steps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
            for (int i = 0; i < order.Length; i++)
            {
                var (_, label, tip) = order[i];
                var state = i < failedAt ? "ok" : i == failedAt ? "fail" : "wait";
                var mark = state == "ok" ? "✓" : state == "fail" ? "✕" : "·";
                var color = state == "ok" ? Good : state == "fail" ? Warn : Muted;
                var chip = new Border
                {
                    BorderBrush = color, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(14, 8),
                    Background = state == "fail" ? Brush.Parse("#3a2214") : Brushes.Transparent,
                    Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children =
                    {
                        new TextBlock { Text = mark, Foreground = color, FontWeight = FontWeight.Bold, FontSize = 16 },
                        new TextBlock { Text = label, Foreground = state == "wait" ? Muted : Fg, FontFamily = Heading, FontSize = 16, FontWeight = FontWeight.SemiBold },
                    } },
                };
                ToolTip.SetTip(chip, tip);
                steps.Children.Add(chip);
                if (i < order.Length - 1) steps.Children.Add(new TextBlock { Text = "—", Foreground = Line, VerticalAlignment = VerticalAlignment.Center });
            }

            var body = new StackPanel { Spacing = 14 };
            body.Children.Add(steps);
            body.Children.Add(new TextBlock { Text = f.Title, FontSize = 24, FontWeight = FontWeight.Bold, FontFamily = Heading, Foreground = Fg, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center });
            if (f.Todo?.Length > 0)
            {
                body.Children.Add(new TextBlock { Text = "WHAT CAN YOU DO?", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Accent, Margin = new Thickness(0, 6, 0, 0) });
                foreach (var t in f.Todo)
                    body.Children.Add(new TextBlock { Text = "•  " + t, Foreground = Fg, TextWrapping = TextWrapping.Wrap });
            }
            if (!string.IsNullOrWhiteSpace(f.Details))
            {
                body.Children.Add(new TextBlock { Text = "DETAILS", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Muted, Margin = new Thickness(0, 6, 0, 0) });
                body.Children.Add(new TextBox { Text = f.Details, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("monospace"), FontSize = 12, MaxHeight = 140 });
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var logs = new Button { Content = "Open log folder" };
            logs.Click += (_, __) => OpenFolder(GameStarter.LogDir());
            var copy = new Button { Content = "Copy details" };
            copy.Click += async (_, __) => { try { if (Clipboard != null) await Clipboard.SetTextAsync($"{f.Title}\n{f.Details}"); } catch { } };
            var close = new Button { Content = "Close" };
            close.Click += (_, __) => _errorLayer.IsVisible = false;
            buttons.Children.Add(logs); buttons.Children.Add(copy); buttons.Children.Add(close);
            if (retry != null)
            {
                var again = new Button { Content = "Retry", Background = Accent, Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, Padding = new Thickness(22, 6) };
                again.Click += async (_, __) => { _errorLayer.IsVisible = false; await retry(); };
                buttons.Children.Add(again);
            }
            body.Children.Add(buttons);
            _errorLayer.Child = new Border
            {
                Width = 640, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Background = Panel, BorderBrush = Line, BorderThickness = new Thickness(1, 3, 1, 1), CornerRadius = new CornerRadius(2),
                Padding = new Thickness(28, 24), Child = body,
            };
            ((Border)_errorLayer.Child).BorderBrush = Warn;
            _errorLayer.IsVisible = true;
        }

        private static Control Chips(IEnumerable<string> items, IBrush bg)
        {
            var w = new WrapPanel();
            foreach (var t in items)
                w.Children.Add(new Border { Background = bg, CornerRadius = new CornerRadius(2), Padding = new Thickness(9, 3), Margin = new Thickness(0, 0, 6, 6),
                                            Child = new TextBlock { Text = t, FontSize = 12, Foreground = Fg } });
            return w;
        }

        private static TextBlock Small(string t) => new TextBlock { Text = t, FontSize = 11, Foreground = Muted };

        // ---------------------------------------------------------------- settings

        public void ShowBrowser() => Navigate("servers");

        public void ShowSettings() => Navigate("settings");

        private void Navigate(string view)
        {
            if (view != "myservers") { _probeLoop?.Cancel(); _probeLoop = null; }
            _view = view;
            if (view == "settings") { _settingsView = BuildSettings(); _main.Content = _settingsView; }
            else if (view == "servers") _main.Content = _browserView;
            else if (view == "solo") _main.Content = BuildSingleplayer();
            else if (view == "worldgen") _main.Content = BuildWorldGen();
            else if (view == "resources") _main.Content = BuildResources();
            else if (view == "myservers" && SignedIn) _main.Content = BuildMyServers();
            else { _view = view = "home"; BuildHome(); _main.Content = _homeView; }
            foreach (var b in _navButtons)
            {
                var on = (string)b.Tag == view;
                b.Foreground = on ? Fg : Muted;
                b.BorderBrush = on ? Accent : Brushes.Transparent;
            }
        }

        private void StyleTabs()
        {
            foreach (var b in _tabButtons)
            {
                var on = (string)b.Tag == _tab;
                b.Background = on ? Brush.Parse("#2a1d16") : Brushes.Transparent;
                b.Foreground = on ? Fg : Muted;
                b.BorderBrush = on ? Accent : Brushes.Transparent;
            }
        }

        // ---------------------------------------------------------------- home

        private void BuildHome()
        {
            var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,380"), Margin = new Thickness(28, 22), MaxWidth = 1660, HorizontalAlignment = HorizontalAlignment.Stretch };
            var page = new StackPanel { Spacing = 18 };
            Day8Server Find(LauncherSettings.HistoryEntry h) => _servers.FirstOrDefault(x => x.Id == h.Id) ?? _servers.FirstOrDefault(x => x.Address == h.Address);

            // Continue: the last server played
            var last = _settings.History.FirstOrDefault();
            var lastServer = last != null ? Find(last) : null;
            if (last != null)
            {
                var info = new StackPanel { Spacing = 4 };
                info.Children.Add(new TextBlock { Text = "CONTINUE PLAYING", FontSize = 11, Foreground = Accent, FontWeight = FontWeight.SemiBold });
                info.Children.Add(new TextBlock { Text = lastServer?.Name ?? last.Name ?? last.Address, FontSize = 28, FontWeight = FontWeight.Bold, FontFamily = Heading, Foreground = Fg, TextWrapping = TextWrapping.Wrap });
                info.Children.Add(new TextBlock { Text = (lastServer != null ? $"{lastServer.Players}/{lastServer.MaxPlayers} players  ·  {lastServer.World}  ·  " : "offline right now  ·  ") + "played " + Ago(last.When), Foreground = Muted });
                if (!string.IsNullOrEmpty(lastServer?.Description)) info.Children.Add(new TextBlock { Text = lastServer.Description, Foreground = Muted, TextWrapping = TextWrapping.Wrap, MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left });
                var join = new Button { Content = "JOIN", FontSize = 18, FontWeight = FontWeight.Bold, FontFamily = Heading, Background = Accent, Foreground = Brushes.White, Padding = new Thickness(36, 12), CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center, IsEnabled = !_busy && (lastServer != null || last.Address != null), Tag = "play" };
                join.Click += async (_, __) => { if (lastServer != null) { _selected = lastServer; await Launch(lastServer.Address, false, lastServer); } else await Launch(last.Address, false); };
                _playButtons.Add(join);
                if (lastServer != null) join.Background = AccentOf(lastServer) ?? Accent;
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                row.Children.Add(info); Grid.SetColumn(join, 1); row.Children.Add(join);
                var hero = new StackPanel { Spacing = 14 };
                if (Banner(lastServer, 180) is Control heroBanner) hero.Children.Add(heroBanner);
                hero.Children.Add(row);
                page.Children.Add(Card(hero, accentEdge: true));
            }

            // Popular servers
            var popular = _servers.Where(x => !(lastServer != null && x.Id == lastServer.Id)).OrderByDescending(x => x.Players).ThenBy(x => x.PingMs ?? 9999).Take(3).ToList();
            if (popular.Count > 0)
            {
                page.Children.Add(Heading2(last == null ? "Servers to play" : "Popular servers"));
                var grid = new Avalonia.Controls.Primitives.UniformGrid { Columns = 3 };
                foreach (var srv in popular)
                {
                    var c = new StackPanel { Spacing = 4 };
                    if (Banner(srv, 96) is Control cardBanner) { cardBanner.Margin = new Thickness(0, 0, 0, 6); c.Children.Add(cardBanner); }
                    var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    nameRow.Children.Add(Logo(srv, 26));
                    nameRow.Children.Add(new TextBlock { Text = srv.Name, FontSize = 17, FontWeight = FontWeight.SemiBold, FontFamily = Heading, Foreground = Fg, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                    c.Children.Add(nameRow);
                    c.Children.Add(new TextBlock { Text = $"{srv.Players}/{srv.MaxPlayers} players  ·  {srv.Locale}", Foreground = Muted, FontSize = 12 });
                    c.Children.Add(new TextBlock { Text = srv.Description ?? "", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxHeight = 48, TextTrimming = TextTrimming.WordEllipsis });
                    var b = new Button { Content = "View", Margin = new Thickness(0, 6, 0, 0) };
                    var target = srv;
                    b.Click += (_, __) => { _selected = target; _settings.LastServerId = target.Id; Navigate("servers"); FillList(); };
                    c.Children.Add(b);
                    grid.Children.Add(new Border { Child = Card(c), Margin = new Thickness(0, 0, 12, 0) });
                }
                page.Children.Add(grid);
            }
            else if (_servers.Count == 0)
                page.Children.Add(new TextBlock { Text = Loaded ? "No Day8 servers online right now." : "Loading the server list…", Foreground = Muted });

            // Recently played
            var recent = _settings.History.Skip(1).Take(5).ToList();
            if (recent.Count > 0)
            {
                page.Children.Add(Heading2("Recently played"));
                var list = new StackPanel { Spacing = 6 };
                foreach (var h in recent)
                {
                    var srv = Find(h);
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
                    row.Children.Add(new TextBlock { Text = srv?.Name ?? h.Name ?? h.Address, Foreground = Fg, VerticalAlignment = VerticalAlignment.Center });
                    var when = new TextBlock { Text = (srv != null ? $"{srv.Players}/{srv.MaxPlayers}  ·  " : "offline  ·  ") + Ago(h.When), Foreground = Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0) };
                    Grid.SetColumn(when, 1); row.Children.Add(when);
                    var b = new Button { Content = "Join", IsEnabled = !_busy, Tag = "play" };
                    b.Click += async (_, __) => { if (srv != null) { _selected = srv; await Launch(srv.Address, false, srv); } else await Launch(h.Address, false); };
                    _playButtons.Add(b);
                    Grid.SetColumn(b, 2); row.Children.Add(b);
                    list.Children.Add(new Border { Child = row, Background = Panel, Padding = new Thickness(12, 8), BorderBrush = Line, BorderThickness = new Thickness(1) });
                }
                page.Children.Add(list);
            }

            // Make your own
            page.Children.Add(Heading2("Build with Day8"));
            var tiles = new Avalonia.Controls.Primitives.UniformGrid { Columns = 4 };
            foreach (var (t, d, url) in new[]
            {
                ("Host a server", "Run your own Day8 server: plain 7 Days to Die, or with resources.", "https://day8.steelhullstudio.nl/docs/#server"),
                ("Write resources", "Lua, HTML and JavaScript, with natives for every game system.", "https://day8.steelhullstudio.nl/docs/"),
                ("Resource directory", "Frameworks, databases and loading screens to start from.", "https://day8.steelhullstudio.nl/resources/"),
                ("API reference", "Every native and event, with examples.", "https://day8.steelhullstudio.nl/docs/api/"),
            })
            {
                var c = new StackPanel { Spacing = 4 };
                c.Children.Add(new TextBlock { Text = t, FontSize = 15, FontWeight = FontWeight.SemiBold, FontFamily = Heading, Foreground = Fg });
                c.Children.Add(new TextBlock { Text = d, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                var b = new Button { Content = "Open", Margin = new Thickness(0, 6, 0, 0) };
                var link = url;
                b.Click += (_, __) => OpenUrl(link);
                c.Children.Add(b);
                tiles.Children.Add(new Border { Child = Card(c), Margin = new Thickness(0, 0, 12, 0) });
            }
            page.Children.Add(tiles);
            layout.Children.Add(page);

            var newsCol = new StackPanel { Spacing = 12, Margin = new Thickness(24, 0, 0, 0) };
            var newsHead = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            newsHead.Children.Add(Heading2("Official forum news"));
            var openForum = new Button { Content = "Open forum  ↗", FontSize = 12, Padding = new Thickness(10, 4), VerticalAlignment = VerticalAlignment.Center };
            openForum.Click += (_, __) => OpenUrl("https://day8.steelhullstudio.nl/forum/");
            Grid.SetColumn(openForum, 1); newsHead.Children.Add(openForum);
            newsCol.Children.Add(newsHead);

            var forumLinks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var btnAnn = new Button { Content = "Announcements  ↗", FontSize = 12, Padding = new Thickness(10, 4) };
            btnAnn.Click += (_, __) => OpenUrl("https://day8.steelhullstudio.nl/forum/c/announcements");
            var btnDev = new Button { Content = "Development  ↗", FontSize = 12, Padding = new Thickness(10, 4) };
            btnDev.Click += (_, __) => OpenUrl("https://day8.steelhullstudio.nl/forum/c/development");
            forumLinks.Children.Add(btnAnn);
            forumLinks.Children.Add(btnDev);
            newsCol.Children.Add(forumLinks);

            if (!_newsLoaded)
            {
                newsCol.Children.Add(Card(new TextBlock { Text = "Loading official forum news…", Foreground = Muted, FontSize = 12 }));
            }
            else if (_news.Count == 0)
            {
                var empty = new StackPanel { Spacing = 8 };
                empty.Children.Add(new TextBlock { Text = "Forum news could not be loaded right now.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                var retryNews = new Button { Content = "Open forum  ↗", FontSize = 12 };
                retryNews.Click += (_, __) => OpenUrl("https://day8.steelhullstudio.nl/forum/");
                empty.Children.Add(retryNews);
                newsCol.Children.Add(Card(empty));
            }
            else
            {
                foreach (var n in _news.Take(5))
                {
                    var card = new StackPanel { Spacing = 5 };
                    var metaParts = new List<string>();
                    if (!string.IsNullOrEmpty(n.Category)) metaParts.Add(n.Category.ToUpperInvariant());
                    if (n.Updated > 0) metaParts.Add(Ago(DateTimeOffset.FromUnixTimeSeconds(n.Updated).UtcDateTime));
                    if (n.Replies > 0) metaParts.Add(n.Replies == 1 ? "1 reply" : $"{n.Replies} replies");
                    card.Children.Add(new TextBlock { Text = string.Join("  ·  ", metaParts), FontSize = 11, Foreground = Accent, FontWeight = FontWeight.SemiBold });
                    card.Children.Add(new TextBlock { Text = n.Title, FontSize = 14, FontWeight = FontWeight.SemiBold, FontFamily = Heading, Foreground = Fg, TextWrapping = TextWrapping.Wrap });
                    if (!string.IsNullOrEmpty(n.Excerpt))
                        card.Children.Add(new TextBlock { Text = n.Excerpt, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.WordEllipsis });
                    var read = new Button { Content = "Read thread  ↗", FontSize = 12, Padding = new Thickness(10, 4), Margin = new Thickness(0, 4, 0, 0) };
                    var url = n.Url;
                    read.Click += (_, __) => OpenUrl(url);
                    card.Children.Add(read);
                    newsCol.Children.Add(Card(card));
                }
            }

            Grid.SetColumn(newsCol, 1);
            layout.Children.Add(newsCol);
            _homeSlot.Content = layout;
        }

        private async Task LoadForumNewsAsync()
        {
            try
            {
                var items = await ForumNews.FetchAsync();
                Dispatcher.UIThread.Post(() =>
                {
                    _news = items;
                    _newsLoaded = true;
                    if (_view == "home") BuildHome();
                });
            }
            catch
            {
                Dispatcher.UIThread.Post(() =>
                {
                    _newsLoaded = true;
                    if (_view == "home") BuildHome();
                });
            }
        }

        private async Task LoadPlayersAsync(Day8Server s, StackPanel host)
        {
            var list = await A2s.PlayersAsync(s.Ip, s.Port, 1500);
            Dispatcher.UIThread.Post(() =>
            {
                if (_selected?.Id != s.Id) return;
                host.Children.Clear();
                if (list == null || list.Count == 0)
                {
                    host.Children.Add(new TextBlock { Text = s.Players > 0 ? $"{s.Players} player(s) online (details unavailable)" : "No players online", Foreground = Muted, FontSize = 12 });
                    return;
                }
                var labels = new List<string>(list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    var dur = FormatDuration(p.durationSec);
                    labels.Add(!string.IsNullOrWhiteSpace(p.name) ? $"{p.name} ({dur})" : $"Player #{i + 1} · {dur}");
                }
                host.Children.Add(Chips(labels, Brush.Parse("#211a16")));
            });
        }

        private static string FormatDuration(int sec)
        {
            if (sec < 60) return $"{sec}s";
            if (sec < 3600) return $"{sec / 60}m";
            return $"{sec / 3600}h {(sec % 3600) / 60}m";
        }

        private static Control Heading2(string text) => new TextBlock { Text = text, FontSize = 18, FontWeight = FontWeight.SemiBold, FontFamily = Heading, Foreground = Fg, Margin = new Thickness(0, 6, 0, 0) };

        private static Control Card(Control child, bool accentEdge = false) => new Border
        {
            Child = child, Background = Panel, Padding = new Thickness(18, 16), BorderBrush = accentEdge ? Accent : Line,
            BorderThickness = accentEdge ? new Thickness(3, 1, 1, 1) : new Thickness(1), CornerRadius = new CornerRadius(2),
        };

        private static string Ago(DateTime utc)
        {
            var d = DateTime.UtcNow - utc;
            if (d.TotalMinutes < 2) return "just now";
            if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} minutes ago";
            if (d.TotalDays < 1) return $"{(int)d.TotalHours} hour{((int)d.TotalHours == 1 ? "" : "s")} ago";
            return $"{(int)d.TotalDays} day{((int)d.TotalDays == 1 ? "" : "s")} ago";
        }

        private static void OpenUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return;
            url = "\"" + ResourceLinks.FromLauncher(url).Replace("\"", "%22") + "\"";       // in quotes: Explorer opens a folder for a bare address with ? and =
            try { Process.Start(new ProcessStartInfo(GameInstall.IsWindows ? "explorer" : "xdg-open", url) { UseShellExecute = false }); } catch { }
        }

        private Control BuildSettings()
        {
            var g = _game ?? new GameInstall();
            var steam = new TextBox { Text = _settings.SteamRootOverride ?? "", Watermark = g.SteamRoot ?? "not found" };
            var gameDir = new TextBox { Text = _settings.GameDirOverride ?? "", Watermark = g.GameDir ?? "not found" };
            var master = new TextBox { Text = _settings.MasterUrl ?? ServerList.DefaultUrl };
            var proton = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            var protons = SteamLocator.ListProtons(g.SteamRoot);
            proton.Items.Add($"Same as Steam ({g.ProtonName ?? "auto"})");
            foreach (var (name, _) in protons) proton.Items.Add(name);
            var current = protons.FindIndex(p => p.path == _settings.ProtonOverride);
            proton.SelectedIndex = current >= 0 ? current + 1 : 0;

            var form = new StackPanel { Spacing = 8, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(24, 18) };
            form.Children.Add(new TextBlock { Text = "Settings", FontSize = 22, FontWeight = FontWeight.Bold, FontFamily = Heading, Foreground = Fg });
            form.Children.Add(new TextBlock { Text = "Leave a field empty to use what the launcher found (shown greyed out).", Foreground = Muted });
            void Row(string label, Control c, string found)
            {
                form.Children.Add(new TextBlock { Text = label, Foreground = Fg, Margin = new Thickness(0, 10, 0, 0) });
                form.Children.Add(c);
                if (found != null) form.Children.Add(new TextBlock { Text = found, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            }
            Row("Steam folder", steam, $"Found: {g.SteamRoot ?? "nothing"}  ·  Steam is {(g.SteamRunning ? "running" : "not running")}");
            Row("7 Days to Die folder", gameDir, $"Found: {g.GameDir ?? "nothing"}{(g.BuildId != null ? $"  ·  build {g.BuildId}" : "")}");
            if (!GameInstall.IsWindows) Row("Proton (Linux)", proton, $"In use: {g.ProtonPath ?? "not found"}");
            Row("Server list address", master, null);
            var day8Only = new CheckBox { Content = "Day8 mods only (recommended): start with 0_TFP_Harmony + Day8Core; your own mods stay off and untouched. Off: your own XML mods come along; mods with code (DLL) never do.", IsChecked = _settings.Day8ModsOnly, IsEnabled = Day8Profile.Supported };
            form.Children.Add(day8Only);
            var faster = new CheckBox { Content = "Faster joining (experimental)", IsChecked = _settings.FasterJoining };
            form.Children.Add(faster);
            form.Children.Add(new TextBlock { Text = "The game signs in to Steam and EOS while it is still loading, which can save about 2 seconds per join. It works on servers with Day8Core 0.7.231 or newer; with older ones the launcher leaves it out. It is new and not yet tried by many players: if a join stops while signing in, switch it off.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            var devChannel = new CheckBox { Content = "Development updates: get new launcher builds before they are released (less tested)", IsChecked = SelfUpdate.NormalizeChannel(_settings.UpdateChannel) == "development" };
            form.Children.Add(devChannel);
            var maximized = new CheckBox { Content = "Open the launcher full size (maximised)", IsChecked = _settings.StartMaximized };
            form.Children.Add(maximized);
            var own = Day8Profile.PlayerMods(g);
            form.Children.Add(new TextBlock { Text = own.Count == 0 ? "No mods in your game folder." : "Mods in your game folder: " + string.Join(", ", own), Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });

            var save = new Button { Content = "Save", Background = Accent, Foreground = Brushes.White };
            save.Click += async (_, __) =>
            {
                _settings.SteamRootOverride = string.IsNullOrWhiteSpace(steam.Text) ? null : steam.Text.Trim();
                _settings.GameDirOverride = string.IsNullOrWhiteSpace(gameDir.Text) ? null : gameDir.Text.Trim();
                _settings.MasterUrl = string.IsNullOrWhiteSpace(master.Text) ? ServerList.DefaultUrl : master.Text.Trim();
                _settings.ProtonOverride = proton.SelectedIndex > 0 ? protons[proton.SelectedIndex - 1].path : null;
                _settings.Day8ModsOnly = day8Only.IsChecked == true;
                _settings.FasterJoining = faster.IsChecked == true;
                var oldChannel = SelfUpdate.NormalizeChannel(_settings.UpdateChannel);
                _settings.UpdateChannel = devChannel.IsChecked == true ? "development" : "stable";
                _settings.StartMaximized = maximized.IsChecked == true;
                _settings.Save();
                ShowBrowser();
                if (oldChannel != SelfUpdate.NormalizeChannel(_settings.UpdateChannel))
                {
                    ShowAccount();   // Sign in is offered on the development channel only
                    // Another channel: what the button offered belongs to the old one; look at the new one right away.
                    _updateButton.IsVisible = false;
                    SetStatus($"Checking the {_settings.UpdateChannel} channel for a newer launcher...", busyIndicator: true);
                    var found = await CheckUpdateNow(forceCooldown: false);
                    SetStatus(found ? $"A newer launcher is ready on the {_settings.UpdateChannel} channel: press the update button." : $"The launcher is up to date on the {_settings.UpdateChannel} channel.", busyIndicator: false);
                }
                await Refresh();
            };
            var back = new Button { Content = "Back" };
            back.Click += (_, __) => ShowBrowser();
            var logs = new Button { Content = "Open log folder" };
            logs.Click += (_, __) => OpenFolder(GameStarter.LogDir());
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 16, 0, 0) };
            buttons.Children.Add(save); buttons.Children.Add(back); buttons.Children.Add(logs);
            form.Children.Add(buttons);

            form.Children.Add(new TextBlock { Text = "Storage", FontSize = 16, FontWeight = FontWeight.SemiBold, FontFamily = Heading, Foreground = Fg, Margin = new Thickness(0, 24, 0, 0) });
            var usageText = new TextBlock { Text = "Measuring…", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap };
            form.Children.Add(usageText);
            void ShowUsage() => Task.Run(Housekeeping.Measure).ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                var u = t.Result;
                usageText.Text = $"Day8 keeps {ContentSync.FormatSize(u.Total)} in {Day8Profile.DataDir()}: Day8 NUI {ContentSync.FormatSize(u.Nui)} ({u.NuiVersions} version(s)), " +
                                 $"Day8Core {ContentSync.FormatSize(u.Day8Core)} ({u.Day8CoreVersions} version(s)), downloaded server files {ContentSync.FormatSize(u.Downloads)}. " +
                                 "Older Day8 NUI and Day8Core versions are removed by themselves; the newest NUI and the one before it stay.";
            }));
            ShowUsage();
            var cleanOld = new Button { Content = "Remove old versions now" };
            cleanOld.Click += async (_, __) =>
            {
                cleanOld.IsEnabled = false;
                var freed = await Task.Run(Housekeeping.CleanOldVersions);
                SetStatus(GameStarter.AlreadyRunning() ? "Close 7 Days to Die first: a running game may still use an older version." : $"Freed {ContentSync.FormatSize(freed)}.");
                ShowUsage(); cleanOld.IsEnabled = true;
            };
            var clearDl = new Button { Content = "Clear downloaded server files" };
            ToolTip.SetTip(clearDl, "Servers download what they need again on your next join.");
            clearDl.Click += async (_, __) =>
            {
                clearDl.IsEnabled = false;
                var freed = await Task.Run(Housekeeping.ClearDownloads);
                SetStatus(GameStarter.AlreadyRunning() ? "Close 7 Days to Die first." : $"Freed {ContentSync.FormatSize(freed)}. Servers download their files again when you join.");
                ShowUsage(); clearDl.IsEnabled = true;
            };
            form.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { cleanOld, clearDl } });

            form.Children.Add(new TextBlock { Text = "About", FontSize = 16, FontWeight = FontWeight.SemiBold, FontFamily = Heading, Foreground = Fg, Margin = new Thickness(0, 24, 0, 0) });
            form.Children.Add(new TextBlock
            {
                Text = $"Day8 Launcher {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)} by Steel Hull Studio (GPL-3.0-or-later). Settings file: {LauncherSettings.FilePath()}\n" +
                       "Built with Avalonia (MIT), SkiaSharp and HarfBuzzSharp (MIT), .NET (MIT), the Inter and Space Grotesk typefaces (SIL Open Font License 1.1).\n" +
                       "7 Days to Die is a trademark of The Fun Pimps; Day8 is not affiliated with The Fun Pimps or Valve.",
                Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            });
            var nuiExe = NuiPackage.NewestInstalled();
            var nuiVer = nuiExe != null ? Path.GetFileName(Path.GetDirectoryName(nuiExe)) : null;
            form.Children.Add(new TextBlock
            {
                Text = nuiVer == null
                    ? "Day8 NUI (the HTML engine for server screens) is not installed; it is downloaded when a server needs it."
                    : $"Day8 NUI {nuiVer} (the HTML engine for server screens, in {Path.GetDirectoryName(nuiExe)}) contains the Chromium Embedded Framework (BSD licence), " +
                      "Chromium and its third-party components (their notices are in Chromium-CREDITS.html), CefSharp (BSD licence) and the .NET runtime (MIT). The licence texts are in its licenses folder.",
                Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            });
            if (nuiVer != null)
            {
                var lic = new Button { Content = "Open the Day8 NUI licences" };
                lic.Click += (_, __) => OpenFolder(NuiPackage.LicensesDir(nuiVer));
                form.Children.Add(lic);
            }
            return new ScrollViewer { Content = form };
        }

        private static void OpenFolder(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo(GameInstall.IsWindows ? "explorer" : "xdg-open", dir) { UseShellExecute = false });
            }
            catch { }
        }

        // ---------------------------------------------------------------- data

        private async Task Refresh()
        {
            SetStatus("Looking for Steam and 7 Days to Die…", busyIndicator: true);
            _game = await Task.Run(() => _settings.Detect());
            LauncherLog.Write($"detect: steam={_game.SteamRoot} running={_game.SteamRunning} game={_game.GameDir} problems={string.Join(" | ", _game.Problems)}");
            if (_game.Ready) { _setupStatus.Text = "● Ready to play"; _setupStatus.Foreground = Good; }
            else { _setupStatus.Text = "● " + (_game.Problems.FirstOrDefault() ?? "Not ready"); _setupStatus.Foreground = Warn; ToolTip.SetTip(_setupStatus, _setupStatus.Text); }

            SetStatus("Loading the server list…", busyIndicator: true);
            _ = LoadForumNewsAsync();
            try
            {
                var list = await ServerList.FetchAsync(_settings.MasterUrl);
                _servers = list;
                FillList();
                await ServerList.PingAll(list);
                FillList();
                SetStatus(_game.Ready ? "Ready." : string.Join(" ", _game.Problems), busyIndicator: false, warn: !_game.Ready);
            }
            catch (Exception e)
            {
                SetStatus("The server list could not be loaded: " + e.Message, busyIndicator: false, warn: true);
            }
            Loaded = true;
            if (!_updateChecked) { _updateChecked = true; _ = CheckForUpdate(); }
            else _ = CheckUpdateNow();
        }

        private DateTime _lastUpdateCheckUtc = DateTime.MinValue;
        private bool _checkingUpdate;

        private async Task<bool> CheckUpdateNow(bool forceCooldown = true)
        {
            if (_updateButton.IsVisible || _checkingUpdate) return false;
            var now = DateTime.UtcNow;
            if (forceCooldown && (now - _lastUpdateCheckUtc) < TimeSpan.FromSeconds(30)) return false;
            _checkingUpdate = true;
            _lastUpdateCheckUtc = now;
            try
            {
                var u = await SelfUpdate.CheckAsync("app");
                if (u.Available && !SelfUpdate.KnownBroken(u))
                {
                    _updateButton.Content = $"Restart to update to {u.Latest}";
                    _updateButton.IsEnabled = true; _updateButton.IsVisible = true;
                    _updateButton.Background = Accent; _updateButton.Foreground = Brushes.White;
                    return true;
                }
            }
            catch { /* offline: try again later */ }
            finally { _checkingUpdate = false; }
            return false;
        }

        /// <summary>
        /// The update window installed the newest launcher at start. While the launcher stays open, look again every
        /// 30 minutes (or on Refresh, with a 30 s cooldown); a newer version shows a restart button.
        /// </summary>
        private async Task CheckForUpdate()
        {
            while (true)
            {
                if (await CheckUpdateNow(forceCooldown: false)) return;
                await Task.Delay(TimeSpan.FromMinutes(30));
            }
        }

        private void FillList()
        {
            _filling = true;
            try
            {
                IEnumerable<Day8Server> pool = _servers;
                if (_tab == "fav") pool = pool.Where(x => _settings.IsFavorite(x.Id));
                else if (_tab == "history")
                {
                    var order = _settings.History.Select((h, i) => (h, i)).ToList();
                    int Rank(Day8Server x) { var hit = order.FirstOrDefault(o => o.h.Id == x.Id || o.h.Address == x.Address); return hit.h == null ? int.MaxValue : hit.i; }
                    pool = pool.Where(x => Rank(x) != int.MaxValue).OrderBy(Rank);
                }

                // Languages and tags offered are those of the servers in this tab.
                var poolList = pool.ToList();
                var langs = poolList.Select(x => x.Locale).Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
                var chosenLang = _lang.SelectedItem as string;
                _lang.ItemsSource = new[] { "All languages" }.Concat(langs).ToList();
                _lang.SelectedItem = chosenLang != null && langs.Contains(chosenLang) ? chosenLang : "All languages";
                var lang = _lang.SelectedItem as string;

                var q = (_search.Text ?? "").Trim();
                System.Text.RegularExpressions.Regex rx = null;
                if (q.Length > 2 && q.StartsWith("/") && q.EndsWith("/"))
                    try { rx = new System.Text.RegularExpressions.Regex(q.Substring(1, q.Length - 2), System.Text.RegularExpressions.RegexOptions.IgnoreCase); } catch { }
                bool Match(Day8Server x)
                {
                    if (q.Length == 0) return true;
                    var hay = string.Join(" ", new[] { x.Name, x.Description, x.Locale, x.World }.Concat(x.Tags ?? new List<string>()).Where(t => t != null));
                    return rx != null ? rx.IsMatch(hay) : hay.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
                }
                var filtered = poolList.Where(x =>
                    Match(x) &&
                    !(_hideEmpty.IsChecked == true && x.Players == 0) &&
                    !(_hideFull.IsChecked == true && x.MaxPlayers > 0 && x.Players >= x.MaxPlayers) &&
                    (lang == null || lang == "All languages" || string.Equals(x.Locale, lang, StringComparison.OrdinalIgnoreCase))).ToList();

                // Tag chips with counts (of the servers that pass the other filters); a chosen tag narrows the list.
                var counts = filtered.SelectMany(x => (x.Tags ?? new List<string>()).Distinct(StringComparer.OrdinalIgnoreCase))
                    .GroupBy(t => t.ToLowerInvariant()).Select(gr => (tag: gr.Key, n: gr.Count())).OrderByDescending(t => t.n).ThenBy(t => t.tag).Take(16).ToList();
                _tagFilter.RemoveWhere(t => counts.All(c => c.tag != t));
                _tagsPanel.Children.Clear();
                foreach (var (tag, n) in counts)
                {
                    var on = _tagFilter.Contains(tag);
                    var chip = new Button { Content = $"{tag}  {n}", FontSize = 12, Padding = new Thickness(9, 3), Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(2),
                                            Background = on ? Accent : Brush.Parse("#211a16"), Foreground = on ? Brushes.White : Fg };
                    var t = tag;
                    chip.Click += (_, __) => { if (!_tagFilter.Remove(t)) _tagFilter.Add(t); FillList(); };
                    _tagsPanel.Children.Add(chip);
                }
                if (_tagFilter.Count > 0)
                    filtered = filtered.Where(x => _tagFilter.All(t => (x.Tags ?? new List<string>()).Any(xt => string.Equals(xt, t, StringComparison.OrdinalIgnoreCase)))).ToList();

                IEnumerable<Day8Server> sorted = filtered;
                if (_tab != "history")
                    sorted = _sort switch
                    {
                        "name" => _sortDesc ? filtered.OrderByDescending(x => x.Name) : filtered.OrderBy(x => x.Name),
                        "lang" => _sortDesc ? filtered.OrderByDescending(x => x.Locale) : filtered.OrderBy(x => x.Locale),
                        "ping" => _sortDesc ? filtered.OrderByDescending(x => x.PingMs ?? 9999) : filtered.OrderBy(x => x.PingMs ?? 9999),
                        _ => _sortDesc ? filtered.OrderByDescending(x => x.Players).ThenBy(x => x.PingMs ?? 9999) : filtered.OrderBy(x => x.Players),
                    };
                var shown = sorted.ToList();
                foreach (var b in _colHead.Children.OfType<Button>())
                {
                    var key = (string)b.Tag;
                    var label = key switch { "name" => "NAME", "lang" => "LANGUAGE", "ping" => "PING", _ => "PLAYERS" };
                    b.Content = key == _sort && _tab != "history" ? label + (_sortDesc ? " ▾" : " ▴") : label;
                    b.Foreground = key == _sort ? Fg : Muted;
                }

                var keep = _selected?.Id ?? _settings.LastServerId;
                _list.ItemsSource = shown;
                _list.SelectedItem = shown.FirstOrDefault(x => x.Id == keep) ?? shown.FirstOrDefault();
                _listInfo.Text = _servers.Count == 0 ? "No Day8 servers online right now."
                    : _tab == "fav" && poolList.Count == 0 ? "No favourites yet: click the star of a server."
                    : _tab == "history" && poolList.Count == 0 ? "You have not joined a listed server yet."
                    : $"{shown.Count} of {_servers.Count} server(s)";
            }
            finally { _filling = false; }
            if (_view == "home") BuildHome();
        }

        // ---------------------------------------------------------------- launching

        private async Task Launch(string address, bool force, Day8Server server = null)
        {
            if (_busy) return;
            var times = new JoinTimes();   // every step's time in launcher.log, to see what a join waits for
            string ip = null; int port = 0;
            if (!string.IsNullOrEmpty(address))
            {
                var parts = address.Split(':');
                if (parts.Length != 2 || !int.TryParse(parts[1], out port) || port < 1 || port > 65535 || parts[0].Length == 0)
                { SetStatus("Use IP:port, for example 203.0.113.10:26900", warn: true); return; }
                ip = parts[0];
            }
            _game = await times.Step("detect", () => Task.Run(() => _settings.Detect()));
            Func<Task> retry = () => Launch(address, false, server);
            if (!_game.Ready)
            {
                ShowError(new LaunchFailure("you", "7 Days to Die cannot start yet", string.Join("\n", _game.Problems),
                    _game.Problems.Concat(new[] { "Fix that, then press Retry. Settings shows what the launcher found." }).ToArray()), retry);
                return;
            }
            if (server != null && !force)
            {
                var vc = GameVersion.Check(_game, server.GameVersion);
                if (vc.Known && !vc.Match)
                {
                    ShowError(new LaunchFailure("you", "Your game version differs from the server's", vc.Message,
                        $"Press \"Switch my game to {vc.Needed?.Description ?? vc.ServerVersion}\" in the server's panel: the launcher switches Steam for you.",
                        $"Or in Steam: right-click 7 Days to Die → Properties → Betas → choose '{vc.Needed?.Name ?? "the server's version"}'.",
                        "Then press Retry."), retry);
                    ShowDetails();
                    return;
                }
            }
            if (!force && GameStarter.AlreadyRunning())
            {
                _pendingAfterWarning = address;
                SetStatus("7 Days to Die is already running. Close it first: two copies break each other.", warn: true);
                _startAnyway.IsVisible = true;
                return;
            }

            if (_selected != null && address == _selected.Address) _settings.LastServerId = _selected.Id;
            else if (!string.IsNullOrEmpty(address)) _settings.RememberDirect(address);
            if (!string.IsNullOrEmpty(address)) _settings.RememberJoin(server?.Id, server?.Name, address);
            try { _settings.Save(); } catch { }

            SetBusy(true);
            SetStatus(ip == null ? "Starting 7 Days to Die…" : $"Starting 7 Days to Die and connecting to {address}…", busyIndicator: true);
            // The list may be hours old: the server can have restarted with another Day8Core or new files since.
            if (server != null && !string.IsNullOrEmpty(server.Id))
            {
                try
                {
                    var fresh = (await times.Step("server entry", () => ServerList.FetchAsync(_settings.MasterUrl))).FirstOrDefault(x => x.Id == server.Id);
                    if (fresh != null) server = fresh;
                }
                catch (Exception e) { LauncherLog.Write("join: could not refresh the server entry (" + e.Message + "); using the listed one"); }
                LauncherLog.Write($"join {server.Id} {server.Name}: Day8Core {server.Day8Version ?? "?"} ({server.Channel ?? "?"}), files {server.ContentHash ?? "-"}");
            }
            Task<string> brandBg = null, brandLogo = null;
            Task trim = Task.CompletedTask;
            try
            {
                var start = _game;
                string loadscreen = null;
                var extraArgs = server?.UiArgs() ?? new List<string>();
                // A server with a password: asked for (or the saved one checked) before anything is downloaded or started. The game
                // gets it in a file it reads once and deletes, and connects with it at once (Day8Core 0.7.209+).
                if (server != null && server.Password && ip != null)
                {
                    var pw = await times.Step("password", () => JoinPassword(server));
                    if (pw == null) { SetStatus("Stopped: nothing was started."); return; }
                    extraArgs.Add("-day8passwordfile=" + GameStarter.GamePath(ServerPassword.WriteForGame(ContentSync.ServerDir(server.Id ?? server.Address), pw)));
                }
                // The server's branding comes alongside the steps below (after the password, like every download): it needs none of them.
                if (server?.Branding != null && (server.Branding.Background != null || server.Branding.Logo != null || server.Branding.AccentColor != null))
                {
                    var b = server.Branding;
                    brandBg = times.Step("branding background", () => ImageCache.FileAsync(b.Background));
                    brandLogo = times.Step("branding logo", () => ImageCache.FileAsync(b.Logo));
                }
                // Always through the Day8 profile: its Mods folder holds only what Day8 allows (never DLL mods).
                if (Day8Profile.Supported)
                {
                    string coreDir, coreVersion;
                    try { (coreDir, coreVersion) = await times.Step("Day8Core", () => Day8Profile.EnsureDay8Core(t => Dispatcher.UIThread.Post(() => SetStatus(t + NuiStillComing(), busyIndicator: true)), server?.Day8Version, server?.Channel)); }
                    catch (Exception e)
                    {
                        throw new LaunchFailure("day8", "Day8Core could not be downloaded", e.Message,
                            "Check your internet connection and press Retry.",
                            "Day8Core is the part of Day8 that runs inside the game. The launcher downloads each version once.",
                            "If it keeps failing, the Day8 download server may be down for a moment: try again in a few minutes.");
                    }
                    // Experimental settings the player switched on (Settings), only for a join of a server and only with a
                    // Day8Core that has them working (the version this join starts the game with).
                    if (ip != null) extraArgs.AddRange(_settings.ExperimentalGameArgs(coreVersion, LauncherLog.Write));
                    var modDirs = new List<string>();
                    loadscreen = null;
                    // "Day8 mods only" off: the player's own mods come along (code mods are asked about below).
                    if (!_settings.Day8ModsOnly && _game.GameDir != null)
                        modDirs.AddRange(ModScanner.ScanModsFolder(Path.Combine(_game.GameDir, "Mods"), "game").Where(m => m.Kind == ModKind.Xml || m.Kind == ModKind.Code).Select(m => m.Dir));
                    var codeMods = new List<CodeMod>();
                    if (server != null && !string.IsNullOrEmpty(server.ContentUrl))
                    {
                        _filesBar.IsVisible = true; _filesBar.Value = 0;
                        _filesText.Text = "Checking the server's files…";
                        SetStatus("Checking the server's files…", busyIndicator: true);
                        var lastUi = DateTime.MinValue;
                        SyncResult sync;
                        _left.Remove(FilesPart);
                        if (_left.LeftOf(NuiPart) == 0) _left.Remove(NuiPart);   // an engine that came before this join is not part of it
                        try { sync = await times.Step("server files", () => ContentSync.SyncAsync(server, p =>
                        {
                            // Only what this join downloads counts (files already in the cache are there).
                            if (p.DownloadBytes > 0) _left.Set(FilesPart, p.DoneBytes - (p.TotalBytes - p.DownloadBytes), p.DownloadBytes, Now);
                            if ((DateTime.UtcNow - lastUi).TotalMilliseconds < 200 && p.DoneFiles < p.TotalFiles) return;
                            lastUi = DateTime.UtcNow;
                            var text = p.DownloadBytes == 0 ? "Checking the server's files…" + NuiStillComing()
                                : (p.World != null ? $"The world {p.World} comes with the server's files. " : "") + (_left.Text() ?? "Checking the server's files…");
                            var frac = _left.Total > 0 ? 1 - (double)_left.Left / _left.Total : p.Fraction;
                            Dispatcher.UIThread.Post(() => { _filesBar.Value = frac; _filesText.Text = text; SetStatus(text, busyIndicator: true); });
                        }, gameDir: _game.GameDir, gameStreams: ContentSync.GameStreams(server.Day8Version, coreVersion))); }
                        catch (Exception e)
                        {
                            throw new LaunchFailure("server", "The server's files could not be downloaded", e.Message,
                                "The server may be restarting or busy: wait a minute and press Retry.",
                                "Check your internet connection.",
                                "If it keeps failing, tell the server's owner: the details below say which file.");
                        }
                        modDirs.AddRange(sync.ModDirs);
                        codeMods.AddRange(sync.CodeMods);
                        loadscreen = sync.Loadscreen ?? GameStarter.FindLoadscreen(sync.ResourceDirs);
                        extraArgs.AddRange(sync.GameArgs());
                        _filesBar.Value = 1;
                        _filesText.Text = $"Up to date: {sync.Packs} pack(s), {ContentSync.FormatSize(sync.TotalBytes)}" +
                                          (sync.World != null ? $", the world {sync.World} included" : "") +
                                          (sync.WorldCheck != null && sync.WorldSame ? $" {sync.WorldCheck}." : "") +
                                          (sync.DownloadedBytes > 0 ? $" ({ContentSync.FormatSize(sync.DownloadedBytes)} downloaded now)." : ".") +
                                          (sync.DemandFiles > sync.DemandCached ? $" {ContentSync.FormatSize(sync.DemandBytes)} of models come in the game when they are needed." : "");
                        // The cache stays under its limit (the least recently used files go; this server's join files stay). It runs
                        // alongside the steps up to the game's start, which only use this server's join files; the game starts after it.
                        var limitGb = _settings.CacheLimitGB;
                        var joinShas = sync.JoinShas;
                        if (limitGb > 0) trim = times.Step("cache trim", () => Task.Run(() => { Housekeeping.TrimCache(limitGb * (1L << 30), joinShas); }));
                        // Day8 NUI is part of Day8: every server gets it, no question asked.
                        var nui = await times.Step("NUI", () => EnsureNui());
                        if (nui == null)
                            throw new LaunchFailure("day8", "Day8 NUI could not be downloaded", "Day8 NUI draws the server's own screens in the game (menus, HUD, maps). It is not on this PC yet and could not be downloaded.",
                                "Check your internet connection and press Retry.", $"It is downloaded once ({NuiPackage.SizeText(_nuiInfo)}); later updates are only needed when a new engine comes out.");
                        extraArgs.Add(NuiPackage.GameArg(nui));
                    }
                    // Day8 never runs DLL mods: what would come along is asked about first (the mods linked into the Day8
                    // profile, the game's user data Mods folder, and the server's own code mods).
                    codeMods.AddRange(CodeModGuard.Check(modDirs, ModScanner.UserDataModsDir(_game)));
                    if (codeMods.Count > 0)
                    {
                        if (!await AskCodeMods(codeMods)) { SetStatus("Stopped: nothing was started."); return; }
                        modDirs = modDirs.Where(d => !codeMods.Any(c => c.Dir != null && Path.GetFullPath(c.Dir) == Path.GetFullPath(d))).ToList();
                        // Mods in the user data folder can only be left out by starting with the Day8 profile's own one.
                        if (codeMods.Any(c => c.InUserData)) extraArgs.AddRange(LocalServer.ProfileArguments());
                    }
                    var dirs = modDirs;
                    start = await times.Step("Day8 profile", () => Task.Run(() => Day8Profile.Prepare(_game, coreDir, dirs, out _)));
                }
                // The server's branding on Day8's loading screen (what its own loading screen leaves open).
                if (brandBg != null)
                {
                    var bg = await brandBg;
                    var logo = await brandLogo;
                    var accent = server.Branding.AccentColor != null && System.Text.RegularExpressions.Regex.IsMatch(server.Branding.AccentColor, "^#[0-9a-fA-F]{6}$") ? server.Branding.AccentColor : "";
                    extraArgs.Add($"-day8brand={(bg != null ? GameStarter.GamePath(bg) : "")}|{(logo != null ? GameStarter.GamePath(logo) : "")}|{accent}");
                }
                await trim;
                var r = await times.Step("game start", () => Task.Run(() => GameStarter.StartDetached(start, ip, port, null, server?.Name, false, loadscreen, extraArgs)));
                LauncherLog.Write(times.Summary());
                await GameStarter.WaitForGame(r, 90, s => Dispatcher.UIThread.Post(() => SetStatus($"Waiting for 7 Days to Die… {s + 1} s", busyIndicator: true)));
                if (r.GameRunning)
                {
                    SetStatus(ip == null ? "7 Days to Die is running. You can close the launcher." : "7 Days to Die is running and connects by itself. You can close the launcher.");
                    // Once the game has ended its log is checked (crash and conflict check), now or at the launcher's next start.
                    CrashCheck.StartSession("server", server?.Name ?? address);
                    _ = WatchGameEnd("server");
                }
                else
                    ShowError(new LaunchFailure("you", "7 Days to Die did not start", $"{r.Problem}\nLog: {r.LogPath}",
                        "Check that Steam is running and that you are logged in.",
                        "Start 7 Days to Die once from Steam, close it, and press Retry.",
                        "Still not? Press Open log folder and send game-start.log to Day8 support or to the server's owner."), retry);
            }
            catch (LaunchFailure f) { ShowError(f, retry); }
            catch (Exception e) { ShowError(new LaunchFailure("day8", "Something went wrong while starting", e.ToString(), "Press Retry.", "If it keeps happening, press Open log folder and send launcher.log to Day8 support."), retry); }
            finally { SetBusy(false); }
        }

        private Task<string> _nuiUpdate;
        private NuiPackage.Info _nuiInfo;   // the last versions.json entry of the player's channel (its size for messages)

        /// <summary>
        /// Day8 NUI (the HTML engine) is part of Day8, like Day8Core: the launcher keeps the version of its channel
        /// installed by itself, in the background from the moment it opens. Returns Day8Nui.exe, or null when there is no
        /// engine at all (then the join stops with a message).
        /// </summary>
        private Task<string> UpdateNui(Action<NuiPackage.Progress> progress = null)
        {
            if (_nuiUpdate != null && !_nuiUpdate.IsCompleted) return _nuiUpdate;
            _nuiProgress = progress;
            return _nuiUpdate = Task.Run(async () =>
            {
                NuiPackage.Info info;
                try { info = await NuiPackage.CheckAsync(_settings.UpdateChannel); }
                catch (Exception e) { LauncherLog.Write("NUI: version check failed (" + e.Message + ")"); return NuiPackage.NewestInstalled(); }
                _nuiInfo = info ?? _nuiInfo;
                if (info == null) return NuiPackage.NewestInstalled();
                var have = NuiPackage.Installed(info);
                if (have != null) return have;
                LauncherLog.Write($"NUI: downloading {info.Version} ({(info.Brotli ? "Brotli package" : "zip")}, {ContentSync.FormatSize(NuiPackage.Remaining(info))})");
                try
                {
                    var exe = await NuiPackage.EnsureAsync(info, p => { NuiSeen(p); _nuiProgress?.Invoke(p); });
                    _left.Complete(NuiPart, Now);   // stays in the join's sum until the next join, so its bar never goes back
                    return exe;
                }
                catch (Exception e) { _left.Remove(NuiPart); LauncherLog.Write("NUI: download failed (" + e.Message + ")"); return NuiPackage.NewestInstalled(); }
                finally { Dispatcher.UIThread.Post(() => { _nuiLineWanted = false; _nuiLine.IsVisible = false; }); }
            });
        }

        private Action<NuiPackage.Progress> _nuiProgress;

        // What is still to come before the game can start (the server's files, Day8 NUI), for one honest line in a join.
        private readonly DownloadsLeft _left = new DownloadsLeft();
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private double Now => _clock.Elapsed.TotalSeconds;
        private const string NuiPart = "Day8 NUI", FilesPart = "the server's files";
        private bool _nuiLineWanted;

        /// <summary>Every step of the engine's download, joining or not: counted for the join's line, and shown in the bottom bar while no join runs.</summary>
        private void NuiSeen(NuiPackage.Progress p)
        {
            if (p.Phase == "download") _left.Set(NuiPart, p.Done, p.Total, Now);
            else _left.Complete(NuiPart, Now);
            var eta = p.Phase == "download" ? DownloadsLeft.Eta(_left.LeftOf(NuiPart), _left.Rate) : null;
            var text = p.Phase switch
            {
                "check" => "Day8 NUI is downloaded; checking it…",
                "unpack" => p.Total > 0 ? $"Unpacking Day8 NUI: {ContentSync.FormatSize(p.Done)} of {ContentSync.FormatSize(p.Total)}" : "Unpacking Day8 NUI…",
                _ => $"Day8 NUI, needed once for every server: {ContentSync.FormatSize(p.Done)} of {ContentSync.FormatSize(p.Total)}" + (eta != null ? ", " + eta : ""),
            };
            Dispatcher.UIThread.Post(() => { _nuiLineWanted = true; _nuiLine.Text = text; _nuiLine.IsVisible = !_busy; });
        }

        /// <summary>" Day8 NUI: 140 MB still to come." while the engine downloads, else nothing.</summary>
        private string NuiStillComing()
        {
            var left = _left.LeftOf(NuiPart);
            return left > 0 ? $" Day8 NUI: {ContentSync.FormatSize(left)} still to come." : "";
        }

        /// <summary>Before a join: the engine must be there. A download in progress shows its progress here.</summary>
        private async Task<string> EnsureNui()
        {
            var task = UpdateNui();
            // No engine at all yet: it comes once, for every server (else this is an update of the one here).
            var first = NuiPackage.NewestInstalled() == null;
            _nuiProgress = p =>
            {
                string t; double frac;
                switch (p.Phase)
                {
                    case "check": t = "Day8 NUI is downloaded; checking it…"; frac = 1; break;
                    case "unpack":
                        t = p.Total > 0 ? $"Unpacking Day8 NUI: {ContentSync.FormatSize(p.Done)} of {ContentSync.FormatSize(p.Total)}" : "Unpacking Day8 NUI…";
                        frac = p.Fraction; break;
                    default:
                        t = (_left.Text() ?? $"{(first ? "Downloading" : "Updating")} Day8 NUI: {ContentSync.FormatSize(p.Done)} of {ContentSync.FormatSize(p.Total)}")
                            + (first ? " (Day8 NUI draws the server's screens; it comes once, for every server)" : "");
                        frac = _left.Total > 0 ? 1 - (double)_left.Left / _left.Total : p.Fraction; break;
                }
                Dispatcher.UIThread.Post(() => { _filesBar.Value = frac; _filesText.Text = t; SetStatus(t, busyIndicator: true); });
            };
            if (!task.IsCompleted) SetStatus(first ? "Downloading Day8 NUI (it draws the server's screens; it comes once, for every server)…" : "Updating Day8 NUI…", busyIndicator: true);
            var exe = await task;
            _nuiProgress = null;
            if (exe == null) SetStatus("Day8 NUI could not be downloaded. Check your internet connection and press Play again.", warn: true);
            return exe;
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            foreach (var b in _playButtons) b.IsEnabled = !busy;
            _nuiLine.IsVisible = !busy && _nuiLineWanted;   // in a join the engine is part of the join's own line
        }

        private void SetStatus(string text, bool busyIndicator = false, bool warn = false)
        {
            _status.Text = text;
            ToolTip.SetTip(_status, text);
            _status.Foreground = warn ? Warn : Muted;
            _progress.IsVisible = busyIndicator;
            if (!warn) _startAnyway.IsVisible = false;
        }
    }
}
