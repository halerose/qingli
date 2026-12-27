using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    [ObservableProperty] public partial CleanOutcome? LastCleanOutcome { get; set; }
    [ObservableProperty] public partial bool ShowCelebration { get; set; }
    [ObservableProperty] public partial CleanProgress? ActiveClean { get; internal set; }
    private bool CanRunClean => CanRunCleanCore && Volatile.Read(ref _homeCleanRequest) == 0;
    private bool CanRunCleanCore => !IsScanning && !IsCleaning && ActiveClean is null && HasActiveDrives
        && !IsWriteOperationActive && !IsScanOperationActive;

#if PURGE_UX_TEST
    internal Func<RunningAppDetector.Snapshot, Task>? TestCloseApps { get; set; }
#endif
    public async Task<bool> WaitForCleaningAppsAsync(RunningAppDetector.Snapshot apps,
        ScanContext expectedContext, long expectedModeRevision)
    {
        var run = new CleanProgress(0);
        if (!TryReserveWriteOperation()) return false;
        using var ownership = EnterWriteOwnership();
        try
        {
            run.SetStage(CleanStage.WaitingForApps);
            ActiveClean = run;
            IsCleaning = true;
            NotifyScope();
            using var duplicateSuspension = SuspendDuplicateCheck();
            await CancelAndWaitDuplicateCheckAsync();
            if (!IsWriteOperationConditionValid(expectedContext, expectedModeRevision)) return false;
#if PURGE_UX_TEST
            if (TestCloseApps is { } close) await close(apps);
            else
#endif
                await RunningAppDetector.CloseGracefullyAsync(apps);
            return true;
        }
        finally
        {
            ReleaseWriteOperationState(run);
        }
    }

    public Task<CleanOutcome?> CleanSelectedAsync()
    {
        if (Mode == CleanupMode.Safe) return Task.FromResult<CleanOutcome?>(null);
        var selected = CacheItems.Where(i => i.IsSelected && i.CanSelect).ToList();
        return RunCleanAsync(selected, [], "manual", origin: CleanupOrigin.InteractiveAppCaches,
            targetsStillValid: () => SameItems(CacheItems.Where(i => i.IsSelected && i.CanSelect), selected));
    }

    internal async Task<FileDeleter.TemporaryCleanupPlan?> PreviewTemporaryAsync(CacheItem item, ScanContext context,
        CancellationToken token)
    {
        if (!CanRunClean || !ReferenceEquals(CurrentScanContext, context)) return null;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
        var progress = new CleanProgress(0);
        progress.SetStage(CleanStage.CheckingTemporary);
        ActiveClean = progress;
        try { return await FileDeleter.PlanTemporaryAsync(item, context.Scope, cancellation.Token); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return null; }
        finally { if (ReferenceEquals(ActiveClean, progress)) ActiveClean = null; }
    }

    internal Task<CleanOutcome?> CleanSelectedAsync(FileDeleter.TemporaryCleanupPlan temporary, ScanContext context)
    {
        if (Mode == CleanupMode.Safe) return Task.FromResult<CleanOutcome?>(null);
        var selected = CacheItems.Where(i => i.IsSelected && i.CanSelect).ToList();
        if (!ReferenceEquals(CurrentScanContext, context) || context.Token.IsCancellationRequested ||
            !selected.Contains(temporary.Item)) return Task.FromResult<CleanOutcome?>(null);
        return RunCleanAsync(selected, [], "manual", temporary: temporary,
            origin: CleanupOrigin.InteractiveAppCaches, requiredContext: context,
            targetsStillValid: () => SameItems(CacheItems.Where(i => i.IsSelected && i.CanSelect), selected));
    }

    public async Task<CleanOutcome?> CleanSafeItemsAsync()
    {
        if (Mode == CleanupMode.Safe) return null;
        if (!CanAutoCleanSafeItems) return null;
        using var lease = await AcquireHomeCleanAsync();
        if (lease is null) return null;
        var caches = CacheItems.Where(i => AutomaticCleanupPolicy.Includes(i.Entry)).ToList();
        var paths = AutomaticCleanupDevPaths();
        if (caches.Count + paths.Count == 0) return null;
        return await RunCleanAsync(caches, paths, "safe", origin: CleanupOrigin.InteractiveCleanHome, homeRequestHeld: true,
            requiredContext: lease.Context,
            targetsStillValid: () => ModeRevision == lease.ModeRevision && IsCurrentCleanScan(lease.CacheStamp) && IsCurrentCleanScan(lease.DevStamp)
                && AutomaticCleanupTargetsMatch(caches, paths));
    }

    public Task<CleanOutcome?> CleanSafeToRecycleBinAsync(CleanupOrigin origin)
    {
        if (!CleanupEntryPointPolicy.IsRecycleOnly(origin)) return Task.FromResult<CleanOutcome?>(null);
        if (!CanRunClean || !CanAutoCleanSafeItems) return Task.FromResult<CleanOutcome?>(null);
        var caches = CacheItems.Where(i => AutomaticCleanupPolicy.Includes(i.Entry)).ToList();
        var paths = AutomaticCleanupDevPaths();
        if (caches.Count + paths.Count == 0) return Task.FromResult<CleanOutcome?>(null);
        return RunCleanAsync(caches, paths, origin == CleanupOrigin.ScheduledClean ? "scheduled" : "safe", origin: origin,
            targetsStillValid: () => AutomaticCleanupTargetsMatch(caches, paths));
    }

    public Task<CleanOutcome?> CleanSelectedDevAsync()
    {
        if (Mode == CleanupMode.Safe) return Task.FromResult<CleanOutcome?>(null);
        if (!IsDevFilterComplete) return Task.FromResult<CleanOutcome?>(null);
        var selected = SelectedDevItems.ToList();
        if (selected.Count == 0) return Task.FromResult<CleanOutcome?>(null);
        var worktrees = selected.Where(i => i.Section == DevSectionKind.OrphanWorktree)
            .SelectMany(i => i.Paths).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return RunCleanAsync([], selected.SelectMany(i => i.Paths.Select(path => (i.Title, path))).ToList(),
            "manual", gitWorktrees: worktrees, origin: CleanupOrigin.InteractiveDevTools,
            targetsStillValid: () => IsDevFilterComplete && SameItems(SelectedDevItems, selected));
    }

    public Task<CleanOutcome?> CleanSelectedLargeFilesAsync()
    {
        if (IsDuplicateCheckRunning || LargePhase != ScanPhase.Done) return Task.FromResult<CleanOutcome?>(null);
        DuplicateAndAiScanner.NormalizeDuplicateGroups(LargeFileItems);
        var selected = LargeFileItems.Where(i => i.IsSelected).ToList();
        var duplicateKeepers = DuplicateFileVerifier.ResolveKeepers(
            LargeFileItems.Select(i => (i.FullPath, i.DuplicateGroupId, i.IsSelected)));
        return RunCleanAsync([], selected.Select(i => (i.Name, i.FullPath)).ToList(), "manual",
            duplicateKeepers, origin: CleanupOrigin.InteractiveCleanHome,
            targetsStillValid: () => LargePhase == ScanPhase.Done
                && SameItems(LargeFileItems.Where(i => i.IsSelected), selected));
    }

    public Task<CleanOutcome?> CleanSelectedUninstallAsync()
    {
        var subTab = UninstallSubTab;
        var targets = UninstallCleanupTargets(subTab);
        return RunCleanAsync([], targets, "manual", origin: CleanupOrigin.InteractiveCleanHome,
            targetsStillValid: () => UninstallSubTab == subTab && UninstallCleanupTargets(subTab).SequenceEqual(targets));
    }

    private List<(string Title, string Path)> UninstallCleanupTargets(UninstallerSubTab subTab)
    {
        var targets = new List<(string, string)>();
        if (subTab == UninstallerSubTab.InstalledApps)
            targets.AddRange(InstalledApps.Where(i => i.IsSelected).SelectMany(i => i.Leftovers
                .Where(l => l.IsExactMatch).Select(l => (i.DisplayName, l.Path))));
        else if (subTab == UninstallerSubTab.Leftovers)
            targets.AddRange(OrphanLeftovers.Where(i => i.IsSelected).Select(i => (i.FolderName, i.FullPath)));
        else targets.AddRange(CliTools.Where(i => i.IsSelected).Select(i => (i.Name, i.Path)));
        return targets;
    }

    private List<(string Title, string Path)> AutomaticCleanupDevPaths() =>
        DevItems.Where(i => i.IsInAutomaticCleanup)
            .SelectMany(i => i.Paths.Select(path => (i.Title, path))).ToList();

    private bool AutomaticCleanupTargetsMatch(List<CacheItem> caches, List<(string Title, string Path)> paths) =>
        SameItems(CacheItems.Where(i => AutomaticCleanupPolicy.Includes(i.Entry)), caches)
        && SamePairs(AutomaticCleanupDevPaths(), paths);

    private static bool SameItems<T>(IEnumerable<T> current, IReadOnlyCollection<T> expected) where T : class
    {
        var list = current.ToList();
        if (list.Count != expected.Count) return false;
        var set = new HashSet<T>(expected, ReferenceEqualityComparer.Instance);
        return list.All(set.Contains);
    }

    private static bool SamePairs(IReadOnlyList<(string Title, string Path)> current, IReadOnlyList<(string Title, string Path)> expected)
    {
        if (current.Count != expected.Count) return false;
        static string Key((string Title, string Path) pair) => pair.Title + "\0" + pair.Path.ToUpperInvariant();
        var set = new HashSet<string>(expected.Select(Key), StringComparer.Ordinal);
        return current.All(pair => set.Contains(Key(pair)));
    }

    private async Task<CleanOutcome?> RunCleanAsync(List<CacheItem> caches, List<(string Title, string Path)> paths,
        string trigger, IReadOnlyDictionary<string, string>? duplicateKeepers = null,
        IReadOnlySet<string>? gitWorktrees = null, FileDeleter.TemporaryCleanupPlan? temporary = null,
        CleanupOrigin origin = CleanupOrigin.InteractiveCleanHome, bool homeRequestHeld = false,
        Func<bool>? targetsStillValid = null, ScanContext? requiredContext = null)
    {
        if (caches.Count + paths.Count == 0) return null;
        bool recycleOnly = CleanupEntryPointPolicy.IsRecycleOnly(origin);
        if (!(homeRequestHeld ? CanRunCleanCore : CanRunClean)) return null;
        if ((trigger == "safe" || recycleOnly) && !CanAutoCleanSafeItems) return null;
        var run = new CleanProgress(0);
        var targetPaths = new List<string>();
        foreach (var item in caches)
        {
            targetPaths.AddRange(item.Paths);
            if (item.CleanupTargets is { } targets)
                targetPaths.AddRange(targets.Select(target => target.Path));
        }
        targetPaths.AddRange(paths.Select(pair => pair.Path));
        if (temporary is not null)
            targetPaths.AddRange(temporary.Targets.Select(target => target.Path));
        if (!TryReserveWriteOperation(homeRequestHeld, targetPaths)) return null;
        IDisposable? writeOwnership = EnterWriteOwnership();

        bool cleaningReleased = false;
        bool releasedNotified = false;
        try
        {
            if (requiredContext is { } required
                && (!ReferenceEquals(_scopeSession.Current, required) || required.Token.IsCancellationRequested))
                return null;
            EnsureScanContext();
            var scope = CreateScope();
            var context = _scopeSession.Current;
            var modeRevision = ModeRevision;
            var mode = Mode;

            // Mark the store busy before the first await: a second clean,
            // uninstall, maintenance or scan can never enter while the
            // duplicate-check thread is still exiting.
            ActiveClean = run;
            _isRefreshingAfterClean = true;
            IsCleaning = true;
            NotifyScope();

            using var duplicateSuspension = SuspendDuplicateCheck();
            await CancelAndWaitDuplicateCheckAsync();
            if (!IsWriteOperationConditionValid(context, modeRevision, homeRequestHeld)
                || Mode != mode
                || ((trigger == "safe" || recycleOnly) && !CanAutoCleanSafeItems)
                || !(targetsStillValid?.Invoke() ?? true))
                return null;
            try { await WaitForWriteLeasesDrainedAsync(context.Token); }
            catch (OperationCanceledException) { return null; }
            if (!IsWriteOperationConditionValid(context, modeRevision, homeRequestHeld)
                || Mode != mode
                || ((trigger == "safe" || recycleOnly) && !CanAutoCleanSafeItems)
                || !(targetsStillValid?.Invoke() ?? true))
                return null;

            var selectedLargePaths = LargeFileItems.Where(i => i.IsSelected)
                .Select(i => i.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            duplicateSuspension.Dispose();
            CleanOutcome outcome;
            IReadOnlyList<VolumeSpaceDelta> volumes = [];
            try
            {
                // Every recycle cleanup route goes through the fail-closed
                // CarefulRecycleAdapter; there is no SHFileOperation fallback.
                var plan = await FileDeleter.PlanAsync(caches, paths, scope, context.Token,
                    automatic: trigger == "safe" || recycleOnly, temporary: temporary, carefulRecycle: true);
                VolumeSpaceSession? volumeSession = null;
                try { volumeSession = VolumeSpaceSampler.Begin(plan.Targets.Select(t => t.Path)); }
                catch { }
                try
                {
                    outcome = await FileDeleter.ExecutePlanAsync(plan, scope, run, duplicateKeepers, gitWorktrees, context.Token);
                }
                finally
                {
                    try { volumes = volumeSession?.Complete() ?? []; }
                    catch { volumes = []; }
                }
                var cleanedVolumes = CleanResultCta.BindResultVolumes(volumes, outcome.ExecutionVolumes);
                outcome = outcome with
                {
                    Action = CleanAction.RecycleBin,
                    MovedEstimatedBytes = outcome.FreedBytes,
                    Volumes = volumes,
                    CleanedVolumes = cleanedVolumes,
                    Cancelled = context.Token.IsCancellationRequested,
                };
                run.SetStage(CleanStage.Refreshing);
                RecordOutcome(outcome, trigger, showCelebration: false, refreshDisk: false);
                if (!context.Token.IsCancellationRequested) ClearSelections();
                var movedPaths = outcome.MovedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (ModeRevision == modeRevision)
                {
                    foreach (var item in LargeFileItems.Where(i => selectedLargePaths.Contains(i.FullPath)
                        && !movedPaths.Contains(i.FullPath) && (File.Exists(i.FullPath) || Directory.Exists(i.FullPath))))
                        item.IsSelected = true;
                }
            }
            catch (OperationCanceledException) when (context.Token.IsCancellationRequested)
            {
                return null;
            }

            // The refresh lock is already held, so clearing IsCleaning can notify
            // synchronous listeners without opening a window for a mode switch.
            // The write gate is released before the refresh scans, which stay
            // blocked from any new clean by ActiveClean and the refresh lock.
            cleaningReleased = true;
            writeOwnership?.Dispose();
            writeOwnership = null;
            ReleaseWriteOperation();
            IsCleaning = false;
            CleaningLabel = "";
            NotifyScope();
            releasedNotified = true;
            run.SetStage(CleanStage.Refreshing);
            await RefreshAfterCleanAsync(context, caches, paths, outcome, homeRequestHeld);
            if (CleanAccounting.HasMovement(outcome) || outcome.FreedBytes > 0 || outcome.Failures.Count > 0 || outcome.SkippedCount > 0)
                ShowCelebration = true;
            return outcome;
        }
        finally
        {
            writeOwnership?.Dispose();
            ReleaseWriteOperationState(run, cleaningReleased, releasedNotified);
        }
    }

    private static void NotifySafely(Action action)
    {
        try { action(); }
        catch (Exception) { }
    }

    private void ReleaseCleanState(CleanProgress? run, bool cleaningReleased, bool releasedNotified,
        bool optimizationChanged = false)
    {
        NotifySafely(() => { if (IsCleaning) IsCleaning = false; });
        NotifySafely(() => { if (CleaningLabel.Length > 0) CleaningLabel = ""; });
        if (!cleaningReleased || !releasedNotified) NotifySafely(NotifyScope);
        _isRefreshingAfterClean = false;
        if (run is not null && ReferenceEquals(ActiveClean, run)) NotifySafely(() => ActiveClean = null);
        if (optimizationChanged) NotifySafely(NotifyOptimizationChanged);
    }

    private void ReleaseWriteOperationState(CleanProgress? run, bool cleaningReleased = false,
        bool releasedNotified = false, bool optimizationChanged = false)
    {
        try
        {
            ReleaseCleanState(run, cleaningReleased, releasedNotified, optimizationChanged);
        }
        finally
        {
            ReleaseWriteOperation();
        }
    }

    private async Task RefreshAfterCleanAsync(ScanContext context, List<CacheItem> caches,
        List<(string Title, string Path)> paths, CleanOutcome outcome, bool allowDuringHomeRequest = false)
    {
        bool diskRefreshed = false;
        bool cacheSaveDeferred = false;
        try
        {
            if (!_scopeSession.IsCurrent(context)) return;
            if (caches.Count > 0)
            {
                cacheSaveDeferred = paths.Count == 0;
                await ScanAppCachesAsync(saveScanCache: !cacheSaveDeferred, allowDuringHomeRequest);
            }
            if (paths.Count > 0)
            {
                var affectedDev = DevItems.Where(d => d.Paths.Any(dp => paths.Any(p =>
                    string.Equals(p.Path, dp, StringComparison.OrdinalIgnoreCase)))).ToList();
                if (affectedDev.Any(d => d.Section == DevSectionKind.GlobalCache))
                    await ScanDevGlobalCachesAsync(allowDuringHomeRequest);
                if (affectedDev.Any(d => d.Section != DevSectionKind.GlobalCache))
                    await ScanDevDeepAsync(allowDuringHomeRequest);

                var removed = outcome.MovedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                OnUi(() =>
                {
                    var remaining = LargeFileItems
                        .Where(l => !removed.Contains(l.FullPath) && (File.Exists(l.FullPath) || Directory.Exists(l.FullPath)))
                        .ToList();
                    DuplicateAndAiScanner.NormalizeDuplicateGroups(remaining);
                    if (remaining.Count != LargeFileItems.Count)
                        Replace(LargeFileItems, remaining);
                    AdvanceLargeFilesVersion();
                    if (DuplicateStatus == DuplicateCheckStatus.CompletedWithDuplicates
                        && !remaining.Any(item => item.IsDuplicate))
                        DuplicateStatus = DuplicateCheckStatus.CompletedNoDuplicates;
                    var remainingOneDrive = OneDriveItems
                        .Where(o => !removed.Contains(o.FullPath) && File.Exists(o.FullPath))
                        .ToList();
                    if (remainingOneDrive.Count != OneDriveItems.Count)
                        Replace(OneDriveItems, remainingOneDrive);
                    RefreshAllFilteredViews();
                    NotifyTotals();
                });
            }
            RefreshDisk();
            diskRefreshed = true;
            SaveScopeSnapshot();
            SaveScanCache();
            cacheSaveDeferred = false;
        }
        finally
        {
            if (cacheSaveDeferred && _scopeSession.IsCurrent(context) && CachePhase == ScanPhase.Done)
                SaveScanCache();
            if (!diskRefreshed) RefreshDisk();
        }
    }

    public bool LaunchAppUninstaller(InstalledAppItem app)
    {
        if (!app.CanUninstall || !CanRunClean || string.IsNullOrWhiteSpace(app.UninstallString)) return false;
        try
        {
            Process.Start(UninstallCommand.CreateStartInfo(app.UninstallString));
            return true;
        }
        catch (Exception ex) { App.LogCrash("Launch uninstaller", ex); return false; }
    }

    public bool EvictOneDriveFile(LargeFileItem item)
    {
        if (!CanRunClean || IsDuplicateCheckBusy || LargePhase != ScanPhase.Done
            || !item.IsOneDriveSynced || !CreateScope().CanDelete(item.FullPath)) return false;
        var ok = LargeFileScanner.EvictOneDriveLocalCopy(item.FullPath);
        if (ok)
        {
            RefreshDisk(); NotifyTotals();
        }
        return ok;
    }

    public void RecordOutcome(CleanOutcome outcome, string trigger, bool showCelebration = true, bool refreshDisk = true)
    {
        var action = outcome.Action;
        if (outcome.IsMaintenance) action = CleanAction.Maintenance;
        else if (outcome.IsMixedUninstall) action = CleanAction.Mixed;
        History.Entries.Insert(0, new() { Date = DateTime.Now, Trigger = trigger, FreedBytes = outcome.FreedBytes,
            RecycleBinEmptied = outcome.RecycleBinEmptied,
            RecycleBinEmptyRequested = outcome.RecycleBinEmptyRequested,
            ItemCount = outcome.Action == CleanAction.PermanentDelete ? outcome.DeletedCount : outcome.MovedCount,
            SkippedCount = outcome.SkippedCount, FailedCount = outcome.FailedCount,
            Moved = outcome.MovedPaths.ToList(),
            Skipped = outcome.Failures.Select(CleanResultText.Detail).ToList(),
            Failures = outcome.Failures.ToList(),
            MayBePartial = outcome.MayBePartial || outcome.Failures.Any(f => f.MayBePartial),
            Moves = outcome.Moves?.ToList() ?? [],
            Retained = CleanResultText.SummarizeRetained(outcome.Failures).ToList(),
            Action = action, DeletedCount = outcome.DeletedCount, DeletedLogicalBytes = outcome.DeletedLogicalBytes,
            MovedEstimatedBytes = outcome.MovedEstimatedBytes > 0 ? outcome.MovedEstimatedBytes : outcome.FreedBytes,
            Volumes = outcome.Volumes?.ToList() ?? [], Cancelled = outcome.Cancelled, UnknownCount = outcome.UnknownCount });
        AppData.Save("history.json", History);
        LastCleanOutcome = outcome;
        if (showCelebration && (CleanAccounting.HasMovement(outcome) || outcome.FreedBytes > 0 || outcome.Failures.Count > 0))
            ShowCelebration = true;
        if (refreshDisk) RefreshDisk();
    }

    public void DismissCelebration() => ShowCelebration = false;
}
