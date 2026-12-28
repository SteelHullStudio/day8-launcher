using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Day8.Launcher.App
{
    // Signing in with the Steel Hull Studio account, through the browser (Day8.Launcher.Core/Account.cs). Everything else in the launcher
    // works the same without an account.
    public partial class MainWindow
    {
        private readonly ContentControl _accountSlot = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        private string _token, _tokenSite;   // the site that gave it: it is only ever sent there
        private AccountInfo _account;
        private CancellationTokenSource _signInWait;

        private string Site => AccountClient.SiteBase(_settings.MasterUrl);
        private bool SignedIn => _token != null;

        /// <summary>At start-up: a token kept from last time is checked with the site in the background.</summary>
        private void StartAccount()
        {
            _token = AccountStore.Load(null, out _tokenSite);
            if (_token != null) _account = AccountStore.LoadMe();
            ShowAccount();
            if (_token != null) _ = LoadAccount();
        }

        private async Task LoadAccount()
        {
            var token = _token;
            try
            {
                var me = await AccountClient.MeAsync(_tokenSite, token);
                if (_token == token) { _account = me; AccountStore.SaveMe(me); ShowAccount(); }
            }
            catch (AccountClient.SignedOutException)
            {
                // signed out on the site, not used for 90 days, or the account is banned
                LauncherLog.Write("account: the site says this launcher is signed out");
                AccountStore.Clear();
                if (_token == token) { _token = null; _account = null; ShowAccount(); SetStatus("You were signed out." + SignInAgain); }
            }
            catch (Exception e)
            {
                // offline or the site is away: stay signed in, try again next start
                LauncherLog.Write("account: could not reach the site (" + e.GetType().Name + ")");
            }
        }

        private void ShowAccount()
        {
            Dispatcher.UIThread.VerifyAccess();
            if (_signInWait != null)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                _accountText = new TextBlock { Text = "Finish signing in in your browser…", Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                row.Children.Add(_accountText);
                var cancel = new Button { Content = "Cancel" };
                cancel.Click += (_, __) => _signInWait?.Cancel();
                row.Children.Add(cancel);
                _accountSlot.Content = row;
            }
            else if (!SignedIn && !AccountClient.SignInOffered(_settings.UpdateChannel, false))
            {
                // stable channel: no Sign in yet, the header is as it was before accounts
                _accountText = null;
                _accountSlot.Content = null;
            }
            else if (!SignedIn)
            {
                _accountText = null;
                var b = new Button { Content = "Sign in", Background = Accent, Foreground = Brushes.White, FontWeight = FontWeight.SemiBold };
                ToolTip.SetTip(b, "Sign in with your Steel Hull Studio account in your browser. Everything else works without an account.");
                b.Click += async (_, __) => await SignIn();
                _accountSlot.Content = b;
            }
            else _accountSlot.Content = AccountButton();
            _accountSlot.IsVisible = _accountSlot.Content != null;
            UpdateAccountNav();
            FitHeader();
        }

        private TextBlock _accountText;     // the name, or what it waits for

        /// <summary>The second half of "You were signed out.": only where the header has a Sign in button.</summary>
        private string SignInAgain => AccountClient.SignInOffered(_settings.UpdateChannel, false) ? " Press Sign in to sign in again." : "";

        private void FitAccount()
        {
            if (_accountText == null) return;
            _accountText.MaxWidth = _headerFit == 0 ? (_signInWait != null ? 260 : 160) : 110;
            _accountText.IsVisible = _headerFit < 2 || _signInWait != null;
        }

        private Button AccountButton()
        {
            var name = _account?.Name ?? "Signed in";
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var pic = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(2), ClipToBounds = true, Background = Accent };
            if (_account?.Picture != null) pic.Child = RemoteImage(_account.Picture, 26, 26, Stretch.UniformToFill);
            else pic.Child = new TextBlock { Text = name.Substring(0, 1).ToUpperInvariant(), Foreground = Brushes.White, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(pic);
            _accountText = new TextBlock { Text = name, Foreground = Fg, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis };
            row.Children.Add(_accountText);
            ToolTip.SetTip(row, name);
            row.Children.Add(new TextBlock { Text = "▾", Foreground = Muted, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Content = row, Padding = new Thickness(6, 4, 10, 4), Background = Brushes.Transparent, BorderBrush = Line, BorderThickness = new Thickness(1) };
            var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
            var site = new MenuItem { Header = "Your account on the Day8 site" };
            site.Click += (_, __) => OpenUrl(Site + "/account/");
            var signOut = new MenuItem { Header = "Sign out" };
            signOut.Click += async (_, __) => await SignOut();
            menu.Items.Add(site); menu.Items.Add(new Separator()); menu.Items.Add(signOut);
            b.Flyout = menu;
            return b;
        }

        private async Task SignIn()
        {
            if (_signInWait != null) return;
            _signInWait = new CancellationTokenSource();
            ShowAccount();
            try
            {
                var from = Site;
                var token = await AccountClient.SignInAsync(from, OpenUrl, _signInWait.Token);
                if (token == null) { SetStatus("Not signed in. Press Sign in to try again."); return; }
                _token = token; _tokenSite = from; _account = null;
                LauncherLog.Write("account: signed in");
                SetStatus("Signed in.");
                _ = LoadAccount();
            }
            catch (Exception e)
            {
                LauncherLog.Write("account: sign-in failed (" + e.GetType().Name + ")");
                SetStatus(e is InvalidOperationException ? e.Message : "Signing in did not work: the Day8 site could not be reached. Try again later.", warn: true);
            }
            finally
            {
                _signInWait.Dispose(); _signInWait = null;
                ShowAccount();
            }
        }

        private async Task SignOut()
        {
            var token = _token;
            _token = null; _account = null;
            AccountStore.Clear();
            ShowAccount();
            if (_view == "myservers") Navigate("home");
            if (token != null) await AccountClient.SignOutAsync(_tokenSite, token);
            LauncherLog.Write("account: signed out");
            SetStatus("Signed out.");
        }

        partial void UpdateAccountNav();

        /// <summary>For pictures of the header: a signed-in account without asking the site.</summary>
        public void ShowSampleAccount(bool openMenu)
        {
            _token = "sample"; _account = new AccountInfo { Name = "SurvivorSam", SteamId = "76561190000000021" };
            ShowAccount();
            if (openMenu && _accountSlot.Content is Button b) b.Flyout?.ShowAt(b);
        }
    }
}
