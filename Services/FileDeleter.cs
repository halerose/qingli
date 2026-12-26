using System.Diagnostics;
using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

/// Port of FileDeleter: every cache target passes DeletionSafetyPolicy.Evaluate,
/// and user-selected items (Dev Tools, Large Files, Uninstaller leftovers) pass
/// protected-root and reparse-point checks right before moving to Recycle Bin.
public static partial class FileDeleter
{
#if PURGE_UX_TEST
    internal static Func<string, string?>? TestMove { get; set; }
    internal static Func<string, RecycleBin.MoveResult>? TestMoveDetailed { get; set; }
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
        var moves = new List<CleanMove>();
        var failures = new List<CleanFailure>();
        var verifiedVolumes = new List<CleanVolumeIdentity>();
        long freed = 0;
        int skipped = 0, failed = 0;

        foreach (var item in run?.Track(items, i => i.Title) ?? items)
        {
            progress?.Report(item.Title);
            foreach (var target in Targets(item))
            {
                run?.BeginCacheTarget();
                int start = failures.Count;
                var result = CleanCacheTarget(item, target, scope, ref freed, moved, failures, run,
                    verifiedVolumes: verifiedVolumes);
                AnnotateFailures(failures, start, CacheSource(item), item.Entry.Key, true, result);
                if (result == TargetResult.Moved) moves.Add(new(target.FullName, CacheSource(item), item.Entry.Key, true));
                else if (result == TargetResult.Skipped) skipped++;
                else failed++;
            }
        }
        return new CleanOutcome(freed, moved.Count, moved, failures, SkippedCount: skipped, FailedCount: failed,
            Moves: moves, MovedEstimatedBytes: freed, ExecutionVolumes: verifiedVolumes);
    }

    private static CleanOutcome CleanDirectPaths(List<(string Title, string Path)> targets, IProgress<string>? progress,
        PathScope? scope, IReadOnlyDictionary<string, string>? duplicateKeepers, IReadOnlySet<string>? gitWorktrees, CleanProgress? run)
    {
        var moved = new List<string>();
        var moves = new List<CleanMove>();
        var failures = new List<CleanFailure>();
        var verifiedVolumes = new List<CleanVolumeIdentity>();
        long freed = 0;
        int skipped = 0, failed = 0;

        foreach (var (title, rawPath) in run?.Track(targets, t => t.Title) ?? targets)
        {
            progress?.Report(title);
            int start = failures.Count;
            var result = CleanDirectTarget(rawPath, scope, duplicateKeepers, gitWorktrees, ref freed, moved, failures, run,
                verifiedVolumes: verifiedVolumes);
            AnnotateFailures(failures, start, SourceForPath(title, rawPath), null, false, result);
            if (result == TargetResult.Moved) moves.Add(new(moved[^1], SourceForPath(title, rawPath)));
            else if (result == TargetResult.Skipped) skipped++;
            else failed++;
        }
        return new CleanOutcome(freed, moved.Count, moved, failures, SkippedCount: skipped, FailedCount: failed,
            Moves: moves, MovedEstimatedBytes: freed, ExecutionVolumes: verifiedVolumes);
    }

    private enum TargetResult { Moved, Skipped, Failed }

    internal static bool IsSkipped(CleanFailureKind kind) => kind is CleanFailureKind.Skipped or CleanFailureKind.SharingSkipped
        or CleanFailureKind.AppInUseSkipped or CleanFailureKind.UnverifiedSkipped;

    private static TargetResult CleanCacheTarget(CacheItem item, FileSystemInfo target, PathScope? scope,
        ref long freed, List<string> moved, List<CleanFailure> failures, CleanProgress? run,
        CleanTargetIdentity? identity = null, bool checkIdentity = false, CancellationToken token = default,
        bool automatic = false, string? temporaryRoot = null, bool carefulRecycle = false,
        List<CleanVolumeIdentity>? verifiedVolumes = null)
    {
        if (scope?.CanDelete(target.FullName) == false)
        {
            failures.Add(new(target.FullName, Loc.T("Hors du disque sélectionné ou chemin exclu", "Outside selected disk or excluded")));
            return TargetResult.Skipped;
        }
        var decision = temporaryRoot is null ? DeletionSafetyPolicy.Evaluate(target.FullName, item.Entry)
            : DeletionSafetyPolicy.EvaluateTemporaryFile(target.FullName, temporaryRoot, item.Entry);
        if (decision == DeletionDecision.Missing) return TargetResult.Skipped;
        if (decision != DeletionDecision.Allowed)
        {
            if (decision != DeletionDecision.TooYoung || temporaryRoot is not null)
                failures.Add(new(target.FullName, DeletionSafetyPolicy.Describe(decision),
                    RetentionReason: decision == DeletionDecision.TooYoung ? CleanRetentionReason.RecentlyModified :
                        temporaryRoot is not null ? CleanRetentionReason.ProtectedLocation : null));
            return TargetResult.Skipped;
        }
        bool inspect = item.Entry.Key is "edge" or "user-temp" or "gpu-driver-cache" or "directx-shader-cache";
        return MoveOne(target, ref freed, moved, failures, run, identity, checkIdentity, token,
            inspect ? item.Entry : null, checkEdge: automatic && AutomaticCleanupPolicy.IsEdge(item.Entry),
            recycleEntry: item.Entry, carefulRecycle: carefulRecycle, scope: scope, verifiedVolumes: verifiedVolumes);
    }

    private static TargetResult CleanDirectTarget(string rawPath, PathScope? scope,
        IReadOnlyDictionary<string, string>? duplicateKeepers, IReadOnlySet<string>? gitWorktrees,
        ref long freed, List<string> moved, List<CleanFailure> failures, CleanProgress? run,
        CleanTargetIdentity? identity = null, bool checkIdentity = false, CancellationToken token = default,
        bool carefulRecycle = false, List<CleanVolumeIdentity>? verifiedVolumes = null)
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
        // The caller selects eligible global caches from the scanned Dev items.
        // This synthetic entry only describes the target for the adapter's path
        // and identity checks. It cannot establish trusted Dev catalog membership.
        CatalogEntry? recycleEntry = null;
        if (carefulRecycle)
        {
            recycleEntry = info is DirectoryInfo
                ? new CatalogEntry { Key = "direct-path", Mode = "folder", Paths = [info.FullName] }
                : new CatalogEntry
                {
                    Key = "direct-path", Mode = "contents", MinAgeHours = 0,
                    Paths = [Path.GetDirectoryName(info.FullName) ?? info.FullName],
                };
        }
        return MoveOne(info, ref freed, moved, failures, run, identity, checkIdentity, token,
            recycleEntry: recycleEntry, carefulRecycle: carefulRecycle, scope: scope, verifiedVolumes: verifiedVolumes);
    }

    private static TargetResult MoveOne(FileSystemInfo target, ref long freed, List<string> moved, List<CleanFailure> failures, CleanProgress? run,
        CleanTargetIdentity? identity = null, bool checkIdentity = false, CancellationToken token = default,
        CatalogEntry? inspectedCache = null, bool checkEdge = false, CatalogEntry? recycleEntry = null,
        bool carefulRecycle = false, PathScope? scope = null, List<CleanVolumeIdentity>? verifiedVolumes = null)
    {
        static void RecordVerifiedVolume(List<CleanVolumeIdentity>? volumes, CleanVolumeIdentity? volume)
        {
            if (volumes is null || volume is null || !volume.HasIdentity || string.IsNullOrWhiteSpace(volume.RootPath)) return;
            foreach (var existing in volumes)
            {
                if (string.Equals(existing.RootPath, volume.RootPath, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(existing.VolumeGuid, volume.VolumeGuid, StringComparison.OrdinalIgnoreCase)
                    && existing.SerialNumber == volume.SerialNumber) return;
            }
            volumes.Add(volume);
        }
        try
        {
            if (inspectedCache is not null && !checkIdentity)
            {
                identity = CleanTargetIdentity.Read(target.FullName);
                checkIdentity = true;
            }
            if (checkIdentity && !MatchesInventory(target.FullName, identity, failures)) return TargetResult.Skipped;
            if (target is DirectoryInfo) run?.SetStage(CleanStage.Measuring);
            long size;
            try
            {
                if (inspectedCache is null) size = FolderSizing.MeasureEntry(target, token);
                else if (InspectCacheTarget(target, inspectedCache.MinAgeHours, token, out size) is { } blocked)
                {
                    if (MatchesInventory(target.FullName, identity, failures)) failures.Add(blocked);
                    return TargetResult.Skipped;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                run?.SetStage(CleanStage.Recycling);
                failures.Add(new(target.FullName, Loc.T("Nettoyage arrêté : sélection de disque modifiée", "Cleanup stopped: disk selection changed", "清理已停止：磁盘范围发生变化")));
                return TargetResult.Skipped;
            }
            run?.SetStage(CleanStage.Recycling);
            if (checkEdge)
            {
                var edge = AutomaticCleanupPolicy.CheckEdgeActivity();
                if (edge != EdgeActivity.Idle)
                {
                    failures.Add(EdgeDeferred(target.FullName, edge));
                    return TargetResult.Skipped;
                }
            }
            if (checkIdentity && !MatchesInventory(target.FullName, identity, failures)) return TargetResult.Skipped;
            if (token.IsCancellationRequested)
            {
                failures.Add(new(target.FullName, Loc.T("Nettoyage arrêté : sélection de disque modifiée", "Cleanup stopped: disk selection changed", "清理已停止：磁盘范围发生变化")));
                return TargetResult.Skipped;
            }
            if (carefulRecycle)
            {
#if PURGE_UX_TEST
                // UX probes may simulate the Shell boundary to keep fixtures
                // isolated; explicit adapter hooks always take precedence so
                // fail-closed adapter checks stay exercised. Production always
                // uses the fail-closed adapter.
                if (!CarefulRecycleAdapter.HasTestHooks && TestMove is { } simulatedLegacy && TestMoveDetailed is null)
                {
                    var legacyError = simulatedLegacy(target.FullName);
                    if (legacyError is null) { freed += size; moved.Add(target.FullName); return TargetResult.Moved; }
                    failures.Add(new CleanFailure(target.FullName, legacyError));
                    return TargetResult.Failed;
                }
                if (!CarefulRecycleAdapter.HasTestHooks && TestMoveDetailed is { } simulatedDetailed)
                {
                    var simulated = simulatedDetailed(target.FullName);
                    if (simulated.Success) { freed += size; moved.Add(target.FullName); return TargetResult.Moved; }
                    var simulatedKind = simulated.ErrorCode is 0x20 or 0x21 ? CleanFailureKind.Sharing
                        : simulated.ErrorCode != 0 ? CleanFailureKind.MoveError : CleanFailureKind.PartialMove;
                    failures.Add(new CleanFailure(target.FullName, RecycleBin.DescribeMove(simulated) ?? "", simulatedKind,
                        simulated.ErrorCode != 0 ? simulated.ErrorCode : null,
                        MayBePartial: target is DirectoryInfo || simulated.Aborted || (simulated.ErrorCode == 0 && simulated.SourceRemains)));
                    return TargetResult.Failed;
                }
#endif
                // Recycle-only entry points never fall back to a Shell move that
                // could silently delete permanently. The adapter is fail-closed
                // on disabled/full bins and verifies the item in the Recycle Bin;
                // every refusal stays a recorded failure.
                var carefulResult = CarefulRecycleAdapter.Recycle(target.FullName, recycleEntry, scope);
                if (carefulResult.Success)
                {
                    RecordVerifiedVolume(verifiedVolumes, carefulResult.VolumeIdentity);
                    freed += size;
                    moved.Add(target.FullName);
                    return TargetResult.Moved;
                }
                var uncertain = carefulResult.Recycled ||
                    carefulResult.Error is CarefulRecycleError.OperationFailed
                        or CarefulRecycleError.OperationAborted or CarefulRecycleError.NoDeleteObserved
                        or CarefulRecycleError.PostDeleteFailed or CarefulRecycleError.RecycleTargetMissing
                        or CarefulRecycleError.RecycleTargetNotInRecycleBin or CarefulRecycleError.ComFailure
                        or CarefulRecycleError.PreDeleteTargetMismatch or CarefulRecycleError.PreDeleteRecycleFlagMissing;
                if (uncertain) RecordVerifiedVolume(verifiedVolumes, carefulResult.VolumeIdentity);
                failures.Add(new CleanFailure(target.FullName,
                    carefulResult.Detail.Length > 0 ? carefulResult.Detail : $"Careful recycle failed ({carefulResult.Error})",
                    CleanFailureKind.MoveError,
                    carefulResult.HResult != 0 ? carefulResult.HResult : null,
                    MayBePartial: uncertain, RecycleError: carefulResult.Error));
                return TargetResult.Failed;
            }
#if PURGE_UX_TEST
            if (TestMove is { } move && TestMoveDetailed is null)
            {
                var legacyError = move(target.FullName);
                if (legacyError is null) { freed += size; moved.Add(target.FullName); return TargetResult.Moved; }
                failures.Add(new CleanFailure(target.FullName, legacyError));
                return TargetResult.Failed;
            }
            var moveResult = TestMoveDetailed is { } detailed ? detailed(target.FullName) : RecycleBin.MoveToRecycleBinDetailed(target.FullName);
#else
            var moveResult = RecycleBin.MoveToRecycleBinDetailed(target.FullName);
#endif
            if (moveResult.Success)
            {
                freed += size;
                moved.Add(target.FullName);
                return TargetResult.Moved;
            }
            // An unchanged source after Shell returns does not prove that Shell
            // made no copy or partial change. Keep such errors as failures.
            var kind = moveResult.ErrorCode is 0x20 or 0x21 ? CleanFailureKind.Sharing
                : moveResult.ErrorCode != 0 ? CleanFailureKind.MoveError : CleanFailureKind.PartialMove;
            failures.Add(new CleanFailure(target.FullName, RecycleBin.DescribeMove(moveResult) ?? "", kind,
                moveResult.ErrorCode != 0 ? moveResult.ErrorCode : null,
                MayBePartial: target is DirectoryInfo || moveResult.Aborted || (moveResult.ErrorCode == 0 && moveResult.SourceRemains)));
            return TargetResult.Failed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            failures.Add(new CleanFailure(target.FullName, ex.Message));
            return TargetResult.Failed;
        }
    }

    private static readonly EnumerationOptions InspectionOptions = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
    };

    internal static CleanFailure? InspectCacheTarget(FileSystemInfo target, int minAgeHours, CancellationToken token,
        out long bytes, int entryLimit = 2048)
    {
        bytes = 0;
        var cutoff = DateTime.UtcNow.AddHours(-minAgeHours);
        var started = Stopwatch.GetTimestamp();
        var pending = new Stack<FileSystemInfo>();
        pending.Push(target);
        int discovered = 1;
        CleanFailure? unverified = null;
        try
        {
            while (pending.TryPop(out var entry))
            {
                token.ThrowIfCancellationRequested();
                if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromMilliseconds(500))
                    return unverified ?? InspectionIncomplete(target.FullName, reason: CleanRetentionReason.InspectionTimeout);

                entry.Refresh();
                if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0
                    || PathExpander.HasReparsePointAncestor(entry.FullName))
                {
                    unverified ??= InspectionIncomplete(entry.FullName);
                    continue;
                }
                if (minAgeHours > 0 && entry.LastWriteTimeUtc > cutoff)
                    return new(entry.FullName, DeletionSafetyPolicy.Describe(DeletionDecision.TooYoung), CleanFailureKind.Skipped,
                        RetentionReason: CleanRetentionReason.RecentlyModified);

                bool isDirectory = entry is DirectoryInfo;
                int code = CleanTargetIdentity.ProbeDeleteAccess(entry.FullName, isDirectory);
                if (code is 32 or 33) return new(entry.FullName, "", CleanFailureKind.SharingSkipped, code);
                if (code != 0) unverified ??= InspectionIncomplete(entry.FullName, code);

                if (entry is FileInfo file) bytes += file.Length;
                else if (entry is DirectoryInfo directory)
                {
                    foreach (var child in directory.EnumerateFileSystemInfos("*", InspectionOptions))
                    {
                        token.ThrowIfCancellationRequested();
                        if (++discovered > entryLimit)
                            return unverified ?? InspectionIncomplete(target.FullName, reason: CleanRetentionReason.InspectionLimit);
                        if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromMilliseconds(500))
                            return unverified ?? InspectionIncomplete(target.FullName, reason: CleanRetentionReason.InspectionTimeout);
                        pending.Push(child);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return unverified ?? InspectionIncomplete(target.FullName);
        }
        return unverified;
    }

    private static CleanFailure InspectionIncomplete(string path, int? code = null,
        CleanRetentionReason reason = CleanRetentionReason.Unverified) => new(path,
        Loc.T("Vérification incomplète, élément conservé", "Could not finish checking this item; it was kept", "无法完成检查，已保留此项"),
        CleanFailureKind.UnverifiedSkipped, code, RetentionReason: reason);

    private static CleanFailure EdgeDeferred(string path, EdgeActivity activity) => activity == EdgeActivity.Running
        ? new(path, Loc.T("Microsoft Edge est en cours d’exécution, le cache est conservé",
            "Microsoft Edge is running, so its cache was kept", "Microsoft Edge 正在运行，已保留它的缓存"), CleanFailureKind.AppInUseSkipped)
        : InspectionIncomplete(path);

    private static bool MatchesInventory(string path, CleanTargetIdentity? identity, List<CleanFailure> failures)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return false;
        if (identity is not null && CleanTargetIdentity.Read(path) == identity
            && !PathExpander.IsReparsePoint(path) && !PathExpander.HasReparsePointAncestor(path)) return true;
        failures.Add(new(path, Loc.T("Élément modifié ou invérifiable depuis l'inventaire", "Item changed or could not be verified since inventory", "盘点后目标已变化或无法核实"),
            RetentionReason: CleanRetentionReason.ChangedAfterPreview));
        return false;
    }

    private static string? SourceForPath(string title, string path)
    {
        try
        {
            return string.IsNullOrWhiteSpace(title) || string.Equals(title, Path.GetFileName(path.TrimEnd('\\', '/')), StringComparison.OrdinalIgnoreCase)
                ? null : title;
        }
        catch (ArgumentException) { return null; }
    }

    private static string? CacheSource(CacheItem item)
    {
        var known = RunningAppDetector.DisplayNameFor(item.Entry.Key);
        if (known is not null) return known;
        var title = item.Title?.Trim();
        return string.IsNullOrEmpty(title) || title.Equals("cache", StringComparison.OrdinalIgnoreCase)
            || title == "缓存" ? null : title;
    }

    private static void AnnotateFailures(List<CleanFailure> failures, int start, string? source, string? key,
        bool isCache, TargetResult result)
    {
        for (int i = start; i < failures.Count; i++)
        {
            var failure = failures[i];
            failures[i] = failure with
            {
                SourceName = string.IsNullOrWhiteSpace(source) ? null : source,
                SourceKey = string.IsNullOrWhiteSpace(key) ? null : key,
                IsCache = isCache,
                Kind = failure.Kind == CleanFailureKind.Other && result == TargetResult.Skipped ? CleanFailureKind.Skipped : failure.Kind,
            };
        }
    }

    internal sealed record PlannedTarget(string Title, string Path, CacheItem? Cache, FileSystemInfo? Info,
        CleanTargetIdentity? Identity, string? TemporaryRoot = null, long? EstimatedBytes = null);
    internal sealed record CleanPlan(IReadOnlyList<PlannedTarget> Targets, IReadOnlyList<CleanFailure> Failures,
        bool Automatic, bool CarefulRecycle = false);

    internal static Task<CleanPlan> PlanAsync(List<CacheItem> caches, List<(string Title, string Path)> paths,
        PathScope scope, CancellationToken token = default, bool automatic = false, TemporaryCleanupPlan? temporary = null,
        bool carefulRecycle = false) =>
        Task.Run(() => CreatePlan(caches, paths, scope, token, automatic, temporary, carefulRecycle));

    internal static CleanPlan CreatePlan(List<CacheItem> caches, List<(string Title, string Path)> paths, PathScope scope,
        CancellationToken token = default, bool automatic = false, TemporaryCleanupPlan? temporary = null,
        bool carefulRecycle = false)
    {
        var targets = new List<PlannedTarget>();
        var failures = new List<CleanFailure>();
        var edge = automatic && caches.Any(item => AutomaticCleanupPolicy.IsEdge(item.Entry) && AutomaticCleanupPolicy.Includes(item.Entry))
            ? AutomaticCleanupPolicy.CheckEdgeActivity() : EdgeActivity.Idle;
        foreach (var item in caches)
        {
            token.ThrowIfCancellationRequested();
            if (!automatic && temporary is not null && ReferenceEquals(temporary.Item, item))
            {
                targets.AddRange(temporary.Targets);
                failures.AddRange(temporary.Failures);
                continue;
            }
            if (automatic && !AutomaticCleanupPolicy.Includes(item.Entry)) continue;
            if (edge != EdgeActivity.Idle && AutomaticCleanupPolicy.IsEdge(item.Entry))
            {
                failures.Add(EdgeDeferred(item.Paths.FirstOrDefault() ?? "", edge) with
                    { SourceName = CacheSource(item), SourceKey = item.Entry.Key, IsCache = true });
                continue;
            }
            foreach (var path in item.Paths)
            {
                token.ThrowIfCancellationRequested();
                // Never enumerate a location outside the selected scope or through a link.
                if (!scope.Allows(path))
                {
                    failures.Add(new(path, Loc.T("Hors du disque sélectionné ou chemin exclu", "Outside selected disk or excluded"),
                        CleanFailureKind.Skipped, SourceName: CacheSource(item), SourceKey: item.Entry.Key, IsCache: true));
                    continue;
                }
                if (Directory.Exists(path) && (PathExpander.IsReparsePoint(path) || PathExpander.HasReparsePointAncestor(path)))
                {
                    failures.Add(new(path, DeletionSafetyPolicy.Describe(DeletionDecision.ReparsePoint),
                        CleanFailureKind.Skipped, SourceName: CacheSource(item), SourceKey: item.Entry.Key, IsCache: true));
                    continue;
                }
                foreach (var target in Targets(item, path, (failedPath, error) =>
                {
                    failures.Add(new(failedPath, error.Message, CleanFailureKind.Inventory,
                        SourceName: CacheSource(item), SourceKey: item.Entry.Key, IsCache: true));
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
        return new(targets, failures, automatic, carefulRecycle);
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
        var moves = new List<CleanMove>();
        var failures = plan.Failures.ToList();
        var verifiedVolumes = new List<CleanVolumeIdentity>();
        long freed = 0;
        // Scope and link exclusions found during inventory are skipped selections too;
        // inventory errors themselves remain a separate category.
        int skipped = plan.Failures.Count(f => IsSkipped(f.Kind)), failed = 0;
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
                int failureStart = failures.Count;
                var result = target.Cache is not null && target.Info is not null
                    ? CleanCacheTarget(target.Cache, target.Info, scope, ref freed, moved, failures, run, target.Identity, true,
                        token, plan.Automatic, target.TemporaryRoot, plan.CarefulRecycle, verifiedVolumes)
                    : CleanDirectTarget(target.Path, scope, duplicateKeepers, gitWorktrees, ref freed, moved, failures, run, target.Identity, true, token,
                        plan.CarefulRecycle, verifiedVolumes);
                AnnotateFailures(failures, failureStart, target.Cache is not null ? CacheSource(target.Cache) : SourceForPath(target.Title, target.Path),
                    target.Cache?.Entry.Key, target.Cache is not null, result);
                if (target.TemporaryRoot is not null)
                {
                    for (int i = failureStart; i < failures.Count; i++)
                        failures[i] = failures[i] with { Bytes = target.EstimatedBytes };
                }
                if (result == TargetResult.Moved) moves.Add(new(moved[^1],
                    target.Cache is not null ? CacheSource(target.Cache) : SourceForPath(target.Title, target.Path),
                    target.Cache?.Entry.Key, target.Cache is not null));
                if (result == TargetResult.Skipped) skipped++;
                else if (result == TargetResult.Failed) failed++;
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException or AccessViolationException))
            {
                failures.Add(new(target.Path, ex.Message, SourceName: target.Cache is not null ? CacheSource(target.Cache) : SourceForPath(target.Title, target.Path),
                    SourceKey: target.Cache?.Entry.Key, IsCache: target.Cache is not null));
                failed++;
            }
        }
        return new(freed, moved.Count, moved, failures, SkippedCount: skipped, FailedCount: failed, Moves: moves,
            MovedEstimatedBytes: freed, ExecutionVolumes: verifiedVolumes);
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
