using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

public sealed record PermanentCacheInput(
    CatalogEntry Entry, IReadOnlyList<string> Paths, string? Title = null, long Bytes = 0,
    IReadOnlyList<CleanupTargetSize>? CleanupTargets = null);

public sealed record PermanentDevInput(
    string Id, string Title, SafetyLevel Level, PermanentSection Section,
    IReadOnlyList<string> Paths, long Bytes = 0,
    IReadOnlyList<CleanupTargetSize>? CleanupTargets = null);

public sealed record PermanentDeniedItem(
    string Title, string Path, PermanentSkipReason Reason, long? Bytes = null, string? CacheKey = null)
{
    public string ReasonText => PermanentCleanPlanner.Describe(Reason);
}

/// One inspected white-listed permanent target. The inventory and fingerprints
/// were captured before the user confirmed and are bound into the single-use
/// plan only after confirmation.
public sealed record PermanentTargetPlan(
    PermanentCandidate Candidate,
    PermanentIntent Intent,
    PermanentRule Rule,
    string DisplayTitle,
    string TargetPath,
    PermanentInventory Inventory,
    string SelectionFingerprint,
    long LogicalBytes,
    int FileCount)
{
    public PermanentSource Source => Candidate.Source;
    public string Id => Candidate.Id;
    public string InventoryFingerprint => Inventory.Fingerprint;
}

public sealed record PermanentApprovedTarget(
    PermanentTargetPlan Target,
    PermanentPolicy.ApprovedPermanentPlan Plan,
    PermanentExecutionState State);

public sealed class PermanentCleanPreparation
{
    internal PermanentCleanPreparation(
        CleanupOrigin origin, CleanupMode mode, long modeRevision, PathScope scope,
        int categoryVersion, EdgeIdleState edgeIdleState,
        IEnumerable<PermanentTargetPlan> targets, IEnumerable<PermanentDeniedItem> denied)
    {
        Origin = origin;
        Mode = mode;
        ModeRevision = modeRevision;
        Scope = scope;
        CategoryVersion = categoryVersion;
        EdgeIdleState = edgeIdleState;
        Targets = targets.ToArray();
        Denied = denied.ToArray();
    }

    public CleanupOrigin Origin { get; }
    public CleanupMode Mode { get; }
    public long ModeRevision { get; }
    public PathScope Scope { get; }
    public int CategoryVersion { get; }
    public EdgeIdleState EdgeIdleState { get; }
    public IReadOnlyList<PermanentTargetPlan> Targets { get; }
    public IReadOnlyList<PermanentDeniedItem> Denied { get; }
    public bool HasTargets => Targets.Count > 0;
    public long LogicalBytes => Targets.Sum(target => target.LogicalBytes);
    public int FileCount => Targets.Sum(target => target.FileCount);
}

/// Safe-mode permanent deletion planner. This is the only interactive path that
/// may prepare a target for PermanentDeleter, and it only does so when the
/// session is in Safe mode, the origin is interactive, the category version
/// matches, and the target path passes PermanentPolicy.Evaluate. Everything
/// else fails closed and is reported as denied/for Careful mode.
public static class PermanentCleanPlanner
{
    private const int InspectEntryLimit = 250_000;
    private static readonly TimeSpan InspectTimeout = TimeSpan.FromSeconds(60);

    public static string Describe(PermanentSkipReason reason) => reason switch
    {
        PermanentSkipReason.OnlyCarefulMode => Loc.T(
            "Uniquement en mode prudent : déplacement vers la Corbeille",
            "Only in Careful mode: moves to the Recycle Bin",
            "仅支持在谨慎模式下移入回收站"),
        PermanentSkipReason.ManualOrCheckFirst => Loc.T(
            "Nettoyage manuel ou élément « À vérifier » : utilisez le mode prudent",
            "Manual or Check first item: use Careful mode",
            "手动清理或「清理前确认」项：请切换至谨慎模式"),
        PermanentSkipReason.EdgeRunning => Loc.T(
            "Fermez Microsoft Edge pour autoriser la suppression définitive",
            "Close Microsoft Edge to allow permanent deletion",
            "关闭 Edge 后可永久清理"),
        PermanentSkipReason.EdgeUnknown => Loc.T(
            "État de Microsoft Edge non vérifiable : suppression définitive désactivée",
            "Microsoft Edge state could not be verified: permanent deletion disabled",
            "无法确认 Edge 状态，暂不可永久清理"),
        PermanentSkipReason.ExcludedSubpath => Loc.T(
            "Sous-chemin exclu de la suppression définitive",
            "Subpath excluded from permanent deletion",
            "该子路径不支持永久删除"),
        PermanentSkipReason.PolicyRejected => Loc.T(
            "Refusé par la politique de sécurité",
            "Rejected by the safety policy",
            "被安全策略拒绝"),
        PermanentSkipReason.TargetUnavailable => Loc.T(
            "Élément introuvable ou modifié",
            "Item unavailable or changed",
            "目标不可用或已变化"),
        PermanentSkipReason.InspectionFailed => Loc.T(
            "Vérification impossible ; élément conservé",
            "Safety check could not finish; item kept",
            "无法完成安全检查，已保留"),
        PermanentSkipReason.NoPermanentContent => Loc.T(
            "Aucun contenu supprimable définitivement ; les fichiers restants ne peuvent être déplacés vers la Corbeille qu’en mode prudent",
            "No content can be permanently deleted; remaining files can only be moved to the Recycle Bin in Careful mode",
            "当前无可永久清理内容，剩余文件仅支持在谨慎模式移入回收站"),
        _ => "",
    };

    public static string Describe(PermanentFailureReason reason) => reason switch
    {
        PermanentFailureReason.PreflightSkipped => Loc.T(
            "Élément ignoré lors de la vérification", "Item skipped during the safety check", "安全检查时已跳过此项"),
        PermanentFailureReason.TargetChangedOrVolumeChanged => Loc.T(
            "Élément modifié ou volume changé", "Item changed or volume changed", "目标或卷已发生变化"),
        PermanentFailureReason.AuthorizationRejected => Loc.T(
            "Suppression définitive refusée par l’autorisation",
            "Permanent deletion refused by authorization", "永久删除授权被拒绝"),
        PermanentFailureReason.UnexpectedEntry => Loc.T(
            "Nouvel élément non présent dans l’inventaire approuvé",
            "New object not present in the approved inventory", "出现未在已批准清单中的新项目"),
        PermanentFailureReason.PermanentDeleteError => Loc.T(
            "Erreur lors de la suppression définitive", "Permanent deletion error", "永久删除时出错"),
        PermanentFailureReason.SharingKept => Loc.T(
            "Fichier utilisé, conservé", "File is in use and was kept", "文件正在使用，已保留"),
        PermanentFailureReason.ReparsePointSkipped => Loc.T(
            "Lien ou jonction ignoré", "Symlink or junction skipped", "已跳过链接或联接点"),
        PermanentFailureReason.OfflineSkipped => Loc.T(
            "Fichier hors ligne ou cloud ignoré", "Offline or cloud file skipped", "已跳过脱机或云端文件"),
        PermanentFailureReason.ReadOnlySkipped => Loc.T(
            "Attribut lecture seule conservé", "Read-only attribute preserved", "保留了只读属性"),
        PermanentFailureReason.HardLinkSkipped => Loc.T(
            "Lien physique ignoré", "Hard link skipped", "已跳过硬链接"),
        PermanentFailureReason.RecentlyModifiedSkipped => Loc.T(
            "Modifié récemment, conservé", "Recently modified, kept", "近期修改，已保留"),
        PermanentFailureReason.ChangedDuringDeletion => Loc.T(
            "Élément modifié pendant la suppression, conservé",
            "Item changed during deletion and was kept", "删除期间目标已变化，已保留"),
        PermanentFailureReason.DeleteUnconfirmed => Loc.T(
            "Suppression définitive non confirmée", "Permanent deletion unconfirmed", "永久删除结果未确认"),
        PermanentFailureReason.DeleteFailed => Loc.T(
            "Suppression définitive impossible", "Could not permanently delete", "未能永久删除"),
        PermanentFailureReason.DirectoryDeleteUnconfirmed => Loc.T(
            "Suppression définitive du dossier non confirmée",
            "Directory permanent deletion unconfirmed", "文件夹永久删除结果未确认"),
        PermanentFailureReason.DirectoryDeleteFailed => Loc.T(
            "Suppression définitive du dossier impossible",
            "Could not permanently delete directory", "未能永久删除文件夹"),
        PermanentFailureReason.DirectoryKept => Loc.T(
            "Dossier conservé pendant la suppression", "Directory kept during deletion", "删除期间已保留文件夹"),
        _ => "",
    };

    public static bool IsCacheEntryCandidate(CatalogEntry? entry, EdgeIdleState edge, out PermanentSkipReason reason)
    {
        reason = PermanentSkipReason.None;
        if (entry is null)
        {
            reason = PermanentSkipReason.PolicyRejected;
            return false;
        }
        if (entry.ManualOnly)
        {
            reason = PermanentSkipReason.ManualOrCheckFirst;
            return false;
        }
        if (!string.Equals(entry.Tag, "safe", StringComparison.Ordinal))
        {
            reason = PermanentSkipReason.ManualOrCheckFirst;
            return false;
        }
        if (!PermanentPolicy.IsCacheRule(entry.Key))
        {
            reason = PermanentSkipReason.OnlyCarefulMode;
            return false;
        }
        if (PermanentPolicy.RuleRequiresEdgeIdle(PermanentSource.CacheCatalog, entry.Key))
        {
            if (edge == EdgeIdleState.Running)
            {
                reason = PermanentSkipReason.EdgeRunning;
                return false;
            }
            if (edge != EdgeIdleState.Idle)
            {
                reason = PermanentSkipReason.EdgeUnknown;
                return false;
            }
        }
        return true;
    }

    public static bool IsDevEntryCandidate(
        string? id, SafetyLevel level, PermanentSection section, out PermanentSkipReason reason)
    {
        reason = PermanentSkipReason.None;
        if (section != PermanentSection.DevGlobalCache || level != SafetyLevel.Safe
            || string.IsNullOrEmpty(id) || !PermanentPolicy.IsDevRule(id))
        {
            reason = PermanentSkipReason.OnlyCarefulMode;
            return false;
        }
        return true;
    }

    public static bool TryEvaluateCacheTarget(
        CatalogEntry entry, string? path, PermanentIntent intent,
        out PermanentCandidate? candidate, out PermanentDecision? decision)
    {
        candidate = null;
        decision = null;
        if (entry is null || path is null || intent is null) return false;
        if (!PermanentPolicy.TryCreateCandidate(
                PermanentSource.CacheCatalog, entry.Key, entry.Tag, entry.Mode,
                PermanentSection.AppCaches, path, out var created))
            return false;
        candidate = created;
        decision = PermanentPolicy.Evaluate(created, intent);
        return decision.Allowed;
    }

    public static bool TryEvaluateDevTarget(
        string? id, SafetyLevel level, PermanentSection section, string? path, PermanentIntent intent,
        out PermanentCandidate? candidate, out PermanentDecision? decision)
    {
        candidate = null;
        decision = null;
        if (string.IsNullOrEmpty(id) || path is null || intent is null) return false;
        var rawTag = level switch
        {
            SafetyLevel.Safe => "safe",
            SafetyLevel.Medium => "medium",
            _ => "unknown",
        };
        if (!PermanentPolicy.TryCreateCandidate(
                PermanentSource.DevCatalog, id, rawTag, "folder", section, path, out var created))
            return false;
        candidate = created;
        decision = PermanentPolicy.Evaluate(created, intent);
        return decision.Allowed;
    }

    /// <summary>
    /// Classifies one app-cache row for the UI: returns None only when the row
    /// has positive cleanable bytes under the permanent policy, otherwise a
    /// plain-language restriction reason. This is the single source of truth
    /// shared with the selection/button accounting.
    /// </summary>
    public static PermanentSkipReason ClassifyCacheEntry(
        CatalogEntry? entry, IReadOnlyList<string>? paths, IReadOnlyList<CleanupTargetSize>? targets,
        long scannedBytes, EdgeIdleState edge, PermanentIntent intent)
    {
        if (entry is null || entry.ManualOnly) return PermanentSkipReason.None;
        if (!string.Equals(entry.Tag, "safe", StringComparison.Ordinal))
            return PermanentSkipReason.OnlyCarefulMode;
        if (!PermanentPolicy.IsCacheRule(entry.Key))
            return PermanentSkipReason.OnlyCarefulMode;
        if (PermanentPolicy.RuleRequiresEdgeIdle(PermanentSource.CacheCatalog, entry.Key))
        {
            if (edge == EdgeIdleState.Running) return PermanentSkipReason.EdgeRunning;
            if (edge != EdgeIdleState.Idle) return PermanentSkipReason.EdgeUnknown;
        }
        if (paths is null || paths.Count == 0) return PermanentSkipReason.OnlyCarefulMode;
        bool anyEligible = paths.Any(path => TryEvaluateCacheTarget(entry, path, intent, out _, out _))
            || (targets?.Any(target => TryEvaluateCacheTarget(entry, target.Path, intent, out _, out _)) ?? false);
        if (!anyEligible) return PermanentSkipReason.OnlyCarefulMode;
        return CacheRowCleanableBytes(entry, paths, targets, scannedBytes, CleanupMode.Safe, intent) > 0
            ? PermanentSkipReason.None : PermanentSkipReason.NoPermanentContent;
    }

    public static PermanentSkipReason ClassifyDevEntry(
        string? id, SafetyLevel level, PermanentSection section,
        IReadOnlyList<string>? paths, IReadOnlyList<CleanupTargetSize>? targets, long scannedBytes,
        PermanentIntent intent)
    {
        if (!IsDevEntryCandidate(id, level, section, out _)) return PermanentSkipReason.OnlyCarefulMode;
        if (paths is null || paths.Count == 0) return PermanentSkipReason.OnlyCarefulMode;
        bool anyEligible = paths.Any(path => TryEvaluateDevTarget(id, level, section, path, intent, out _, out _))
            || (targets?.Any(target => TryEvaluateDevTarget(id, level, section, target.Path, intent, out _, out _)) ?? false);
        if (!anyEligible) return PermanentSkipReason.OnlyCarefulMode;
        return DevRowCleanableBytes(id, level, section, paths, targets, scannedBytes, CleanupMode.Safe, intent) > 0
            ? PermanentSkipReason.None : PermanentSkipReason.NoPermanentContent;
    }

    public static PermanentCleanPreparation Build(
        CleanupOrigin origin,
        CleanupMode mode,
        long modeRevision,
        PathScope? scope,
        int categoryVersion,
        EdgeIdleState edgeIdleState,
        IEnumerable<PermanentCacheInput>? caches = null,
        IEnumerable<PermanentDevInput>? dev = null,
        CancellationToken token = default)
    {
        var snapshotScope = SnapshotScope(scope);
        var targets = new List<PermanentTargetPlan>();
        var denied = new List<PermanentDeniedItem>();
        var empty = new PermanentCleanPreparation(
            origin, mode, modeRevision, snapshotScope, categoryVersion, edgeIdleState, targets, denied);
        if (mode != CleanupMode.Safe || !CleanupEntryPointPolicy.IsInteractiveOrigin(origin)
            || !CleanupEntryPointPolicy.AllowsPermanentDeletion(origin, mode)
            || categoryVersion != PermanentPolicy.CategoryVersion
            || snapshotScope.Roots.Count == 0)
            return empty;

        var intent = new PermanentIntent(origin, mode, modeRevision, snapshotScope, categoryVersion, edgeIdleState);
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var input in caches ?? [])
        {
            token.ThrowIfCancellationRequested();
            var title = string.IsNullOrWhiteSpace(input.Title)
                ? input.Entry?.DisplayName ?? "" : input.Title!;
            var paths = input.Paths ?? [];
            var pathBytes = MapPathBytes(paths, input.CleanupTargets);
            if (input.Entry is null)
            {
                AddEntryDenied(denied, title, paths, PermanentSkipReason.PolicyRejected, pathBytes);
                continue;
            }
            if (input.Entry.ManualOnly)
            {
                AddEntryDenied(denied, title, paths, PermanentSkipReason.ManualOrCheckFirst, pathBytes, input.Entry.Key);
                continue;
            }
            if (!string.Equals(input.Entry.Tag, "safe", StringComparison.Ordinal))
            {
                AddEntryDenied(denied, title, paths, PermanentSkipReason.ManualOrCheckFirst, pathBytes, input.Entry.Key);
                continue;
            }
            if (!PermanentPolicy.IsCacheRule(input.Entry.Key))
            {
                AddEntryDenied(denied, title, paths, PermanentSkipReason.OnlyCarefulMode, pathBytes, input.Entry.Key);
                continue;
            }
            if (paths.Count == 0)
            {
                denied.Add(new(title, "", PermanentSkipReason.TargetUnavailable, CacheKey: input.Entry.Key));
                continue;
            }
            foreach (var rawPath in paths)
            {
                token.ThrowIfCancellationRequested();
                CollectCacheTarget(
                    input, title, rawPath, intent, token, seenTargets, targets, denied, pathBytes);
            }
        }

        foreach (var input in dev ?? [])
        {
            token.ThrowIfCancellationRequested();
            var paths = input.Paths ?? [];
            var pathBytes = MapPathBytes(paths, input.CleanupTargets);
            if (!IsDevEntryCandidate(input.Id, input.Level, input.Section, out _))
            {
                AddEntryDenied(denied, input.Title, paths, PermanentSkipReason.OnlyCarefulMode, pathBytes);
                continue;
            }
            if (paths.Count == 0)
            {
                denied.Add(new(input.Title, "", PermanentSkipReason.TargetUnavailable));
                continue;
            }
            foreach (var rawPath in paths)
            {
                token.ThrowIfCancellationRequested();
                CollectDevTarget(input, rawPath, intent, token, seenTargets, targets, denied, pathBytes);
            }
        }

        return new PermanentCleanPreparation(
            origin, mode, modeRevision, snapshotScope, categoryVersion, edgeIdleState, targets, denied);
    }

    /// <summary>
    /// Attributes each measured cleanup target to the most specific row path
    /// that contains it so every denied path records only its own measured
    /// capacity (never the whole-row scanned total and never twice).
    /// </summary>
    private static Dictionary<string, long> MapPathBytes(
        IReadOnlyList<string>? paths, IReadOnlyList<CleanupTargetSize>? targets)
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (paths is null || paths.Count == 0 || targets is null || targets.Count == 0) return result;
        var rowPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in paths)
        {
            var normalized = PathScope.Normalize(raw);
            if (normalized is not null) rowPaths.Add(normalized);
        }
        if (rowPaths.Count == 0) return result;
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets)
        {
            if (target is null) continue;
            var targetPath = PathScope.Normalize(target.Path);
            if (targetPath is null || !seenTargets.Add(targetPath)) continue;
            string? owner = null;
            foreach (var candidate in rowPaths)
            {
                if (owner is not null && candidate.Length <= owner.Length) continue;
                if (PathScope.IsWithin(targetPath, candidate)) owner = candidate;
            }
            if (owner is null) continue;
            long bytes = Math.Max(0, target.Bytes);
            result[owner] = SaturatingAdd(result.TryGetValue(owner, out var current) ? current : 0, bytes);
        }
        return result;
    }

    private static long? LookupPathBytes(Dictionary<string, long> pathBytes, string? rawPath)
    {
        var normalized = PathScope.Normalize(rawPath);
        return normalized is not null && pathBytes.TryGetValue(normalized, out var bytes) ? bytes : null;
    }

    private static void AddEntryDenied(List<PermanentDeniedItem> denied, string title,
        IReadOnlyList<string> paths, PermanentSkipReason reason, Dictionary<string, long> pathBytes,
        string? cacheKey = null)
    {
        if (paths.Count == 0)
        {
            denied.Add(new(title, "", reason, CacheKey: cacheKey));
            return;
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawPath in paths)
        {
            var path = PathScope.Normalize(rawPath) ?? rawPath ?? "";
            if (!seen.Add(path)) continue;
            denied.Add(new(title, path, reason, LookupPathBytes(pathBytes, rawPath), cacheKey));
        }
    }

    private static void CollectCacheTarget(
        PermanentCacheInput input, string title, string rawPath, PermanentIntent intent,
        CancellationToken token, HashSet<string> seenTargets,
        List<PermanentTargetPlan> targets, List<PermanentDeniedItem> denied,
        Dictionary<string, long> pathBytes)
    {
        var path = PathScope.Normalize(rawPath);
        if (path is null)
        {
            denied.Add(new(title, rawPath ?? "", PermanentSkipReason.TargetUnavailable,
                LookupPathBytes(pathBytes, rawPath), input.Entry?.Key));
            return;
        }
        var measuredBytes = LookupPathBytes(pathBytes, path);
        if (!TryEvaluateCacheTarget(input.Entry, path, intent, out var candidate, out var decision)
            || candidate is null || decision is null)
        {
            var reason = decision is not null
                ? MapDenyReason(decision.Reason)
                : PermanentSkipReason.OnlyCarefulMode;
            denied.Add(new(title, path, reason, measuredBytes, input.Entry?.Key));
            return;
        }
        if (seenTargets.Contains(path)) return;
        var inspection = InspectTarget(path, token);
        if (inspection.Failure is not null)
        {
            denied.Add(new(title, path, inspection.Failure.Value, measuredBytes, input.Entry?.Key));
            return;
        }
        if (!seenTargets.Add(path)) return;
        var inventory = inspection.Inventory!;
        targets.Add(new PermanentTargetPlan(
            candidate, intent, decision.Rule!, title, inventory.TargetPath, inventory,
            PermanentPolicy.ComputeSelectionFingerprint(candidate),
            SumLeafBytes(inventory), inventory.Leaves.Length));
    }

    private static void CollectDevTarget(
        PermanentDevInput input, string rawPath, PermanentIntent intent,
        CancellationToken token, HashSet<string> seenTargets,
        List<PermanentTargetPlan> targets, List<PermanentDeniedItem> denied,
        Dictionary<string, long> pathBytes)
    {
        var path = PathScope.Normalize(rawPath);
        if (path is null)
        {
            denied.Add(new(input.Title, rawPath ?? "", PermanentSkipReason.TargetUnavailable,
                LookupPathBytes(pathBytes, rawPath)));
            return;
        }
        var measuredBytes = LookupPathBytes(pathBytes, path);
        if (!TryEvaluateDevTarget(
                input.Id, input.Level, input.Section, path, intent, out var candidate, out var decision)
            || candidate is null || decision is null)
        {
            var reason = decision is not null
                ? MapDenyReason(decision.Reason)
                : PermanentSkipReason.OnlyCarefulMode;
            denied.Add(new(input.Title, path, reason, measuredBytes));
            return;
        }
        if (seenTargets.Contains(path)) return;
        var inspection = InspectTarget(path, token);
        if (inspection.Failure is not null)
        {
            denied.Add(new(input.Title, path, inspection.Failure.Value, measuredBytes));
            return;
        }
        if (!seenTargets.Add(path)) return;
        var inventory = inspection.Inventory!;
        targets.Add(new PermanentTargetPlan(
            candidate, intent, decision.Rule!, input.Title, inventory.TargetPath, inventory,
            PermanentPolicy.ComputeSelectionFingerprint(candidate),
            SumLeafBytes(inventory), inventory.Leaves.Length));
    }

    private readonly record struct InspectOutcome(PermanentInventory? Inventory, PermanentSkipReason? Failure);

    private static InspectOutcome InspectTarget(string path, CancellationToken token)
    {
        var options = new PermanentInspectOptions
        {
            MinimumAge = TimeSpan.Zero,
            EntryLimit = InspectEntryLimit,
            Timeout = InspectTimeout,
        };
        PermanentInspectResult result;
        try
        {
            result = PermanentDeleter.Inspect(path, options, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return new InspectOutcome(null, PermanentSkipReason.InspectionFailed);
        }
        if (result.Success && result.Inventory is not null)
            return new InspectOutcome(result.Inventory, null);
        return result.Failure?.Kind switch
        {
            PermanentIssueKind.Cancelled when token.IsCancellationRequested => throw new OperationCanceledException(token),
            PermanentIssueKind.InvalidTarget or PermanentIssueKind.TargetChanged or PermanentIssueKind.VolumeChanged
                or PermanentIssueKind.AuthorizationRejected => new InspectOutcome(null, PermanentSkipReason.TargetUnavailable),
            _ => new InspectOutcome(null, PermanentSkipReason.InspectionFailed),
        };
    }

    private static long SumLeafBytes(PermanentInventory inventory)
    {
        long total = 0;
        foreach (var leaf in inventory.Leaves)
        {
            try { total = checked(total + leaf.Length); }
            catch (OverflowException) { return long.MaxValue; }
        }
        return total;
    }

    private static PermanentSkipReason MapDenyReason(PermanentDenyReason reason) => reason switch
    {
        PermanentDenyReason.EdgeRunning => PermanentSkipReason.EdgeRunning,
        PermanentDenyReason.EdgeUnknown => PermanentSkipReason.EdgeUnknown,
        PermanentDenyReason.ExcludedSubpath => PermanentSkipReason.ExcludedSubpath,
        PermanentDenyReason.ManualOnly or PermanentDenyReason.TagNotSafe => PermanentSkipReason.ManualOrCheckFirst,
        PermanentDenyReason.UnknownId or PermanentDenyReason.ForbiddenId or PermanentDenyReason.UnknownSource
            or PermanentDenyReason.SectionNotEligible => PermanentSkipReason.OnlyCarefulMode,
        _ => PermanentSkipReason.PolicyRejected,
    };

    private static PathScope SnapshotScope(PathScope? scope) =>
        scope is null ? new PathScope([]) : new PathScope(scope.Roots.ToArray(), scope.Excluded.ToArray());

    private static bool SamePathSet(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (left.Count != right.Count) return false;
        var set = new HashSet<string>(left, StringComparer.OrdinalIgnoreCase);
        return right.All(set.Contains);
    }

    /// <summary>
    /// Issues one single-use ApprovedPermanentPlan per prepared target only
    /// after the user explicitly confirmed. Any mismatch in mode revision,
    /// category version, required Edge idle state, scope roots or exclusions approves nothing.
    /// </summary>
    public static IReadOnlyList<PermanentApprovedTarget>? ApproveAll(
        PermanentCleanPreparation? preparation,
        long currentModeRevision,
        PathScope? currentScope,
        int categoryVersion,
        EdgeIdleState currentEdgeIdleState)
    {
        if (preparation is null) return null;
        if (preparation.Mode != CleanupMode.Safe || preparation.Targets.Count == 0) return [];
        if (currentModeRevision != preparation.ModeRevision
            || categoryVersion != preparation.CategoryVersion
            || (currentEdgeIdleState != EdgeIdleState.Idle
                && preparation.Targets.Any(target => target.Rule.RequiresEdgeIdle)))
            return null;
        if (currentScope is null
            || !SamePathSet(preparation.Scope.Roots, currentScope.Roots)
            || !SamePathSet(preparation.Scope.Excluded, currentScope.Excluded))
            return null;
        var approved = new List<PermanentApprovedTarget>(preparation.Targets.Count);
        foreach (var target in preparation.Targets)
        {
            var plan = PermanentPolicy.Approve(
                target.Candidate, target.Intent, target.SelectionFingerprint, target.Inventory.Fingerprint);
            if (plan is null) return null;
            var state = new PermanentExecutionState(
                preparation.Origin, CleanupMode.Safe, preparation.ModeRevision, preparation.Scope,
                preparation.CategoryVersion, currentEdgeIdleState, plan.SelectionFingerprint);
            approved.Add(new PermanentApprovedTarget(target, plan, state));
        }
        return approved;
    }

    public static CleanOutcome ToCleanOutcome(PermanentTargetPlan target, PermanentDeleteOutcome outcome)
    {
        var failures = new List<CleanFailure>();
        var isCache = target.Source == PermanentSource.CacheCatalog;
        string FullPath(IReadOnlyList<string> segments)
        {
            if (segments.Count == 0) return target.TargetPath;
            var combined = target.TargetPath;
            foreach (var segment in segments) combined = Path.Combine(combined, segment);
            return combined;
        }

        void AddFailure(string path, string reason, CleanFailureKind kind, int? code = null,
            bool mayBePartial = false, long? bytes = null, PermanentFailureReason? failureReason = null) =>
            failures.Add(new CleanFailure(path, reason, kind, code, target.DisplayTitle, target.Id, isCache,
                mayBePartial, bytes, FailureReason: failureReason));

        if (outcome.Issues.Length > 0)
        {
            foreach (var issue in outcome.Issues)
            {
                var path = FullPath(issue.RelativeSegments);
                switch (issue.Kind)
                {
                    case PermanentIssueKind.PreflightSkipped:
                        AddFailure(path, Describe(PermanentFailureReason.PreflightSkipped),
                            CleanFailureKind.Skipped, failureReason: PermanentFailureReason.PreflightSkipped);
                        break;
                    case PermanentIssueKind.Cancelled:
                        break;
                    case PermanentIssueKind.TargetChanged or PermanentIssueKind.VolumeChanged:
                        AddFailure(path, Describe(PermanentFailureReason.TargetChangedOrVolumeChanged),
                            CleanFailureKind.PermanentDeleteFailed,
                            failureReason: PermanentFailureReason.TargetChangedOrVolumeChanged);
                        break;
                    case PermanentIssueKind.AuthorizationRejected:
                        AddFailure(path, Describe(PermanentFailureReason.AuthorizationRejected),
                            CleanFailureKind.PermanentDeleteFailed,
                            failureReason: PermanentFailureReason.AuthorizationRejected);
                        break;
                    case PermanentIssueKind.UnexpectedEntry:
                        AddFailure(path, Describe(PermanentFailureReason.UnexpectedEntry),
                            CleanFailureKind.PermanentDeleteFailed,
                            failureReason: PermanentFailureReason.UnexpectedEntry);
                        break;
                    default:
                        AddFailure(path, Describe(PermanentFailureReason.PermanentDeleteError),
                            CleanFailureKind.PermanentDeleteFailed,
                            failureReason: PermanentFailureReason.PermanentDeleteError);
                        break;
                }
            }
        }

        foreach (var leaf in outcome.Leaves)
        {
            if (leaf.Status == PermanentLeafStatus.Deleted || leaf.Status == PermanentLeafStatus.Missing)
                continue;
            var path = FullPath(leaf.RelativeSegments);
            switch (leaf.Status)
            {
                case PermanentLeafStatus.SharingSkipped:
                    AddFailure(path, Describe(PermanentFailureReason.SharingKept),
                        CleanFailureKind.SharingSkipped, leaf.NativeError, bytes: leaf.Length,
                        failureReason: PermanentFailureReason.SharingKept);
                    break;
                case PermanentLeafStatus.SkippedReparsePoint:
                    AddFailure(path, Describe(PermanentFailureReason.ReparsePointSkipped),
                        CleanFailureKind.Skipped, bytes: leaf.Length,
                        failureReason: PermanentFailureReason.ReparsePointSkipped);
                    break;
                case PermanentLeafStatus.SkippedOffline:
                    AddFailure(path, Describe(PermanentFailureReason.OfflineSkipped),
                        CleanFailureKind.Skipped, bytes: leaf.Length,
                        failureReason: PermanentFailureReason.OfflineSkipped);
                    break;
                case PermanentLeafStatus.SkippedReadOnly:
                    AddFailure(path, Describe(PermanentFailureReason.ReadOnlySkipped),
                        CleanFailureKind.Skipped, bytes: leaf.Length,
                        failureReason: PermanentFailureReason.ReadOnlySkipped);
                    break;
                case PermanentLeafStatus.SkippedHardLink:
                    AddFailure(path, Describe(PermanentFailureReason.HardLinkSkipped),
                        CleanFailureKind.Skipped, bytes: leaf.Length,
                        failureReason: PermanentFailureReason.HardLinkSkipped);
                    break;
                case PermanentLeafStatus.SkippedTooYoung:
                    AddFailure(path, Describe(PermanentFailureReason.RecentlyModifiedSkipped),
                        CleanFailureKind.Skipped, bytes: leaf.Length,
                        failureReason: PermanentFailureReason.RecentlyModifiedSkipped);
                    break;
                case PermanentLeafStatus.SkippedChanged or PermanentLeafStatus.SkippedParentChanged
                    or PermanentLeafStatus.SkippedAttributeFailure or PermanentLeafStatus.Cancelled:
                    AddFailure(path, Describe(PermanentFailureReason.ChangedDuringDeletion),
                        CleanFailureKind.Skipped, leaf.NativeError, bytes: leaf.Length,
                        failureReason: PermanentFailureReason.ChangedDuringDeletion);
                    break;
                case PermanentLeafStatus.DeletePending or PermanentLeafStatus.ReplacedAfterDelete
                    or PermanentLeafStatus.UnknownState or PermanentLeafStatus.ExternalDeletePending:
                    AddFailure(path, Describe(PermanentFailureReason.DeleteUnconfirmed),
                        CleanFailureKind.PermanentDeletePartial, leaf.NativeError, mayBePartial: true, bytes: leaf.Length,
                        failureReason: PermanentFailureReason.DeleteUnconfirmed);
                    break;
                default:
                    AddFailure(path, Describe(PermanentFailureReason.DeleteFailed),
                        CleanFailureKind.PermanentDeleteFailed, leaf.NativeError, bytes: leaf.Length,
                        failureReason: PermanentFailureReason.DeleteFailed);
                    break;
            }
        }

        foreach (var directory in outcome.Directories)
        {
            if (directory.Status is PermanentDirectoryStatus.Removed or PermanentDirectoryStatus.Missing)
                continue;
            var path = FullPath(directory.RelativeSegments);
            switch (directory.Status)
            {
                case PermanentDirectoryStatus.DeletePending or PermanentDirectoryStatus.ReplacedAfterDelete
                    or PermanentDirectoryStatus.UnknownState or PermanentDirectoryStatus.ExternalDeletePending:
                    AddFailure(path, Describe(PermanentFailureReason.DirectoryDeleteUnconfirmed),
                        CleanFailureKind.PermanentDeletePartial, directory.NativeError, mayBePartial: true,
                        failureReason: PermanentFailureReason.DirectoryDeleteUnconfirmed);
                    break;
                case PermanentDirectoryStatus.AccessDenied or PermanentDirectoryStatus.EnumerationError
                    or PermanentDirectoryStatus.Failed:
                    AddFailure(path, Describe(PermanentFailureReason.DirectoryDeleteFailed),
                        CleanFailureKind.PermanentDeleteFailed, directory.NativeError,
                        failureReason: PermanentFailureReason.DirectoryDeleteFailed);
                    break;
                default:
                    AddFailure(path, Describe(PermanentFailureReason.DirectoryKept),
                        CleanFailureKind.Skipped, directory.NativeError,
                        failureReason: PermanentFailureReason.DirectoryKept);
                    break;
            }
        }

        bool hasPartialFailure = failures.Any(failure => failure.MayBePartial);
        int skippedCount = failures.Count(failure => IsSkipped(failure.Kind));
        int failedCount = failures.Count(failure => !IsSkipped(failure.Kind));
        return new CleanOutcome(
            0, 0, [], failures,
            SkippedCount: skippedCount,
            FailedCount: failedCount,
            Moves: [],
            IsMaintenance: false,
            IsMixedUninstall: false,
            Action: CleanAction.PermanentDelete,
            DeletedCount: outcome.DeletedCount,
            DeletedLogicalBytes: outcome.DeletedBytes,
            MovedEstimatedBytes: 0,
            Volumes: null,
            Cancelled: outcome.Cancelled,
            UnknownCount: 0,
            MayBePartial: outcome.MayBePartial || hasPartialFailure);
    }

    public static CleanOutcome CombineOutcomes(IReadOnlyList<CleanOutcome> outcomes, bool cancelled)
    {
        if (outcomes.Count == 0)
            return new CleanOutcome(0, 0, [], [], Action: CleanAction.PermanentDelete, Cancelled: cancelled);
        var failures = outcomes.SelectMany(outcome => outcome.Failures).ToList();
        int skipped = outcomes.Sum(outcome => outcome.SkippedCount ?? 0);
        int failed = outcomes.Sum(outcome => outcome.FailedCount ?? 0);
        return new CleanOutcome(
            0, 0, [], failures,
            SkippedCount: skipped,
            FailedCount: failed,
            Moves: [],
            IsMaintenance: false,
            IsMixedUninstall: false,
            Action: CleanAction.PermanentDelete,
            DeletedCount: outcomes.Sum(outcome => outcome.DeletedCount),
            DeletedLogicalBytes: outcomes.Sum(outcome => outcome.DeletedLogicalBytes),
            MovedEstimatedBytes: 0,
            Volumes: null,
            Cancelled: cancelled || outcomes.Any(outcome => outcome.Cancelled),
            UnknownCount: 0,
            MayBePartial: outcomes.Any(outcome => outcome.MayBePartial)
                || failures.Any(failure => failure.MayBePartial));
    }

    private static bool IsSkipped(CleanFailureKind kind) => kind is
        CleanFailureKind.Skipped or CleanFailureKind.SharingSkipped
        or CleanFailureKind.AppInUseSkipped or CleanFailureKind.UnverifiedSkipped;

    /// <summary>
    /// Records one allowlisted target refused immediately before consumption
    /// (for example Edge started or its idle state became unknown).
    /// </summary>
    public static CleanOutcome SkippedOutcome(PermanentTargetPlan target, PermanentSkipReason reason)
    {
        var isCache = target.Source == PermanentSource.CacheCatalog;
        var kind = reason switch
        {
            PermanentSkipReason.EdgeRunning => CleanFailureKind.AppInUseSkipped,
            PermanentSkipReason.EdgeUnknown or PermanentSkipReason.InspectionFailed => CleanFailureKind.UnverifiedSkipped,
            _ => CleanFailureKind.Skipped,
        };
        var retention = reason switch
        {
            PermanentSkipReason.EdgeRunning => CleanRetentionReason.InUse,
            PermanentSkipReason.EdgeUnknown or PermanentSkipReason.InspectionFailed => CleanRetentionReason.Unverified,
            _ => CleanRetentionReason.ProtectedLocation,
        };
        var failure = new CleanFailure(target.TargetPath, Describe(reason), kind,
            SourceName: target.DisplayTitle, SourceKey: target.Id, IsCache: isCache,
            RetentionReason: retention, SkipReason: reason);
        return new CleanOutcome(0, 0, [], [failure], SkippedCount: 1, FailedCount: 0,
            IsMaintenance: false, IsMixedUninstall: false, Action: CleanAction.PermanentDelete);
    }

    /// <summary>
    /// Merges the items denied during the background preparation into the
    /// permanent deletion outcome and history as independent skipped entries.
    /// </summary>
    public static CleanOutcome IncludeDenied(CleanOutcome outcome, IReadOnlyList<PermanentDeniedItem>? denied)
    {
        if (denied is null || denied.Count == 0) return outcome;
        var failures = new List<CleanFailure>(outcome.Failures);
        foreach (var item in denied)
        {
            var (kind, retention) = item.Reason switch
            {
                PermanentSkipReason.EdgeRunning => (CleanFailureKind.AppInUseSkipped, CleanRetentionReason.InUse),
                PermanentSkipReason.EdgeUnknown => (CleanFailureKind.UnverifiedSkipped, CleanRetentionReason.Unverified),
                PermanentSkipReason.InspectionFailed => (CleanFailureKind.UnverifiedSkipped, CleanRetentionReason.Unverified),
                PermanentSkipReason.TargetUnavailable => (CleanFailureKind.Skipped, CleanRetentionReason.ChangedAfterPreview),
                _ => (CleanFailureKind.Skipped, CleanRetentionReason.ProtectedLocation),
            };
            failures.Add(new CleanFailure(
                string.IsNullOrWhiteSpace(item.Path) ? item.Title : item.Path,
                item.ReasonText, kind,
                SourceName: string.IsNullOrWhiteSpace(item.Title) ? null : item.Title,
                SourceKey: item.CacheKey, IsCache: item.CacheKey is not null,
                Bytes: item.Bytes,
                RetentionReason: retention,
                SkipReason: item.Reason));
        }
        return outcome with
        {
            Failures = failures,
            SkippedCount = (outcome.SkippedCount ?? 0) + denied.Count,
        };
    }

    private static long SaturatingAdd(long left, long right)
    {
        try { return checked(left + right); }
        catch (OverflowException) { return long.MaxValue; }
    }

    /// <summary>
    /// Returns the bytes a cache row may permanently delete in the given mode,
    /// summing only per-path targets that pass the compiled permanent policy.
    /// Scanned bytes are returned untouched in Careful mode.
    /// </summary>
    internal static long CacheRowCleanableBytes(
        CatalogEntry? entry, IReadOnlyList<string>? paths,
        IReadOnlyList<CleanupTargetSize>? targets, long scannedBytes,
        CleanupMode mode, PermanentIntent? safeIntent)
    {
        long scanned = Math.Max(0, scannedBytes);
        if (mode != CleanupMode.Safe) return scanned;
        if (entry is null || safeIntent is null || safeIntent.Mode != CleanupMode.Safe) return 0;
        if (targets is not null)
        {
            long total = 0;
            foreach (var target in targets)
            {
                if (target.Bytes <= 0) continue;
                if (TryEvaluateCacheTarget(entry, target.Path, safeIntent, out _, out _))
                    total = SaturatingAdd(total, target.Bytes);
            }
            return total;
        }
        if (paths is null || paths.Count == 0) return 0;
        foreach (var path in paths)
            if (!TryEvaluateCacheTarget(entry, path, safeIntent, out _, out _)) return 0;
        return scanned;
    }

    /// <summary>
    /// Returns the bytes a developer cache row may permanently delete in the
    /// given mode, excluding disabled rows and forbidden subpaths per path.
    /// Scanned bytes are returned untouched in Careful mode.
    /// </summary>
    internal static long DevRowCleanableBytes(
        string? id, SafetyLevel level, PermanentSection section,
        IReadOnlyList<string>? paths, IReadOnlyList<CleanupTargetSize>? targets, long scannedBytes,
        CleanupMode mode, PermanentIntent? safeIntent)
    {
        long scanned = Math.Max(0, scannedBytes);
        if (mode != CleanupMode.Safe) return scanned;
        if (safeIntent is null || safeIntent.Mode != CleanupMode.Safe
            || !IsDevEntryCandidate(id, level, section, out _)) return 0;
        if (targets is not null)
        {
            long total = 0;
            foreach (var target in targets)
            {
                if (target.Bytes <= 0) continue;
                if (TryEvaluateDevTarget(id, level, section, target.Path, safeIntent, out _, out _))
                    total = SaturatingAdd(total, target.Bytes);
            }
            return total;
        }
        if (paths is null || paths.Count == 0) return 0;
        foreach (var path in paths)
            if (!TryEvaluateDevTarget(id, level, section, path, safeIntent, out _, out _)) return 0;
        return scanned;
    }
}
