using System.Diagnostics;
using System.Globalization;
using PurgeWin.Models;
using PurgeWin.Services;

// Run only in a freshly created, independent Windows Sandbox. The caller must
// create the marker inside that guest. Never run against a user's Recycle Bin.
internal static class NativeGuest
{
    public static async Task RunAsync(string label, string marker, string output)
    {
        RequireWindowsSandboxGuest();
        const string root = @"C:\Purge62-GuestOnly";
        string markerPath = Path.Combine(root, "marker.txt");
        if (!File.Exists(markerPath) || File.ReadAllText(markerPath).Trim() != marker)
            throw new InvalidOperationException("Missing the private Sandbox marker.");
        string drive = Path.GetPathRoot(root)!;
        string data = Path.Combine(root, "data");
        if (Directory.Exists(data)) throw new InvalidOperationException("Fixture directory must be new.");
        if (RecycleBin.CountKnown(drive) != 0) throw new InvalidOperationException("Guest bin must initially be readable and empty.");
        Directory.CreateDirectory(data);
        try
        {
            var rows = new List<string>();
            foreach (string scenario in new[] { "small", "deep", "large" })
            {
                for (int n = 1; n <= 3; n++)
                {
                    string dir = Directory.CreateDirectory(Path.Combine(data, scenario + n)).FullName;
                    void Files(string folder, int count, int bytes)
                    {
                        var bytesToWrite = new byte[bytes]; new Random(62).NextBytes(bytesToWrite);
                        for (int i = 0; i < count; i++) File.WriteAllBytes(Path.Combine(folder, $"f{i:D5}"), bytesToWrite);
                    }
                    var caches = new List<CacheItem>();
                    var paths = new List<(string Title, string Path)>();
                    if (scenario == "small")
                    {
                        Files(dir, 100, 256);
                        var entry = new CatalogEntry { Key = "fixture", Mode = "contents", Paths = [dir], DisplayNameEn = "Fixture" };
                        caches.Add(new CacheItem { Entry = entry, Paths = [dir], Bytes = 0, LastModified = DateTime.Now });
                    }
                    else if (scenario == "deep")
                    {
                        for (int i = 0; i < 20; i++) Files(Directory.CreateDirectory(Path.Combine(dir, $"a{i:D2}\\b\\c\\d")).FullName, 50, 128);
                        paths.Add(("Deep", dir));
                    }
                    else
                    {
                        Files(dir, 3, 8 * 1024 * 1024);
                        paths.AddRange(Directory.GetFiles(dir).Select(p => ("Large", p)));
                    }
                    var stamps = RecycleBin.CaptureVolumeStamps([drive]);
                    if (RecycleBin.CountKnown(drive) != 0) throw new InvalidOperationException("Guest bin changed before trial.");
                    var scope = new PathScope([data]);
                    var sw = Stopwatch.StartNew();
                    long first = -1, measureStart = 0, measuring = 0, shell = 0;
                    int calls = 0;
                    var run = new CleanProgress(0);
                    run.Observer = state =>
                    {
                        if (first < 0 && state.Stage == CleanStage.Cleaning && state.Title.Length > 0) first = sw.ElapsedTicks;
                        if (state.Stage == CleanStage.Measuring) measureStart = sw.ElapsedTicks;
                        if (state.Stage == CleanStage.Recycling && measureStart != 0) { measuring += sw.ElapsedTicks - measureStart; measureStart = 0; }
                    };
                    FileDeleter.TestMoveDetailed = path =>
                    {
                        long start = sw.ElapsedTicks; calls++;
                        var result = RecycleBin.MoveToRecycleBinDetailed(path);
                        shell += sw.ElapsedTicks - start;
                        return result;
                    };
                    var plan = FileDeleter.CreatePlan(caches, paths, scope);
                    long planned = sw.ElapsedTicks;
                    var result = FileDeleter.ExecutePlan(plan, scope, run);
                    long executed = sw.ElapsedTicks;
                    long? binCount = RecycleBin.CountKnown(drive);
                    if (result.MovedCount != plan.Targets.Count || result.Failures.Count != 0 || binCount != result.MovedCount)
                        throw new InvalidOperationException($"Refusing to empty: expected {plan.Targets.Count}, moved {result.MovedCount}, bin {binCount}, failures {result.Failures.Count}.");
                    long bytes = RecycleBin.Size(drive);
                    var queryWatch = Stopwatch.StartNew();
                    for (int i = 0; i < 20; i++) { _ = RecycleBin.Size(drive); _ = RecycleBin.Count(drive); }
                    double separateQuery = queryWatch.Elapsed.TotalMilliseconds;
                    queryWatch.Restart();
                    for (int i = 0; i < 20; i++) _ = RecycleBin.CountKnown(drive);
                    double singleQuery = queryWatch.Elapsed.TotalMilliseconds;
                    long beforeEmpty = sw.ElapsedTicks;
                    var empty = await RecycleBin.EmptyAsync([drive], stamps);
                    long emptied = sw.ElapsedTicks;
                    if (empty.Failures.Count != 0 || empty.Requested != 1 || RecycleBin.CountKnown(drive) != 0)
                        throw new InvalidOperationException("Guest empty failed or was incomplete.");
                    double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
                    string F(double x) => x.ToString("F3", CultureInfo.InvariantCulture);
                    rows.Add(string.Join(',', label, scenario, n, plan.Targets.Count, calls, result.MovedCount, bytes,
                        F(Ms(planned)), F(Ms(first)), F(Ms(measuring)), F(Ms(shell)), F(Ms(executed - planned)),
                        F(Ms(emptied - beforeEmpty)), F(Ms(emptied)), F(separateQuery), F(singleQuery)));
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                }
            }
            File.AppendAllLines(output, rows);
        }
        finally
        {
            FileDeleter.TestMoveDetailed = null;
            if (Directory.Exists(data)) Directory.Delete(data, true);
        }
    }

    private static void RequireWindowsSandboxGuest()
    {
        if (!OperatingSystem.IsWindows()
            || !string.Equals(Environment.UserName, "WDAGUtilityAccount", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The native Recycle Bin probe is restricted to the default Windows Sandbox guest account (WDAGUtilityAccount).");
        }
    }
}
