using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

public static partial class FileDeleter
{
    internal sealed record TemporaryCleanupPlan(CacheItem Item, IReadOnlyList<PlannedTarget> Targets,
        IReadOnlyList<CleanFailure> Failures, long EstimatedBytes);

    internal static Task<TemporaryCleanupPlan> PlanTemporaryAsync(CacheItem item, PathScope scope, CancellationToken token) =>
        Task.Run(() => PlanTemporary(item, scope, token), token);

    private static TemporaryCleanupPlan PlanTemporary(CacheItem item, PathScope scope, CancellationToken token)
    {
        var targets = new List<PlannedTarget>();
        var failures = new List<CleanFailure>();
        var cutoff = DateTime.UtcNow.AddHours(-item.Entry.MinAgeHours);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string title = CacheSource(item) ?? item.Title;
        long estimatedBytes = 0;

        void Keep(CleanFailure failure, long? bytes = null) => failures.Add(failure with
        {
            SourceName = title, SourceKey = item.Entry.Key, IsCache = true, Bytes = bytes,
        });

        foreach (string path in item.Paths)
        {
            token.ThrowIfCancellationRequested();
            if (PathScope.Normalize(path) is not { } root || !scope.Allows(root) ||
                !DeletionSafetyPolicy.IsApprovedTemporaryRoot(root, item.Entry))
            {
                Keep(TemporaryProtected(path));
                continue;
            }

            var pending = new Stack<DirectoryInfo>();
            pending.Push(new(root));
            while (pending.TryPop(out var folder))
            {
                token.ThrowIfCancellationRequested();
                bool top = string.Equals(folder.FullName, root, StringComparison.OrdinalIgnoreCase);
                if (!scope.Allows(folder.FullName) || !top && DeletionSafetyPolicy.IsTemporaryLocationProtected(folder.FullName)
                    || PathExpander.IsReparsePoint(folder.FullName) || PathExpander.HasReparsePointAncestor(folder.FullName))
                {
                    Keep(TemporaryProtected(folder.FullName));
                    continue;
                }
                try
                {
                    foreach (var entry in folder.EnumerateFileSystemInfos("*", InspectionOptions))
                    {
                        token.ThrowIfCancellationRequested();
                        InspectEntry(entry, top);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Keep(InspectionIncomplete(folder.FullName));
                }
            }

            void InspectEntry(FileSystemInfo entry, bool topLevel)
            {
                string full = entry.FullName;
                long? length = null;
                try
                {
                    var attributes = entry.Attributes;
                    // Keep the same initial candidate boundary as the catalog scan.
                    if (topLevel && ((attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 ||
                        item.Entry.MinAgeHours > 0 && entry.LastWriteTimeUtc >= cutoff))
                        return;
                    if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                    {
                        Keep(TemporaryProtected(full));
                        return;
                    }
                    if (entry is DirectoryInfo directory)
                    {
                        pending.Push(directory);
                        return;
                    }
                    if (entry is not FileInfo file || !seen.Add(full)) return;
                    length = file.Length;
                    if (!scope.CanDelete(full))
                    {
                        Keep(TemporaryProtected(full), length);
                        return;
                    }
                    var decision = DeletionSafetyPolicy.EvaluateTemporaryFile(full, root, item.Entry);
                    if (decision != DeletionDecision.Allowed)
                    {
                        var failure = decision == DeletionDecision.TooYoung
                            ? new CleanFailure(full, DeletionSafetyPolicy.Describe(decision), CleanFailureKind.Skipped,
                                RetentionReason: CleanRetentionReason.RecentlyModified)
                            : decision == DeletionDecision.Missing ? InspectionIncomplete(full) : TemporaryProtected(full);
                        Keep(failure, length);
                        return;
                    }
                    if (CleanTargetIdentity.Read(full) is not { } identity)
                    {
                        Keep(InspectionIncomplete(full), length);
                        return;
                    }
                    if (InspectCacheTarget(file, item.Entry.MinAgeHours, token, out long bytes) is { } blocked)
                    {
                        Keep(blocked, length);
                        return;
                    }
                    targets.Add(new(title, full, item, file, identity, root, bytes));
                    estimatedBytes += bytes;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Keep(InspectionIncomplete(full), length);
                }
            }
        }
        return new(item, targets, failures, estimatedBytes);
    }

    private static CleanFailure TemporaryProtected(string path) => new(path,
        Loc.T("Emplacement exclu ou protégé", "Excluded or protected location", "已排除或受保护的位置"),
        CleanFailureKind.Skipped, RetentionReason: CleanRetentionReason.ProtectedLocation);
}
