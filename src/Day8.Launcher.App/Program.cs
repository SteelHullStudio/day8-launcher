using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Day8.Launcher;

namespace Day8.Launcher.App
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (SelfUpdate.HandleHelper(args) is int helper) return helper;    // installing an update (no window)
            if (Elevation.HandleElevatedAction(args) is int code) return code;  // single action with admin rights
            LauncherLog.Start("Day8Launcher");
            AppDomain.CurrentDomain.UnhandledException += (_, e) => LauncherLog.Fatal("unhandled", e.ExceptionObject as Exception ?? new Exception("unknown error"));
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) => { LauncherLog.Write("unobserved task error: " + e.Exception); e.SetObserved(); };
            try
            {
                if (UnpackedFiles.Repair(args)) return 0;                      // a power cut emptied our libraries: a whole copy starts
                var shot = Array.IndexOf(args, "--screenshot");
                if (shot >= 0 && shot + 1 < args.Length) return Screenshot(args[shot + 1], args.Contains("--settings") ? "settings" : args.Contains("--servers") ? "servers" : args.Contains("--error") ? "error"
                    : args.Contains("--singleplayer") ? "solo" : args.Contains("--worldgen") ? "worldgen" : args.Contains("--resources") ? "resources" : args.Contains("--codemods") ? "codemods" : args.Contains("--report") ? "report" : args.Contains("--checks") ? "checks" : args.Contains("--my-servers") ? "myservers" : args.Contains("--account-menu") ? "account-menu" : args.Contains("--account") ? "account" : "home");
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
                LauncherLog.Write("closed normally");
                return 0;
            }
            catch (Exception e)
            {
                if (UnpackedFiles.RepairAfter(e, args)) return 0;
                LauncherLog.Fatal("start-up", e);
                return 1;
            }
        }

        // GPU first, then software rendering, so an old or broken graphics driver never stops the launcher.
        // A driver that crashes outright (instead of failing) is skipped with DAY8_SOFTWARE_RENDER=1.
        public static AppBuilder BuildAvaloniaApp()
        {
            var soft = Environment.GetEnvironmentVariable("DAY8_SOFTWARE_RENDER") == "1";
            return AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace()
                .With(new Win32PlatformOptions { RenderingMode = soft ? new[] { Win32RenderingMode.Software } : new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Wgl, Win32RenderingMode.Software } })
                .With(new X11PlatformOptions { RenderingMode = soft ? new[] { X11RenderingMode.Software } : new[] { X11RenderingMode.Glx, X11RenderingMode.Egl, X11RenderingMode.Software } });
        }

        /// <summary>Renders the window off-screen to a PNG (for docs and checks), without opening anything on the desktop.</summary>
        private static int Screenshot(string path, string view)
        {
            AppBuilder.Configure<App>().UseSkia().WithInterFont()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
            var w = new MainWindow();
            if (int.TryParse(Environment.GetEnvironmentVariable("DAY8_SHOT_HEIGHT"), out var tall) && tall > 0) { w.WindowState = Avalonia.Controls.WindowState.Normal; w.Height = tall; }
            if (int.TryParse(Environment.GetEnvironmentVariable("DAY8_SHOT_WIDTH"), out var wide) && wide > 0) { w.WindowState = Avalonia.Controls.WindowState.Normal; w.Width = wide; }
            w.Show();
            var until = DateTime.UtcNow.AddSeconds(12);
            while (!w.Loaded && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Task.Delay(50).Wait(); }
            if (view == "settings") w.ShowSettings();
            else if (view == "servers") w.ShowBrowser();
            else if (view == "error") { w.ShowBrowser(); w.ShowSampleError(); }
            else if (view == "solo") w.ShowSingleplayer();
            else if (view == "worldgen") w.ShowWorldGen(Environment.GetEnvironmentVariable("DAY8_SHOT_WORLDGEN"));
            else if (view == "resources") w.ShowResources();
            else if (view == "codemods") { w.ShowSingleplayer(); w.ShowSampleCodeMods(); }
            else if (view == "report") { w.ShowSingleplayer(); w.ShowSampleReport(); }
            else if (view == "checks") { w.ShowSingleplayer(); w.ShowSampleChecks(); }
            else if (view == "myservers") w.ShowSampleMyServers();
            else if (view == "account" || view == "account-menu") w.ShowSampleAccount(view == "account-menu");
            if (view == "solo" || view == "checks" || view == "worldgen" || view == "resources")
            {
                // The page's conflict check runs in the background: give it a few seconds to show its result.
                var settle = DateTime.UtcNow.AddSeconds(int.TryParse(Environment.GetEnvironmentVariable("DAY8_SHOT_SETTLE"), out var sec) && sec > 0 ? sec : 6);
                while (DateTime.UtcNow < settle) { Dispatcher.UIThread.RunJobs(); Task.Delay(50).Wait(); }
            }
            for (int i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
            var frame = w.CaptureRenderedFrame();
            frame?.Save(path);
            Console.WriteLine(frame != null ? $"saved {path}" : "no frame");
            return frame != null ? 0 : 1;
        }
    }

    public sealed class App : Application
    {
        public override void Initialize()
        {
            var theme = new Avalonia.Themes.Fluent.FluentTheme();
            theme.Palettes[Avalonia.Styling.ThemeVariant.Dark] = new Avalonia.Themes.Fluent.ColorPaletteResources
            {
                Accent = Avalonia.Media.Color.Parse("#e3561a"),
                RegionColor = Avalonia.Media.Color.Parse("#130f0c"),
            };
            Styles.Add(theme);
            RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        }

        public override void OnFrameworkInitializationCompleted()
        {
            // The update window first; it opens the main window once the launcher is up to date.
            if (ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d)
                d.MainWindow = new UpdateWindow(d.Args);
            base.OnFrameworkInitializationCompleted();
        }
    }
}
