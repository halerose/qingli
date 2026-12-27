using System.Diagnostics;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

internal static class MaintenanceTests
{
    internal static async Task RunUpdateCleanupSafetyAsync(Action<string, bool> check)
    {
        var originalPolicy = CarefulRecycleAdapter.TestVolumePolicyProbe;
        var originalUsage = CarefulRecycleAdapter.TestRecycleBinUsageProbe;
        var originalOperation = CarefulRecycleAdapter.TestRecycleOperation;
        string root = Path.Combine(Path.GetTempPath(), "PurgeUpdateSafety-" + Guid.NewGuid().ToString("N"));
        string junction = Path.Combine(root, "updates-junction");
        Directory.CreateDirectory(root);
        try
        {
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 4096);
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);

            string updates = Directory.CreateDirectory(Path.Combine(root, "updates")).FullName;
            string validPartial = Path.Combine(updates, "Purge-1.0.5-win-x64-Setup.exe.partial-" + new string('a', 32));
            string notes = Path.Combine(updates, "notes.partial-backup.txt");
            string invalidPartial = Path.Combine(updates, "Purge-1.0.5-win-x64-Setup.exe.partial-short");
            string staleInstaller = Path.Combine(updates, "Purge-1.0.2-win-x64-Setup.exe");
            string newerInstaller = Path.Combine(updates, "Purge-1.0.5-win-x64-Setup.exe");
            File.WriteAllBytes(validPartial, new byte[11]);
            File.WriteAllBytes(notes, new byte[13]);
            File.WriteAllBytes(invalidPartial, new byte[17]);
            File.WriteAllBytes(staleInstaller, new byte[19]);
            File.WriteAllBytes(newerInstaller, new byte[23]);
            var operations = new List<string>();
            CarefulRecycleAdapter.TestRecycleOperation = path =>
            {
                operations.Add(Path.GetFileName(path));
                if (File.Exists(path)) File.Delete(path);
                return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
            };
            var listed = UpdateService.FindStaleInstallerFiles(updates, "1.0.3").Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            long freed = UpdateService.PurgeStaleInstallers(updates, "1.0.3");
            check("Unrelated *.partial-* files and malformed partial names are never selected or recycled",
                listed.SetEquals(new[] { Path.GetFileName(validPartial), Path.GetFileName(staleInstaller) })
                && freed == 30 && operations.Count == 2
                && new HashSet<string>(operations, StringComparer.OrdinalIgnoreCase).SetEquals(
                    new[] { Path.GetFileName(validPartial), Path.GetFileName(staleInstaller) })
                && File.Exists(notes) && File.Exists(invalidPartial) && File.Exists(newerInstaller)
                && !File.Exists(validPartial) && !File.Exists(staleInstaller));

            string target = Directory.CreateDirectory(Path.Combine(root, "junction-target")).FullName;
            string targetPartial = Path.Combine(target, "Purge-1.0.5-win-x64-Setup.exe.partial-" + new string('b', 32));
            string targetStale = Path.Combine(target, "Purge-1.0.2-win-x64-Setup.exe");
            File.WriteAllBytes(targetPartial, new byte[29]);
            File.WriteAllBytes(targetStale, new byte[31]);
            bool junctionCreated = CreateJunction(junction, target);
            check("Junction fixture was created for the update cleanup boundary check", junctionCreated);
            if (junctionCreated)
            {
                int junctionOperations = 0;
                CarefulRecycleAdapter.TestRecycleOperation = _ =>
                {
                    junctionOperations++;
                    return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
                };
                var junctionListed = UpdateService.FindStaleInstallerFiles(junction, "1.0.3");
                var junctionResult = UpdateService.RecycleStaleInstallers(junction, "1.0.3");
                check("A junction Updates folder refuses cleanup and never touches target files",
                    junctionListed.Count == 0 && junctionResult.FreedBytes == 0 && junctionResult.RecycledCount == 0
                    && junctionResult.Failures.Contains(CarefulRecycleError.ReparsePoint)
                    && junctionOperations == 0 && File.Exists(targetPartial) && File.Exists(targetStale));
                RemoveJunction(junction);
            }

            string leaseUpdates = Directory.CreateDirectory(Path.Combine(root, "lease-updates")).FullName;
            string leasePartial = Path.Combine(leaseUpdates, "Purge-1.0.5-win-x64-Setup.exe.partial-" + new string('c', 32));
            File.WriteAllBytes(leasePartial, new byte[9]);
            string ready = Path.Combine(root, "lease-ready.txt");
            string release = Path.Combine(root, "lease-release.txt");
            Process? child = null;
            try
            {
                var start = new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                start.ArgumentList.Add("--hold-partial-lease");
                start.ArgumentList.Add(leasePartial);
                start.ArgumentList.Add(ready);
                start.ArgumentList.Add(release);
                child = Process.Start(start);
                bool leaseReady = child is not null && await WaitForFileAsync(ready, TimeSpan.FromSeconds(10));
                int leaseOperations = 0;
                CarefulRecycleAdapter.TestRecycleOperation = _ =>
                {
                    leaseOperations++;
                    return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
                };
                var leaseListed = UpdateService.FindStaleInstallerFiles(leaseUpdates, "1.0.3");
                var leaseResult = UpdateService.RecycleStaleInstallers(leaseUpdates, "1.0.3");
                check("An active cross-process partial lease protects the exact .partial-<32hex> file from cleanup",
                    leaseReady && leaseListed.Count == 0 && leaseResult.FreedBytes == 0 && leaseResult.RecycledCount == 0
                    && leaseOperations == 0 && File.Exists(leasePartial));
                File.WriteAllText(release, "release");
                if (child is not null) await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                CarefulRecycleAdapter.TestRecycleOperation = path =>
                {
                    leaseOperations++;
                    if (File.Exists(path)) File.Delete(path);
                    return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
                };
                leaseOperations = 0;
                long leaseFreed = UpdateService.PurgeStaleInstallers(leaseUpdates, "1.0.3");
                check("After the cross-process lease is released the exact partial file is recycled",
                    leaseFreed == 9 && leaseOperations == 1 && !File.Exists(leasePartial));
            }
            finally
            {
                if (child is not null && !child.HasExited)
                {
                    try { child.Kill(); } catch { }
                }
                child?.Dispose();
            }
        }
        catch (Exception ex)
        {
            check("Update cleanup safety fixture should not throw: " + ex.Message, false);
        }
        finally
        {
            RemoveJunction(junction);
            CarefulRecycleAdapter.TestVolumePolicyProbe = originalPolicy;
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = originalUsage;
            CarefulRecycleAdapter.TestRecycleOperation = originalOperation;
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static async Task<bool> WaitForFileAsync(string path, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(path)) return true;
            await Task.Delay(25);
        }
        return File.Exists(path);
    }

    private static bool CreateJunction(string link, string target)
    {
        try
        {
            var start = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("/c");
            start.ArgumentList.Add("mklink");
            start.ArgumentList.Add("/J");
            start.ArgumentList.Add(link);
            start.ArgumentList.Add(target);
            using var process = Process.Start(start);
            if (process is null) return false;
            process.WaitForExit(5000);
            return process.ExitCode == 0 && Directory.Exists(link);
        }
        catch { return false; }
    }

    private static void RemoveJunction(string link)
    {
        try
        {
            if (!Directory.Exists(link)) return;
            var start = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("/c");
            start.ArgumentList.Add("rmdir");
            start.ArgumentList.Add(link);
            using var process = Process.Start(start);
            process?.WaitForExit(5000);
        }
        catch { }
    }

    internal static async Task RunActiveDownloadConcurrencyAsync(Action<string, bool> check)
    {
        var originalPolicy = CarefulRecycleAdapter.TestVolumePolicyProbe;
        var originalUsage = CarefulRecycleAdapter.TestRecycleBinUsageProbe;
        var originalOperation = CarefulRecycleAdapter.TestRecycleOperation;
        var downloadFolder = Path.Combine(Path.GetTempPath(), "PurgeActiveDownload-" + Guid.NewGuid().ToString("N"));
        var fixture = new UpdateScenarios(downloadFolder) { Slow = true };
        try
        {
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 4096);
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);
            int operations = 0;
            CarefulRecycleAdapter.TestRecycleOperation = path =>
            {
                operations++;
                if (File.Exists(path)) File.Delete(path);
                return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
            };
            var updater = fixture.Create();
            await updater.CheckAsync();
            var downloading = updater.DownloadAsync();
            await fixture.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var partials = Directory.GetFiles(fixture.Folder, "*.partial-*");
            var stale = MaintenanceRunner.RunStaleUpdatersClean(fixture.Folder, "1.0.3");
            check("Stale updater cleanup skips the active update download .partial- file",
                partials.Length == 1 && partials.All(File.Exists) && operations == 0
                && stale.Success && stale.FreedBytes == 0 && stale.Failures.Count == 0);
            await downloading.WaitAsync(TimeSpan.FromSeconds(30));
            var finalPath = updater.State.InstallerPath;
            check("The active update download completes and verifies after cleanup skipped its partial file",
                updater.State.Stage == UpdateStage.Ready && finalPath is not null
                && File.Exists(finalPath) && File.ReadAllBytes(finalPath).SequenceEqual(fixture.Payload)
                && !Directory.GetFiles(fixture.Folder, "*.partial-*").Any());

            var leftoverPartial = Path.Combine(fixture.Folder, "Purge-1.0.5-win-x64-Setup.exe.partial-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(leftoverPartial, new byte[7]);
            long freedLeftover = UpdateService.PurgeStaleInstallers(fixture.Folder, "1.0.3");
            check("After the download ends a non-active partial file is still purged",
                freedLeftover == 7 && operations == 1 && !File.Exists(leftoverPartial)
                && File.Exists(finalPath));
        }
        catch (Exception ex)
        {
            check("Active update download concurrency fixture should not throw: " + ex.Message, false);
        }
        finally
        {
            CarefulRecycleAdapter.TestVolumePolicyProbe = originalPolicy;
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = originalUsage;
            CarefulRecycleAdapter.TestRecycleOperation = originalOperation;
            fixture.Cleanup();
        }
    }

    public static void Run(Action<string, bool> check)
    {
        var originalLanguage = Loc.CurrentLanguage;
        var originalPolicy = CarefulRecycleAdapter.TestVolumePolicyProbe;
        var originalUsage = CarefulRecycleAdapter.TestRecycleBinUsageProbe;
        var originalOperation = CarefulRecycleAdapter.TestRecycleOperation;
        string root = Path.Combine(Path.GetTempPath(), "PurgeMaintenance-" + Guid.NewGuid().ToString("N"));
        try
        {
            Loc.SetLanguage("zh");
            Directory.CreateDirectory(root);
            CheckNoDirectDeletion(check);
            CheckRecycleSuccess(check, root);
            CheckDisabledRecycleBin(check, root);
            CheckFullRecycleBin(check, root);
            CheckStructuredRecycleFailureLocalization(check, root);
        }
        finally
        {
            CarefulRecycleAdapter.TestVolumePolicyProbe = originalPolicy;
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = originalUsage;
            CarefulRecycleAdapter.TestRecycleOperation = originalOperation;
            Loc.SetLanguage(originalLanguage);
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void CheckNoDirectDeletion(Action<string, bool> check)
    {
        string? repo = FindRepoRoot();
        check("Repository root was located for maintenance structural checks", repo is not null);
        if (repo is null) return;
        var runner = File.ReadAllText(Path.Combine(repo, "Services", "MaintenanceRunner.cs"));
        var tasks = File.ReadAllText(Path.Combine(repo, "Services", "MaintenanceRunner.Tasks.cs"));
        var service = File.ReadAllText(Path.Combine(repo, "Services", "UpdateService.cs"));
        check("Maintenance tasks route every removal through the fail-closed recycle adapter with no legacy Shell or direct delete",
            runner.Contains("CarefulRecycleAdapter.Recycle")
            && !runner.Contains("RecycleBin.MoveToRecycleBin", StringComparison.Ordinal)
            && !runner.Contains("File.Delete", StringComparison.Ordinal)
            && !runner.Contains("Directory.Delete", StringComparison.Ordinal)
            && tasks.Contains("RunTaskCoreAsync")
            && !tasks.Contains("RecycleBin", StringComparison.Ordinal)
            && !tasks.Contains("File.Delete", StringComparison.Ordinal));
        check("Stale update installer cleanup uses the fail-closed adapter without direct permanent deletion",
            service.Contains("CarefulRecycleAdapter.Recycle")
            && !service.Contains("File.Delete", StringComparison.Ordinal));
    }

    private static void CheckRecycleSuccess(Action<string, bool> check, string root)
    {
        var fixture = CreateFixture(root, "success");
        SetHooks(policy: new RecycleVolumePolicyProbe(3, 0, 4096), usage: new RecycleBinUsageProbe(true, 0, 0), onOperation: null);

        var thumbnails = MaintenanceRunner.RunThumbnailRefresh(fixture.ExplorerDir);
        check("Thumbnail maintenance recycles unlocked thumbcache files through the adapter",
            thumbnails.Success && thumbnails.FreedBytes == 300 && thumbnails.Failures.Count == 0
            && !File.Exists(fixture.ThumbFile1) && !File.Exists(fixture.ThumbFile2)
            && thumbnails.ResultZh.Contains("已清理"));

        var store = MaintenanceRunner.RunStoreCacheClean(fixture.StoreCacheDir);
        check("Microsoft Store cache maintenance recycles files and folders through the adapter",
            store.Success && store.FreedBytes == 120 && store.Failures.Count == 0
            && !File.Exists(fixture.StoreFile) && !Directory.Exists(fixture.StoreFolder));

        var stale = MaintenanceRunner.RunStaleUpdatersClean(fixture.UpdatesDir, "1.0.3", [fixture.PendingDir]);
        check("Stale updater maintenance recycles stale installers, partial fragments and pending folders while keeping newer installers",
            stale.Success && stale.FreedBytes == 45 && stale.Failures.Count == 0
            && !File.Exists(fixture.StaleInstaller)
            && !File.Exists(fixture.StalePartial)
            && !Directory.Exists(fixture.PendingDir)
            && File.Exists(fixture.NewerInstaller)
            && stale.ResultEn.Contains("stale installers purged"));

        var fresh = CreateFixture(root, "purge-direct");
        SetHooks(policy: new RecycleVolumePolicyProbe(3, 0, 4096), usage: new RecycleBinUsageProbe(true, 0, 0), onOperation: null);
        var freed = UpdateService.PurgeStaleInstallers(fresh.UpdatesDir, "1.0.3");
        check("UpdateService.PurgeStaleInstallers delegates to the fail-closed adapter",
            freed == 15 && !File.Exists(fresh.StaleInstaller) && !File.Exists(fresh.StalePartial)
            && File.Exists(fresh.NewerInstaller));
    }

    private static void CheckDisabledRecycleBin(Action<string, bool> check, string root)
    {
        var fixture = CreateFixture(root, "disabled");
        int operations = 0;
        SetHooks(policy: new RecycleVolumePolicyProbe(3, 1, 4096), usage: new RecycleBinUsageProbe(true, 0, 0),
            onOperation: () => { operations++; return SuccessResult(); });

        var thumbnails = MaintenanceRunner.RunThumbnailRefresh(fixture.ExplorerDir);
        var store = MaintenanceRunner.RunStoreCacheClean(fixture.StoreCacheDir);
        var stale = MaintenanceRunner.RunStaleUpdatersClean(fixture.UpdatesDir, "1.0.3", [fixture.PendingDir]);
        var directFreed = UpdateService.PurgeStaleInstallers(fixture.UpdatesDir, "1.0.3");
        bool allRejected = thumbnails.Success == false && thumbnails.FreedBytes == 0
            && store.Success == false && store.FreedBytes == 0
            && stale.Success == false && stale.FreedBytes == 0
            && directFreed == 0 && operations == 0
            && thumbnails.Failures.All(error => error == CarefulRecycleError.RecycleBinDisabled)
            && store.Failures.All(error => error == CarefulRecycleError.RecycleBinDisabled)
            && stale.Failures.All(error => error == CarefulRecycleError.RecycleBinDisabled)
            && File.Exists(fixture.ThumbFile1) && File.Exists(fixture.ThumbFile2)
            && File.Exists(fixture.StoreFile) && Directory.Exists(fixture.StoreFolder)
            && File.Exists(fixture.StaleInstaller) && File.Exists(fixture.StalePartial)
            && Directory.Exists(fixture.PendingDir) && File.Exists(fixture.NewerInstaller);
        check("A disabled Recycle Bin refuses every maintenance task, leaves files in place and reports honest localized errors",
            allRejected
            && !HasCjk(thumbnails.ResultEn) && !HasCjk(store.ResultEn)
            && thumbnails.ResultFr.Contains("Corbeille désactivée") && !HasCjk(thumbnails.ResultFr)
            && store.ResultEn.Contains("Recycle Bin is disabled")
            && stale.ResultZh.Contains("回收站已禁用")
            && !thumbnails.ResultEn.Contains("成功"));
    }

    private static void CheckFullRecycleBin(Action<string, bool> check, string root)
    {
        var fixture = CreateFixture(root, "full");
        int operations = 0;
        SetHooks(policy: new RecycleVolumePolicyProbe(3, 0, 1),
            usage: new RecycleBinUsageProbe(true, 2L * 1024 * 1024, 0),
            onOperation: () => { operations++; return SuccessResult(); });

        var thumbnails = MaintenanceRunner.RunThumbnailRefresh(fixture.ExplorerDir);
        var store = MaintenanceRunner.RunStoreCacheClean(fixture.StoreCacheDir);
        var stale = MaintenanceRunner.RunStaleUpdatersClean(fixture.UpdatesDir, "1.0.3", [fixture.PendingDir]);
        bool allRejected = !thumbnails.Success && !store.Success && !stale.Success
            && thumbnails.FreedBytes == 0 && store.FreedBytes == 0 && stale.FreedBytes == 0
            && operations == 0
            && thumbnails.Failures.All(error => error == CarefulRecycleError.RecycleBinCapacityExceeded)
            && store.Failures.All(error => error == CarefulRecycleError.RecycleBinCapacityExceeded)
            && stale.Failures.All(error => error == CarefulRecycleError.RecycleBinCapacityExceeded)
            && File.Exists(fixture.ThumbFile1) && File.Exists(fixture.StoreFile)
            && File.Exists(fixture.StaleInstaller) && Directory.Exists(fixture.PendingDir);
        check("A full Recycle Bin refuses every maintenance task with explicit capacity errors and keeps the files",
            allRejected
            && thumbnails.ResultFr.Contains("Corbeille pleine") && !HasCjk(thumbnails.ResultFr)
            && store.ResultEn.Contains("capacity insufficient") && !HasCjk(store.ResultEn)
            && stale.ResultZh.Contains("回收站已满"));
    }

    private static void CheckStructuredRecycleFailureLocalization(Action<string, bool> check, string root)
    {
        string scopeRoot = Directory.CreateDirectory(Path.Combine(root, "localized")).FullName;
        string file = Path.Combine(scopeRoot, "cache.bin");
        File.WriteAllBytes(file, new byte[64]);
        var entry = new CatalogEntry
        {
            Key = "fixture-maintenance",
            Tag = "safe",
            Mode = "contents",
            MinAgeHours = 0,
            Paths = [scopeRoot],
        };
        SetHooks(policy: new RecycleVolumePolicyProbe(3, 1, 4096), usage: new RecycleBinUsageProbe(true, 0, 0), onOperation: null);
        var result = CarefulRecycleAdapter.Recycle(file, entry, new PathScope([scopeRoot]));
        check("Disabled Recycle Bin adapter failure carries a structured error and its raw detail leaks no CJK",
            !result.Success && result.Error == CarefulRecycleError.RecycleBinDisabled
            && !HasCjk(result.Detail) && result.Detail.Contains("Recycle Bin is disabled"));
        var failure = new CleanFailure(file, result.Detail, CleanFailureKind.MoveError,
            result.HResult != 0 ? result.HResult : null, SourceName: "Fixture", RecycleError: result.Error);
        Loc.SetLanguage("en");
        string en = CleanResultText.Detail(failure);
        Loc.SetLanguage("fr");
        string fr = CleanResultText.Detail(failure);
        Loc.SetLanguage("zh");
        string zh = CleanResultText.Detail(failure);
        check("French and English failure details never leak CJK while Chinese stays Chinese",
            !HasCjk(en) && en.Contains("Recycle Bin is disabled")
            && !HasCjk(fr) && fr.Contains("Corbeille désactivée") && fr != en
            && HasCjk(zh) && zh.Contains("回收站已禁用") && zh != en && zh != fr);
        Loc.SetLanguage("zh");
    }

    private static void SetHooks(RecycleVolumePolicyProbe policy, RecycleBinUsageProbe usage,
        Func<CarefulRecycleResult>? onOperation)
    {
        CarefulRecycleAdapter.TestVolumePolicyProbe = _ => policy;
        CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => usage;
        CarefulRecycleAdapter.TestRecycleOperation = onOperation is null
            ? path =>
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                else if (File.Exists(path)) File.Delete(path);
                return SuccessResult();
            }
            : _ => onOperation();
    }

    private static CarefulRecycleResult SuccessResult() =>
        new(true, true, CarefulRecycleError.None, 0, "");

    private sealed record Fixture(
        string ExplorerDir, string ThumbFile1, string ThumbFile2,
        string StoreCacheDir, string StoreFile, string StoreFolder,
        string UpdatesDir, string StaleInstaller, string StalePartial, string NewerInstaller,
        string PendingDir);

    private static Fixture CreateFixture(string root, string name)
    {
        string baseDir = Path.Combine(root, name);
        string explorer = Directory.CreateDirectory(Path.Combine(baseDir, "Explorer")).FullName;
        string thumb1 = Path.Combine(explorer, "thumbcache_1.db");
        string thumb2 = Path.Combine(explorer, "thumbcache_2.db");
        File.WriteAllBytes(thumb1, new byte[100]);
        File.WriteAllBytes(thumb2, new byte[200]);

        string storeCache = Directory.CreateDirectory(Path.Combine(baseDir, "Store", "LocalCache")).FullName;
        string storeFile = Path.Combine(storeCache, "cache.dat");
        File.WriteAllBytes(storeFile, new byte[50]);
        string storeFolder = Directory.CreateDirectory(Path.Combine(storeCache, "Data")).FullName;
        File.WriteAllBytes(Path.Combine(storeFolder, "child.dat"), new byte[70]);

        string updates = Directory.CreateDirectory(Path.Combine(baseDir, "Updates")).FullName;
        string stale = Path.Combine(updates, "Purge-1.0.2-win-x64-Setup.exe");
        string partial = Path.Combine(updates, "Purge-1.0.5-win-x64-Setup.exe.partial-" + new string('a', 32));
        string newer = Path.Combine(updates, "Purge-1.0.5-win-x64-Setup.exe");
        File.WriteAllBytes(stale, new byte[10]);
        File.WriteAllBytes(partial, new byte[5]);
        File.WriteAllBytes(newer, new byte[20]);

        string pending = Directory.CreateDirectory(Path.Combine(baseDir, "Local", "Foo-updater", "pending")).FullName;
        File.WriteAllBytes(Path.Combine(pending, "payload.bin"), new byte[30]);

        return new Fixture(explorer, thumb1, thumb2, storeCache, storeFile, storeFolder,
            updates, stale, partial, newer, pending);
    }

    private static bool HasCjk(string text) => text.Any(ch =>
        ch is (>= '\u2E80' and <= '\u9FFF') or (>= '\uF900' and <= '\uFAFF') or (>= '\uFF00' and <= '\uFFEF'));

    private static string? FindRepoRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Services", "MaintenanceRunner.cs"))
                    && File.Exists(Path.Combine(directory.FullName, "PurgeWin.csproj")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }
        return null;
    }
}
