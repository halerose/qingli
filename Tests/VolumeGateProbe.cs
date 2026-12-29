#if PURGE_UX_TEST
using System.Collections.Concurrent;
using System.Diagnostics;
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
        var originalHandleVolumeSerial = RecycleBin.TestHandleVolumeSerial;
        var originalHandleVolumeGuid = RecycleBin.TestHandleVolumeGuid;
        var originalProtectionRootExists = UninstallScanner.TestProtectionRootExists;
        var originalProtectionIndexEntered = UninstallScanner.TestProtectionIndexEntered;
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
            static bool RenameBlocked(string source, string destination)
            {
                try
                {
                    Directory.Move(source, destination);
                    Directory.Move(destination, source);
                    return false;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return Directory.Exists(source) && !Directory.Exists(destination);
                }
            }
            static bool RoundTripRename(string source, string destination)
            {
                try
                {
                    Directory.Move(source, destination);
                    Directory.Move(destination, source);
                    return true;
                }
                catch { return false; }
            }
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
                Bytes = bytes, LastModified = File.GetLastWriteTime(path), Category = LargeFileCategory.Other,
            };
            var cFresh = Large(cPath, 222);
            var cStale = Large(cPath, 111);
            File.WriteAllBytes(dPath, new byte[333]);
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
            var limit = TimeSpan.FromSeconds(15);
            static TaskCompletionSource<bool> Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishLarge = Signal();
            store.TestLargeFilesScan = async (_, ctx, token) =>
            {
                if (ctx.Scope.Roots.Any(root => Under(root, rootC))) return [cFresh];
                await finishLarge.Task.WaitAsync(limit, token);
                return [dItem];
            };
            var partial = store.ScanLargeFilesAsync();
            for (int i = 0; i < 200 && !store.LargeFileItems.Contains(cFresh); i++) await Task.Delay(20);
            cFresh.IsSelected = true;
            store.NotifySelection();
            bool enabled = store.CanCleanSelectedLargeFiles() && !partial.IsCompleted;
            FileDeleter.TestMoveDetailed = path =>
            {
                if (path == cPath) File.Delete(cPath);
                return new(0, false, false);
            };
            var moved = await store.CleanSelectedLargeFilesAsync().WaitAsync(limit);
            finishLarge.TrySetResult(true);
            await partial.WaitAsync(limit);
            results["C is actionable before D finishes and late D cannot resurrect C"] =
                enabled && moved?.MovedCount == 1 && !File.Exists(cPath)
                && store.LargeFileItems.All(item => item.FullPath != cPath) && store.LargeFileItems.Contains(dItem);

            int maintenanceRefreshes = 0;
            File.WriteAllBytes(cPath, new byte[222]);
            store.TestLargeFilesScan = (emit, ctx, _) =>
            {
                if (ctx.Scope.Roots.Any(root => Under(root, rootC))) maintenanceRefreshes++;
                emit(Large(cPath, 222));
                return Task.FromResult<List<LargeFileItem>>([Large(cPath, 222)]);
            };
            foreach (var conflict in new[] { true, false })
            {
                var entered = Signal();
                var resume = Signal();
                CancellationToken observed = default;
                store.TestDuplicateCheckGate = async token =>
                {
                    observed = token;
                    entered.TrySetResult(true);
                    await resume.Task.WaitAsync(limit, token);
                };
                var duplicate = store.StartDuplicateCheckAsync();
                await entered.Task.WaitAsync(limit);
                var wrote = await store.TestWriteAsync(conflict ? dPath : cPath, Task.CompletedTask,
                    conflict ? [] : [CleanCategory.AppCaches, CleanCategory.LargeFiles]).WaitAsync(limit);
                if (!conflict)
                {
                    var row = store.LargeFileItems.Single(item => item.FullPath == cPath);
                    row.IsSelected = true;
                    store.NotifySelection();
                    var cloud = new OneDriveFileItem
                    {
                        FullPath = cPath, Name = row.Name, FolderDisplay = rootC, Bytes = row.Bytes,
                        LastModified = row.LastModified, Category = row.Category, SyncState = OneDriveSyncState.Local,
                        IsSelected = true,
                    };
                    store.TestPublishCleanSlot(CleanCategory.OneDrive);
                    store.OneDriveItems.Add(cloud);
                    results["Only C cleanup and cloud eviction are enabled during D hashing"] =
                        store.CanCleanSelectedLargeFiles() && store.CanEvictSelectedOneDrive()
                        && store.CanEvictOneDriveItem(cloud) && store.CanCleanSelectedOneDrive()
                        && !store.CanAdmitWrite([dPath], [CleanCategory.LargeFiles], requireDuplicateStable: true);
                    var removed = await store.CleanSelectedLargeFilesAsync().WaitAsync(limit);
                    results["Deleting and pruning C preserves the running D hash"] =
                        removed?.MovedCount == 1 && !File.Exists(cPath) && store.IsDuplicateCheckRunning
                        && store.LargeFileItems.SequenceEqual([dItem]) && !observed.IsCancellationRequested;
                }
                bool preempted = observed.IsCancellationRequested;
                resume.TrySetResult(true);
                await duplicate.WaitAsync(limit);
                results[$"D duplicate preemption matches volume conflict {conflict}"] =
                    wrote && preempted == conflict && (conflict || store.HasDuplicateResult);
            }
            store.TestDuplicateCheckGate = null;
            results["Maintenance refresh on C preserves D duplicate results"] =
                maintenanceRefreshes == 1 && store.HasDuplicateResult && store.LargeFileItems.Contains(dItem);

            var dScope = new PathScope([rootD]);
            int probes = 0;
            _ = UninstallScanner.ProtectionRoots(dScope, _ => { probes++; return true; }).ToArray();
            results["D protection scan skips out-of-scope AppData directory probes"] = probes == 0;
            var png = Path.Combine(rootD, "fixture.png");
            using (var bitmap = new System.Drawing.Bitmap(16, 16))
            {
                bitmap.SetPixel(8, 8, System.Drawing.Color.Blue);
                bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            }
            ReadPathPins.TestHandleVolume = _ => volD;
            using (var writer = VolumeIoGate.Shared.TryReserveWrite([volC]))
            using (var reader = VolumeIoGate.Shared.AcquireReads(dScope.Roots))
                results["D icon extraction works in memory during C writes and excludes C sources"] =
                    writer is not null && AppIconService.ReadAppIcon("probe", png, null, dScope, reader) is { Length: > 0 }
                    && AppIconService.ReadAppIcon("probe", cPath, rootC, dScope, reader) is null;

            ReadPathPins.TestHandleVolume = null;
            var iconScopeDir = Directory.CreateDirectory(Path.Combine(rootD, "icon-scope")).FullName;
            var iconOutsideDir = Directory.CreateDirectory(Path.Combine(rootC, "icon-outside")).FullName;
            var iconInside = Path.Combine(iconScopeDir, "inside.png");
            File.Copy(png, iconInside);
            var iconOutside = Path.Combine(iconOutsideDir, "outside.png");
            File.Copy(png, iconOutside);
            var iconScope = new PathScope([iconScopeDir]);
            var iconScopeVolume = new VolumeIdentity("icon-scope-volume", @"\\?\Volume{icon-scope}\", 8101, iconScopeDir);
            var iconOutsideVolume = new VolumeIdentity("icon-outside-volume", @"\\?\Volume{icon-outside}\", 8102, iconOutsideDir);
            var iconBaseResolver = VolumeIoGate.TestVolumeResolver;
            var iconExe = Path.Combine(iconScopeDir, "sample.exe");
            try
            {
                VolumeIoGate.TestVolumeResolver = null;
                using var realReads = VolumeIoGate.Shared.AcquireReads(iconScope.Roots);
                bool iconRealExtracted = AppIconService.ReadAppIcon("probe", iconInside, null, iconScope, realReads) is { Length: > 0 };
                bool iconRealOutsideRejected = AppIconService.ReadAppIcon("probe", iconOutside, null, iconScope, realReads) is null;
                File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), iconExe);
                bool iconExeRealExtracted = AppIconService.ReadAppIcon("probe", iconExe, null, iconScope, realReads) is { Length: > 0 };
                var link = Path.Combine(iconScopeDir, "app.lnk");
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
                dynamic shortcut = shell.CreateShortcut(link);
                shortcut.TargetPath = iconInside;
                shortcut.Save();
                var ico = Path.Combine(iconScopeDir, "image.ico");
                using (var stream = File.Create(ico)) System.Drawing.SystemIcons.Application.Save(stream);
                var locked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                AppIconService.TestBeforeExtraction = file =>
                {
                    try { File.Move(file, file + "-swap"); File.Move(file + "-swap", file); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        if (RenameBlocked(iconScopeDir, iconScopeDir + "-swap")) locked.Add(file);
                    }
                };
                string[] formats = [iconInside, ico, iconExe, link];
                foreach (var file in formats)
                    results["Icon and ancestors pinned during extraction " + Path.GetExtension(file)] =
                        AppIconService.ReadAppIcon("probe", file, null, iconScope, realReads) is { Length: > 0 }
                        && locked.Contains(file);
                AppIconService.TestBeforeExtraction = null;
                var heldIconVolume = realReads.Volumes.Single();
                var expectedVersion = FileVersionInfo.GetVersionInfo(iconExe);
                var version = StartupManagerService.ReadFileMetadata(iconExe, "fallback", iconScope, realReads);
                results["B41 leased startup file supplies version metadata"] =
                    version.Name != "fallback" && version.Publisher.Length > 0
                    && version.Publisher == expectedVersion.CompanyName?.Trim();
                using (var startupGuard = new LeasedReadPaths(iconScope, realReads))
                    results["B41 startup listing uses the verified directory handle"] =
                        startupGuard.TryOpen(iconScopeDir, true, out _, out var startupDirectory)
                        && ReadPathPins.EnumerateFiles(startupDirectory).Contains(Path.GetFileName(iconExe));
                foreach (var replacement in new[]
                {
                    heldIconVolume with { SerialNumber = heldIconVolume.SerialNumber ^ 1u },
                    heldIconVolume with { VolumeGuid = iconOutsideVolume.VolumeGuid }
                })
                {
                    var swapped = VolumeIdentity.FromPhysical(replacement.VolumeGuid, replacement.SerialNumber,
                        heldIconVolume.RootPath);
                    using var swapWriter = VolumeIoGate.Shared.TryReserveWrite([swapped]);
                    var metadataOpens = new List<string>();
                    ReadPathPins.TestBeforeOpen = metadataOpens.Add;
                    VolumeIoGate.TestVolumeResolver = _ => swapped;
                    var rejectedMetadata = StartupManagerService.ReadFileMetadata(iconExe, "fallback", iconScope, realReads);
                    string changed = replacement.SerialNumber == heldIconVolume.SerialNumber ? "GUID" : "serial";
                    results[$"B41 changed {changed} with new writer rejects metadata before opening root"] =
                        swapWriter is not null && rejectedMetadata == ("fallback", "") && metadataOpens.Count == 0;
                    VolumeIoGate.TestVolumeResolver = null;
                    ReadPathPins.TestHandleVolume = _ => replacement;
                    results[$"B41 changed handle {changed} stops metadata at root"] =
                        StartupManagerService.ReadFileMetadata(iconExe, "fallback", iconScope, realReads) == ("fallback", "")
                        && metadataOpens.SequenceEqual([Path.GetPathRoot(iconExe)!], StringComparer.OrdinalIgnoreCase);
                    ReadPathPins.TestBeforeOpen = null;
                    foreach (var file in formats)
                        results[$"Frozen icon lease rejects changed {(replacement.SerialNumber == heldIconVolume.SerialNumber ? "GUID" : "serial")} {Path.GetExtension(file)}"] =
                            AppIconService.ReadAppIcon("probe", file, null, iconScope, realReads) is null;
                }
                ReadPathPins.TestHandleVolume = null;
                var foreignRoot = char.ToUpperInvariant(iconScopeDir[0]) == 'D' ? @"E:\" : @"D:\";
                int foreignProbes = 0;
                void ObserveIconPath(string path)
                {
                    if (path.StartsWith(foreignRoot, StringComparison.OrdinalIgnoreCase)
                        && path.Contains("PROGRA~1", StringComparison.OrdinalIgnoreCase)) foreignProbes++;
                }
                PathScope.TestBeforeFullPath = ReadPathPins.TestBeforeOpen = ObserveIconPath;
                VolumeIoGate.TestVolumeResolver = path => { ObserveIconPath(path); return null; };
                var widerScope = new PathScope([iconScopeDir, foreignRoot]);
                foreach (string ext in new[] { "png", "exe" })
                {
                    var foreign = foreignRoot + @"PROGRA~1\foo." + ext;
                    results["B39 unleased short path rejected before any icon probe " + ext] =
                        AppIconService.ReadAppIcon("probe", foreign, null, widerScope, realReads) is null
                        && AppIconService.ReadStartupIcon(foreign, widerScope, realReads, out _) is null
                        && foreignProbes == 0;
                }
                PathScope.TestBeforeFullPath = ReadPathPins.TestBeforeOpen = null;
                VolumeIoGate.TestVolumeResolver = null;
                var assets = Path.Combine(iconScopeDir, "Assets");
                var outsideBrands = Directory.CreateDirectory(Path.Combine(iconOutsideDir, "BrandIcons")).FullName;
                File.Copy(png, Path.Combine(outsideBrands, "git.png"));
                AppIconService.TestBrandRoot = iconScopeDir;
                bool redirected = RunProbeCommand($"mklink /J \"{assets}\" \"{iconOutsideDir}\"");
                var opened = new List<string>();
                ReadPathPins.TestBeforeOpen = opened.Add;
                results["B40 brand lookup stops at Assets junction before probing descendants"] =
                    redirected && AppIconService.ReadAppIcon("git", null, null, iconScope, realReads) is null
                    && opened.Contains(assets) && !opened.Any(path => path.StartsWith(assets + "\\", StringComparison.OrdinalIgnoreCase));
                ReadPathPins.TestBeforeOpen = null;
                if (redirected) Directory.Delete(assets);
                Directory.CreateDirectory(assets);
                foreach (bool changed in new[] { false, true })
                {
                    opened.Clear();
                    bool parentChecked = false;
                    ReadPathPins.TestBeforeOpen = opened.Add;
                    ReadPathPins.TestParentReparse = path =>
                    {
                        if (!string.Equals(path, assets, StringComparison.OrdinalIgnoreCase)) return false;
                        parentChecked = true;
                        return changed;
                    };
                    results[$"B42 empty Assets stops before BrandIcons open, simulated reparse {changed}"] =
                        AppIconService.ReadAppIcon("git", null, null, iconScope, realReads) is null
                        && parentChecked && opened.Contains(assets)
                        && !opened.Any(path => path.StartsWith(assets + "\\", StringComparison.OrdinalIgnoreCase))
                        && !opened.Any(path => Under(path, iconOutsideDir));
                    ReadPathPins.TestParentReparse = null;
                    ReadPathPins.TestBeforeOpen = null;
                }
                var localBrands = Directory.CreateDirectory(Path.Combine(assets, "BrandIcons")).FullName;
                File.Copy(png, Path.Combine(localBrands, "git.png"));
                results["B40 ordinary same-volume brand fallback still extracts PNG"] =
                    AppIconService.ReadAppIcon("git", null, null, iconScope, realReads) is { Length: > 0 };
                AppIconService.TestBrandRoot = null;
                var iconJunction = Path.Combine(iconScopeDir, "redirect");
                using var iconMklink = Process.Start(new ProcessStartInfo(
                    Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /c mklink /J \"{iconJunction}\" \"{iconOutsideDir}\"")
                    { UseShellExecute = false, CreateNoWindow = true });
                await iconMklink!.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                bool iconJunctionCreated = iconMklink.ExitCode == 0 && Directory.Exists(iconJunction);
                VolumeIoGate.TestVolumeResolver = path =>
                    Under(path, iconOutsideDir) ? iconOutsideVolume
                    : Under(path, iconScopeDir) ? iconScopeVolume
                    : iconBaseResolver?.Invoke(path);
                ReadPathPins.TestHandleVolume = _ => iconScopeVolume;
                results["Fresh drive mapping cannot expand an existing icon lease"] = formats.All(file =>
                    AppIconService.ReadAppIcon("probe", file, null, iconScope, realReads) is null);
                using var iconReads = VolumeIoGate.Shared.AcquireReads(iconScope.Roots);
                bool iconJunctionRejected = iconJunctionCreated
                    && AppIconService.ReadAppIcon("probe", Path.Combine(iconJunction, "outside.png"), null, iconScope, iconReads) is null;
                bool iconNormalExtracted = AppIconService.ReadAppIcon("probe", iconInside + ",0", null, iconScope, iconReads) is { Length: > 0 };
                bool iconExeNormalExtracted = AppIconService.ReadAppIcon("probe", iconExe, null, iconScope, iconReads) is { Length: > 0 };
                VolumeIoGate.TestVolumeResolver = path =>
                    string.Equals(PathScope.Normalize(path), PathScope.Normalize(iconScopeDir), StringComparison.OrdinalIgnoreCase)
                        ? iconScopeVolume
                    : Under(path, iconScopeDir) ? iconOutsideVolume
                    : iconBaseResolver?.Invoke(path);
                bool iconMismatchRejected = AppIconService.ReadAppIcon("probe", iconInside, null, iconScope, iconReads) is null;
                bool iconExeMismatchRejected = AppIconService.ReadAppIcon("probe", iconExe, null, iconScope, iconReads) is null;
                results["Icon reads reject cross-volume links and outside physical volumes while same-volume icons extract"] =
                    iconRealExtracted && iconRealOutsideRejected && iconExeRealExtracted && iconJunctionRejected
                    && iconNormalExtracted && iconExeNormalExtracted && iconMismatchRejected && iconExeMismatchRejected;
                metrics["icon"] = $"real={iconRealExtracted};exe={iconExeRealExtracted};outside={iconRealOutsideRejected};junction={iconJunctionRejected};normal={iconNormalExtracted};exeNormal={iconExeNormalExtracted};mismatch={iconMismatchRejected};exeMismatch={iconExeMismatchRejected}";
                if (iconJunctionCreated) Directory.Delete(iconJunction);
            }
            finally
            {
                AppIconService.TestBrandRoot = null;
                PathScope.TestBeforeFullPath = ReadPathPins.TestBeforeOpen = null;
                ReadPathPins.TestParentReparse = null;
                VolumeIoGate.TestVolumeResolver = iconBaseResolver;
                ReadPathPins.TestHandleVolume = null;
                AppIconService.TestBeforeExtraction = null;
            }

            var launcher = new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                @"/d /c start """" /b powershell.exe -NoProfile -Command ""Start-Sleep -Seconds 3""");
            results["A live child prevents confirmation after launcher exit"] =
                !await UninstallJob.RunAsync(launcher, TimeSpan.FromSeconds(1));
            results["A tracked empty job can confirm termination"] =
                await UninstallJob.RunAsync(new(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c exit 0"), limit);

            var system = VolumeIoGate.Shared.Resolve(Environment.SystemDirectory);
            using (var metadata = await Task.Run(() => StartupManagerService.AcquireScanReads(default)))
            using (var writer = VolumeIoGate.Shared.TryReserveWrite([system]))
            {
                var drained = writer!.WaitForReadsDrainedAsync(default);
                bool blocked = metadata.Token.IsCancellationRequested && !drained.IsCompleted;
                metadata.Dispose();
                await drained.WaitAsync(limit);
                results["Startup metadata read on the system drive is preempted and drained"] = blocked;
            }

            var releaseWrite = Signal();
            var held = store.TestWriteAsync(cPath, releaseWrite.Task);
            var counts = new ConcurrentDictionary<string, int>();
            void Count(string category, ScanContext ctx) =>
                counts.AddOrUpdate(category + (ctx.Scope.Roots.Any(root => Under(root, rootC)) ? "C" : "D"), 1, (_, n) => n + 1);
            store.TestAppCachesScan = (ctx, _) => { Count("cache", ctx); return Task.FromResult(new List<CacheItem>()); };
            store.TestDevDeepScan = (ctx, _) => { Count("deep", ctx); return Task.FromResult(new List<DevItem>()); };
            store.TestOptimizationScan = (ctx, _) => { Count("startup", ctx); return Task.FromResult(new List<StartupAppItem>()); };
            store.TestDevGlobalScan = (ctx, _) => { Count("global", ctx); return Task.FromResult(new List<DevItem>()); };
            store.TestLargeFilesScan = (_, ctx, _) => { Count("large", ctx); return Task.FromResult(new List<LargeFileItem>()); };
            store.TestOneDriveScan = (ctx, _) => { Count("cloud", ctx); return Task.FromResult(new List<OneDriveFileItem>()); };
            store.TestEverythingElseScan = (ctx, _) => { Count("folders", ctx); return Task.FromResult(new List<EverythingElseFolder>()); };
            store.TestUninstallScan = (ctx, _) =>
            {
                Count("apps", ctx);
                return Task.FromResult((new List<InstalledAppItem>(), new List<OrphanLeftoverItem>(), new List<CliToolItem>()));
            };
            await store.ScanEverythingAsync().WaitAsync(limit);
            bool deferred = counts.Count == 7 && counts.ContainsKey("cacheD") && counts.ContainsKey("deepD");
            releaseWrite.TrySetResult(true);
            results["Blocked scan requests replay every C category and scope-wide startup"] =
                await held.WaitAsync(limit) && deferred && counts.Count == 15 && counts.Values.All(n => n == 1);
            metrics["deferred"] = counts.ToArray();

            var restoreVolumes = new ConcurrentQueue<string>();
            var pinVolumeSerialD = volD.SerialNumber;
            RecycleBin.TestHandleVolumeSerial = (_, _) => pinVolumeSerialD;
            RecycleBin.TestHandleVolumeGuid = (_, _) => volD.VolumeGuid;
            store.TestLargeFilesScan = (_, ctx, _) =>
            {
                bool isC = ctx.Scope.Roots.Any(root => Under(root, rootC));
                restoreVolumes.Enqueue(isC ? "C" : "D");
                return Task.FromResult<List<LargeFileItem>>(isC ? [] : [dItem]);
            };
            await store.ScanLargeFilesAsync();
            await store.StartDuplicateCheckAsync().WaitAsync(limit);
            bool hadResult = store.HasDuplicateResult;
            restoreVolumes.Clear();
            store.TestRestoreTrash = _ => Task.FromResult(new TrashActionResult(1, []));
            store.TestRestorePaths = [dPath];
            var restored = await store.ActOnTrashAsync(true, [rootD], null).WaitAsync(limit);
            results["Restore invalidates D duplicate state and only rescans D"] =
                hadResult && restored?.Requested == 1 && restoreVolumes.SequenceEqual(["D"])
                && store.DuplicateStatus == DuplicateCheckStatus.NotChecked;

            File.WriteAllBytes(cPath, new byte[222]);
            var cOnlyItem = Large(cPath, 222);
            store.TestLargeFilesScan = (_, ctx, _) =>
            {
                bool isC = ctx.Scope.Roots.Any(root => Under(root, rootC));
                restoreVolumes.Enqueue(isC ? "C" : "D");
                return Task.FromResult<List<LargeFileItem>>(isC ? [cOnlyItem] : []);
            };
            await store.ScanLargeFilesAsync();
            await store.StartDuplicateCheckAsync().WaitAsync(limit);
            bool initialNoDuplicates = store.HasDuplicateResult && store.DuplicateStatus == DuplicateCheckStatus.CompletedNoDuplicates;
            restoreVolumes.Clear();
            store.TestRestoreTrash = _ => Task.FromResult(new TrashActionResult(1, []));
            store.TestLargeFilesScan = (_, ctx, _) =>
            {
                restoreVolumes.Enqueue("D");
                return Task.FromResult<List<LargeFileItem>>([Large(dPath, 222)]);
            };
            File.WriteAllBytes(dPath, new byte[222]);
            var restoredIntoEmpty = await store.ActOnTrashAsync(true, [rootD], null).WaitAsync(limit);
            bool scopeInvalidated = restoredIntoEmpty?.Requested == 1 && restoreVolumes.SequenceEqual(["D"])
                && !store.HasDuplicateResult && store.LargeFileItems.Any(i => i.FullPath == dPath)
                && store.LargeFileItems.Contains(cOnlyItem);
            var junction = Path.Combine(rootD, "redirect");
            using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /c mklink /J \"{junction}\" \"{rootC}\"")
                { UseShellExecute = false, CreateNoWindow = true }))
            {
                await mklink!.WaitForExitAsync().WaitAsync(limit);
                bool called = false;
                store.TestRestorePaths = [Path.Combine(junction, "nested", "restored.bin")];
                store.TestRestoreTrash = _ => { called = true; return Task.FromResult(new TrashActionResult(1, [])); };
                using var reader = VolumeIoGate.Shared.AcquireRead(volC);
                var denied = await store.ActOnTrashAsync(true, [rootD], null).WaitAsync(limit);
                results["D restore through a junction to an active C reader is rejected"] =
                    mklink.ExitCode == 0 && !called && denied?.Requested == 0 && !reader.Token.IsCancellationRequested;
                if (mklink.ExitCode == 0) Directory.Delete(junction);
            }
            store.TestRestorePaths = null;
            store.TestRestoreTrash = null;
            results["Restoring into previously empty D invalidates all-drive no-duplicates result"] = initialNoDuplicates && scopeInvalidated;

            var pinBase = Directory.CreateDirectory(Path.Combine(rootD, "pin-base")).FullName;
            var pinParent = Directory.CreateDirectory(Path.Combine(pinBase, "parent")).FullName;
            var pinBaseMoved = pinBase + "-moved";
            var pinParentMoved = pinParent + "-moved";
            bool pinParentBlocked = false, pinAncestorBlocked = false;
            store.TestRestorePaths = [Path.Combine(pinParent, "restored.bin")];
            store.TestRestoreTrash = _ =>
            {
                pinParentBlocked = RenameBlocked(pinParent, pinParentMoved);
                pinAncestorBlocked = RenameBlocked(pinBase, pinBaseMoved);
                return Task.FromResult(new TrashActionResult(1, []));
            };
            var pinned = await store.ActOnTrashAsync(true, [rootD], null).WaitAsync(limit);
            bool pinParentReleased = RoundTripRename(pinParent, pinParentMoved);
            bool pinAncestorReleased = RoundTripRename(pinBase, pinBaseMoved);
            results["Restore pins existing destination ancestors and releases them after restore"] =
                pinned?.Requested == 1 && pinParentBlocked && pinAncestorBlocked
                && pinParentReleased && pinAncestorReleased;

            var missingBase = Directory.CreateDirectory(Path.Combine(rootD, "pin-missing-base")).FullName;
            var missingBaseMoved = missingBase + "-moved";
            var missingDir = Path.Combine(missingBase, "missing");
            var missingDeep = Path.Combine(missingDir, "nested");
            bool missingAncestorBlocked = false, missingCreated = false, missingDeepBlocked = false;
            store.TestRestorePaths = [Path.Combine(missingDeep, "restored.bin")];
            store.TestRestoreTrash = _ =>
            {
                missingAncestorBlocked = RenameBlocked(missingBase, missingBaseMoved);
                missingCreated = Directory.Exists(missingDir) && Directory.Exists(missingDeep);
                missingDeepBlocked = RenameBlocked(missingDir, missingDir + "-moved")
                    && RenameBlocked(missingDeep, missingDeep + "-moved");
                return Task.FromResult(new TrashActionResult(1, []));
            };
            bool rollbackPinned = false;
            RecycleBin.TestBeforeRemoveDirectory = path =>
            {
                if (path == missingDeep) rollbackPinned = RenameBlocked(path, path + "-swap")
                    && RenameBlocked(missingBase, missingBaseMoved);
            };
            var missingPinned = await store.ActOnTrashAsync(true, [rootD], null).WaitAsync(limit);
            RecycleBin.TestBeforeRemoveDirectory = null;
            results["Restore cleanup holds ancestor and child through disposition"] = rollbackPinned;
            bool missingAncestorReleased = RoundTripRename(missingBase, missingBaseMoved);
            bool missingCleaned = !Directory.Exists(missingDir) && !Directory.Exists(missingDeep);
            results["Restore pins and safely pre-creates missing parent levels, then cleans them when empty"] =
                missingPinned?.Requested == 1 && missingAncestorBlocked && missingCreated && missingDeepBlocked
                && missingAncestorReleased && missingCleaned;

            var keepBase = Directory.CreateDirectory(Path.Combine(rootD, "pin-keep-base")).FullName;
            var keepParent = Path.Combine(keepBase, "restored", "deep");
            store.TestRestorePaths = [Path.Combine(keepParent, "restored.bin")];
            store.TestRestoreTrash = _ =>
            {
                Directory.CreateDirectory(keepParent);
                File.WriteAllText(Path.Combine(keepParent, "restored.bin"), "restored");
                return Task.FromResult(new TrashActionResult(1, []));
            };
            var kept = await store.ActOnTrashAsync(true, [rootD], null).WaitAsync(limit);
            bool keptPreserved = kept?.Requested == 1 && File.Exists(Path.Combine(keepParent, "restored.bin"));
            bool keptReleased = RoundTripRename(keepParent, keepParent + "-moved");
            results["Restore keeps pre-created directories containing restored files and releases their handles"] =
                keptPreserved && keptReleased;

            var raceBase = Directory.CreateDirectory(Path.Combine(rootD, "pin-race-base")).FullName;
            var raceJunction = Path.Combine(raceBase, "missing");
            bool raced = false, raceCalled = false;
            RecycleBin.TestBeforeCreateDirectory = path =>
            {
                using var mklink = Process.Start(new ProcessStartInfo(
                    Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /c mklink /J \"{path}\" \"{rootC}\"")
                    { UseShellExecute = false, CreateNoWindow = true });
                raced = mklink!.WaitForExit(5000) && mklink.ExitCode == 0;
            };
            store.TestRestorePaths = [Path.Combine(raceJunction, "nested", "restored.bin")];
            store.TestRestoreTrash = _ => { raceCalled = true; return Task.FromResult(new TrashActionResult(1, [])); };
            var raceDenied = await store.ActOnTrashAsync(true, [rootD], null).WaitAsync(limit);
            RecycleBin.TestBeforeCreateDirectory = null;
            results["Restore refuses a junction inserted after probing a missing child"] =
                raced && !raceCalled && raceDenied?.Requested == 0 && !Directory.Exists(Path.Combine(rootC, "nested"));
            if (raced) Directory.Delete(raceJunction);

            var mismatchBase = Directory.CreateDirectory(Path.Combine(rootD, "pin-mismatch-base")).FullName;
            var mismatchParent = Path.Combine(mismatchBase, "missing", "nested");
            bool mismatchRestoreCalled = false;
            store.TestRestorePaths = [Path.Combine(mismatchParent, "restored.bin")];
            store.TestRestoreTrash = _ => { mismatchRestoreCalled = true; return Task.FromResult(new TrashActionResult(1, [])); };
            var baseResolver = VolumeIoGate.TestVolumeResolver;
            TrashActionResult? mismatch;
            try
            {
                VolumeIoGate.TestVolumeResolver = path =>
                    string.Equals(path, mismatchParent, StringComparison.OrdinalIgnoreCase) ? volC : baseResolver?.Invoke(path);
                mismatch = await store.ActOnTrashAsync(true, [rootD], null).WaitAsync(limit);
            }
            finally { VolumeIoGate.TestVolumeResolver = baseResolver; }
            results["Restore rejects a pinned ancestor that resolves to a different physical volume"] =
                !mismatchRestoreCalled && mismatch?.Requested == 0;

            var pinVolumeSerialC = volC.SerialNumber;
            var multiBaseC = Directory.CreateDirectory(Path.Combine(rootC, "multi-pin-base")).FullName;
            var multiParentC = Directory.CreateDirectory(Path.Combine(multiBaseC, "parent")).FullName;
            var multiDrive = MapProbeDrive(rootD);
            var multiBaseD = multiDrive is null ? "" : Directory.CreateDirectory(Path.Combine(multiDrive, "multi-pin-base")).FullName;
            var multiParentD = multiDrive is null ? "" : Directory.CreateDirectory(Path.Combine(multiBaseD, "parent")).FullName;
            var multiBaseCMoved = multiBaseC + "-moved";
            var multiParentCMoved = multiParentC + "-moved";
            var multiBaseDMoved = multiBaseD + "-moved";
            var multiParentDMoved = multiParentD + "-moved";
            bool multiParentsBlocked = false, multiAncestorsBlocked = false;
            TrashActionResult? multiRestored = null;
            bool multiReleased = false;
            var multiBaseResolver = VolumeIoGate.TestVolumeResolver;
            if (multiDrive is not null)
            {
                VolumeIoGate.TestVolumeResolver = path =>
                    Under(path, multiDrive) ? volD : multiBaseResolver?.Invoke(path);
                RecycleBin.TestHandleVolumeSerial = (path, _) =>
                    Under(path, multiDrive) ? pinVolumeSerialD : pinVolumeSerialC;
                RecycleBin.TestHandleVolumeGuid = (path, _) =>
                    Under(path, multiDrive) ? volD.VolumeGuid : volC.VolumeGuid;
                store.TestRestorePaths =
                [
                    Path.Combine(multiParentC, "restored-c.bin"),
                    Path.Combine(multiParentD, "restored-d.bin"),
                ];
                store.TestRestoreTrash = _ =>
                {
                    multiParentsBlocked = RenameBlocked(multiParentC, multiParentCMoved)
                        && RenameBlocked(multiParentD, multiParentDMoved);
                    multiAncestorsBlocked = RenameBlocked(multiBaseC, multiBaseCMoved)
                        && RenameBlocked(multiBaseD, multiBaseDMoved);
                    return Task.FromResult(new TrashActionResult(2, []));
                };
                multiRestored = await store.ActOnTrashAsync(true, [rootC, rootD], null).WaitAsync(limit);
                multiReleased = RoundTripRename(multiParentC, multiParentCMoved)
                    && RoundTripRename(multiBaseC, multiBaseCMoved)
                    && RoundTripRename(multiParentD, multiParentDMoved)
                    && RoundTripRename(multiBaseD, multiBaseDMoved);
                VolumeIoGate.TestVolumeResolver = multiBaseResolver;
            }
            results["Restore pins and releases ancestors across multiple physical volumes"] =
                multiDrive is not null && multiRestored?.Requested == 2 && multiParentsBlocked
                && multiAncestorsBlocked && multiReleased;
            if (multiDrive is not null) RunProbeCommand($"subst {multiDrive} /D");
            RecycleBin.TestHandleVolumeSerial = null;
            RecycleBin.TestHandleVolumeGuid = null;

            store.TestRestorePaths = null;
            store.TestRestoreTrash = null;

            foreach (bool fail in new[] { true, false })
            {
                void StopOther(ScanContext ctx)
                {
                    if (!ctx.Scope.Roots.Any(root => Under(root, rootD))) return;
                    if (fail) throw new IOException("Expected sibling failure");
                    throw new OperationCanceledException();
                }
                File.WriteAllBytes(cPath, new byte[222]);
                var localFile = Large(cPath, 222);
                var localDev = new DevItem
                {
                    Id = "probe-dev", Title = "Probe", Subtitle = "", Explanation = "",
                    Paths = [cacheDir], Bytes = 4096, LastModified = DateTime.Now,
                    Level = SafetyLevel.Safe, Section = DevSectionKind.GlobalCache,
                };
                store.TestLargeFilesScan = (_, ctx, _) =>
                {
                    StopOther(ctx);
                    return Task.FromResult<List<LargeFileItem>>([localFile]);
                };
                store.TestDevGlobalScan = (ctx, _) =>
                {
                    StopOther(ctx);
                    return Task.FromResult<List<DevItem>>([localDev]);
                };
                await store.TestStartScanBatchAsync(CleanCategory.LargeFiles, CleanCategory.DevGlobalCaches);
                store.LargeMinBytes = 0;
                store.DevFilter = DevSectionFilter.GlobalCache;
                store.RefreshAllFilteredViews();
                localFile.IsSelected = localDev.IsSelected = true;
                store.NotifySelection();
                var phase = fail ? ScanPhase.Failed : ScanPhase.NotScanned;
                results[$"C completed rows remain actionable with D {phase}"] =
                    store.LargePhase == phase && store.DevGlobalPhase == phase
                    && store.FilteredLargeFiles.Contains(localFile) && store.CanCleanSelectedLargeFiles()
                    && store.FilteredDevItems.Contains(localDev) && store.CanCleanSelectedDev();
                localFile.IsSelected = localDev.IsSelected = false;
            }

            bool staleLeftover = true;
            store.TestUninstallScan = (ctx, _) =>
            {
                bool local = ctx.Scope.Roots.Any(root => Under(root, rootC));
                var apps = new List<InstalledAppItem>();
                if (!local || staleLeftover) apps.Add(new()
                {
                    Key = "split-app", DisplayName = "Fixture", Publisher = "", DisplayVersion = "",
                    InstallLocation = local ? null : rootD, AppBytes = local ? 0 : 4096,
                    Leftovers = local ? [new() { Path = cacheDir, ScopeLabel = "C", Bytes = 512, IsExactMatch = true }] : [],
                });
                return Task.FromResult((apps, new List<OrphanLeftoverItem>(), new List<CliToolItem>()));
            };
            await store.TestStartScanBatchAsync(CleanCategory.Uninstaller);
            store.TestCaptureCurrentScopeSnapshot();
            store.TestRestoreCurrentScopeSnapshot();
            bool split = store.InstalledApps.Single().TotalBytes == 4608;
            staleLeftover = false;
            await store.TestScanVolumeAsync(volC.Key, CleanCategory.Uninstaller);
            results["Restored D installation loses only the replaced C leftovers"] =
                split && store.InstalledApps.Single() is { TotalBytes: 4096, Leftovers.Count: 0 };
            store.TestLargeFilesScan = (_, _, _) => Task.FromResult(new List<LargeFileItem>());
            store.TestDevGlobalScan = (_, _) => Task.FromResult(new List<DevItem>());

            var planInstall = Directory.CreateDirectory(Path.Combine(rootD, "plan-install")).FullName;
            var planLeftover = Directory.CreateDirectory(Path.Combine(rootD, "plan-leftover")).FullName;
            var planApp = new InstalledAppItem
            {
                Key = "probe-plan-app", DisplayName = "Probe Plan App", Publisher = "Probe",
                DisplayVersion = "1.0", InstallLocation = planInstall, AppBytes = 1024,
                Leftovers = [new() { Path = planLeftover, ScopeLabel = "D", Bytes = 2048, IsExactMatch = true }],
            };
            var planEntered = Signal();
            CancellationToken planToken = default;
            var planRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestUninstallPlanGate = async gateToken =>
            {
                planToken = gateToken;
                planEntered.TrySetResult(true);
                await planRelease.Task.WaitAsync(gateToken);
            };
            var planning = store.BuildUninstallCleanupPlanAsync([planApp]);
            await planEntered.Task.WaitAsync(limit);
            bool planReadHeld = !planning.IsCompleted && VolumeIoGate.Shared.TestActiveReadCount(rootD) > 0;
            var planDrain = VolumeIoGate.Shared.DrainAsync();
            await Task.Delay(60);
            bool planDrainWaits = !planDrain.IsCompleted;
            bool planWriterReserved, planCanceled, planReadsDrained;
            using (var planningWriter = VolumeIoGate.Shared.TryReserveWrite([volD]))
            {
                planWriterReserved = planningWriter is not null;
                var writerDrain = planningWriter?.WaitForReadsDrainedAsync();
                var planResult = await planning.WaitAsync(limit);
                planCanceled = planToken.IsCancellationRequested && planResult is null;
                if (writerDrain is not null) await writerDrain.WaitAsync(limit);
                planReadsDrained = VolumeIoGate.Shared.TestActiveReadCount(rootD) == 0;
            }
            await planDrain.WaitAsync(limit);
            results["Uninstall cleanup planning holds a target-volume read lease until drained or preempted"] =
                planReadHeld && planWriterReserved && planDrainWaits && planCanceled && planReadsDrained;
            planRelease.TrySetResult(true);
            store.TestUninstallPlanGate = null;
            using (var planWriter = VolumeIoGate.Shared.TryReserveWrite([volD]))
            {
                bool writerHeld = planWriter is not null;
                var blockedPlan = store.BuildUninstallCleanupPlanAsync([planApp]);
                await Task.Delay(120);
                bool blockedWaiting = !blockedPlan.IsCompleted && VolumeIoGate.Shared.TestActiveReadCount(rootD) == 0;
                planWriter?.Dispose();
                var completedPlan = await blockedPlan.WaitAsync(limit);
                results["Uninstall cleanup planning waits for an active same-volume write and then completes"] =
                    writerHeld && blockedWaiting && completedPlan is not null
                    && VolumeIoGate.Shared.TestActiveReadCount(rootD) == 0;
            }

            int starts = 0;
            var firstStartup = Signal();
            store.TestOptimizationScan = async (_, token) =>
            {
                if (Interlocked.Increment(ref starts) == 1)
                {
                    firstStartup.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, token);
                }
                return [];
            };
            var startup = store.TestStartScanBatchAsync(CleanCategory.Optimization);
            await firstStartup.Task.WaitAsync(limit);
            var resumed = await store.TestWriteAsync(cPath, Task.CompletedTask).WaitAsync(limit);
            await startup.WaitAsync(limit);
            results["Interrupted scope-wide startup resumes after write"] =
                resumed && starts == 2 && store.OptimizationPhase == ScanPhase.Done;

            var savedDeep = store.TestDevDeepScan;
            var savedB31Dev = store.TestDevGlobalScan;
            var savedB31Large = store.TestLargeFilesScan;
            var b31LargePath = Path.Combine(rootC, "b31-large.bin");
            File.WriteAllBytes(b31LargePath, new byte[128]);
            var b31DevC = new DevItem
            {
                Id = "b31-dev", Title = "B31 Dev", Subtitle = "", Explanation = "",
                Paths = [Path.Combine(rootC, "b31-dev-cache")], Bytes = 1024, LastModified = DateTime.Now,
                Level = SafetyLevel.Safe, Section = DevSectionKind.GlobalCache,
            };
            var b31DevD = new DevItem
            {
                Id = "b31-dev", Title = "B31 Dev", Subtitle = "", Explanation = "",
                Paths = [Path.Combine(rootD, "b31-dev-cache")], Bytes = 2048, LastModified = DateTime.Now,
                Level = SafetyLevel.Safe, Section = DevSectionKind.GlobalCache,
            };
            try
            {
                store.TestDevGlobalScan = (ctx, _) =>
                    Task.FromResult(new List<DevItem> { ctx.Scope.Roots.Any(root => Under(root, rootC)) ? b31DevC : b31DevD });
                store.TestLargeFilesScan = (_, ctx, _) =>
                    Task.FromResult<List<LargeFileItem>>(ctx.Scope.Roots.Any(root => Under(root, rootC))
                        ? [Large(b31LargePath, 128)] : []);
                await store.TestScanVolumeAsync(volC.Key, CleanCategory.DevGlobalCaches).WaitAsync(limit);
                await store.TestScanVolumeAsync(volC.Key, CleanCategory.LargeFiles).WaitAsync(limit);
                foreach (var item in store.LargeFileItems) item.IsSelected = false;
                var b31DevRow = store.DevItems.Single(item => item.Id == "b31-dev");
                var b31LargeRow = store.LargeFileItems.Single(item => item.FullPath == b31LargePath);
                b31DevRow.IsSelected = true;
                b31LargeRow.IsSelected = true;
                store.NotifySelection();
                var b31BeforePaths = b31DevRow.Paths.ToArray();
                var b31Selected = store.LargeFileItems.Where(i => i.IsSelected).ToList();
                var b31Targets = b31Selected.Select(i => i.FullPath).ToList();
                using var b31Guard = new ConfirmationGuard(store, () =>
                    b31Selected.SequenceEqual(store.LargeFileItems.Where(i => i.IsSelected)),
                    b31Targets, [CleanCategory.LargeFiles]);
                b31Guard.Watch(store.LargeFileItems, selections: true);
                bool b31InitiallyValid = b31Guard.IsValid();
                await store.TestScanVolumeAsync(volD.Key, CleanCategory.DevGlobalCaches).WaitAsync(limit);
                var b31Merged = store.DevItems.Single(item => item.Id == "b31-dev");
                bool b31MergedChanged = b31Merged.Paths.Count == 2 && b31Merged.IsSelected
                    && !b31Merged.Paths.SequenceEqual(b31BeforePaths, StringComparer.OrdinalIgnoreCase);
                bool b31GuardStillValid = b31Guard.IsValid();
                bool b31AdmissionStillValid = store.ValidateConfirmationSnapshot(
                    b31Guard.Expected, b31Targets, [CleanCategory.LargeFiles]);
                results["Unrelated category scan merge keeps the large-file confirmation valid"] =
                    b31InitiallyValid && b31MergedChanged && b31GuardStillValid && b31AdmissionStillValid;
                metrics["b31"] = $"initial={b31InitiallyValid};merged={b31MergedChanged};guard={b31GuardStillValid};admission={b31AdmissionStillValid}";
                b31LargeRow.IsSelected = false;
                store.NotifySelection();
                bool b31SameCategoryInvalid = !b31Guard.IsValid()
                    && !store.ValidateConfirmationSnapshot(b31Guard.Expected, b31Targets, [CleanCategory.LargeFiles]);
                results["Same-category large-file selection change still invalidates the confirmation"] =
                    b31SameCategoryInvalid;
                b31LargeRow.IsSelected = true;
                store.NotifySelection();
                foreach (bool change in new[] { false, true })
                {
                    var readerEntered = Signal();
                    var releaseReader = Signal();
                    var drained = Signal();
                    var resume = Signal();
                    var reader = Task.Run(async () =>
                    {
                        using var lease = VolumeIoGate.Shared.AcquireRead(volC);
                        readerEntered.TrySetResult(true);
                        await releaseReader.Task.WaitAsync(limit);
                    });
                    await readerEntered.Task.WaitAsync(limit);
                    int backgroundEnumerations = 0;
                    int uiThread = Environment.CurrentManagedThreadId;
                    store.TestSelectionEnumeration = () =>
                    {
                        if (Environment.CurrentManagedThreadId != uiThread) Interlocked.Increment(ref backgroundEnumerations);
                    };
                    var prepare = store.TestPrepareSelectionAsync(b31LargePath, () =>
                    {
                        drained.TrySetResult(true);
                        return resume.Task.Wait(limit);
                    });
                    releaseReader.TrySetResult(true);
                    await reader.WaitAsync(limit);
                    await drained.Task.WaitAsync(limit);
                    await store.TestScanVolumeAsync(volD.Key, CleanCategory.DevDeep).WaitAsync(limit);
                    var rows = store.DevItems.ToArray();
                    var dev = (PurgeWin.Utilities.BulkObservableCollection<DevItem>)store.DevItems;
                    if (change)
                    {
                        b31LargeRow.IsSelected = false;
                        b31LargeRow.IsSelected = true;
                    }
                    resume.TrySetResult(true);
                    for (int n = 0; n < 100; n++) dev.ReplaceAll(rows);
                    results[$"Admission after read drain survives UI resets and tracks selection change {change}"] =
                        await prepare.WaitAsync(limit) == !change && backgroundEnumerations == 0;
                    store.TestSelectionEnumeration = null;
                }
                var b31FreshSelected = store.LargeFileItems.Where(i => i.IsSelected).ToList();
                var b31FreshTargets = b31FreshSelected.Select(i => i.FullPath).ToList();
                using var b31FreshGuard = new ConfirmationGuard(store, () =>
                    b31FreshSelected.SequenceEqual(store.LargeFileItems.Where(i => i.IsSelected)),
                    b31FreshTargets, [CleanCategory.LargeFiles]);
                b31FreshGuard.Watch(store.LargeFileItems, selections: true);
                bool b31FreshValid = b31FreshGuard.IsValid();
                store.TestPublishCleanSlot(CleanCategory.LargeFiles);
                bool b31VersionInvalid = !b31FreshGuard.IsValid()
                    && !store.ValidateConfirmationSnapshot(b31FreshGuard.Expected, b31FreshTargets, [CleanCategory.LargeFiles]);
                results["Large-file scan version change still invalidates the confirmation"] =
                    b31FreshValid && b31VersionInvalid;

                var deepPath = Path.Combine(rootD, "deep-artifact");
                var deep = new DevItem
                {
                    Id = "deep-artifact", Title = "Deep", Subtitle = "", Explanation = "",
                    Paths = [deepPath], Bytes = 128, LastModified = DateTime.Now,
                    Level = SafetyLevel.Medium, Section = DevSectionKind.ProjectArtifact
                };
                store.TestDevDeepScan = (ctx, _) => Task.FromResult<List<DevItem>>(
                    ctx.Scope.Roots.Any(root => Under(root, rootD)) ? [deep] : []);
                foreach (bool global in new[] { true, false })
                {
                    var category = global ? CleanCategory.DevGlobalCaches : CleanCategory.DevDeep;
                    var otherCategory = global ? CleanCategory.DevDeep : CleanCategory.DevGlobalCaches;
                    store.DevFilter = global ? DevSectionFilter.GlobalCache : DevSectionFilter.ProjectArtifact;
                    store.RefreshAllFilteredViews();
                    var row = global ? b31Merged : deep;
                    row.IsSelected = true;
                    foreach (var path in row.Paths) Directory.CreateDirectory(path);
                    using var devGuard = new ConfirmationGuard(store, () => store.MatchesDevSelection([row]),
                        row.Paths, [category]);
                    await store.TestScanVolumeAsync(volD.Key, otherCategory).WaitAsync(limit);
                    bool stable = store.DevItems.Contains(row) && devGuard.IsValid()
                        && store.ValidateConfirmationSnapshot(devGuard.Expected, row.Paths, [category]);
                    var cleaned = await store.CleanSelectedDevAsync(devGuard.Expected).WaitAsync(limit);
                    results[$"{category} survives {otherCategory} publication through execution"] =
                        stable && cleaned?.MovedCount == row.Paths.Count;
                    metrics[category.ToString()] = $"stable={stable};moved={cleaned?.MovedCount};expected={row.Paths.Count}";
                    results[$"{category} confirmation expires after its own rescan"] = !devGuard.IsValid();
                }
            }
            finally
            {
                store.TestDevDeepScan = savedDeep;
                store.TestDevGlobalScan = savedB31Dev;
                store.TestLargeFilesScan = savedB31Large;
            }

            bool removeD = false;
            store.TestAppCachesScan = (ctx, _) =>
            {
                bool isC = ctx.Scope.Roots.Any(root => Under(root, rootC));
                string path = isC ? cacheDir : dPath;
                long bytes = isC ? 2048 : 4096;
                return Task.FromResult<List<CacheItem>>(!isC && removeD ? [] :
                    [new() { Entry = entry, Paths = [path], Bytes = bytes, LastModified = DateTime.Now,
                        CleanupTargets = [new(path, bytes)] }]);
            };
            await store.ScanAppCachesAsync();
            store.TestCaptureCurrentScopeSnapshot();
            store.TestRestoreCurrentScopeSnapshot();
            bool combined = store.CacheItems.Sum(item => item.Bytes) == 6144;
            removeD = true;
            await store.TestScanVolumeAsync(volD.Key, CleanCategory.AppCaches);
            results["Restored multi-volume cache replaces only D contribution"] =
                combined && store.CacheItems.Sum(item => item.Bytes) == 2048
                && store.CacheItems.SelectMany(item => item.Paths).SequenceEqual([cacheDir]);

            store.TestCaptureCurrentScopeSnapshot();
            volD = new VolumeIdentity("replacement-d", @"\\?\Volume{replacement-d}\", 7777, rootD);
            store.ResetScopeVolumesCache();
            store.ActivateCleanScope(store.CurrentScanContext.Key);
            store.TestRestoreCurrentScopeSnapshot();
            bool rejected = store.CacheItems.Count == 0 && store.LargeFileItems.Count == 0
                && !store.CanViewCleanCategory(CleanCategory.AppCaches);
            await store.ScanEverythingAsync(force: false).WaitAsync(limit);
            results["Physical replacement rejects stale rows and requires a fresh scan"] =
                rejected && store.CanViewCleanCategory(CleanCategory.AppCaches);

            var protectionProbes = new List<string>();
            UninstallScanner.TestProtectionRootExists = path =>
            {
                protectionProbes.Add(path);
                return Directory.Exists(path);
            };
            store.Settings.SelectedDrive = rootD;
            store.RefreshDisk();
            try
            {
                var scoped = store.CurrentScanContext.Scope;
                var scopedPlan = await store.BuildUninstallCleanupPlanAsync([planApp]).WaitAsync(limit);
                results["Single-drive D uninstall planning skips out-of-scope AppData protection probes"] =
                    scoped.Roots.Count == 1
                    && string.Equals(scoped.Roots[0], rootD, StringComparison.OrdinalIgnoreCase)
                    && protectionProbes.Count == 0 && scopedPlan is not null;
            }
            finally { UninstallScanner.TestProtectionRootExists = null; }
            store.Settings.SelectedDrive = DriveVolumeItem.AllDrivesKey;
            store.RefreshDisk();
            store.ResetScopeVolumesCache();

            var protectionEntered = Signal();
            using var protectionBlock = new ManualResetEventSlim(false);
            CancellationToken protectionToken = default;
            UninstallScanner.TestProtectionIndexEntered = token =>
            {
                protectionToken = token;
                protectionEntered.TrySetResult(true);
                protectionBlock.Wait(limit);
            };
            try
            {
                var exitPlanning = store.BuildUninstallCleanupPlanAsync([planApp]);
                await protectionEntered.Task.WaitAsync(limit);
                bool exitPlanHeld = !exitPlanning.IsCompleted;
                var exitShutdown = AppExitCoordinator.OnWindowClosedAsync();
                for (int i = 0; i < 80 && !protectionToken.IsCancellationRequested; i++)
                    await Task.Delay(25);
                bool exitCanceledProtection = protectionToken.IsCancellationRequested;
                protectionBlock.Set();
                UninstallScanner.TestProtectionIndexEntered = null;
                var exitPlan = await exitPlanning.WaitAsync(limit);
                await exitShutdown.WaitAsync(limit);
                results["Uninstall planning protection index cancels on exit"] =
                    exitPlanHeld && exitCanceledProtection && exitPlan is null;
                AppExitCoordinator.TestReset();
            }
            finally
            {
                protectionBlock.Set();
                UninstallScanner.TestProtectionIndexEntered = null;
            }

            foreach (bool tray in new[] { false, true })
            {
                AppExitCoordinator.TestReset();
                int exits = 0;
                AppExitCoordinator.TestExitSink = () => exits++;
                using var write = VolumeIoGate.Shared.TryReserveWrite([volC]);
                var shutdown = tray ? AppExitCoordinator.ExitAsync() : AppExitCoordinator.OnWindowClosedAsync();
                bool waited = SynchronizationContext.Current is not null && !shutdown.IsCompleted;
                await Task.Yield();
                write?.Dispose();
                await shutdown.WaitAsync(limit);
                results[$"UI continuation releases pending write during {(tray ? "tray exit" : "window close")}"] =
                    waited && write is not null && !VolumeIoGate.Shared.TestHasActiveWrites && exits == (tray ? 1 : 0);
                AppExitCoordinator.TestReset();
            }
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
            store.TestRestoreTrash = null;
            store.TestRestorePaths = null;
            store.TestUninstallPlanGate = null;
            store.TestSelectionEnumeration = null;
            RecycleBin.TestBeforeCreateDirectory = null;
            RecycleBin.TestBeforeRemoveDirectory = null;
            ReadPathPins.TestHandleVolume = null;
            RecycleBin.TestHandleVolumeSerial = originalHandleVolumeSerial;
            RecycleBin.TestHandleVolumeGuid = originalHandleVolumeGuid;
            UninstallScanner.TestProtectionRootExists = originalProtectionRootExists;
            UninstallScanner.TestProtectionIndexEntered = originalProtectionIndexEntered;
            store.TestUninstallScan = null;
            store.TestEverythingElseScan = null;
            store.TestDevGlobalScan = null;
            store.TestOneDriveScan = null;
            store.TestOptimizationScan = null;
            store.TestDuplicateCheckGate = null;
            store.TestDevDeepScan = null;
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

    private static bool RunProbeCommand(string command)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c " + command)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (process is null) return false;
            process.WaitForExit(10000);
            return process.HasExited && process.ExitCode == 0;
        }
        catch { return false; }
    }

    private static string? MapProbeDrive(string target)
    {
        var used = DriveInfo.GetDrives().Select(drive => char.ToUpperInvariant(drive.Name[0])).ToHashSet();
        for (char letter = 'Z'; letter >= 'D'; letter--)
        {
            if (used.Contains(letter)) continue;
            var root = $"{letter}:";
            if (!RunProbeCommand($"subst {root} \"{target}\"") || !Directory.Exists(root + "\\"))
            {
                RunProbeCommand($"subst {root} /D");
                continue;
            }
            return root;
        }
        return null;
    }
}
#endif
