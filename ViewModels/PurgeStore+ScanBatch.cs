using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    private sealed class ScanSlotRun
    {
        public ScanSlotRun(CleanCategory category, ScanContext context, ScanVersionStamp stamp, bool saveScanCache)
        {
            Category = category;
            Context = context;
            Stamp = stamp;
            SaveScanCache = saveScanCache;
        }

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
        }

        public ScanContext Context { get; }
        public CancellationTokenSource Cancellation { get; }
        public Dictionary<CleanCategory, ScanSlotRun> Slots { get; } = new();
        public TaskCompletionSource<bool> IdleSignal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool Stopped;
        public Task Runner = Task.CompletedTask;
    }

    private ScanBatch? _scanBatch;
    private int _homeCleanRequest;
#if PURGE_UX_TEST
    internal Func<ScanContext, CancellationToken, Task<List<CacheItem>>>? TestAppCachesScan { get; set; }
    internal Func<ScanContext, CancellationToken, Task<List<DevItem>>>? TestDevGlobalScan { get; set; }
    internal Func<ScanContext, CancellationToken, Task<List<DevItem>>>? TestDevDeepScan { get; set; }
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

    private async Task StartScanBatchAsync(ScanContext context, IReadOnlyList<CleanCategory> categories,
        bool allowDuringHomeRequest = false, bool saveScanCache = true)
    {
        if (!allowDuringHomeRequest && Volatile.Read(ref _homeCleanRequest) != 0) return;
        if (IsScanning || IsCleaning || !HasActiveDrives) return;
        if (categories.Count == 0) return;
        var batch = new ScanBatch(context, CancellationTokenSource.CreateLinkedTokenSource(context.Token));
        var started = await OnUiAsync(() =>
        {
            if (!_scopeSession.IsCurrent(context) || _scanBatch is not null) return false;
            if (DuplicateStatus == DuplicateCheckStatus.Running || categories.Contains(CleanCategory.LargeFiles))
                InvalidateDuplicateCheck(clearMarkers: true);
            foreach (var category in categories)
            {
                var stamp = BeginCleanScan(context.Key, category);
                batch.Slots[category] = new ScanSlotRun(category, context, stamp, saveScanCache);
                ClearCategoryResults(category);
                SetSlotPhase(category, ScanPhase.Scanning);
            }
            _scopeCache.Remove(context.Key);
            _safeEstimate = null;
            SetScanNotice(ScanNotice.None);
            ScanLabel = ScanLabelFor(categories[0]);
            _scanBatch = batch;
            _scanBatchIdle = batch.IdleSignal;
            NotifyScanState();
            return true;
        });
        if (!started)
        {
            batch.Cancellation.Dispose();
            return;
        }
        batch.Runner = RunScanBatchAsync(batch);
        await batch.Runner;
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
                if (batch.Stopped || batch.Cancellation.IsCancellationRequested) break;
                await RunSlotAsync(batch, category);
            }
        }
        finally
        {
            await OnUiAsync(() =>
            {
                ClearInterruptedSlots(batch);
                if (ReferenceEquals(_scanBatch, batch))
                {
                    _scanBatch = null;
                    ScanLabel = "";
                }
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
    }

    private async Task RunSlotAsync(ScanBatch batch, CleanCategory category)
    {
        var slot = batch.Slots[category];
        var token = batch.Cancellation.Token;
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
                    var items = await LargeFileScanner.ScanAsync(
                        StreamLive(LargeFileItems, slot, item => item.PropertyChanged += (_, e) =>
                        {
                            if (e.PropertyName == nameof(LargeFileItem.IsSelected)) NotifyLargeSelection();
                        }),
                        batch.Context.Scope.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase), batch.Context.Scope.Roots, token);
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
                    var items = await OneDriveScanner.ScanAsync(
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
                    var result = await UninstallScanner.ScanAllAsync(
                        batch.Context.Scope.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase), token,
                        batch.Context.Scope.Roots, batch.Context.Key == DriveVolumeItem.AllDrivesKey);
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
                    var items = await StartupManagerService.ScanAsync(token);
                    var published = await PublishSlotSuccessAsync(batch, slot, () =>
                    {
                        Replace(StartupItems, items, item => item.PropertyChanged += (_, _) => NotifyOptimizationChanged());
                        ApplyOptimizationFilter();
                        NotifyOptimizationChanged();
                    });
                    finalPhase = published ? ScanPhase.Done : ScanPhase.NotScanned;
                    break;
                }
                case CleanCategory.EverythingElse:
                {
                    var items = await EverythingElseScanner.MeasureAsync(batch.Context.Scope, token);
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
                    if (finalPhase == ScanPhase.Failed)
                    {
                        ClearCategoryResults(category);
                        SetScanNotice(ScanNotice.Incomplete);
                    }
                    RefreshAllFilteredViews();
                    NotifyTotals();
                    NotifyScanState();
                    return true;
                });
            }
        }
    }

    private async Task<bool> PublishSlotSuccessAsync(ScanBatch batch, ScanSlotRun slot, Action apply)
    {
        return await OnUiAsync(() =>
        {
            if (!slot.Running || !_scopeSession.IsCurrent(batch.Context) || !IsCurrentCleanScan(slot.Stamp)) return false;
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
            if (GetSlotPhase(slot.Category) != ScanPhase.Scanning) continue;
            slot.Running = false;
            if (!_scopeSession.IsCurrent(batch.Context) || !IsCurrentCleanScan(slot.Stamp)) continue;
            PublishCleanScan(slot.Stamp, complete: false, cleanable: false);
            SetSlotPhase(slot.Category, ScanPhase.NotScanned);
            ClearCategoryResults(slot.Category);
        }
    }

    private ScanBatch? CancelActiveScanBatch()
    {
        var batch = _scanBatch;
        if (batch is null) return null;
        batch.Stopped = true;
        try { batch.Cancellation.Cancel(); } catch (ObjectDisposedException) { }
        return batch;
    }

    internal async Task<HomeCleanLease?> AcquireHomeCleanAsync()
    {
        if (IsCleaning || ActiveClean is not null || !HasActiveDrives) return null;
        if (!HasValidScanContext) return null;
        if (!CanAutoCleanSafeItems || !HasAutomaticCleanupCandidates) return null;
        if (Interlocked.CompareExchange(ref _homeCleanRequest, 1, 0) != 0) return null;
        OnPropertyChanged(nameof(CanSwitchMode));
        await CancelAndWaitDuplicateCheckAsync();
        var context = _scopeSession.Current;
        var modeRevision = ModeRevision;
        var interrupted = new List<CleanCategory>();
        try
        {
            if (!TryGetCurrentCleanStamp(CleanCategory.AppCaches, out var cacheStamp)
                || !TryGetCurrentCleanStamp(CleanCategory.DevGlobalCaches, out var devStamp))
            {
                EndHomeCleanRequest();
                return null;
            }
            var batch = _scanBatch;
            if (batch is not null)
            {
                batch.Stopped = true;
                try { batch.Cancellation.Cancel(); } catch (ObjectDisposedException) { }
                try { await batch.Runner; } catch { }
                foreach (var slot in batch.Slots.Values)
                    if (GetSlotPhase(slot.Category) != ScanPhase.Done) interrupted.Add(slot.Category);
                await OnUiAsync(() => { ClearInterruptedSlots(batch); return true; });
            }
            if (!_scopeSession.IsCurrent(context) || ModeRevision != modeRevision
                || !IsCurrentCleanScan(cacheStamp) || !IsCurrentCleanScan(devStamp)
                || !CanAutoCleanSafeItems || !HasAutomaticCleanupCandidates)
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
        if (IsScanning || IsCleaning || !HasActiveDrives) return;
        if (Volatile.Read(ref _homeCleanRequest) != 0) return;
        var pending = interrupted.Where(category => GetSlotPhase(category) != ScanPhase.Done).ToList();
        if (pending.Count == 0) return;
        await StartScanBatchAsync(context, pending, allowDuringHomeRequest: false);
    }
}
