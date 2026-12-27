#if PURGE_UX_TEST
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.UI.Xaml;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

internal static class VolumeGateProbe
{
    public static async Task RunAsync(Window window)
    {
        var store = PurgeStore.Shared;
        var results = new Dictionary<string, bool>();
        var metrics = new Dictionary<string, object>();
        var originalResolver = VolumeIoGate.TestVolumeResolver;
        var originalLargeScan = store.TestLargeFilesScan;
        var originalAppScan = store.TestAppCachesScan;
        var originalSkip = store.TestSkipScopeScan;
        var originalMove = FileDeleter.TestMoveDetailed;
        var originalEntries = CacheCatalog.TestEntries;
        var originalDrive = store.Settings.SelectedDrive;
        var originalCaches = store.CacheItems.ToArray();
        var originalLarge = store.LargeFileItems.ToArray();
        string? rootC = null, rootD = null;
        var dGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishD = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var moveGate = new ManualResetEventSlim(false);
        try
        {
            await Task.Delay(250);
            rootC = Directory.CreateTempSubdirectory("Purge-volume-c-").FullName;
            rootD = Directory.CreateTempSubdirectory("Purge-volume-d-").FullName;
            var volC = new VolumeIdentity("probe-vol-c", @"\\?\Volume{probe-c}\", 7001, rootC);
            var volD = new VolumeIdentity("probe-vol-d", @"\\?\Volume{probe-d}\", 7002, rootD);
            static bool Under(string path, string root) =>
                string.Equals(path, root, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            VolumeIoGate.TestVolumeResolver = path =>
                Under(path, rootC) ? volC : Under(path, rootD) ? volD : null;

            store.TestSkipScopeScan = true;
            store.Settings.SelectedDrive = DriveVolumeItem.AllDrivesKey;
            store.Settings.ExcludedPaths.Clear();
            store.TestDriveRoots = [rootC, rootD];
            store.ResetScopeVolumesCache();
            store.RefreshDisk();
            store.InvalidateAnalysis();
            store.ResetScopeVolumesCache();
            await Task.Delay(100);
            results["Two physical volumes are resolved for the aggregate scope"] =
                store.CurrentScanContext.Scope.Roots.Count == 2
                && !string.Equals(VolumeIoGate.Shared.Resolve(rootC).Key, VolumeIoGate.Shared.Resolve(rootD).Key);

            string cacheDir = Directory.CreateDirectory(Path.Combine(rootC, "cache")).FullName;
            File.WriteAllBytes(Path.Combine(cacheDir, "fixture.bin"), new byte[2048]);
            var entry = new CatalogEntry
            {
                Key = "probe-volume-cache", Tag = "safe", Mode = "folder", Paths = [cacheDir], DisplayNameEn = "Probe",
            };
            CacheCatalog.TestEntries = [entry];
            var cacheItem = new CacheItem
            {
                Entry = entry, Paths = [cacheDir], Bytes = 2048, LastModified = DateTime.Now,
                CleanupTargets = [new(cacheDir, 2048)],
            };
            store.CacheItems.Add(cacheItem);
            cacheItem.IsSelected = true;
            store.NotifySelection();

            string cPath = Path.Combine(rootC, "large-c.bin");
            string dPath = Path.Combine(rootD, "large-d.bin");
            File.WriteAllBytes(cPath, new byte[16]);
            File.WriteAllBytes(dPath, new byte[16]);
            LargeFileItem Large(string path, long bytes) => new()
            {
                FullPath = path, Name = Path.GetFileName(path),
                FolderDisplay = Path.GetDirectoryName(path) ?? "", FolderPath = Path.GetDirectoryName(path),
                Bytes = bytes, LastModified = DateTime.Now, Category = LargeFileCategory.Other,
            };
            var cFresh = Large(cPath, 222);
            var cStale = Large(cPath, 111);
            var dItem = Large(dPath, 333);

            store.TestPublishCleanSlot(CleanCategory.AppCaches);
            store.TestPublishCleanSlot(CleanCategory.LargeFiles);

            var appRescanVolumes = new ConcurrentQueue<string>();
            store.TestAppCachesScan = (ctx, token) =>
            {
                var label = ctx.Scope.Roots.Any(root => PathScope.IsWithin(root, rootC)) ? "C" : "D";
                appRescanVolumes.Enqueue(label);
                return Task.FromResult(new List<CacheItem>());
            };

            var cEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var dEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int cCalls = 0, dCalls = 0;
            bool cCanceled = false, dCanceled = false;
            store.TestLargeFilesScan = async (emit, ctx, token) =>
            {
                bool isC = ctx.Scope.Roots.Any(root => PathScope.IsWithin(root, rootC));
                if (isC)
                {
                    int call = Interlocked.Increment(ref cCalls);
                    if (call == 1)
                    {
                        cEntered.TrySetResult(true);
                        try { await Task.Delay(Timeout.Infinite, token); }
                        catch (OperationCanceledException) { cCanceled = true; }
                        // Deliberately ignore cancellation and try to publish a stale row late.
                        emit(cStale);
                        return [cStale];
                    }
                    return [cFresh];
                }
                bool isD = ctx.Scope.Roots.Any(root => PathScope.IsWithin(root, rootD));
                if (isD)
                {
                    Interlocked.Increment(ref dCalls);
                    dEntered.TrySetResult(true);
                    try { await dGate.Task.WaitAsync(token); }
                    catch (OperationCanceledException) { dCanceled = true; return []; }
                    emit(dItem);
                    await finishD.Task.WaitAsync(token);
                    return [dItem];
                }
                return [];
            };

            var moveEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            FileDeleter.TestMoveDetailed = path =>
            {
                if (string.Equals(path, cacheDir, StringComparison.OrdinalIgnoreCase))
                {
                    moveEntered.TrySetResult(true);
                    moveGate.Wait();
                    if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                    return new(0, false, false);
                }
                return new(0, false, false);
            };

            using var guard = new ConfirmationGuard(store, () => cacheItem.IsSelected,
                PurgeStore.CacheTargetPaths([cacheItem]), [CleanCategory.AppCaches]);
            var scanTask = store.ScanLargeFilesAsync();
            await cEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await dEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            results["Unrelated scans preserve the open cache confirmation"] = guard.IsValid();
            var cleanTask = store.CleanSelectedAsync(guard.Expected);
            await moveEntered.Task.WaitAsync(TimeSpan.FromSeconds(15));

            bool cWriteOwnedOnlyTargetVolume = VolumeIoGate.Shared.TestIsWriteReserved(volC)
                && !VolumeIoGate.Shared.TestIsWriteReserved(volD)
                && cCanceled;
            var blockedCRead = Task.Run(() =>
            {
                using var lease = VolumeIoGate.Shared.AcquireRead(volC);
                return true;
            });
            await Task.Delay(80);
            bool cNewReadBlocked = !blockedCRead.IsCompleted;
            bool dReadAllowed;
            using (VolumeIoGate.Shared.AcquireRead(volD)) dReadAllowed = true;

            dGate.TrySetResult(true);
            for (int i = 0; i < 80 && !store.LargeFileItems.Any(item => item.FullPath == dPath); i++)
                await Task.Delay(25);
            bool dPublishedWhileCWriteHeld = !cleanTask.IsCompleted
                && store.LargeFileItems.Any(item => item.FullPath == dPath)
                && !store.LargeFileItems.Any(item => item.FullPath == cPath)
                && !dCanceled;
            results["C write lease blocks C reads while D reads and D scan publishing continue"] =
                cWriteOwnedOnlyTargetVolume && cNewReadBlocked && dReadAllowed && dPublishedWhileCWriteHeld;
            metrics["mid"] = $"cCalls={cCalls};dCalls={dCalls};cReadBlocked={cNewReadBlocked};dPublished={dPublishedWhileCWriteHeld}";

            moveGate.Set();
            var outcome = await cleanTask.WaitAsync(TimeSpan.FromSeconds(25));
            results["C refresh completes before D scan exits"] = cCalls == 2 && !scanTask.IsCompleted;
            results["The pre-write confirmation no longer authorizes the refreshed cache"] = !guard.IsValid();
            finishD.TrySetResult(true);
            await blockedCRead.WaitAsync(TimeSpan.FromSeconds(10));
            await scanTask.WaitAsync(TimeSpan.FromSeconds(10));
            for (int i = 0; i < 120; i++)
            {
                if (store.LargeFileItems.Any(item => item.FullPath == cPath && item.Bytes == 222)
                    && store.CanViewCleanCategory(CleanCategory.LargeFiles)
                    && store.CanViewCleanCategory(CleanCategory.AppCaches))
                    break;
                await Task.Delay(25);
            }
            bool staleRejected = !store.LargeFileItems.Any(item => item.FullPath == cPath && item.Bytes == 111);
            bool freshLocalRescan = store.LargeFileItems.Any(item => item.FullPath == cPath && item.Bytes == 222);
            bool dPreserved = store.LargeFileItems.Any(item => item.FullPath == dPath && item.Bytes == 333);
            bool localOnly = cCalls == 2 && dCalls == 1 && appRescanVolumes.Count == 1;
            bool viewsCurrent = store.CanViewCleanCategory(CleanCategory.LargeFiles)
                && store.CanViewCleanCategory(CleanCategory.AppCaches);
            results["Late stale rows are rejected and only the target volume is rescanned"] =
                staleRejected && freshLocalRescan && dPreserved && localOnly && viewsCurrent;
            results["Write completed and removed the target fixture"] =
                outcome is { MovedCount: 1 } && !Directory.Exists(cacheDir);
            metrics["final"] = $"outcome={(outcome is null ? "null" : $"{outcome.MovedCount}/{outcome.Failures.Count}")};cCalls={cCalls};dCalls={dCalls};appRescans={appRescanVolumes.Count};stale={staleRejected};fresh={freshLocalRescan};d={dPreserved};views={viewsCurrent}";
        }
        catch (Exception ex)
        {
            metrics["error"] = ex.ToString();
            results["probe"] = false;
        }
        finally
        {
            try { dGate.TrySetResult(true); } catch { }
            finishD.TrySetResult(true);
            try { moveGate.Set(); } catch { }
            store.TestLargeFilesScan = originalLargeScan;
            store.TestAppCachesScan = originalAppScan;
            store.TestSkipScopeScan = originalSkip;
            FileDeleter.TestMoveDetailed = originalMove;
            CacheCatalog.TestEntries = originalEntries;
            store.TestDriveRoots = null;
            VolumeIoGate.TestVolumeResolver = originalResolver;
            store.ResetScopeVolumesCache();
            store.Settings.SelectedDrive = originalDrive;
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.LargeFileItems.Clear();
            foreach (var item in originalLarge) store.LargeFileItems.Add(item);
            try { store.InvalidateAnalysis(); } catch { }
            try { if (rootC is not null && Directory.Exists(rootC)) Directory.Delete(rootC, true); } catch { }
            try { if (rootD is not null && Directory.Exists(rootD)) Directory.Delete(rootD, true); } catch { }
            moveGate.Dispose();
        }
        await File.WriteAllTextAsync(Path.Combine(AppData.Folder, "volume-gate-probe.json"),
            JsonSerializer.Serialize(new { results, metrics }, new JsonSerializerOptions { WriteIndented = true }));
        Environment.ExitCode = results.Count > 0 && results.Values.All(value => value) ? 0 : 1;
        window.Close();
    }
}
#endif
