using Microsoft.UI.Xaml;
using PurgeWin.Services;
using PurgeWin.Views;

namespace PurgeWin;

public partial class App : Application
{
    public static Window? CurrentWindow { get; private set; }
    private static Mutex? _instanceMutex;
    private static EventWaitHandle? _showSignal;

    public App()
    {
        var cliArgs = Environment.GetCommandLineArgs();
        bool isHeadless = cliArgs.Any(a => a.Equals("--scheduled-clean", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--uninstall-cleanup", StringComparison.OrdinalIgnoreCase));
        bool isTesting = cliArgs.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--screenshots", StringComparison.OrdinalIgnoreCase));

        if (!isHeadless && !isTesting)
        {
            const string mutexName = @"Local\PurgeWin_SingleInstance_Mutex";
            const string eventName = @"Local\PurgeWin_ShowInstance_Event";
            try
            {
                _instanceMutex = new Mutex(true, mutexName, out bool isFirst);
                if (!isFirst)
                {
                    try
                    {
                        if (EventWaitHandle.TryOpenExisting(eventName, out var ev))
                        {
                            ev.Set();
                            ev.Dispose();
                        }
                    }
                    catch { }
                    Environment.Exit(0);
                    return;
                }

                _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
                ThreadPool.RegisterWaitForSingleObject(_showSignal, (_, _) =>
                {
                    CurrentWindow?.DispatcherQueue?.TryEnqueue(() =>
                    {
                        if (CurrentWindow is MainWindow mw) mw.BringToFront();
                    });
                }, null, -1, false);
            }
            catch { }
        }

        UnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogCrash("AppDomain", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogCrash("TaskScheduler", e.Exception);
            e.SetObserved();
        };
        try
        {
            InitializeComponent();
        }
        catch (Exception ex)
        {
            FatalError.Exit("Application.InitializeComponent", ex);
        }
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var cliArgs = Environment.GetCommandLineArgs();
        bool headless = cliArgs.Any(a => a.Equals("--scheduled-clean", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--uninstall-cleanup", StringComparison.OrdinalIgnoreCase));
        try
        {
            if (cliArgs.Any(a => string.Equals(a, "--uninstall-cleanup", StringComparison.OrdinalIgnoreCase)))
            {
                using var crossProcess = VolumeIoGate.TryEnterHeadless(Path.Combine(AppData.Folder, "scan-cache.json"));
                if (crossProcess is null) { Environment.Exit(0); return; }
                SystemIntegration.UninstallPurge(removeAppData: false);
                Environment.Exit(0);
                return;
            }
            if (cliArgs.Any(a => string.Equals(a, "--scheduled-clean", StringComparison.OrdinalIgnoreCase)))
            {
                // RunHeadlessScheduledCleanAsync acquires the cross-process clean
                // gate and returns without writing when another clean is active.
                await SystemIntegration.RunHeadlessScheduledCleanAsync();
                Environment.Exit(0);
                return;
            }

#if !PURGE_UX_TEST
            // Do not load cached results while a scheduled writer is active.
            for (int attempt = 0; !VolumeIoGate.RegisterInteractive(); attempt++)
            {
                if (attempt >= 120) throw new IOException("Cannot establish the scan session.");
                await Task.Delay(500);
            }
#endif
            CurrentWindow = new MainWindow();
            CurrentWindow.Activate();
            if (Program.Recovery is { } recovery)
            {
                CurrentWindow.Closed += (_, _) => recovery.MarkStable();
                _ = MarkStartupStableAsync(CurrentWindow, recovery);
            }
        }
        catch (Exception ex)
        {
            FatalError.Exit("Application.OnLaunched", ex, showDialog: !headless);
        }
    }

    private static async Task MarkStartupStableAsync(Window window, StartupRecovery recovery)
    {
        await Task.Delay(TimeSpan.FromSeconds(10));
        window.DispatcherQueue.TryEnqueue(() =>
        {
            recovery.MarkStable();
            Program.StartupStable = true;
            var cache = new UpdateRollbackCache(Path.Combine(StartupRecovery.DefaultDataFolder, "Updates"));
            _ = Task.Run(() => cache.PromoteCandidate(UpdateService.CurrentVersion));
        });
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        // An unhandled XAML failure is not recoverable. Swallowing it can leave
        // the dispatcher running forever without a window.
        FatalError.Exit($"XamlUnhandled: {e.Message}", e.Exception);
    }

    public static void LogCrash(string source, Exception? ex)
    {
        try
        {
            var logFile = Path.Combine(AppData.Folder, "crash.log");
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex?.GetType().FullName}: {ex?.Message}");
            sb.AppendLine(ex?.StackTrace);
            var inner = ex?.InnerException;
            while (inner != null)
            {
                sb.AppendLine($"--- INNER: {inner.GetType().FullName}: {inner.Message}");
                sb.AppendLine(inner.StackTrace);
                inner = inner.InnerException;
            }
            sb.AppendLine();
            File.AppendAllText(logFile, sb.ToString());
        }
        catch { }
    }
}
