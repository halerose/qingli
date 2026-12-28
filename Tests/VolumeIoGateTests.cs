using System.Diagnostics;
using PurgeWin.Models;
using PurgeWin.Services;

internal static class VolumeIoGateTests
{
    public static async Task RunAsync(Action<string, bool> check)
    {
        var name = @"Local\Purge-test-" + Guid.NewGuid().ToString("N");
        var expansions = new List<string>();
        PathExpander.TestBeforeExpansion = expansions.Add;
        try
        {
            var scope = new PathScope([@"D:\"]);
            _ = PathExpander.ExpandInScope(@"C:\Users\*\Cache", scope);
            _ = PathExpander.ExpandInScope(@"D:\Users\*\Cache", scope);
            check("Out-of-volume wildcard is filtered before directory expansion",
                expansions.Count == 1 && PathScope.IsWithin(expansions[0], @"D:\"));
        }
        finally { PathExpander.TestBeforeExpansion = null; }
        var cache = Path.GetTempFileName();
        try
        {
            using (var gui = VolumeIoGate.RegisterSession(name))
            using (var read = new VolumeIoGate().AcquireRead(Vol("C")))
            using (var denied = VolumeIoGate.TryEnterHeadless(cache, name))
                check("A different scheduled process cannot write through a GUI scan",
                    gui is not null && denied is null && File.Exists(cache));
            using var writer = VolumeIoGate.TryEnterHeadless(cache, name);
            using var blocked = VolumeIoGate.RegisterSession(name);
            check("Scheduled writer invalidates persisted scans and blocks GUI registration",
                writer is not null && blocked is null && !File.Exists(cache));
        }
        finally { File.Delete(cache); }
        await RunGateChecksAsync(check);
        await RunDuplicateReadLeaseChecksAsync(check);
        RunRestorePinChecks(check);
        RunProtectionIndexScopeChecks(check);
        await RunGitWorktreeIsolationChecksAsync(check);
        RunLedgerVectorChecks(check);
    }

    private static void RunProtectionIndexScopeChecks(Action<string, bool> check)
    {
        var previousExists = UninstallScanner.TestProtectionRootExists;
        int rootProbes = 0;
        UninstallScanner.TestProtectionRootExists = _ => { Interlocked.Increment(ref rootProbes); return false; };
        try
        {
            var scopedIndex = UninstallScanner.ReadProtectionIndex(CancellationToken.None, new PathScope([@"D:\"]));
            check("Scoped protection index skips out-of-scope AppData roots",
                scopedIndex is not null && rootProbes == 0);
            var unscopedIndex = UninstallScanner.ReadProtectionIndex();
            check("Unscoped protection index still probes both AppData roots",
                unscopedIndex is not null && rootProbes == 2);
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            bool canceledThrown = false;
            try { UninstallScanner.ReadProtectionIndex(canceled.Token, new PathScope([@"D:\"])); }
            catch (OperationCanceledException) { canceledThrown = true; }
            check("Protection index rethrows read-lease cancellation during enumeration", canceledThrown);
        }
        finally { UninstallScanner.TestProtectionRootExists = previousExists; }
    }

    private static void RunRestorePinChecks(Action<string, bool> check)
    {
        var gate = VolumeIoGate.Shared;
        gate.TestReset();
        var root = Directory.CreateTempSubdirectory("Purge-restore-pin-");
        var secondRoot = Directory.CreateTempSubdirectory("Purge-restore-pin-b-");
        var previousResolver = VolumeIoGate.TestVolumeResolver;
        var previousHandleSerial = RecycleBin.TestHandleVolumeSerial;
        try
        {
            static bool Under(string path, string parent) =>
                path.Equals(parent, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(parent.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);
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
            var serial = VolumeIoGate.Shared.ResolveFresh(root.FullName).SerialNumber;
            var secondSerial = serial == uint.MaxValue ? 1u : serial + 1;
            var thirdSerial = secondSerial == uint.MaxValue ? 2u : secondSerial + 1;
            var volume = new VolumeIdentity("restore-pin-volume", @"\\?\Volume{restore-pin-volume}", serial, root.FullName);
            var second = new VolumeIdentity("restore-pin-second", @"\\?\Volume{restore-pin-second}", secondSerial, secondRoot.FullName);
            var other = new VolumeIdentity("restore-pin-other", @"\\?\Volume{restore-pin-other}", thirdSerial, root.FullName);
            VolumeIoGate.TestVolumeResolver = path =>
                Under(path, secondRoot.FullName) ? second
                : Under(path, root.FullName) ? volume : null;
            var baseDir = Directory.CreateDirectory(Path.Combine(root.FullName, "base")).FullName;
            var parent = Directory.CreateDirectory(Path.Combine(baseDir, "parent")).FullName;
            var parentMoved = parent + "-moved";
            var baseMoved = baseDir + "-moved";
            using (var pins = RecycleBin.PinRestoreParents([parent]))
                check("Restore parent pins block renaming existing destination ancestors",
                    pins is not null && RenameBlocked(parent, parentMoved) && RenameBlocked(baseDir, baseMoved));
            bool released = RoundTripRename(parent, parentMoved) && RoundTripRename(baseDir, baseMoved);
            var missingParent = Path.Combine(baseDir, "missing", "nested");
            bool missingAncestorBlocked;
            using (var pins = RecycleBin.PinRestoreParents([missingParent]))
                missingAncestorBlocked = pins is not null && RenameBlocked(baseDir, baseMoved);
            bool missingReleased = RoundTripRename(baseDir, baseMoved);
            check("Restore parent pins block and release the nearest existing ancestor when the parent is missing",
                released && missingAncestorBlocked && missingReleased);
            VolumeIoGate.TestVolumeResolver = path =>
                string.Equals(path, missingParent, StringComparison.OrdinalIgnoreCase) ? other
                : Under(path, secondRoot.FullName) ? second
                : Under(path, root.FullName) ? volume : null;
            check("Restore parent pins reject a physical volume mismatch between ancestor and destination",
                RecycleBin.PinRestoreParents([missingParent]) is null);

            var baseC = Directory.CreateDirectory(Path.Combine(root.FullName, "multi")).FullName;
            var parentC = Directory.CreateDirectory(Path.Combine(baseC, "parent")).FullName;
            var baseD = Directory.CreateDirectory(Path.Combine(secondRoot.FullName, "multi")).FullName;
            var parentD = Directory.CreateDirectory(Path.Combine(baseD, "parent")).FullName;
            var baseCMoved = baseC + "-moved";
            var parentCMoved = parentC + "-moved";
            var baseDMoved = baseD + "-moved";
            var parentDMoved = parentD + "-moved";
            RecycleBin.TestHandleVolumeSerial = (path, _) =>
                Under(path, secondRoot.FullName) ? secondSerial : serial;
            using (var pins = RecycleBin.PinRestoreParents([parentC, parentD]))
            {
                bool blocksParents = RenameBlocked(parentC, parentCMoved) && RenameBlocked(parentD, parentDMoved);
                bool blocksAncestors = RenameBlocked(baseC, baseCMoved) && RenameBlocked(baseD, baseDMoved);
                check("Restore parent pins support multiple physical volumes and block both destination chains",
                    pins is not null && blocksParents && blocksAncestors);
            }
            bool multiReleased = RoundTripRename(parentC, parentCMoved) && RoundTripRename(baseC, baseCMoved)
                && RoundTripRename(parentD, parentDMoved) && RoundTripRename(baseD, baseDMoved);
            check("Restore parent pins release ancestors on every volume after restore", multiReleased);
            VolumeIoGate.TestVolumeResolver = path =>
                string.Equals(path, parentD, StringComparison.OrdinalIgnoreCase) ? other
                : Under(path, secondRoot.FullName) ? second
                : Under(path, root.FullName) ? volume : null;
            check("Restore parent pins reject a parent whose handles do not match its own resolved physical volume",
                RecycleBin.PinRestoreParents([parentC, parentD]) is null
                && RecycleBin.PinRestoreParents([parentD]) is null);
        }
        finally
        {
            gate.TestReset();
            RecycleBin.TestHandleVolumeSerial = previousHandleSerial;
            VolumeIoGate.TestVolumeResolver = previousResolver;
            try { root.Delete(true); } catch { }
            try { secondRoot.Delete(true); } catch { }
        }
    }

    private static async Task RunGitWorktreeIsolationChecksAsync(Action<string, bool> check)
    {
        var gate = VolumeIoGate.Shared;
        gate.TestReset();
        var root = Directory.CreateTempSubdirectory("Purge-git-isolation-");
        var previousResolver = VolumeIoGate.TestVolumeResolver;
        var starts = new List<ProcessStartInfo>();
        try
        {
            var fakeVolume = Vol("git-worktree-volume");
            VolumeIoGate.TestVolumeResolver = path => path.StartsWith(root.FullName, StringComparison.OrdinalIgnoreCase)
                ? fakeVolume : null;
            var worktree = Directory.CreateDirectory(Path.Combine(root.FullName, "tree")).FullName;
            Directory.CreateDirectory(Path.Combine(worktree, ".git"));
            GitWorktreeInspector.TestRunGit = start =>
            {
                starts.Add(start);
                if (start.ArgumentList.Contains("status")) return "";
                if (start.ArgumentList.Contains("worktree")) return $"worktree {worktree}\n";
                return null;
            };
            var state = await Task.Run(() => GitWorktreeInspector.Inspect(worktree))
                .WaitAsync(TimeSpan.FromSeconds(10));
            bool isolated = starts.Count == 2 && starts.All(start =>
                !start.UseShellExecute
                && start.Environment.TryGetValue("GIT_CONFIG_NOSYSTEM", out var noSystem) && noSystem == "1"
                && start.Environment.TryGetValue("GIT_CONFIG_GLOBAL", out var global) && global == "NUL"
                && start.ArgumentList.Count >= 5
                && start.ArgumentList[0] == "-C" && start.ArgumentList[1] == worktree
                && start.ArgumentList[2] == "-c" && start.ArgumentList[3] == "core.fsmonitor=false");
            bool commands = isolated
                && starts[0].ArgumentList.Skip(4).SequenceEqual(["status", "--porcelain=v1", "--untracked-files=all"])
                && starts[1].ArgumentList.Skip(4).SequenceEqual(["worktree", "list", "--porcelain"]);
            check("Git worktree inspection disables global/system config and fsmonitor for status and worktree list",
                state == GitWorktreeState.Registered && commands);
        }
        finally
        {
            GitWorktreeInspector.TestRunGit = null;
            gate.TestReset();
            VolumeIoGate.TestVolumeResolver = previousResolver;
            try { root.Delete(true); } catch { }
        }
    }

    private static VolumeIdentity Vol(string key) => new(key, $"\\\\?\\Volume{{{key}}}", 1, @"C:\");

    private static async Task RunGateChecksAsync(Action<string, bool> check)
    {
        var gate = VolumeIoGate.Shared;
        gate.TestReset();
        try
        {
            var normalizedA = VolumeIdentity.FromPhysical(@"\\?\Volume{abc}\", 42, @"c:\");
            var normalizedB = VolumeIdentity.FromPhysical(@"\\?\volume{ABC}", 42, @"C:\");
            var differentSerial = VolumeIdentity.FromPhysical(@"\\?\Volume{abc}\", 43, @"C:\");
            check("Volume identity keys normalize GUID case, root case and trailing separators",
                normalizedA.Key == normalizedB.Key && normalizedA.HasPhysicalIdentity
                && differentSerial.Key != normalizedA.Key);
            check("Unresolved volume keys normalize root case",
                VolumeIdentity.FromRoot(@"c:\").Key == VolumeIdentity.FromRoot(@"C:\").Key);

            var c = Vol("vol-c");
            var d = Vol("vol-d");
            var read1 = gate.AcquireRead(c);
            await Task.Yield();
            check("A flow cannot upgrade its own read lease or partially reserve another volume",
                gate.TryReserveWrite([d, c]) is null && !gate.TestIsWriteReserved(d) && !read1.Token.IsCancellationRequested);
            using (var asyncRead = await gate.AcquireReadAsync(d))
            {
                await Task.Yield();
                check("Asynchronous read acquisition also prevents self-upgrade", gate.TryReserveWrite([d]) is null);
            }
            var read2 = await Task.Run(() => gate.AcquireRead(c));
            check("Active read leases are counted per volume",
                gate.TestActiveReadCount(c) == 2 && gate.TestActiveReadCount(d) == 0);
            read1.Dispose();
            read1.Dispose();
            check("Read lease disposal is idempotent", gate.TestActiveReadCount(c) == 1);

            var writeC = gate.TryReserveWrite([c]);
            check("Write reservation preempts only the target volume reads and blocks new reads",
                writeC is not null && gate.TestIsWriteReserved(c) && !gate.TestIsWriteReserved(d)
                && read2.Token.IsCancellationRequested);
            using (var unrelatedRead = gate.AcquireRead(d))
            {
                check("An unrelated volume keeps reading while another volume is write-reserved",
                    gate.TestActiveReadCount(d) == 1 && !unrelatedRead.Token.IsCancellationRequested);
            }
            var pendingRead = Task.Run(() => gate.AcquireRead(c));
            await Task.Delay(80);
            bool blocked = !pendingRead.IsCompleted && gate.TestActiveReadCount(c) == 1;
            var drain = writeC!.WaitForReadsDrainedAsync();
            await Task.Delay(80);
            bool drainWaits = !drain.IsCompleted;
            read2.Dispose();
            await drain.WaitAsync(TimeSpan.FromSeconds(5));
            writeC.Dispose();
            var acquired = await pendingRead.WaitAsync(TimeSpan.FromSeconds(5));
            acquired.Dispose();
            check("Writes asynchronously wait for in-flight reads, then new reads resume after release",
                blocked && drainWaits);
            writeC.Dispose();
            check("Write disposal is idempotent and releases the volume", !gate.TestIsWriteReserved(c));

            using var cancelWait = new CancellationTokenSource();
            var held = await Task.Run(() => gate.AcquireRead(c));
            var writeWait = gate.TryReserveWrite([c]);
            cancelWait.Cancel();
            bool canceled = false;
            try { await writeWait!.WaitForReadsDrainedAsync(cancelWait.Token); }
            catch (OperationCanceledException) { canceled = true; }
            writeWait!.Dispose();
            held.Dispose();
            check("Cancelling a draining writer releases the reservation without leaking reads",
                canceled && gate.TestActiveReadCount(c) == 0 && !gate.TestIsWriteReserved(c));

            var a = Vol("vol-a");
            var b = Vol("vol-b");
            gate.TestReservationOrder.Clear();
            var multi = gate.TryReserveWrite([b, a]);
            check("Multiple volume writes reserve all target volumes in canonical key order",
                multi is not null && gate.TestReservationOrder.SequenceEqual([a.Key, b.Key])
                && gate.TestIsWriteReserved(a) && gate.TestIsWriteReserved(b));
            bool conflictRejected = gate.TryReserveWrite([c, a]) is null && !gate.TestIsWriteReserved(c);
            multi!.Dispose();
            check("A conflicting multi-volume reservation fails all-or-nothing without partial locks", conflictRejected);

            using var ownerWrite = gate.TryReserveWrite([a])!;
            var ownerReadBlocked = Task.Run(() =>
            {
                using var wait = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
                try { using var lease = gate.AcquireRead(a, wait.Token); return false; }
                catch (OperationCanceledException) { return true; }
            });
            using (ownerWrite.EnterOwnership())
            {
                using var ownedRead = gate.AcquireRead(a);
                check("The write owner can still read its own locked volume without counting a conflicting read",
                    gate.TestActiveReadCount(a) == 0 && !ownedRead.Token.IsCancellationRequested);
            }
            check("A new reader still waits while the volume write lock remains held",
                await ownerReadBlocked.WaitAsync(TimeSpan.FromSeconds(5)));
            ownerWrite.Dispose();

            var reverseAttempts = await Task.WhenAll(
                Task.Run(() => gate.TryReserveWrite([a, b]) is { } first
                    ? (lease: first, other: gate.TryReserveWrite([b, a]))
                    : (lease: (VolumeWriteLease?)null, other: (VolumeWriteLease?)null)),
                Task.Run(() => gate.TryReserveWrite([b, a]) is { } first
                    ? (lease: first, other: gate.TryReserveWrite([a, b]))
                    : (lease: (VolumeWriteLease?)null, other: (VolumeWriteLease?)null)));
            var winners = reverseAttempts.Where(pair => pair.lease is not null).Select(pair => pair.lease!).ToArray();
            check("Concurrent reverse-order multi-volume writes never deadlock and only one wins",
                winners.Length == 1 && reverseAttempts.All(pair => pair.other is null));
            winners[0].Dispose();

            using (var stale = gate.TryReserveWrite([a])!)
            using (stale.EnterOwnership())
            {
                stale.Dispose();
                using var next = gate.TryReserveWrite([a])!;
                using var timeout = new CancellationTokenSource(100);
                bool refused = false;
                try { using var read = await gate.AcquireReadAsync(a, timeout.Token); }
                catch (OperationCanceledException) { refused = true; }
                check("A stale ownership context cannot bypass a later writer", refused);
            }
            using (var read = await Task.Run(() => gate.AcquireRead(a)))
            using (read.Token.Register(() => throw new InvalidOperationException()))
            using (var writer = gate.TryReserveWrite([a]))
                check("A throwing cancellation callback cannot strand a writer", writer is not null);
            using (var writerB = gate.TryReserveWrite([b]))
            {
                VolumeIoGate.TestVolumeResolver = path => path == "A" ? a : b;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var waiting = Task.Run(() => gate.AcquireReads(["A", "B"], timeout.Token));
                await Task.Delay(100);
                check("Waiting for a multi-volume read holds no partial lease",
                    !waiting.IsCompleted && gate.TestActiveReadCount(a) == 0);
                writerB!.Dispose();
                using var reads = await waiting;
                VolumeIoGate.TestVolumeResolver = null;
            }

            var shutdownRead = gate.AcquireRead(c);
            var shutdownWrite = gate.TryReserveWrite([d]);
            gate.BeginShutdown();
            bool newReadRejected = false;
            try { using var denied = gate.AcquireRead(c); }
            catch (OperationCanceledException) { newReadRejected = true; }
            var shutdownDrain = gate.DrainAsync();
            await Task.Delay(80);
            bool drainHolds = !shutdownDrain.IsCompleted && shutdownRead.Token.IsCancellationRequested;
            shutdownRead.Dispose();
            shutdownWrite!.Dispose();
            await shutdownDrain.WaitAsync(TimeSpan.FromSeconds(5));
            check("Shutdown stops new reads, cancels in-flight read tokens and drains reads and writes",
                newReadRejected && drainHolds);
        }
        finally
        {
            gate.TestReset();
        }
    }

    private static async Task RunDuplicateReadLeaseChecksAsync(Action<string, bool> check)
    {
        var gate = VolumeIoGate.Shared;
        gate.TestReset();
        var root = Directory.CreateTempSubdirectory("Purge-gate-dup-");
        var previousResolver = VolumeIoGate.TestVolumeResolver;
        try
        {
            var fakeVolume = Vol("dup-volume");
            VolumeIoGate.TestVolumeResolver = path => path.StartsWith(root.FullName, StringComparison.OrdinalIgnoreCase)
                ? fakeVolume
                : null;
            string first = Path.Combine(root.FullName, "first.bin");
            string second = Path.Combine(root.FullName, "second.bin");
            var payload = new byte[256 * 1024];
            new Random(91).NextBytes(payload);
            File.WriteAllBytes(first, payload);
            File.WriteAllBytes(second, payload);
            var snapshot = new[]
            {
                new DuplicateCheckFile(first, payload.Length, new FileInfo(first).LastWriteTime, LargeFileCategory.Other),
                new DuplicateCheckFile(second, payload.Length, new FileInfo(second).LastWriteTime, LargeFileCategory.Other),
            };
            int metadataReads = 0;
            DuplicateCheck.TestMetadataRead = path =>
            {
                if (gate.TestActiveReadCount(path) > 0) metadataReads++;
            };
            try { DuplicateCheck.FindDuplicates([snapshot[0]], default); }
            finally { DuplicateCheck.TestMetadataRead = null; }
            check("Duplicate metadata is leased before and after grouping", metadataReads == 2);

            var gitDir = Directory.CreateDirectory(Path.Combine(root.FullName, "metadata")).FullName;
            var worktree = Directory.CreateDirectory(Path.Combine(root.FullName, "tree")).FullName;
            File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: " + gitDir);
            var other = Vol("git-metadata");
            VolumeIoGate.TestVolumeResolver = path => path == gitDir ? other : fakeVolume;
            var inspecting = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var resumeGit = new ManualResetEventSlim();
            GitWorktreeInspector.TestInspectMetadata = token =>
            {
                inspecting.TrySetResult(token);
                resumeGit.Wait(TimeSpan.FromSeconds(10));
            };
            try
            {
                var inspection = Task.Run(() => GitWorktreeInspector.Inspect(worktree));
                var stop = await inspecting.Task.WaitAsync(TimeSpan.FromSeconds(5));
                using var writer = gate.TryReserveWrite([other]);
                var drained = writer!.WaitForReadsDrainedAsync();
                bool waiting = stop.IsCancellationRequested && !drained.IsCompleted && gate.TestActiveReadCount(other) == 1;
                resumeGit.Set();
                var state = await inspection.WaitAsync(TimeSpan.FromSeconds(5));
                await drained.WaitAsync(TimeSpan.FromSeconds(5));
                check("Linked Git metadata is preempted on its own volume before a write", waiting && state == GitWorktreeState.Unknown);
            }
            finally { resumeGit.Set(); GitWorktreeInspector.TestInspectMetadata = null; }
            var entered = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            int hits = 0;
            DuplicateCheck.TestChunkRead = () =>
            {
                if (Interlocked.Increment(ref hits) == 1)
                {
                    entered.Set();
                    release.Wait();
                }
            };
            var duplicateTask = Task.Run(() => DuplicateCheck.FindDuplicates(snapshot, CancellationToken.None));
            bool reached = entered.Wait(TimeSpan.FromSeconds(10));
            bool leaseHeld = gate.TestActiveReadCount(first) == 1;
            var write = gate.TryReserveWrite([fakeVolume]);
            bool preempted = write is not null && gate.TestIsWriteReserved(first);
            var drain = write!.WaitForReadsDrainedAsync();
            await Task.Delay(120);
            bool drainWaitsForStream = !drain.IsCompleted && gate.TestActiveReadCount(first) == 1;
            release.Set();
            Exception? failure = null;
            try { await duplicateTask.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (Exception ex) { failure = ex; }
            await drain.WaitAsync(TimeSpan.FromSeconds(5));
            bool leaseReleased = gate.TestActiveReadCount(first) == 0;
            bool streamClosed = false;
            try
            {
                using var exclusive = new FileStream(first, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                streamClosed = true;
            }
            catch (IOException) { }
            write.Dispose();
            check("DuplicateCheck hash streams hold a target-volume read lease until the stream closes",
                reached && leaseHeld);
            check("A volume write preempts an in-flight hash read and waits until the hash stream closes",
                preempted && drainWaitsForStream && failure is OperationCanceledException
                && leaseReleased && streamClosed);
            check("DuplicateCheck retries cleanly after a write-preempted hash is cancelled",
                DuplicateCheck.FindDuplicates(snapshot, CancellationToken.None) is { Count: 1 } retry
                && retry[0].Paths.Count == 2);

            var mutexName = @"Local\PurgeTestWriteGate-" + Guid.NewGuid().ToString("N");
            using (var collision = new EventWaitHandle(false, EventResetMode.ManualReset, mutexName))
            using (var invalid = new CrossProcessCleanLease(mutexName))
                check("A conflicting named object prevents cleaning", !invalid.Acquired);
            using (var firstHolder = new CrossProcessCleanLease(mutexName))
            {
                using var contested = new CrossProcessCleanLease(mutexName);
                check("A cross-process clean lease is exclusive while held",
                    firstHolder.Acquired && !contested.Acquired);
            }
            using (var afterRelease = new CrossProcessCleanLease(mutexName))
                check("A cross-process clean lease is available again after release", afterRelease.Acquired);
        }
        finally
        {
            DuplicateCheck.TestChunkRead = null;
            gate.TestReset();
            VolumeIoGate.TestVolumeResolver = previousResolver;
            try { root.Delete(true); } catch { }
        }
    }

    private static void RunLedgerVectorChecks(Action<string, bool> check)
    {
        var ledger = new CleanStateLedger();
        var volumes = new[] { "vol-c", "vol-d" };
        ledger.SetActiveScope("ALL", volumes);
        var cacheC = ledger.BeginScan("ALL", "vol-c", CleanCategory.AppCaches);
        var cacheD = ledger.BeginScan("ALL", "vol-d", CleanCategory.AppCaches);
        check("An incomplete per-volume scan vector is rejected",
            !ledger.TryGetCompletedVector("ALL", volumes, [CleanCategory.AppCaches], out var incomplete)
            && !incomplete.Complete);
        ledger.TryPublish(cacheC, complete: true, cleanable: true);
        ledger.TryPublish(cacheD, complete: true, cleanable: true);
        check("Per-volume completed stamps form a complete scan vector",
            ledger.TryGetCompletedVector("ALL", volumes, [CleanCategory.AppCaches], out var complete)
            && complete.Complete && complete.Entries.Count == 2
            && complete.Entries.All(entry => entry.Category == CleanCategory.AppCaches)
            && complete.Entries.Select(entry => entry.VolumeKey).SequenceEqual(volumes));
        var frozen = complete;
        var nextC = ledger.BeginScan("ALL", "vol-c", CleanCategory.AppCaches);
        var nextComplete = ledger.TryGetCompletedVector("ALL", volumes, [CleanCategory.AppCaches], out var changed);
        check("A new scan version on one volume invalidates the frozen vector",
            !nextComplete && !changed.Complete && !frozen.SameAs(changed));
        ledger.TryPublish(nextC, complete: true, cleanable: true);
        ledger.InvalidateVolumes(["vol-c"], [CleanCategory.AppCaches]);
        check("Invalidating one target volume hides the aggregate until that volume is republished",
            ledger.Get(CleanCategory.AppCaches, "vol-d").CanAutoClean
            && ledger.Get(CleanCategory.AppCaches, "vol-c").Availability == CleanAvailability.None
            && !ledger.Get(CleanCategory.AppCaches).CanView);
        var freshC = ledger.BeginScan("ALL", "vol-c", CleanCategory.AppCaches);
        ledger.TryPublish(freshC, complete: true, cleanable: true);
        check("Republishing the invalidated volume restores the aggregate without touching the other volume",
            ledger.IsCurrent(cacheD) && ledger.Get(CleanCategory.AppCaches).CanAutoClean);
    }
}
