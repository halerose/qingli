using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

/// Port of FileDeleter: every cache target passes DeletionSafetyPolicy.Evaluate,
/// and user-selected items (Dev Tools, Large Files, Uninstaller leftovers) pass
/// protected-root and reparse-point checks right before moving to Recycle Bin.
public static class FileDeleter
{
#if PURGE_UX_TEST
    internal static Func<string, string?>? TestMove { get; set; }
#endif
    public static Task<CleanOutcome> CleanAsync(IEnumerable<CacheItem> items, IProgress<string>? progress = null,
        PathScope? scope = null, CleanProgress? run = null) =>
        Task.Run(() => CleanCaches(items.ToList(), progress, scope, run));

    public static Task<CleanOutcome> CleanPathsAsync(IEnumerable<(string Title, string Path)> targets, IProgress<string>? progress = null,
        PathScope? scope = null, IReadOnlyDictionary<string, string>? duplicateKeepers = null,
        IReadOnlySet<string>? gitWorktrees = null, CleanProgress? run = null) =>
        Task.Run(() => CleanDirectPaths(targets.ToList(), progress, scope, duplicateKeepers, gitWorktrees, run));

    private static CleanOutcome CleanCaches(List<CacheItem> items, IProgress<string>? progress, PathScope? scope, CleanProgress? run)
    {
        var moved = new List<string>();
        var failures = new List<CleanFailure>();
        long freed = 0;

        foreach (var item in run?.Track(items, i => i.Title) ?? items)
        {
            progress?.Report(item.Title);
            foreach (var target in Targets(item))
            {
                run?.BeginCacheTarget();
                CleanCacheTarget(item, target, scope, ref freed, moved, failures, run);
            }
        }
        return new CleanOutcome(freed, moved.Count, moved, failures);
    }

    private static CleanOutcome CleanDirectPaths(List<(string Title, string Path)> targets, IProgress<string>? progress,
        PathScope? scope, IReadOnlyDictionary<string, string>? duplicateKeepers, IReadOnlySet<string>? gitWorktrees, CleanProgress? run)
    {
        var moved = new List<string>();
        var failures = new List<CleanFailure>();
        long freed = 0;

        foreach (var (title, rawPath) in run?.Track(targets, t => t.Title) ?? targets)
        {
            progress?.Report(title);
            CleanDirectTarget(rawPath, scope, duplicateKeepers, gitWorktrees, ref freed, moved, failures, run);
        }
        return new CleanOutcome(freed, moved.Count, moved, failures);
    }

    private enum TargetResult { Moved, Skipped, Failed }

    private static TargetResult CleanCacheTarget(CacheItem item, FileSystemInfo target, PathScope? scope,
        ref long freed, List<string> moved, List<CleanFailure> failures, CleanProgress? run,
        CleanTargetIdentity? identity = null, bool checkIdentity = false, CancellationToken token = default)
    {
        if (scope?.CanDelete(target.FullName) == false)
        {
            failures.Add(new(target.FullName, Loc.T("Hors du disque sélectionné ou chemin exclu", "Outside selected disk or excluded")));
            return TargetResult.Skipped;
        }
        var decision = DeletionSafetyPolicy.Evaluate(target.FullName, item.Entry);
        if (decision == DeletionDecision.Missing) return TargetResult.Skipped;
        if (decision != DeletionDecision.Allowed)
        {
            if (decision != DeletionDecision.TooYoung)
                failures.Add(new(target.FullName, DeletionSafetyPolicy.Describe(decision)));
            return TargetResult.Skipped;
        }
        return MoveOne(target, ref freed, moved, failures, run, identity, checkIdentity, token);
    }

    private static TargetResult CleanDirectTarget(string rawPath, PathScope? scope,
        IReadOnlyDictionary<string, string>? duplicateKeepers, IReadOnlySet<string>? gitWorktrees,
        ref long freed, List<string> moved, List<CleanFailure> failures, CleanProgress? run,
        CleanTargetIdentity? identity = null, bool checkIdentity = false, CancellationToken token = default)
    {
        string full;
        try { full = Path.GetFullPath(rawPath).TrimEnd('\\'); }
        catch
        {
            failures.Add(new CleanFailure(rawPath, Loc.T("Chemin invalide", "Invalid path")));
            return TargetResult.Failed;
        }

        if (!File.Exists(full) && !Directory.Exists(full)) return TargetResult.Skipped;
        if (scope?.CanDelete(full) == false)
        {
            failures.Add(new(full, Loc.T("Hors du disque sélectionné ou chemin exclu", "Outside selected disk or excluded")));
            return TargetResult.Skipped;
        }
        if (DeletionSafetyPolicy.IsProtected(full) || DeletionSafetyPolicy.IsSystemPath(full)
            || full.Count(c => c == '\\') < 2)
        {
            failures.Add(new CleanFailure(full, Loc.T("Ignoré par sécurité : emplacement protégé", "Skipped for safety: protected location")));
            return TargetResult.Skipped;
        }
        if (PathExpander.IsReparsePoint(full) || PathExpander.HasReparsePointAncestor(full))
        {
            failures.Add(new CleanFailure(full, Loc.T("Ignoré par sécurité : lien ou jonction", "Skipped for safety: symlink or junction")));
            return TargetResult.Skipped;
        }
        if (duplicateKeepers?.TryGetValue(full, out var keeper) == true
            && (string.IsNullOrEmpty(keeper) || !DuplicateFileVerifier.AreIdentical(full, keeper)))
        {
            failures.Add(new CleanFailure(full, Loc.T("Doublon non confirmé : copie à conserver absente ou modifiée", "Duplicate not verified: keeper missing or changed")));
            return TargetResult.Skipped;
        }
        if (gitWorktrees?.Contains(full) == true && GitWorktreeInspector.Inspect(full) != GitWorktreeState.Clean)
        {
            failures.Add(new CleanFailure(full, Loc.T("Worktree Git modifié ou non vérifiable", "Modified or unverifiable Git worktree")));
            return TargetResult.Skipped;
        }

        FileSystemInfo info = Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full);
        return MoveOne(info, ref freed, moved, failures, run, identity, checkIdentity, token);
    }

    private static TargetResult MoveOne(FileSystemInfo target, ref long freed, List<string> moved, List<CleanFailure> failures, CleanProgress? run,
        CleanTargetIdentity? identity = null, bool checkIdentity = false, CancellationToken token = default)
    {
        try
        {
            if (checkIdentity && !MatchesInventory(target.FullName, identity, failures)) return TargetResult.Skipped;
            if (target is DirectoryInfo) run?.SetStage(CleanStage.Measuring);
            var size = FolderSizing.MeasureEntry(target);
            if (checkIdentity && !MatchesInventory(target.FullName, identity, failures)) return TargetResult.Skipped;
            run?.SetStage(CleanStage.Recycling);
            if (token.IsCancellationRequested)
            {
                failures.Add(new(target.FullName, Loc.T("Nettoyage arrêté : sélection de disque modifiée", "Cleanup stopped: disk selection changed", "清理已停止：磁盘范围发生变化")));
                return TargetResult.Skipped;
            }
#if PURGE_UX_TEST
            var error = TestMove is { } move ? move(target.FullName) : RecycleBin.MoveToRecycleBin(target.FullName);
#else
            var error = RecycleBin.MoveToRecycleBin(target.FullName);
#endif
            if (error is null)
            {
                freed += size;
                moved.Add(target.FullName);
                return TargetResult.Moved;
            }
            failures.Add(new CleanFailure(target.FullName, error));
            return TargetResult.Failed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            failures.Add(new CleanFailure(target.FullName, ex.Message));
            return TargetResult.Failed;
        }
    }

    private static bool MatchesInventory(string path, CleanTargetIdentity? identity, List<CleanFailure> failures)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return false;
        if (identity is not null && CleanTargetIdentity.Read(path) == identity
            && !PathExpander.IsReparsePoint(path) && !PathExpander.HasReparsePointAncestor(path)) return true;
        failures.Add(new(path, Loc.T("Élément modifié ou invérifiable depuis l'inventaire", "Item changed or could not be verified since inventory", "盘点后目标已变化或无法核实")));
        return false;
    }

    internal sealed record PlannedTarget(string Title, string Path, CacheItem? Cache, FileSystemInfo? Info,
        CleanTargetIdentity? Identity);
    internal sealed record CleanPlan(IReadOnlyList<PlannedTarget> Targets, IReadOnlyList<CleanFailure> Failures);

    internal static Task<CleanPlan> PlanAsync(List<CacheItem> caches, List<(string Title, string Path)> paths,
        PathScope scope, CancellationToken token = default) => Task.Run(() => CreatePlan(caches, paths, scope, token));

    internal static CleanPlan CreatePlan(List<CacheItem> caches, List<(string Title, string Path)> paths, PathScope scope,
        CancellationToken token = default)
    {
        var targets = new List<PlannedTarget>();
        var failures = new List<CleanFailure>();
        foreach (var item in caches)
        {
            foreach (var path in item.Paths)
            {
                token.ThrowIfCancellationRequested();
                // Never enumerate a location outside the selected scope or through a link.
                if (!scope.Allows(path))
                {
                    failures.Add(new(path, Loc.T("Hors du disque sélectionné ou chemin exclu", "Outside selected disk or excluded")));
                    continue;
                }
                if (Directory.Exists(path) && (PathExpander.IsReparsePoint(path) || PathExpander.HasReparsePointAncestor(path)))
                {
                    failures.Add(new(path, DeletionSafetyPolicy.Describe(DeletionDecision.ReparsePoint)));
                    continue;
                }
                foreach (var target in Targets(item, path, (failedPath, error) =>
                {
                    failures.Add(new(failedPath, error.Message));
                }))
                {
                    token.ThrowIfCancellationRequested();
                    targets.Add(new(item.Title, target.FullName, item, target,
                        scope.CanDelete(target.FullName) ? CleanTargetIdentity.Read(target.FullName) : null));
                }
            }
        }
        foreach (var (title, path) in paths)
        {
            token.ThrowIfCancellationRequested();
            // Invalid and vanished selections are still settled as skipped or failed.
            var full = PathScope.Normalize(path);
            var identity = full is not null && scope.CanDelete(full) && !PathExpander.IsReparsePoint(full)
                && !PathExpander.HasReparsePointAncestor(full) ? CleanTargetIdentity.Read(full) : null;
            targets.Add(new(title, path, null, null, identity));
        }
        token.ThrowIfCancellationRequested();
        return new(targets, failures);
    }

    internal static Task<CleanOutcome> ExecutePlanAsync(CleanPlan plan, PathScope scope, CleanProgress run,
        IReadOnlyDictionary<string, string>? duplicateKeepers = null, IReadOnlySet<string>? gitWorktrees = null,
        CancellationToken token = default) =>
        Task.Run(() => ExecutePlan(plan, scope, run, duplicateKeepers, gitWorktrees, token));

    internal static CleanOutcome ExecutePlan(CleanPlan plan, PathScope scope, CleanProgress run,
        IReadOnlyDictionary<string, string>? duplicateKeepers = null, IReadOnlySet<string>? gitWorktrees = null,
        CancellationToken token = default)
    {
        var moved = new List<string>();
        var failures = plan.Failures.ToList();
        long freed = 0;
        int skipped = 0, failed = 0;
        run.SetTotal(plan.Targets.Count);
        foreach (var target in run.Track(plan.Targets, t => t.Title))
        {
            if (token.IsCancellationRequested)
            {
                failures.Add(new(target.Path, Loc.T("Nettoyage arrêté : sélection de disque modifiée", "Cleanup stopped: disk selection changed", "清理已停止：磁盘范围发生变化")));
                break;
            }
            try
            {
                var result = target.Cache is not null && target.Info is not null
                    ? CleanCacheTarget(target.Cache, target.Info, scope, ref freed, moved, failures, run, target.Identity, true, token)
                    : CleanDirectTarget(target.Path, scope, duplicateKeepers, gitWorktrees, ref freed, moved, failures, run, target.Identity, true, token);
                if (result == TargetResult.Skipped) skipped++;
                else if (result == TargetResult.Failed) failed++;
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException or AccessViolationException))
            {
                failures.Add(new(target.Path, ex.Message));
                failed++;
            }
        }
        return new(freed, moved.Count, moved, failures, SkippedCount: skipped, FailedCount: failed);
    }

    private static IEnumerable<FileSystemInfo> Targets(CacheItem item) =>
        item.Paths.SelectMany(path => Targets(item, path));

    private static IEnumerable<FileSystemInfo> Targets(CacheItem item, string path, Action<string, Exception>? onError = null)
    {
        if (item.Entry.CleanMode == CleanMode.Contents)
        {
            foreach (var child in FolderSizing.AgedChildren(path, item.Entry.MinAgeHours, onError)) yield return child;
        }
        else if (Directory.Exists(path)) yield return new DirectoryInfo(path);
    }
}
