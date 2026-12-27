using PurgeWin.ViewModels;

namespace PurgeWin.Services;

/// Unified application close/exit coordination shared by the main window close,
/// tray exit and update restart paths. Cancels background work and waits for
/// the duplicate-check worker thread to truly exit before the process ends.
internal static class AppExitCoordinator
{
    private static readonly object _gate = new();
    private static TaskCompletionSource<bool>? _shutdownSignal;
    private static int _exited;
#if PURGE_UX_TEST
    internal static Action? TestExitSink { get; set; }
#endif

    internal static bool IsShuttingDown
    {
        get { lock (_gate) return _shutdownSignal is not null; }
    }

    internal static Task WaitForShutdownAsync()
    {
        TaskCompletionSource<bool> signal;
        bool drive = false;
        lock (_gate)
        {
            if (_shutdownSignal is null)
            {
                _shutdownSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                drive = true;
            }
            signal = _shutdownSignal;
        }
        if (drive) _ = RunShutdownAsync(signal);
        return signal.Task;
    }

    private static async Task RunShutdownAsync(TaskCompletionSource<bool> signal)
    {
        try
        {
            await PurgeStore.Shared.BeginExitShutdownAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            App.LogCrash("Exit shutdown", ex);
        }
        finally
        {
            signal.TrySetResult(true);
        }
    }

    internal static async Task ExitAsync()
    {
        await WaitForShutdownAsync();
        if (Interlocked.Exchange(ref _exited, 1) != 0) return;
#if PURGE_UX_TEST
        if (TestExitSink is { } sink) { sink(); return; }
#endif
        Microsoft.UI.Xaml.Application.Current.Exit();
    }

    /// Called from the window Closed event: the window can be destroyed without
    /// an explicit exit request, so wait for the duplicate-check thread before
    /// letting the process end. The wait never depends on the UI thread.
    internal static void OnWindowClosed()
    {
        try
        {
            var shutdown = WaitForShutdownAsync();
            if (!shutdown.IsCompleted) shutdown.GetAwaiter().GetResult();
        }
        catch (Exception) { }
    }

#if PURGE_UX_TEST
    internal static void TestReset()
    {
        lock (_gate)
        {
            _shutdownSignal = null;
            _exited = 0;
        }
        TestExitSink = null;
        PurgeStore.Shared.TestResetExitRequest();
        VolumeIoGate.Shared.TestResetShutdown();
    }
#endif
}
