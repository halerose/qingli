using PurgeWin.Models;

namespace PurgeWin.Services;

// A measured cleanup target, rather than an entire category or a contents root.
public sealed record CleanupTargetSize(string Path, long Bytes);

internal readonly record struct CleanupEstimateResult(bool Available, long CacheBytes, long DevBytes)
{
    internal long TotalBytes => CacheBytes + DevBytes;
}

internal static class CleanupEstimate
{
    internal static (long Bytes, DateTime LastModified, List<CleanupTargetSize> Targets) MeasureCacheTargets(
        CatalogEntry entry, IEnumerable<string> paths, PathScope scope, CancellationToken token,
        Func<string, IEnumerable<FileSystemInfo>>? open = null)
    {
        bool incomplete = false;
        void Invalidate() => incomplete = true;
        long bytes = 0;
        var newest = DateTime.MinValue;
        var targets = new List<CleanupTargetSize>();
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (entry.CleanMode == CleanMode.Contents)
            {
                foreach (var child in FolderSizing.StreamAgedChildren(path, entry.MinAgeHours, token,
                             incomplete: Invalidate, open: open is null ? null : () => open(path)))
                {
                    token.ThrowIfCancellationRequested();
                    if (!scope.CanDelete(child.FullName)) continue;
                    long measured = child is FileInfo file ? file.Length :
                        FolderSizing.Measure(child.FullName, token, Invalidate).Bytes;
                    bytes += measured;
                    targets.Add(new(child.FullName, measured));
                    if (child.LastWriteTime > newest) newest = child.LastWriteTime;
                }
            }
            else
            {
                var (measured, modified) = FolderSizing.Measure(path, token, Invalidate);
                bytes += measured;
                targets.Add(new(path, measured));
                if (modified > newest) newest = modified;
            }
            // The caller retains every root for deletion. Reject the entire row on a partial read.
            token.ThrowIfCancellationRequested();
            if (incomplete) return (0, DateTime.MinValue, []);
        }
        return (bytes, newest, targets);
    }

    internal static CleanupEstimateResult Calculate(
        IEnumerable<CleanupTargetSize> caches, IEnumerable<CleanupTargetSize> devTools)
    {
        var targets = caches.Select(target => (Target: target, IsCache: true))
            .Concat(devTools.Select(target => (Target: target, IsCache: false)))
            .Select(item => (Path: PathScope.Normalize(item.Target.Path), item.Target.Bytes, item.IsCache))
            .ToArray();
        if (targets.Any(target => target.Path is null || target.Bytes < 0)) return default;

        // Parents must be considered first. A contained path contributes no
        // additional bytes, even when it came from another category.
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long cacheBytes = 0, devBytes = 0;
        foreach (var target in targets.OrderBy(target => target.Path!.Length)
                     .ThenBy(target => target.Path, StringComparer.OrdinalIgnoreCase)
                     .ThenByDescending(target => target.Bytes).ThenByDescending(target => target.IsCache))
        {
            string path = target.Path!;
            bool covered = false;
            for (string? ancestor = path; ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
            {
                if (!selected.Contains(ancestor)) continue;
                covered = true;
                break;
            }
            if (covered) continue;
            selected.Add(path);
            if (target.IsCache) cacheBytes += target.Bytes;
            else devBytes += target.Bytes;
        }
        return new(true, cacheBytes, devBytes);
    }
}
