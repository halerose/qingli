using System.Diagnostics;
using System.Globalization;
using PurgeWin.Models;
using PurgeWin.Services;

if (args.Length == 4 && args[0] == "--native-guest")
{
    await NativeGuest.RunAsync(args[1], args[2], args[3]);
    return;
}

// The only move substitute is a same-volume rename into this run's private archive.
// This executable never calls the host's Recycle Bin for the benchmark.
if (args.Length != 4) throw new ArgumentException("scenario label repetition output.csv");
string scenario = args[0], label = args[1], repetition = args[2], output = Path.GetFullPath(args[3]);
string root = Path.Combine(Path.GetTempPath(), "Purge62-" + Guid.NewGuid().ToString("N"));
string data = Path.Combine(root, "data"), archive = Path.Combine(root, "archive");
Directory.CreateDirectory(data);
Directory.CreateDirectory(archive);
try
{
    var entries = new List<CatalogEntry>();
    var paths = new List<(string Title, string Path)>();
    var caches = new List<CacheItem>();
    string MakeDir(string relative) => Directory.CreateDirectory(Path.Combine(data, relative)).FullName;
    void Files(string dir, int count, int bytes)
    {
        var content = new byte[bytes];
        new Random(62).NextBytes(content);
        for (int i = 0; i < count; i++) File.WriteAllBytes(Path.Combine(dir, $"f{i:D5}.dat"), content);
    }
    CacheItem Cache(string path, string mode)
    {
        var entry = new CatalogEntry { Key = "perf-fixture", DisplayNameEn = "Fixture", Tag = "safe", Mode = mode, Paths = [path] };
        entries.Add(entry);
        return new CacheItem { Entry = entry, Paths = [path], Bytes = 0, LastModified = DateTime.Now };
    }
    if (scenario == "small")
    {
        var dir = MakeDir("small"); Files(dir, 800, 256); caches.Add(Cache(dir, "contents"));
    }
    else if (scenario is "deep" or "cancel")
    {
        var dir = MakeDir("deep");
        for (int i = 0; i < 60; i++) Files(Directory.CreateDirectory(Path.Combine(dir, $"a{i:D2}\\b\\c\\d")).FullName, 100, 128);
        paths.Add(("Deep", dir));
    }
    else if (scenario == "large")
    {
        var dir = MakeDir("large"); Files(dir, 3, 8 * 1024 * 1024);
        paths.AddRange(Directory.GetFiles(dir).Select(p => ("Large", p)));
    }
    else if (scenario == "catalog")
    {
        for (int i = 0; i < 40; i++) { var dir = MakeDir($"catalog\\d{i:D2}"); Files(dir, 100, 1024); Cache(dir, "folder"); }
        caches.Add(new CacheItem { Entry = entries[0], Paths = entries[0].Paths, Bytes = 102400, LastModified = DateTime.Now });
    }
    else throw new ArgumentException("Unknown scenario");
    CacheCatalog.Entries = entries;
    var scope = new PathScope([data]);
    // Same explicitly warmed condition: create and scan the catalog before timing.
    await CacheScanner.ScanAsync(null, new HashSet<string>(), CancellationToken.None, [data]);
    var watch = Stopwatch.StartNew();
    long last = 0, first = -1, measuring = 0, recycling = 0, cleaning = 0, shell = 0;
    int calls = 0;
    CleanStage stage = CleanStage.Preparing;
    var run = new CleanProgress(0);
    using var cts = new CancellationTokenSource();
    long cancelAt = 0;
    run.Observer = state =>
    {
        long now = watch.ElapsedTicks, elapsed = now - last;
        if (stage == CleanStage.Measuring) measuring += elapsed;
        else if (stage == CleanStage.Recycling) recycling += elapsed;
        else if (stage == CleanStage.Cleaning) cleaning += elapsed;
        if (first < 0 && state.Stage == CleanStage.Cleaning && !string.IsNullOrEmpty(state.Title)) first = now;
        if (scenario == "cancel" && state.Stage == CleanStage.Measuring && cancelAt == 0)
        {
            // Separate thread requests cancellation while a large tree is being measured.
            cancelAt = -1;
            _ = Task.Run(async () => { await Task.Delay(10); cancelAt = watch.ElapsedTicks; cts.Cancel(); });
        }
        stage = state.Stage; last = now;
    };
    FileDeleter.TestMoveDetailed = path =>
    {
        long begin = watch.ElapsedTicks;
        string destination = Path.Combine(archive, (calls++).ToString(CultureInfo.InvariantCulture));
        if (Directory.Exists(path)) Directory.Move(path, destination); else File.Move(path, destination);
        shell += watch.ElapsedTicks - begin;
        return new RecycleBin.MoveResult(0, false, false);
    };
    var plan = FileDeleter.CreatePlan(caches, paths, scope, cts.Token);
    long planned = watch.ElapsedTicks;
    CleanOutcome? outcome = null;
    bool cancelled = false;
    try { outcome = FileDeleter.ExecutePlan(plan, scope, run, token: cts.Token); }
    catch (OperationCanceledException) { cancelled = true; }
    long executed = watch.ElapsedTicks;
    // The full scan is real CacheScanner work on the synthetic catalog; no UI is created.
    if (scenario != "cancel") await CacheScanner.ScanAsync(null, new HashSet<string>(), CancellationToken.None, [data]);
    long refreshed = watch.ElapsedTicks;
    double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
    string F(double n) => n.ToString("F3", CultureInfo.InvariantCulture);
    string line = string.Join(',', label, scenario, repetition, plan.Targets.Count, calls,
        outcome?.MovedCount ?? 0, outcome?.SkippedCount ?? 0, outcome?.FailedCount ?? 0,
        F(Ms(planned)), F(Ms(first)), F(Ms(cleaning)), F(Ms(measuring)), F(Ms(recycling)), F(Ms(shell)),
        F(Ms(executed - planned)), F(Ms(refreshed - executed)), F(Ms(refreshed)),
        F(cancelAt > 0 ? Ms(executed - cancelAt) : -1), cancelled);
    File.AppendAllText(output, line + Environment.NewLine);
    Console.WriteLine(line);
}
finally
{
    FileDeleter.TestMoveDetailed = null;
    Directory.Delete(root, true);
}
