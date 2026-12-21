using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Day8.Launcher.App
{
    public sealed partial class MainWindow
    {
        /// <summary>
        /// The server's password, before anything is downloaded or started: a saved one the server still accepts, else asked
        /// for (again after a wrong one). Null: the player stopped. A server that cannot check passwords here (an older
        /// Day8Core, or one not reachable) takes what the player typed; the game checks it when it connects.
        /// </summary>
        private async Task<string> JoinPassword(Day8Server server)
        {
            var key = server.Id ?? server.Address;
            string problem = null;
            if (key != null && _settings.Passwords.TryGetValue(key, out var saved) && !string.IsNullOrEmpty(saved))
            {
                SetStatus("Checking the saved password…", busyIndicator: true);
                var (r, detail) = await ServerPassword.CheckAsync(server.ContentUrl, saved);
                LauncherLog.Write($"password for {server.Name}: the saved one: {r} ({detail})");
                if (r == ServerPassword.Result.Right || r == ServerPassword.Result.Unknown) return saved;
                if (r == ServerPassword.Result.Wrong)
                {
                    _settings.Passwords.Remove(key);
                    try { _settings.Save(); } catch { }
                    problem = "The saved password is not right any more: the server's owner may have changed it.";
                }
                else problem = "Too many tries: wait a minute, then try again.";
            }
            while (true)
            {
                var (pw, remember) = await AskPasswordOnce(server, problem);
                if (pw == null) return null;
                SetStatus("Checking the password…", busyIndicator: true);
                var (r, detail) = await ServerPassword.CheckAsync(server.ContentUrl, pw);
                LauncherLog.Write($"password for {server.Name}: {r} ({detail})");
                if (r == ServerPassword.Result.Right || r == ServerPassword.Result.Unknown)
                {
                    if (key != null)
                    {
                        if (remember) _settings.Passwords[key] = pw; else _settings.Passwords.Remove(key);
                        try { _settings.Save(); } catch { }
                    }
                    return pw;
                }
                problem = r == ServerPassword.Result.Wrong
                    ? "That password is not right. Type it again, or ask the server's owner."
                    : "Too many tries: wait a minute, then try again.";
            }
        }

        /// <summary>One password question over the window. password null: the player pressed Cancel (or Escape).</summary>
        private Task<(string password, bool remember)> AskPasswordOnce(Day8Server server, string problem)
        {
            var tcs = new TaskCompletionSource<(string, bool)>();
            var box = new TextBox { PasswordChar = '•', Watermark = "Password", Width = 380, MaxLength = 64, HorizontalAlignment = HorizontalAlignment.Left };
            var remember = new CheckBox { Content = "Remember it on this PC", IsChecked = true, Foreground = Fg };
            var body = new StackPanel { Spacing = 10 };
            body.Children.Add(new TextBlock { Text = "This server has a password", FontSize = 22, FontWeight = FontWeight.Bold, FontFamily = Heading, Foreground = Fg });
            body.Children.Add(new TextBlock
            {
                Text = $"Type the password the owner of {server.Name} gave you. The launcher checks it with the server before anything is downloaded or started.",
                Foreground = Muted, TextWrapping = TextWrapping.Wrap,
            });
            if (problem != null) body.Children.Add(new TextBlock { Text = problem, Foreground = Warn, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(box);
            body.Children.Add(remember);
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && !string.IsNullOrEmpty(box.Text)) { _errorLayer.IsVisible = false; tcs.TrySetResult((box.Text, remember.IsChecked == true)); }
                else if (e.Key == Key.Escape) { _errorLayer.IsVisible = false; tcs.TrySetResult((null, false)); }
            };
            ShowDialog(body, Accent,
                ("Cancel", false, () => tcs.TrySetResult((null, false))),
                ("Join", true, () => tcs.TrySetResult((box.Text ?? "", remember.IsChecked == true))));
            Dispatcher.UIThread.Post(() => box.Focus(), DispatcherPriority.Background);
            return tcs.Task;
        }
    }
}
