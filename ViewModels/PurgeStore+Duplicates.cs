using CommunityToolkit.Mvvm.ComponentModel;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    [ObservableProperty] public partial DuplicateCheckStatus DuplicateStatus { get; set; }
    [ObservableProperty] public partial bool LargeCleanConfirming { get; set; }

    private readonly object _duplicateGate = new();
    private long _largeFilesVersion;
    private long _duplicateRunId;
    private CancellationTokenSource? _duplicateCts;
    private Task? _duplicateTask;
    private Thread? _duplicateThread;
    private int _duplicateCheckSuspended;
    private int _startingDuplicateCheck;
    private int _exitRequested;
    private TaskCompletionSource<bool> _scanBatchIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);
#if PURGE_UX_TEST
    internal Func<CancellationToken, Task>? TestDuplicateCheckGate { get; set; }
    internal Action? TestBeforeDuplicateThreadStart { get; set; }
    internal bool TestHasExitingDuplicateTask
    {
        get { lock (_duplicateGate) return _duplicateTask is not null; }
    }
#endif

    public bool IsDuplicateCheckRunning => DuplicateStatus == DuplicateCheckStatus.Running;
    public bool IsDuplicateCheckBusy
    {
        get
        {
            lock (_duplicateGate)
                return DuplicateStatus == DuplicateCheckStatus.Running || _duplicateTask is not null || _duplicateThread is not null;
        }
    }
    public bool HasDuplicateResult => DuplicateStatus is DuplicateCheckStatus.CompletedWithDuplicates
        or DuplicateCheckStatus.CompletedNoDuplicates;

    public bool CanStartDuplicateCheck => !IsCleaning && ActiveClean is null && HasActiveDrives
        && HasValidScanContext && Volatile.Read(ref _homeCleanRequest) == 0
        && Volatile.Read(ref _duplicateCheckSuspended) == 0
        && !IsWriteOperationActive && Volatile.Read(ref _exitRequested) == 0
        && !LargeCleanConfirming
        && LargePhase == ScanPhase.Done && CanViewCleanCategory(CleanCategory.LargeFiles)
        && DuplicateStatus != DuplicateCheckStatus.Running;

    private sealed class DuplicateSuspension : IDisposable
    {
        private readonly PurgeStore _store;
        private int _disposed;

        public DuplicateSuspension(PurgeStore store)
        {
            _store = store;
            Interlocked.Increment(ref _store._duplicateCheckSuspended);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0
                && Interlocked.Decrement(ref _store._duplicateCheckSuspended) == 0)
                _store.OnPropertyChanged(nameof(CanStartDuplicateCheck));
        }
    }

    internal IDisposable SuspendDuplicateCheck() => new DuplicateSuspension(this);

    public Task StartDuplicateCheckAsync()
    {
        // Snapshotting and clearing markers can synchronously notify UI listeners.
        // Claim the entrance before those callbacks can start a second check.
        if (Interlocked.CompareExchange(ref _startingDuplicateCheck, 1, 0) != 0)
            return Task.CompletedTask;
        try { return StartDuplicateCheckCoreAsync(); }
        finally { Volatile.Write(ref _startingDuplicateCheck, 0); }
    }

    private async Task StartDuplicateCheckCoreAsync()
    {
        if (!CanStartDuplicateCheck) return;
        var context = _scopeSession.Current;
        var modeRevision = ModeRevision;
        var largeFilesVersion = _largeFilesVersion;
        var snapshot = LargeFileItems
            .Select(item => new DuplicateCheckFile(item.FullPath, item.Bytes, item.LastModified, item.Category))
            .ToArray();
        ClearDuplicateMarkers(LargeFileItems);
        ApplyLargeFilter();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(context.Token);
        CancellationTokenSource? previousCts;
        Task? previousTask;
        long runId;
        lock (_duplicateGate)
        {
            runId = ++_duplicateRunId;
            previousCts = _duplicateCts;
            previousTask = _duplicateTask;
            _duplicateScopeKeys = GetScopeVolumes(context).Select(volume => volume.Key).ToArray();
            _duplicateVolumeKeys = VolumeIoGate.Shared.ResolveMany(snapshot.Select(file => file.Path))
                .Select(volume => volume.Key).ToArray();
            _duplicateCts = cts;
        }
        DuplicateStatus = DuplicateCheckStatus.Running;
        try { previousCts?.Cancel(); } catch (ObjectDisposedException) { }
        if (previousTask is not null)
        {
            try { await previousTask; } catch { }
        }
        var exit = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool aborted;
        bool currentRun;
        lock (_duplicateGate)
        {
            aborted = runId != _duplicateRunId || cts.IsCancellationRequested || !_scopeSession.IsCurrent(context)
                || Volatile.Read(ref _exitRequested) != 0;
            currentRun = runId == _duplicateRunId;
            if (aborted)
            {
                if (ReferenceEquals(_duplicateCts, cts)) _duplicateCts = null;
            }
            else
            {
                _duplicateTask = exit.Task;
            }
        }
        if (aborted)
        {
            cts.Dispose();
            if (currentRun)
            {
                if (!_scopeSession.IsCurrent(context))
                {
                    ClearDuplicateMarkers(LargeFileItems);
                    ApplyLargeFilter();
                    DuplicateStatus = DuplicateCheckStatus.NotChecked;
                }
                else
                {
                    DuplicateStatus = DuplicateCheckStatus.Cancelled;
                }
            }
            return;
        }
        var waitForIdle = WaitForScanBatchIdleAsync(cts.Token);
        _ = RunDuplicateCheckAsync(runId, context, modeRevision, largeFilesVersion, snapshot, cts, waitForIdle, exit);
        await exit.Task;
    }

    public void CancelDuplicateCheck()
    {
        if (DuplicateStatus != DuplicateCheckStatus.Running) return;
        CancellationTokenSource? cts;
        lock (_duplicateGate)
        {
            _duplicateRunId++;
            cts = _duplicateCts;
            _duplicateCts = null;
        }
        DuplicateStatus = DuplicateCheckStatus.Cancelled;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task RunDuplicateCheckAsync(long runId, ScanContext context, long modeRevision,
        long largeFilesVersion, DuplicateCheckFile[] snapshot, CancellationTokenSource cts, Task waitForIdle,
        TaskCompletionSource<bool> exit)
    {
        var token = cts.Token;
        Thread? thread = null;
        try
        {
            var completion = new TaskCompletionSource<IReadOnlyList<DuplicateGroup>>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool start;
            lock (_operationGate)
            {
                lock (_duplicateGate)
                {
                    start = runId == _duplicateRunId
                        && !token.IsCancellationRequested
                        && Volatile.Read(ref _exitRequested) == 0
                        && !_writeOperationActive
                        && Volatile.Read(ref _duplicateCheckSuspended) == 0;
                    if (start)
                    {
                        thread = new Thread(() =>
                        {
                            try
                            {
                                waitForIdle.GetAwaiter().GetResult();
                                token.ThrowIfCancellationRequested();
#if PURGE_UX_TEST
                                if (TestDuplicateCheckGate is { } gate) gate(token).GetAwaiter().GetResult();
#endif
                                token.ThrowIfCancellationRequested();
                                var groups = DuplicateCheck.FindDuplicates(snapshot, token);
                                token.ThrowIfCancellationRequested();
                                completion.TrySetResult(groups);
                            }
                            catch (OperationCanceledException ex) { completion.TrySetCanceled(ex.CancellationToken); }
                            catch (Exception ex) { completion.TrySetException(ex); }
                        })
                        {
                            IsBackground = true,
                            Priority = ThreadPriority.BelowNormal,
                            Name = "Purge duplicate check",
                        };
#if PURGE_UX_TEST
                        TestBeforeDuplicateThreadStart?.Invoke();
#endif
                        thread.Start();
                        _duplicateThread = thread;
                    }
                }
            }
            if (!start) completion.TrySetCanceled(token);
            try
            {
                var groups = await completion.Task;
                await OnUiAsync(() =>
                {
                    if (runId != _duplicateRunId) return false;
                    if (!ReferenceEquals(context, _scopeSession.Current) || !_scopeSession.IsCurrent(context)) return false;
                    if (ModeRevision != modeRevision) return false;
                    if (_largeFilesVersion != largeFilesVersion) return false;
                    if (token.IsCancellationRequested) return false;
                    // Another drive may have acquired its first row while hashing.
                    // Let the reader finish, but never publish a partial scope as complete.
                    if (LargeFileItems.Count != snapshot.Length ||
                        !LargeFileItems.Select(item => item.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase)
                            .SetEquals(snapshot.Select(file => file.Path)))
                    {
                        DuplicateStatus = DuplicateCheckStatus.NotChecked;
                        return false;
                    }
                    ApplyDuplicateGroups(groups);
                    DuplicateStatus = groups.Count > 0
                        ? DuplicateCheckStatus.CompletedWithDuplicates
                        : DuplicateCheckStatus.CompletedNoDuplicates;
                    return true;
                });
            }
            catch (OperationCanceledException)
            {
                await OnUiAsync(() =>
                {
                    if (runId == _duplicateRunId) DuplicateStatus = DuplicateCheckStatus.Cancelled;
                    return true;
                });
            }
            catch (Exception ex)
            {
                App.LogCrash("Duplicate check", ex);
                await OnUiAsync(() =>
                {
                    if (runId == _duplicateRunId) DuplicateStatus = DuplicateCheckStatus.Failed;
                    return true;
                });
            }
        }
        catch (Exception ex)
        {
            // Thread creation or start failed: surface Failed and release the
            // task references in finally so the UI can never stick on Running.
            App.LogCrash("Duplicate check", ex);
            try
            {
                await OnUiAsync(() =>
                {
                    if (runId == _duplicateRunId) DuplicateStatus = DuplicateCheckStatus.Failed;
                    return true;
                });
            }
            catch (Exception) { }
        }
        finally
        {
            if (thread is not null && thread.IsAlive)
            {
                try { thread.Join(); } catch (ThreadStateException) { }
            }
            lock (_duplicateGate)
            {
                if (ReferenceEquals(_duplicateThread, thread)) _duplicateThread = null;
                if (ReferenceEquals(_duplicateCts, cts)) _duplicateCts = null;
                exit.TrySetResult(true);
                if (ReferenceEquals(_duplicateTask, exit.Task)) _duplicateTask = null;
            }
            cts.Dispose();
        }
    }

    private void ApplyDuplicateGroups(IReadOnlyList<DuplicateGroup> groups)
    {
        var byPath = new Dictionary<string, (string GroupId, bool IsKeeper, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            foreach (var path in group.Paths)
            {
                byPath[path] = (group.GroupId,
                    string.Equals(path, group.KeeperPath, StringComparison.OrdinalIgnoreCase),
                    group.Paths.Count);
            }
        }
        foreach (var item in LargeFileItems)
        {
            if (byPath.TryGetValue(item.FullPath, out var info))
            {
                item.DuplicateGroupId = info.GroupId;
                item.IsDuplicateKeeper = info.IsKeeper;
                item.DuplicateGroupCount = info.Count;
            }
            else
            {
                item.DuplicateGroupId = null;
                item.IsDuplicateKeeper = false;
                item.DuplicateGroupCount = 0;
            }
        }
        ApplyLargeFilter();
    }

    private static void ClearDuplicateMarkers(IEnumerable<LargeFileItem> items)
    {
        foreach (var item in items)
        {
            item.DuplicateGroupId = null;
            item.IsDuplicateKeeper = false;
            item.DuplicateGroupCount = 0;
        }
    }

    private void InvalidateDuplicateCheck(bool clearMarkers)
    {
        CancellationTokenSource? cts;
        lock (_duplicateGate)
        {
            _duplicateRunId++;
            cts = _duplicateCts;
            _duplicateCts = null;
        }
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        if (DuplicateStatus != DuplicateCheckStatus.NotChecked)
            DuplicateStatus = DuplicateCheckStatus.NotChecked;
        if (clearMarkers)
        {
            ClearDuplicateMarkers(LargeFileItems);
            ApplyLargeFilter();
        }
    }

    private bool HasExitingDuplicateCheck
    {
        get { lock (_duplicateGate) return _duplicateTask is not null; }
    }

    internal async Task CancelAndWaitDuplicateCheckAsync()
    {
        while (true)
        {
            Task? task;
            CancellationTokenSource? cts = null;
            bool active;
            lock (_duplicateGate)
            {
                active = DuplicateStatus == DuplicateCheckStatus.Running || _duplicateTask is not null;
                if (active)
                {
                    _duplicateRunId++;
                    cts = _duplicateCts;
                    _duplicateCts = null;
                }
                task = _duplicateTask;
            }
            if (active)
            {
                try { cts?.Cancel(); } catch (ObjectDisposedException) { }
                if (DuplicateStatus != DuplicateCheckStatus.NotChecked)
                    DuplicateStatus = DuplicateCheckStatus.NotChecked;
                ClearDuplicateMarkers(LargeFileItems);
                ApplyLargeFilter();
            }
            if (task is null) return;
            try { await task; } catch { }
        }
    }

    internal Task BeginExitShutdownAsync()
    {
        Interlocked.Exchange(ref _exitRequested, 1);
        VolumeIoGate.Shared.BeginShutdown();
        return CancelBackgroundWorkAndWaitAsync();
    }

    internal async Task CancelBackgroundWorkAndWaitAsync()
    {
        CancelActiveScanBatch();
        InvalidateDuplicateCheck(clearMarkers: false);
        await DrainSafePreparationsAsync().ConfigureAwait(false);
        await WaitForDuplicateThreadExitAsync().ConfigureAwait(false);
        await VolumeIoGate.Shared.DrainAsync().ConfigureAwait(false);
    }

    private async Task WaitForDuplicateThreadExitAsync()
    {
        Thread? thread;
        Task? task;
        lock (_duplicateGate)
        {
            thread = _duplicateThread;
            task = _duplicateTask;
        }
        if (thread is not null && thread.IsAlive)
        {
            await Task.Run(() =>
            {
                try { thread.Join(); } catch (ThreadStateException) { }
            }).ConfigureAwait(false);
            lock (_duplicateGate)
            {
                if (ReferenceEquals(_duplicateThread, thread)) _duplicateThread = null;
            }
        }
        if (task is not null)
            try { await task.ConfigureAwait(false); } catch { }
    }

    private string[] _duplicateVolumeKeys = [];
    private string[] _duplicateScopeKeys = [];

    private bool DuplicateOverlaps(IEnumerable<string> keys, bool includeCompleted = false)
    {
        lock (_duplicateGate)
        {
            bool completed = includeCompleted && HasDuplicateResult;
            if (!completed && !IsDuplicateCheckBusy) return false;
            var relevant = completed ? _duplicateScopeKeys : _duplicateVolumeKeys;
            return relevant.Length == 0 || !keys.Any()
                || keys.Intersect(relevant, StringComparer.OrdinalIgnoreCase).Any();
        }
    }

    internal bool BeginCancelDuplicateCheckForWrite()
    {
        CancellationTokenSource? cts = null;
        bool active;
        lock (_duplicateGate)
        {
            active = DuplicateStatus == DuplicateCheckStatus.Running;
            if (active)
            {
                _duplicateRunId++;
                cts = _duplicateCts;
                _duplicateCts = null;
            }
        }
        if (!active) return false;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        if (DuplicateStatus != DuplicateCheckStatus.NotChecked)
            DuplicateStatus = DuplicateCheckStatus.NotChecked;
        ClearDuplicateMarkers(LargeFileItems);
        ApplyLargeFilter();
        return true;
    }

#if PURGE_UX_TEST
    internal void TestResetExitRequest() => Volatile.Write(ref _exitRequested, 0);
#endif

    private bool _publishingUnrelatedLargeVolume;

    private void PublishLargeVolumeChange(string key, Action publish) =>
        PublishLargeVolumeChange([key], publish);

    private void PublishLargeVolumeChange(IEnumerable<string> keys, Action publish)
    {
        // A rebuild clears and re-adds even unchanged rows from other drives.
        // Only advance the active duplicate snapshot for its own source drives.
        var previous = _publishingUnrelatedLargeVolume;
        _publishingUnrelatedLargeVolume = IsDuplicateCheckBusy && !DuplicateOverlaps(keys);
        try { publish(); }
        finally { _publishingUnrelatedLargeVolume = previous; }
    }

    private void OnLargeFilesCollectionChanged()
    {
        if (_publishingUnrelatedLargeVolume) return;
        _largeFilesVersion++;
        if (DuplicateStatus == DuplicateCheckStatus.Running)
            InvalidateDuplicateCheck(clearMarkers: false);
    }

    private async Task WaitForScanBatchIdleAsync(CancellationToken token)
    {
        while (true)
        {
            var signal = _scanBatchIdle;
            if (!IsScanning) return;
            await signal.Task.WaitAsync(token).ConfigureAwait(false);
        }
    }
}
