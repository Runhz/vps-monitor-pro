using System.Runtime.InteropServices;
using System.Windows;
using VpsMonitorPro.UI;

namespace VpsMonitorPro;

public partial class App : Application
{
    private Mutex? instance;

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr handle, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string title);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool isPreview = e.Args.Contains("--render-preview");

        DispatcherUnhandledException += (_, args) =>
        {
            Console.Error.WriteLine("[Dispatcher Exception] " + args.Exception);
            args.Handled = true;
            if (isPreview)
            {
                Shutdown(1);
                return;
            }
            if (MainWindow is MainWindow window)
            {
                try
                {
                    window.ShowToast("操作发生异常，请检查网络或重试", ClaudeTheme.IsDark ? "#E26D5E" : "#C44536");
                }
                catch
                {
                    // Ignore toast failure during early startup or shutdown
                }
            }
        };

        // Mutex for single instance (skip if rendering preview)
        if (!isPreview)
        {
            instance = new Mutex(true, "Local\\VpsMonitorProRunningInstance", out bool first);
            if (!first)
            {
                var handle = FindWindow(null, "VPS Monitor Pro");
                if (handle == IntPtr.Zero)
                    handle = FindWindow(null, "VPS 流量监控与运维终端 Pro");

                if (handle != IntPtr.Zero)
                {
                    ShowWindow(handle, 9);
                    SetForegroundWindow(handle);
                }
                Shutdown();
                return;
            }
        }

        bool? themeOverride = e.Args.Contains("--theme=day")
            ? false
            : e.Args.Contains("--theme=night")
                ? true
                : null;

        bool initialIsDark = themeOverride ?? ClaudeTheme.LoadSavedThemePreference();
        ClaudeTheme.Apply(initialIsDark, persist: !isPreview && themeOverride is null);

        var main = new MainWindow();
        MainWindow = main;

        if (isPreview)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            main.WindowStartupLocation = WindowStartupLocation.Manual;
            main.Left = -30000;
            main.Top = -30000;
            main.ShowInTaskbar = false;
            main.ShowActivated = false;
            main.Show();

            int page = 0;
            var pageArg = e.Args.FirstOrDefault(a => a.StartsWith("--page=", StringComparison.OrdinalIgnoreCase));
            if (pageArg != null && int.TryParse(pageArg[7..], out int parsedPage))
                page = Math.Clamp(parsedPage, 0, 4);

            if (themeOverride.HasValue)
                main.ApplyTheme(themeOverride.Value);

            if (e.Args.Contains("--show-activity"))
                main.ShowActivityForPreview();

            string outputPath = e.Args.FirstOrDefault(a => !a.StartsWith("--")) ?? "preview.png";
            await main.CapturePreview(outputPath, page);
            main.Close();
            Shutdown();
            return;
        }

        main.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
