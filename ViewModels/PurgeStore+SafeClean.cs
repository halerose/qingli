using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public sealed record SafeCleanPreparation(
    PermanentCleanPreparation Plan, ScanContext Context, bool RequiresAutoCleanGate,
    IReadOnlyList<CleanCategory> Categories, IReadOnlyList<string> AdmissionTargetPaths,
    ConfirmationSnapshot Snapshot);

public sealed partial class PurgeStore
{
    private readonly object _safePreparationGate = new();
    private CancellationTokenSource? _safePreparationSource;
    private readonly Dictionary<CancellationTokenSource, TaskCompletionSource> _safePreparations = [];
#if PURGE_UX_TEST
    internal Func<EdgeIdleState>? TestEdgeIdleProbe { get; set; }
    internal Func<CancellationToken, Task>? TestPermanentBuildGate { get; set; }
    internal Func<CancellationToken, Task>? TestPermanentPreparedGate { get; set; }
#endif

    public async Task<SafeCleanPreparation?> PrepareSafeHomeAsync(HomeCleanLease? lease = null,
        ConfirmationSnapshot? snapshot = null)
    {
        bool homeRequestHeld = lease is not null;
        if (Mode != CleanupMode.Safe || !(homeRequestHeld ? CanRunCleanCore : CanRunClean) || !CanAutoCleanSafeItems) return null;
        RefreshAutomaticCleanupEstimate();
        var caches = HomeAutomaticCaches();
        var dev = HomeAutomaticDevItems();
        if (caches.Count + dev.Count == 0) return null;
        return await PrepareSafePermanentAsync(
            caches, dev, CleanupOrigin.InteractiveCleanHome, requireAutoCleanGate: true,
            homeRequestHeld: homeRequestHeld, snapshot: snapshot ?? lease?.Snapshot);
    }

    public async Task<SafeCleanPreparation?> PrepareSafePermanentAsync(
        IEnumerable<CacheItem> caches, IEnumerable<DevItem> dev, CleanupOrigin origin,
        bool requireAutoCleanGate = false, CancellationToken token = default,
        bool homeRequestHeld = false, ScanVersionStamp? cacheStamp = null, ScanVersionStamp? devStamp = null,
        ConfirmationSnapshot? snapshot = null)
    {
        _ = cacheStamp;
        _ = devStamp;
        if (Mode != CleanupMode.Safe || !(homeRequestHeld ? CanRunCleanCore : CanRunClean)) return null;
        if (requireAutoCleanGate && !CanAutoCleanSafeItems) return null;
        if (snapshot is null && !homeRequestHeld) EnsureScanContext();
        if (!CleanupEntryPointPolicy.IsInteractiveOrigin(origin)) return null;
        RefreshAutomaticCleanupEstimate();
        var cacheList = caches.ToList();
        var devList = dev.ToList();
        var cacheInputs = cacheList.Select(item => new PermanentCacheInput(
            item.Entry, item.Paths.ToArray(), item.Title, item.Bytes, item.CleanupTargets)).ToArray();
        var devInputs = devList.Select(item => new PermanentDevInput(
            item.Id, item.Title, item.Level, ToPermanentSection(item.Section),
            item.Paths.ToArray(), item.Bytes, item.CleanupTargets)).ToArray();
        if (cacheInputs.Length + devInputs.Length == 0) return null;
        var categories = new List<CleanCategory>();
        if (cacheInputs.Length > 0 || requireAutoCleanGate) categories.Add(CleanCategory.AppCaches);
        if (requireAutoCleanGate) categories.Add(CleanCategory.DevGlobalCaches);
        foreach (var category in AdmissionDevCategories(devList))
            if (!categories.Contains(category)) categories.Add(category);
        if (categories.Count == 0) return null;
        var admissionTargetPaths = SafeAdmissionTargetPaths(cacheList, devList);
        if (admissionTargetPaths.Count == 0) return null;
        var effectiveSnapshot = snapshot ?? CaptureAdmissionSnapshot(admissionTargetPaths, null,
            categories, null, trackSelection: false);
        if (!ValidateConfirmationSnapshot(effectiveSnapshot, admissionTargetPaths, categories)) return null;
        if (token.IsCancellationRequested) return null;
        var context = _scopeSession.Current;
        var scope = CreateScope();
        var modeRevision = ModeRevision;
        var categoryVersion = PermanentPolicy.CategoryVersion;
        var edge = CurrentEdgeIdleState;
        var preparationSource = BeginSafePreparation();
        if (preparationSource is null) return null;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token, preparationSource.Token);
            PermanentCleanPreparation prepared;
            try
            {
                prepared = await Task.Run(() =>
                {
                    using var reads = VolumeIoGate.Shared.AcquireReads(admissionTargetPaths, linked.Token);
#if PURGE_UX_TEST
                    if (TestPermanentBuildGate is { } gate) gate(reads.Token).GetAwaiter().GetResult();
#endif
                    return PermanentCleanPlanner.Build(
                        origin, CleanupMode.Safe, modeRevision, scope, categoryVersion, edge,
                        cacheInputs, devInputs, reads.Token);
                }, linked.Token);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
#if PURGE_UX_TEST
            if (TestPermanentPreparedGate is { } preparedGate)
            {
                try { await preparedGate(linked.Token); }
                catch (OperationCanceledException) { return null; }
            }
#endif
            if (Mode != CleanupMode.Safe || ModeRevision != modeRevision
                || !_scopeSession.IsCurrent(context)
                || PermanentPolicy.CategoryVersion != categoryVersion
                || linked.Token.IsCancellationRequested
                || !IsSafePreparationCurrent(preparationSource)
                || !ValidateConfirmationSnapshot(effectiveSnapshot, admissionTargetPaths, categories))
                return null;
            return new SafeCleanPreparation(prepared, context, requireAutoCleanGate, categories,
                admissionTargetPaths, effectiveSnapshot);
        }
        finally
        {
            EndSafePreparation(preparationSource);
        }
    }

    private Task DrainSafePreparationsAsync()
    {
        KeyValuePair<CancellationTokenSource, TaskCompletionSource>[] pending;
        lock (_safePreparationGate) pending = _safePreparations.ToArray();
        foreach (var pair in pending)
        {
            try { pair.Key.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        return Task.WhenAll(pending.Select(pair => pair.Value.Task));
    }

    private CancellationTokenSource? BeginSafePreparation()
    {
        var source = new CancellationTokenSource();
        CancellationTokenSource? previous;
        lock (_safePreparationGate)
        {
            if (Volatile.Read(ref _exitRequested) != 0)
            {
                source.Dispose();
                return null;
            }
            _safePreparations.Add(source, new(TaskCreationOptions.RunContinuationsAsynchronously));
            previous = _safePreparationSource;
            _safePreparationSource = source;
        }
        try { previous?.Cancel(); }
        catch { }
        return source;
    }

    private void EndSafePreparation(CancellationTokenSource source)
    {
        lock (_safePreparationGate)
        {
            if (ReferenceEquals(_safePreparationSource, source)) _safePreparationSource = null;
            if (_safePreparations.Remove(source, out var completion)) completion.TrySetResult();
        }
        source.Dispose();
    }

    private bool IsSafePreparationCurrent(CancellationTokenSource source)
    {
        lock (_safePreparationGate)
        {
            if (!ReferenceEquals(_safePreparationSource, source)) return false;
            try { return !source.IsCancellationRequested; }
            catch (ObjectDisposedException) { return false; }
        }
    }

    /// <summary>Cancels any Safe-mode background preparation immediately.</summary>
    internal void CancelSafePreparation()
    {
        CancellationTokenSource? active;
        lock (_safePreparationGate) active = _safePreparationSource;
        try { active?.Cancel(); }
        catch { }
    }

    private EdgeIdleState QueryEdgeIdleState()
    {
#if PURGE_UX_TEST
        if (TestEdgeIdleProbe is { } probe)
        {
            try { return probe(); }
            catch { return EdgeIdleState.Unknown; }
        }
#endif
        return AutomaticCleanupPolicy.CheckEdgeActivity() switch
        {
            EdgeActivity.Idle => EdgeIdleState.Idle,
            EdgeActivity.Running => EdgeIdleState.Running,
            _ => EdgeIdleState.Unknown,
        };
    }

    public async Task<CleanOutcome?> ExecuteSafePermanentAsync(
        SafeCleanPreparation preparation, Func<Task>? onApprovalRejected = null, HomeCleanLease? lease = null,
        ConfirmationSnapshot? snapshot = null)
    {
        if (preparation is null) return null;
        var plan = preparation.Plan;
        bool homeRequestHeld = lease is not null;
        var effectiveSnapshot = snapshot ?? preparation.Snapshot;
        async Task<CleanOutcome?> RejectAsync()
        {
            if (onApprovalRejected is not null) await onApprovalRejected();
            return null;
        }
        if (Mode != CleanupMode.Safe || !(homeRequestHeld ? CanRunCleanCore : CanRunClean) || ModeRevision != plan.ModeRevision
            || PermanentPolicy.CategoryVersion != plan.CategoryVersion
            || !ReferenceEquals(CurrentScanContext, preparation.Context)
            || !_scopeSession.IsCurrent(preparation.Context)
            || (preparation.RequiresAutoCleanGate && !CanAutoCleanSafeItems)
            || !ValidateConfirmationSnapshot(effectiveSnapshot, preparation.AdmissionTargetPaths, preparation.Categories))
            return await RejectAsync();
        var run = new CleanProgress(0);
        var request = new AdmissionWriteRequest
        {
            TargetPaths = preparation.AdmissionTargetPaths,
            TargetValues = preparation.AdmissionTargetPaths,
            RequiredCategories = preparation.Categories,
            RescanCategories = preparation.Categories,
            Snapshot = effectiveSnapshot,
            TrackSelection = effectiveSnapshot.TrackSelection,
            WaitDuplicateCheck = true,
            RescanInterrupted = true,
            AllowDuringHomeRequest = homeRequestHeld,
        };
        if (!TryBeginWriteAdmission(request, out var admission) || admission is null)
            return await RejectAsync();
        IDisposable? writeOwnership = null;

        bool cleaningReleased = false;
        bool releasedNotified = false;
        bool stateReleased = false;
        try
        {
            var context = preparation.Context;
            var modeRevision = ModeRevision;
            writeOwnership = admission.EnterOwnership();

            // Mark the store busy before the first await: a second clean,
            // uninstall, maintenance or scan can never enter while waiting.
            ActiveClean = run;
            _isRefreshingAfterClean = true;
            IsCleaning = true;
            NotifyScope();

            bool prepared = await PrepareWriteAdmissionAsync(admission, context.Token);
            IReadOnlyList<PermanentApprovedTarget>? approved = null;
            bool rejected = !prepared || !IsWriteOperationConditionValid(context, modeRevision, homeRequestHeld)
                || Mode != CleanupMode.Safe
                || ModeRevision != plan.ModeRevision
                || PermanentPolicy.CategoryVersion != plan.CategoryVersion
                || !ReferenceEquals(CurrentScanContext, preparation.Context)
                || (preparation.RequiresAutoCleanGate && !CanAutoCleanSafeItems)
                || !ValidateWriteAdmissionNow(admission);
            if (!rejected)
            {
                RefreshAutomaticCleanupEstimate();
                approved = PermanentCleanPlanner.ApproveAll(
                    plan, ModeRevision, CreateScope(), PermanentPolicy.CategoryVersion, CurrentEdgeIdleState);
                rejected = approved is null || approved.Count == 0
                    || !ValidateWriteAdmissionNow(admission);
            }
            if (rejected || approved is null)
            {
                writeOwnership?.Dispose();
                writeOwnership = null;
                admission.Dispose();
                if (ReferenceEquals(context, CurrentScanContext) && Volatile.Read(ref _exitRequested) == 0)
                    EnsureScanContext();
                ReleaseWriteOperationState(run);
                stateReleased = true;
                return await RejectAsync();
            }

            var trigger = plan.Origin == CleanupOrigin.InteractiveCleanHome ? "safe" : "manual";
            bool hasCacheTargets = approved.Any(target => target.Target.Source == PermanentSource.CacheCatalog);
            var devPaths = approved.Where(target => target.Target.Source == PermanentSource.DevCatalog)
                .Select(target => (target.Target.DisplayTitle, target.Target.TargetPath)).ToList();
            var targetPaths = approved.Select(target => target.Target.TargetPath).ToArray();
            var deleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CleanOutcome outcome;
            IReadOnlyList<VolumeSpaceDelta> volumes = [];
            try
            {
                VolumeSpaceSession? volumeSession = null;
                try { volumeSession = VolumeSpaceSampler.Begin(targetPaths); }
                catch { }
                try
                {
                    admission.BeginWrite();
                    outcome = await Task.Run(
                        () => PermanentDeleter.ExecuteBatch(approved, run, context.Token, QueryEdgeIdleState, path => deleted.Add(path)),
                        context.Token);
                }
                finally
                {
                    CommitMovedRows(deleted);
                    try { volumes = volumeSession?.Complete() ?? []; }
                    catch { volumes = []; }
                }
                outcome = PermanentCleanPlanner.IncludeDenied(outcome, plan.Denied);
                outcome = outcome with
                {
                    Volumes = volumes,
                    Cancelled = outcome.Cancelled || context.Token.IsCancellationRequested,
                };
                run.SetStage(CleanStage.Refreshing);
                RecordOutcome(outcome, trigger, showCelebration: false, refreshDisk: false);
                if (!context.Token.IsCancellationRequested) ClearSelections();
            }
            catch (OperationCanceledException) when (context.Token.IsCancellationRequested)
            {
                return null;
            }

            // Invalidate target volumes and release the write gate before the
            // volume-scoped refresh scans; ActiveClean and the refresh lock
            // still block any new clean or mode switch.
            cleaningReleased = true;
            writeOwnership?.Dispose();
            writeOwnership = null;
            admission.Dispose();
            IsCleaning = false;
            CleaningLabel = "";
            NotifyScope();
            releasedNotified = true;
            run.SetStage(CleanStage.Refreshing);
            await RefreshAfterCleanAsync(context,
                hasCacheTargets ? CacheItems.ToList() : [], devPaths, outcome, homeRequestHeld, admission);
            if (CleanAccounting.HasMovement(outcome) || outcome.FreedBytes > 0
                || outcome.Failures.Count > 0 || outcome.SkippedCount > 0)
                ShowCelebration = true;
            return outcome;
        }
        finally
        {
            writeOwnership?.Dispose();
            admission.Dispose();
            if (!stateReleased) ReleaseWriteOperationState(run, cleaningReleased, releasedNotified);
        }
    }
}
