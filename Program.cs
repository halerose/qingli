using System.Runtime.CompilerServices;
using PurgeWin.Services;

namespace PurgeWin;

internal static class Program
{
    internal static StartupRecovery? Recovery { get; private set; }
    internal static bool SafeMode { get; private set; }
    internal static bool StartupStable { get; set; }

    [STAThread]
    private static void Main(string[] args)
    {
        SafeMode = args.Any(a => a.Equals("--safe-mode", StringComparison.OrdinalIgnoreCase));
        var action = StartupRecovery.ParseArguments(args);
        // Reopening an already running instance is not a failed startup.
        bool alreadyRunning = false;
        if (action != StartupAction.Bypass)
        {
            try
            {
                if (Mutex.TryOpenExisting(@"Local\PurgeWin_SingleInstance_Mutex", out var mutex))
                { alreadyRunning = true; mutex.Dispose(); }
            }
            catch { }
        }
        if (action == StartupAction.Recover && alreadyRunning)
        {
            NativeRecovery.ShowAlreadyRunning();
            return;
        }
        if (!alreadyRunning && action != StartupAction.Bypass)
        {
            Recovery = new StartupRecovery(StartupRecovery.DefaultDataFolder);
            if (Recovery.Begin(args, DateTimeOffset.UtcNow) == StartupAction.Recover)
            {
                NativeRecovery.Show(Recovery);
                return;
            }
        }

        StartWinUi();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StartWinUi()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Microsoft.UI.Xaml.Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()));
            new App();
        });
    }
}
