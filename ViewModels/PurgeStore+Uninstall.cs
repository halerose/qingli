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

    internal static bool IsExternalUninstallBatch(IEnumerable<InstalledAppItem> apps) =>
        apps.Any(app => app.CanUninstall
            && (!string.IsNullOrWhiteSpace(app.UninstallString) || !string.IsNullOrWhiteSpace(app.QuietUninstallString)));

    internal static List<string> UninstallAdmissionTargetPaths(IEnumerable<InstalledAppItem> apps,
        UninstallCleanupPlan reviewedPlan) =>
        apps.SelectMany(app => new[] { app.InstallLocation }
                .Concat(app.Leftovers.Select(leftover => leftover.Path)))
            .Concat(reviewedPlan.CleanablePaths)
            .Concat(reviewedPlan.CleanableCaches.SelectMany(cache => cache.Targets))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .ToList();

    public async Task<CleanOutcome?> UninstallAppsAndCleanAsync(
        IReadOnlyList<InstalledAppItem> apps, UninstallCleanupPlan reviewedPlan, bool cleanLeftovers = true,
        bool preferUnattended = true, ConfirmationSnapshot? snapshot = null)
    {
        if (apps.Count == 0) return null;
        var uninstallTargetPaths = UninstallAdmissionTargetPaths(apps, reviewedPlan);
        bool launchesExternal = IsExternalUninstallBatch(apps);
        var requiredCategories = new List<CleanCategory> { CleanCategory.Uninstaller };
        if (cleanLeftovers && reviewedPlan.CleanableCaches.Count > 0)
            requiredCategories.Add(CleanCategory.AppCaches);
        var rescanCategories = requiredCategories.ToArray();
        var request = new AdmissionWriteRequest
        {
            TargetPaths = uninstallTargetPaths,
            RequiredCategories = requiredCategories,
            RescanCategories = rescanCategories,
            Snapshot = snapshot,
            TrackSelection = snapshot?.TrackSelection ?? true,
            UnknownWriteSet = launchesExternal,
            WaitDuplicateCheck = true,
            RescanInterrupted = true,
        };
        if (!TryBeginWriteAdmission(request, out var admission) || admission is null) return null;
        IDisposable? ownership = null;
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
            bool cancelled = false;
            string? currentApp = null;
            long cleanedBytes = 0;
            int cleanedCount = 0;

            IsCleaning = true;
            NotifyScope();
            ownership = admission.EnterOwnership();
            if (!await PrepareWriteAdmissionAsync(admission, context.Token)) return null;
            if (!IsWriteOperationConditionValid(context, modeRevision)
                || Mode != mode
                || (listedAtEntry.Count > 0 && !listedAtEntry.All(app => InstalledApps.Contains(app)))
                || !ValidateWriteAdmissionNow(admission))
                return null;

            var scope = CreateScope();
            try { volumeSession = VolumeSpaceSampler.Begin(samplePaths); }
            catch { }
            try
            {
                admission.BeginWrite();
                for (int i = 0; i < apps.Count; i++)
                {
                    context.Token.ThrowIfCancellationRequested();
                    if (!ValidateWriteAdmissionNow(admission))
                    {
                        cancelled = true;
                        break;
                    }
                    var app = apps[i];
                    currentApp = app.DisplayName;
                    CleaningLabel = Loc.Format(
                        $"Désinstallation de {app.DisplayName} ({i + 1}/{apps.Count})…",
                        $"Uninstalling {app.DisplayName} ({i + 1}/{apps.Count})…");

                    bool appRemoved = false;
                    if (app.CanUninstall && (!string.IsNullOrWhiteSpace(app.UninstallString) || !string.IsNullOrWhiteSpace(app.QuietUninstallString)))
                    {
                        admission.ExternalExitUnconfirmed = true;
                        var result = await Task.Run(() => RunSingleUninstallAsync(app, preferUnattended));
                        if (result == UninstallResult.Unconfirmed)
                        {
                            failures.Add(new CleanFailure(app.DisplayName, Loc.T(
                                "Fin de désinstallation non confirmée. Attendez sa fin avant de relancer l’analyse.",
                                "Uninstaller exit is unconfirmed. Wait for it to finish before scanning again.",
                                "无法确认卸载程序已退出。请等卸载结束后再扫描。")));
                            cancelled = true;
                            break;
                        }
                        admission.ExternalExitUnconfirmed = false;
                        appRemoved = result == UninstallResult.Removed;
                        if (!ValidateWriteAdmissionNow(admission)) cancelled = true;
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
                    if (cancelled) break;
                }

                currentApp = null;
                if (!cancelled && cleanLeftovers && cleanupCandidates.Count > 0 && ValidateWriteAdmissionNow(admission))
                {
                    var cleanupPlan = await Task.Run(() => UninstallLeftoverRules.Revalidate(
                        reviewedPlan, uninstalledKeys, UninstallScanner.ReadProtectionIndex(),
                        path => CanCleanUninstallPath(scope, path)));
                    if (!ValidateWriteAdmissionNow(admission))
                    {
                        cancelled = true;
                    }
                    else
                    {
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
                        foreach (var appPlan in cleanupPlan.Apps)
                        {
                            foreach (var path in appPlan.CleanableExactLeftovers.Select(l => l.Path).Append(appPlan.CleanableInstallLocation))
                                if (path is not null && seen.Add(path))
                                    targets.Add(new(titlesByKey[appPlan.AppKey], path, null, null, cleanupPlan.Identities[path]));
                        }

                        if (targets.Count > 0 && ValidateWriteAdmissionNow(admission))
                        {
                            CleaningLabel = Loc.T(
                                "Nettoyage automatique des caches et données résiduelles…",
                                "Automatically cleaning caches and leftover data…");
                            var cleaned = await FileDeleter.ExecutePlanAsync(new(targets, [], false, CarefulRecycle: true), scope,
                                new CleanProgress(targets.Count), token: context.Token);
                            cancelled = cleaned.Cancelled || !ValidateWriteAdmissionNow(admission);
                            cleanedBytes = cleaned.FreedBytes;
                            cleanedCount = cleaned.MovedCount;
                            movedPaths.AddRange(cleaned.MovedPaths);
                            failures.AddRange(cleaned.Failures);
                        }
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

            // Invalidate the involved volumes and release the write gate before
            // the local rescan; the old code rescanned while still cleaning and
            // was blocked by its own write admission.
            ownership?.Dispose();
            ownership = null;
            admission.Dispose();
            try { await admission.LocalRescanTask; } catch { }
            if (!admission.ExternalExitUnconfirmed && _scopeSession.IsCurrent(context))
            {
                RefreshDisk();
                SaveScopeSnapshot();
                SaveScanCache();
            }

            return outcome;
        }
        finally
        {
            ownership?.Dispose();
            admission.Dispose();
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

    internal async Task<UninstallCleanupPlan?> BuildUninstallCleanupPlanAsync(IReadOnlyList<InstalledAppItem> apps,
        CancellationToken token = default)
    {
        if (!HasActiveDrives || Volatile.Read(ref _exitRequested) != 0 || token.IsCancellationRequested) return null;
        var scope = CreateScope();
        var context = CurrentScanContext;
        var selected = apps.Select(app => app.ToPlanApp(app.CanUninstall)).ToArray();
        var visible = InstalledApps.Select(app => app.ToPlanApp(false)).ToArray();
        var caches = CacheItems.Select(cache => new UninstallCacheCandidate(
            cache.Id, cache.Title, cache.Paths.ToArray(), cache.Bytes,
            cache.CleanupTargets?.Select(target => target.Path).ToArray()
                ?? (cache.Entry.CleanMode == CleanMode.Contents ? [] : null),
            cache.Entry.ManualOnly)).ToArray();
        var targetPaths = selected
            .SelectMany(app => new[] { app.InstallLocation }
                .Concat(app.Leftovers.Select(leftover => leftover.Path)))
            .Concat(caches.SelectMany(cache => cache.Paths.Concat(cache.Targets)))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
        try
        {
            var plan = await Task.Run<UninstallCleanupPlan?>(() =>
            {
                if (Volatile.Read(ref _exitRequested) != 0) return null;
                using var reads = VolumeIoGate.Shared.AcquireReads(targetPaths.Concat(scope.Roots), linked.Token);
                if (Volatile.Read(ref _exitRequested) != 0 || reads.Token.IsCancellationRequested) return null;
#if PURGE_UX_TEST
                if (TestUninstallPlanGate is { } gate) gate(reads.Token).GetAwaiter().GetResult();
#endif
                reads.Token.ThrowIfCancellationRequested();
                var owners = UninstallScanner.ReadProtectionIndex(reads.Token, scope);
                if (owners is null)
                    return UninstallLeftoverRules.PlanCleanup(selected.Select(app => app with { WillUninstall = false }).ToArray(), []);
                bool Safe(string path)
                {
                    reads.Token.ThrowIfCancellationRequested();
                    if (Volatile.Read(ref _exitRequested) != 0) throw new OperationCanceledException();
                    return CanCleanUninstallPath(scope, path);
                }
                // Protect manual-only roots even if the cache scan has not run or a root is still empty.
                var manualRoots = CacheCatalog.Entries.Where(entry => entry.ManualOnly)
                    .Select(entry => new UninstallCacheCandidate(entry.Key, entry.DisplayName,
                        entry.Paths.Select(Environment.ExpandEnvironmentVariables).ToArray(), 0, ManualOnly: true));
                var result = UninstallLeftoverRules.PlanCleanup(selected, owners.Concat(visible).ToArray(),
                    caches.Concat(manualRoots).ToArray(), Safe, Safe);
                reads.Token.ThrowIfCancellationRequested();
                return result.Freeze();
            }, linked.Token);
            return _scopeSession.IsCurrent(context) && Volatile.Read(ref _exitRequested) == 0 ? plan : null;
        }
        catch (OperationCanceledException) { return null; }
    }

#if PURGE_UX_TEST
    internal Func<CancellationToken, Task>? TestUninstallPlanGate { get; set; }
    internal static Func<Task<bool>>? TestUninstallExit { get; set; }
    internal static Func<InstalledAppItem, bool>? TestUninstall { get; set; }
#endif

    private enum UninstallResult { Failed, Removed, Unconfirmed }

    private static async Task<UninstallResult> RunSingleUninstallAsync(InstalledAppItem app, bool preferUnattended)
    {
#if PURGE_UX_TEST
        if (TestUninstallExit is { } exit && !await exit()) return UninstallResult.Unconfirmed;
        if (TestUninstall is { } test) return test(app) ? UninstallResult.Removed : UninstallResult.Failed;
#endif
        var timeout = TimeSpan.FromMinutes(5);
        bool exited;
        try
        {
            var command = UninstallCommand.CreateUnattendedStartInfo(
                app.UninstallString, app.QuietUninstallString, preferUnattended, app.IsWindowsInstaller);
            exited = await UninstallJob.RunAsync(command, timeout);
        }
        catch (Exception ex) when (ex is ArgumentException or System.ComponentModel.Win32Exception)
        {
            if (string.IsNullOrWhiteSpace(app.UninstallString)) return UninstallResult.Failed;
            try { exited = await UninstallJob.RunAsync(UninstallCommand.CreateStartInfo(app.UninstallString), timeout); }
            catch (Exception error) { App.LogCrash("Fallback uninstaller start", error); return UninstallResult.Failed; }
        }
        if (!exited) return UninstallResult.Unconfirmed;

        for (int p = 0; p <= 120; p++)
        {
            if (UninstallLeftoverRules.IsUninstallConfirmed(UninstallScanner.RegistrySubKeyExists(app.Key)))
                return UninstallResult.Removed;
            if (p < 120) await Task.Delay(500);
        }
        return UninstallResult.Unconfirmed;
    }
}
