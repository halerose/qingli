using System.Diagnostics;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    public bool? IsAllUninstallSelected
    {
        get
        {
            var (total, selected) = UninstallSubTab switch
            {
                UninstallerSubTab.InstalledApps => (FilteredInstalledApps.Count, FilteredInstalledApps.Count(a => a.IsSelected)),
                UninstallerSubTab.Leftovers => (FilteredOrphanLeftovers.Count, FilteredOrphanLeftovers.Count(o => o.IsSelected)),
                _ => (FilteredCliTools.Count, FilteredCliTools.Count(c => c.IsSelected)),
            };
            if (total == 0 || selected == 0) return false;
            return selected == total ? true : null;
        }
    }

    public void SelectAllUninstall(bool select)
    {
        switch (UninstallSubTab)
        {
            case UninstallerSubTab.InstalledApps:
                foreach (var app in FilteredInstalledApps) app.IsSelected = select;
                break;
            case UninstallerSubTab.Leftovers:
                foreach (var orphan in FilteredOrphanLeftovers) orphan.IsSelected = select;
                break;
            default:
                foreach (var cli in FilteredCliTools) cli.IsSelected = select;
                break;
        }
        NotifyUninstallSelection();
        OnPropertyChanged(nameof(IsAllUninstallSelected));
    }

    public async Task<CleanOutcome?> UninstallAppsAndCleanAsync(
        IReadOnlyList<InstalledAppItem> apps, UninstallCleanupPlan reviewedPlan, bool cleanLeftovers = true, bool preferUnattended = true)
    {
        if (apps.Count == 0) return null;
        var uninstallTargetPaths = apps
            .SelectMany(app => new[] { app.InstallLocation }
                .Concat(app.Leftovers.Select(leftover => leftover.Path)))
            .Concat(reviewedPlan.CleanablePaths)
            .Concat(reviewedPlan.CleanableCaches.SelectMany(cache => cache.Targets))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .ToList();
        if (!TryReserveWriteOperation(targetPaths: uninstallTargetPaths)) return null;
        using var writeOwnership = EnterWriteOwnership();
        try
        {
            var context = _scopeSession.Current;
            var modeRevision = ModeRevision;
            var mode = Mode;
            var listedAtEntry = apps.Where(app => InstalledApps.Contains(app)).ToHashSet();

            long freedAppBytes = 0;
            int uninstalledApps = 0;
            var movedPaths = new List<string>();
            var failures = new List<CleanFailure>();
            var uninstalledKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cleanupCandidates = new List<InstalledAppItem>();
            bool cleanedMatchingCaches = false;
            var locatedInstallPaths = new List<string>();
            var unlocatedAppNames = new List<string>();
            foreach (var app in apps)
            {
                if (VolumeSpaceSampler.CanLocateTargetVolume(app.InstallLocation))
                    locatedInstallPaths.Add(app.InstallLocation!.Trim());
                else
                    unlocatedAppNames.Add(app.DisplayName);
            }
            var samplePaths = locatedInstallPaths
                .Concat(apps.SelectMany(app => app.Leftovers.Where(l => l.IsExactMatch).Select(l => l.Path)));
            if (cleanLeftovers)
                samplePaths = samplePaths.Concat(reviewedPlan.CleanablePaths)
                    .Concat(reviewedPlan.CleanableCaches.SelectMany(cache => cache.Targets));
            VolumeSpaceSession? volumeSession = null;
            IReadOnlyList<VolumeSpaceDelta> volumes = [];

            // Hold the store write occupancy before the first await and wait
            // for any running duplicate-check thread to really exit.
            IsCleaning = true;
            NotifyScope();
            using var duplicateSuspension = SuspendDuplicateCheck();
            await CancelAndWaitDuplicateCheckAsync();
            if (!IsWriteOperationConditionValid(context, modeRevision)
                || Mode != mode
                || (listedAtEntry.Count > 0 && !listedAtEntry.All(app => InstalledApps.Contains(app))))
                return null;
            try { await WaitForWriteLeasesDrainedAsync(context.Token); }
            catch (OperationCanceledException) { return null; }
            if (!IsWriteOperationConditionValid(context, modeRevision)
                || Mode != mode
                || (listedAtEntry.Count > 0 && !listedAtEntry.All(app => InstalledApps.Contains(app))))
                return null;

            var scope = CreateScope();
            try { volumeSession = VolumeSpaceSampler.Begin(samplePaths); }
            catch { }
            long cleanedBytes = 0;
            int cleanedCount = 0;
            bool cancelled = false;
            string? currentApp = null;
            try
            {
                for (int i = 0; i < apps.Count; i++)
                {
                    context.Token.ThrowIfCancellationRequested();
                    var app = apps[i];
                    currentApp = app.DisplayName;
                    CleaningLabel = Loc.Format(
                        $"Désinstallation de {app.DisplayName} ({i + 1}/{apps.Count})…",
                        $"Uninstalling {app.DisplayName} ({i + 1}/{apps.Count})…");

                    bool appRemoved = false;
                    if (app.CanUninstall && (!string.IsNullOrWhiteSpace(app.UninstallString) || !string.IsNullOrWhiteSpace(app.QuietUninstallString)))
                    {
                        appRemoved = await Task.Run(() => RunSingleUninstallAsync(app, preferUnattended));
                    }

                    if (appRemoved)
                    {
                        uninstalledApps++;
                        freedAppBytes += app.AppBytes;
                        movedPaths.Add(app.DisplayName);
                        uninstalledKeys.Add(app.Key);
                        cleanupCandidates.Add(app);
                    }
                    else if (app.CanUninstall)
                    {
                        failures.Add(new CleanFailure(app.DisplayName,
                            Loc.T("Désinstallation annulée ou non terminée", "Uninstallation cancelled or incomplete")));
                    }
                }

                currentApp = null;
                if (cleanLeftovers && cleanupCandidates.Count > 0)
                {
                    var cleanupPlan = await Task.Run(() => UninstallLeftoverRules.Revalidate(
                        reviewedPlan, uninstalledKeys, UninstallScanner.ReadProtectionIndex(),
                        path => CanCleanUninstallPath(scope, path)));
                    var titlesByKey = cleanupCandidates
                        .GroupBy(app => app.Key, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.First().DisplayName, StringComparer.OrdinalIgnoreCase);

                    var targets = new List<FileDeleter.PlannedTarget>();
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (cache, entry, path) in cleanupPlan.CacheExecutionTargets(CacheCatalog.Entries))
                    {
                        if (!seen.Add(path)) continue;
                        var item = new CacheItem
                        {
                            Entry = entry, Paths = cache.Paths, Bytes = cache.Bytes, LastModified = DateTime.MinValue,
                        };
                        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
                        targets.Add(new(cache.Title, path, item, info, cleanupPlan.Identities[path]));
                    }
                    cleanedMatchingCaches = targets.Count > 0;
                    foreach (var appPlan in cleanupPlan.Apps)
                    {
                        foreach (var path in appPlan.CleanableExactLeftovers.Select(l => l.Path).Append(appPlan.CleanableInstallLocation))
                            if (path is not null && seen.Add(path))
                                targets.Add(new(titlesByKey[appPlan.AppKey], path, null, null, cleanupPlan.Identities[path]));
                    }

                    if (targets.Count > 0)
                    {
                        CleaningLabel = Loc.T(
                            "Nettoyage automatique des caches et données résiduelles…",
                            "Automatically cleaning caches and leftover data…");
                        var cleaned = await FileDeleter.ExecutePlanAsync(new(targets, [], false, CarefulRecycle: true), scope,
                            new CleanProgress(targets.Count), token: context.Token);
                        cancelled = cleaned.Cancelled;
                        cleanedBytes = cleaned.FreedBytes;
                        cleanedCount = cleaned.MovedCount;
                        movedPaths.AddRange(cleaned.MovedPaths);
                        failures.AddRange(cleaned.Failures);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                failures.Add(new CleanFailure(currentApp ?? Loc.T("Désinstallation et nettoyage",
                    "Uninstall and clean", "卸载与清理"), ex.Message));
            }
            finally
            {
                try { volumes = VolumeSpaceSampler.IncludeUnlocatedVolumes(volumeSession?.Complete(), unlocatedAppNames); }
                catch { volumes = VolumeSpaceSampler.IncludeUnlocatedVolumes(null, unlocatedAppNames); }
            }

            var outcome = new CleanOutcome(freedAppBytes + cleanedBytes, uninstalledApps + cleanedCount,
                movedPaths, failures, IsMixedUninstall: true, Action: CleanAction.Mixed,
                MovedEstimatedBytes: freedAppBytes + cleanedBytes, Volumes: volumes,
                Cancelled: cancelled || context.Token.IsCancellationRequested);
            RecordOutcome(outcome, "uninstall");
            OnUi(() =>
            {
                foreach (var a in InstalledApps) a.IsSelected = false;
                if (uninstalledKeys.Count > 0)
                {
                    var remaining = InstalledApps.Where(a => !uninstalledKeys.Contains(a.Key)).ToList();
                    Replace(InstalledApps, remaining);
                    ApplyUninstallFilter();
                }
                NotifyTotals();
            });

            if (_scopeSession.IsCurrent(context))
            {
                await ScanUninstallerAsync();
                if (cleanedMatchingCaches) await ScanAppCachesAsync();
                RefreshDisk();
                SaveScopeSnapshot();
                SaveScanCache();
            }

            return outcome;
        }
        finally
        {
            ReleaseWriteOperationState(null);
        }
    }

    private static bool CanCleanUninstallPath(PathScope scope, string path) =>
        (Directory.Exists(path) || File.Exists(path))
        && scope.CanDelete(path)
        && !DeletionSafetyPolicy.IsProtected(path)
        && !DeletionSafetyPolicy.IsSystemPath(path)
        && !PathExpander.IsReparsePoint(path)
        && !PathExpander.HasReparsePointAncestor(path);

    internal async Task<UninstallCleanupPlan> BuildUninstallCleanupPlanAsync(IReadOnlyList<InstalledAppItem> apps)
    {
        var scope = CreateScope();
        var selected = apps.Select(app => app.ToPlanApp(app.CanUninstall)).ToArray();
        var visible = InstalledApps.Select(app => app.ToPlanApp(false)).ToArray();
        var caches = CacheItems.Select(cache => new UninstallCacheCandidate(
            cache.Id, cache.Title, cache.Paths.ToArray(), cache.Bytes,
            cache.CleanupTargets?.Select(target => target.Path).ToArray()
                ?? (cache.Entry.CleanMode == CleanMode.Contents ? [] : null),
            cache.Entry.ManualOnly)).ToArray();
        return await Task.Run(() =>
        {
            var owners = UninstallScanner.ReadProtectionIndex();
            if (owners is null)
                return UninstallLeftoverRules.PlanCleanup(selected.Select(app => app with { WillUninstall = false }).ToArray(), []);
            bool Safe(string path) => CanCleanUninstallPath(scope, path);
            // Protect manual-only roots even if the cache scan has not run or a root is still empty.
            var manualRoots = CacheCatalog.Entries.Where(entry => entry.ManualOnly)
                .Select(entry => new UninstallCacheCandidate(entry.Key, entry.DisplayName,
                    entry.Paths.Select(Environment.ExpandEnvironmentVariables).ToArray(), 0, ManualOnly: true));
            return UninstallLeftoverRules.PlanCleanup(selected, owners.Concat(visible).ToArray(),
                caches.Concat(manualRoots).ToArray(), Safe, Safe).Freeze();
        });
    }

#if PURGE_UX_TEST
    internal static Func<InstalledAppItem, bool>? TestUninstall { get; set; }
#endif

    private static async Task<bool> RunSingleUninstallAsync(InstalledAppItem app, bool preferUnattended)
    {
#if PURGE_UX_TEST
        if (TestUninstall is { } test) return test(app);
#endif
        Process? proc = null;
        try
        {
            var psi = UninstallCommand.CreateUnattendedStartInfo(
                app.UninstallString, app.QuietUninstallString, preferUnattended, app.IsWindowsInstaller);
            proc = Process.Start(psi);
        }
        catch
        {
            if (!string.IsNullOrWhiteSpace(app.UninstallString))
            {
                try { proc = Process.Start(UninstallCommand.CreateStartInfo(app.UninstallString)); }
                catch (Exception ex) { App.LogCrash("Fallback uninstaller start", ex); return false; }
            }
            else return false;
        }

        if (proc is null) return false;
        var sw = Stopwatch.StartNew();
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try { await proc.WaitForExitAsync(cts.Token); } catch { }

        bool EntryGone() => UninstallLeftoverRules.IsUninstallConfirmed(UninstallScanner.RegistrySubKeyExists(app.Key));

        if (EntryGone()) return true;

        // Many Windows uninstallers (NSIS, Squirrel, Electron) spawn a child
        // process in %TEMP% and exit the initial process within 1-2 seconds.
        // Poll until the registry entry disappears or up to 60 seconds.
        int maxPolls = sw.Elapsed < TimeSpan.FromSeconds(4) ? 120 : 20;
        for (int p = 0; p < maxPolls; p++)
        {
            await Task.Delay(500);
            if (EntryGone()) return true;
        }

        return EntryGone();
    }
}
