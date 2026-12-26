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
        check("Completed cleanable category is both viewable and cleanable",
            ledger.TryPublish(cache, complete: true, cleanable: true)
            && ledger.Get(CleanCategory.AppCaches) is { CanView: true, CanClean: true, Availability: CleanAvailability.Cleanable });
        check("Category states are independent",
            ledger.Get(CleanCategory.DevTools) is { CanView: false, CanClean: false }
            && ledger.Get(CleanCategory.DevTools).Availability == CleanAvailability.None);
        var large = ledger.BeginScan(@"C:\", CleanCategory.LargeFiles);
        check("Completed view-only category is viewable but not cleanable",
            ledger.TryPublish(large, complete: true, cleanable: false)
            && ledger.Get(CleanCategory.LargeFiles) is { CanView: true, CanClean: false, Availability: CleanAvailability.ViewOnly });
        var dev = ledger.BeginScan(@"C:\", CleanCategory.DevTools);
        check("Incomplete result never exposes view or cleanup",
            ledger.TryPublish(dev, complete: false, cleanable: true)
            && ledger.Get(CleanCategory.DevTools) is { CanView: false, CanClean: false });
        var next = ledger.BeginScan(@"C:\", CleanCategory.AppCaches);
        check("Starting a new scan version hides the previous view state",
            next.Version == cache.Version + 1 && ledger.Get(CleanCategory.AppCaches).Availability == CleanAvailability.None);
        check("Older scan version cannot backfill the current view",
            !ledger.IsCurrent(cache) && !ledger.TryPublish(cache, complete: true, cleanable: true)
            && ledger.Get(CleanCategory.AppCaches).Availability == CleanAvailability.None);
        check("Only the latest version publishes for the active scope",
            ledger.TryPublish(next, complete: true, cleanable: true)
            && ledger.Get(CleanCategory.AppCaches) is { CanClean: true, ScanVersion: 2 });
        ledger.SetActiveScope(@"D:\");
        check("Another drive cannot see or clean a foreign scope",
            ledger.Get(CleanCategory.AppCaches) is { CanView: false, CanClean: false }
            && ledger.Get(CleanCategory.LargeFiles) is { CanView: false, CanClean: false });
        var driveD = ledger.BeginScan(@"D:\", CleanCategory.AppCaches);
        check("Scope switch rejects stamps from the previous drive",
            !ledger.IsCurrent(cache) && !ledger.TryPublish(cache, complete: true, cleanable: true)
            && !ledger.TryPublish(next, complete: true, cleanable: true)
            && ledger.IsCurrent(driveD) && ledger.TryPublish(driveD, complete: true, cleanable: true)
            && ledger.Get(CleanCategory.AppCaches).CanClean);
        ledger.SetActiveScope(@"C:\");
        check("Returning to a drive restores only that drive's published state",
            ledger.Get(CleanCategory.AppCaches) is { CanView: true, CanClean: true }
            && ledger.Get(CleanCategory.LargeFiles).Availability == CleanAvailability.ViewOnly);
        var home = ledger.BuildHomeState(7);
        check("Clean home state reports its scope, revision and category availability",
            home.ScopeKey == @"C:\" && home.ScopeRevision == 7
            && home.CanView(CleanCategory.AppCaches) && home.CanClean(CleanCategory.AppCaches)
            && home.CanView(CleanCategory.LargeFiles) && !home.CanClean(CleanCategory.LargeFiles)
            && !home.CanView(CleanCategory.OneDrive));
        ledger.InvalidateScope(@"C:\");
        check("Invalidating a drive rejects its stamps and clears its view state",
            !ledger.IsCurrent(next) && ledger.Get(CleanCategory.AppCaches) is { CanView: false, CanClean: false });
        var fresh = ledger.BeginScan(@"C:\", CleanCategory.AppCaches);
        check("Invalidated drive restarts scan versions",
            fresh.Version == 1 && ledger.IsCurrent(fresh) && ledger.TryPublish(fresh, complete: true, cleanable: true));

        var direct = new CleanStateLedger();
        direct.SetActiveScope("ALL");
        direct.PublishCurrent(CleanCategory.DevTools, complete: true, cleanable: true);
        check("Direct completed phase publishes only for the active drive",
            direct.Get(CleanCategory.DevTools) is { CanView: true, CanClean: true }
            && !direct.Get(CleanCategory.AppCaches).CanView);
        direct.SetActiveScope(@"E:\");
        check("Direct publication is not visible from another drive", !direct.Get(CleanCategory.DevTools).CanView);
        direct.SetActiveScope("ALL");
        direct.ClearCurrent(CleanCategory.DevTools);
        check("Clearing the current view hides a direct publication", !direct.Get(CleanCategory.DevTools).CanView);
    }
}
