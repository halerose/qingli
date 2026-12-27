using CommunityToolkit.Mvvm.ComponentModel;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    [ObservableProperty] public partial DuplicateCheckStatus DuplicateStatus { get; set; }
    [ObservableProperty] public partial bool LargeCleanConfirming { get; set; }

    private long _largeFilesVersion;
    private long _duplicateRunId;
    private CancellationTokenSource? _duplicateCts;
    private Task? _duplicateTask;
    private TaskCompletionSource<bool> _scanBatchIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);
#if PURGE_UX_TEST
    internal Func<CancellationToken, Task>? TestDuplicateCheckGate { get; set; }
#endif

    public bool IsDuplicateCheckRunning => DuplicateStatus == DuplicateCheckStatus.Running;
    public bool HasDuplicateResult => DuplicateStatus is DuplicateCheckStatus.CompletedWithDuplicates
        or DuplicateCheckStatus.CompletedNoDuplicates;

    public bool CanStartDuplicateCheck => !IsCleaning && ActiveClean is null && HasActiveDrives
        && HasValidScanContext && Volatile.Read(ref _homeCleanRequest) == 0
        && !LargeCleanConfirming
        && LargePhase == ScanPhase.Done && CanViewCleanCategory(CleanCategory.LargeFiles)
        && DuplicateStatus != DuplicateCheckStatus.Running;

    public async Task StartDuplicateCheckAsync()
    {
        if (!CanStartDuplicateCheck) return;
        var context = _scopeSession.Current;
        var modeRevision = ModeRevision;
        var largeFilesVersion = _largeFilesVersion;
        var runId = ++_duplicateRunId;
        var snapshot = LargeFileItems
            .Select(item => new DuplicateCheckFile(item.FullPath, item.Bytes, item.LastModified, item.Category))
            .ToArray();
        ClearDuplicateMarkers(LargeFileItems);
        ApplyLargeFilter();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(context.Token);
        var previous = _duplicateCts;
        _duplicateCts = cts;
        DuplicateStatus = DuplicateCheckStatus.Running;
        try { previous?.Cancel(); } catch (ObjectDisposedException) { }
        var waitForIdle = WaitForScanBatchIdleAsync(cts.Token);
        var task = RunDuplicateCheckAsync(runId, context, modeRevision, largeFilesVersion, snapshot, cts, waitForIdle);
        _duplicateTask = task;
        await task;
    }

    public void CancelDuplicateCheck()
    {
        if (DuplicateStatus != DuplicateCheckStatus.Running) return;
        var cts = _duplicateCts;
        _duplicateRunId++;
        _duplicateCts = null;
        _duplicateTask = null;
        DuplicateStatus = DuplicateCheckStatus.Cancelled;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task RunDuplicateCheckAsync(long runId, ScanContext context, long modeRevision,
        long largeFilesVersion, DuplicateCheckFile[] snapshot, CancellationTokenSource cts, Task waitForIdle)
    {
        var token = cts.Token;
        var completion = new TaskCompletionSource<IReadOnlyList<DuplicateGroup>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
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
        thread.Start();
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
        finally
        {
            if (runId == _duplicateRunId)
            {
                if (ReferenceEquals(_duplicateCts, cts)) _duplicateCts = null;
                _duplicateTask = null;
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
        var cts = _duplicateCts;
        _duplicateRunId++;
        _duplicateCts = null;
        _duplicateTask = null;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        if (DuplicateStatus != DuplicateCheckStatus.NotChecked)
            DuplicateStatus = DuplicateCheckStatus.NotChecked;
        if (clearMarkers)
        {
            ClearDuplicateMarkers(LargeFileItems);
            ApplyLargeFilter();
        }
    }

    private async Task CancelAndWaitDuplicateCheckAsync()
    {
        var task = _duplicateTask;
        if (DuplicateStatus == DuplicateCheckStatus.Running || task is not null)
            InvalidateDuplicateCheck(clearMarkers: true);
        if (task is not null)
        {
            try { await task; } catch { }
        }
    }

    private void OnLargeFilesCollectionChanged()
    {
        _largeFilesVersion++;
        if (DuplicateStatus == DuplicateCheckStatus.Running)
            InvalidateDuplicateCheck(clearMarkers: false);
    }

    private void AdvanceLargeFilesVersion() => _largeFilesVersion++;

    private async Task WaitForScanBatchIdleAsync(CancellationToken token)
    {
        while (true)
        {
            var signal = _scanBatchIdle;
            if (!IsScanning) return;
            await signal.Task.WaitAsync(token);
        }
    }
}
