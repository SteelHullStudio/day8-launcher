using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Day8.Launcher.App
{
    // My Servers: only while signed in. The servers on the account's own server keys (from the site), and admin pages the player adds,
    // which stay on this computer (Day8.Launcher.Core/AdminPages.cs).
    public partial class MainWindow
    {
        private List<OwnServer> _ownServers;
        private string _ownError;
        private bool _ownLoading;
        private DateTime _ownLoadedAt;
        private string _ownFor;   // the sign-in the list belongs to: another sign-in starts afresh
        private List<AdminPage> _adminPages;
        private string _adminPagesFor;
        private readonly Dictionary<string, bool?> _answers = new Dictionary<string, bool?>();
        private readonly Dictionary<string, string> _suggested = new Dictionary<string, string>();   // server id → admin page address that answered
        private int _editing = -1;
        private string _formError;
        private CancellationTokenSource _probeLoop;
        private bool _sample;
        private ScrollViewer _myServersScroll;

        partial void UpdateAccountNav()
        {
            foreach (var b in _navButtons) if ((string)b.Tag == "myservers") b.IsVisible = SignedIn;
        }

        public void ShowMyServers() => Navigate("myservers");

        private List<AdminPage> AdminList()
        {
            var id = _account?.SteamId ?? "account";
            if (_adminPages == null || _adminPagesFor != id) { _adminPages = AdminPages.Load(_account?.SteamId); _adminPagesFor = id; _editing = -1; }
            return _adminPages;
        }

        private void SaveAdminList()
        {
            try { AdminPages.Save(_account?.SteamId, _adminPages); }
            catch (Exception e) { LauncherLog.Write("admin pages: could not save (" + e.GetType().Name + ")"); SetStatus("The admin pages could not be saved.", warn: true); }
        }

        private Control BuildMyServers()
        {
            if (!SignedIn) return new Border();
            if (_ownFor != _token) { _ownFor = _token; _ownServers = null; _ownError = null; _ownLoadedAt = default; _suggested.Clear(); _answers.Clear(); }
            if (!_sample && !_ownLoading && AccountClient.ServersStale(_ownLoadedAt, DateTime.UtcNow)) _ = LoadOwnServers();
            if (!_sample) StartProbes();

            var page = new StackPanel { Spacing = 12, Margin = new Thickness(20, 16, 20, 20), MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Left };
            page.Children.Add(new TextBlock { Text = "My Servers", FontSize = 26, FontWeight = FontWeight.Bold, FontFamily = Heading, Foreground = Fg });
            page.Children.Add(new TextBlock { Text = "Your own servers and their admin pages. Only you see this tab, while you are signed in.", Foreground = Muted, TextWrapping = TextWrapping.Wrap });

            // ---- the servers on the account's own server keys
            page.Children.Add(Heading2("Your servers"));
            if (_ownServers == null)
                page.Children.Add(new TextBlock { Text = _ownError ?? "Loading your servers…", Foreground = _ownError != null ? Warn : Muted, TextWrapping = TextWrapping.Wrap });
            else if (_ownServers.Count == 0)
            {
                var none = new StackPanel { Spacing = 8 };
                none.Children.Add(new TextBlock { Text = "No servers yet. A server shows up here once it runs with a server key from your account.", Foreground = Muted, TextWrapping = TextWrapping.Wrap });
                var keys = new Button { Content = "Server keys on the Day8 site ↗" };
                keys.Click += (_, __) => OpenUrl(Site + "/account/");
                none.Children.Add(keys);
                page.Children.Add(Card(none));
            }
            else
            {
                if (_ownError != null) page.Children.Add(new TextBlock { Text = _ownError, Foreground = Warn, TextWrapping = TextWrapping.Wrap });
                foreach (var s in _ownServers) page.Children.Add(OwnServerCard(s));
            }

            // ---- admin pages
            page.Children.Add(Heading2("Admin pages"));
            page.Children.Add(new TextBlock { Text = "Add the admin page of any server you run, also one behind a VPN. The addresses stay on this computer, and a click opens the page in your own browser.", Foreground = Muted, TextWrapping = TextWrapping.Wrap });
            var list = AdminList();
            for (int i = 0; i < list.Count; i++) page.Children.Add(AdminRow(list, i));
            page.Children.Add(AdminForm(list));
            // a rebuild (a dot that changes, up or down, a new page) keeps the place you scrolled to; Edit shows the form instead
            var keep = _main.Content is ScrollViewer old && old == _myServersScroll ? old.Offset : default;
            var sv = new ScrollViewer { Content = page };
            _myServersScroll = sv;
            if (_editing < 0 && keep != default) Dispatcher.UIThread.Post(() => sv.Offset = keep, DispatcherPriority.Loaded);
            return sv;
        }

        private static Ellipse Dot(bool? on) => new Ellipse
        {
            Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center,
            Fill = on == true ? Good : on == false ? Brush.Parse("#c0392b") : Brush.Parse("#5a5048"),
        };

        private Control OwnServerCard(OwnServer s)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,14,*,14,Auto") };
            g.Children.Add(Dot(s.Online));
            var info = new StackPanel { Spacing = 3 };
            info.Children.Add(new TextBlock { Text = s.Name ?? s.Label ?? "Server", FontSize = 17, FontWeight = FontWeight.SemiBold, FontFamily = Heading, Foreground = Fg, TextTrimming = TextTrimming.CharacterEllipsis });
            var bits = new List<string>();
            if (s.Online) { bits.Add("online"); bits.Add($"{s.Players}/{s.MaxPlayers} players"); }
            else bits.Add(s.LastSeen > DateTime.MinValue ? "offline · last seen " + Ago(s.LastSeen) : "not seen yet");
            if (s.Day8Version != null) bits.Add("Day8 " + s.Day8Version);
            if (s.Label != null && s.Name != null && s.Label != s.Name) bits.Add("key: " + s.Label);
            info.Children.Add(new TextBlock { Text = string.Join("  ·  ", bits), Foreground = Muted });
            if (_suggested.TryGetValue(s.Id ?? "", out var found) && !AdminList().Any(p => SameAddress(p.Url, found)))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
                row.Children.Add(new TextBlock { Text = "Its admin page answers at " + found, Foreground = Fg, VerticalAlignment = VerticalAlignment.Center });
                var add = new Button { Content = "Add admin page", Padding = new Thickness(10, 3) };
                add.Click += (_, __) =>
                {
                    AdminList().Add(new AdminPage { Name = AdminPages.CleanName(s.Name ?? s.Label, found), Url = found });
                    SaveAdminList(); Navigate("myservers");
                };
                row.Children.Add(add);
                info.Children.Add(row);
            }
            Grid.SetColumn(info, 2); g.Children.Add(info);
            if (s.Address != null)
            {
                var join = new Button { Content = "JOIN", FontWeight = FontWeight.Bold, FontFamily = Heading, Background = Accent, Foreground = Brushes.White, Padding = new Thickness(22, 8), VerticalAlignment = VerticalAlignment.Center, IsEnabled = !_busy, Tag = "play" };
                join.Click += async (_, __) =>
                {
                    var listed = _servers.FirstOrDefault(x => x.Id == s.Id) ?? _servers.FirstOrDefault(x => x.Address == s.Address);
                    if (listed != null) _selected = listed;
                    await Launch(s.Address, false, listed);
                };
                _playButtons.Add(join);
                Grid.SetColumn(join, 4); g.Children.Add(join);
            }
            return Card(g);
        }

        private static bool SameAddress(string a, string b) =>
            Uri.TryCreate(a, UriKind.Absolute, out var x) && Uri.TryCreate(b, UriKind.Absolute, out var y) && x.Scheme == y.Scheme && x.Authority.Equals(y.Authority, StringComparison.OrdinalIgnoreCase);

        private Control AdminRow(List<AdminPage> list, int i)
        {
            var p = list[i];
            _answers.TryGetValue(p.Url, out var answers);
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,14,*,14,Auto") };
            var dot = Dot(answers);
            ToolTip.SetTip(dot, answers == true ? "The page answers." : answers == false ? "The page does not answer from this computer." : "Checking…");
            g.Children.Add(dot);
            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock { Text = p.Name, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Fg, TextTrimming = TextTrimming.CharacterEllipsis });
            info.Children.Add(new TextBlock { Text = p.Url, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis });
            var note = AdminPages.Note(p.Url);
            if (note != null) info.Children.Add(new TextBlock { Text = note, Foreground = Warn, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(info, 2); g.Children.Add(info);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            Button B(string text, string tip, Action click, bool enabled = true)
            {
                var b = new Button { Content = text, IsEnabled = enabled, Padding = new Thickness(10, 4) };
                if (tip != null) ToolTip.SetTip(b, tip);
                b.Click += (_, __) => click();
                buttons.Children.Add(b);
                return b;
            }
            var open = B("Open ↗", "Opens the page in your own browser.", () => { var u = AdminPages.Clean(p.Url, out _); if (u != null) OpenUrl(u); });
            open.Background = Accent; open.Foreground = Brushes.White;
            B("↑", "Move up", () => { if (AdminPages.Move(list, i, -1)) { SaveAdminList(); Navigate("myservers"); } }, i > 0);
            B("↓", "Move down", () => { if (AdminPages.Move(list, i, +1)) { SaveAdminList(); Navigate("myservers"); } }, i < list.Count - 1);
            B("Edit", null, () => { _editing = i; _formError = null; Navigate("myservers"); });
            B("Remove", null, () => { list.RemoveAt(i); _editing = -1; SaveAdminList(); Navigate("myservers"); });
            Grid.SetColumn(buttons, 4); g.Children.Add(buttons);
            return Card(g);
        }

        private Control AdminForm(List<AdminPage> list)
        {
            var editing = _editing >= 0 && _editing < list.Count ? list[_editing] : null;
            var box = new StackPanel { Spacing = 8 };
            box.Children.Add(new TextBlock { Text = editing != null ? "Change admin page" : "Add admin page", FontWeight = FontWeight.SemiBold, Foreground = Fg });
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("220,8,*,8,Auto,8,Auto") };
            var name = new TextBox { Watermark = "Name, e.g. My server", MaxLength = AdminPages.MaxName, Text = editing?.Name };
            var url = new TextBox { Watermark = "Address, e.g. http://192.168.1.20:26910/", MaxLength = 500, Text = editing?.Url };
            var save = new Button { Content = editing != null ? "Save" : "Add", Background = Accent, Foreground = Brushes.White, IsEnabled = editing != null || list.Count < AdminPages.MaxPages };
            row.Children.Add(name);
            Grid.SetColumn(url, 2); row.Children.Add(url);
            Grid.SetColumn(save, 4); row.Children.Add(save);
            if (editing != null)
            {
                var cancel = new Button { Content = "Cancel" };
                cancel.Click += (_, __) => { _editing = -1; _formError = null; Navigate("myservers"); };
                Grid.SetColumn(cancel, 6); row.Children.Add(cancel);
            }
            box.Children.Add(row);
            var err = new TextBlock { Text = _formError, Foreground = Warn, TextWrapping = TextWrapping.Wrap, IsVisible = _formError != null };
            box.Children.Add(err);
            void Submit()
            {
                var clean = AdminPages.Clean(url.Text, out var why);
                if (clean == null) { err.Text = why; err.IsVisible = true; return; }
                var entry = new AdminPage { Name = AdminPages.CleanName(name.Text, clean), Url = clean };
                if (editing != null) list[_editing] = entry; else list.Add(entry);
                _editing = -1; _formError = null;
                SaveAdminList();
                Navigate("myservers");
            }
            save.Click += (_, __) => Submit();
            url.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) Submit(); };
            if (list.Count >= AdminPages.MaxPages && editing == null) box.Children.Add(new TextBlock { Text = $"At most {AdminPages.MaxPages} admin pages.", Foreground = Muted });
            var card = Card(box);
            if (editing != null) Dispatcher.UIThread.Post(() => { card.BringIntoView(); url.Focus(); }, DispatcherPriority.Loaded);
            return card;
        }

        private async Task LoadOwnServers()
        {
            _ownLoading = true;
            _ownLoadedAt = DateTime.UtcNow;   // asked now, whatever the answer: no new try within a minute
            var token = _token;
            try
            {
                var list = await AccountClient.ServersAsync(_tokenSite, token);
                if (_token != token) return;
                _ownServers = list; _ownError = null;
                if (_view == "myservers") Navigate("myservers");
                _ = SuggestAdminPages(list);
            }
            catch (AccountClient.SignedOutException)
            {
                if (_token != token) return;
                LauncherLog.Write("account: the site says this launcher is signed out");
                _token = null; _account = null; AccountStore.Clear();
                ShowAccount();
                SetStatus("You were signed out. Press Sign in to sign in again.");
                if (_view == "myservers") Navigate("home");
            }
            catch (Exception e)
            {
                LauncherLog.Write("my servers: could not load (" + e.GetType().Name + ")");
                _ownError = "Your servers could not be loaded: the Day8 site did not answer. Your admin pages below still work.";
                if (_view == "myservers") Navigate("myservers");
            }
            finally { _ownLoading = false; }
        }

        /// <summary>An own server online whose admin page answers on its default port gets that address suggested.</summary>
        private async Task SuggestAdminPages(List<OwnServer> list)
        {
            var changed = false;
            foreach (var s in list.Where(x => x.Online && x.Id != null))
            {
                var url = AdminPages.DefaultFor(s);
                if (url == null || _suggested.ContainsKey(s.Id)) continue;
                if (await AdminPages.AnswersAsync(url)) { _suggested[s.Id] = url; changed = true; }
                if (_view != "myservers") return;
            }
            if (changed && _view == "myservers") Navigate("myservers");
        }

        /// <summary>The dots: each admin page is asked whether it answers, only while this tab is open (every 30 seconds).</summary>
        private void StartProbes()
        {
            if (_probeLoop != null) return;
            var mine = new CancellationTokenSource();
            _probeLoop = mine;
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!mine.IsCancellationRequested)
                    {
                        var urls = await Dispatcher.UIThread.InvokeAsync(() => _view == "myservers" && SignedIn ? AdminList().Select(p => p.Url).ToList() : null);
                        if (urls == null) break;
                        var results = await Task.WhenAll(urls.Select(async u => (u, ok: await AdminPages.AnswersAsync(u, mine.Token))));
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            var changed = false;
                            foreach (var (u, ok) in results) { if (!_answers.TryGetValue(u, out var was) || was != ok) { _answers[u] = ok; changed = true; } }
                            // rebuild only when nothing is being typed in the form
                            if (changed && _view == "myservers" && _editing < 0 && !(FocusManager?.GetFocusedElement() is TextBox)) Navigate("myservers");
                        });
                        await Task.Delay(TimeSpan.FromSeconds(30), mine.Token);
                    }
                }
                catch (OperationCanceledException) { }
                finally { await Dispatcher.UIThread.InvokeAsync(() => { if (_probeLoop == mine) _probeLoop = null; }); }
            });
        }

        /// <summary>For pictures of the tab: a signed-in account with servers and admin pages, without asking the site or any page.</summary>
        public void ShowSampleMyServers()
        {
            _sample = true;
            _token = "sample"; _account = new AccountInfo { Name = "SurvivorSam", SteamId = "76561190000000021" };
            ShowAccount();
            _ownFor = _token;
            _ownServers = new List<OwnServer>
            {
                new OwnServer { Id = "a1", Label = "Main", Name = "Sam's Wasteland", Online = true, Listed = true, Ip = "203.0.113.5", Port = 26900, Players = 6, MaxPlayers = 16, Day8Version = "0.7.253" },
                new OwnServer { Id = "b2", Label = "Test box", Name = "Sam's test world", Online = false, LastSeen = DateTime.UtcNow.AddDays(-2), Day8Version = "0.7.250" },
            };
            _suggested["a1"] = "http://203.0.113.5:26910/";
            _adminPages = new List<AdminPage>
            {
                new AdminPage { Name = "Home server", Url = "http://192.168.1.20:26910/" },
                new AdminPage { Name = "Rented server", Url = "https://panel.example.org/" },
                new AdminPage { Name = "Friend's server", Url = "http://198.51.100.20:26910/" },
            };
            _adminPagesFor = _account.SteamId;
            _answers["http://192.168.1.20:26910/"] = true; _answers["https://panel.example.org/"] = true; _answers["http://198.51.100.20:26910/"] = false;
            Navigate("myservers");
        }
    }
}
