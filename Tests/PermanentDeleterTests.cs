using System.Diagnostics;
using System.Runtime.InteropServices;
using PurgeWin.Models;
using PurgeWin.Services;

internal static class PermanentDeleterTests
{
    public static void Run(Action<string, bool> check)
    {
        RunTest(check, "NTFS path validation", () => CheckPathValidation(check));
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
        check("Normal deletion marks the parent as possibly partial",
            outcome.MayBePartial && !outcome.Cancelled && !outcome.AuthorizationRejected);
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

    private static void DeleteTree(string root)
    {
        if (!Directory.Exists(root)) return;
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var directory = stack.Pop();
            List<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(directory, "*", new EnumerationOptions
                {
                    AttributesToSkip = 0,
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = true,
                }).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var entry in entries)
            {
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(entry);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    try
                    {
                        if ((attributes & FileAttributes.Directory) != 0) Directory.Delete(entry, false);
                        else File.Delete(entry);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                    }
                    continue;
                }
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    try
                    {
                        var cleared = attributes & ~FileAttributes.ReadOnly;
                        File.SetAttributes(entry, cleared == 0 ? FileAttributes.Normal : cleared);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                    }
                }
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    stack.Push(entry);
                }
                else
                {
                    try
                    {
                        File.Delete(entry);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
        }
        try
        {
            Directory.Delete(root, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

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

        public Sandbox()
        {
            Root = Path.Combine(Path.GetTempPath(), "PurgeNtfsSandbox-" + Guid.NewGuid().ToString("N"));
            LocalAppData = Path.Combine(Root, "Local");
            Target = Path.Combine(LocalAppData, "Google", "Chrome", "User Data", "Default", "Cache");
            Directory.CreateDirectory(Target);
            SentinelDirectory = Path.Combine(Root, "Sentinel");
            Directory.CreateDirectory(SentinelDirectory);
            SentinelFile = Path.Combine(SentinelDirectory, "sentinel.txt");
            File.WriteAllText(SentinelFile, "sentinel");
            _previousLocalAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            Environment.SetEnvironmentVariable("LOCALAPPDATA", LocalAppData);
        }

        public string Root { get; }
        public string LocalAppData { get; }
        public string Target { get; }
        public string SentinelDirectory { get; }
        public string SentinelFile { get; }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("LOCALAPPDATA", _previousLocalAppData);
            DeleteTree(Root);
        }
    }
}
