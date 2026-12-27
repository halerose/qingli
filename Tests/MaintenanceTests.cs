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
        string ancestorJunction = Path.Combine(root, "ancestor-junction");
        string danglingJunction = Path.Combine(root, "dangling-junction");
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
            string personalInstaller = Path.Combine(updates, "Purge-1.0.2-personal-Setup.exe");
            string unrelatedArchInstaller = Path.Combine(updates, "Purge-1.0.2-win-msix-Setup.exe");
            string unrelatedLease = Path.Combine(updates, "Purge-1.0.5-win-x86-Setup.exe.partial-" + new string('d', 32) + ".lease");
            string staleLeaseName = Path.Combine(updates, "Purge-1.0.2-win-arm64-Setup.exe.lease");
            File.WriteAllBytes(validPartial, new byte[11]);
            File.WriteAllBytes(notes, new byte[13]);
            File.WriteAllBytes(invalidPartial, new byte[17]);
            File.WriteAllBytes(staleInstaller, new byte[19]);
            File.WriteAllBytes(newerInstaller, new byte[23]);
            File.WriteAllBytes(personalInstaller, new byte[37]);
            File.WriteAllBytes(unrelatedArchInstaller, new byte[41]);
            File.WriteAllBytes(unrelatedLease, new byte[43]);
            File.WriteAllBytes(staleLeaseName, new byte[47]);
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
            check("Non-standard installer names such as Purge-1.0.2-personal-Setup.exe are never stale installers",
                !listed.Contains(Path.GetFileName(personalInstaller))
                && !listed.Contains(Path.GetFileName(unrelatedArchInstaller))
                && File.Exists(personalInstaller) && File.Exists(unrelatedArchInstaller));
            check("Lease files themselves are never selected or recycled by updater cleanup",
                !listed.Contains(Path.GetFileName(unrelatedLease))
                && !listed.Contains(Path.GetFileName(staleLeaseName))
                && File.Exists(unrelatedLease) && File.Exists(staleLeaseName));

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

            string ancestorTarget = Directory.CreateDirectory(Path.Combine(root, "ancestor-target")).FullName;
            bool ancestorCreated = CreateJunction(ancestorJunction, ancestorTarget);
            check("Ancestor junction fixture was created for the update cleanup boundary check", ancestorCreated);
            if (ancestorCreated)
            {
                string ancestorUpdates = Path.Combine(ancestorJunction, "updates");
                Directory.CreateDirectory(ancestorUpdates);
                string ancestorPartial = Path.Combine(ancestorUpdates, "Purge-1.0.5-win-x64-Setup.exe.partial-" + new string('1', 32));
                string ancestorStale = Path.Combine(ancestorUpdates, "Purge-1.0.2-win-x64-Setup.exe");
                File.WriteAllBytes(ancestorPartial, new byte[53]);
                File.WriteAllBytes(ancestorStale, new byte[59]);
                int ancestorOperations = 0;
                CarefulRecycleAdapter.TestRecycleOperation = _ =>
                {
                    ancestorOperations++;
                    return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
                };
                bool ancestorValidated = UpdateFilePolicy.TryValidateUpdatesFolder(ancestorUpdates, out _, out var ancestorReparse);
                var ancestorListed = UpdateService.FindStaleInstallerFiles(ancestorUpdates, "1.0.3");
                var ancestorResult = UpdateService.RecycleStaleInstallers(ancestorUpdates, "1.0.3");
                check("An ancestor junction above the Updates folder refuses cleanup and never touches target files",
                    !ancestorValidated && ancestorReparse && ancestorListed.Count == 0
                    && ancestorResult.FreedBytes == 0 && ancestorResult.RecycledCount == 0
                    && ancestorResult.Failures.Contains(CarefulRecycleError.ReparsePoint)
                    && ancestorOperations == 0 && File.Exists(ancestorPartial) && File.Exists(ancestorStale));
                RemoveJunction(ancestorJunction);
            }

            string danglingTarget = Directory.CreateDirectory(Path.Combine(root, "dangling-target")).FullName;
            bool danglingCreated = CreateJunction(danglingJunction, danglingTarget);
            check("Dangling junction fixture was created for the update cleanup boundary check", danglingCreated);
            if (danglingCreated)
            {
                Directory.Delete(danglingTarget);
                string danglingUpdates = Path.Combine(danglingJunction, "updates");
                bool danglingValidated = UpdateFilePolicy.TryValidateUpdatesFolder(danglingUpdates, out _, out var danglingReparse);
                var danglingListed = UpdateService.FindStaleInstallerFiles(danglingUpdates, "1.0.3");
                var danglingResult = UpdateService.RecycleStaleInstallers(danglingUpdates, "1.0.3");
                check("A dangling reparse point above the Updates folder is rejected fail-closed",
                    !danglingValidated && danglingReparse && danglingListed.Count == 0
                    && danglingResult.FreedBytes == 0 && danglingResult.RecycledCount == 0
                    && danglingResult.Failures.Contains(CarefulRecycleError.ReparsePoint));
                RemoveJunction(danglingJunction);
            }

            string blockerFile = Path.Combine(root, "blocker-file");
            File.WriteAllText(blockerFile, "not a directory");
            string blockedUpdates = Path.Combine(blockerFile, "updates");
            bool blockedValidated = UpdateFilePolicy.TryValidateUpdatesFolder(blockedUpdates, out _, out var blockedReparse);
            var blockedListed = UpdateService.FindStaleInstallerFiles(blockedUpdates, "1.0.3");
            var blockedResult = UpdateService.RecycleStaleInstallers(blockedUpdates, "1.0.3");
            check("An unverifiable non-directory ancestor is rejected even when Directory.Exists is false",
                !blockedValidated && blockedReparse && blockedListed.Count == 0
                && blockedResult.FreedBytes == 0 && blockedResult.RecycledCount == 0
                && blockedResult.Failures.Contains(CarefulRecycleError.ReparsePoint)
                && File.Exists(blockerFile));

            string liveLeaseUpdates = Directory.CreateDirectory(Path.Combine(root, "live-lease-updates")).FullName;
            string liveLeasePartial = Path.Combine(liveLeaseUpdates, "Purge-1.0.5-win-x64-Setup.exe.partial-" + new string('e', 32));
            File.WriteAllBytes(liveLeasePartial, new byte[61]);
            int liveLeaseOperations = 0;
            CarefulRecycleAdapter.TestRecycleOperation = _ =>
            {
                liveLeaseOperations++;
                return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
            };
            using (var lease = ActiveUpdateDownload.Track(liveLeasePartial))
            {
                bool leaseActive = ActiveUpdateDownload.IsActive(liveLeasePartial);
                var liveListed = UpdateService.FindStaleInstallerFiles(liveLeaseUpdates, "1.0.3");
                var liveResult = UpdateService.RecycleStaleInstallers(liveLeaseUpdates, "1.0.3");
                check("A filesystem exclusive lease protects its partial file without administrative privileges",
                    leaseActive && liveListed.Count == 0 && liveResult.FreedBytes == 0
                    && liveResult.RecycledCount == 0 && liveLeaseOperations == 0 && File.Exists(liveLeasePartial));
            }
            CarefulRecycleAdapter.TestRecycleOperation = path =>
            {
                liveLeaseOperations++;
                if (File.Exists(path)) File.Delete(path);
                return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
            };
            bool releasedInactive = !ActiveUpdateDownload.IsActive(liveLeasePartial);
            long releasedFreed = UpdateService.PurgeStaleInstallers(liveLeaseUpdates, "1.0.3");
            check("Releasing the filesystem lease removes its .lease file and allows recycling the partial",
                releasedInactive && releasedFreed == 61 && liveLeaseOperations == 1
                && !File.Exists(liveLeasePartial)
                && !Directory.GetFiles(liveLeaseUpdates, "*.lease").Any());

            string identityUpdates = Directory.CreateDirectory(Path.Combine(root, "identity-updates")).FullName;
            string identityPartial = Path.Combine(identityUpdates, "Purge-1.0.5-win-x64-Setup.exe.partial-" + new string('f', 32));
            File.WriteAllBytes(identityPartial, new byte[67]);
            UpdateFileIdentity expectedIdentity = default;
            bool identityCaptured;
            using (var identityHandle = File.OpenHandle(identityPartial, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
                identityCaptured = UpdateFilePolicy.TryCaptureFileIdentity(identityHandle, out expectedIdentity);
            bool mismatchedKept = !UpdateFilePolicy.TryDeleteOwnedPartial(identityPartial,
                expectedIdentity with { CreationTimeUtcTicks = expectedIdentity.CreationTimeUtcTicks + 1 })
                && File.Exists(identityPartial);
            bool matchedDeleted = UpdateFilePolicy.TryDeleteOwnedPartial(identityPartial, expectedIdentity)
                && !File.Exists(identityPartial);
            check("Temporary cleanup deletes only the verified file identity and keeps a replaced entry",
                identityCaptured && mismatchedKept && matchedDeleted);

            string crashLeaseUpdates = Directory.CreateDirectory(Path.Combine(root, "crash-lease-updates")).FullName;
            string crashPartial = Path.Combine(crashLeaseUpdates, "Purge-1.0.5-win-x64-Setup.exe.partial-" + new string('2', 32));
            File.WriteAllBytes(crashPartial, new byte[71]);
            string crashReady = Path.Combine(root, "crash-lease-ready.txt");
            string crashRelease = Path.Combine(root, "crash-lease-release.txt");
            Process? crashChild = null;
            try
            {
                var crashStart = new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                crashStart.ArgumentList.Add("--hold-partial-lease");
                crashStart.ArgumentList.Add(crashPartial);
                crashStart.ArgumentList.Add(crashReady);
                crashStart.ArgumentList.Add(crashRelease);
                crashChild = Process.Start(crashStart);
                bool crashLeaseReady = crashChild is not null && await WaitForFileAsync(crashReady, TimeSpan.FromSeconds(10));
                bool activeBeforeCrash = ActiveUpdateDownload.IsActive(crashPartial);
                if (crashChild is not null)
                {
                    crashChild.Kill();
                    await crashChild.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
                // Process exit can precede completion of the kernel's delete-on-close cleanup.
                var releaseTimer = Stopwatch.StartNew();
                while (ActiveUpdateDownload.IsActive(crashPartial) && releaseTimer.Elapsed < TimeSpan.FromSeconds(2))
                    await Task.Delay(25);
                bool inactiveAfterCrash = !ActiveUpdateDownload.IsActive(crashPartial)
                    && !Directory.GetFiles(crashLeaseUpdates, "*.lease").Any();
                int crashOperations = 0;
                CarefulRecycleAdapter.TestRecycleOperation = path =>
                {
                    crashOperations++;
                    if (File.Exists(path)) File.Delete(path);
                    return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
                };
                long crashFreed = UpdateService.PurgeStaleInstallers(crashLeaseUpdates, "1.0.3");
                check("A crashed lease holder releases its .lease file through the OS and the partial can be purged",
                    crashLeaseReady && activeBeforeCrash && inactiveAfterCrash
                    && crashFreed == 71 && crashOperations == 1 && !File.Exists(crashPartial));
            }
            finally
            {
                if (crashChild is not null && !crashChild.HasExited)
                {
                    try { crashChild.Kill(); } catch { }
                }
                crashChild?.Dispose();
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
                    leaseFreed == 9 && leaseOperations == 1 && !File.Exists(leasePartial)
                    && !Directory.GetFiles(leaseUpdates, "*.lease").Any());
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
            RemoveJunction(ancestorJunction);
            RemoveJunction(danglingJunction);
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
            bool verifyingPartialExists = false, verifyingLeaseHeld = false, verifyingCleanupSkipped = false;
            updater.StateChanged += state =>
            {
                if (state.Stage != UpdateStage.Verifying) return;
                var activePartials = Directory.GetFiles(fixture.Folder, "*.partial-*")
                    .Where(file => !ActiveUpdateDownload.IsLeaseFile(Path.GetFileName(file))).ToArray();
                verifyingPartialExists = activePartials.Length == 1;
                if (!verifyingPartialExists) return;
                verifyingLeaseHeld = ActiveUpdateDownload.IsActive(activePartials[0]);
                int operationsBefore = operations;
                var verifyingCleanup = MaintenanceRunner.RunStaleUpdatersClean(fixture.Folder, "1.0.3");
                verifyingCleanupSkipped = verifyingCleanup.Success && verifyingCleanup.FreedBytes == 0
                    && verifyingCleanup.Failures.Count == 0 && operations == operationsBefore
                    && File.Exists(activePartials[0]);
            };
            var downloading = updater.DownloadAsync();
            await fixture.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var partials = Directory.GetFiles(fixture.Folder, "*.partial-*")
                .Where(file => !ActiveUpdateDownload.IsLeaseFile(Path.GetFileName(file))).ToArray();
            var stale = MaintenanceRunner.RunStaleUpdatersClean(fixture.Folder, "1.0.3");
            check("Stale updater cleanup skips the active update download .partial- file",
                partials.Length == 1 && partials.All(File.Exists) && operations == 0
                && stale.Success && stale.FreedBytes == 0 && stale.Failures.Count == 0);
            await downloading.WaitAsync(TimeSpan.FromSeconds(30));
            var finalPath = updater.State.InstallerPath;
            check("The active update download completes and verifies after cleanup skipped its partial file",
                updater.State.Stage == UpdateStage.Ready && finalPath is not null
                && File.Exists(finalPath) && File.ReadAllBytes(finalPath).SequenceEqual(fixture.Payload)
                && !Directory.GetFiles(fixture.Folder, "*.partial-*").Any()
                && !Directory.GetFiles(fixture.Folder, "*.lease").Any());
            check("The lease stays active through the closed-stream verify and rename window",
                verifyingPartialExists && verifyingLeaseHeld && verifyingCleanupSkipped);

            var leftoverPartial = Path.Combine(fixture.Folder, "Purge-1.0.5-win-x64-Setup.exe.partial-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(leftoverPartial, new byte[7]);
            long freedLeftover = UpdateService.PurgeStaleInstallers(fixture.Folder, "1.0.3");
            check("After the download ends a non-active partial file is still purged",
                freedLeftover == 7 && operations == 1 && !File.Exists(leftoverPartial)
                && File.Exists(finalPath));

            string nested = Path.Combine(downloadFolder, "new-parent", "Updates");
            check("Missing update directories validate without being created",
                UpdateFilePolicy.TryValidateUpdatesFolder(nested, out _, out _) && !Directory.Exists(nested));
            using (var pinned = UpdateDirectory.OpenOrCreate(nested))
            {
                bool renameBlocked = false;
                try { Directory.Move(nested, nested + "-moved"); }
                catch (IOException) { renameBlocked = true; }
                catch (UnauthorizedAccessException) { renameBlocked = true; }
                check("The open Updates handle blocks replacement before lease creation",
                    renameBlocked && Directory.Exists(nested));
            }

            foreach (bool swapAfterCheck in new[] { false, true })
            {
                string link = Path.Combine(downloadFolder, "Updates");
                string target = Directory.CreateDirectory(Path.Combine(downloadFolder, "outside")).FullName;
                var redirected = new UpdateScenarios(link);
                var blocked = redirected.Create();
                await blocked.CheckAsync();
                bool linked = false;
                // A transient delete-on-close lease would also change the directory timestamp.
                Directory.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddDays(-1));
                var before = Directory.GetLastWriteTimeUtc(target);
                try
                {
                    if (swapAfterCheck)
                    {
                        Directory.CreateDirectory(link);
                        UpdateDownloader.TestPartialPathFactory = path =>
                        {
                            Directory.Delete(link);
                            linked = CreateJunction(link, target);
                            return path + ".partial-" + Guid.NewGuid().ToString("N");
                        };
                    }
                    else linked = CreateJunction(link, target);

                    await blocked.DownloadAsync();
                    check($"Updates junction rejected before any lease or fragment write (swap after check: {swapAfterCheck})",
                        linked && blocked.State.Stage == UpdateStage.Error && blocked.State.Error == UpdateError.Integrity
                        && redirected.Downloads == 0 && !Directory.EnumerateFileSystemEntries(target).Any()
                        && Directory.GetLastWriteTimeUtc(target) == before);
                }
                finally
                {
                    UpdateDownloader.TestPartialPathFactory = null;
                    if (linked) RemoveJunction(link);
                }
            }

            var ownedFolder = Path.Combine(Path.GetTempPath(), "PurgeOwnedDownload-" + Guid.NewGuid().ToString("N"));
            var ownedFixture = new UpdateScenarios(ownedFolder);
            try
            {
                Directory.CreateDirectory(ownedFolder);
                string installerPath = Path.Combine(ownedFolder, "Purge-1.0.4-win-x64-Setup.exe");
                string forcedPartial = installerPath + ".partial-" + new string('b', 32);
                byte[] original = System.Text.Encoding.UTF8.GetBytes("pre-existing unrelated content");
                File.WriteAllBytes(forcedPartial, original);
                UpdateDownloader.TestPartialPathFactory = path => path + ".partial-" + new string('b', 32);
                try
                {
                    var blockedUpdater = ownedFixture.Create();
                    await blockedUpdater.CheckAsync();
                    await blockedUpdater.DownloadAsync();
                    bool preserved = File.Exists(forcedPartial)
                        && File.ReadAllBytes(forcedPartial).SequenceEqual(original)
                        && !File.Exists(installerPath)
                        && !Directory.GetFiles(ownedFolder, "*.lease").Any()
                        && !ActiveUpdateDownload.IsActive(forcedPartial);
                    check("A pre-existing file at the temporary path preserves the original when CreateNew fails",
                        blockedUpdater.State.Stage == UpdateStage.Error
                        && blockedUpdater.State.Error == UpdateError.Download && preserved);
                }
                finally
                {
                    UpdateDownloader.TestPartialPathFactory = null;
                }
            }
            finally
            {
                ownedFixture.Cleanup();
            }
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
        var downloader = File.ReadAllText(Path.Combine(repo, "Services", "UpdateDownloader.cs"));
        var directory = File.ReadAllText(Path.Combine(repo, "Services", "UpdateDirectory.cs"));
        check("Update download leases use a filesystem exclusive handle without session-bound named events",
            directory.Contains("options |= FileDeleteOnClose", StringComparison.Ordinal)
            && directory.Contains("shareAccess: 0", StringComparison.Ordinal)
            && downloader.Contains("FileShare.None", StringComparison.Ordinal)
            && !downloader.Contains("EventWaitHandle", StringComparison.Ordinal)
            && !downloader.Contains(@"Local\", StringComparison.Ordinal)
            && !downloader.Contains(@"Global\", StringComparison.Ordinal));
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
