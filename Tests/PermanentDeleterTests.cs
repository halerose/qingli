using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PurgeWin.Models;
using PurgeWin.Services;

internal static class PermanentDeleterTests
{
    public static void Run(Action<string, bool> check, bool headless)
    {
        RunTest(check, "NTFS path validation", () => CheckPathValidation(check));
        RunTest(check, "recycle query and registry policy", () => CheckRecycleQueries(check, headless));
        check("Win32 ERROR_DELETE_PENDING marks external deletion of files and directories",
            PermanentDeleter.MapSetDispositionError(NtfsNative.ERROR_DELETE_PENDING) == PermanentLeafStatus.ExternalDeletePending &&
            PermanentDeleter.MapSetDispositionErrorToDirectory(NtfsNative.ERROR_DELETE_PENDING) == PermanentDirectoryStatus.ExternalDeletePending);
        RunTest(check, "normal deletion", () => CheckNormalDeletion(check));
        RunTest(check, "junction and symlink replacement", () => CheckJunctionAndSymlinkReplacement(check));
        RunTest(check, "directory replacement", () => CheckDirectoryReplacement(check));
        RunTest(check, "same-name replacement", () => CheckSameNameDifferentFileId(check));
        RunTest(check, "hard link skip", () => CheckHardLinkSkipped(check));
        RunTest(check, "read-only skip", () => CheckReadOnlySkipped(check));
        RunTest(check, "locked file skip", () => CheckLockedSharingSkipped(check));
        RunTest(check, "excluded subtree", () => CheckExcludedSubtree(check));
        RunTest(check, "new file after inspection", () => CheckNewFileAfterInspect(check));
        RunTest(check, "minimum age boundary", () => CheckMinimumAgeBoundary(check));
        RunTest(check, "cancellation accounting", () => CheckCancellation(check));
        RunTest(check, "plan authorization", () => CheckPlanAuthorization(check));
        RunTest(check, "target replaced by junction", () => CheckTargetReplacedByJunction(check));
        RunTest(check, "inspection limits", () => CheckInspectFailureAndLimits(check));
        RunTest(check, "offline skip", () => CheckOfflineSkipped(check));
        RunTest(check, "careful recycle adapter isolation", () => CheckCarefulRecycleAdapterIsolation(check));
        RunTest(check, "manifest immutable array tampering", () => CheckInventoryManifestTampering(check));
        RunTest(check, "progress callback exception isolation", () => CheckProgressCallbackIsolation(check));
        RunTest(check, "post-commit verification exception", () => CheckPostCommitVerificationFailure(check));
        RunTest(check, "concurrent attribute modification isolation", () => CheckConcurrentAttributeModification(check));
        RunTest(check, "directory info malformed buffer parsing", () => CheckMalformedDirectoryInfoParsing(check));
        RunTest(check, "sandbox cleanup reparse safety", () => CheckSandboxCleanupReparseSafety(check));
        RunTest(check, "sandbox cleanup handle pinning", () => CheckSandboxCleanupHandlePinning(check));
        RunTest(check, "careful recycle path guards", () => CheckCarefulRecyclePathGuards(check));
        RunTest(check, "careful recycle ancestor pinning", () => CheckCarefulRecycleAncestorPinning(check));
        RunTest(check, "careful recycle pre-delete verification", () => CheckCarefulRecyclePreDeleteVerification(check));
        RunTest(check, "careful recycle bin pre-gate", () => CheckCarefulRecycleBinPreGate(check));
    }

    private static void RunTest(Action<string, bool> check, string name, Action test)
    {
        try
        {
            test();
        }
        catch (Exception e)
        {
            check($"{name} completed without exception ({e.GetType().Name}: {e.Message})", false);
        }
    }

    private static void CheckPathValidation(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var valid = NtfsTree.ValidatePath(sandbox.Target);
        check("Valid sandbox target passes NTFS path validation",
            valid.Success && valid.Error == NtfsPathError.None &&
            string.Equals(valid.NormalizedPath, sandbox.Target, StringComparison.OrdinalIgnoreCase) &&
            valid.VolumeGuid is not null);
        check("Empty path is rejected",
            !NtfsTree.ValidatePath("").Success && NtfsTree.ValidatePath("").Error == NtfsPathError.Empty);
        check("Relative path is rejected",
            !NtfsTree.ValidatePath("Cache").Success &&
            NtfsTree.ValidatePath("Cache").Error == NtfsPathError.RelativePath);
        check("Drive-relative path is rejected",
            !NtfsTree.ValidatePath("C:Cache").Success &&
            NtfsTree.ValidatePath("C:Cache").Error == NtfsPathError.RelativePath);
        check("UNC path is rejected",
            !NtfsTree.ValidatePath(@"\\server\share\Cache").Success &&
            NtfsTree.ValidatePath(@"\\server\share\Cache").Error == NtfsPathError.UncOrDevicePath);
        check("Device path is rejected",
            !NtfsTree.ValidatePath(@"\\?\C:\Cache").Success &&
            NtfsTree.ValidatePath(@"\\?\C:\Cache").Error == NtfsPathError.UncOrDevicePath);
        check("Alternate data stream is rejected",
            !NtfsTree.ValidatePath(@"C:\Cache:stream").Success &&
            NtfsTree.ValidatePath(@"C:\Cache:stream").Error == NtfsPathError.AlternateDataStream);
        check("Traversal segment is rejected",
            !NtfsTree.ValidatePath(@"C:\Cache\..\Windows").Success &&
            NtfsTree.ValidatePath(@"C:\Cache\..\Windows").Error == NtfsPathError.TraversalSegment);
        check("Trailing dot segment is rejected", !NtfsTree.ValidatePath(@"C:\Cache\name.").Success);
        check("Trailing space segment is rejected", !NtfsTree.ValidatePath(@"C:\Cache\name ").Success);
        check("Wildcard segment is rejected", !NtfsTree.ValidatePath(@"C:\Cache\*").Success);
        check("Forward slash alias is rejected", !NtfsTree.ValidatePath("C:/Cache").Success);
        check("Reserved device name is rejected",
            !NtfsTree.ValidatePath(@"C:\Cache\NUL").Success &&
            NtfsTree.ValidatePath(@"C:\Cache\NUL").Error == NtfsPathError.ReservedDeviceName);
        check("Drive root is rejected", !NtfsTree.ValidatePath(@"C:\").Success);
        var systemValidation = NtfsTree.ValidatePath(@"C:\Windows\System32");
        check("Operating system tree is rejected",
            !systemValidation.Success &&
            systemValidation.Error is NtfsPathError.SystemLocation or NtfsPathError.ProtectedLocation);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        check("Credential vault is rejected", !NtfsTree.ValidatePath(Path.Combine(home, ".ssh", "id_ed25519")).Success);
        check("Application directory is rejected",
            !NtfsTree.ValidatePath(Path.Combine(AppContext.BaseDirectory, "x")).Success);
        check("Unavailable drive is rejected", !NtfsTree.ValidatePath(@"Z:\Cache").Success);
    }

    private static void CheckRecycleQueries(Action<string, bool> check, bool headless)
    {
        static bool Layout<T>(int size, int bytes, int count) where T : struct =>
            Marshal.SizeOf<T>() == size && Marshal.OffsetOf<T>("cbSize") == 0 &&
            Marshal.OffsetOf<T>("i64Size") == bytes && Marshal.OffsetOf<T>("i64NumItems") == count;
        check("x86 SHQUERYRBINFO is packed", Layout<RecycleBin.SHQUERYRBINFO32>(20, 4, 12));
        check("x64 SHQUERYRBINFO is naturally aligned", Layout<RecycleBin.SHQUERYRBINFO64>(24, 8, 16));
        if (headless)
            Console.WriteLine("SKIP: native Recycle Bin query (PURGE_TEST_HEADLESS=1)");
        else
        {
            var usage = RecycleBin.Query(Path.GetPathRoot(Environment.SystemDirectory), out var hr);
            check($"Read-only SHQueryRecycleBinW ({IntPtr.Size * 8}-bit, HRESULT 0x{hr:X8})",
                hr == 0 && usage is { Bytes: >= 0, Count: >= 0 });
        }

        foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
        {
            bool Enabled(Microsoft.Win32.RegistryKey key, out int value)
            {
                value = key == hive ? 1 : 0;
                return true;
            }
            bool Unreadable(Microsoft.Win32.RegistryKey key, out int value)
            {
                value = 0;
                return key != hive;
            }
            check($"NoRecycleFiles enabled by {hive.Name}",
                CarefulRecycleAdapter.TryReadNoRecycleFilesPolicy(out var bit, Enabled) && bit == 1);
            check($"Unreadable {hive.Name} fails closed",
                !CarefulRecycleAdapter.TryReadNoRecycleFilesPolicy(out _, Unreadable));
        }
    }

    private static void CheckNormalDeletion(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var target = sandbox.Target;
        File.WriteAllText(Path.Combine(target, "root.txt"), "root");
        Directory.CreateDirectory(Path.Combine(target, "sub", "nested"));
        File.WriteAllText(Path.Combine(target, "sub", "a.bin"), "aaaa");
        File.WriteAllText(Path.Combine(target, "sub", "nested", "b.bin"), "bbbbbb");
        Directory.CreateDirectory(Path.Combine(target, "empty"));
        var outsideSentinel = Path.Combine(sandbox.Root, "outside-sentinel.txt");
        File.WriteAllText(outsideSentinel, "outside");

        var fixedNow = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
        var inspection = Inspect(target, now: fixedNow);
        check("Normal tree inspection succeeds", inspection.Success && inspection.Inventory is not null);
        var inventory = inspection.Inventory!;
        var repeated = Inspect(target, now: fixedNow);
        check("Inventory fingerprint is deterministic for an unchanged tree",
            repeated.Success && repeated.Inventory!.Fingerprint == inventory.Fingerprint);
        check("Inspection lists every leaf and subdirectory",
            inventory.Leaves.Length == 3 && inventory.Directories.Length == 3 && inventory.Skipped.Length == 0);

        var (plan, state) = ApproveChrome(sandbox, inventory);
        var outcome = Execute(plan, inventory, state);
        check("Normal deletion reports every leaf deleted",
            outcome.DeletedCount == 3 && outcome.Leaves.All(leaf => leaf.Status == PermanentLeafStatus.Deleted) &&
            outcome.DeletedBytes == 14);
        check("Normal deletion removes planned empty subdirectories",
            outcome.Directories.Length == 3 &&
            outcome.Directories.All(directory => directory.Status == PermanentDirectoryStatus.Removed));
        check("Normal deletion preserves the cache root and sentinels",
            Directory.Exists(target) && File.Exists(outsideSentinel) && File.Exists(sandbox.SentinelFile) &&
            !Directory.Exists(Path.Combine(target, "sub")) && !Directory.Exists(Path.Combine(target, "empty")) &&
            !File.Exists(Path.Combine(target, "root.txt")));
        check("Normal deletion that fully succeeds is not marked as possibly partial",
            !outcome.MayBePartial && !outcome.Cancelled && !outcome.AuthorizationRejected);
    }

    private static void CheckJunctionAndSymlinkReplacement(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var target = sandbox.Target;
        File.WriteAllText(Path.Combine(target, "keep.txt"), "keep");
        var junctionVictim = Path.Combine(target, "victim-junction");
        File.WriteAllText(junctionVictim, "victim");
        var symlinkVictim = Path.Combine(target, "victim-symlink");
        File.WriteAllText(symlinkVictim, "victim2");

        var inspection = Inspect(target);
        check("Replacement fixture inspection succeeds", inspection.Success);
        var inventory = inspection.Inventory!;
        var (plan, state) = ApproveChrome(sandbox, inventory);

        File.Delete(junctionVictim);
        check("Junction replacement fixture was created", TryCreateJunction(junctionVictim, sandbox.SentinelDirectory));
        File.Delete(symlinkVictim);
        var symlinkCreated = TryCreateFileSymlink(symlinkVictim, sandbox.SentinelFile);
        if (!symlinkCreated)
        {
            Console.WriteLine(
                "NOTE: symlink creation is unavailable in this environment; junction replacement coverage is used instead.");
        }

        var outcome = Execute(plan, inventory, state);
        var junctionOutcome = FindLeaf(outcome, "victim-junction");
        check("Leaf replaced by a junction is skipped without following the link",
            junctionOutcome is { Status: PermanentLeafStatus.SkippedReparsePoint } && Directory.Exists(junctionVictim));
        check("Sentinel behind the junction remains intact",
            File.Exists(sandbox.SentinelFile) && File.ReadAllText(sandbox.SentinelFile) == "sentinel");
        if (symlinkCreated)
        {
            var symlinkOutcome = FindLeaf(outcome, "victim-symlink");
            check("Leaf replaced by a symlink is skipped without following the link",
                symlinkOutcome is { Status: PermanentLeafStatus.SkippedReparsePoint } && File.Exists(symlinkVictim));
        }
        check("Unreplaced leaf is still deleted and parent is partial",
            FindLeaf(outcome, "keep.txt") is { Status: PermanentLeafStatus.Deleted } && outcome.MayBePartial);
    }

    private static void CheckDirectoryReplacement(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var target = sandbox.Target;
        var sub = Path.Combine(target, "sub");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(sub, "file.txt"), "file");
        File.WriteAllText(Path.Combine(target, "keep.txt"), "keep");

        var inspection = Inspect(target);
        var inventory = inspection.Inventory!;
        var (plan, state) = ApproveChrome(sandbox, inventory);
        File.Delete(Path.Combine(sub, "file.txt"));
        Directory.Delete(sub);
        check("Directory junction fixture was created", TryCreateJunction(sub, sandbox.SentinelDirectory));

        var outcome = Execute(plan, inventory, state);
        check("Subdirectory replaced by a junction is skipped without following",
            FindDirectory(outcome, "sub") is { Status: PermanentDirectoryStatus.SkippedReparsePoint } &&
            FindLeaf(outcome, "sub\\file.txt") is { Status: PermanentLeafStatus.SkippedParentChanged } &&
            Directory.Exists(sub) && File.Exists(sandbox.SentinelFile));
        check("Other leaves are still deleted after a directory replacement",
            FindLeaf(outcome, "keep.txt") is { Status: PermanentLeafStatus.Deleted } && outcome.MayBePartial);
    }

    private static void CheckSameNameDifferentFileId(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var target = sandbox.Target;
        var path = Path.Combine(target, "same.bin");
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        var creation = File.GetCreationTimeUtc(path);
        var write = File.GetLastWriteTimeUtc(path);

        var inspection = Inspect(target);
        var inventory = inspection.Inventory!;
        var (plan, state) = ApproveChrome(sandbox, inventory);
        File.Delete(path);
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        File.SetCreationTimeUtc(path, creation);
        File.SetLastWriteTimeUtc(path, write);

        var outcome = Execute(plan, inventory, state);
        var leaf = FindLeaf(outcome, "same.bin");
        check("Same-name same-size same-time replacement with a different file id is skipped",
            leaf is { Status: PermanentLeafStatus.SkippedChanged } && File.Exists(path) &&
            File.ReadAllBytes(path).SequenceEqual(new byte[] { 1, 2, 3, 4 }));
        check("Rejected replacement leaves the target untouched",
            outcome.DeletedCount == 0 && !outcome.MayBePartial);
    }

    private static void CheckHardLinkSkipped(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var target = sandbox.Target;
        var path = Path.Combine(target, "linked.bin");
        File.WriteAllText(path, "linked");
        var outsideLink = Path.Combine(sandbox.Root, "linked-outside.bin");
        check("Hard link fixture was created", CreateHardLinkW(outsideLink, path, IntPtr.Zero));

        var inspection = Inspect(target);
        var inventory = inspection.Inventory!;
        var (plan, state) = ApproveChrome(sandbox, inventory);
        var outcome = Execute(plan, inventory, state);
        check("Hard-linked leaf is skipped",
            FindLeaf(outcome, "linked.bin") is { Status: PermanentLeafStatus.SkippedHardLink } &&
            File.Exists(path) && File.Exists(outsideLink));
        check("Hard-link skip leaves the target untouched", outcome.DeletedCount == 0 && !outcome.MayBePartial);

        var npmTarget = Path.Combine(sandbox.LocalAppData, "npm-cache");
        Directory.CreateDirectory(npmTarget);
        var npmFile = Path.Combine(npmTarget, "pkg.tgz");
        File.WriteAllText(npmFile, "pkg");
        var npmLink = Path.Combine(sandbox.Root, "pkg-outside.tgz");
        check("Dev hard link fixture was created", CreateHardLinkW(npmLink, npmFile, IntPtr.Zero));
        var npmInspection = Inspect(npmTarget);
        var npmInventory = npmInspection.Inventory!;
        var (npmPlan, npmState) = ApproveDevNpm(sandbox, npmInventory);
        var npmOutcome = Execute(npmPlan, npmInventory, npmState);
        check("SkipHardLinks dev rule also skips hard-linked leaves",
            FindLeaf(npmOutcome, "pkg.tgz") is { Status: PermanentLeafStatus.SkippedHardLink } &&
            File.Exists(npmFile) && File.Exists(npmLink));
    }

    private static void CheckReadOnlySkipped(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var path = Path.Combine(sandbox.Target, "readonly.bin");
        File.WriteAllText(path, "readonly");
        File.SetAttributes(path, FileAttributes.ReadOnly);

        var inspection = Inspect(sandbox.Target);
        var inventory = inspection.Inventory!;
        var (plan, state) = ApproveChrome(sandbox, inventory);
        var outcome = Execute(plan, inventory, state);
        check("Read-only file is skipped without changing attributes",
            FindLeaf(outcome, "readonly.bin") is { Status: PermanentLeafStatus.SkippedReadOnly } &&
            File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0);
        check("Read-only skip leaves the target untouched", outcome.DeletedCount == 0 && !outcome.MayBePartial);
    }

    private static void CheckLockedSharingSkipped(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var target = sandbox.Target;
        var lockedPath = Path.Combine(target, "locked.bin");
        var freePath = Path.Combine(target, "free.bin");
        File.WriteAllText(lockedPath, "locked");
        File.WriteAllText(freePath, "free");

        var inspection = Inspect(target);
        var inventory = inspection.Inventory!;
        var (plan, state) = ApproveChrome(sandbox, inventory);
        using (var lockHandle = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var outcome = Execute(plan, inventory, state);
            var lockedLeaf = FindLeaf(outcome, "locked.bin");
            check("Exclusive lock is recorded as SharingSkipped with a native error",
                lockedLeaf is { Status: PermanentLeafStatus.SharingSkipped, NativeError: not null } &&
                File.Exists(lockedPath));
            check("Other leaves are still deleted and partial failure marks MayBePartial",
                FindLeaf(outcome, "free.bin") is { Status: PermanentLeafStatus.Deleted } &&
                outcome.DeletedCount == 1 && outcome.MayBePartial && outcome.SkippedCount == 1);
        }
    }

    private static void CheckExcludedSubtree(Action<string, bool> check)
    {
        using (var sandbox = new Sandbox())
        {
            var target = sandbox.Target;
            File.WriteAllText(Path.Combine(target, "delete.txt"), "delete");
            var keepDir = Path.Combine(target, "keep");
            Directory.CreateDirectory(keepDir);
            File.WriteAllText(Path.Combine(keepDir, "secret.txt"), "secret");

            var inspection = Inspect(target);
            var inventory = inspection.Inventory!;
            var excludedScope = new PathScope([sandbox.Root], [keepDir]);
            var candidate = ChromeCandidate();
            var intent = new PermanentIntent(
                CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe, 1, excludedScope,
                PermanentPolicy.CategoryVersion, EdgeIdleState.Idle);
            var selection = PermanentPolicy.ComputeSelectionFingerprint(candidate);
            var excludedPlan = PermanentPolicy.Approve(candidate, intent, selection, inventory.Fingerprint);
            check("Scope exclusion inside the target prevents plan approval",
                excludedPlan is null && File.Exists(Path.Combine(keepDir, "secret.txt")));
        }

        using (var sandbox = new Sandbox())
        {
            var target = sandbox.Target;
            File.WriteAllText(Path.Combine(target, "normal.txt"), "normal");
            var linkedDir = Path.Combine(target, "linked");
            check("Reparse subtree fixture was created", TryCreateJunction(linkedDir, sandbox.SentinelDirectory));

            var inspection = Inspect(target);
            check("Reparse subtree inspection succeeds", inspection.Success && inspection.Inventory is not null);
            var inventory = inspection.Inventory!;
            check("Inspection records the reparse subtree as skipped and excludes its leaves",
                inventory.Skipped.Any(skip => skip.RelativePath.Equals("linked", StringComparison.OrdinalIgnoreCase) &&
                    skip.IsDirectory && skip.Status == PermanentLeafStatus.SkippedReparsePoint) &&
                inventory.Leaves.Length == 1 && inventory.Leaves[0].RelativePath == "normal.txt");

            var (plan, state) = ApproveChrome(sandbox, inventory);
            var outcome = Execute(plan, inventory, state);
            check("Excluded reparse subtree is untouched while planned leaves are deleted",
                FindLeaf(outcome, "normal.txt") is { Status: PermanentLeafStatus.Deleted } &&
                Directory.Exists(linkedDir) && File.Exists(sandbox.SentinelFile) &&
                outcome.Issues.Any(issue => issue.Kind == PermanentIssueKind.PreflightSkipped &&
                    issue.RelativePath.Equals("linked", StringComparison.OrdinalIgnoreCase)) &&
                !outcome.Issues.Any(issue => issue.Kind == PermanentIssueKind.UnexpectedEntry &&
                    issue.RelativePath.Equals("linked", StringComparison.OrdinalIgnoreCase)));
        }
    }

    private static void CheckNewFileAfterInspect(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var target = sandbox.Target;
        File.WriteAllText(Path.Combine(target, "planned.txt"), "planned");
        var sub = Path.Combine(target, "sub");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(sub, "planned2.txt"), "planned2");

        var inspection = Inspect(target);
        var inventory = inspection.Inventory!;
        var (plan, state) = ApproveChrome(sandbox, inventory);
        var newRoot = Path.Combine(target, "new.txt");
        var newSub = Path.Combine(sub, "new2.txt");
        File.WriteAllText(newRoot, "new");
        File.WriteAllText(newSub, "new2");

        var outcome = Execute(plan, inventory, state);
        check("Objects added after inspection are not deleted",
            File.Exists(newRoot) && File.Exists(newSub) &&
            !File.Exists(Path.Combine(target, "planned.txt")) && !File.Exists(Path.Combine(sub, "planned2.txt")));
        check("Directory with a new object is kept and reported",
            Directory.Exists(sub) && FindDirectory(outcome, "sub") is { Status: PermanentDirectoryStatus.SkippedNotEmpty });
        check("Unexpected entries are reported as issues",
            outcome.Issues.Any(issue => issue.Kind == PermanentIssueKind.UnexpectedEntry && issue.RelativePath == "new.txt") &&
            outcome.Issues.Any(issue => issue.Kind == PermanentIssueKind.UnexpectedEntry && issue.RelativePath == "sub\\new2.txt"));
        check("Deletion with new objects still marks the parent partial",
            outcome.DeletedCount == 2 && outcome.MayBePartial);
    }

    private static void CheckMinimumAgeBoundary(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var target = sandbox.Target;
        var now = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
        var oldPath = Path.Combine(target, "old.txt");
        var equalPath = Path.Combine(target, "equal.txt");
        var youngPath = Path.Combine(target, "young.txt");
        File.WriteAllText(oldPath, "old");
        File.WriteAllText(equalPath, "equal");
        File.WriteAllText(youngPath, "young");
        File.SetLastWriteTimeUtc(oldPath, now.UtcDateTime.AddHours(-25));
        File.SetLastWriteTimeUtc(equalPath, now.UtcDateTime.AddHours(-24));
        File.SetLastWriteTimeUtc(youngPath, now.UtcDateTime.AddHours(-23));

        var inspection = Inspect(target, TimeSpan.FromHours(24), now);
        check("Minimum-age inspection succeeds", inspection.Success);
        var inventory = inspection.Inventory!;
        var (plan, state) = ApproveChrome(sandbox, inventory);
        var outcome = Execute(plan, inventory, state);
        check("Only files strictly older than the minimum age are deleted",
            FindLeaf(outcome, "old.txt") is { Status: PermanentLeafStatus.Deleted } && !File.Exists(oldPath));
        check("File exactly at the minimum age threshold is conservatively skipped",
            FindLeaf(outcome, "equal.txt") is { Status: PermanentLeafStatus.SkippedTooYoung } && File.Exists(equalPath));
        check("File younger than the minimum age is skipped",
            FindLeaf(outcome, "young.txt") is { Status: PermanentLeafStatus.SkippedTooYoung } && File.Exists(youngPath));
        check("Minimum-age boundary accounting is honest",
            outcome.DeletedCount == 1 && outcome.SkippedCount == 2 && outcome.MayBePartial);

        using var zeroSandbox = new Sandbox();
        var freshPath = Path.Combine(zeroSandbox.Target, "fresh.txt");
        File.WriteAllText(freshPath, "fresh");
        var zeroInspection = Inspect(zeroSandbox.Target, TimeSpan.Zero, now);
        check("Zero minimum-age inspection succeeds", zeroInspection.Success);
        var zeroInventory = zeroInspection.Inventory!;
        check("TimeSpan.Zero minimum age is represented explicitly",
            zeroInventory.MinimumAge == TimeSpan.Zero);
        var (zeroPlan, zeroState) = ApproveChrome(zeroSandbox, zeroInventory);
        var zeroOutcome = Execute(zeroPlan, zeroInventory, zeroState);
        check("TimeSpan.Zero minimum age explicitly disables the age check",
            FindLeaf(zeroOutcome, "fresh.txt") is { Status: PermanentLeafStatus.Deleted } &&
            !File.Exists(freshPath) && !zeroOutcome.MayBePartial);
    }

    private static void CheckCancellation(Action<string, bool> check)
    {
        using (var sandbox = new Sandbox())
        {
            var target = sandbox.Target;
            File.WriteAllText(Path.Combine(target, "a.txt"), "a");
            File.WriteAllText(Path.Combine(target, "b.txt"), "b");
            var inspection = Inspect(target);
            var inventory = inspection.Inventory!;
            var (plan, state) = ApproveChrome(sandbox, inventory);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var outcome = Execute(plan, inventory, state, token: cts.Token);
            check("Cancellation before the first commit returns zero deleted",
                outcome.Cancelled && outcome.DeletedCount == 0 && !outcome.MayBePartial &&
                File.Exists(Path.Combine(target, "a.txt")) && File.Exists(Path.Combine(target, "b.txt")));
        }

        using (var sandbox = new Sandbox())
        {
            var target = sandbox.Target;
            foreach (var name in new[] { "a.txt", "b.txt", "c.txt", "d.txt" })
                File.WriteAllText(Path.Combine(target, name), name);
            var inspection = Inspect(target);
            var inventory = inspection.Inventory!;
            var (plan, state) = ApproveChrome(sandbox, inventory);
            using var cts = new CancellationTokenSource();
            var deletedEvents = 0;
            var outcome = Execute(plan, inventory, state, progress: ev =>
            {
                if (ev.Kind == PermanentDeleteEventKind.Leaf &&
                    ev.Leaf?.Status == PermanentLeafStatus.Deleted &&
                    Interlocked.Increment(ref deletedEvents) == 2)
                {
                    cts.Cancel();
                }
            }, token: cts.Token);
            check("Cancellation after N commits keeps the accumulated outcome",
                outcome.Cancelled && outcome.DeletedCount == 2 && outcome.MayBePartial &&
                outcome.Leaves.Count(leaf => leaf.Status == PermanentLeafStatus.Deleted) == 2);
            check("Cancellation after N commits leaves the remaining leaves untouched",
                !File.Exists(Path.Combine(target, "a.txt")) && !File.Exists(Path.Combine(target, "b.txt")) &&
                File.Exists(Path.Combine(target, "c.txt")) && File.Exists(Path.Combine(target, "d.txt")));
        }
    }

    private static void CheckPlanAuthorization(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var target = sandbox.Target;
        var file = Path.Combine(target, "file.txt");
        File.WriteAllText(file, "file");
        var fixedNow = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
        var inspection = Inspect(target, now: fixedNow);
        var inventory = inspection.Inventory!;

        var (stalePlan, staleState) = ApproveChrome(sandbox, inventory, revision: 1);
        var staleOutcome = Execute(stalePlan, inventory, staleState with { ModeRevision = 2 });
        check("Expired plan revision is rejected without touching the target",
            staleOutcome.AuthorizationRejected && staleOutcome.DeletedCount == 0 &&
            !staleOutcome.MayBePartial && File.Exists(file));

        var (modePlan, modeState) = ApproveChrome(sandbox, inventory, revision: 1);
        var modeOutcome = Execute(modePlan, inventory, modeState with { Mode = CleanupMode.Careful });
        check("Switched cleanup mode is rejected without touching the target",
            modeOutcome.AuthorizationRejected && modeOutcome.DeletedCount == 0 && File.Exists(file));

        var (selectionPlan, selectionState) = ApproveChrome(sandbox, inventory, revision: 1);
        var selectionOutcome = Execute(selectionPlan, inventory, selectionState with { SelectionFingerprint = "tampered" });
        check("Changed selection fingerprint is rejected without touching the target",
            selectionOutcome.AuthorizationRejected && selectionOutcome.DeletedCount == 0 && File.Exists(file));

        var (scopePlan, scopeState) = ApproveChrome(sandbox, inventory, revision: 1);
        var scopeOutcome = Execute(scopePlan, inventory, scopeState with
        {
            Scope = new PathScope([Path.GetPathRoot(sandbox.Root)!]),
        });
        check("Changed scope is rejected without touching the target",
            scopeOutcome.AuthorizationRejected && scopeOutcome.DeletedCount == 0 && File.Exists(file));

        var (categoryPlan, categoryState) = ApproveChrome(sandbox, inventory, revision: 1);
        var categoryOutcome = Execute(categoryPlan, inventory, categoryState with { CategoryVersion = 99 });
        check("Changed category version is rejected without touching the target",
            categoryOutcome.AuthorizationRejected && categoryOutcome.DeletedCount == 0 && File.Exists(file));

        var (inventoryPlan, inventoryState) = ApproveChrome(sandbox, inventory, revision: 1);
        var secondInspection = Inspect(target, now: fixedNow.AddSeconds(1));
        var inventoryOutcome = Execute(inventoryPlan, secondInspection.Inventory!, inventoryState);
        check("Changed inventory fingerprint is rejected without touching the target",
            inventoryOutcome.AuthorizationRejected && inventoryOutcome.DeletedCount == 0 && File.Exists(file));

        var (replayPlan, replayState) = ApproveChrome(sandbox, inventory, revision: 1);
        var first = Execute(replayPlan, inventory, replayState);
        var second = Execute(replayPlan, inventory, replayState);
        check("Plan is single-use and replay is rejected",
            first.DeletedCount == 1 && !first.AuthorizationRejected &&
            second.AuthorizationRejected && second.DeletedCount == 0 && !second.MayBePartial && !File.Exists(file));
    }

    private static void CheckTargetReplacedByJunction(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var target = sandbox.Target;
        File.WriteAllText(Path.Combine(target, "file.txt"), "file");
        var inspection = Inspect(target);
        var inventory = inspection.Inventory!;
        var (plan, state) = ApproveChrome(sandbox, inventory);
        File.Delete(Path.Combine(target, "file.txt"));
        Directory.Delete(target);
        check("Target junction fixture was created", TryCreateJunction(target, sandbox.SentinelDirectory));

        var outcome = Execute(plan, inventory, state);
        check("Target replaced by a junction is rejected before any commit",
            outcome.DeletedCount == 0 && !outcome.MayBePartial && !outcome.AuthorizationRejected &&
            outcome.Issues.Any(issue => issue.Kind is PermanentIssueKind.TargetChanged or PermanentIssueKind.InvalidTarget));
        check("Sentinel behind the replaced target remains intact",
            File.Exists(sandbox.SentinelFile) && File.ReadAllText(sandbox.SentinelFile) == "sentinel" &&
            Directory.Exists(target));
    }

    private static void CheckInspectFailureAndLimits(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        File.WriteAllText(Path.Combine(sandbox.Target, "a.txt"), "a");
        File.WriteAllText(Path.Combine(sandbox.Target, "b.txt"), "b");
        var limited = Inspect(sandbox.Target, entryLimit: 1);
        check("Inspection entry limit fails closed without an inventory",
            !limited.Success && limited.Inventory is null &&
            limited.Failure is { Kind: PermanentIssueKind.LimitExceeded });
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = Inspect(sandbox.Target, token: cts.Token);
        check("Cancelled inspection fails closed without an inventory",
            !cancelled.Success && cancelled.Inventory is null &&
            cancelled.Failure is { Kind: PermanentIssueKind.Cancelled });
        var invalid = Inspect(@"C:\Windows\System32");
        check("Protected target inspection fails closed",
            !invalid.Success && invalid.Inventory is null &&
            invalid.Failure is { Kind: PermanentIssueKind.InvalidTarget });
    }

    private static void CheckOfflineSkipped(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var path = Path.Combine(sandbox.Target, "offline.bin");
        File.WriteAllText(path, "offline");
        bool offlineSet;
        try
        {
            File.SetAttributes(path, FileAttributes.Offline);
            offlineSet = (File.GetAttributes(path) & FileAttributes.Offline) != 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            offlineSet = false;
        }
        if (!offlineSet)
        {
            Console.WriteLine(
                "NOTE: offline attribute could not be set in this environment; offline skip coverage is limited.");
            return;
        }

        var inspection = Inspect(sandbox.Target);
        check("Offline file is excluded during inspection",
            inspection.Success && inspection.Inventory!.Skipped.Any(skip =>
                skip.RelativePath == "offline.bin" && skip.Status == PermanentLeafStatus.SkippedOffline) &&
            inspection.Inventory!.Leaves.Length == 0);
        var inventory = inspection.Inventory!;
        var (plan, state) = ApproveChrome(sandbox, inventory);
        var outcome = Execute(plan, inventory, state);
        check("Offline file is left untouched",
            File.Exists(path) && outcome.DeletedCount == 0 && !outcome.MayBePartial);
    }

    private static void CheckCarefulRecycleAdapterIsolation(Action<string, bool> check)
    {
        var repoRoot = FindRepoRoot();
        check("Repository root was located for structural checks", repoRoot is not null);
        if (repoRoot is not null)
        {
            var source = File.ReadAllText(Path.Combine(repoRoot, "Services", "CarefulRecycleAdapter.cs"));
            string[] forbidden =
            [
                "PermanentDeleter", "NtfsTree", "SetFileInformationByHandle", "NtCreateFile",
                "File.Delete", "Directory.Delete", "SHFileOperation", "SHEmptyRecycleBin",
                "DeleteFileW", "RemoveDirectory", "MoveFileEx", "Permanent",
            ];
            foreach (var token in forbidden)
            {
                check($"CarefulRecycleAdapter source does not reference '{token}'",
                    !source.Contains(token, StringComparison.Ordinal));
            }
            string[] required =
            [
                "IFileOperationProgressSink", "PreDeleteItem", "PostDeleteItem", "PerformOperations",
                "GetAnyOperationsAborted", "FOFX_RECYCLEONDELETE", "FOF_ALLOWUNDO", "FOF_NOCONFIRMATION",
                "FOF_SILENT", "FOF_NOERRORUI", "TSF_DELETE_RECYCLE_IF_POSSIBLE", "Advise", "Unadvise",
            ];
            foreach (var token in required)
            {
                check($"CarefulRecycleAdapter source contains '{token}'",
                    source.Contains(token, StringComparison.Ordinal));
            }
        }

        check("PreDeleteItem flag validation requires TSF_DELETE_RECYCLE_IF_POSSIBLE",
            CarefulRecycleAdapter.ValidatePreDeleteFlags(CarefulRecycleAdapter.TSF_DELETE_RECYCLE_IF_POSSIBLE) &&
            !CarefulRecycleAdapter.ValidatePreDeleteFlags(0) &&
            !CarefulRecycleAdapter.ValidatePreDeleteFlags(0x1));
        var invalid = CarefulRecycleAdapter.Recycle("");
        check("Careful recycle rejects invalid paths before COM",
            !invalid.Success && invalid.Error == CarefulRecycleError.InvalidPath);
        var protectedPath = CarefulRecycleAdapter.Recycle(@"C:\Windows\System32");
        check("Careful recycle rejects protected locations before COM",
            !protectedPath.Success && protectedPath.Error == CarefulRecycleError.ProtectedLocation);
        var comOk = CarefulRecycleAdapter.ProbeCom(out var comHr);
        check($"Careful recycle COM interfaces initialize without touching files (HRESULT 0x{comHr:X8})", comOk);
    }

    private static void CheckInventoryManifestTampering(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var target = sandbox.Target;
        var approvedPath = Path.Combine(target, "approved.txt");
        File.WriteAllText(approvedPath, "approved");
        var inspection = Inspect(target);
        check("Manifest tamper fixture inspection succeeds",
            inspection.Success && inspection.Inventory is { Leaves.Length: 1 });
        var inventory = inspection.Inventory!;
        var originalFingerprint = inventory.Fingerprint;
        var (plan, state) = ApproveChrome(sandbox, inventory);

        var victimPath = Path.Combine(target, "victim.txt");
        File.WriteAllText(victimPath, "victim");
        var victimInventory = Inspect(target).Inventory!;
        var victimLeaf = victimInventory.Leaves.First(leaf => leaf.RelativePath == "victim.txt");

        var publicLeaves = inventory.Leaves;
        var leavesArray = ImmutableCollectionsMarshal.AsArray(publicLeaves);
        var tamperedTopLevel = leavesArray is { Length: 1 };
        if (tamperedTopLevel)
        {
            leavesArray![0] = new PermanentInventoryLeaf(
                victimLeaf.RelativeSegments, victimLeaf.Identity, victimLeaf.CreationTimeUtcTicks,
                victimLeaf.LastWriteTimeUtcTicks, victimLeaf.Length, victimLeaf.Attributes);
        }
        var nestedSegments = ImmutableCollectionsMarshal.AsArray(publicLeaves[0].RelativeSegments);
        var tamperedNested = nestedSegments is { Length: > 0 };
        if (tamperedNested) nestedSegments![0] = "victim.txt";
        check("AsArray tampering of published manifest arrays and nested RelativeSegments stays isolated",
            tamperedTopLevel && tamperedNested &&
            inventory.Fingerprint == originalFingerprint &&
            inventory.Leaves.Length == 1 &&
            inventory.Leaves[0].RelativePath == "approved.txt" &&
            !ReferenceEquals(
                ImmutableCollectionsMarshal.AsArray(inventory.Leaves),
                ImmutableCollectionsMarshal.AsArray(inventory.Leaves)) &&
            ImmutableCollectionsMarshal.AsArray(inventory.Leaves[0].RelativeSegments) is { Length: 1 } freshSegments &&
            freshSegments[0] == "approved.txt");

        var outcome = Execute(plan, inventory, state);
        check("Tampered manifest copies cannot redirect deletion and the victim file stays intact",
            FindLeaf(outcome, "approved.txt") is { Status: PermanentLeafStatus.Deleted } &&
            !File.Exists(approvedPath) &&
            File.Exists(victimPath) && File.ReadAllText(victimPath) == "victim" &&
            FindLeaf(outcome, "victim.txt") is null &&
            outcome.Issues.Any(issue => issue.Kind == PermanentIssueKind.UnexpectedEntry &&
                issue.RelativePath == "victim.txt"));

        using var forgedSandbox = new Sandbox();
        var forgedTarget = forgedSandbox.Target;
        var forgedApprovedPath = Path.Combine(forgedTarget, "approved.txt");
        var forgedVictimPath = Path.Combine(forgedTarget, "victim.txt");
        File.WriteAllText(forgedApprovedPath, "approved");
        var forgedInspection = Inspect(forgedTarget);
        var forgedInventory = forgedInspection.Inventory!;
        var (forgedPlan, forgedState) = ApproveChrome(forgedSandbox, forgedInventory);
        File.WriteAllText(forgedVictimPath, "victim");
        var observed = Inspect(forgedTarget).Inventory!;
        var observedLeaves = ImmutableCollectionsMarshal.AsArray(observed.Leaves);
        var observedVictim = observed.Leaves.First(leaf => leaf.RelativePath == "victim.txt");
        var forgedSegments = ImmutableCollectionsMarshal.AsArray(observedVictim.RelativeSegments);
        check("Forged manifest fixture was built from AsArray-backed lists and segments",
            observedLeaves is not null && forgedSegments is { Length: 1 });
        var forgedLeaf = new PermanentInventoryLeaf(
            ImmutableCollectionsMarshal.AsImmutableArray(forgedSegments!),
            observedVictim.Identity, observedVictim.CreationTimeUtcTicks,
            observedVictim.LastWriteTimeUtcTicks, observedVictim.Length, observedVictim.Attributes);
        var tamperedInventory = new PermanentInventory(
            forgedInventory.TargetPath, forgedInventory.VolumeGuid, forgedInventory.VolumeSerialNumber,
            forgedInventory.TargetIdentity, forgedInventory.TargetCreationTimeUtcTicks,
            forgedInventory.ReferenceTimeUtcTicks, forgedInventory.MinimumAgeTicks,
            ImmutableCollectionsMarshal.AsImmutableArray(new[] { forgedLeaf }),
            ImmutableArray<PermanentInventoryDirectory>.Empty, ImmutableArray<PermanentInventorySkip>.Empty,
            forgedInventory.Fingerprint);
        var tamperedOutcome = Execute(forgedPlan, tamperedInventory, forgedState);
        check("Tampered inventory contents fail fingerprint verification and are rejected before any commit",
            tamperedOutcome.AuthorizationRejected && tamperedOutcome.DeletedCount == 0 &&
            !tamperedOutcome.MayBePartial &&
            File.Exists(forgedApprovedPath) && File.Exists(forgedVictimPath) &&
            File.ReadAllText(forgedVictimPath) == "victim");
    }

    private static void CheckProgressCallbackIsolation(Action<string, bool> check)
    {
        using (var sandbox = new Sandbox())
        {
            var target = sandbox.Target;
            File.WriteAllText(Path.Combine(target, "a.txt"), "a");
            File.WriteAllText(Path.Combine(target, "b.txt"), "b");
            var inventory = Inspect(target).Inventory!;
            var (plan, state) = ApproveChrome(sandbox, inventory);
            var callbacks = 0;
            PermanentDeleteOutcome? outcome = null;
            Exception? failure = null;
            try
            {
                outcome = Execute(plan, inventory, state, _ =>
                {
                    Interlocked.Increment(ref callbacks);
                    throw new InvalidOperationException("progress observer failure");
                });
            }
            catch (Exception e)
            {
                failure = e;
            }
            var captured = outcome!;
            check("Throwing Progress callback never aborts Execute or loses accumulated leaf results",
                failure is null && outcome is not null && callbacks == 2 &&
                captured.DeletedCount == 2 && captured.Leaves.Length == 2 &&
                captured.Leaves.All(leaf => leaf.Status == PermanentLeafStatus.Deleted) &&
                !File.Exists(Path.Combine(target, "a.txt")) && !File.Exists(Path.Combine(target, "b.txt")));
            check("Clean success with a throwing Progress callback keeps MayBePartial == false",
                outcome is not null && !captured.MayBePartial && !captured.Cancelled);
        }

        using (var sandbox = new Sandbox())
        {
            var target = sandbox.Target;
            var freePath = Path.Combine(target, "free.txt");
            var lockedPath = Path.Combine(target, "locked.bin");
            File.WriteAllText(freePath, "free");
            File.WriteAllText(lockedPath, "locked");
            var inventory = Inspect(target).Inventory!;
            var (plan, state) = ApproveChrome(sandbox, inventory);
            using var lockHandle = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var outcome = Execute(plan, inventory, state, _ => throw new InvalidOperationException("progress failure"));
            check("Partial failure with a throwing Progress callback retains every outcome and MayBePartial == true",
                FindLeaf(outcome, "free.txt") is { Status: PermanentLeafStatus.Deleted } &&
                FindLeaf(outcome, "locked.bin") is { Status: PermanentLeafStatus.SharingSkipped } &&
                outcome.DeletedCount == 1 && outcome.SkippedCount == 1 && outcome.MayBePartial &&
                !File.Exists(freePath) && File.Exists(lockedPath));
        }

        using (var sandbox = new Sandbox())
        {
            var target = sandbox.Target;
            File.WriteAllText(Path.Combine(target, "a.txt"), "a");
            var inventory = Inspect(target).Inventory!;
            var (plan, state) = ApproveChrome(sandbox, inventory);
            var tampered = false;
            string[]? eventSegments = null;
            var outcome = Execute(plan, inventory, state, ev =>
            {
                if (ev.Leaf is null) return;
                var segments = ImmutableCollectionsMarshal.AsArray(ev.Leaf.RelativeSegments);
                if (segments is not { Length: > 0 }) return;
                eventSegments = segments;
                segments[0] = "tampered.txt";
                tampered = true;
            });
            var resultSegments = ImmutableCollectionsMarshal.AsArray(outcome.Leaves[0].RelativeSegments);
            check("Progress callback AsArray tampering of RelativeSegments cannot alter the cumulative outcome",
                tampered && eventSegments is { Length: 1 } &&
                !ReferenceEquals(eventSegments, resultSegments) &&
                FindLeaf(outcome, "a.txt") is { Status: PermanentLeafStatus.Deleted } &&
                outcome.Leaves.Length == 1 && outcome.Leaves[0].RelativePath == "a.txt" &&
                resultSegments is { Length: 1 } && resultSegments[0] == "a.txt");
        }

        using (var sandbox = new Sandbox())
        {
            Directory.CreateDirectory(Path.Combine(sandbox.Target, "sub"));
            var inventory = Inspect(sandbox.Target).Inventory!;
            var (plan, state) = ApproveChrome(sandbox, inventory);
            string[]? eventSegments = null;
            var outcome = Execute(plan, inventory, state, ev =>
            {
                if (ev.Directory?.RelativePath != "sub") return;
                eventSegments = ImmutableCollectionsMarshal.AsArray(ev.Directory.RelativeSegments);
                eventSegments![0] = "tampered";
            });
            check("Directory progress cannot mutate accumulated directory segments",
                eventSegments is ["tampered"] && FindDirectory(outcome, "sub") is { } result &&
                result.RelativeSegments is ["sub"] &&
                !ReferenceEquals(eventSegments, ImmutableCollectionsMarshal.AsArray(result.RelativeSegments)));
        }
    }

    private static void CheckPostCommitVerificationFailure(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var target = sandbox.Target;
        var firstPath = Path.Combine(target, "a.txt");
        var secondPath = Path.Combine(target, "b.txt");
        File.WriteAllText(firstPath, "a");
        File.WriteAllText(secondPath, "b");
        var inventory = Inspect(target).Inventory!;
        var (plan, state) = ApproveChrome(sandbox, inventory);
#if PURGE_CONSOLE_TEST
        PermanentDeleter.TestPostCommitLeafVerificationHook = (_, name) =>
        {
            if (string.Equals(name, "a.txt", StringComparison.Ordinal))
                throw new IOException("injected post-commit verification failure");
        };
#endif
        PermanentDeleteOutcome outcome;
        try
        {
            outcome = Execute(plan, inventory, state);
        }
        finally
        {
#if PURGE_CONSOLE_TEST
            PermanentDeleter.TestPostCommitLeafVerificationHook = null;
#endif
        }
        var failedLeaf = FindLeaf(outcome, "a.txt");
        check("Post-commit parent-handle verification exception records UnknownState",
            failedLeaf is { Status: PermanentLeafStatus.UnknownState } &&
            failedLeaf.Detail?.Contains("post-commit verification failed", StringComparison.Ordinal) == true);
        check("Post-commit verification exception preserves cumulative committed count and MayBePartial",
            FindLeaf(outcome, "b.txt") is { Status: PermanentLeafStatus.Deleted } &&
            outcome.CommittedCount == 2 && outcome.DeletedCount == 1 &&
            outcome.MayBePartial && !File.Exists(firstPath) && !File.Exists(secondPath));
    }

    private static void CheckConcurrentAttributeModification(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var target = sandbox.Target;
        var firstPath = Path.Combine(target, "first.txt");
        var readOnlyPath = Path.Combine(target, "second-readonly.txt");
        var retimedPath = Path.Combine(target, "third-retimed.txt");
        File.WriteAllText(firstPath, "first");
        File.WriteAllText(readOnlyPath, "readonly");
        File.WriteAllText(retimedPath, "retimed");
        var inventory = Inspect(target).Inventory!;
        var (plan, state) = ApproveChrome(sandbox, inventory);
        var modified = false;
        var outcome = Execute(plan, inventory, state, ev =>
        {
            if (!modified && ev.Kind == PermanentDeleteEventKind.Leaf &&
                ev.Leaf is { RelativePath: "first.txt", Status: PermanentLeafStatus.Deleted })
            {
                modified = true;
                File.SetAttributes(readOnlyPath, FileAttributes.ReadOnly);
                File.SetLastWriteTimeUtc(retimedPath, DateTime.UtcNow.AddMinutes(5));
            }
        });
        check("Concurrent attribute and timestamp modification is detected before commit",
            modified &&
            FindLeaf(outcome, "first.txt") is { Status: PermanentLeafStatus.Deleted } &&
            FindLeaf(outcome, "second-readonly.txt") is { Status: PermanentLeafStatus.SkippedReadOnly } &&
            FindLeaf(outcome, "third-retimed.txt") is { Status: PermanentLeafStatus.SkippedChanged } &&
            File.Exists(readOnlyPath) && (File.GetAttributes(readOnlyPath) & FileAttributes.ReadOnly) != 0 &&
            File.Exists(retimedPath));
        check("Partial concurrent-attribute outcome marks MayBePartial",
            outcome.DeletedCount == 1 && outcome.SkippedCount == 2 && outcome.MayBePartial);
    }

    private static void CheckMalformedDirectoryInfoParsing(Action<string, bool> check)
    {
        const int bufferSize = 256;
        var buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            ZeroBuffer(buffer, bufferSize);
            WriteDirectoryRecord(buffer, 0, nextOffset: 0, attributes: 0x20, name: "plain.txt",
                reparseTag: 0xAAAAAAAAu);
            var entries = new List<NtfsEntry>();
            var parsedOk = NtfsTree.TryParseFileIdExtdDirectoryBuffer(
                buffer, bufferSize, 7, 100, entries, out var parsed, out var failure);
            check("Non-reparse entries ignore the undefined ReparsePointTag field",
                parsedOk && failure is null && parsed == 1 && entries.Count == 1 &&
                entries[0].Name == "plain.txt" && entries[0].ReparsePointTag == 0 &&
                entries[0].Identity.VolumeSerialNumber == 7);

            ZeroBuffer(buffer, bufferSize);
            WriteDirectoryRecord(buffer, 0, nextOffset: 0, attributes: 0x20, name: "link.txt",
                reparseTag: 0xA0000003u, reparseAttribute: true);
            entries.Clear();
            parsedOk = NtfsTree.TryParseFileIdExtdDirectoryBuffer(
                buffer, bufferSize, 7, 100, entries, out parsed, out failure);
            check("Reparse entries read the ReparsePointTag field",
                parsedOk && failure is null && parsed == 1 && entries[0].ReparsePointTag == 0xA0000003u);

            ZeroBuffer(buffer, bufferSize);
            WriteDirectoryRecord(buffer, 0, nextOffset: bufferSize, attributes: 0x20, name: "a.txt");
            entries.Clear();
            parsedOk = NtfsTree.TryParseFileIdExtdDirectoryBuffer(
                buffer, bufferSize, 7, 100, entries, out _, out failure);
            check("NextEntryOffset beyond the buffer fails closed",
                !parsedOk && failure is { Success: false, Win32Error: 13 });

            ZeroBuffer(buffer, bufferSize);
            WriteDirectoryRecord(buffer, 0, nextOffset: -8, attributes: 0x20, name: "a.txt");
            entries.Clear();
            parsedOk = NtfsTree.TryParseFileIdExtdDirectoryBuffer(
                buffer, bufferSize, 7, 100, entries, out _, out failure);
            check("Negative NextEntryOffset fails closed",
                !parsedOk && failure is { Success: false, Win32Error: 13 });

            ZeroBuffer(buffer, bufferSize);
            WriteDirectoryRecord(buffer, 0, nextOffset: 16, attributes: 0x20, name: "a.txt");
            entries.Clear();
            parsedOk = NtfsTree.TryParseFileIdExtdDirectoryBuffer(
                buffer, bufferSize, 7, 100, entries, out _, out failure);
            check("Non-advancing NextEntryOffset fails closed",
                !parsedOk && failure is { Success: false, Win32Error: 13 });

            ZeroBuffer(buffer, bufferSize);
            WriteDirectoryRecord(buffer, 0, nextOffset: 0, attributes: 0x20, name: "a.txt");
            Marshal.WriteInt32(buffer, 60, 7);
            entries.Clear();
            parsedOk = NtfsTree.TryParseFileIdExtdDirectoryBuffer(
                buffer, bufferSize, 7, 100, entries, out _, out failure);
            check("Odd FileNameLength fails closed",
                !parsedOk && failure is { Success: false, Win32Error: 13 });

            ZeroBuffer(buffer, bufferSize);
            WriteDirectoryRecord(buffer, 0, nextOffset: 0, attributes: 0x20, name: "a.txt");
            Marshal.WriteInt32(buffer, 60, bufferSize);
            entries.Clear();
            parsedOk = NtfsTree.TryParseFileIdExtdDirectoryBuffer(
                buffer, bufferSize, 7, 100, entries, out _, out failure);
            check("FileNameLength past the buffer fails closed",
                !parsedOk && failure is { Success: false, Win32Error: 13 });

            ZeroBuffer(buffer, bufferSize);
            WriteDirectoryRecord(buffer, 0, nextOffset: 0, attributes: 0x20, name: "a.txt");
            entries.Clear();
            parsedOk = NtfsTree.TryParseFileIdExtdDirectoryBuffer(
                buffer, 96, 7, 100, entries, out _, out failure);
            check("Truncated record name fails closed",
                !parsedOk && failure is { Success: false, Win32Error: 13 });
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void ZeroBuffer(IntPtr buffer, int size)
    {
        for (var i = 0; i < size; i++) Marshal.WriteByte(buffer, i, 0);
    }

    private static void WriteDirectoryRecord(
        IntPtr buffer, int offset, int nextOffset, uint attributes, string name,
        uint reparseTag = 0, bool reparseAttribute = false)
    {
        Marshal.WriteInt32(buffer, offset, nextOffset);
        Marshal.WriteInt32(buffer, offset + 56,
            unchecked((int)(attributes | (reparseAttribute ? 0x400u : 0u))));
        Marshal.WriteInt32(buffer, offset + 60, name.Length * 2);
        Marshal.WriteInt32(buffer, offset + 68, unchecked((int)reparseTag));
        Marshal.WriteInt64(buffer, offset + 8, 111);
        Marshal.WriteInt64(buffer, offset + 24, 222);
        Marshal.WriteInt64(buffer, offset + 40, 333);
        Marshal.WriteInt64(buffer, offset + 72, 444);
        Marshal.WriteInt64(buffer, offset + 80, 555);
        Marshal.Copy(name.ToCharArray(), 0, IntPtr.Add(buffer, offset + 88), name.Length);
    }

    private static void CheckSandboxCleanupReparseSafety(Action<string, bool> check)
    {
        using var anchor = new Sandbox();
        using var pinned = NtfsTree.Open(anchor.Root).Tree ?? throw new IOException("Cannot pin sandbox");
        var temp = pinned.Chain[^2].Handle;
        using var sentinel = new ExternalFixture(temp, "PurgeNtfsSentinel-", "outside-sentinel.txt", "outside-sentinel");
        using var foreign = new ExternalFixture(temp, "PurgeNtfsForeign-", "keep.txt", "keep");
        var externalSentinel = sentinel.DirectoryPath;
        var sentinelFile = sentinel.FilePath;
        var foreignDirectory = foreign.DirectoryPath;
        var foreignFile = foreign.FilePath;
        var sandbox = new Sandbox();
        try
        {
            var sandboxRoot = sandbox.Root;
            var nested = Path.Combine(sandboxRoot, "nested-cleanup");
            Directory.CreateDirectory(nested);
            var nestedJunction = Path.Combine(nested, "link-outside");
            check("Nested sandbox junction fixture was created",
                TryCreateJunction(nestedJunction, externalSentinel));
            var rootJunction = Path.Combine(sandboxRoot, "root-link-outside");
            check("Root sandbox junction fixture was created",
                TryCreateJunction(rootJunction, externalSentinel));

            DeleteSandboxTree(foreignDirectory);
            check("Sandbox cleanup refuses any path that is not a fixed sandbox root",
                Directory.Exists(foreignDirectory) && File.Exists(foreignFile));

            sandbox.Dispose();
            check("Sandbox cleanup removes junctions only and deletes the sandbox root",
                !Directory.Exists(sandboxRoot) && !Directory.Exists(nestedJunction) &&
                !Directory.Exists(rootJunction));
            check("Sandbox cleanup never follows junctions into the external sentinel",
                Directory.Exists(externalSentinel) && File.Exists(sentinelFile) &&
                File.ReadAllText(sentinelFile) == "outside-sentinel");
        }
        finally
        {
            sandbox.Dispose();
        }
    }

    // Create both objects relative to pinned parents. Keep the original directory
    // handle and file identity so cleanup never adopts a replacement by name.
    private sealed class ExternalFixture : IDisposable
    {
        private readonly SafeFileHandle _directory;
        private readonly NtfsEntry _entry;
        public string DirectoryPath { get; }
        public string FilePath { get; }

        public ExternalFixture(SafeFileHandle temp, string prefix, string name, string contents)
        {
            var folder = prefix + Guid.NewGuid().ToString("N");
            DirectoryPath = Path.Combine(Path.GetTempPath(), folder);
            FilePath = Path.Combine(DirectoryPath, name);
            _directory = Create(temp, folder, true);
            try
            {
                using var file = Create(_directory, name, false);
                try
                {
                    var data = System.Text.Encoding.UTF8.GetBytes(contents);
                    RandomAccess.Write(file, data, 0);
                    if (!NtfsTree.TryQueryId(file, out var id, out _) || !NtfsTree.TryQueryBasic(file, out var basic, out _))
                        throw new IOException("Cannot identify fixture file");
                    _entry = new NtfsEntry(name, false, id, basic.CreationTimeUtcTicks,
                        basic.LastWriteTimeUtcTicks, data.Length, basic.Attributes, 0);
                }
                catch
                {
                    NtfsTree.TrySetDeleteDisposition(file, out _);
                    throw;
                }
            }
            catch
            {
                NtfsTree.TrySetDeleteDisposition(_directory, out _);
                _directory.Dispose();
                throw;
            }
        }

        private static SafeFileHandle Create(SafeFileHandle parent, string name, bool directory)
        {
            const uint FileCreate = 2, FileWriteData = 2;
            var access = directory ? NtfsNative.DirectoryAccess | NtfsNative.DELETE
                : NtfsNative.LeafAccess | NtfsNative.SYNCHRONIZE | FileWriteData;
            var status = NtfsNative.CreateFileRelative(parent.DangerousGetHandle(), name, access,
                NtfsNative.DirectoryShare, FileCreate,
                NtfsNative.FILE_SYNCHRONOUS_IO_NONALERT | NtfsNative.FILE_OPEN_REPARSE_POINT |
                (directory ? NtfsNative.FILE_DIRECTORY_FILE : NtfsNative.FILE_NON_DIRECTORY_FILE),
                false, out var raw, out _);
            if (status < 0) throw new IOException($"Cannot create fixture (NTSTATUS 0x{status:X8})");
            return new SafeFileHandle(raw, ownsHandle: true);
        }

        public void Dispose()
        {
            using (_directory)
            {
                using (var file = OpenCleanupChild(_directory, _entry.Name, false).Handle)
                {
                    if (file is null || !VerifyCleanupEntry(file, _entry, false, false)) return;
                    NtfsTree.TrySetDeleteDisposition(file, out _);
                }
                NtfsTree.TrySetDeleteDisposition(_directory, out _);
            }
        }
    }

    private static void CheckSandboxCleanupHandlePinning(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var open = NtfsTree.Open(sandbox.Target);
        check("Sandbox target opens as a handle-pinned tree", open.Success && open.Tree is not null);
        if (!open.Success || open.Tree is null) return;
        var tree = open.Tree;
        var sub = Directory.CreateDirectory(Path.Combine(sandbox.Target, "pinned-child")).FullName;
        using (var child = OpenCleanupChild(tree.Target.Handle, "pinned-child", true).Handle)
        {
            var renameBlocked = false;
            try { Directory.Move(sub, sub + "-renamed"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { renameBlocked = true; }
            check("Recursive cleanup handles prevent moving a child directory",
                child is not null && renameBlocked && Directory.Exists(sub));
        }
        var movedRoot = sandbox.Root + "-moved";
        var blocked = false;
        try
        {
            try { Directory.Move(sandbox.Root, movedRoot); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { blocked = true; }
            check("Pinned ancestor directory handles block concurrent rename of the sandbox root",
                blocked && Directory.Exists(sandbox.Root) && !Directory.Exists(movedRoot));
        }
        finally
        {
            tree.Dispose();
        }
        var renamed = false;
        try { Directory.Move(sandbox.Root, movedRoot); renamed = true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        check("Releasing pinned handles allows the sandbox root rename", renamed);
        if (renamed) Directory.Move(movedRoot, sandbox.Root);
    }

    private static void CheckCarefulRecyclePathGuards(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var normalDir = Path.Combine(sandbox.Root, "normal");
        Directory.CreateDirectory(normalDir);
        var junctionDir = Path.Combine(normalDir, "junction");
        check("Parent junction fixture was created",
            TryCreateJunction(junctionDir, sandbox.SentinelDirectory));
        var fileThroughJunction = Path.Combine(junctionDir, "sentinel.txt");
        check("File exists behind the parent junction", File.Exists(fileThroughJunction));

        var rejectedThroughJunction = CarefulRecycleAdapter.Recycle(fileThroughJunction);
        check("Careful recycle rejects a normal file under a parent junction without following it",
            !rejectedThroughJunction.Success &&
            rejectedThroughJunction.Error == CarefulRecycleError.ReparsePoint &&
            Directory.Exists(junctionDir) && File.Exists(sandbox.SentinelFile) &&
            File.ReadAllText(sandbox.SentinelFile) == "sentinel");

        var rejectedJunctionTarget = CarefulRecycleAdapter.Recycle(junctionDir);
        check("Careful recycle rejects a target that is itself a junction",
            !rejectedJunctionTarget.Success &&
            rejectedJunctionTarget.Error == CarefulRecycleError.ReparsePoint &&
            File.Exists(sandbox.SentinelFile));

        var normalFileDir = Path.Combine(sandbox.Root, "normal-files");
        Directory.CreateDirectory(normalFileDir);
        var normalFile = Path.Combine(normalFileDir, "cache.bin");
        File.WriteAllText(normalFile, "cache");
        var entry = new CatalogEntry
        {
            Key = "fixture", Mode = "contents", MinAgeHours = 0, Paths = [normalFileDir],
        };
        var scope = new PathScope([sandbox.Root]);
        var operationCalls = 0;
        string? operatedPath = null;
#if PURGE_CONSOLE_TEST
        CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 4096);
        CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);
        CarefulRecycleAdapter.TestRecycleOperation = path =>
        {
            Interlocked.Increment(ref operationCalls);
            operatedPath = path;
            return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
        };
#endif
        try
        {
            var noContext = CarefulRecycleAdapter.Recycle(normalFile);
            check("Careful recycle requires catalog and scope authorization",
                !noContext.Success && noContext.Error == CarefulRecycleError.NotInAllowlist &&
                operationCalls == 0);

            var wrongEntry = new CatalogEntry
            {
                Key = "fixture", Mode = "contents", MinAgeHours = 0,
                Paths = [Path.Combine(sandbox.Root, "elsewhere")],
            };
            var deniedByEntry = CarefulRecycleAdapter.Recycle(normalFile, wrongEntry, scope);
            check("Careful recycle rejects paths outside DeletionSafetyPolicy.Evaluate authorization",
                !deniedByEntry.Success && deniedByEntry.Error == CarefulRecycleError.NotInAllowlist &&
                operationCalls == 0);

            var deniedByScope = CarefulRecycleAdapter.Recycle(
                normalFile, entry, new PathScope([Path.Combine(sandbox.Root, "other")]));
            check("Careful recycle rejects paths outside PathScope.CanDelete",
                !deniedByScope.Success && deniedByScope.Error == CarefulRecycleError.NotInAllowlist &&
                operationCalls == 0);

            var allowed = CarefulRecycleAdapter.Recycle(normalFile, entry, scope);
            check("Careful recycle verifies the path and only then reaches the recycle operation",
                allowed.Success && operationCalls == 1 &&
                string.Equals(operatedPath, PathScope.Normalize(normalFile), StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
#if PURGE_CONSOLE_TEST
            CarefulRecycleAdapter.TestVolumePolicyProbe = null;
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = null;
            CarefulRecycleAdapter.TestRecycleOperation = null;
#endif
        }
    }

    private static void CheckCarefulRecycleAncestorPinning(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var targetDir = Path.Combine(sandbox.Root, "pin-target");
        Directory.CreateDirectory(targetDir);
        var targetFile = Path.Combine(targetDir, "cache.bin");
        File.WriteAllText(targetFile, "cache");
        var entry = new CatalogEntry
        {
            Key = "fixture", Mode = "contents", MinAgeHours = 0, Paths = [targetDir],
        };
        var scope = new PathScope([sandbox.Root]);
        var operationCalls = 0;
        var ancestorRenameBlocked = false;
#if PURGE_CONSOLE_TEST
        CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 4096);
        CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);
        CarefulRecycleAdapter.TestRecycleOperation = path =>
        {
            Interlocked.Increment(ref operationCalls);
            var parent = Path.GetDirectoryName(path)!;
            var moved = parent + "-moved";
            var blocked = false;
            try { Directory.Move(parent, moved); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { blocked = true; }
            if (!blocked && Directory.Exists(moved)) Directory.Move(moved, parent);
            ancestorRenameBlocked = blocked;
            return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
        };
#endif
        try
        {
            var allowed = CarefulRecycleAdapter.Recycle(targetFile, entry, scope);
            check("Ancestor rename is blocked while the careful recycle operation is pinned",
                allowed.Success && operationCalls == 1 && ancestorRenameBlocked &&
                Directory.Exists(targetDir) && File.Exists(targetFile));
        }
        finally
        {
#if PURGE_CONSOLE_TEST
            CarefulRecycleAdapter.TestVolumePolicyProbe = null;
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = null;
            CarefulRecycleAdapter.TestRecycleOperation = null;
#endif
        }
        var movedAfter = targetDir + "-renamed";
        var released = false;
        try { Directory.Move(targetDir, movedAfter); released = true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        check("Pinned ancestor handles are released after the careful recycle operation",
            released && Directory.Exists(movedAfter));
        if (released) Directory.Move(movedAfter, targetDir);
    }

    private static void CheckCarefulRecyclePreDeleteVerification(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var targetDir = Path.Combine(sandbox.Root, "pre-delete");
        Directory.CreateDirectory(targetDir);
        var targetFile = Path.Combine(targetDir, "authorized.bin");
        File.WriteAllText(targetFile, "authorized");
        var otherFile = Path.Combine(targetDir, "other.bin");
        File.WriteAllText(otherFile, "other");
#if PURGE_CONSOLE_TEST
        check("Pre-delete verification rejects a missing shell item path",
            !CarefulRecycleAdapter.ValidatePreDeleteTargetPath(
                null, new AuthorizedRecycleTarget(targetFile, default, false), out var missingDetail) &&
            missingDetail.Length > 0);
        var authorized = CarefulRecycleAdapter.CreateAuthorizedTargetForTest(targetFile, out var authorizationFailure);
        check("Pre-delete verification fixture authorizes the target path and identity",
            authorized is not null && authorizationFailure is null);
        if (authorized is null) return;
        check("Pre-delete verification accepts the authorized target path and identity",
            CarefulRecycleAdapter.ValidatePreDeleteTargetPath(targetFile, authorized, out var acceptedDetail) &&
            acceptedDetail.Length == 0);
        check("Pre-delete verification rejects a different path with a different identity",
            !CarefulRecycleAdapter.ValidatePreDeleteTargetPath(otherFile, authorized, out var pathDetail) &&
            pathDetail.Length > 0);

        var hardLink = Path.Combine(targetDir, "alias.bin");
        var hardLinkCreated = CreateHardLinkW(hardLink, targetFile, IntPtr.Zero);
        check("Pre-delete hard link alias fixture was created", hardLinkCreated);
        if (hardLinkCreated)
        {
            check("Pre-delete verification rejects a hard link alias with the same identity",
                !CarefulRecycleAdapter.ValidatePreDeleteTargetPath(hardLink, authorized, out var aliasDetail) &&
                aliasDetail.Length > 0);
        }

        var otherAuthorized = CarefulRecycleAdapter.CreateAuthorizedTargetForTest(otherFile, out _);
        File.Delete(targetFile);
        File.WriteAllText(targetFile, "replacement");
        check("Pre-delete verification rejects a same-path replacement with a different identity",
            !CarefulRecycleAdapter.ValidatePreDeleteTargetPath(targetFile, authorized, out var identityDetail) &&
            identityDetail.Contains("identity", StringComparison.OrdinalIgnoreCase));
        check("Pre-delete verification accepts the replacement's own authorized identity",
            otherAuthorized is not null &&
            CarefulRecycleAdapter.ValidatePreDeleteTargetPath(otherFile, otherAuthorized, out _));

        var junctionDir = Path.Combine(targetDir, "junction-target");
        var junctionCreated = TryCreateJunction(junctionDir, sandbox.SentinelDirectory);
        check("Pre-delete junction fixture was created", junctionCreated);
        if (junctionCreated)
        {
            var junctionTarget = new AuthorizedRecycleTarget(PathScope.Normalize(junctionDir)!, default, true);
            check("Pre-delete verification rejects a reparse point even when the path matches",
                !CarefulRecycleAdapter.ValidatePreDeleteTargetPath(junctionDir, junctionTarget, out var reparseDetail) &&
                reparseDetail.Contains("reparse", StringComparison.OrdinalIgnoreCase));
        }

        var directoryAuthorized = CarefulRecycleAdapter.CreateAuthorizedTargetForTest(targetDir, out _);
        check("Pre-delete verification accepts an authorized directory target",
            directoryAuthorized is { IsDirectory: true } &&
            CarefulRecycleAdapter.ValidatePreDeleteTargetPath(targetDir, directoryAuthorized, out _));
#endif
    }

    private static void CheckCarefulRecycleBinPreGate(Action<string, bool> check)
    {
        using var sandbox = new Sandbox();
        var gateDir = Path.Combine(sandbox.Root, "gate");
        Directory.CreateDirectory(gateDir);
        var smallPath = Path.Combine(gateDir, "small.bin");
        File.WriteAllText(smallPath, "small");
        var bigPath = Path.Combine(gateDir, "big.bin");
        using (var stream = new FileStream(bigPath, FileMode.CreateNew, FileAccess.Write))
            stream.SetLength(2L * 1024 * 1024);
        var entry = new CatalogEntry
        {
            Key = "fixture", Mode = "contents", MinAgeHours = 0, Paths = [gateDir],
        };
        var scope = new PathScope([sandbox.Root]);
        var operationCalls = 0;
        const string unavailablePhrase = "Recycle Bin unavailable or capacity insufficient";
#if PURGE_CONSOLE_TEST
        CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);
        CarefulRecycleAdapter.TestRecycleOperation = _ =>
        {
            Interlocked.Increment(ref operationCalls);
            return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
        };
#endif
        try
        {
#if PURGE_CONSOLE_TEST
            var reads = 0;
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 4096, reads++);
            check("Policy change before execution aborts recycling",
                CarefulRecycleAdapter.Recycle(smallPath, entry, scope).Error == CarefulRecycleError.RecycleBinDisabled &&
                reads == 2 && operationCalls == 0);
            reads = 0;
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 1);
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, reads++ * 1048576L, 0);
            check("Capacity consumed before execution aborts recycling",
                CarefulRecycleAdapter.Recycle(smallPath, entry, scope).Error == CarefulRecycleError.RecycleBinCapacityExceeded &&
                reads == 2 && operationCalls == 0);
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 1, 4096);
#endif
            var disabled = CarefulRecycleAdapter.Recycle(smallPath, entry, scope);
            check("NukeOnDelete=1 is rejected before any IFileOperation call",
                !disabled.Success && disabled.Error == CarefulRecycleError.RecycleBinDisabled &&
                disabled.Detail.Contains(unavailablePhrase, StringComparison.Ordinal) &&
                operationCalls == 0 && File.Exists(smallPath));

#if PURGE_CONSOLE_TEST
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 4096, 1);
#endif
            var groupDisabled = CarefulRecycleAdapter.Recycle(smallPath, entry, scope);
            check("NoRecycleFiles=1 is rejected even when NukeOnDelete=0",
                !groupDisabled.Success && groupDisabled.Error == CarefulRecycleError.RecycleBinDisabled &&
                groupDisabled.Detail.Contains(unavailablePhrase, StringComparison.Ordinal) &&
                operationCalls == 0 && File.Exists(smallPath));

#if PURGE_CONSOLE_TEST
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 0);
#endif
            var zeroCapacity = CarefulRecycleAdapter.Recycle(smallPath, entry, scope);
            check("MaxCapacity == 0 is rejected before any IFileOperation call",
                !zeroCapacity.Success &&
                zeroCapacity.Error == CarefulRecycleError.RecycleBinCapacityExceeded &&
                zeroCapacity.Detail.Contains(unavailablePhrase, StringComparison.Ordinal) &&
                operationCalls == 0 && File.Exists(smallPath));

#if PURGE_CONSOLE_TEST
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 1);
#endif
            var overCapacity = CarefulRecycleAdapter.Recycle(bigPath, entry, scope);
            check("Target bytes >= MaxCapacity is rejected before any IFileOperation call",
                !overCapacity.Success &&
                overCapacity.Error == CarefulRecycleError.RecycleBinCapacityExceeded &&
                overCapacity.Detail.Contains(unavailablePhrase, StringComparison.Ordinal) &&
                operationCalls == 0 && File.Exists(bigPath));

#if PURGE_CONSOLE_TEST
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 100);
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ =>
                new RecycleBinUsageProbe(true, 99L * 1024 * 1024, 0);
#endif
            var existingUsage = CarefulRecycleAdapter.Recycle(bigPath, entry, scope);
            check("Current Recycle Bin usage plus target bytes over capacity is rejected",
                !existingUsage.Success &&
                existingUsage.Error == CarefulRecycleError.RecycleBinCapacityExceeded &&
                existingUsage.Detail.Contains(unavailablePhrase, StringComparison.Ordinal) &&
                operationCalls == 0 && File.Exists(bigPath));

#if PURGE_CONSOLE_TEST
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 4096);
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(false, 0, -2147467259);
#endif
            var usageUnverifiable = CarefulRecycleAdapter.Recycle(smallPath, entry, scope);
            check("Unverifiable current Recycle Bin usage is rejected before any IFileOperation call",
                !usageUnverifiable.Success &&
                usageUnverifiable.Error == CarefulRecycleError.RecycleBinPolicyUnverifiable &&
                usageUnverifiable.Detail.Contains(unavailablePhrase, StringComparison.Ordinal) &&
                operationCalls == 0 && File.Exists(smallPath));

#if PURGE_CONSOLE_TEST
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(4, 0, 4096);
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);
#endif
            var remote = CarefulRecycleAdapter.Recycle(smallPath, entry, scope);
            check("Non-fixed volume is rejected before any IFileOperation call",
                !remote.Success && remote.Error == CarefulRecycleError.UnsupportedVolume &&
                remote.Detail.Contains(unavailablePhrase, StringComparison.Ordinal) &&
                operationCalls == 0 && File.Exists(smallPath));

#if PURGE_CONSOLE_TEST
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => null;
#endif
            var unverifiable = CarefulRecycleAdapter.Recycle(smallPath, entry, scope);
            check("Unverifiable Recycle Bin policy is rejected before any IFileOperation call",
                !unverifiable.Success &&
                unverifiable.Error == CarefulRecycleError.RecycleBinPolicyUnverifiable &&
                operationCalls == 0 && File.Exists(smallPath));
        }
        finally
        {
#if PURGE_CONSOLE_TEST
            CarefulRecycleAdapter.TestRecycleOperation = null;
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = null;
            CarefulRecycleAdapter.TestVolumePolicyProbe = null;
#endif
        }
    }

    private static PermanentInspectResult Inspect(
        string target, TimeSpan? minAge = null, DateTimeOffset? now = null, int? entryLimit = null,
        TimeSpan? timeout = null, CancellationToken token = default)
    {
        var options = new PermanentInspectOptions
        {
            MinimumAge = minAge ?? TimeSpan.Zero,
            TimeProvider = now is { } value ? new FixedTimeProvider(value) : TimeProvider.System,
            EntryLimit = entryLimit ?? 100_000,
            Timeout = timeout ?? TimeSpan.FromSeconds(30),
        };
        return PermanentDeleter.Inspect(target, options, token);
    }

    private static PermanentDeleteOutcome Execute(
        PermanentPolicy.ApprovedPermanentPlan plan, PermanentInventory inventory, PermanentExecutionState state,
        Action<PermanentDeleteEvent>? progress = null, CancellationToken token = default, TimeSpan? timeout = null)
    {
        var options = new PermanentDeleteOptions
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(30),
            Progress = progress,
        };
        return PermanentDeleter.Execute(plan, inventory, state, options, token);
    }

    private static PermanentCandidate ChromeCandidate() => new(
        PermanentSource.CacheCatalog, "chrome", PermanentSection.AppCaches, "safe", "folder",
        "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\Cache",
        ["Google", "Chrome", "User Data", "Default", "Cache"]);

    private static (PermanentPolicy.ApprovedPermanentPlan Plan, PermanentExecutionState State) ApproveChrome(
        Sandbox sandbox, PermanentInventory inventory, long revision = 1, PathScope? scope = null,
        CleanupOrigin origin = CleanupOrigin.InteractiveAppCaches, CleanupMode mode = CleanupMode.Safe,
        EdgeIdleState edge = EdgeIdleState.Idle)
    {
        var candidate = ChromeCandidate();
        var effectiveScope = scope ?? new PathScope([sandbox.Root]);
        var intent = new PermanentIntent(
            origin, mode, revision, effectiveScope, PermanentPolicy.CategoryVersion, edge);
        var selection = PermanentPolicy.ComputeSelectionFingerprint(candidate);
        var plan = PermanentPolicy.Approve(candidate, intent, selection, inventory.Fingerprint)
            ?? throw new InvalidOperationException("Chrome test plan approval failed.");
        var state = new PermanentExecutionState(
            origin, mode, revision, effectiveScope, PermanentPolicy.CategoryVersion, edge, selection);
        return (plan, state);
    }

    private static (PermanentPolicy.ApprovedPermanentPlan Plan, PermanentExecutionState State) ApproveDevNpm(
        Sandbox sandbox, PermanentInventory inventory, long revision = 1)
    {
        var candidate = new PermanentCandidate(
            PermanentSource.DevCatalog, "dev-npm", PermanentSection.DevGlobalCache, "safe", "folder",
            "%LOCALAPPDATA%\\npm-cache", ["npm-cache"]);
        var scope = new PathScope([sandbox.Root]);
        var intent = new PermanentIntent(
            CleanupOrigin.InteractiveDevTools, CleanupMode.Safe, revision, scope,
            PermanentPolicy.CategoryVersion, EdgeIdleState.Idle);
        var selection = PermanentPolicy.ComputeSelectionFingerprint(candidate);
        var plan = PermanentPolicy.Approve(candidate, intent, selection, inventory.Fingerprint)
            ?? throw new InvalidOperationException("Dev npm test plan approval failed.");
        var state = new PermanentExecutionState(
            CleanupOrigin.InteractiveDevTools, CleanupMode.Safe, revision, scope,
            PermanentPolicy.CategoryVersion, EdgeIdleState.Idle, selection);
        return (plan, state);
    }

    private static PermanentLeafOutcome? FindLeaf(PermanentDeleteOutcome outcome, string relativePath) =>
        outcome.Leaves.FirstOrDefault(leaf => leaf.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase));

    private static PermanentDirectoryOutcome? FindDirectory(PermanentDeleteOutcome outcome, string relativePath) =>
        outcome.Directories.FirstOrDefault(directory =>
            directory.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase));

    private static string? FindRepoRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Services", "CarefulRecycleAdapter.cs")) &&
                    File.Exists(Path.Combine(directory.FullName, "PurgeWin.csproj")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }
        return null;
    }

    private static bool TryCreateJunction(string linkPath, string targetPath)
    {
        var result = RunCmd($"mklink /J \"{linkPath}\" \"{targetPath}\"");
        return result.ExitCode == 0 && Directory.Exists(linkPath);
    }

    private static bool TryCreateFileSymlink(string linkPath, string targetPath)
    {
        var result = RunCmd($"mklink \"{linkPath}\" \"{targetPath}\"");
        return result.ExitCode == 0 && File.Exists(linkPath);
    }

    private static (int ExitCode, string Output) RunCmd(string arguments)
    {
        var info = new ProcessStartInfo("cmd.exe", "/c " + arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private const string SandboxPrefix = "PurgeNtfsSandbox-";

    private static bool IsSandboxRootPath(string root)
    {
        string full;
        try { full = Path.GetFullPath(root); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
        var trimmed = Path.TrimEndingDirectorySeparator(full);
        var parent = Path.GetDirectoryName(trimmed);
        var name = Path.GetFileName(trimmed);
        var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        return string.Equals(parent, temp, StringComparison.OrdinalIgnoreCase) &&
            name.StartsWith(SandboxPrefix, StringComparison.Ordinal);
    }

    private const uint CleanupFileWriteAttributes = 0x0100;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x0080;

    // Sandbox cleanup is restricted to a fixed sandbox root directly under the
    // temp directory. The temp directory is pinned through NtfsTree, then the
    // sandbox root and every descendant are opened relative to their pinned
    // parent handle with FILE_OPEN_REPARSE_POINT. Junctions and symlinks are
    // deleted as links only and never traversed; nothing is enumerated or
    // deleted by a rebuilt string path.
    private static void DeleteSandboxTree(string root)
    {
        if (!IsSandboxRootPath(root)) return;
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var open = NtfsTree.OpenForDelete(rootFull);
        if (!open.Success) return;
        using var tree = open.Tree!;
        var enumeration = tree.Enumerate(tree.Target.Handle);
        if (!enumeration.Success) return;
        foreach (var entry in enumeration.Entries)
            DeleteSandboxEntry(tree, tree.Target.Handle, entry);
        ClearReadOnlyAttribute(tree.Target.Handle);
        NtfsTree.TrySetDeleteDisposition(tree.Target.Handle, out _);
    }

    private static void DeleteSandboxEntry(NtfsTree tree, SafeFileHandle parentHandle, NtfsEntry entry)
    {
        var isDirectory = (entry.Attributes & NtfsNative.FILE_ATTRIBUTE_DIRECTORY) != 0;
        var isReparse = (entry.Attributes & NtfsNative.FILE_ATTRIBUTE_REPARSE_POINT) != 0;
        var attempt = OpenCleanupChild(parentHandle, entry.Name, isDirectory);
        if (!attempt.Success) return;
        using var handle = attempt.Handle!;
        if (!VerifyCleanupEntry(handle, entry, isDirectory, isReparse)) return;
        if (!isReparse && isDirectory)
        {
            var enumeration = tree.Enumerate(handle);
            if (enumeration.Success)
            {
                foreach (var child in enumeration.Entries)
                    DeleteSandboxEntry(tree, handle, child);
            }
        }
        ClearReadOnlyAttribute(handle);
        NtfsTree.TrySetDeleteDisposition(handle, out _);
    }

    private static NtfsOpenAttempt OpenCleanupChild(SafeFileHandle parentHandle, string name, bool directory)
    {
        var access = NtfsNative.FILE_READ_ATTRIBUTES | NtfsNative.SYNCHRONIZE | NtfsNative.DELETE |
            CleanupFileWriteAttributes;
        if (directory)
            access |= NtfsNative.FILE_LIST_DIRECTORY | NtfsNative.FILE_TRAVERSE;
        var options = NtfsNative.FILE_OPEN_REPARSE_POINT | (directory
            ? NtfsNative.FILE_DIRECTORY_FILE | NtfsNative.FILE_SYNCHRONOUS_IO_NONALERT
            : NtfsNative.FILE_NON_DIRECTORY_FILE);
        var status = NtfsNative.CreateFileRelative(
            parentHandle.DangerousGetHandle(), name, access, NtfsNative.FILE_SHARE_READ | NtfsNative.FILE_SHARE_WRITE,
            NtfsNative.FILE_OPEN, options, caseInsensitive: false, out var handle, out _);
        return status >= 0
            ? new NtfsOpenAttempt(status, new SafeFileHandle(handle, ownsHandle: true))
            : new NtfsOpenAttempt(status, null);
    }

    private static bool VerifyCleanupEntry(
        SafeFileHandle handle, NtfsEntry entry, bool isDirectory, bool isReparse)
    {
        if (!NtfsTree.TryQueryBasic(handle, out var basic, out _)) return false;
        if (((basic.Attributes & NtfsNative.FILE_ATTRIBUTE_DIRECTORY) != 0) != isDirectory) return false;
        if (((basic.Attributes & NtfsNative.FILE_ATTRIBUTE_REPARSE_POINT) != 0) != isReparse) return false;
        if (!NtfsTree.TryQueryId(handle, out var id, out _)) return false;
        if (id != entry.Identity) return false;
        return basic.CreationTimeUtcTicks == entry.CreationTimeUtcTicks;
    }

    private static void ClearReadOnlyAttribute(SafeFileHandle handle)
    {
        if (!NtfsTree.TryQueryBasic(handle, out var basic, out _)) return;
        if ((basic.Attributes & NtfsNative.FILE_ATTRIBUTE_READONLY) == 0) return;
        var cleared = basic.Attributes & ~NtfsNative.FILE_ATTRIBUTE_READONLY;
        if (cleared == 0) cleared = FILE_ATTRIBUTE_NORMAL;
        var raw = new NtfsNative.FileBasicInfoRaw { FileAttributes = cleared };
        SetFileInformationByHandleBasic(
            handle, NtfsNative.FileBasicInfoClass, ref raw,
            (uint)Marshal.SizeOf<NtfsNative.FileBasicInfoRaw>());
    }

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandleBasic(
        SafeFileHandle hFile, int fileInformationClass, ref NtfsNative.FileBasicInfoRaw lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(
        string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedTimeProvider(DateTimeOffset now)
        {
            _now = now;
        }

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class Sandbox : IDisposable
    {
        private readonly string? _previousLocalAppData;
        private bool _disposed;

        public Sandbox()
        {
            Root = Path.Combine(Path.GetTempPath(), SandboxPrefix + Guid.NewGuid().ToString("N"));
            LocalAppData = Path.Combine(Root, "Local");
            Target = Path.Combine(LocalAppData, "Google", "Chrome", "User Data", "Default", "Cache");
            SentinelDirectory = Path.Combine(Root, "Sentinel");
            SentinelFile = Path.Combine(SentinelDirectory, "sentinel.txt");
            _previousLocalAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            try
            {
                Directory.CreateDirectory(Target);
                Directory.CreateDirectory(SentinelDirectory);
                File.WriteAllText(SentinelFile, "sentinel");
                Environment.SetEnvironmentVariable("LOCALAPPDATA", LocalAppData);
            }
            catch
            {
                Environment.SetEnvironmentVariable("LOCALAPPDATA", _previousLocalAppData);
                DeleteSandboxTree(Root);
                throw;
            }
        }

        public string Root { get; }
        public string LocalAppData { get; }
        public string Target { get; }
        public string SentinelDirectory { get; }
        public string SentinelFile { get; }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Environment.SetEnvironmentVariable("LOCALAPPDATA", _previousLocalAppData);
            DeleteSandboxTree(Root);
        }
    }
}
