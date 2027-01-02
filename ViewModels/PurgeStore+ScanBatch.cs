using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    private sealed class ScanSlotRun
    {
        public ScanSlotRun(ScanBatch batch, CleanCategory category, ScanContext context, ScanVersionStamp stamp, bool saveScanCache)
        {
            Batch = batch;
            Category = category;
            Context = context;
            Stamp = stamp;
            SaveScanCache = saveScanCache;
        }

        public ScanBatch Batch { get; }
        public CleanCategory Category { get; }
        public ScanContext Context { get; }
        public ScanVersionStamp Stamp { get; }
        public bool SaveScanCache { get; }
        public volatile bool Running = true;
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
        public Dictionary<CleanCategory, ScanSlotRun> Slots { get; } = new();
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
            bool allowDuringHomeRequest, bool saveScanCache, bool announceCompletion)
        {
            Context = context;
            Categories = categories.Distinct().ToList();
            AllowDuringHomeRequest = allowDuringHomeRequest;
            SaveScanCache = saveScanCache;
            AnnounceCompletion = announceCompletion;
        }

        public ScanContext Context { get; }
        public List<CleanCategory> Categories { get; }
        public bool AllowDuringHomeRequest { get; set; }
        public bool SaveScanCache { get; set; }
        public bool AnnounceCompletion { get; set; }
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private ScanBatch? _scanBatch;
    private PendingScanRequest? _pendingScan;
    private int _homeCleanRequest;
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
    internal bool TestHasScanBatch => _scanBatch is not null;
    internal Task TestStartScanBatchAsync(params CleanCategory[] categories)
    {
        EnsureScanContext();
        return StartScanBatchAsync(_scopeSession.Current, categories);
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
            ScanVersionStamp cacheStamp, ScanVersionStamp devStamp, IReadOnlyList<CleanCategory> interrupted)
        {
            _store = store;
            Context = context;
            ModeRevision = modeRevision;
            CacheStamp = cacheStamp;
            DevStamp = devStamp;
            Interrupted = interrupted;
        }

        public ScanContext Context { get; }
        public long ModeRevision { get; }
        public ScanVersionStamp CacheStamp { get; }
        public ScanVersionStamp DevStamp { get; }
        public IReadOnlyList<CleanCategory> Interrupted { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _store.EndHomeCleanRequest();
            _ = _store.ResumeInterruptedScanAsync(Context, Interrupted);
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

    private PendingScanRequest EnqueuePendingScanLocked(ScanContext context, IReadOnlyList<CleanCategory> categories,
        bool allowDuringHomeRequest, bool saveScanCache, bool announceCompletion, out PendingScanRequest? replaced)
    {
        replaced = null;
        if (_pendingScan is { } existing && ReferenceEquals(existing.Context, context))
        {
            foreach (var category in categories)
                if (!existing.Categories.Contains(category)) existing.Categories.Add(category);
            existing.AllowDuringHomeRequest |= allowDuringHomeRequest;
            existing.SaveScanCache |= saveScanCache;
            existing.AnnounceCompletion |= announceCompletion;
            return existing;
        }
        replaced = _pendingScan;
        var request = new PendingScanRequest(context, categories, allowDuringHomeRequest, saveScanCache, announceCompletion);
        _pendingScan = request;
        return request;
    }

    private async Task StartScanBatchAsync(ScanContext context, IReadOnlyList<CleanCategory> categories,
        bool allowDuringHomeRequest = false, bool saveScanCache = true, bool announceCompletion = false)
    {
        var categoryList = categories.Distinct().ToList();
        if (categoryList.Count == 0) return;
        if (!allowDuringHomeRequest && Volatile.Read(ref _homeCleanRequest) != 0) return;
        if (IsCleaning || !HasActiveDrives || !_scopeSession.IsCurrent(context)) return;

        PendingScanRequest request;
        PendingScanRequest? discarded = null;
        object? pump = null;
        lock (_operationGate)
        {
            if (_writeOperationActive || IsCleaning || !HasActiveDrives || !_scopeSession.IsCurrent(context)) return;
            if (Volatile.Read(ref _exitRequested) != 0) return;
            if (!allowDuringHomeRequest && Volatile.Read(ref _homeCleanRequest) != 0) return;
            request = EnqueuePendingScanLocked(context, categoryList, allowDuringHomeRequest, saveScanCache, announceCompletion, out discarded);
            if (!_scanOperationActive)
            {
                _scanOperationActive = true;
                pump = new object();
                _activeScanPump = pump;
                _scanPumpIdle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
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
        _scanPumpIdle.TrySetResult(true);
        var leftover = _pendingScan;
        _pendingScan = null;
        return leftover;
    }

    private bool IsPendingScanAdmissible(PendingScanRequest request)
    {
        if (request.Categories.Count == 0) return false;
        if (IsScanning || IsCleaning || !HasActiveDrives || !_scopeSession.IsCurrent(request.Context)) return false;
        if (!request.AllowDuringHomeRequest && Volatile.Read(ref _homeCleanRequest) != 0) return false;
        return !IsWriteOperationActive;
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
                if (request.Categories.Contains(CleanCategory.LargeFiles) || DuplicateStatus == DuplicateCheckStatus.Running)
                    InvalidateDuplicateCheck(clearMarkers: true);
                await CancelAndWaitDuplicateCheckAsync();
                if (!IsPendingScanAdmissible(request))
                {
                    RemovePendingScan(request);
                    return;
                }

                var batch = new ScanBatch(request.Context, CancellationTokenSource.CreateLinkedTokenSource(request.Context.Token));
                bool superseded = false;
                bool started = await OnUiAsync(() =>
                {
                    List<CleanCategory> claimed;
                    lock (_operationGate)
                    {
                        if (!ReferenceEquals(_pendingScan, request))
                        {
                            superseded = true;
                            return false;
                        }
                        if (_scanBatch is not null || _writeOperationActive || IsScanning || IsCleaning
                            || !HasActiveDrives || !_scopeSession.IsCurrent(request.Context)
                            || (!request.AllowDuringHomeRequest && Volatile.Read(ref _homeCleanRequest) != 0))
                            return false;
                        if (DuplicateStatus == DuplicateCheckStatus.Running || HasExitingDuplicateCheck)
                            return false;
                        claimed = [.. request.Categories];
                        _pendingScan = null;
                    }
                    foreach (var category in claimed)
                    {
                        var stamp = BeginCleanScan(request.Context.Key, category);
                        batch.Slots[category] = new ScanSlotRun(batch, category, request.Context, stamp, request.SaveScanCache);
                        ClearCategoryResults(category);
                        SetSlotPhase(category, ScanPhase.Scanning);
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
                if (request.AnnounceCompletion && !batch.IsStopped)
                    await OnUiAsync(() =>
                    {
                        if (_scopeSession.IsCurrent(batch.Context) && !IsScanning && AllScanPhasesDone && _scanNotice == ScanNotice.None)
                            ManualScanCompleted?.Invoke();
                        return true;
                    });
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

    private async Task RunScanBatchAsync(ScanBatch batch)
    {
        try
        {
            var fast = new[] { CleanCategory.AppCaches, CleanCategory.DevGlobalCaches }
                .Where(batch.Slots.ContainsKey).ToList();
            if (fast.Count > 0)
                await Task.WhenAll(fast.Select(category => RunSlotAsync(batch, category)));
            foreach (var category in new[] { CleanCategory.DevDeep, CleanCategory.LargeFiles, CleanCategory.OneDrive,
                         CleanCategory.Uninstaller, CleanCategory.Optimization, CleanCategory.EverythingElse })
            {
                if (!batch.Slots.ContainsKey(category)) continue;
                if (batch.IsStopped) break;
                await RunSlotAsync(batch, category);
            }
        }
        finally
        {
            try
            {
                await OnUiAsync(() =>
                {
                    ClearInterruptedSlots(batch);
                    bool cleared;
                    lock (_operationGate)
                    {
                        cleared = ReferenceEquals(_scanBatch, batch);
                        if (cleared)
                        {
                            // Late requests share successful slots. Keep failed or interrupted slots queued.
                            if (!batch.IsStopped && _pendingScan is { } pending
                                && ReferenceEquals(pending.Context, batch.Context))
                                pending.Categories.RemoveAll(category => batch.Slots.ContainsKey(category)
                                    && GetSlotPhase(category) == ScanPhase.Done);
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

    private async Task RunSlotAsync(ScanBatch batch, CleanCategory category)
    {
        var slot = batch.Slots[category];
        var token = batch.Token;
        ScanPhase finalPhase = ScanPhase.NotScanned;
        try
        {
            token.ThrowIfCancellationRequested();
            switch (category)
            {
                case CleanCategory.AppCaches:
                {
#if PURGE_UX_TEST
                    var items = TestAppCachesScan is { } testAppCaches
                        ? await testAppCaches(batch.Context, token)
                        : await CacheScanner.ScanAsync(
#else
                    var items = await CacheScanner.ScanAsync(
#endif
                        StreamLive(CacheItems, slot, item =>
                        {
                            item.PropertyChanged += (_, e) =>
                            {
                                if (e.PropertyName == nameof(CacheItem.IsSelected)) NotifySelection();
                            };
                            ApplyCacheModeRestriction(item);
                        }),
                        batch.Context.Scope.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase), token, batch.Context.Scope.Roots);
                    var published = await PublishSlotSuccessAsync(batch, slot, () =>
                    {
                        Replace(CacheItems, items, item => item.PropertyChanged += (_, e) =>
                        {
                            if (e.PropertyName == nameof(CacheItem.IsSelected)) NotifySelection();
                        });
                        RefreshAutomaticCleanupEstimate();
                    });
                    finalPhase = published ? ScanPhase.Done : ScanPhase.NotScanned;
                    break;
                }
                case CleanCategory.DevGlobalCaches:
                {
#if PURGE_UX_TEST
                    var items = TestDevGlobalScan is { } testDevGlobal
                        ? await testDevGlobal(batch.Context, token)
                        : await DevScanner.ScanAsync(
#else
                    var items = await DevScanner.ScanAsync(
#endif
                        StreamLive(DevItems, slot, item => { _devSelection.Attach(item); ApplyDevModeRestriction(item); }),
                        batch.Context.Scope.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase), Settings.StaleProjectDays,
                        Settings.CustomProjectRoots.ToArray(), batch.Context.Scope.Roots, token, globalCachesOnly: true);
                    var published = await PublishSlotSuccessAsync(batch, slot, () =>
                    {
                        MergeDevSlotItems(items, global: true);
                        RefreshAutomaticCleanupEstimate();
                    });
                    finalPhase = published ? ScanPhase.Done : ScanPhase.NotScanned;
                    break;
                }
                case CleanCategory.DevDeep:
                {
#if PURGE_UX_TEST
                    var items = TestDevDeepScan is { } testDevDeep
                        ? await testDevDeep(batch.Context, token)
                        : await DevScanner.ScanDeepAsync(
#else
                    var items = await DevScanner.ScanDeepAsync(
#endif
                        null,
                        batch.Context.Scope.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase), Settings.StaleProjectDays,
                        Settings.CustomProjectRoots.ToArray(), batch.Context.Scope.Roots, token);
                    var published = await PublishSlotSuccessAsync(batch, slot, () =>
                    {
                        MergeDevSlotItems(items, global: false);
                        RefreshAutomaticCleanupEstimate();
                    });
                    finalPhase = published ? ScanPhase.Done : ScanPhase.NotScanned;
                    break;
                }
                case CleanCategory.LargeFiles:
                {
                    var stream = StreamLive(LargeFileItems, slot, item => item.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName == nameof(LargeFileItem.IsSelected)) NotifyLargeSelection();
                    });
#if PURGE_UX_TEST
                    var items = TestLargeFilesScan is { } testLarge
                        ? await testLarge(stream, batch.Context, token)
                        : await LargeFileScanner.ScanAsync(stream, batch.Context.Scope.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase),
                            batch.Context.Scope.Roots, token);
#else
                    var items = await LargeFileScanner.ScanAsync(stream,
                        batch.Context.Scope.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase), batch.Context.Scope.Roots, token);
#endif
                    var published = await PublishSlotSuccessAsync(batch, slot, () =>
                    {
                        Replace(LargeFileItems, items, item => item.PropertyChanged += (_, e) =>
                        {
                            if (e.PropertyName == nameof(LargeFileItem.IsSelected)) NotifyLargeSelection();
                        });
                    });
                    finalPhase = published ? ScanPhase.Done : ScanPhase.NotScanned;
                    break;
                }
                case CleanCategory.OneDrive:
                {
#if PURGE_UX_TEST
                    var items = TestOneDriveScan is { } testOneDrive
                        ? await testOneDrive(batch.Context, token)
                        : await OneDriveScanner.ScanAsync(
#else
                    var items = await OneDriveScanner.ScanAsync(
#endif
                        batch.Context.Scope.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase), batch.Context.Scope.Roots, token);
                    var published = await PublishSlotSuccessAsync(batch, slot, () =>
                    {
                        Replace(OneDriveItems, items, item => item.PropertyChanged += (_, e) =>
                        {
                            if (e.PropertyName is nameof(OneDriveFileItem.IsSelected) or nameof(OneDriveFileItem.SyncState))
                                NotifyOneDriveSelection();
                        });
                    });
                    finalPhase = published ? ScanPhase.Done : ScanPhase.NotScanned;
                    break;
                }
                case CleanCategory.Uninstaller:
                {
                    var excluded = batch.Context.Scope.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var allDrives = batch.Context.Key == DriveVolumeItem.AllDrivesKey;
#if PURGE_UX_TEST
                    var result = TestUninstallScan is { } testUninstall
                        ? await testUninstall(batch.Context, token)
                        : await UninstallScanner.ScanAllAsync(excluded, token, batch.Context.Scope.Roots, allDrives);
#else
                    var result = await UninstallScanner.ScanAllAsync(excluded, token, batch.Context.Scope.Roots, allDrives);
#endif
                    var published = await PublishSlotSuccessAsync(batch, slot, () =>
                    {
                        Replace(InstalledApps, result.Apps, item => item.PropertyChanged += (_, _) => NotifyUninstallSelection());
                        Replace(OrphanLeftovers, result.Orphans, item => item.PropertyChanged += (_, _) => NotifyUninstallSelection());
                        Replace(CliTools, result.CliTools, item => item.PropertyChanged += (_, _) => NotifyUninstallSelection());
                    });
                    finalPhase = published ? ScanPhase.Done : ScanPhase.NotScanned;
                    break;
                }
                case CleanCategory.Optimization:
                {
#if PURGE_UX_TEST
                    var items = TestOptimizationScan is { } testOptimization
                        ? await testOptimization(batch.Context, token)
                        : await StartupManagerService.ScanAsync(token);
#else
                    var items = await StartupManagerService.ScanAsync(token);
#endif
                    var published = await PublishSlotSuccessAsync(batch, slot, () =>
                    {
                        Replace(StartupItems, items, item => item.PropertyChanged += OnStartupItemPropertyChanged);
                        ApplyOptimizationFilter();
                        NotifyOptimizationChanged();
                    });
                    finalPhase = published ? ScanPhase.Done : ScanPhase.NotScanned;
                    break;
                }
                case CleanCategory.EverythingElse:
                {
#if PURGE_UX_TEST
                    var items = TestEverythingElseScan is { } testEverythingElse
                        ? await testEverythingElse(batch.Context, token)
                        : await EverythingElseScanner.MeasureAsync(batch.Context.Scope, token);
#else
                    var items = await EverythingElseScanner.MeasureAsync(batch.Context.Scope, token);
#endif
                    var published = await PublishSlotSuccessAsync(batch, slot, () => Replace(EverythingElseFolders, items));
                    finalPhase = published ? ScanPhase.Done : ScanPhase.NotScanned;
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.LogCrash($"Scan: {category}", ex);
            finalPhase = ScanPhase.Failed;
        }
        finally
        {
            if (finalPhase != ScanPhase.Done)
            {
                await OnUiAsync(() =>
                {
                    slot.Running = false;
                    if (!_scopeSession.IsCurrent(batch.Context) || !IsCurrentCleanScan(slot.Stamp)) return true;
                    PublishCleanScan(slot.Stamp, complete: false, cleanable: false);
                    SetSlotPhase(category, finalPhase);
                    ClearCategoryResults(category);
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
        }
    }

    private async Task<bool> PublishSlotSuccessAsync(ScanBatch batch, ScanSlotRun slot, Action apply)
    {
        return await OnUiAsync(() =>
        {
            if (!slot.Running || batch.IsStopped || !_scopeSession.IsCurrent(batch.Context) || !IsCurrentCleanScan(slot.Stamp))
                return false;
            slot.Running = false;
            apply();
            PublishCleanScan(slot.Stamp, complete: true, cleanable: IsCleanableCategory(slot.Category));
            SetSlotPhase(slot.Category, ScanPhase.Done);
            LastScan = DateTime.Now;
            SaveScopeSnapshot();
            if (slot.SaveScanCache) SaveScanCache();
            RefreshAllFilteredViews();
            NotifyTotals();
            NotifyScanState();
            return true;
        });
    }

    private void ClearInterruptedSlots(ScanBatch batch)
    {
        foreach (var slot in batch.Slots.Values)
        {
            if (GetSlotPhase(slot.Category) == ScanPhase.Done) continue;
            slot.Running = false;
            if (!_scopeSession.IsCurrent(batch.Context) || !IsCurrentCleanScan(slot.Stamp)) continue;
            PublishCleanScan(slot.Stamp, complete: false, cleanable: false);
            if (GetSlotPhase(slot.Category) == ScanPhase.Scanning)
                SetSlotPhase(slot.Category, ScanPhase.NotScanned);
            ClearCategoryResults(slot.Category);
        }
    }

    private ScanBatch? CancelActiveScanBatch()
    {
        var batch = _scanBatch;
        if (batch is null) return null;
        batch.RequestStop();
        return batch;
    }

    internal async Task<HomeCleanLease?> AcquireHomeCleanAsync()
    {
        if (IsCleaning || ActiveClean is not null || IsWriteOperationActive || !HasActiveDrives) return null;
        if (!HasValidScanContext) return null;
        if (!CanAutoCleanSafeItems || !HasAutomaticCleanupCandidates) return null;
        var context = CurrentScanContext;
        var modeRevision = ModeRevision;
        if (!TryGetCurrentCleanStamp(CleanCategory.AppCaches, out var cacheStamp)
            || !TryGetCurrentCleanStamp(CleanCategory.DevGlobalCaches, out var devStamp)) return null;
        bool StillCurrent() => _scopeSession.IsCurrent(context) && ModeRevision == modeRevision
            && IsCurrentCleanScan(cacheStamp) && IsCurrentCleanScan(devStamp);

        if (Interlocked.CompareExchange(ref _homeCleanRequest, 1, 0) != 0) return null;
        var interrupted = new List<CleanCategory>();
        try
        {
            OnPropertyChanged(nameof(CanSwitchMode));
            await CancelAndWaitDuplicateCheckAsync();
            if (!StillCurrent())
            {
                EndHomeCleanRequest();
                return null;
            }
            var batch = _scanBatch;
            if (batch is not null)
            {
                batch.RequestStop();
                try { await batch.Runner; } catch { }
                foreach (var slot in batch.Slots.Values)
                    if (GetSlotPhase(slot.Category) != ScanPhase.Done) interrupted.Add(slot.Category);
                await OnUiAsync(() => { ClearInterruptedSlots(batch); return true; });
            }
            await WaitForScanPumpIdleAsync();
            if (!StillCurrent() || !CanAutoCleanSafeItems || !HasAutomaticCleanupCandidates)
            {
                EndHomeCleanRequest();
                await ResumeInterruptedScanAsync(context, interrupted);
                return null;
            }
            return new HomeCleanLease(this, context, modeRevision, cacheStamp, devStamp, interrupted);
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

    private async Task ResumeInterruptedScanAsync(ScanContext context, IReadOnlyList<CleanCategory> interrupted)
    {
        if (interrupted.Count == 0) return;
        if (!_scopeSession.IsCurrent(context)) return;
        if (IsCleaning || !HasActiveDrives) return;
        if (Volatile.Read(ref _homeCleanRequest) != 0) return;
        var pending = interrupted.Where(category => GetSlotPhase(category) != ScanPhase.Done).ToList();
        if (pending.Count == 0) return;
        await StartScanBatchAsync(context, pending, allowDuringHomeRequest: false);
    }
}
