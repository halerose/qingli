using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public sealed record SafeCleanPreparation(
    PermanentCleanPreparation Plan, ScanContext Context, bool RequiresAutoCleanGate);

public sealed partial class PurgeStore
{
    public async Task<SafeCleanPreparation?> PrepareSafeHomeAsync()
    {
        if (Mode != CleanupMode.Safe || !CanRunClean || !CanAutoCleanSafeItems) return null;
        RefreshAutomaticCleanupEstimate();
        var caches = CacheItems.Where(i => AutomaticCleanupPolicy.Includes(i.Entry)).ToList();
        var dev = DevItems.Where(i => i.IsInAutomaticCleanup).ToList();
        if (caches.Count + dev.Count == 0) return null;
        return await PrepareSafePermanentAsync(
            caches, dev, CleanupOrigin.InteractiveCleanHome, requireAutoCleanGate: true);
    }

    public async Task<SafeCleanPreparation?> PrepareSafePermanentAsync(
        IEnumerable<CacheItem> caches, IEnumerable<DevItem> dev, CleanupOrigin origin,
        bool requireAutoCleanGate = false, CancellationToken token = default)
    {
        if (Mode != CleanupMode.Safe || !CanRunClean) return null;
        if (requireAutoCleanGate && !CanAutoCleanSafeItems) return null;
        if (!CleanupEntryPointPolicy.IsInteractiveOrigin(origin)) return null;
        RefreshAutomaticCleanupEstimate();
        var cacheInputs = caches.Select(item => new PermanentCacheInput(
            item.Entry, item.Paths.ToArray(), item.Title, item.Bytes)).ToArray();
        var devInputs = dev.Select(item => new PermanentDevInput(
            item.Id, item.Title, item.Level, ToPermanentSection(item.Section),
            item.Paths.ToArray(), item.Bytes)).ToArray();
        if (cacheInputs.Length + devInputs.Length == 0) return null;
        if (token.IsCancellationRequested) return null;
        if (CurrentScanContext.Token.IsCancellationRequested) EnsureScanContext();
        var context = _scopeSession.Current;
        var scope = CreateScope();
        var modeRevision = ModeRevision;
        var categoryVersion = PermanentPolicy.CategoryVersion;
        var edge = CurrentEdgeIdleState;
        PermanentCleanPreparation prepared;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            prepared = await Task.Run(() => PermanentCleanPlanner.Build(
                origin, CleanupMode.Safe, modeRevision, scope, categoryVersion, edge,
                cacheInputs, devInputs, linked.Token), linked.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        if (Mode != CleanupMode.Safe || ModeRevision != modeRevision
            || !_scopeSession.IsCurrent(context)
            || PermanentPolicy.CategoryVersion != categoryVersion)
            return null;
        return new SafeCleanPreparation(prepared, context, requireAutoCleanGate);
    }

    public async Task<CleanOutcome?> ExecuteSafePermanentAsync(SafeCleanPreparation preparation)
    {
        if (preparation is null) return null;
        var plan = preparation.Plan;
        if (Mode != CleanupMode.Safe || !CanRunClean) return null;
        if (ModeRevision != plan.ModeRevision
            || PermanentPolicy.CategoryVersion != plan.CategoryVersion
            || !ReferenceEquals(CurrentScanContext, preparation.Context)
            || !_scopeSession.IsCurrent(preparation.Context)
            || (preparation.RequiresAutoCleanGate && !CanAutoCleanSafeItems))
            return null;
        RefreshAutomaticCleanupEstimate();
        var approved = PermanentCleanPlanner.ApproveAll(
            plan, ModeRevision, CreateScope(), PermanentPolicy.CategoryVersion, CurrentEdgeIdleState);
        if (approved is null || approved.Count == 0) return null;
        var context = preparation.Context;
        var trigger = plan.Origin == CleanupOrigin.InteractiveCleanHome ? "safe" : "manual";
        bool hasCacheTargets = approved.Any(target => target.Target.Source == PermanentSource.CacheCatalog);
        var devPaths = approved.Where(target => target.Target.Source == PermanentSource.DevCatalog)
            .Select(target => (target.Target.DisplayTitle, target.Target.TargetPath)).ToList();
        var targetPaths = approved.Select(target => target.Target.TargetPath).ToArray();
        var run = new CleanProgress(0);
        CleanOutcome outcome;
        IReadOnlyList<VolumeSpaceDelta> volumes = [];
        bool cleaningReleased = false;
        bool releasedNotified = false;
        try
        {
            ActiveClean = run;
            _isRefreshingAfterClean = true;
            IsCleaning = true;
            NotifyScope();
            try
            {
                VolumeSpaceSession? volumeSession = null;
                try { volumeSession = VolumeSpaceSampler.Begin(targetPaths); }
                catch { }
                try
                {
                    outcome = await Task.Run(() => ExecuteApprovedPermanent(approved, run, context.Token), context.Token);
                }
                finally
                {
                    try { volumes = volumeSession?.Complete() ?? []; }
                    catch { volumes = []; }
                }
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

            cleaningReleased = true;
            IsCleaning = false;
            CleaningLabel = "";
            NotifyScope();
            releasedNotified = true;
            run.SetStage(CleanStage.Refreshing);
            await RefreshAfterCleanAsync(context,
                hasCacheTargets ? CacheItems.ToList() : [], devPaths, outcome);
            if (CleanAccounting.HasMovement(outcome) || outcome.FreedBytes > 0
                || outcome.Failures.Count > 0 || outcome.SkippedCount > 0)
                ShowCelebration = true;
            return outcome;
        }
        finally
        {
            ReleaseCleanState(run, cleaningReleased, releasedNotified);
        }
    }

    private static CleanOutcome ExecuteApprovedPermanent(
        IReadOnlyList<PermanentApprovedTarget> approved, CleanProgress run, CancellationToken token)
    {
        int totalLeaves = approved.Sum(target => target.Target.Inventory.Leaves.Length);
        bool perLeaf = totalLeaves > 0;
        int total = perLeaf ? totalLeaves : approved.Count;
        run.BeginDeleting(total, approved[0].Target.DisplayTitle);
        var outcomes = new List<CleanOutcome>(approved.Count);
        bool cancelled = token.IsCancellationRequested;
        foreach (var target in approved)
        {
            if (token.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }
            run.SetDeletingTitle(target.Target.DisplayTitle);
            var deleteOptions = new PermanentDeleteOptions
            {
                Timeout = TimeSpan.FromMinutes(2),
                Progress = perLeaf
                    ? deleteEvent =>
                    {
                        if (deleteEvent.Kind == PermanentDeleteEventKind.Leaf) run.AdvanceDeleting();
                    }
                    : null,
            };
            PermanentDeleteOutcome permanent;
            try
            {
                permanent = PermanentDeleter.Execute(
                    target.Plan, target.Target.Inventory, target.State, deleteOptions, token);
            }
            finally
            {
                if (!perLeaf) run.AdvanceDeleting();
            }
            var itemOutcome = PermanentCleanPlanner.ToCleanOutcome(target.Target, permanent);
            outcomes.Add(itemOutcome);
            cancelled |= permanent.Cancelled;
            if (permanent.AuthorizationRejected)
            {
                cancelled = true;
                break;
            }
        }
        var combined = PermanentCleanPlanner.CombineOutcomes(outcomes, cancelled);
        if (outcomes.Count < approved.Count && outcomes.Any(outcome => outcome.DeletedCount > 0))
            combined = combined with { MayBePartial = true };
        return combined;
    }
}
