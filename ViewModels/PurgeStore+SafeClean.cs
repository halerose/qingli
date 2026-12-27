using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public sealed record SafeCleanPreparation(
    PermanentCleanPreparation Plan, ScanContext Context, bool RequiresAutoCleanGate,
    ScanVersionStamp? CacheStamp = null, ScanVersionStamp? DevStamp = null);

public sealed partial class PurgeStore
{
    private readonly object _safePreparationGate = new();
    private CancellationTokenSource? _safePreparationSource;
#if PURGE_UX_TEST
    internal Func<EdgeIdleState>? TestEdgeIdleProbe { get; set; }
    internal Func<CancellationToken, Task>? TestPermanentBuildGate { get; set; }
    internal Func<CancellationToken, Task>? TestPermanentPreparedGate { get; set; }
#endif

    public async Task<SafeCleanPreparation?> PrepareSafeHomeAsync(HomeCleanLease? lease = null)
    {
        bool homeRequestHeld = lease is not null;
        if (Mode != CleanupMode.Safe || !(homeRequestHeld ? CanRunCleanCore : CanRunClean) || !CanAutoCleanSafeItems) return null;
        if (!TryGetCurrentCleanStamp(CleanCategory.AppCaches, out var cacheStamp)
            || !TryGetCurrentCleanStamp(CleanCategory.DevGlobalCaches, out var devStamp))
            return null;
        RefreshAutomaticCleanupEstimate();
        var caches = CacheItems.Where(i => AutomaticCleanupPolicy.Includes(i.Entry)).ToList();
        var dev = DevItems.Where(i => i.IsInAutomaticCleanup).ToList();
        if (caches.Count + dev.Count == 0) return null;
        return await PrepareSafePermanentAsync(
            caches, dev, CleanupOrigin.InteractiveCleanHome, requireAutoCleanGate: true,
            homeRequestHeld: homeRequestHeld, cacheStamp: cacheStamp, devStamp: devStamp);
    }

    public async Task<SafeCleanPreparation?> PrepareSafePermanentAsync(
        IEnumerable<CacheItem> caches, IEnumerable<DevItem> dev, CleanupOrigin origin,
        bool requireAutoCleanGate = false, CancellationToken token = default,
        bool homeRequestHeld = false, ScanVersionStamp? cacheStamp = null, ScanVersionStamp? devStamp = null)
    {
        if (Mode != CleanupMode.Safe || !(homeRequestHeld ? CanRunCleanCore : CanRunClean)) return null;
        if (requireAutoCleanGate && !CanAutoCleanSafeItems) return null;
        if (!CleanupEntryPointPolicy.IsInteractiveOrigin(origin)) return null;
        RefreshAutomaticCleanupEstimate();
        var cacheInputs = caches.Select(item => new PermanentCacheInput(
            item.Entry, item.Paths.ToArray(), item.Title, item.Bytes, item.CleanupTargets)).ToArray();
        var devInputs = dev.Select(item => new PermanentDevInput(
            item.Id, item.Title, item.Level, ToPermanentSection(item.Section),
            item.Paths.ToArray(), item.Bytes, item.CleanupTargets)).ToArray();
        if (cacheInputs.Length + devInputs.Length == 0) return null;
        if (token.IsCancellationRequested) return null;
        if (CurrentScanContext.Token.IsCancellationRequested) EnsureScanContext();
        var context = _scopeSession.Current;
        var scope = CreateScope();
        var modeRevision = ModeRevision;
        var categoryVersion = PermanentPolicy.CategoryVersion;
        var edge = CurrentEdgeIdleState;
        var preparationSource = BeginSafePreparation();
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token, preparationSource.Token);
            PermanentCleanPreparation prepared;
            try
            {
                prepared = await Task.Run(async () =>
                {
#if PURGE_UX_TEST
                    if (TestPermanentBuildGate is { } gate) await gate(linked.Token);
#endif
                    return PermanentCleanPlanner.Build(
                        origin, CleanupMode.Safe, modeRevision, scope, categoryVersion, edge,
                        cacheInputs, devInputs, linked.Token);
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
                || !IsSafePreparationCurrent(preparationSource))
                return null;
            return new SafeCleanPreparation(prepared, context, requireAutoCleanGate, cacheStamp, devStamp);
        }
        finally
        {
            EndSafePreparation(preparationSource);
        }
    }

    private CancellationTokenSource BeginSafePreparation()
    {
        var source = new CancellationTokenSource();
        CancellationTokenSource? previous;
        lock (_safePreparationGate)
        {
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
        SafeCleanPreparation preparation, Func<Task>? onApprovalRejected = null, HomeCleanLease? lease = null)
    {
        if (preparation is null) return null;
        var plan = preparation.Plan;
        bool homeRequestHeld = lease is not null;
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
            || (preparation.CacheStamp is { } cacheStamp && !IsCurrentCleanScan(cacheStamp))
            || (preparation.DevStamp is { } devStamp && !IsCurrentCleanScan(devStamp)))
            return await RejectAsync();
        var run = new CleanProgress(0);
        if (!TryReserveWriteOperation(homeRequestHeld, targetPaths: plan.Targets.Select(target => target.TargetPath)))
            return await RejectAsync();
        IDisposable? writeOwnership = EnterWriteOwnership();

        bool cleaningReleased = false;
        bool releasedNotified = false;
        bool stateReleased = false;
        try
        {
            var context = preparation.Context;
            var modeRevision = ModeRevision;

            // Mark the store busy before the first await: a second clean,
            // uninstall, maintenance or scan can never enter while waiting.
            ActiveClean = run;
            _isRefreshingAfterClean = true;
            IsCleaning = true;
            NotifyScope();

            IReadOnlyList<PermanentApprovedTarget>? approved = null;
            bool rejected;
            using (var duplicateSuspension = SuspendDuplicateCheck())
            {
                await CancelAndWaitDuplicateCheckAsync();
                rejected = !IsWriteOperationConditionValid(context, modeRevision, homeRequestHeld)
                    || Mode != CleanupMode.Safe
                    || ModeRevision != plan.ModeRevision
                    || PermanentPolicy.CategoryVersion != plan.CategoryVersion
                    || !ReferenceEquals(CurrentScanContext, preparation.Context)
                    || (preparation.RequiresAutoCleanGate && !CanAutoCleanSafeItems)
                    || (preparation.CacheStamp is { } verifyCacheStamp && !IsCurrentCleanScan(verifyCacheStamp))
                    || (preparation.DevStamp is { } verifyDevStamp && !IsCurrentCleanScan(verifyDevStamp));
                if (!rejected)
                {
                    try { await WaitForWriteLeasesDrainedAsync(context.Token); }
                    catch (OperationCanceledException) { rejected = true; }
                    if (!rejected)
                        rejected = !IsWriteOperationConditionValid(context, modeRevision, homeRequestHeld)
                            || Mode != CleanupMode.Safe
                            || ModeRevision != plan.ModeRevision
                            || PermanentPolicy.CategoryVersion != plan.CategoryVersion
                            || !ReferenceEquals(CurrentScanContext, preparation.Context)
                            || (preparation.RequiresAutoCleanGate && !CanAutoCleanSafeItems)
                            || (preparation.CacheStamp is { } verifyCacheStamp2 && !IsCurrentCleanScan(verifyCacheStamp2))
                            || (preparation.DevStamp is { } verifyDevStamp2 && !IsCurrentCleanScan(verifyDevStamp2));
                }
                if (!rejected)
                {
                    RefreshAutomaticCleanupEstimate();
                    approved = PermanentCleanPlanner.ApproveAll(
                        plan, ModeRevision, CreateScope(), PermanentPolicy.CategoryVersion, CurrentEdgeIdleState);
                    rejected = approved is null || approved.Count == 0;
                }
            }
            if (rejected || approved is null)
            {
                writeOwnership?.Dispose();
                writeOwnership = null;
                ReleaseWriteOperationState(run);
                stateReleased = true;
                return await RejectAsync();
            }

            var trigger = plan.Origin == CleanupOrigin.InteractiveCleanHome ? "safe" : "manual";
            bool hasCacheTargets = approved.Any(target => target.Target.Source == PermanentSource.CacheCatalog);
            var devPaths = approved.Where(target => target.Target.Source == PermanentSource.DevCatalog)
                .Select(target => (target.Target.DisplayTitle, target.Target.TargetPath)).ToList();
            var targetPaths = approved.Select(target => target.Target.TargetPath).ToArray();
            CleanOutcome outcome;
            IReadOnlyList<VolumeSpaceDelta> volumes = [];
            try
            {
                VolumeSpaceSession? volumeSession = null;
                try { volumeSession = VolumeSpaceSampler.Begin(targetPaths); }
                catch { }
                try
                {
                    outcome = await Task.Run(
                        () => PermanentDeleter.ExecuteBatch(approved, run, context.Token, QueryEdgeIdleState),
                        context.Token);
                }
                finally
                {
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

            // Release the write gate before the refresh scans; ActiveClean and
            // the refresh lock still block any new clean or mode switch.
            cleaningReleased = true;
            writeOwnership?.Dispose();
            writeOwnership = null;
            ReleaseWriteOperation();
            IsCleaning = false;
            CleaningLabel = "";
            NotifyScope();
            releasedNotified = true;
            run.SetStage(CleanStage.Refreshing);
            await RefreshAfterCleanAsync(context,
                hasCacheTargets ? CacheItems.ToList() : [], devPaths, outcome, homeRequestHeld);
            if (CleanAccounting.HasMovement(outcome) || outcome.FreedBytes > 0
                || outcome.Failures.Count > 0 || outcome.SkippedCount > 0)
                ShowCelebration = true;
            return outcome;
        }
        finally
        {
            writeOwnership?.Dispose();
            if (!stateReleased) ReleaseWriteOperationState(run, cleaningReleased, releasedNotified);
        }
    }
}
