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
    private bool CanRunCleanCore => !IsCleaning && ActiveClean is null && HasActiveDrives
        && !IsWriteOperationActive;

#if PURGE_UX_TEST
    internal Func<RunningAppDetector.Snapshot, Task>? TestCloseApps { get; set; }
#endif
    public async Task<bool> WaitForCleaningAppsAsync(RunningAppDetector.Snapshot apps,
        ScanContext expectedContext, long expectedModeRevision)
    {
        var run = new CleanProgress(0);
        var request = new AdmissionWriteRequest
        {
            TargetPaths = [],
            RequiredCategories = [],
            RescanCategories = [],
            TrackSelection = false,
            WaitDuplicateCheck = true,
            RescanInterrupted = true,
        };
        if (!TryBeginWriteAdmission(request, out var admission) || admission is null) return false;
        IDisposable? ownership = null;
        try
        {
            run.SetStage(CleanStage.WaitingForApps);
            ActiveClean = run;
            IsCleaning = true;
            NotifyScope();
            ownership = admission.EnterOwnership();
            if (!await PrepareWriteAdmissionAsync(admission, expectedContext.Token)) return false;
            if (!ReferenceEquals(_scopeSession.Current, expectedContext)
                || !_scopeSession.IsCurrent(expectedContext)
                || ModeRevision != expectedModeRevision
                || !IsWriteOperationActive
                || !ValidateWriteAdmissionNow(admission))
                return false;
#if PURGE_UX_TEST
            if (TestCloseApps is { } close) await close(apps);
            else
#endif
                await RunningAppDetector.CloseGracefullyAsync(apps);
            return true;
        }
        finally
        {
            ownership?.Dispose();
            admission.Dispose();
            ReleaseWriteOperationState(run);
        }
    }

    public Task<CleanOutcome?> CleanSelectedAsync(ConfirmationSnapshot? snapshot = null)
    {
        if (Mode == CleanupMode.Safe) return Task.FromResult<CleanOutcome?>(null);
        var selected = CacheItems.Where(i => i.IsSelected && i.CanSelect).ToList();
        var targetPaths = CacheTargetPaths(selected);
        return RunCleanAsync(selected, [], "manual", origin: CleanupOrigin.InteractiveAppCaches,
            targetsStillValid: () => SameItems(CacheItems.Where(i => i.IsSelected && i.CanSelect), selected),
            requiredCategories: [CleanCategory.AppCaches], rescanCategories: [CleanCategory.AppCaches],
            snapshot: snapshot, targetValues: targetPaths);
    }

    internal static List<string> CacheTargetPaths(IEnumerable<CacheItem> caches)
    {
        var paths = new List<string>();
        foreach (var item in caches)
        {
            paths.AddRange(item.Paths);
            if (item.CleanupTargets is { } targets)
                paths.AddRange(targets.Select(target => target.Path));
        }
        return paths;
    }

    internal static List<string> SafeAdmissionTargetPaths(IEnumerable<CacheItem> caches, IEnumerable<DevItem> dev)
    {
        var paths = CacheTargetPaths(caches);
        foreach (var item in dev)
        {
            paths.AddRange(item.Paths);
            if (item.CleanupTargets is { } targets)
                paths.AddRange(targets.Select(target => target.Path));
        }
        return paths;
    }

    internal List<CacheItem> HomeAutomaticCaches() =>
        CacheItems.Where(i => AutomaticCleanupPolicy.Includes(i.Entry)).ToList();

    internal List<DevItem> HomeAutomaticDevItems() =>
        DevItems.Where(i => i.IsInAutomaticCleanup).ToList();

    internal List<string> HomeAutomaticTargetPaths() =>
        SafeAdmissionTargetPaths(HomeAutomaticCaches(), HomeAutomaticDevItems());

    internal static IReadOnlyList<CleanCategory> AdmissionDevCategories(IEnumerable<DevItem> selected)
    {
        var categories = new List<CleanCategory>();
        bool global = false, deep = false;
        foreach (var item in selected)
        {
            if (item.Section == DevSectionKind.GlobalCache) global = true;
            else deep = true;
        }
        if (global) categories.Add(CleanCategory.DevGlobalCaches);
        if (deep) categories.Add(CleanCategory.DevDeep);
        return categories;
    }

    internal static IReadOnlyList<CleanCategory> AffectedDevRescanCategories(IEnumerable<DevItem> devItems,
        IReadOnlyList<(string Title, string Path)> paths)
    {
        if (paths.Count == 0) return [];
        var targetPaths = new HashSet<string>(paths.Select(pair => pair.Path), StringComparer.OrdinalIgnoreCase);
        var affected = devItems.Where(item => item.Paths.Any(targetPaths.Contains)).ToList();
        return AdmissionDevCategories(affected);
    }

    internal async Task<FileDeleter.TemporaryCleanupPlan?> PreviewTemporaryAsync(CacheItem item, ScanContext context,
        CancellationToken token, ConfirmationSnapshot? snapshot = null,
        IReadOnlyList<string>? snapshotTargetPaths = null)
    {
        if (!CanRunClean || !ReferenceEquals(CurrentScanContext, context)) return null;
        var validationTargets = snapshotTargetPaths ?? CacheTargetPaths([item]);
        if (snapshot.HasValue
            && !ValidateConfirmationSnapshot(snapshot.Value, validationTargets, [CleanCategory.AppCaches]))
            return null;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
        var progress = new CleanProgress(0);
        progress.SetStage(CleanStage.CheckingTemporary);
        ActiveClean = progress;
        try
        {
            var plan = await FileDeleter.PlanTemporaryAsync(item, context.Scope, cancellation.Token);
            if (snapshot.HasValue
                && !ValidateConfirmationSnapshot(snapshot.Value, validationTargets, [CleanCategory.AppCaches]))
                return null;
            return plan;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return null; }
        finally { if (ReferenceEquals(ActiveClean, progress)) ActiveClean = null; }
    }

    internal Task<CleanOutcome?> CleanSelectedAsync(FileDeleter.TemporaryCleanupPlan temporary, ScanContext context,
        ConfirmationSnapshot? snapshot = null)
    {
        if (Mode == CleanupMode.Safe) return Task.FromResult<CleanOutcome?>(null);
        var selected = CacheItems.Where(i => i.IsSelected && i.CanSelect).ToList();
        if (!ReferenceEquals(CurrentScanContext, context) || context.Token.IsCancellationRequested ||
            !selected.Contains(temporary.Item)) return Task.FromResult<CleanOutcome?>(null);
        return RunCleanAsync(selected, [], "manual", temporary: temporary,
            origin: CleanupOrigin.InteractiveAppCaches, requiredContext: context,
            targetsStillValid: () => SameItems(CacheItems.Where(i => i.IsSelected && i.CanSelect), selected),
            requiredCategories: [CleanCategory.AppCaches], rescanCategories: [CleanCategory.AppCaches],
            snapshot: snapshot, targetValues: CacheTargetPaths(selected));
    }

    public async Task<CleanOutcome?> CleanSafeItemsAsync(ConfirmationSnapshot? snapshot = null)
    {
        if (Mode == CleanupMode.Safe) return null;
        if (!CanAutoCleanSafeItems) return null;
        using var lease = await AcquireHomeCleanAsync();
        if (lease is null) return null;
        var caches = HomeAutomaticCaches();
        var devItems = HomeAutomaticDevItems();
        var paths = AutomaticCleanupDevPaths();
        if (caches.Count + paths.Count == 0) return null;
        var rescan = new List<CleanCategory>();
        if (caches.Count > 0) rescan.Add(CleanCategory.AppCaches);
        rescan.AddRange(AffectedDevRescanCategories(devItems, paths));
        if (paths.Count > 0 && !rescan.Any(category => category is CleanCategory.DevGlobalCaches or CleanCategory.DevDeep))
            rescan.Add(CleanCategory.DevGlobalCaches);
        return await RunCleanAsync(caches, paths, "safe", origin: CleanupOrigin.InteractiveCleanHome, homeRequestHeld: true,
            requiredContext: lease.Context,
            targetsStillValid: () => ModeRevision == lease.ModeRevision
                && ValidateConfirmationSnapshot(lease.Snapshot, HomeAutomaticTargetPaths(), [CleanCategory.AppCaches, CleanCategory.DevGlobalCaches])
                && AutomaticCleanupTargetsMatch(caches, paths),
            requiredCategories: [CleanCategory.AppCaches, CleanCategory.DevGlobalCaches],
            rescanCategories: rescan, snapshot: snapshot ?? lease.Snapshot, trackSelection: false,
            targetValues: SafeAdmissionTargetPaths(caches, devItems));
    }

    public Task<CleanOutcome?> CleanSafeToRecycleBinAsync(CleanupOrigin origin, ConfirmationSnapshot? snapshot = null)
    {
        if (!CleanupEntryPointPolicy.IsRecycleOnly(origin)) return Task.FromResult<CleanOutcome?>(null);
        if (!CanRunClean || !CanAutoCleanSafeItems) return Task.FromResult<CleanOutcome?>(null);
        var caches = HomeAutomaticCaches();
        var devItems = HomeAutomaticDevItems();
        var paths = AutomaticCleanupDevPaths();
        if (caches.Count + paths.Count == 0) return Task.FromResult<CleanOutcome?>(null);
        var rescan = new List<CleanCategory>();
        if (caches.Count > 0) rescan.Add(CleanCategory.AppCaches);
        rescan.AddRange(AffectedDevRescanCategories(devItems, paths));
        if (paths.Count > 0 && !rescan.Any(category => category is CleanCategory.DevGlobalCaches or CleanCategory.DevDeep))
            rescan.Add(CleanCategory.DevGlobalCaches);
        return RunCleanAsync(caches, paths, origin == CleanupOrigin.ScheduledClean ? "scheduled" : "safe", origin: origin,
            targetsStillValid: () => AutomaticCleanupTargetsMatch(caches, paths),
            requiredCategories: [CleanCategory.AppCaches, CleanCategory.DevGlobalCaches],
            rescanCategories: rescan, snapshot: snapshot, trackSelection: false,
            targetValues: SafeAdmissionTargetPaths(caches, devItems));
    }

    public Task<CleanOutcome?> CleanSelectedDevAsync(ConfirmationSnapshot? snapshot = null)
    {
        if (Mode == CleanupMode.Safe) return Task.FromResult<CleanOutcome?>(null);
        var selected = SelectedDevItems.ToList();
        if (selected.Count == 0) return Task.FromResult<CleanOutcome?>(null);
        var categories = AdmissionDevCategories(selected);
        if (categories.Count == 0) return Task.FromResult<CleanOutcome?>(null);
        var worktrees = selected.Where(i => i.Section == DevSectionKind.OrphanWorktree)
            .SelectMany(i => i.Paths).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targetPaths = selected.SelectMany(i => i.Paths).ToList();
        return RunCleanAsync([], selected.SelectMany(i => i.Paths.Select(path => (i.Title, path))).ToList(),
            "manual", gitWorktrees: worktrees, origin: CleanupOrigin.InteractiveDevTools,
            targetsStillValid: () => SameItems(SelectedDevItems, selected),
            requiredCategories: categories, rescanCategories: categories, snapshot: snapshot, targetValues: targetPaths);
    }

    public Task<CleanOutcome?> CleanSelectedLargeFilesAsync(ConfirmationSnapshot? snapshot = null)
    {
        // A cancelled reader may still be unwinding. Admission waits for its
        // lease below, while an actively hashing target must be rejected.
        if (IsDuplicateCheckRunning && !CanCleanSelectedLargeFiles())
            return Task.FromResult<CleanOutcome?>(null);
        DuplicateAndAiScanner.NormalizeDuplicateGroups(LargeFileItems);
        var selected = LargeFileItems.Where(i => i.IsSelected).ToList();
        var duplicateKeepers = DuplicateFileVerifier.ResolveKeepers(
            LargeFileItems.Select(i => (i.FullPath, i.DuplicateGroupId, i.IsSelected)));
        var targetPaths = selected.Select(i => i.FullPath).ToList();
        return RunCleanAsync([], selected.Select(i => (i.Name, i.FullPath)).ToList(), "manual",
            duplicateKeepers, origin: CleanupOrigin.InteractiveCleanHome,
            targetsStillValid: () => SameItems(LargeFileItems.Where(i => i.IsSelected), selected),
            requiredCategories: [CleanCategory.LargeFiles], rescanCategories: [],
            snapshot: snapshot, targetValues: targetPaths);
    }

    public Task<CleanOutcome?> CleanSelectedUninstallAsync(ConfirmationSnapshot? snapshot = null)
    {
        var subTab = UninstallSubTab;
        var targets = UninstallCleanupTargets(subTab);
        return RunCleanAsync([], targets, "manual", origin: CleanupOrigin.InteractiveCleanHome,
            targetsStillValid: () => UninstallSubTab == subTab && UninstallCleanupTargets(subTab).SequenceEqual(targets),
            requiredCategories: [CleanCategory.Uninstaller], rescanCategories: [CleanCategory.Uninstaller],
            snapshot: snapshot, targetValues: targets.Select(pair => pair.Path).ToList());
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
        Func<bool>? targetsStillValid = null, ScanContext? requiredContext = null,
        IReadOnlyList<CleanCategory>? requiredCategories = null, IReadOnlyList<CleanCategory>? rescanCategories = null,
        ConfirmationSnapshot? snapshot = null, IReadOnlyList<string>? targetValues = null, bool trackSelection = true)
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
        var fingerprintValues = targetValues?.ToList() ?? targetPaths.ToList();
        if (temporary is not null)
            targetPaths.AddRange(temporary.Targets.Select(target => target.Path));
        var effectiveTrackSelection = snapshot?.TrackSelection ?? trackSelection;
        var admissionPaths = new HashSet<string>(targetPaths, StringComparer.OrdinalIgnoreCase);
        foreach (var value in fingerprintValues)
            if (!string.IsNullOrWhiteSpace(value)) admissionPaths.Add(value);
        var inferredRescan = new List<CleanCategory>();
        if (caches.Count > 0) inferredRescan.Add(CleanCategory.AppCaches);
        if (paths.Count > 0)
        {
            var affectedDev = AffectedDevRescanCategories(DevItems, paths);
            inferredRescan.AddRange(affectedDev);
        }
        var effectiveRescan = rescanCategories ?? inferredRescan;
        var request = new AdmissionWriteRequest
        {
            TargetPaths = admissionPaths.ToList(),
            TargetValues = fingerprintValues,
            RequiredCategories = requiredCategories ?? [],
            RescanCategories = effectiveRescan,
            Snapshot = snapshot,
            TrackSelection = effectiveTrackSelection,
            AllowDuringHomeRequest = homeRequestHeld,
            RescanSaveScanCache = !(caches.Count > 0 && paths.Count == 0),
            WaitDuplicateCheck = true,
            RescanInterrupted = true,
        };
        if (!TryBeginWriteAdmission(request, out var admission) || admission is null) return null;
        IDisposable? writeOwnership = null;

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
            writeOwnership = admission.EnterOwnership();

            // Mark the store busy before the first await: a second clean,
            // uninstall, maintenance or scan can never enter on these volumes
            // while conflicting reads are still draining.
            ActiveClean = run;
            _isRefreshingAfterClean = true;
            IsCleaning = true;
            NotifyScope();

            if (!await PrepareWriteAdmissionAsync(admission, context.Token))
                return null;
            if (!IsWriteOperationConditionValid(context, modeRevision, homeRequestHeld)
                || Mode != mode
                || ((trigger == "safe" || recycleOnly) && !CanAutoCleanSafeItems)
                || !(targetsStillValid?.Invoke() ?? true)
                || !ValidateWriteAdmissionNow(admission))
                return null;

            var selectedLargePaths = LargeFileItems.Where(i => i.IsSelected)
                .Select(i => i.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            CleanOutcome outcome;
            IReadOnlyList<VolumeSpaceDelta> volumes = [];
            bool engineStarted = false;
            try
            {
                // Every recycle cleanup route goes through the fail-closed
                // CarefulRecycleAdapter; there is no SHFileOperation fallback.
                var plan = await FileDeleter.PlanAsync(caches, paths, scope, context.Token,
                    automatic: trigger == "safe" || recycleOnly, temporary: temporary, carefulRecycle: true);
                if (!IsWriteOperationConditionValid(context, modeRevision, homeRequestHeld)
                    || Mode != mode
                    || ((trigger == "safe" || recycleOnly) && !CanAutoCleanSafeItems)
                    || !(targetsStillValid?.Invoke() ?? true)
                    || !ValidateWriteAdmissionNow(admission))
                    return null;
                VolumeSpaceSession? volumeSession = null;
                try { volumeSession = VolumeSpaceSampler.Begin(plan.Targets.Select(t => t.Path)); }
                catch { }
                try
                {
                    admission.BeginWrite();
                    engineStarted = true;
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
                CommitMovedRows(outcome.MovedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase));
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
            finally
            {
                if (engineStarted) admission.BeginWrite();
            }

            // The refresh lock is already held, so clearing IsCleaning can notify
            // synchronous listeners without opening a window for a mode switch.
            // Invalidate target volumes and release the write gate before the
            // volume-scoped rescan, which stays blocked from any new clean by
            // ActiveClean and the refresh lock.
            cleaningReleased = true;
            writeOwnership?.Dispose();
            writeOwnership = null;
            admission.Dispose();
            IsCleaning = false;
            CleaningLabel = "";
            NotifyScope();
            releasedNotified = true;
            run.SetStage(CleanStage.Refreshing);
            await RefreshAfterCleanAsync(context, caches, paths, outcome, homeRequestHeld, admission);
            if (CleanAccounting.HasMovement(outcome) || outcome.FreedBytes > 0 || outcome.Failures.Count > 0 || outcome.SkippedCount > 0)
                ShowCelebration = true;
            return outcome;
        }
        finally
        {
            writeOwnership?.Dispose();
            admission.Dispose();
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
        // Notifications can synchronously start another operation. Only its
        // own admission can release the new lease.
        ReleaseCleanState(run, cleaningReleased, releasedNotified, optimizationChanged);
    }

    private void CommitMovedRows(HashSet<string> moved)
    {
        if (moved.Count == 0) return;
        bool Removed(string path)
        {
            for (string? current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
                if (moved.Contains(current)) return true;
            return false;
        }

        // Reconcile the source buckets before a late sibling slot can republish them.
        void Reconcile(string key, CleanCategory category, int removed)
        {
            if (removed == 0 || GetVolumePhase(key, category) != ScanPhase.Done) return;
            // An exact removal replaces the previous completed result, invalidating
            // outstanding confirmations without rescanning every surviving file.
            var stamp = BeginCleanScan(CurrentScanContext.Key, key, category);
            PublishCleanScan(stamp, complete: true, cleanable: false);
        }
        foreach (var (key, bucket) in _volumeLargeResults)
            Reconcile(key, CleanCategory.LargeFiles, bucket.RemoveAll(item => Removed(item.FullPath)));
        foreach (var (key, bucket) in _volumeOneDriveResults)
            Reconcile(key, CleanCategory.OneDrive, bucket.RemoveAll(item => Removed(item.FullPath)));
        var remaining = LargeFileItems.Where(item => !Removed(item.FullPath)).ToList();
        if (remaining.Count != LargeFileItems.Count)
        {
            DuplicateAndAiScanner.NormalizeDuplicateGroups(remaining);
            var affected = VolumeIoGate.Shared.ResolveMany(moved).Select(volume => volume.Key);
            PublishLargeVolumeChange(affected, () => Replace(LargeFileItems, remaining));
            if (DuplicateStatus == DuplicateCheckStatus.CompletedWithDuplicates && !remaining.Any(item => item.IsDuplicate))
                DuplicateStatus = DuplicateCheckStatus.CompletedNoDuplicates;
        }
        var cloud = OneDriveItems.Where(item => !Removed(item.FullPath)).ToList();
        if (cloud.Count != OneDriveItems.Count) Replace(OneDriveItems, cloud);
        RefreshAllFilteredViews();
        NotifyTotals();
    }

    private async Task RefreshAfterCleanAsync(ScanContext context, List<CacheItem> caches,
        List<(string Title, string Path)> paths, CleanOutcome outcome, bool allowDuringHomeRequest = false,
        CleanWriteAdmission? admission = null)
    {
        bool diskRefreshed = false;
        bool cacheSaveDeferred = false;
        try
        {
            if (!_scopeSession.IsCurrent(context)) return;
            cacheSaveDeferred = caches.Count > 0 && paths.Count == 0;
            if (admission is not null)
            {
                var rescan = admission.LocalRescanTask;
                if (!rescan.IsCompleted)
                {
                    try { await rescan; } catch { }
                }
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
        if (!app.CanUninstall || !CanLaunchUninstaller(app) || string.IsNullOrWhiteSpace(app.UninstallString)) return false;
        try
        {
            Process.Start(UninstallCommand.CreateStartInfo(app.UninstallString));
            return true;
        }
        catch (Exception ex) { App.LogCrash("Launch uninstaller", ex); return false; }
    }

    public async Task<bool> EvictOneDriveFileAsync(LargeFileItem item, ConfirmationSnapshot? snapshot = null)
    {
        if (!CanEvictLargeFile(item)) return false;
        var request = new AdmissionWriteRequest
        {
            TargetPaths = [item.FullPath],
            RequiredCategories = [CleanCategory.LargeFiles],
            RescanCategories = [CleanCategory.LargeFiles, CleanCategory.OneDrive],
            Snapshot = snapshot,
            TrackSelection = snapshot?.TrackSelection ?? true,
            WaitDuplicateCheck = false,
            RescanInterrupted = true,
        };
        if (!TryBeginWriteAdmission(request, out var admission) || admission is null) return false;
        IDisposable? ownership = null;
        try
        {
            IsCleaning = true;
            CleaningLabel = Loc.T("Libération de l'espace local OneDrive…", "Freeing local OneDrive space…");
            NotifyScope();
            ownership = admission.EnterOwnership();
            if (!await PrepareWriteAdmissionAsync(admission, CurrentScanContext.Token)) return false;
            if (!ValidateWriteAdmissionNow(admission)) return false;
            admission.BeginWrite();
            var ok = await Task.Run(() => LargeFileScanner.EvictOneDriveLocalCopy(item.FullPath));
            if (ok)
            {
                RefreshDisk();
                NotifyTotals();
            }
            ownership?.Dispose();
            ownership = null;
            admission.Dispose();
            try { await admission.LocalRescanTask; } catch { }
            return ok;
        }
        finally
        {
            ownership?.Dispose();
            admission.Dispose();
            ReleaseWriteOperationState(null);
        }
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
