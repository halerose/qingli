using PurgeWin.Models;

namespace PurgeWin.Services;

/// Port of CacheScanner: walks only the catalog, measures each match and
/// merges the locations of one entry into one row. Results stream in through
/// the callback as each entry is measured.
public static class CacheScanner
{
    public static async Task<List<CacheItem>> ScanAsync(
        Action<CacheItem>? onItem, ISet<string> excluded, CancellationToken token, IReadOnlyList<string>? activeDrives = null)
    {
        var results = new List<CacheItem>();
        var scope = new PathScope(activeDrives ?? PathScope.AvailableRoots(), excluded);
        await Task.Run(() =>
        {
            using var reads = VolumeIoGate.Shared.AcquireReads(scope.Roots, token);
            var readToken = reads.Token;
            Parallel.ForEach(CacheCatalog.Entries, new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2),
                CancellationToken = readToken,
            }, entry =>
            {
                var item = Measure(entry, scope, readToken);
                if (item is null) return;
                lock (results) results.Add(item);
                onItem?.Invoke(item);
            });
        }, token);
        return results.OrderByDescending(i => i.Bytes).ToList();
    }

    private static CacheItem? Measure(CatalogEntry entry, PathScope scope, CancellationToken token)
    {
        var paths = entry.Paths.SelectMany(template => PathExpander.ExpandInScope(template, scope))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            // A Folder-mode match that is a protected root is never offered;
            // Contents roots (like %TEMP%) stay, only their children move.
            .Where(p => entry.CleanMode == CleanMode.Contents || !DeletionSafetyPolicy.IsProtected(p))
            .Where(p => entry.CleanMode == CleanMode.Contents ? scope.Allows(p) : scope.CanDelete(p))
            .ToList();
        if (paths.Count == 0) return null;

        var (bytes, newest, cleanupTargets) = CleanupEstimate.MeasureCacheTargets(entry, paths, scope, token);
        // Empty locations are not worth a row.
        if (bytes < 64 * 1024) return null;
        return new CacheItem { Entry = entry, Paths = paths, Bytes = bytes, LastModified = newest, CleanupTargets = cleanupTargets };
    }
}
