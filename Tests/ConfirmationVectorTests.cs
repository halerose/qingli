namespace PurgeWin.Services;

using PurgeWin.Models;
using PurgeWin.Views;

internal static class ConfirmationVectorTests
{
    public static void Run(Action<string, bool> check)
    {
        var ledger = new CleanStateLedger();
        ledger.SetActiveScope("ALL", ["vol-c", "vol-d"]);
        var cacheC = ledger.BeginScan("ALL", "vol-c", CleanCategory.AppCaches);
        var cacheD = ledger.BeginScan("ALL", "vol-d", CleanCategory.AppCaches);
        bool initiallyIncomplete = !ledger.TryGetCompletedVector("ALL",
            ["vol-c", "vol-d"], [CleanCategory.AppCaches], out var incomplete);
        check("Completed scan vector stays incomplete until every involved volume publishes",
            initiallyIncomplete && !incomplete.Complete && incomplete.Entries.Count == 2);

        ledger.TryPublish(cacheC, complete: true, cleanable: true);
        ledger.TryPublish(cacheD, complete: true, cleanable: true);
        bool complete = ledger.TryGetCompletedVector("ALL",
            ["vol-c", "vol-d"], [CleanCategory.AppCaches], out var vector);
        var copy = ledger.CaptureCompletedVector("ALL",
            ["vol-c", "vol-d"], [CleanCategory.AppCaches]);
        var subset = ledger.CaptureCompletedVector("ALL", ["vol-c"], [CleanCategory.AppCaches]);
        check("Completed scan vector freezes each involved volume and category version",
            complete && vector.Complete && vector.Entries.Count == 2 && vector.VolumeKeys.Count == 2
            && vector.Categories.Count == 1 && vector.Categories[0] == CleanCategory.AppCaches
            && vector.SameAs(copy) && !vector.SameAs(subset) && !vector.SameAs(null));

        var restarted = ledger.BeginScan("ALL", "vol-c", CleanCategory.AppCaches);
        var afterRestart = ledger.CaptureCompletedVector("ALL",
            ["vol-c", "vol-d"], [CleanCategory.AppCaches]);
        bool dStillComplete = ledger.TryGetCompletedVector("ALL", ["vol-d"],
            [CleanCategory.AppCaches], out var dVector);
        check("A new scan on one volume invalidates that volume and the combined vector without touching the other disk",
            !afterRestart.Complete && !vector.SameAs(afterRestart)
            && dStillComplete && dVector.Complete && dVector.Entries.Count == 1
            && dVector.Entries[0].VolumeKey == "vol-d");

        ledger.TryPublish(restarted, complete: true, cleanable: true);
        ledger.InvalidateVolumes(["vol-c"], [CleanCategory.AppCaches]);
        bool cInvalid = !ledger.TryGetCompletedVector("ALL", ["vol-c"],
            [CleanCategory.AppCaches], out var invalidVector);
        bool dAfterInvalid = ledger.TryGetCompletedVector("ALL", ["vol-d"],
            [CleanCategory.AppCaches], out var dAfter);
        check("Invalidating a target volume removes only that volume's scan version slots",
            cInvalid && !invalidVector.Complete && dAfterInvalid && dAfter.Complete);

        var context = new ScanContext("ALL", new PathScope(["C:\\"]), CancellationToken.None, 7);
        var legacy = ConfirmationSnapshot.Capture(7, context, 3, CleanupMode.Careful, 5);
        check("Legacy confirmation snapshot capture keeps matching semantics",
            legacy.Matches(ConfirmationSnapshot.Capture(7, context, 3, CleanupMode.Careful, 5))
            && !legacy.Matches(ConfirmationSnapshot.Capture(8, context, 3, CleanupMode.Careful, 5))
            && !legacy.Matches(ConfirmationSnapshot.Capture(7, context, 4, CleanupMode.Careful, 5)));

        var frozen = ConfirmationSnapshot.CaptureWithVector(7, context, 3, CleanupMode.Careful, 5,
            trackSelection: true, selectionRevision: 42, targetFingerprint: "targets-v1",
            selectionFingerprint: "selection-v1", vector);
        var same = ConfirmationSnapshot.CaptureWithVector(7, context, 3, CleanupMode.Careful, 5,
            trackSelection: true, selectionRevision: 42, targetFingerprint: "targets-v1",
            selectionFingerprint: "selection-v1", vector);
        var differentSelection = ConfirmationSnapshot.CaptureWithVector(7, context, 3, CleanupMode.Careful, 5,
            trackSelection: true, selectionRevision: 43, targetFingerprint: "targets-v1",
            selectionFingerprint: "selection-v1", vector);
        var differentTargets = ConfirmationSnapshot.CaptureWithVector(7, context, 3, CleanupMode.Careful, 5,
            trackSelection: true, selectionRevision: 42, targetFingerprint: "targets-v2",
            selectionFingerprint: "selection-v1", vector);
        var oldVector = ConfirmationSnapshot.CaptureWithVector(7, context, 3, CleanupMode.Careful, 5,
            trackSelection: true, selectionRevision: 42, targetFingerprint: "targets-v1",
            selectionFingerprint: "selection-v1", afterRestart);
        var differentMode = ConfirmationSnapshot.CaptureWithVector(7, context, 3, CleanupMode.Safe, 5,
            trackSelection: true, selectionRevision: 42, targetFingerprint: "targets-v1",
            selectionFingerprint: "selection-v1", vector);
        check("Confirmation snapshot freezes scope, mode, policy, targets, selection revision and scan versions",
            frozen.Matches(same) && !frozen.Matches(differentSelection)
            && !frozen.Matches(differentTargets) && !frozen.Matches(oldVector)
            && !frozen.Matches(differentMode) && !frozen.Matches(legacy));
        check("Confirmation snapshot distinguishes incomplete scan vectors",
            !ConfirmationSnapshot.CaptureWithVector(7, context, 3, CleanupMode.Careful, 5,
                true, 42, "targets-v1", "selection-v1", afterRestart).HasCompletedScanVector
            && frozen.HasCompletedScanVector);

        var gate = VolumeIoGate.Shared;
        gate.TestReset();
        var a = new VolumeIdentity("test-vector-a", @"\\?\Volume{a}\", 11, @"C:\");
        using (var held = gate.AcquireRead(a))
        {
            gate.BeginShutdown();
            check("Shutdown preempts active read leases", held.Token.IsCancellationRequested);
        }
        gate.TestResetShutdown();
        using (var fresh = gate.AcquireRead(a))
            check("TestResetShutdown restores fresh preemption tokens", !fresh.Token.IsCancellationRequested);
        gate.TestReset();

        var leaseName = @"Local\PurgeTest-CrossProcess-" + Guid.NewGuid().ToString("N");
        using var first = new CrossProcessCleanLease(leaseName);
        var second = new CrossProcessCleanLease(leaseName);
        check("Cross-process clean lease is mutually exclusive across threads", first.Acquired && !second.Acquired);
        second.Dispose();
        first.Dispose();
        using var third = new CrossProcessCleanLease(leaseName);
        check("Cross-process clean lease reopens after release", third.Acquired);
    }
}
