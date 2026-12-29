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
        var previousHandleGuid = RecycleBin.TestHandleVolumeGuid;
        string? secondDrive = null;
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
            RecycleBin.TestHandleVolumeSerial = (_, real) => real;
            RecycleBin.TestHandleVolumeGuid = (_, _) => volume.VolumeGuid;
            VolumeIoGate.TestVolumeResolver = path =>
                Under(path, secondRoot.FullName) ? second
                : Under(path, root.FullName) ? volume : null;

            var baseDir = Directory.CreateDirectory(Path.Combine(root.FullName, "base")).FullName;
            var parent = Directory.CreateDirectory(Path.Combine(baseDir, "parent")).FullName;
            var parentMoved = parent + "-moved";
            var baseMoved = baseDir + "-moved";
            using (var pins = RecycleBin.PinRestoreParents([parent], [volume]))
                check("Restore parent pins block renaming existing destination ancestors",
                    pins is not null && RenameBlocked(parent, parentMoved) && RenameBlocked(baseDir, baseMoved));
            bool released = RoundTripRename(parent, parentMoved) && RoundTripRename(baseDir, baseMoved);

            var missingBase = Directory.CreateDirectory(Path.Combine(root.FullName, "missing-base")).FullName;
            var missingParent = Path.Combine(missingBase, "missing", "nested");
            bool missingCreated = false, missingBlocked = false, missingReleased = false;
            bool cleanupPinned = false;
            RecycleBin.TestBeforeRemoveDirectory = path =>
            {
                if (path == missingParent) cleanupPinned = RenameBlocked(path, path + "-swap")
                    && RenameBlocked(missingBase, missingBase + "-swap");
            };
            using (var pins = RecycleBin.PinRestoreParents([missingParent], [volume]))
            {
                missingCreated = pins is not null
                    && Directory.Exists(Path.Combine(missingBase, "missing"))
                    && Directory.Exists(missingParent);
                missingBlocked = pins is not null
                    && RenameBlocked(missingParent, missingParent + "-moved")
                    && RenameBlocked(Path.Combine(missingBase, "missing"), Path.Combine(missingBase, "missing") + "-moved")
                    && RenameBlocked(missingBase, missingBase + "-moved");
            }
            RecycleBin.TestBeforeRemoveDirectory = null;
            check("Rollback pins both ancestor and exact child until handle deletion", cleanupPinned);
            missingReleased = !Directory.Exists(Path.Combine(missingBase, "missing"))
                && !Directory.Exists(missingParent) && Directory.Exists(missingBase)
                && RoundTripRename(missingBase, missingBase + "-moved");
            check("Restore parent pins safely create and pin missing parent levels, then clean empty ones",
                released && missingCreated && missingBlocked && missingReleased);

            var keepBase = Directory.CreateDirectory(Path.Combine(root.FullName, "keep-base")).FullName;
            var keepParent = Path.Combine(keepBase, "restored", "deep");
            bool keepCreated = false;
            using (var pins = RecycleBin.PinRestoreParents([keepParent], [volume]))
            {
                keepCreated = pins is not null && Directory.Exists(keepParent);
                if (pins is not null)
                {
                    File.WriteAllText(Path.Combine(keepParent, "restored.bin"), "restored");
                }
            }
            bool keepPreserved = keepCreated && Directory.Exists(keepParent)
                && File.Exists(Path.Combine(keepParent, "restored.bin"));
            bool keepReleased = RoundTripRename(keepParent, keepParent + "-moved");
            check("Restore parent pins keep pre-created directories that contain restored files and release them",
                keepPreserved && keepReleased);

            var raceBase = Directory.CreateDirectory(Path.Combine(root.FullName, "race-base")).FullName;
            var raceOutside = Directory.CreateDirectory(Path.Combine(root.FullName, "race-outside")).FullName;
            var raceJunction = Path.Combine(raceBase, "missing");
            bool junctionCreated = false;
            RecycleBin.TestBeforeCreateDirectory = path =>
                junctionCreated = RunCmd($"mklink /J \"{path}\" \"{raceOutside}\"");
            var raceParent = Path.Combine(raceJunction, "nested");
            bool raceRejected = RecycleBin.PinRestoreParents([raceParent], [volume]) is null && junctionCreated;
            RecycleBin.TestBeforeCreateDirectory = null;
            bool raceNoGarbage = raceRejected && !Directory.Exists(raceParent)
                && Directory.GetFileSystemEntries(raceBase).Length == 1;
            if (junctionCreated) RunCmd($"rmdir \"{raceJunction}\"");
            check("Restore parent pre-creation rejects a raced junction without creating garbage directories",
                junctionCreated && raceRejected && raceNoGarbage);

            var rollbackBase = Directory.CreateDirectory(Path.Combine(root.FullName, "rollback-base")).FullName;
            var rollbackParent = Path.Combine(rollbackBase, "a", "b");
            RecycleBin.TestHandleVolumeGuid = (path, _) =>
                string.Equals(path, rollbackParent, StringComparison.OrdinalIgnoreCase) ? other.VolumeGuid : volume.VolumeGuid;
            RecycleBin.TestHandleVolumeSerial = (path, real) =>
                string.Equals(path, rollbackParent, StringComparison.OrdinalIgnoreCase) ? other.SerialNumber : real;
            bool rollbackRejected = RecycleBin.PinRestoreParents([rollbackParent], [volume]) is null;
            bool rolledBack = rollbackRejected && !Directory.Exists(Path.Combine(rollbackBase, "a"))
                && !Directory.Exists(rollbackParent) && Directory.Exists(rollbackBase);
            RecycleBin.TestHandleVolumeGuid = (_, _) => volume.VolumeGuid;
            RecycleBin.TestHandleVolumeSerial = (_, real) => real;
            check("Restore parent pre-creation rolls back empty directories when handle volume verification fails",
                rolledBack);

            var swapBase = Directory.CreateDirectory(Path.Combine(root.FullName, "swap-base")).FullName;
            var swapParent = Path.Combine(swapBase, "missing-parent");
            VolumeIoGate.TestVolumeResolver = path =>
                string.Equals(path, swapParent, StringComparison.OrdinalIgnoreCase) ? other
                : Under(path, root.FullName) ? volume : null;
            bool swapRejected = RecycleBin.PinRestoreParents([swapParent], [volume]) is null
                && !Directory.Exists(swapParent);
            VolumeIoGate.TestVolumeResolver = path => Under(path, root.FullName) ? volume : null;
            check("Restore parent pins reject a destination that resolves to a non-admitted physical volume",
                swapRejected);

            var sharedBase = Directory.CreateDirectory(Path.Combine(root.FullName, "shared-base")).FullName;
            var sharedParent = Directory.CreateDirectory(Path.Combine(sharedBase, "shared")).FullName;
            var branchA = Directory.CreateDirectory(Path.Combine(sharedParent, "branch-a")).FullName;
            var branchB = Directory.CreateDirectory(Path.Combine(sharedParent, "branch-b")).FullName;
            using (var pins = RecycleBin.PinRestoreParents([branchA, branchB], [volume]))
                check("Shared pinned ancestors keep both parent branches locked",
                    pins is not null
                    && RenameBlocked(sharedParent, sharedParent + "-moved")
                    && RenameBlocked(branchA, branchA + "-moved")
                    && RenameBlocked(branchB, branchB + "-moved"));
            bool sharedReleased = RoundTripRename(sharedParent, sharedParent + "-moved")
                && RoundTripRename(branchA, branchA + "-moved")
                && RoundTripRename(branchB, branchB + "-moved");
            RecycleBin.TestHandleVolumeGuid = (path, _) =>
                string.Equals(path, branchB, StringComparison.OrdinalIgnoreCase) ? other.VolumeGuid : volume.VolumeGuid;
            RecycleBin.TestHandleVolumeSerial = (path, real) =>
                string.Equals(path, branchB, StringComparison.OrdinalIgnoreCase) ? other.SerialNumber : real;
            bool sharedMismatchRejected = RecycleBin.PinRestoreParents([branchA, branchB], [volume]) is null;
            bool sharedMismatchReleased = RoundTripRename(branchA, branchA + "-moved");
            RecycleBin.TestHandleVolumeGuid = (_, _) => volume.VolumeGuid;
            RecycleBin.TestHandleVolumeSerial = (_, real) => real;
            check("Shared pinned ancestors participate in each parent's physical-volume chain verification",
                sharedReleased && sharedMismatchRejected && sharedMismatchReleased);

            var swapDuringBase = Directory.CreateDirectory(Path.Combine(root.FullName, "swap-during-base")).FullName;
            var swapDuringParent = Directory.CreateDirectory(Path.Combine(swapDuringBase, "parent")).FullName;
            int parentResolves = 0;
            var rootResolver = VolumeIoGate.TestVolumeResolver;
            VolumeIoGate.TestVolumeResolver = path =>
            {
                if (string.Equals(path, swapDuringParent, StringComparison.OrdinalIgnoreCase))
                {
                    int call = Interlocked.Increment(ref parentResolves);
                    return call == 1 ? volume : other;
                }
                return rootResolver?.Invoke(path);
            };
            bool swapDuringRejected = RecycleBin.PinRestoreParents([swapDuringParent], [volume]) is null;
            bool swapDuringReleased = RoundTripRename(swapDuringParent, swapDuringParent + "-moved");
            VolumeIoGate.TestVolumeResolver = rootResolver;
            check("Restore parent pins release handles when the path volume changes after pinning",
                swapDuringRejected && swapDuringReleased && parentResolves >= 2);

            RecycleBin.TestHandleVolumeGuid = (path, _) =>
                string.Equals(path, swapDuringParent, StringComparison.OrdinalIgnoreCase) ? other.VolumeGuid : volume.VolumeGuid;
            RecycleBin.TestHandleVolumeSerial = (path, real) =>
                string.Equals(path, swapDuringParent, StringComparison.OrdinalIgnoreCase) ? other.SerialNumber : real;
            bool handleMismatchRejected = RecycleBin.PinRestoreParents([swapDuringParent], [volume]) is null;
            bool handleMismatchReleased = RoundTripRename(swapDuringParent, swapDuringParent + "-moved");
            RecycleBin.TestHandleVolumeGuid = (_, _) => volume.VolumeGuid;
            RecycleBin.TestHandleVolumeSerial = (_, real) => real;
            check("Restore parent pins reject handles that do not match the admitted write-lease volume",
                handleMismatchRejected && handleMismatchReleased);

            secondDrive = MapDrive(secondRoot.FullName);
            if (secondDrive is not null)
            {
                var baseC = Directory.CreateDirectory(Path.Combine(root.FullName, "multi")).FullName;
                var parentC = Directory.CreateDirectory(Path.Combine(baseC, "parent")).FullName;
                var baseD = Directory.CreateDirectory(Path.Combine(secondDrive, "multi")).FullName;
                var parentD = Directory.CreateDirectory(Path.Combine(baseD, "parent")).FullName;
                var baseCMoved = baseC + "-moved";
                var parentCMoved = parentC + "-moved";
                var baseDMoved = baseD + "-moved";
                var parentDMoved = parentD + "-moved";
                VolumeIoGate.TestVolumeResolver = path =>
                    Under(path, secondDrive) ? second
                    : Under(path, root.FullName) ? volume : null;
                RecycleBin.TestHandleVolumeSerial = (path, real) =>
                    Under(path, secondDrive) ? secondSerial : real;
                RecycleBin.TestHandleVolumeGuid = (path, _) =>
                    Under(path, secondDrive) ? second.VolumeGuid : volume.VolumeGuid;
                using (var pins = RecycleBin.PinRestoreParents([parentC, parentD], [volume, second]))
                {
                    bool blocksParents = RenameBlocked(parentC, parentCMoved) && RenameBlocked(parentD, parentDMoved);
                    bool blocksAncestors = RenameBlocked(baseC, baseCMoved) && RenameBlocked(baseD, baseDMoved);
                    check("Restore parent pins support multiple physical volumes and block both destination chains",
                        pins is not null && blocksParents && blocksAncestors);
                }
                bool multiReleased = RoundTripRename(parentC, parentCMoved) && RoundTripRename(baseC, baseCMoved)
                    && RoundTripRename(parentD, parentDMoved) && RoundTripRename(baseD, baseDMoved);
                check("Restore parent pins release ancestors on every volume after restore", multiReleased);
                var multiResolver = VolumeIoGate.TestVolumeResolver;
                VolumeIoGate.TestVolumeResolver = path =>
                    string.Equals(path, parentD, StringComparison.OrdinalIgnoreCase) ? other : multiResolver?.Invoke(path);
                check("Restore parent pins reject a parent whose resolved volume is outside the write lease",
                    RecycleBin.PinRestoreParents([parentC, parentD], [volume, second]) is null
                    && RecycleBin.PinRestoreParents([parentD], [volume, second]) is null);
                VolumeIoGate.TestVolumeResolver = multiResolver;
            }
            else
            {
                check("Restore parent pins support multiple physical volumes and block both destination chains", false);
            }
        }
        finally
        {
            gate.TestReset();
            RecycleBin.TestHandleVolumeSerial = previousHandleSerial;
            RecycleBin.TestHandleVolumeGuid = previousHandleGuid;
            VolumeIoGate.TestVolumeResolver = previousResolver;
            if (secondDrive is not null) RunCmd($"subst {secondDrive.TrimEnd(':')}: /D");
            try { root.Delete(true); } catch { }
            try { secondRoot.Delete(true); } catch { }
        }
    }

    private static bool RunCmd(string command)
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

    private static string? MapDrive(string target)
    {
        var used = DriveInfo.GetDrives().Select(drive => char.ToUpperInvariant(drive.Name[0])).ToHashSet();
        for (char letter = 'Z'; letter >= 'D'; letter--)
        {
            if (used.Contains(letter)) continue;
            var root = $"{letter}:";
            if (!RunCmd($"subst {root} \"{target}\"") || !Directory.Exists(root + "\\"))
            {
                RunCmd($"subst {root} /D");
                continue;
            }
            return root;
        }
        return null;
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
            var commonVolume = Vol("git-common-volume");
            VolumeIoGate.TestVolumeResolver = path => path.StartsWith(root.FullName, StringComparison.OrdinalIgnoreCase)
                ? fakeVolume : null;
            var worktree = Directory.CreateDirectory(Path.Combine(root.FullName, "tree")).FullName;
            var gitDir = Directory.CreateDirectory(Path.Combine(worktree, ".git")).FullName;
            ReadPathPins.TestHandleVolume = path => gate.ResolveFresh(path);
            GitWorktreeInspector.TestBeforeConfig = starts.Add;
            var oldEnvironment = Environment.GetEnvironmentVariable("git_work_tree");
            GitWorktreeState state;
            try
            {
                Environment.SetEnvironmentVariable("git_work_tree", @"D:\outside");
                state = await Task.Run(() => GitWorktreeInspector.Inspect(worktree)).WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally { Environment.SetEnvironmentVariable("git_work_tree", oldEnvironment); }
            check("Git receives only stdin config without inherited mixed-case repository environment",
                state == GitWorktreeState.Registered && starts.Count == 1 && starts.All(start =>
                    !start.UseShellExecute && start.RedirectStandardInput
                    && !start.Environment.Keys.Any(k => k.Equals("git_work_tree", StringComparison.OrdinalIgnoreCase))
                    && start.Environment["GIT_CONFIG_NOSYSTEM"] == "1" && start.Environment["GIT_CONFIG_GLOBAL"] == "NUL"
                    && start.Environment["GIT_DIR"] == "NUL" && start.WorkingDirectory == Environment.SystemDirectory
                    && start.ArgumentList.SequenceEqual(["config", "--no-includes", "--file", "-", "--name-only", "--null", "--list"])));

            var outside = Path.Combine(root.FullName, "outside-config");
            File.WriteAllText(outside, "[core]\n\tbare = false\n");
            var config = Path.Combine(gitDir, "config");
            File.WriteAllText(config, $"[include]\n\tpath = {outside}\n");
            starts.Clear();
            var includeState = await Task.Run(() => GitWorktreeInspector.Inspect(worktree)).WaitAsync(TimeSpan.FromSeconds(10));
            check("Git local config include sections are rejected without starting git",
                includeState == GitWorktreeState.Unknown && starts.Count == 0);
            File.Delete(config);

            var worktreeConfig = Path.Combine(gitDir, "config.worktree");
            File.WriteAllText(worktreeConfig, $"[includeIf \"gitdir:C:/\"]\n\tpath = {outside}\n");
            starts.Clear();
            var includeIfState = await Task.Run(() => GitWorktreeInspector.Inspect(worktree)).WaitAsync(TimeSpan.FromSeconds(10));
            check("Git local config.worktree includeIf sections are rejected without starting git",
                includeIfState == GitWorktreeState.Unknown && starts.Count == 0);
            File.Delete(worktreeConfig);

            File.WriteAllText(config, $"[core]\n\trepositoryformatversion = 0\n\texcludesFile = {outside}\n");
            starts.Clear();
            var excludesState = await Task.Run(() => GitWorktreeInspector.Inspect(worktree)).WaitAsync(TimeSpan.FromSeconds(10));
            check("Git local config excludesFile pointing outside is rejected without starting git",
                excludesState == GitWorktreeState.Unknown && starts.Count == 0);
            File.Delete(config);

            var alternates = Path.Combine(gitDir, "objects", "info", "alternates");
            Directory.CreateDirectory(Path.GetDirectoryName(alternates)!);
            File.WriteAllText(alternates, @"D:\outside-objects");
            starts.Clear();
            var alternatesState = await Task.Run(() => GitWorktreeInspector.Inspect(worktree)).WaitAsync(TimeSpan.FromSeconds(10));
            check("Git local alternates pointing outside are rejected without starting git",
                alternatesState == GitWorktreeState.Unknown && starts.Count == 0);
            File.Delete(alternates);

            var reparseTarget = Directory.CreateDirectory(Path.Combine(root.FullName, "reparse-target")).FullName;
            bool configReparseCreated = RunCmd($"mklink /J \"{config}\" \"{reparseTarget}\"");
            starts.Clear();
            var reparseState = configReparseCreated
                ? await Task.Run(() => GitWorktreeInspector.Inspect(worktree)).WaitAsync(TimeSpan.FromSeconds(10))
                : GitWorktreeState.Unknown;
            if (configReparseCreated) RunCmd($"rmdir \"{config}\"");
            check("Git local config reparse points are rejected without starting git",
                configReparseCreated && reparseState == GitWorktreeState.Unknown && starts.Count == 0);

            File.WriteAllText(config, "[core]\n\trepositoryformatversion = 0\n\tbare = false\n");
            starts.Clear();
            var normalState = await Task.Run(() => GitWorktreeInspector.Inspect(worktree)).WaitAsync(TimeSpan.FromSeconds(10));
            check("Git worktree with ordinary local config still inspects normally",
                normalState == GitWorktreeState.Registered && starts.Count == 1);
            File.Delete(config);

            foreach (string bad in new[] { "[core] worktree = \"D:/dir\"", "[include] path = D:/config",
                         "[core] hooksPath = D:/hooks", "[core] fsmonitor", "[includeIf \"gitdir:C:/\"] path = D:/other",
                         "[core] attributesFile = D:/attrs", "[core] excludesFile = D:/exclude" })
            {
                File.WriteAllText(config, bad);
                starts.Clear();
                check("Inline Git config rejected before launch " + bad,
                    GitWorktreeInspector.Inspect(worktree) == GitWorktreeState.Unknown && starts.Count == 0);
            }
            File.WriteAllText(config, "[remote \"a]b\"] url = \"a#b\" ; comment\n[core] bare = false\n[user] name = a\\\nb\n");
            check("Git accepts quoted headers, inline values, comments and continuations",
                GitWorktreeInspector.Inspect(worktree) == GitWorktreeState.Registered);
            var info = Path.Combine(gitDir, "info");
            var exclude = Path.Combine(info, "exclude");
            foreach (string link in new[] { info, exclude })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(link)!);
                bool made = RunCmd($"mklink /J \"{link}\" \"{reparseTarget}\"");
                starts.Clear();
                check("Git rejects reparse point before launch " + Path.GetFileName(link),
                    made && GitWorktreeInspector.Inspect(worktree) == GitWorktreeState.Unknown && starts.Count == 0);
                if (made) Directory.Delete(link);
            }
            var linkedTree = Directory.CreateDirectory(Path.Combine(root.FullName, "linked-tree")).FullName;
            var commonDir = Directory.CreateDirectory(Path.Combine(root.FullName, "linked-common")).FullName;
            var linkedGitDir = Directory.CreateDirectory(Path.Combine(commonDir, "worktrees", "linked")).FullName;
            File.WriteAllText(Path.Combine(linkedGitDir, "gitdir"), Path.Combine(linkedTree, ".git"));
            File.WriteAllText(Path.Combine(linkedTree, ".git"), "gitdir: " + linkedGitDir);
            File.WriteAllText(Path.Combine(linkedGitDir, "commondir"), commonDir);
            File.WriteAllText(Path.Combine(commonDir, "config"), $"[include]\n\tpath = {outside}\n");
            starts.Clear();
            var commonIncludeState = await Task.Run(() => GitWorktreeInspector.Inspect(linkedTree)).WaitAsync(TimeSpan.FromSeconds(10));
            check("Git commondir config include sections are rejected without starting git",
                commonIncludeState == GitWorktreeState.Unknown && starts.Count == 0);

            VolumeIoGate.TestVolumeResolver = path =>
                path.StartsWith(commonDir, StringComparison.OrdinalIgnoreCase) ? commonVolume
                : path.StartsWith(root.FullName, StringComparison.OrdinalIgnoreCase) ? fakeVolume : null;
            var commonConfig = Path.Combine(commonDir, "config");
            var commonExclude = Path.Combine(Directory.CreateDirectory(Path.Combine(commonDir, "info")).FullName, "exclude");
            File.WriteAllText(commonExclude, "# safe");
            File.WriteAllText(commonConfig, "[core]\n\tbare = false\n");
            bool commonLeased = false;
            int denied = 0;
            GitWorktreeInspector.TestBeforeConfig = start =>
            {
                starts.Add(start);
                commonLeased = gate.TestActiveReadCount(commonDir) > 0;
                foreach (var path in new[] { commonConfig, Path.Combine(linkedGitDir, "commondir"), commonExclude })
                {
                    try { File.WriteAllText(path, "replaced"); } catch (IOException) { denied++; }
                    try { File.Move(path, path + "-swap"); } catch (IOException) { denied++; }
                }
                File.WriteAllText(Path.Combine(linkedGitDir, "config.worktree"), "[core] worktree = D:/outside");
                var objectInfo = Directory.CreateDirectory(Path.Combine(commonDir, "objects", "info")).FullName;
                File.WriteAllText(Path.Combine(objectInfo, "alternates"), "D:/objects");
            };
            starts.Clear();
            var linkedState = await Task.Run(() => GitWorktreeInspector.Inspect(linkedTree)).WaitAsync(TimeSpan.FromSeconds(10));
            check("Git commondir on another physical volume is read-leased before git starts",
                linkedState == GitWorktreeState.Registered && starts.Count == 1 && commonLeased);
            check("Git pins config, commondir and exclude and cannot consume late config.worktree or alternates",
                denied == 6 && linkedState == GitWorktreeState.Registered
                && starts.Single().ArgumentList.Contains("--no-includes"));
            GitWorktreeInspector.TestBeforeConfig = null;
            VolumeIoGate.TestVolumeResolver = null;
            ReadPathPins.TestHandleVolume = null;

            var empty = Directory.CreateDirectory(Path.Combine(root.FullName, "Assets")).FullName;
            var child = Path.Combine(empty, "BrandIcons");
            using (var lease = gate.AcquireReads([empty]))
            {
                foreach (bool reparse in new[] { false, true })
                {
                    var attempted = new List<string>();
                    bool checkedParent = false;
                    ReadPathPins.TestBeforeOpen = attempted.Add;
                    ReadPathPins.TestParentReparse = path =>
                    {
                        if (path != empty) return false;
                        checkedParent = true;
                        return reparse;
                    };
                    try
                    {
                        using var paths = new LeasedReadPaths(new PathScope([empty]), lease);
                        check($"B42 verified empty parent prevents child open, simulated reparse {reparse}",
                            !paths.TryOpen(child, true, out _, out _) && checkedParent
                            && attempted.Contains(empty) && !attempted.Contains(child));
                    }
                    finally { ReadPathPins.TestBeforeOpen = null; ReadPathPins.TestParentReparse = null; }
                }
                Directory.CreateDirectory(child);
                using var normal = new LeasedReadPaths(new PathScope([empty]), lease);
                check("B42 indexed child opens relative to its pinned parent", normal.TryOpen(child, true, out _, out _));
            }
            var manifest = Path.Combine(empty, "AppxManifest.xml");
            File.WriteAllText(manifest, "<Package />");
            using (var leafLease = gate.AcquireReads([empty]))
            {
                using var leafPaths = new LeasedReadPaths(new PathScope([empty]), leafLease);
                check("B41 verified leaf open accepts an ordinary file",
                    leafPaths.TryOpenLeaf(manifest, false, out _, out _));
                var held = leafLease.Volumes.Single();
                ReadPathPins.TestHandleVolume = _ => held with { SerialNumber = held.SerialNumber ^ 1u };
                try
                {
                    check("B41 verified leaf open rejects a changed volume handle",
                        !leafPaths.TryOpenLeaf(manifest, false, out _, out _));
                }
                finally { ReadPathPins.TestHandleVolume = null; }
                var leafTarget = Directory.CreateDirectory(Path.Combine(root.FullName, "leaf-target")).FullName;
                File.WriteAllText(Path.Combine(leafTarget, "AppxManifest.xml"), "<Package />");
                var leafLink = Path.Combine(empty, "linked");
                bool leafLinked = RunCmd($"mklink /J \"{leafLink}\" \"{leafTarget}\"");
                if (leafLinked)
                {
                    check("B41 verified leaf open rejects an ancestor redirect",
                        !leafPaths.TryOpenLeaf(Path.Combine(leafLink, "AppxManifest.xml"), false, out _, out _));
                    Directory.Delete(leafLink);
                }
            }

            string repo = Directory.CreateDirectory(Path.Combine(root.FullName, "real")).FullName;
            string linked = Path.Combine(root.FullName, "real-linked");
            void Git(string cwd, params string[] args)
            {
                var start = new ProcessStartInfo("git.exe") { WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true };
                start.Environment["GIT_CONFIG_GLOBAL"] = "NUL";
                start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                foreach (var arg in args) start.ArgumentList.Add(arg);
                using var process = Process.Start(start)!;
                if (!process.WaitForExit(10000) || process.ExitCode != 0) throw new IOException("Git fixture failed");
            }
            Git(repo, "init", "--quiet", "--template=");
            File.WriteAllText(Path.Combine(repo, "tracked.txt"), "original");
            Git(repo, "add", "tracked.txt");
            Git(repo, "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture");
            Git(repo, "worktree", "add", "-q", "--detach", linked);
            check("Real Git main and linked worktrees remain registered",
                GitWorktreeInspector.Inspect(repo) == GitWorktreeState.Registered
                && GitWorktreeInspector.Inspect(linked) == GitWorktreeState.Registered);
            var admin = Path.Combine(repo, ".git", "worktrees", "real-linked");
            var registration = Path.Combine(admin, "gitdir");
            var originalRegistration = File.ReadAllText(registration);
            var alias = Directory.CreateDirectory(Path.Combine(root.FullName, "alias")).FullName;
            var aliasMarker = Path.Combine(alias, ".git");
            var linkedMarker = Path.Combine(linked, ".git");
            bool hardLink = RunCmd($"mklink /H \"{aliasMarker}\" \"{linkedMarker}\"");
            File.WriteAllText(registration, aliasMarker);
            check("B38 different names for the same Git marker match by volume and file ID",
                hardLink && GitWorktreeInspector.Inspect(linked) == GitWorktreeState.Registered);
            var subst = MapDrive(linked);
            try
            {
                File.WriteAllText(registration, subst + @"\.git");
                check("B38 SUBST registration alias cannot turn a registered worktree into a clean orphan",
                    subst is not null && GitWorktreeInspector.Inspect(linked) is GitWorktreeState.Registered or GitWorktreeState.Unknown);
            }
            finally
            {
                if (subst is not null) RunCmd($"subst {subst} /D");
                File.WriteAllText(registration, originalRegistration);
            }
            File.WriteAllText(registration, Path.Combine(alias, "missing"));
            check("B38 unverifiable registration stays protected", GitWorktreeInspector.Inspect(linked) == GitWorktreeState.Unknown);
            File.WriteAllText(registration, originalRegistration);
            string foreign = (linked[0] == 'D' ? "E" : "D") + @":\PROGRA~1\repo";
            int probes = 0;
            void Observe(string path) { if (path.Contains('~') || path.StartsWith(foreign[..3], StringComparison.OrdinalIgnoreCase)) probes++; }
            PathScope.TestBeforeFullPath = ReadPathPins.TestBeforeOpen = Observe;
            VolumeIoGate.TestVolumeResolver = path => { Observe(path); return null; };
            try
            {
                foreach (var path in new[] { linkedMarker, Path.Combine(admin, "commondir"), registration })
                {
                    // Git for Windows can hide .git. Truncate preserves the file attributes.
                    void ReplacePointer(byte[] bytes)
                    {
                        using var output = File.Open(path, FileMode.Truncate, FileAccess.Write);
                        output.Write(bytes);
                    }
                    var saved = File.ReadAllBytes(path);
                    try
                    {
                        ReplacePointer(System.Text.Encoding.UTF8.GetBytes((path == linkedMarker ? "gitdir: " : "") + foreign));
                        check("B39 no foreign short-path probe for " + Path.GetFileName(path),
                            GitWorktreeInspector.Inspect(linked) == GitWorktreeState.Unknown && probes == 0);
                    }
                    finally { ReplacePointer(saved); }
                }
            }
            finally
            {
                VolumeIoGate.TestVolumeResolver = null;
                PathScope.TestBeforeFullPath = ReadPathPins.TestBeforeOpen = null;
            }
            check("B39 lexical pointers fold relative components and reject UNC and short names",
                PathScope.LexicalLocalPath(".././dir/file", @"C:\root\child") == @"C:\root\dir\file"
                && PathScope.LexicalLocalPath(@"\\host\share\dir") is null
                && PathScope.LexicalLocalPath(@"C:\PROGRA~1\file") is null);
            var copy = Directory.CreateDirectory(Path.Combine(root.FullName, "orphan")).FullName;
            foreach (var name in new[] { ".git", "tracked.txt" }) File.Copy(Path.Combine(linked, name), Path.Combine(copy, name));
            check("Real Git unregistered copy requires exact HEAD, index and files",
                GitWorktreeInspector.Inspect(copy) == GitWorktreeState.Clean);
            File.WriteAllText(Path.Combine(copy, "untracked"), "new");
            check("Real Git untracked file protects orphan", GitWorktreeInspector.Inspect(copy) == GitWorktreeState.Dirty);
            File.WriteAllText(Path.Combine(linked, "tracked.txt"), "changed");
            check("Real Git modified file protects worktree", GitWorktreeInspector.Inspect(linked) == GitWorktreeState.Dirty);
            Git(linked, "add", "tracked.txt");
            check("Real Git staged change protects worktree", GitWorktreeInspector.Inspect(linked) == GitWorktreeState.Dirty);
        }
        finally
        {
            GitWorktreeInspector.TestBeforeConfig = null;
            ReadPathPins.TestHandleVolume = null;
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
            VolumeIoGate.TestVolumeResolver = path => path.StartsWith(gitDir, StringComparison.OrdinalIgnoreCase) ? other : fakeVolume;
            ReadPathPins.TestHandleVolume = path => gate.ResolveFresh(path);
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
            finally { resumeGit.Set(); GitWorktreeInspector.TestInspectMetadata = null; ReadPathPins.TestHandleVolume = null; }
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
