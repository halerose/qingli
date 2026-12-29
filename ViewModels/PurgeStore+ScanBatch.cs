using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    private readonly record struct SlotKey(string VolumeKey, CleanCategory Category);

    private sealed class SlotKeyComparer : IEqualityComparer<SlotKey>
    {
        public static SlotKeyComparer Instance { get; } = new();
        public bool Equals(SlotKey x, SlotKey y) => x.Category == y.Category
            && string.Equals(x.VolumeKey, y.VolumeKey, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode(SlotKey obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.VolumeKey ?? ""), obj.Category);
    }

    private sealed class ScanSlotRun
    {
        public ScanSlotRun(ScanBatch batch, ScopeVolume? volume, CleanCategory category, ScanContext context,
            IReadOnlyList<ScanVersionStamp> stamps, CancellationTokenSource cancellation, bool saveScanCache, bool scopeWide)
        {
            Batch = batch;
            Volume = volume;
            Category = category;
            Context = context;
            Stamps = stamps;
            Stamp = stamps.Count > 0 ? stamps[0] : default;
            Cancellation = cancellation;
            Token = cancellation.Token;
            SaveScanCache = saveScanCache;
            ScopeWide = scopeWide;
        }

        public ScanBatch Batch { get; }
        public ScopeVolume? Volume { get; }
        public CleanCategory Category { get; }
        public ScanContext Context { get; }
        public ScanVersionStamp Stamp { get; }
        public IReadOnlyList<ScanVersionStamp> Stamps { get; }
        public CancellationTokenSource Cancellation { get; }
        public CancellationToken Token { get; }
        public bool SaveScanCache { get; }
        public bool ScopeWide { get; }
        public volatile bool Running = true;
        public volatile bool Canceled;
        public bool Finalized;
        public TaskCompletionSource<bool> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ScanBatch
    {
        public ScanBatch(ScanContext context, CancellationTokenSource cancellation)
        {
            Context = context;
            Cancellation = cancellation;
            Token = cancellation.Token;
        }

        public ScanContext Context { get; }
        public CancellationTokenSource Cancellation { get; }
        public CancellationToken Token { get; }
        public Dictionary<SlotKey, ScanSlotRun> Slots { get; } = new(SlotKeyComparer.Instance);
        public List<ScanSlotRun> OrderedSlots { get; } = [];
        public bool AcceptingRescans = true;
        public List<Task> Rescans { get; } = [];
        public readonly SemaphoreSlim BackgroundSlots = new(2);
        public TaskCompletionSource<bool> IdleSignal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool Stopped;
        public bool IsStopped => Stopped || Token.IsCancellationRequested;
        public Task Runner = Task.CompletedTask;

        public void RequestStop()
        {
            Stopped = true;
            try { Cancellation.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private sealed class PendingScanRequest
    {
        public PendingScanRequest(ScanContext context, IEnumerable<CleanCategory> categories,
            bool allowDuringHomeRequest, bool saveScanCache, HashSet<string>? volumeKeys)
        {
            Context = context;
            Categories = categories.Distinct().ToList();
            AllowDuringHomeRequest = allowDuringHomeRequest;
            SaveScanCache = saveScanCache;
            VolumeKeys = volumeKeys;
        }

        public ScanContext Context { get; }
        public List<CleanCategory> Categories { get; }
        public bool AllowDuringHomeRequest { get; set; }
        public bool SaveScanCache { get; set; }
        public HashSet<string>? VolumeKeys { get; set; }
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed record UninstallVolumeResult(
        List<InstalledAppItem> Apps, List<OrphanLeftoverItem> Orphans, List<CliToolItem> CliTools);

    private ScanBatch? _scanBatch;
    private PendingScanRequest? _pendingScan;
    private readonly HashSet<SlotKey> _deferredSlots = new(SlotKeyComparer.Instance);
    private ScanContext? _deferredContext;

    // Called under _operationGate both at enqueue and immediately before dispatch.
    private void RememberBlockedSlots(ScanContext context, IEnumerable<CleanCategory> categories,
        IReadOnlyCollection<string>? filter)
    {
        if (_writeLease is not { } lease) return;
        if (!ReferenceEquals(context, _deferredContext))
        {
            _deferredSlots.Clear();
            _deferredContext = context;
        }
        foreach (var volume in GetScopeVolumes(context))
        {
            if (filter is not null && !filter.Contains(volume.Key, StringComparer.OrdinalIgnoreCase)) continue;
            if (Volatile.Read(ref _homeCleanRequest) == 0 &&
                !lease.VolumeKeys.Contains(volume.Key, StringComparer.OrdinalIgnoreCase)) continue;
            foreach (var category in categories)
                _deferredSlots.Add(new SlotKey(volume.Key, category));
        }
    }

    private int _homeCleanRequest;

    private readonly object _volumePhaseSync = new();
    private readonly Dictionary<SlotKey, ScanPhase> _volumePhases = new(SlotKeyComparer.Instance);

    private readonly Dictionary<string, List<CacheItem>> _volumeCacheResults = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<DevItem>> _volumeDevGlobalResults = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<DevItem>> _volumeDevDeepResults = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<LargeFileItem>> _volumeLargeResults = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<OneDriveFileItem>> _volumeOneDriveResults = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UninstallVolumeResult> _volumeUninstallResults = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<EverythingElseFolder>> _volumeEverythingResults = new(StringComparer.OrdinalIgnoreCase);
    private bool _contributionsSeeded;
    private readonly ConditionalWeakTable<object, object> _attachedItemHandlers = new();

    private static readonly CleanCategory[] FastCategories =
        [CleanCategory.AppCaches, CleanCategory.DevGlobalCaches];
    private static readonly CleanCategory[] NonFastCategories =
    [
        CleanCategory.DevDeep, CleanCategory.LargeFiles, CleanCategory.OneDrive,
        CleanCategory.Uninstaller, CleanCategory.Optimization, CleanCategory.EverythingElse,
    ];

#if PURGE_UX_TEST
    internal Func<ScanContext, CancellationToken, Task<List<CacheItem>>>? TestAppCachesScan { get; set; }
    internal Func<ScanContext, CancellationToken, Task<List<DevItem>>>? TestDevGlobalScan { get; set; }
    internal Func<ScanContext, CancellationToken, Task<List<DevItem>>>? TestDevDeepScan { get; set; }
    internal Func<Action<LargeFileItem>, ScanContext, CancellationToken, Task<List<LargeFileItem>>>? TestLargeFilesScan { get; set; }
    internal Func<ScanContext, CancellationToken, Task<List<OneDriveFileItem>>>? TestOneDriveScan { get; set; }
    internal Func<ScanContext, CancellationToken, Task<(List<InstalledAppItem> Apps, List<OrphanLeftoverItem> Orphans, List<CliToolItem> CliTools)>>? TestUninstallScan { get; set; }
    internal Func<ScanContext, CancellationToken, Task<List<StartupAppItem>>>? TestOptimizationScan { get; set; }
    internal Func<ScanContext, CancellationToken, Task<List<EverythingElseFolder>>>? TestEverythingElseScan { get; set; }
    internal bool TestHasPendingScan
    {
        get { lock (_operationGate) return _pendingScan is not null; }
    }
    internal Task TestScanVolumeAsync(string key, CleanCategory category) =>
        StartScanBatchAsync(CurrentScanContext, [category], volumeFilter: [key]);

    internal bool TestHasScanBatch => _scanBatch is not null;
    internal Task TestHomeResumption { get; private set; } = Task.CompletedTask;
    internal Task TestStartScanBatchAsync(params CleanCategory[] categories)
    {
        EnsureScanContext();
        return StartScanBatchAsync(_scopeSession.Current, categories);
    }
    internal void TestSeedCurrentContributions()
    {
        ResetScanContributions();
        EnsureVolumeContributionsSeeded();
    }
    internal void TestRebuildLargeCollection() => RebuildLargeCollection();

    internal void TestResetScanState()
    {
        ResetVolumePhases();
        ResetScanContributions();
    }
#endif

    public bool HasValidScanContext => _scopeSession.IsCurrent(_scopeSession.Current);

    public bool CanRequestHomeClean => !IsCleaning && ActiveClean is null && HasActiveDrives
        && HasValidScanContext && Volatile.Read(ref _homeCleanRequest) == 0
        && HasAutomaticCleanupCandidates;

    public sealed class HomeCleanLease : IDisposable
    {
        private readonly PurgeStore _store;
        private int _disposed;

        internal HomeCleanLease(PurgeStore store, ScanContext context, long modeRevision,
            ConfirmationSnapshot snapshot, IReadOnlyList<string> volumeKeys,
            IReadOnlyList<CleanCategory> interrupted)
        {
            _store = store;
            Context = context;
            ModeRevision = modeRevision;
            Snapshot = snapshot;
            VolumeKeys = volumeKeys;
            Interrupted = interrupted;
        }

        public ScanContext Context { get; }
        public long ModeRevision { get; }
        public ConfirmationSnapshot Snapshot { get; }
        public IReadOnlyList<string> VolumeKeys { get; }
        public IReadOnlyList<CleanCategory> Interrupted { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _store.EndHomeCleanRequest();
            var resume = _store.ResumeInterruptedScanAsync(Context, Interrupted, VolumeKeys);
#if PURGE_UX_TEST
            _store.TestHomeResumption = resume;
#endif
        }
    }

    private Task<T> OnUiAsync<T>(Func<T> func)
    {
        if (_ui is not null)
        {
            if (_ui.HasThreadAccess) return Task.FromResult(func());
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_ui.TryEnqueue(() =>
                {
                    try { tcs.SetResult(func()); }
                    catch (Exception ex) { tcs.SetException(ex); }
                }))
                tcs.SetException(new InvalidOperationException("UI dispatcher unavailable."));
            return tcs.Task;
        }
        if (!Thread.CurrentThread.IsThreadPoolThread && !Thread.CurrentThread.IsBackground)
            return Task.FromResult(func());
        var pending = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingUi.Enqueue(() =>
        {
            try { pending.SetResult(func()); }
            catch (Exception ex) { pending.SetException(ex); }
        });
        return pending.Task;
    }

    private static string ScanLabelFor(CleanCategory category) => category switch
    {
        CleanCategory.AppCaches => Loc.T("Caches d'apps", "App Caches"),
        CleanCategory.DevGlobalCaches or CleanCategory.DevDeep or CleanCategory.DevTools => Loc.T("Outils de dev", "Dev Tools"),
        CleanCategory.LargeFiles => Loc.T("Fichiers volumineux", "Large Files"),
        CleanCategory.OneDrive => "OneDrive",
        CleanCategory.Uninstaller => Loc.T("Applications et restes", "Apps and leftovers"),
        CleanCategory.Optimization => Loc.T("Optimisation", "Optimization"),
        _ => Loc.T("Carte des dossiers", "Folder map"),
    };

    private void SetSlotPhase(CleanCategory category, ScanPhase phase)
    {
        switch (category)
        {
            case CleanCategory.AppCaches: CachePhase = phase; break;
            case CleanCategory.DevGlobalCaches: DevGlobalPhase = phase; break;
            case CleanCategory.DevDeep: DevDeepPhase = phase; break;
            case CleanCategory.LargeFiles: LargePhase = phase; break;
            case CleanCategory.OneDrive: OneDrivePhase = phase; break;
            case CleanCategory.Uninstaller: UninstallPhase = phase; break;
            case CleanCategory.Optimization: OptimizationPhase = phase; break;
            case CleanCategory.EverythingElse: EverythingElsePhase = phase; break;
        }
    }

    private ScanPhase GetSlotPhase(CleanCategory category) => category switch
    {
        CleanCategory.AppCaches => CachePhase,
        CleanCategory.DevGlobalCaches => DevGlobalPhase,
        CleanCategory.DevDeep => DevDeepPhase,
        CleanCategory.LargeFiles => LargePhase,
        CleanCategory.OneDrive => OneDrivePhase,
        CleanCategory.Uninstaller => UninstallPhase,
        CleanCategory.Optimization => OptimizationPhase,
        CleanCategory.EverythingElse => EverythingElsePhase,
        _ => ScanPhase.NotScanned,
    };

    private void SetVolumePhase(string volumeKey, CleanCategory category, ScanPhase phase)
    {
        lock (_volumePhaseSync) _volumePhases[new SlotKey(volumeKey, category)] = phase;
    }

    private ScanPhase GetVolumePhase(string volumeKey, CleanCategory category)
    {
        lock (_volumePhaseSync)
            return _volumePhases.TryGetValue(new SlotKey(volumeKey, category), out var phase) ? phase : ScanPhase.NotScanned;
    }

    private void ResetVolumePhases()
    {
        lock (_volumePhaseSync) _volumePhases.Clear();
    }

    private void ResetScanContributions()
    {
        _volumeCacheResults.Clear();
        _volumeDevGlobalResults.Clear();
        _volumeDevDeepResults.Clear();
        _volumeLargeResults.Clear();
        _volumeOneDriveResults.Clear();
        _volumeUninstallResults.Clear();
        _volumeEverythingResults.Clear();
        _contributionsSeeded = false;
    }

    private ScanPhase ComputeAggregatePhase(CleanCategory category)
    {
        var context = _scopeSession.Current;
        var volumes = GetScopeVolumeKeys(context);
        if (volumes.Count == 0) return ScanPhase.NotScanned;
        bool scanning = false, failed = false, allDone = true;
        foreach (var volume in volumes)
        {
            var phase = GetVolumePhase(volume, category);
            if (phase == ScanPhase.Scanning) scanning = true;
            if (phase == ScanPhase.Failed) failed = true;
            if (phase != ScanPhase.Done) allDone = false;
        }
        if (scanning) return ScanPhase.Scanning;
        if (failed) return ScanPhase.Failed;
        return allDone ? ScanPhase.Done : ScanPhase.NotScanned;
    }

    private void UpdateAggregatePhase(CleanCategory category)
    {
        if (category == CleanCategory.DevTools) return;
        var phase = ComputeAggregatePhase(category);
        _aggregatingPhases = true;
        try { SetSlotPhase(category, phase); }
        finally { _aggregatingPhases = false; }
    }

    private void UpdateAllAggregatePhases()
    {
        foreach (var category in new[]
                 {
                     CleanCategory.AppCaches, CleanCategory.DevGlobalCaches, CleanCategory.DevDeep,
                     CleanCategory.LargeFiles, CleanCategory.OneDrive, CleanCategory.Uninstaller,
                     CleanCategory.Optimization, CleanCategory.EverythingElse,
                 })
            UpdateAggregatePhase(category);
    }

    private void ClearDevSectionResults(bool clearGlobal, bool clearDeep)
    {
        if (clearGlobal && clearDeep)
        {
            _devSelection.Clear();
            DevItems.Clear();
            return;
        }
        var keep = DevItems.Where(i => !((clearGlobal && i.Section == DevSectionKind.GlobalCache)
            || (clearDeep && i.Section != DevSectionKind.GlobalCache))).ToList();
        _devSelection.Synchronize(keep);
        Replace(DevItems, keep);
    }

    private void MergeDevSlotItems(IReadOnlyList<DevItem> items, bool global)
    {
        var existing = DevItems.ToList();
        var keep = existing.Where(i => global ? i.Section != DevSectionKind.GlobalCache : i.Section == DevSectionKind.GlobalCache).ToList();
        var added = items.Where(i => global ? i.Section == DevSectionKind.GlobalCache : i.Section != DevSectionKind.GlobalCache).ToList();
        foreach (var item in added) ApplyDevModeRestriction(item);
        var merged = new List<DevItem>(keep.Count + added.Count);
        merged.AddRange(keep);
        merged.AddRange(added);
        _devSelection.Synchronize(merged);
        Replace(DevItems, merged);
    }

    private List<ScopeVolume> GetAdmissibleVolumes(ScanContext context, IReadOnlyCollection<string>? volumeFilter = null)
    {
        IEnumerable<ScopeVolume> volumes = GetScopeVolumes(context);
        if (volumeFilter is not null)
        {
            var filter = volumeFilter as HashSet<string> ?? new HashSet<string>(volumeFilter, StringComparer.OrdinalIgnoreCase);
            volumes = volumes.Where(volume => filter.Contains(volume.Key));
        }
        return volumes.Where(volume => !VolumeIoGate.Shared.IsWriteBlocked(volume.Identity)).ToList();
    }

    private PendingScanRequest EnqueuePendingScanLocked(ScanContext context, IReadOnlyList<CleanCategory> categories,
        bool allowDuringHomeRequest, bool saveScanCache, IReadOnlyCollection<string>? volumeFilter,
        out PendingScanRequest? replaced)
    {
        replaced = null;
        var filter = volumeFilter is null ? null : new HashSet<string>(volumeFilter, StringComparer.OrdinalIgnoreCase);
        if (_pendingScan is { } existing && ReferenceEquals(existing.Context, context))
        {
            foreach (var category in categories)
                if (!existing.Categories.Contains(category)) existing.Categories.Add(category);
            existing.AllowDuringHomeRequest |= allowDuringHomeRequest;
            existing.SaveScanCache |= saveScanCache;
            if (existing.VolumeKeys is null || filter is null) existing.VolumeKeys = null;
            else existing.VolumeKeys.UnionWith(filter);
            return existing;
        }
        replaced = _pendingScan;
        var request = new PendingScanRequest(context, categories, allowDuringHomeRequest, saveScanCache, filter);
        _pendingScan = request;
        return request;
    }

    private async Task StartScanBatchAsync(ScanContext context, IReadOnlyList<CleanCategory> categories,
        bool allowDuringHomeRequest = false, bool saveScanCache = true,
        IReadOnlyCollection<string>? volumeFilter = null)
    {
        var categoryList = categories.Distinct().ToList();
        if (categoryList.Count == 0) return;
        if (!HasActiveDrives || !_scopeSession.IsCurrent(context)) return;
        if (Volatile.Read(ref _exitRequested) != 0) return;
        if (GetScopeVolumes(context).Count == 0) return;

        PendingScanRequest request;
        PendingScanRequest? discarded = null;
        object? pump = null;
        lock (_operationGate)
        {
            if (!HasActiveDrives || !_scopeSession.IsCurrent(context)) return;
            if (Volatile.Read(ref _exitRequested) != 0) return;
            RememberBlockedSlots(context, categoryList, volumeFilter);
            if (!allowDuringHomeRequest && Volatile.Read(ref _homeCleanRequest) != 0) return;
            if (!_scanOperationActive)
            {
                if (GetAdmissibleVolumes(context, volumeFilter).Count == 0) return;
                _scanOperationActive = true;
                pump = new object();
                _activeScanPump = pump;
            }
            request = EnqueuePendingScanLocked(context, categoryList, allowDuringHomeRequest,
                saveScanCache, volumeFilter, out discarded);
        }
        discarded?.Completion.TrySetResult(false);

        if (pump is null)
        {
            await request.Completion.Task;
            return;
        }
        await DrainPendingScansAsync(pump);
    }

    private PendingScanRequest? EndScanPumpLocked(object pump)
    {
        if (!ReferenceEquals(_activeScanPump, pump)) return null;
        _activeScanPump = null;
        _scanOperationActive = false;
        var leftover = _pendingScan;
        _pendingScan = null;
        return leftover;
    }

    private bool IsPendingScanAdmissible(PendingScanRequest request)
    {
        if (request.Categories.Count == 0) return false;
        if (!HasActiveDrives || !_scopeSession.IsCurrent(request.Context)) return false;
        if (Volatile.Read(ref _exitRequested) != 0) return false;
        if (!request.AllowDuringHomeRequest && Volatile.Read(ref _homeCleanRequest) != 0) return false;
        lock (_operationGate) RememberBlockedSlots(request.Context, request.Categories, request.VolumeKeys);
        if (GetAdmissibleVolumes(request.Context, request.VolumeKeys).Count == 0) return false;
        return true;
    }

    private void RemovePendingScan(PendingScanRequest request)
    {
        lock (_operationGate)
        {
            if (ReferenceEquals(_pendingScan, request)) _pendingScan = null;
        }
        request.Completion.TrySetResult(false);
    }

    private async Task DrainPendingScansAsync(object pump)
    {
        try
        {
            while (true)
            {
                PendingScanRequest? request;
                PendingScanRequest? leftover = null;
                lock (_operationGate)
                {
                    request = _pendingScan;
                    if (request is null) leftover = EndScanPumpLocked(pump);
                }
                leftover?.Completion.TrySetResult(false);
                if (request is null) return;
                await RunPendingScanAsync(request);
            }
        }
        catch (Exception ex)
        {
            App.LogCrash("Scan batch", ex);
        }
        finally
        {
            PendingScanRequest? leftover;
            lock (_operationGate) leftover = EndScanPumpLocked(pump);
            leftover?.Completion.TrySetResult(false);
        }
    }

    private async Task RunPendingScanAsync(PendingScanRequest request)
    {
        try
        {
            using var suspension = SuspendDuplicateCheck();
            while (true)
            {
                if (!IsPendingScanAdmissible(request))
                {
                    RemovePendingScan(request);
                    return;
                }
                bool conflicts = DuplicateOverlaps(
                    GetAdmissibleVolumes(request.Context, request.VolumeKeys).Select(v => v.Key),
                    includeCompleted: request.Categories.Contains(CleanCategory.LargeFiles));
                if (conflicts)
                {
                    if (request.Categories.Contains(CleanCategory.LargeFiles) || DuplicateStatus == DuplicateCheckStatus.Running)
                        InvalidateDuplicateCheck(clearMarkers: true);
                    await CancelAndWaitDuplicateCheckAsync();
                }
                if (!IsPendingScanAdmissible(request))
                {
                    RemovePendingScan(request);
                    return;
                }

                var batch = new ScanBatch(request.Context, CancellationTokenSource.CreateLinkedTokenSource(request.Context.Token));
                bool superseded = false;
                bool started = await OnUiAsync(() =>
                {
                    List<ScopeVolume> volumes;
                    List<CleanCategory> claimed;
                    lock (_operationGate)
                    {
                        if (!ReferenceEquals(_pendingScan, request))
                        {
                            superseded = true;
                            return false;
                        }
                        if (_scanBatch is not null || !HasActiveDrives || !_scopeSession.IsCurrent(request.Context)
                            || Volatile.Read(ref _exitRequested) != 0
                            || (!request.AllowDuringHomeRequest && Volatile.Read(ref _homeCleanRequest) != 0))
                            return false;
                        if (conflicts && (DuplicateStatus == DuplicateCheckStatus.Running || HasExitingDuplicateCheck))
                            return false;
                        RememberBlockedSlots(request.Context, request.Categories, request.VolumeKeys);
                        volumes = GetAdmissibleVolumes(request.Context, request.VolumeKeys);
                        if (volumes.Count == 0) return false;
                        claimed = [.. request.Categories];
                        _pendingScan = null;
                    }
                    EnsureVolumeContributionsSeeded();
                    var activeScopeVolumes = GetScopeVolumes(request.Context);
                    bool fullScope = volumes.Count == activeScopeVolumes.Count;
                    foreach (var category in claimed)
                    {
                        if (category == CleanCategory.Optimization)
                        {
                            // A scope-wide slot reads startup locations outside the selected scope.
                            if (_writeLease is { VolumeKeys.Count: > 0 })
                            {
                                lock (_operationGate)
                                {
                                    _deferredContext = request.Context;
                                    _deferredSlots.Add(new SlotKey(activeScopeVolumes[0].Key, category));
                                }
                                continue;
                            }
                            AddStartupSlot(batch, request.SaveScanCache);
                        }
                        else
                        {
                            if (fullScope) ClearCategoryResults(category);
                            foreach (var volume in volumes)
                            {
                                AddVolumeSlot(batch, volume, category, request.SaveScanCache, fullScope);
                            }
                        }
                        UpdateAggregatePhase(category);
                    }
                    _scopeCache.Remove(request.Context.Key);
                    _safeEstimate = null;
                    SetScanNotice(ScanNotice.None);
                    ScanLabel = ScanLabelFor(claimed[0]);
                    lock (_operationGate) _scanBatch = batch;
                    _scanBatchIdle = batch.IdleSignal;
                    batch.Runner = RunScanBatchAsync(batch);
                    NotifyScanState();
                    return true;
                });
                if (!started)
                {
                    batch.Cancellation.Dispose();
                    if (superseded)
                    {
                        request.Completion.TrySetResult(false);
                        return;
                    }
                    bool stillPending;
                    lock (_operationGate) stillPending = ReferenceEquals(_pendingScan, request);
                    if (!stillPending)
                    {
                        request.Completion.TrySetResult(false);
                        return;
                    }
                    if (!IsPendingScanAdmissible(request))
                    {
                        RemovePendingScan(request);
                        return;
                    }
                    // A duplicate check raced in before the batch started: wait for its exit again.
                    continue;
                }
                suspension.Dispose();
                await batch.Runner;
                request.Completion.TrySetResult(true);
                return;
            }
        }
        catch (Exception ex)
        {
            App.LogCrash("Scan batch", ex);
            RemovePendingScan(request);
        }
    }

    private ScanSlotRun AddStartupSlot(ScanBatch batch, bool saveScanCache)
    {
        const CleanCategory category = CleanCategory.Optimization;
        var scopeVolumes = GetScopeVolumes(batch.Context);
        var stamps = scopeVolumes.Select(volume => BeginCleanScan(batch.Context.Key, volume.Key, category)).ToList();
        var slot = new ScanSlotRun(batch, null, category, batch.Context, stamps,
            CancellationTokenSource.CreateLinkedTokenSource(batch.Token), saveScanCache, scopeWide: true);
        batch.Slots[new SlotKey("", category)] = slot;
        batch.OrderedSlots.Add(slot);
        ClearCategoryResults(category);
        foreach (var volume in scopeVolumes) SetVolumePhase(volume.Key, category, ScanPhase.Scanning);
        return slot;
    }

    private ScanSlotRun AddVolumeSlot(ScanBatch batch, ScopeVolume volume, CleanCategory category,
        bool saveScanCache, bool fullScope)
    {
        if (category == CleanCategory.LargeFiles && DuplicateOverlaps([volume.Key], includeCompleted: true))
            InvalidateDuplicateCheck(clearMarkers: true);
        var stamp = BeginCleanScan(batch.Context.Key, volume.Key, category);
        var slot = new ScanSlotRun(batch, volume, category, batch.Context, [stamp],
            CancellationTokenSource.CreateLinkedTokenSource(batch.Token), saveScanCache, scopeWide: false);
        batch.Slots[new SlotKey(volume.Key, category)] = slot;
        batch.OrderedSlots.Add(slot);
        if (!fullScope) ClearVolumeCategoryResults(volume.Key, category);
        SetVolumePhase(volume.Key, category, ScanPhase.Scanning);
        return slot;
    }

    // A local refresh must not queue behind an unrelated disk's entire scan.
    // Both registration and closing the batch to new slots run on the UI thread.
    private Task? TryRefreshInActiveBatch(ScanContext context, IReadOnlyList<string> keys,
        IReadOnlyList<CleanCategory> categories, bool saveScanCache)
    {
        if (_scanBatch is not { AcceptingRescans: true, IsStopped: false } batch
            || !ReferenceEquals(batch.Context, context))
            return null;
        var volumes = GetAdmissibleVolumes(context, keys);
        if (volumes.Count == 0) return null;
        var slots = new List<ScanSlotRun>();
        foreach (var category in categories)
        {
            if (category == CleanCategory.Optimization)
                slots.Add(AddStartupSlot(batch, saveScanCache));
            else foreach (var volume in volumes)
                slots.Add(AddVolumeSlot(batch, volume, category, saveScanCache, fullScope: false));
            UpdateAggregatePhase(category);
        }
        NotifyScanState();
        var refresh = RunSlotsAsync(batch, slots);
        batch.Rescans.Add(refresh);
        return refresh;
    }

    private async Task RunSlotsAsync(ScanBatch batch, IReadOnlyList<ScanSlotRun> slots)
    {
        await Task.WhenAll(slots.Where(slot => FastCategories.Contains(slot.Category))
            .Select(slot => RunSlotAsync(batch, slot)));
        var remaining = NonFastCategories.SelectMany(category => slots.Where(slot => slot.Category == category));
        await Task.WhenAll(remaining.Select(async slot =>
        {
            bool acquired = false;
            try
            {
                try
                {
                    await batch.BackgroundSlots.WaitAsync(slot.Token).ConfigureAwait(false);
                    acquired = true;
                }
                catch (OperationCanceledException) { }
                // Even cancelled slots must finish their accounting and signal completion.
                await RunSlotAsync(batch, slot).ConfigureAwait(false);
            }
            finally
            {
                if (acquired) batch.BackgroundSlots.Release();
            }
        }));
    }

    private async Task RunScanBatchAsync(ScanBatch batch)
    {
        try
        {
            await RunSlotsAsync(batch, batch.OrderedSlots.ToArray());
            batch.AcceptingRescans = false;
            await Task.WhenAll(batch.Rescans);
        }
        finally
        {
            try
            {
                await OnUiAsync(() =>
                {
                    batch.AcceptingRescans = false;
                    ClearInterruptedSlots(batch);
                    foreach (var slot in batch.Slots.Values)
                    {
                        slot.Completion.TrySetResult(true);
                        try { slot.Cancellation.Dispose(); } catch { }
                    }
                    bool cleared;
                    lock (_operationGate)
                    {
                        cleared = ReferenceEquals(_scanBatch, batch);
                        if (cleared)
                        {
                            // Late requests share successful slots. Keep failed or interrupted slots queued.
                            if (!batch.IsStopped && _pendingScan is { } pending
                                && ReferenceEquals(pending.Context, batch.Context))
                            {
                                var pendingVolumes = ActiveVolumesForFilter(pending.VolumeKeys);
                                bool DoneInBatch(string volumeKey, CleanCategory category)
                                {
                                    if (batch.Slots.TryGetValue(new SlotKey(volumeKey, category), out var slot))
                                        return GetVolumePhase(volumeKey, category) == ScanPhase.Done;
                                    if (batch.Slots.TryGetValue(new SlotKey("", category), out var scopeWide))
                                        return GetVolumePhase(volumeKey, category) == ScanPhase.Done;
                                    return false;
                                }
                                pending.Categories.RemoveAll(category =>
                                    pendingVolumes.Count > 0 && pendingVolumes.All(volumeKey =>
                                        DoneInBatch(volumeKey, category)));
                            }
                            _scanBatch = null;
                        }
                    }
                    if (cleared) ScanLabel = "";
                    batch.IdleSignal.TrySetResult(true);
                    NotifyScanState();
                    if (_scopeSession.IsCurrent(batch.Context))
                    {
                        SaveScopeSnapshot();
                        RefreshAllFilteredViews();
                        NotifyTotals();
                    }
                    return true;
                });
            }
            finally
            {
                try { batch.Cancellation.Dispose(); } catch { }
            }
        }
    }

    private List<string> ActiveVolumesForFilter(IReadOnlyCollection<string>? filter)
    {
        var volumes = GetScopeVolumeKeys(_scopeSession.Current);
        if (filter is null) return volumes.ToList();
        var set = filter as HashSet<string> ?? new HashSet<string>(filter, StringComparer.OrdinalIgnoreCase);
        return volumes.Where(volume => set.Contains(volume)).ToList();
    }

    private async Task RunSlotAsync(ScanBatch batch, ScanSlotRun slot)
    {
        var token = slot.Token;
        ScanPhase finalPhase = ScanPhase.NotScanned;
        try
        {
            token.ThrowIfCancellationRequested();
            List<CacheItem>? cacheItems = null;
            List<DevItem>? devItems = null;
            List<LargeFileItem>? largeItems = null;
            List<OneDriveFileItem>? oneDriveItems = null;
            (List<InstalledAppItem> Apps, List<OrphanLeftoverItem> Orphans, List<CliToolItem> CliTools) uninstall = (null!, null!, null!);
            List<StartupAppItem>? startupItems = null;
            List<EverythingElseFolder>? folderItems = null;

            var volume = slot.Volume;
            var hookContext = volume is null
                ? new ScanContext(slot.Context.Key, slot.Context.Scope, token, slot.Context.Generation)
                : new ScanContext(slot.Context.Key, volume.Scope, token, slot.Context.Generation);
            var excluded = slot.Context.Scope.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var freshSettingsRoots = Settings.CustomProjectRoots.ToArray();
            var staleDays = Settings.StaleProjectDays;

            await Task.Run(async () =>
            {
                VolumeReadLease? outerRead = null;
                CancellationTokenSource? linked = null;
                try
                {
                    if (volume is not null)
                        outerRead = VolumeIoGate.Shared.AcquireRead(volume.Identity, token);
                    if (outerRead is not null && outerRead.Token.CanBeCanceled)
                        linked = CancellationTokenSource.CreateLinkedTokenSource(token, outerRead.Token);
                    var readToken = linked?.Token ?? token;
                    switch (slot.Category)
                    {
                        case CleanCategory.AppCaches:
                        {
                            var stream = StreamLive(CacheItems, slot, item =>
                            {
                                AttachCacheItem(item);
                                ApplyCacheModeRestriction(item);
                            });
#if PURGE_UX_TEST
                            cacheItems = TestAppCachesScan is { } testAppCaches
                                ? await testAppCaches(hookContext, readToken)
                                : await CacheScanner.ScanAsync(stream, excluded, readToken, volume!.Roots);
#else
                            cacheItems = await CacheScanner.ScanAsync(stream, excluded, readToken, volume!.Roots);
#endif
                            cacheItems = FilterCacheItems(cacheItems, volume!);
                            break;
                        }
                        case CleanCategory.DevGlobalCaches:
                        {
                            var stream = StreamLive(DevItems, slot, item =>
                            {
                                _devSelection.Attach(item);
                                ApplyDevModeRestriction(item);
                            });
#if PURGE_UX_TEST
                            devItems = TestDevGlobalScan is { } testDevGlobal
                                ? await testDevGlobal(hookContext, readToken)
                                : await DevScanner.ScanAsync(stream, excluded, staleDays, freshSettingsRoots,
                                    volume!.Roots, readToken, globalCachesOnly: true);
#else
                            devItems = await DevScanner.ScanAsync(stream, excluded, staleDays, freshSettingsRoots,
                                volume!.Roots, readToken, globalCachesOnly: true);
#endif
                            devItems = FilterDevItems(devItems, volume!);
                            break;
                        }
                        case CleanCategory.DevDeep:
                        {
#if PURGE_UX_TEST
                            devItems = TestDevDeepScan is { } testDevDeep
                                ? await testDevDeep(hookContext, readToken)
                                : await DevScanner.ScanDeepAsync(null, excluded, staleDays, freshSettingsRoots,
                                    volume!.Roots, readToken);
#else
                            devItems = await DevScanner.ScanDeepAsync(null, excluded, staleDays, freshSettingsRoots,
                                volume!.Roots, readToken);
#endif
                            devItems = FilterDevItems(devItems, volume!);
                            break;
                        }
                        case CleanCategory.LargeFiles:
                        {
                            var stream = StreamLive(LargeFileItems, slot, AttachLargeFileItem);
#if PURGE_UX_TEST
                            largeItems = TestLargeFilesScan is { } testLarge
                                ? await testLarge(stream, hookContext, readToken)
                                : await LargeFileScanner.ScanAsync(stream, excluded, volume!.Roots, readToken);
#else
                            largeItems = await LargeFileScanner.ScanAsync(stream, excluded, volume!.Roots, readToken);
#endif
                            largeItems = FilterLargeItems(largeItems, volume!);
                            break;
                        }
                        case CleanCategory.OneDrive:
                        {
#if PURGE_UX_TEST
                            oneDriveItems = TestOneDriveScan is { } testOneDrive
                                ? await testOneDrive(hookContext, readToken)
                                : await OneDriveScanner.ScanAsync(excluded, volume!.Roots, readToken);
#else
                            oneDriveItems = await OneDriveScanner.ScanAsync(excluded, volume!.Roots, readToken);
#endif
                            oneDriveItems = FilterOneDriveItems(oneDriveItems, volume!);
                            break;
                        }
                        case CleanCategory.Uninstaller:
                        {
                            var allDrives = slot.Context.Key == DriveVolumeItem.AllDrivesKey;
#if PURGE_UX_TEST
                            uninstall = TestUninstallScan is { } testUninstall
                                ? await testUninstall(hookContext, readToken)
                                : await UninstallScanner.ScanAllAsync(excluded, readToken, volume!.Roots, allDrives);
#else
                            uninstall = await UninstallScanner.ScanAllAsync(excluded, readToken, volume!.Roots, allDrives);
#endif
                            uninstall = FilterUninstallResult(uninstall, volume!);
                            break;
                        }
                        case CleanCategory.Optimization:
                        {
#if PURGE_UX_TEST
                            startupItems = TestOptimizationScan is { } testOptimization
                                ? await testOptimization(hookContext, readToken)
                                : await StartupManagerService.ScanAsync(readToken);
#else
                            startupItems = await StartupManagerService.ScanAsync(readToken);
#endif
                            break;
                        }
                        case CleanCategory.EverythingElse:
                        {
#if PURGE_UX_TEST
                            folderItems = TestEverythingElseScan is { } testEverythingElse
                                ? await testEverythingElse(hookContext, readToken)
                                : await EverythingElseScanner.MeasureAsync(volume!.Scope, readToken);
#else
                            folderItems = await EverythingElseScanner.MeasureAsync(volume!.Scope, readToken);
#endif
                            folderItems = FilterEverythingItems(folderItems, volume!);
                            break;
                        }
                    }
                }
                finally
                {
                    linked?.Dispose();
                    outerRead?.Dispose();
                }
            }, token);

            var published = await OnUiAsync(() =>
            {
                if (!slot.Running || slot.Canceled || batch.IsStopped || slot.Finalized
                    || !_scopeSession.IsCurrent(batch.Context) || !SlotStampsCurrent(slot))
                    return false;
                slot.Running = false;
                slot.Finalized = true;
                switch (slot.Category)
                {
                    case CleanCategory.AppCaches:
                        _volumeCacheResults[volume!.Key] = cacheItems ?? [];
                        RebuildCacheCollection();
                        RefreshAutomaticCleanupEstimate();
                        break;
                    case CleanCategory.DevGlobalCaches:
                        _volumeDevGlobalResults[volume!.Key] = devItems ?? [];
                        RebuildDevCollection(CleanCategory.DevGlobalCaches);
                        RefreshAutomaticCleanupEstimate();
                        break;
                    case CleanCategory.DevDeep:
                        _volumeDevDeepResults[volume!.Key] = devItems ?? [];
                        RebuildDevCollection(CleanCategory.DevDeep);
                        RefreshAutomaticCleanupEstimate();
                        break;
                    case CleanCategory.LargeFiles:
                        _volumeLargeResults[volume!.Key] = largeItems ?? [];
                        PublishLargeVolumeChange(volume.Key, RebuildLargeCollection);
                        break;
                    case CleanCategory.OneDrive:
                        _volumeOneDriveResults[volume!.Key] = oneDriveItems ?? [];
                        RebuildOneDriveCollection();
                        break;
                    case CleanCategory.Uninstaller:
                        _volumeUninstallResults[volume!.Key] = new UninstallVolumeResult(
                            uninstall.Apps ?? [], uninstall.Orphans ?? [], uninstall.CliTools ?? []);
                        RebuildUninstallerCollection();
                        break;
                    case CleanCategory.Optimization:
                        Replace(StartupItems, startupItems ?? [],
                            item => item.PropertyChanged += OnStartupItemPropertyChanged);
                        ApplyOptimizationFilter();
                        NotifyOptimizationChanged();
                        break;
                    case CleanCategory.EverythingElse:
                        _volumeEverythingResults[volume!.Key] = folderItems ?? [];
                        RebuildEverythingCollection();
                        break;
                }
                PublishSlotStamps(slot, complete: true, cleanable: IsCleanableCategory(slot.Category));
                SetSlotPhaseForSlot(slot, ScanPhase.Done);
                LastScan = DateTime.Now;
                SaveScopeSnapshot();
                if (slot.SaveScanCache) SaveScanCache();
                RefreshAllFilteredViews();
                NotifyTotals();
                NotifyScanState();
                return true;
            });
            finalPhase = published ? ScanPhase.Done : ScanPhase.NotScanned;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.LogCrash($"Scan: {slot.Category}", ex);
            finalPhase = ScanPhase.Failed;
        }
        finally
        {
            if (finalPhase != ScanPhase.Done)
            {
                await OnUiAsync(() =>
                {
                    if (slot.Finalized)
                    {
                        slot.Running = false;
                        return true;
                    }
                    slot.Running = false;
                    slot.Finalized = true;
                    if (!_scopeSession.IsCurrent(slot.Context) || !SlotStampsCurrent(slot))
                    {
                        return true;
                    }
                    PublishSlotStamps(slot, complete: false, cleanable: false);
                    ClearSlotCategoryResults(slot);
                    SetSlotPhaseForSlot(slot, finalPhase);
                    if (finalPhase == ScanPhase.Failed)
                        SetScanNotice(ScanNotice.Incomplete);
                    RefreshAllFilteredViews();
                    NotifyTotals();
                    NotifyScanState();
                    return true;
                });
            }
            else
            {
                slot.Running = false;
            }
            slot.Completion.TrySetResult(true);
            try { slot.Cancellation.Dispose(); } catch { }
        }
    }

    private bool SlotStampsCurrent(ScanSlotRun slot)
    {
        if (slot.Stamps.Count == 0) return false;
        foreach (var stamp in slot.Stamps)
            if (!IsCurrentCleanScan(stamp)) return false;
        return true;
    }

    private void PublishSlotStamps(ScanSlotRun slot, bool complete, bool cleanable)
    {
        foreach (var stamp in slot.Stamps)
            PublishCleanScan(stamp, complete, cleanable);
    }

    private void SetSlotPhaseForSlot(ScanSlotRun slot, ScanPhase phase)
    {
        if (slot.ScopeWide)
        {
            var scopeVolumes = GetScopeVolumes(slot.Context);
            foreach (var volume in scopeVolumes)
                SetVolumePhase(volume.Key, slot.Category, phase);
            if (scopeVolumes.Count == 0)
            {
                _aggregatingPhases = true;
                try { SetSlotPhase(slot.Category, phase); }
                finally { _aggregatingPhases = false; }
            }
            else
            {
                UpdateAggregatePhase(slot.Category);
            }
            return;
        }
        if (slot.Volume is not null)
        {
            SetVolumePhase(slot.Volume.Key, slot.Category, phase);
            UpdateAggregatePhase(slot.Category);
        }
    }

    private void ClearSlotCategoryResults(ScanSlotRun slot)
    {
        if (slot.ScopeWide || slot.Volume is null)
            ClearCategoryResults(slot.Category);
        else
            ClearVolumeCategoryResults(slot.Volume.Key, slot.Category);
    }

    private void ClearInterruptedSlots(ScanBatch batch)
    {
        foreach (var slot in batch.Slots.Values)
        {
            if (slot.Finalized)
            {
                slot.Completion.TrySetResult(true);
                continue;
            }
            slot.Running = false;
            slot.Finalized = true;
            slot.Completion.TrySetResult(true);
            if (!_scopeSession.IsCurrent(batch.Context) || !SlotStampsCurrent(slot)) continue;
            PublishSlotStamps(slot, complete: false, cleanable: false);
            ClearSlotCategoryResults(slot);
            SetSlotPhaseForSlot(slot, ScanPhase.NotScanned);
        }
    }

    private ScanBatch? CancelActiveScanBatch()
    {
        var batch = _scanBatch;
        if (batch is null) return null;
        batch.RequestStop();
        return batch;
    }

    internal IReadOnlyList<(string VolumeKey, CleanCategory Category)> CancelScanSlotsForVolumes(
        IReadOnlyCollection<string> volumeKeys) =>
        CancelVolumeSlotsCore(volumeKeys).Select(slot =>
            (slot.Volume?.Key ?? GetScopeVolumeKeys(slot.Context)[0], slot.Category)).ToArray();

    private List<ScanSlotRun> CancelVolumeSlotsCore(IReadOnlyCollection<string> volumeKeys)
    {
        var filter = new HashSet<string>(volumeKeys, StringComparer.OrdinalIgnoreCase);
        var batch = _scanBatch;
        if (batch is null || filter.Count == 0) return [];
        var slots = new List<ScanSlotRun>();
        var sources = new List<CancellationTokenSource>();
        foreach (var slot in batch.OrderedSlots)
        {
            if (slot.Finalized || slot.Canceled) continue;
            if (!slot.ScopeWide && (slot.Volume is null || !filter.Contains(slot.Volume.Key))) continue;
            slot.Canceled = true;
            slots.Add(slot);
            sources.Add(slot.Cancellation);
        }
        foreach (var source in sources)
        {
            try { source.Cancel(); } catch (ObjectDisposedException) { }
        }
        return slots;
    }

    internal async Task<HomeCleanLease?> AcquireHomeCleanAsync()
    {
        if (IsCleaning || ActiveClean is not null || IsWriteOperationActive || !HasActiveDrives) return null;
        if (!HasValidScanContext) return null;
        if (!CanAutoCleanSafeItems || !HasAutomaticCleanupCandidates) return null;
        var context = CurrentScanContext;
        var modeRevision = ModeRevision;
        var categories = new[] { CleanCategory.AppCaches, CleanCategory.DevGlobalCaches };
        var targetPaths = HomeAutomaticTargetPaths();
        var snapshot = CaptureAdmissionSnapshot(targetPaths, null, categories, null, trackSelection: false);
        if (!ValidateConfirmationSnapshot(snapshot, targetPaths, categories)) return null;
        var targetVolumeKeys = ResolveAdmissionVolumes(targetPaths, null, false, fresh: true)
            .Select(volume => volume.Key).ToArray();
        if (targetVolumeKeys.Length == 0) targetVolumeKeys = GetScopeVolumeKeys(context).ToArray();
        bool StillCurrent() => _scopeSession.IsCurrent(context) && ModeRevision == modeRevision
            && ValidateConfirmationSnapshot(snapshot, HomeAutomaticTargetPaths(), categories);

        if (Interlocked.CompareExchange(ref _homeCleanRequest, 1, 0) != 0) return null;
        var interrupted = new List<CleanCategory>();
        try
        {
            OnPropertyChanged(nameof(CanSwitchMode));
            if (DuplicateOverlaps(targetVolumeKeys)) await CancelAndWaitDuplicateCheckAsync();
            if (!StillCurrent())
            {
                EndHomeCleanRequest();
                return null;
            }
            // Only slots reading the volumes involved in home cleanup conflict;
            // unrelated disks continue scanning and publishing normally.
            var batch = _scanBatch;
            if (batch is not null)
            {
                var targetSlots = CancelVolumeSlotsCore(targetVolumeKeys);
                if (targetSlots.Count > 0)
                {
                    try { await Task.WhenAll(targetSlots.Select(slot => slot.Completion.Task)); } catch { }
                    foreach (var slot in targetSlots)
                        if ((slot.ScopeWide || slot.Volume is not null
                            && GetVolumePhase(slot.Volume.Key, slot.Category) != ScanPhase.Done)
                            && !interrupted.Contains(slot.Category))
                            interrupted.Add(slot.Category);
                    if (batch.OrderedSlots.All(slot => slot.Finalized || targetSlots.Contains(slot)))
                    {
                        try { await batch.Runner; } catch { }
                    }
                }
            }
            if (!StillCurrent() || !CanAutoCleanSafeItems || !HasAutomaticCleanupCandidates)
            {
                EndHomeCleanRequest();
                await ResumeInterruptedScanAsync(context, interrupted, targetVolumeKeys);
                return null;
            }
            return new HomeCleanLease(this, context, modeRevision, snapshot, targetVolumeKeys, interrupted);
        }
        catch
        {
            EndHomeCleanRequest();
            throw;
        }
    }

    private void EndHomeCleanRequest()
    {
        Volatile.Write(ref _homeCleanRequest, 0);
        OnPropertyChanged(nameof(CanSwitchMode));
    }

    private async Task ResumeInterruptedScanAsync(ScanContext context, IReadOnlyList<CleanCategory> interrupted,
        IReadOnlyList<string> volumeKeys)
    {
        if (interrupted.Count == 0) return;
        if (!_scopeSession.IsCurrent(context)) return;
        if (IsCleaning || !HasActiveDrives) return;
        if (Volatile.Read(ref _homeCleanRequest) != 0) return;
        // The aggregate phase may still be Scanning on a different disk. Resume
        // only the missing slots and share the same path as post-write refresh.
        await Task.WhenAll(volumeKeys.Select(key =>
        {
            var pending = interrupted.Where(category =>
                GetVolumePhase(key, category) is ScanPhase.NotScanned or ScanPhase.Failed).ToArray();
            return ScheduleLocalRescanAfterWrite([key], pending, allowDuringHomeRequest: false, saveScanCache: true);
        }));
    }

    // ---- Per-volume result publication ----

    private void EnsureVolumeContributionsSeeded()
    {
        if (_contributionsSeeded) return;
        _contributionsSeeded = true;
        var volumes = GetScopeVolumes(_scopeSession.Current);
        var fallbackKey = volumes.Count > 0 ? volumes[0].Key : _scopeSession.Current.Key;

        string Bucket(IEnumerable<string>? paths)
        {
            if (!string.IsNullOrWhiteSpace(_scopeSession.Current.Key))
            {
                foreach (var path in paths ?? [])
                {
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    var resolved = VolumeIoGate.Shared.Resolve(path);
                    foreach (var volume in volumes)
                        if (string.Equals(volume.Key, resolved.Key, StringComparison.OrdinalIgnoreCase))
                            return volume.Key;
                }
            }
            return fallbackKey;
        }

        void Add<T>(Dictionary<string, List<T>> map, string key, T item)
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = [];
            list.Add(item);
        }

        _volumeCacheResults.Clear();
        _volumeDevGlobalResults.Clear();
        _volumeDevDeepResults.Clear();
        _volumeLargeResults.Clear();
        _volumeOneDriveResults.Clear();
        _volumeUninstallResults.Clear();
        _volumeEverythingResults.Clear();

        foreach (var item in CacheItems)
            Add(_volumeCacheResults, Bucket(item.Paths), item);
        foreach (var item in DevItems)
        {
            if (item.Section == DevSectionKind.GlobalCache)
                Add(_volumeDevGlobalResults, Bucket(item.Paths), item);
            else
                Add(_volumeDevDeepResults, Bucket(item.Paths), item);
        }
        foreach (var item in LargeFileItems)
            Add(_volumeLargeResults, Bucket([item.FullPath]), item);
        foreach (var item in OneDriveItems)
            Add(_volumeOneDriveResults, Bucket([item.FullPath]), item);
        foreach (var item in EverythingElseFolders)
            Add(_volumeEverythingResults, Bucket([item.FullPath]), item);

        UninstallVolumeResult Uninstall(string key)
        {
            if (!_volumeUninstallResults.TryGetValue(key, out var result))
                _volumeUninstallResults[key] = result = new UninstallVolumeResult([], [], []);
            return result;
        }
        foreach (var app in InstalledApps)
        {
            var paths = new List<string>();
            if (!string.IsNullOrWhiteSpace(app.InstallLocation)) paths.Add(app.InstallLocation);
            paths.AddRange(app.Leftovers.Select(leftover => leftover.Path));
            Uninstall(Bucket(paths)).Apps.Add(app);
        }
        foreach (var orphan in OrphanLeftovers)
            Uninstall(Bucket([orphan.FullPath])).Orphans.Add(orphan);
        foreach (var cli in CliTools)
            Uninstall(Bucket([cli.Path])).CliTools.Add(cli);
    }

    private void AttachCacheItem(CacheItem item)
    {
        if (_attachedItemHandlers.TryGetValue(item, out _)) return;
        _attachedItemHandlers.Add(item, new object());
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CacheItem.IsSelected)) NotifySelection();
        };
    }

    private void AttachLargeFileItem(LargeFileItem item)
    {
        if (_attachedItemHandlers.TryGetValue(item, out _)) return;
        _attachedItemHandlers.Add(item, new object());
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LargeFileItem.IsSelected)) NotifyLargeSelection();
        };
    }

    private void AttachOneDriveItem(OneDriveFileItem item)
    {
        if (_attachedItemHandlers.TryGetValue(item, out _)) return;
        _attachedItemHandlers.Add(item, new object());
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(OneDriveFileItem.IsSelected) or nameof(OneDriveFileItem.SyncState))
                NotifyOneDriveSelection();
        };
    }

    private void AttachUninstallSelection(InstalledAppItem app)
    {
        if (_attachedItemHandlers.TryGetValue(app, out _)) return;
        _attachedItemHandlers.Add(app, new object());
        app.PropertyChanged += (_, _) => NotifyUninstallSelection();
    }

    private void AttachUninstallSelection(OrphanLeftoverItem orphan)
    {
        if (_attachedItemHandlers.TryGetValue(orphan, out _)) return;
        _attachedItemHandlers.Add(orphan, new object());
        orphan.PropertyChanged += (_, _) => NotifyUninstallSelection();
    }

    private void AttachUninstallSelection(CliToolItem cli)
    {
        if (_attachedItemHandlers.TryGetValue(cli, out _)) return;
        _attachedItemHandlers.Add(cli, new object());
        cli.PropertyChanged += (_, _) => NotifyUninstallSelection();
    }

    private void RebuildCacheCollection()
    {
        EnsureVolumeContributionsSeeded();
        var selectedIds = new HashSet<string>(
            CacheItems.Where(item => item.IsSelected).Select(item => item.Id), StringComparer.Ordinal);
        var groups = new Dictionary<string, List<CacheItem>>(StringComparer.Ordinal);
        foreach (var list in _volumeCacheResults.Values)
            foreach (var item in list)
            {
                if (!groups.TryGetValue(item.Id, out var group)) groups[item.Id] = group = [];
                group.Add(item);
            }
        var combined = new List<CacheItem>();
        foreach (var group in groups.Values
                     .OrderByDescending(group => group.Sum(item => item.Bytes))
                     .ThenBy(group => group[0].Id, StringComparer.Ordinal))
        {
            if (group.Count == 1)
            {
                combined.Add(group[0]);
                continue;
            }
            var first = group[0];
            var targets = new List<CleanupTargetSize>();
            var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in group)
                foreach (var target in item.CleanupTargets ?? [])
                    if (seenTargets.Add(target.Path)) targets.Add(target);
            var merged = new CacheItem
            {
                Entry = first.Entry,
                Paths = group.SelectMany(item => item.Paths)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                Bytes = group.Sum(item => item.Bytes),
                LastModified = group.Max(item => item.LastModified),
                CleanupTargets = targets,
            };
            if (selectedIds.Contains(merged.Id) && merged.CanSelect) merged.IsSelected = true;
            combined.Add(merged);
        }
        Replace(CacheItems, combined, AttachCacheItem);
    }

    private void RebuildDevCollection(CleanCategory changed)
    {
        EnsureVolumeContributionsSeeded();
        var selected = DevItems.Where(item => item.IsSelected)
            .Select(item => (item.Section, item.Id)).ToHashSet();
        var groups = new Dictionary<(DevSectionKind Section, string Id), List<DevItem>>();
        bool Rebuild(bool global) => changed == CleanCategory.DevTools
            || global == (changed == CleanCategory.DevGlobalCaches);
        var maps = changed switch
        {
            CleanCategory.DevGlobalCaches => new[] { _volumeDevGlobalResults },
            CleanCategory.DevDeep => [_volumeDevDeepResults],
            _ => [_volumeDevGlobalResults, _volumeDevDeepResults]
        };
        foreach (var map in maps)
            foreach (var list in map.Values)
                foreach (var item in list)
                {
                    var key = (item.Section, item.Id);
                    if (!groups.TryGetValue(key, out var group)) groups[key] = group = [];
                    group.Add(item);
                }
        var combined = DevItems.Where(item => !Rebuild(item.Section == DevSectionKind.GlobalCache)).ToList();
        foreach (var group in groups.Values)
        {
            DevItem row;
            if (group.Count == 1)
            {
                row = group[0];
            }
            else
            {
                var first = group[0];
                var targets = new List<CleanupTargetSize>();
                var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in group)
                    foreach (var target in item.CleanupTargets ?? [])
                        if (seenTargets.Add(target.Path)) targets.Add(target);
                row = new DevItem
                {
                    Id = first.Id,
                    Title = first.Title,
                    TitleEn = first.TitleEn,
                    Subtitle = first.Subtitle,
                    Explanation = first.Explanation,
                    ExplanationEn = first.ExplanationEn,
                    Paths = group.SelectMany(item => item.Paths)
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    Bytes = group.Sum(item => item.Bytes),
                    LastModified = group.Max(item => item.LastModified),
                    CleanupTargets = targets,
                    Level = first.Level,
                    Section = first.Section,
                    Group = first.Group,
                    Icon = first.Icon,
                    ProjectRoot = first.ProjectRoot,
                    ReinstallHint = first.ReinstallHint,
                    GitState = first.GitState,
                };
            }
            ApplyDevModeRestriction(row);
            if (selected.Contains((row.Section, row.Id)) && row.CanSelect) row.IsSelected = true;
            combined.Add(row);
        }
        combined = combined.OrderByDescending(item => item.Bytes).ThenBy(item => item.Section)
            .ThenBy(item => item.Id, StringComparer.OrdinalIgnoreCase).ToList();
        _devSelection.Synchronize(combined);
        Replace(DevItems, combined);
    }

    private void RebuildLargeCollection()
    {
        EnsureVolumeContributionsSeeded();
        var combined = _volumeLargeResults.Values.SelectMany(list => list)
            .OrderByDescending(item => item.Bytes).ToList();
        if (!LargeFileItems.SequenceEqual(combined)) Replace(LargeFileItems, combined, AttachLargeFileItem);
    }

    private void RebuildOneDriveCollection()
    {
        EnsureVolumeContributionsSeeded();
        var combined = _volumeOneDriveResults.Values.SelectMany(list => list)
            .OrderByDescending(item => item.Bytes).ToList();
        Replace(OneDriveItems, combined, AttachOneDriveItem);
    }

    private void RebuildEverythingCollection()
    {
        EnsureVolumeContributionsSeeded();
        var combined = _volumeEverythingResults.Values.SelectMany(list => list)
            .OrderByDescending(item => item.Bytes).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();
        Replace(EverythingElseFolders, combined);
    }

    private void RebuildUninstallerCollection()
    {
        EnsureVolumeContributionsSeeded();
        var selectedApps = InstalledApps.Where(app => app.IsSelected).Select(app => app.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var appGroups = new Dictionary<string, List<InstalledAppItem>>(StringComparer.OrdinalIgnoreCase);
        foreach (var list in _volumeUninstallResults.Values)
            foreach (var app in list.Apps)
            {
                if (!appGroups.TryGetValue(app.Key, out var group)) appGroups[app.Key] = group = [];
                group.Add(app);
            }
        var apps = new List<InstalledAppItem>();
        foreach (var group in appGroups.Values)
        {
            InstalledAppItem row;
            if (group.Count == 1)
            {
                row = group[0];
            }
            else
            {
                var first = group[0];
                var leftoversByPath = new Dictionary<string, AppLeftoverItem>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in group)
                    foreach (var leftover in item.Leftovers)
                        if (!leftoversByPath.TryGetValue(leftover.Path, out var existing) || existing.Bytes < leftover.Bytes)
                            leftoversByPath[leftover.Path] = leftover;
                row = new InstalledAppItem
                {
                    Key = first.Key,
                    DisplayName = first.DisplayName,
                    Publisher = first.Publisher,
                    DisplayVersion = first.DisplayVersion,
                    InstallLocation = group.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.InstallLocation))?.InstallLocation,
                    UninstallString = group.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.UninstallString))?.UninstallString,
                    QuietUninstallString = group.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.QuietUninstallString))?.QuietUninstallString,
                    IsWindowsInstaller = group.Any(item => item.IsWindowsInstaller),
                    DisplayIcon = group.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.DisplayIcon))?.DisplayIcon,
                    IconBytes = group.FirstOrDefault(item => item.IconBytes is not null)?.IconBytes,
                    CanUninstall = group.Any(item => item.CanUninstall),
                    BlockReason = group.FirstOrDefault(item => item.CanUninstall)?.BlockReason ?? first.BlockReason,
                    AppBytes = group.Max(item => item.AppBytes),
                    Leftovers = leftoversByPath.Values.ToList(),
                };
            }
            if (selectedApps.Contains(row.Key)) row.IsSelected = true;
            apps.Add(row);
        }
        Replace(InstalledApps, apps.OrderByDescending(app => app.TotalBytes).ToList(), AttachUninstallSelection);

        var orphanSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var orphans = new List<OrphanLeftoverItem>();
        foreach (var list in _volumeUninstallResults.Values)
            foreach (var orphan in list.Orphans)
                if (orphanSeen.Add(orphan.FullPath)) orphans.Add(orphan);
        Replace(OrphanLeftovers, orphans.OrderByDescending(orphan => orphan.Bytes).ToList(), AttachUninstallSelection);

        var cliSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cli = new List<CliToolItem>();
        foreach (var list in _volumeUninstallResults.Values)
            foreach (var tool in list.CliTools)
                if (cliSeen.Add(tool.Path)) cli.Add(tool);
        Replace(CliTools, cli.OrderByDescending(tool => tool.Bytes).ToList(), AttachUninstallSelection);
    }

    private void ClearVolumeCategoryResults(string volumeKey, CleanCategory category)
    {
        switch (category)
        {
            case CleanCategory.AppCaches:
                _volumeCacheResults.Remove(volumeKey);
                RebuildCacheCollection();
                break;
            case CleanCategory.DevGlobalCaches:
                _volumeDevGlobalResults.Remove(volumeKey);
                RebuildDevCollection(CleanCategory.DevGlobalCaches);
                break;
            case CleanCategory.DevDeep:
                _volumeDevDeepResults.Remove(volumeKey);
                RebuildDevCollection(CleanCategory.DevDeep);
                break;
            case CleanCategory.DevTools:
                _volumeDevGlobalResults.Remove(volumeKey);
                _volumeDevDeepResults.Remove(volumeKey);
                RebuildDevCollection(CleanCategory.DevTools);
                break;
            case CleanCategory.LargeFiles:
                _volumeLargeResults.Remove(volumeKey);
                PublishLargeVolumeChange(volumeKey, RebuildLargeCollection);
                break;
            case CleanCategory.OneDrive:
                _volumeOneDriveResults.Remove(volumeKey);
                RebuildOneDriveCollection();
                break;
            case CleanCategory.Uninstaller:
                _volumeUninstallResults.Remove(volumeKey);
                RebuildUninstallerCollection();
                break;
            case CleanCategory.EverythingElse:
                _volumeEverythingResults.Remove(volumeKey);
                RebuildEverythingCollection();
                break;
            case CleanCategory.Optimization:
                ClearCategoryResults(category);
                break;
        }
    }

    private void ClearCategoryResults(CleanCategory category)
    {
        switch (category)
        {
            case CleanCategory.AppCaches:
                _volumeCacheResults.Clear();
                CacheItems.Clear();
                break;
            case CleanCategory.DevGlobalCaches:
                _volumeDevGlobalResults.Clear();
                ClearDevSectionResults(clearGlobal: true, clearDeep: false);
                break;
            case CleanCategory.DevDeep:
                _volumeDevDeepResults.Clear();
                ClearDevSectionResults(clearGlobal: false, clearDeep: true);
                break;
            case CleanCategory.DevTools:
                _volumeDevGlobalResults.Clear();
                _volumeDevDeepResults.Clear();
                ClearDevSectionResults(clearGlobal: true, clearDeep: true);
                break;
            case CleanCategory.LargeFiles:
                _volumeLargeResults.Clear();
                LargeFileItems.Clear();
                break;
            case CleanCategory.OneDrive:
                _volumeOneDriveResults.Clear();
                OneDriveItems.Clear();
                break;
            case CleanCategory.Uninstaller:
                _volumeUninstallResults.Clear();
                InstalledApps.Clear();
                OrphanLeftovers.Clear();
                CliTools.Clear();
                break;
            case CleanCategory.EverythingElse:
                _volumeEverythingResults.Clear();
                EverythingElseFolders.Clear();
                break;
            case CleanCategory.Optimization:
                ClearStartupItems();
                break;
        }
    }

    private static List<CacheItem> FilterCacheItems(List<CacheItem> items, ScopeVolume volume) =>
        items.Where(item => item.Paths.Count == 0
            || item.Paths.Any(path => volume.Scope.Roots.Any(root => PathScope.IsWithin(path, root)))).ToList();

    private static List<DevItem> FilterDevItems(List<DevItem> items, ScopeVolume volume) =>
        items.Where(item => item.Paths.Count == 0
            || item.Paths.Any(path => volume.Scope.Roots.Any(root => PathScope.IsWithin(path, root)))).ToList();

    private static List<LargeFileItem> FilterLargeItems(List<LargeFileItem> items, ScopeVolume volume) =>
        items.Where(item => item.FullPath.Length == 0
            || volume.Scope.Roots.Any(root => PathScope.IsWithin(item.FullPath, root))).ToList();

    private static List<OneDriveFileItem> FilterOneDriveItems(List<OneDriveFileItem> items, ScopeVolume volume) =>
        items.Where(item => item.FullPath.Length == 0
            || volume.Scope.Roots.Any(root => PathScope.IsWithin(item.FullPath, root))).ToList();

    private static List<EverythingElseFolder> FilterEverythingItems(List<EverythingElseFolder> items, ScopeVolume volume) =>
        items.Where(item => item.FullPath.Length == 0
            || volume.Scope.Roots.Any(root => PathScope.IsWithin(item.FullPath, root))).ToList();

    private static (List<InstalledAppItem> Apps, List<OrphanLeftoverItem> Orphans, List<CliToolItem> CliTools)
        FilterUninstallResult((List<InstalledAppItem> Apps, List<OrphanLeftoverItem> Orphans, List<CliToolItem> CliTools) result,
            ScopeVolume volume)
    {
        bool InScope(string? path) => string.IsNullOrEmpty(path)
            || volume.Scope.Roots.Any(root => PathScope.IsWithin(path, root));
        var orphans = result.Orphans.Where(orphan => InScope(orphan.FullPath)).ToList();
        var cli = result.CliTools.Where(tool => InScope(tool.Path)).ToList();
        return (result.Apps, orphans, cli);
    }

    private Action<T> StreamLive<T>(ObservableCollection<T> collection, ScanSlotRun slot, Action<T>? attach = null)
    {
        long lastTick = 0;
        var buffer = new List<T>();
        return item =>
        {
            List<T>? batch = null;
            lock (buffer)
            {
                buffer.Add(item);
                long now = Environment.TickCount64;
                if (now - lastTick >= 220)
                {
                    lastTick = now;
                    batch = [.. buffer];
                    buffer.Clear();
                }
            }
            if (batch is null) return;
            OnUi(() =>
            {
                if (!slot.Running || slot.Canceled || slot.Batch.IsStopped || slot.Finalized
                    || !_scopeSession.IsCurrent(slot.Context) || !SlotStampsCurrent(slot)) return;
                void Append()
                {
                    foreach (var entry in batch)
                    {
                        attach?.Invoke(entry);
                        collection.Add(entry);
                    }
                }
                if (slot.Category == CleanCategory.LargeFiles && slot.Volume is { } volume)
                    PublishLargeVolumeChange(volume.Key, Append);
                else Append();
                RefreshAllFilteredViews();
                NotifyTotals();
            });
        };
    }
}
