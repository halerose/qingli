using PurgeWin.Services;

internal static class CleanStateTests
{
    public static void Run(Action<string, bool> check)
    {
        var ledger = new CleanStateLedger();
        ledger.SetActiveScope(@"C:\");
        var cache = ledger.BeginScan(@"C:\", CleanCategory.AppCaches);
        check("Initial scan version is current and not viewable before completion",
            cache.Version == 1 && ledger.IsCurrent(cache) && ledger.Get(CleanCategory.AppCaches).Availability == CleanAvailability.None);
        check("Completed cleanable category is both viewable and auto-cleanable",
            ledger.TryPublish(cache, complete: true, cleanable: true)
            && ledger.Get(CleanCategory.AppCaches) is { CanView: true, CanAutoClean: true, Availability: CleanAvailability.Cleanable });
        check("Category states are independent",
            ledger.Get(CleanCategory.DevTools) is { CanView: false, CanAutoClean: false }
            && ledger.Get(CleanCategory.DevTools).Availability == CleanAvailability.None);
        var large = ledger.BeginScan(@"C:\", CleanCategory.LargeFiles);
        check("Completed view-only category is viewable but not auto-cleanable",
            ledger.TryPublish(large, complete: true, cleanable: false)
            && ledger.Get(CleanCategory.LargeFiles) is { CanView: true, CanAutoClean: false, Availability: CleanAvailability.ViewOnly });
        var devGlobal = ledger.BeginScan(@"C:\", CleanCategory.DevGlobalCaches);
        check("Incomplete result never exposes view or auto-clean",
            ledger.TryPublish(devGlobal, complete: false, cleanable: true)
            && ledger.Get(CleanCategory.DevGlobalCaches) is { CanView: false, CanAutoClean: false });
        var interrupted = ledger.BeginScan(@"C:\", CleanCategory.DevGlobalCaches);
        check("Interrupted scan stays unavailable until a completed result is published",
            ledger.IsCurrent(interrupted)
            && !ledger.Get(CleanCategory.DevGlobalCaches).CanView && !ledger.Get(CleanCategory.DevGlobalCaches).CanAutoClean
            && !ledger.TryPublish(devGlobal, complete: true, cleanable: true)
            && ledger.Get(CleanCategory.DevGlobalCaches) is { CanView: false, CanAutoClean: false });
        var next = ledger.BeginScan(@"C:\", CleanCategory.AppCaches);
        check("Starting a new scan version hides the previous view state",
            next.Version > cache.Version && ledger.Get(CleanCategory.AppCaches).Availability == CleanAvailability.None);
        check("Older scan version cannot backfill the current view",
            !ledger.IsCurrent(cache) && !ledger.TryPublish(cache, complete: true, cleanable: true)
            && ledger.Get(CleanCategory.AppCaches).Availability == CleanAvailability.None);
        check("Only the latest version publishes for the active scope",
            ledger.TryPublish(next, complete: true, cleanable: true)
            && ledger.Get(CleanCategory.AppCaches) is { CanAutoClean: true, ScanVersion: var publishedVersion }
            && publishedVersion == next.Version);

        var globalDone = ledger.BeginScan(@"C:\", CleanCategory.DevGlobalCaches);
        var deep = ledger.BeginScan(@"C:\", CleanCategory.DevDeep);
        check("DevTools aggregate stays unavailable until both dev slots complete",
            ledger.TryPublish(globalDone, complete: true, cleanable: true)
            && ledger.Get(CleanCategory.DevGlobalCaches) is { CanView: true, CanAutoClean: true }
            && ledger.Get(CleanCategory.DevTools) is { CanView: false, CanAutoClean: false });
        check("DevTools aggregate becomes view-only only when the deep slot also completes",
            ledger.TryPublish(deep, complete: true, cleanable: false)
            && ledger.Get(CleanCategory.DevTools) is { CanView: true, CanAutoClean: false, Availability: CleanAvailability.ViewOnly });
        var failedDeep = ledger.BeginScan(@"C:\", CleanCategory.DevDeep);
        check("A restarted or failed deep slot hides the DevTools aggregate",
            ledger.Get(CleanCategory.DevTools) is { CanView: false, CanAutoClean: false }
            && ledger.TryPublish(failedDeep, complete: false, cleanable: false)
            && ledger.Get(CleanCategory.DevTools) is { CanView: false, CanAutoClean: false });
        var cancelledDeep = ledger.BeginScan(@"C:\", CleanCategory.DevDeep);
        ledger.ClearCurrent(CleanCategory.DevDeep);
        check("A cancelled deep slot never fakes a completed DevTools aggregate",
            ledger.IsCurrent(cancelledDeep)
            && ledger.Get(CleanCategory.DevTools) is { CanView: false, CanAutoClean: false });
        var recoveredDeep = ledger.BeginScan(@"C:\", CleanCategory.DevDeep);
        check("A completed deep slot restores the DevTools aggregate",
            ledger.TryPublish(recoveredDeep, complete: true, cleanable: false)
            && ledger.Get(CleanCategory.DevTools) is { CanView: true, CanAutoClean: false });

        ledger.SetActiveScope(@"D:\");
        check("Another drive cannot see or auto-clean a foreign scope",
            ledger.Get(CleanCategory.AppCaches) is { CanView: false, CanAutoClean: false }
            && ledger.Get(CleanCategory.LargeFiles) is { CanView: false, CanAutoClean: false }
            && ledger.Get(CleanCategory.DevTools) is { CanView: false, CanAutoClean: false });
        var driveD = ledger.BeginScan(@"D:\", CleanCategory.AppCaches);
        check("Scope switch rejects stamps from the previous drive",
            !ledger.IsCurrent(cache) && !ledger.TryPublish(cache, complete: true, cleanable: true)
            && !ledger.TryPublish(next, complete: true, cleanable: true)
            && ledger.IsCurrent(driveD) && ledger.TryPublish(driveD, complete: true, cleanable: true)
            && ledger.Get(CleanCategory.AppCaches).CanAutoClean);
        ledger.SetActiveScope(@"C:\");
        check("Returning to a drive restores only that drive's published state",
            ledger.Get(CleanCategory.AppCaches) is { CanView: true, CanAutoClean: true }
            && ledger.Get(CleanCategory.LargeFiles).Availability == CleanAvailability.ViewOnly
            && ledger.Get(CleanCategory.DevTools).Availability == CleanAvailability.ViewOnly);
        var home = ledger.BuildHomeState(7);
        check("Clean home state reports its scope, revision and category availability",
            home.ScopeKey == @"C:\" && home.ScopeRevision == 7
            && home.CanView(CleanCategory.AppCaches) && home.CanAutoClean(CleanCategory.AppCaches)
            && home.CanView(CleanCategory.DevGlobalCaches) && home.CanAutoClean(CleanCategory.DevGlobalCaches)
            && home.CanView(CleanCategory.DevDeep) && !home.CanAutoClean(CleanCategory.DevDeep)
            && home.CanView(CleanCategory.DevTools) && !home.CanAutoClean(CleanCategory.DevTools)
            && home.CanView(CleanCategory.LargeFiles) && !home.CanAutoClean(CleanCategory.LargeFiles)
            && !home.CanView(CleanCategory.OneDrive));
        check("Current stamps are exposed only for started slots",
            ledger.TryGetCurrentStamp(CleanCategory.AppCaches, out var currentCache) && ledger.IsCurrent(currentCache)
            && !ledger.TryGetCurrentStamp(CleanCategory.OneDrive, out _));
        ledger.InvalidateScope(@"C:\");
        check("Invalidating a drive rejects its stamps and clears its view state",
            !ledger.IsCurrent(next) && ledger.Get(CleanCategory.AppCaches) is { CanView: false, CanAutoClean: false }
            && ledger.Get(CleanCategory.DevTools) is { CanView: false, CanAutoClean: false });
        var fresh = ledger.BeginScan(@"C:\", CleanCategory.AppCaches);
        check("Invalidated drive restarts scan versions monotonically",
            fresh.Version > next.Version && ledger.IsCurrent(fresh));
        check("Stale version 1 from before invalidation cannot revive after a new scan starts",
            !ledger.IsCurrent(cache) && !ledger.TryPublish(cache, complete: true, cleanable: true)
            && ledger.Get(CleanCategory.AppCaches).Availability == CleanAvailability.None);
        check("Stale pre-invalidation version cannot backfill the new scan",
            !ledger.IsCurrent(next) && !ledger.TryPublish(next, complete: true, cleanable: true)
            && ledger.Get(CleanCategory.AppCaches).Availability == CleanAvailability.None);
        check("Fresh scan after invalidation is the only publishable version",
            ledger.TryPublish(fresh, complete: true, cleanable: true)
            && ledger.Get(CleanCategory.AppCaches) is { CanView: true, CanAutoClean: true, ScanVersion: var version }
            && version == fresh.Version);

        var direct = new CleanStateLedger();
        direct.SetActiveScope("ALL");
        var directGlobal = direct.BeginScan("ALL", CleanCategory.DevGlobalCaches);
        var directDeep = direct.BeginScan("ALL", CleanCategory.DevDeep);
        direct.TryPublish(directGlobal, complete: true, cleanable: true);
        direct.TryPublish(directDeep, complete: true, cleanable: false);
        check("Direct completed phase publishes only for the active drive",
            direct.Get(CleanCategory.DevTools) is { CanView: true, CanAutoClean: false }
            && !direct.Get(CleanCategory.AppCaches).CanView);
        direct.SetActiveScope(@"E:\");
        check("Direct publication is not visible from another drive", !direct.Get(CleanCategory.DevTools).CanView);
        direct.SetActiveScope("ALL");
        direct.ClearCurrent(CleanCategory.DevGlobalCaches);
        check("Clearing the current view hides a direct publication", !direct.Get(CleanCategory.DevTools).CanView);

        var snapshots = new ScopeSnapshotCache<string>();
        check("Completed scope snapshots restore only their own drive",
            snapshots.TrySave(@"C:\", "complete", scanning: false)
            && snapshots.TrySave("D:\\", "other", scanning: false)
            && snapshots.TryGet(@"c:\", out var restoredC) && restoredC == "complete"
            && snapshots.TryGet("D:\\", out var restoredD) && restoredD == "other");
        check("Starting a rescan invalidates that drive's previous snapshot instead of keeping it",
            !snapshots.TrySave(@"C:\", "partial", scanning: true)
            && !snapshots.Contains(@"C:\") && !snapshots.TryGet(@"C:\", out _)
            && snapshots.Contains("D:\\"));
        check("Saving after the scan completes stores a fresh snapshot again",
            snapshots.TrySave(@"C:\", "fresh", scanning: false)
            && snapshots.TryGet(@"C:\", out var freshRestored) && freshRestored == "fresh"
            && !snapshots.TrySave(@"C:\", "partial", scanning: true) && !snapshots.Contains(@"C:\"));
        snapshots.Clear();
        check("Clearing scope snapshots drops every drive", !snapshots.Contains(@"C:\") && !snapshots.Contains("D:\\"));
    }
}
