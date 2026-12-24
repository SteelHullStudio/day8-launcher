using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Day8.Launcher.App
{
    /// <summary>
    /// The Resources tab: the site's public list of resources, for everybody. Buttons open the normal browser; the launcher
    /// downloads nothing here. Loaded only when the tab is opened, never blocking the window; without a connection the last list.
    /// </summary>
    public partial class MainWindow
    {
        private string _resQ = "", _resCat = "", _resSort = "";
        private DirectoryPage _resLast;
        private readonly List<DirectoryEntry> _resItems = new List<DirectoryEntry>();
        private bool _resKept, _resLoading, _resFailed;
        private DateTime _resLoadedAt;
        private CancellationTokenSource _resCancel;

        public void ShowResources() => Navigate("resources");

        private Control BuildResources()
        {
            // load when the tab is opened (again after the site's five minutes)
            if (!_resLoading && (_resLast == null || DateTime.UtcNow - _resLoadedAt > TimeSpan.FromMinutes(5))) LoadResources(1);

            var page = new StackPanel { Spacing = 12, Margin = new Thickness(20, 16, 20, 20) };
            page.Children.Add(new TextBlock { Text = "Resources", FontSize = 26, FontWeight = FontWeight.Bold, FontFamily = Heading, Foreground = Fg });
            page.Children.Add(new TextBlock { Text = "What members share on the Day8 site. The buttons open your browser: the launcher downloads nothing here.", Foreground = Muted, TextWrapping = TextWrapping.Wrap });

            var search = new TextBox { Text = _resQ, Width = 280, Watermark = "Search", MaxLength = 80 };
            search.TextChanged += (_, __) =>
            {
                var t = search.Text ?? "";
                if (t == _resQ) return;
                _resQ = t;
                var mine = new CancellationTokenSource();
                Interlocked.Exchange(ref _resCancel, mine)?.Cancel();
                Task.Delay(450, mine.Token).ContinueWith(x => { if (!x.IsCanceled) Dispatcher.UIThread.Post(() => LoadResources(1)); });
            };
            ComboBox Pick(List<KeyValuePair<string, string>> items, string all, string now, Action<string> set)
            {
                var box = new ComboBox { MinWidth = 180 };
                var keys = new List<string>();
                if (all != null) { box.Items.Add(all); keys.Add(""); }
                foreach (var kv in items) { box.Items.Add(kv.Value); keys.Add(kv.Key); }
                box.SelectedIndex = Math.Max(0, keys.IndexOf(now ?? ""));
                box.SelectionChanged += (_, __) => { if (box.SelectedIndex >= 0 && keys[box.SelectedIndex] != now) { set(keys[box.SelectedIndex]); LoadResources(1); } };
                return box;
            }
            var cats = _resLast?.Categories ?? new List<KeyValuePair<string, string>>();
            var sorts = _resLast?.Sorts ?? new List<KeyValuePair<string, string>>();
            var filters = new WrapPanel { Orientation = Orientation.Horizontal };
            filters.Children.Add(new StackPanel { Margin = new Thickness(0, 0, 10, 0), Children = { search } });
            filters.Children.Add(new StackPanel { Margin = new Thickness(0, 0, 10, 0), Children = { Pick(cats, "All categories", _resCat, v => _resCat = v) } });
            if (sorts.Count > 0) filters.Children.Add(Pick(sorts, null, string.IsNullOrEmpty(_resSort) ? sorts[0].Key : _resSort, v => _resSort = v));
            page.Children.Add(filters);

            string state = _resLoading && _resItems.Count == 0 ? "Loading the list…"
                : _resFailed && _resLast == null ? "The list cannot be reached now; try again later."
                : _resKept ? $"No connection: this is the list of {_resLast.Generated.ToLocalTime():d MMM yyyy HH:mm}."
                : _resLast != null && _resItems.Count == 0 ? "Nothing found." : null;
            if (_resLast != null && !_resKept && _resItems.Count > 0) state = $"{_resLast.Total} resources";
            if (state != null) page.Children.Add(new TextBlock { Text = state, Foreground = _resKept || _resFailed ? Warn : Muted, FontSize = 12 });

            var cards = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var e in _resItems) cards.Children.Add(ResourceCard(e));
            page.Children.Add(cards);
            if (_resLast != null && !_resKept && _resLast.Page < _resLast.Pages)
            {
                var more = new Button { Content = _resLoading ? "Loading…" : "More", IsEnabled = !_resLoading, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(24, 8) };
                more.Click += (_, __) => LoadResources(_resLast.Page + 1);
                page.Children.Add(more);
            }
            return new ScrollViewer { Content = page, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        }

        private async void LoadResources(int pageNo)
        {
            _resLoading = true;
            if (pageNo == 1) _resItems.Clear();
            if (_view == "resources") Navigate("resources");
            var (q, cat, sort) = (_resQ, _resCat, _resSort);
            try
            {
                var (p, kept) = await ResourceDirectory.LoadAsync(ResourceDirectory.UrlFor(_settings.MasterUrl), q, cat, sort, pageNo);
                if ((q, cat, sort) != (_resQ, _resCat, _resSort)) return; // the filters changed meanwhile: a newer load follows
                _resFailed = p == null; _resKept = kept;
                if (p != null)
                {
                    if (pageNo == 1 || kept) _resItems.Clear();
                    _resItems.AddRange(p.Items.Where(x => !_resItems.Any(y => y.Id == x.Id && x.Id != 0)));
                    _resLast = p; _resLoadedAt = DateTime.UtcNow;
                }
            }
            catch (Exception e) { LauncherLog.Write("resources tab: " + e.Message); _resFailed = true; }
            finally
            {
                _resLoading = false;
                if (_view == "resources") Navigate("resources");
            }
        }

        private Control ResourceCard(DirectoryEntry e)
        {
            const double w = 300;
            var body = new StackPanel { Spacing = 4, Width = w };
            Control picture = e.Thumbnail != null
                ? RemoteImage(e.Thumbnail, w, 150, Stretch.UniformToFill)
                : new Border { Width = w, Height = 150, Background = Brush.Parse("#0d0a08"), Child = new TextBlock { Text = e.Title.Substring(0, 1).ToUpperInvariant(), FontSize = 44, FontFamily = Heading, Foreground = Line, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            body.Children.Add(new Border { Child = picture, CornerRadius = new CornerRadius(2), ClipToBounds = true, Margin = new Thickness(0, 0, 0, 4) });
            body.Children.Add(new TextBlock { Text = e.Title, FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = Fg, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
            var meta = string.Join("  ·  ", new[] { e.Author != null ? "by " + e.Author : null, e.Version != null ? "v" + e.Version : null, e.CategoryName }.Where(x => x != null));
            if (meta.Length > 0) body.Children.Add(new TextBlock { Text = meta, Foreground = Muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
            if (e.Rating is double r && e.Ratings > 0)
                body.Children.Add(new TextBlock { Text = $"{new string('★', (int)Math.Round(r))}{new string('☆', 5 - (int)Math.Round(r))}  {r.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} ({e.Ratings})", Foreground = Accent, FontSize = 12 });
            if (e.Summary != null) body.Children.Add(new TextBlock { Text = e.Summary, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, Height = 34 });
            var buttons = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            for (int i = 0; i < e.Buttons.Count; i++)
            {
                var (label, url) = e.Buttons[i];
                var nexus = i == 0 && label == "Nexus Mods";
                var b = new Button
                {
                    Content = nexus ? "Get it on Nexus Mods" : label, Margin = new Thickness(0, 0, 6, 6),
                    Padding = nexus ? new Thickness(16, 7) : new Thickness(10, 4), FontSize = nexus ? 14 : 12,
                };
                if (nexus) { b.Background = Accent; b.Foreground = Brushes.White; b.FontWeight = FontWeight.SemiBold; }
                ToolTip.SetTip(b, url);
                b.Click += (_, __) => { if (ResourceDirectory.SafeLink(url)) OpenUrl(url); };
                buttons.Children.Add(b);
            }
            body.Children.Add(buttons);
            return new Border { Child = body, Background = Panel, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(12), Margin = new Thickness(0, 0, 12, 12) };
        }
    }
}
