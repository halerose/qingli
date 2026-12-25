using PurgeWin.Models;
using PurgeWin.Services;

internal static class CleanupEstimateTests
{
    internal static void Run(Action<string, bool> check)
    {
        var root = Directory.CreateTempSubdirectory("Purge-estimate-");
        try
        {
            var temp = root.CreateSubdirectory("Temp");
            var scratch = temp.CreateSubdirectory("NuGetScratch");
            var other = root.CreateSubdirectory("NuGet").CreateSubdirectory("v3-cache");
            File.WriteAllBytes(Path.Combine(scratch.FullName, "scratch.bin"), new byte[130_000]);
            File.WriteAllBytes(Path.Combine(temp.FullName, "aged.tmp"), new byte[70_000]);
            File.WriteAllBytes(Path.Combine(other.FullName, "http.bin"), new byte[200_000]);
            var old = DateTime.UtcNow.AddDays(-2);
            Directory.SetLastWriteTimeUtc(scratch.FullName, old);
            File.SetLastWriteTimeUtc(Path.Combine(temp.FullName, "aged.tmp"), old);
            var policy = new CatalogEntry { Mode = "contents", MinAgeHours = 24 };
            var scope = new PathScope([root.FullName]);
            var measured = CleanupEstimate.MeasureCacheTargets(policy, [temp.FullName], scope, default);
            var dev = new[] { new CleanupTargetSize(scratch.FullName, FolderSizing.Measure(scratch.FullName).Bytes),
                new CleanupTargetSize(other.FullName, FolderSizing.Measure(other.FullName).Bytes) };
            var total = CleanupEstimate.Calculate(measured.Targets, dev);
            check("Temp and NuGetScratch overlapping actual targets are counted once",
                measured.Bytes == 200_000 && total.Available && total.CacheBytes == 200_000
                && total.DevBytes == 200_000 && total.TotalBytes == 400_000);

            Directory.SetLastWriteTimeUtc(scratch.FullName, DateTime.UtcNow);
            var fresh = CleanupEstimate.MeasureCacheTargets(policy, [temp.FullName], scope, default);
            var freshTotal = CleanupEstimate.Calculate(fresh.Targets, dev);
            check("Recent temp child excluded by age is still counted as a dev target",
                fresh.Bytes == 70_000 && freshTotal.Available && freshTotal.TotalBytes == 400_000
                && freshTotal.CacheBytes == 70_000 && freshTotal.DevBytes == 330_000);

            var nested = Path.Combine(scratch.FullName, "nested");
            var ancestor = CleanupEstimate.Calculate([new(nested, 10)], [new(scratch.FullName, 130_000)]);
            check("A larger dev ancestor includes a nested cache target only once",
                ancestor.TotalBytes == 130_000 && ancestor.CacheBytes == 0 && ancestor.DevBytes == 130_000);
            var sibling = scratch.FullName + "-other";
            var aliases = CleanupEstimate.Calculate([new(scratch.FullName.ToUpperInvariant() + "\\", 130_000)],
                [new(scratch.FullName, 130_000), new(sibling, 50_000)]);
            check("Case and trailing separators deduplicate while similarly named siblings remain distinct",
                aliases.TotalBytes == 180_000);
            var excluded = CleanupEstimate.MeasureCacheTargets(policy, [temp.FullName], new PathScope([root.FullName], [scratch.FullName]), default);
            check("Excluded temp descendants do not enter the safe estimate", excluded.Targets.All(t => !PathScope.IsWithin(t.Path, scratch.FullName)));
            check("Invalid target paths do not produce a misleading total",
                !CleanupEstimate.Calculate([new("relative", 1)], []).Available);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try { CleanupEstimate.MeasureCacheTargets(policy, [temp.FullName], scope, cancelled.Token); check("Estimate scanning honours cancellation", false); }
            catch (OperationCanceledException) { check("Estimate scanning honours cancellation", true); }
        }
        finally { root.Delete(true); }
    }
}
