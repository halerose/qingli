using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public enum AppTab { Overview, AppCaches, DevTools, LargeFiles, OneDrive, Uninstaller, Optimization, Settings, About, DiskMap }
public enum ScanPhase { NotScanned, Scanning, Done, Failed }

public sealed partial class PurgeStore : ObservableObject
{
    public static PurgeStore Shared { get; } = new();
    private DispatcherQueue? _ui;
    private readonly ScopeSession _scopeSession = new();
    private readonly DevSelectionController _devSelection;
    public AppSettings Settings { get; }
    public HistoryLog History { get; }
    public ObservableCollection<DriveVolumeItem> Drives { get; } = new BulkObservableCollection<DriveVolumeItem>();
    public ObservableCollection<CacheItem> CacheItems { get; } = new BulkObservableCollection<CacheItem>();
    public ObservableCollection<DevItem> DevItems { get; } = new BulkObservableCollection<DevItem>();
    public ObservableCollection<LargeFileItem> LargeFileItems { get; } = new BulkObservableCollection<LargeFileItem>();
    public ObservableCollection<InstalledAppItem> InstalledApps { get; } = new BulkObservableCollection<InstalledAppItem>();
    public ObservableCollection<OrphanLeftoverItem> OrphanLeftovers { get; } = new BulkObservableCollection<OrphanLeftoverItem>();
    public ObservableCollection<CliToolItem> CliTools { get; } = new BulkObservableCollection<CliToolItem>();
    public ObservableCollection<EverythingElseFolder> EverythingElseFolders { get; } = new BulkObservableCollection<EverythingElseFolder>();

    [ObservableProperty] public partial AppTab SelectedTab { get; set; } = AppTab.Overview;
    [ObservableProperty] public partial ScanPhase CachePhase { get; set; }
    [ObservableProperty] public partial ScanPhase DevPhase { get; set; }
    [ObservableProperty] public partial ScanPhase LargePhase { get; set; }
    [ObservableProperty] public partial ScanPhase UninstallPhase { get; set; }
    [ObservableProperty] public partial ScanPhase EverythingElsePhase { get; set; }
    [ObservableProperty] public partial DateTime? LastScan { get; set; }
    [ObservableProperty] public partial long DiskTotal { get; set; }
    [ObservableProperty] public partial long DiskFree { get; set; }
    [ObservableProperty] public partial long TrashBytes { get; set; }
    [ObservableProperty] public partial long TrashItemCount { get; set; }
    [ObservableProperty] public partial bool IsCleaning { get; set; }
    [ObservableProperty] public partial string CleaningLabel { get; set; } = "";
    [ObservableProperty] public partial string ScanLabel { get; set; } = "";
    private enum ScanNotice { None, Stopped, Incomplete }
    private ScanNotice _scanNotice;
    public string ScanError => _scanNotice switch
    {
        ScanNotice.Stopped => Loc.T("Analyse arrêtée. Actualisez pour continuer.", "Scan stopped. Refresh to continue."),
        ScanNotice.Incomplete => Loc.T("Analyse incomplète. Actualisez pour réessayer.", "Incomplete scan. Refresh to try again."),
        _ => "",
    };

    private void SetScanNotice(ScanNotice notice)
    {
        _scanNotice = notice;
        OnPropertyChanged(nameof(ScanError));
    }

    private PurgeStore()
    {
        _devSelection = new DevSelectionController(NotifyDevSelection);
        _filteredDev = new DevFilteredList<DevItem>(NotifyDevSelection);
        CacheItems.CollectionChanged += (_, _) => _safeEstimate = null;
        DevItems.CollectionChanged += (_, _) => _safeEstimate = null;
        Settings = AppData.Load<AppSettings>("settings.json");
        History = AppData.Load<HistoryLog>("history.json");
        Settings.ExcludedPaths ??= [];
        Settings.CustomProjectRoots ??= [];
        Settings.SelectedDrive = string.IsNullOrWhiteSpace(Settings.SelectedDrive)
            || Settings.SelectedDrive.Equals(DriveVolumeItem.AllDrivesKey, StringComparison.OrdinalIgnoreCase)
            ? DriveVolumeItem.AllDrivesKey
            : (PathScope.Normalize(Settings.SelectedDrive) is { } selected ? (Path.GetPathRoot(selected) ?? DriveVolumeItem.AllDrivesKey) : DriveVolumeItem.AllDrivesKey);
        History.Entries ??= [];
        Loc.SetLanguage(Settings.Language);
        RefreshDisk();
        _scopeSession.Change(Settings.SelectedDrive, CreateScope());
        ActivateCleanScope(Settings.SelectedDrive);
        LoadScanCache();
    }

    private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _pendingUi = new();

    public void Attach(DispatcherQueue queue)
    {
        _ui = queue;
        while (_pendingUi.TryDequeue(out var action))
        {
            _ui.TryEnqueue(() => action());
        }
    }

    private void OnUi(Action action)
    {
        if (_ui != null)
        {
            if (_ui.HasThreadAccess) action();
            else _ui.TryEnqueue(() => action());
        }
        else
        {
            if (!Thread.CurrentThread.IsThreadPoolThread && !Thread.CurrentThread.IsBackground)
                action();
            else
                _pendingUi.Enqueue(action);
        }
    }

    public long DiskUsed => Math.Max(0, DiskTotal - DiskFree);
    public long CacheBytes => CacheItems.Sum(i => i.Bytes);
    public long DevBytes => DevItems.Sum(i => i.Bytes);
    public long LargeFileBytes => LargeFileItems.Sum(i => i.Bytes);
    public long InstalledAppBytes => InstalledApps.Sum(i => i.TotalBytes);
    public long LeftoverBytes => OrphanLeftovers.Sum(i => i.Bytes) + CliTools.Sum(i => i.Bytes);
    public long TotalReclaimableBytes => CacheBytes + DevBytes + LargeFileBytes + LeftoverBytes;
    private EdgeActivity _estimatedEdgeActivity = EdgeActivity.Unknown;
    private CleanupEstimateResult? _safeEstimate;
    private int _safeEstimateCacheCount, _safeEstimateDevCount;
    private EdgeIdleState CurrentEdgeIdleState => _estimatedEdgeActivity switch
    {
        EdgeActivity.Idle => EdgeIdleState.Idle,
        EdgeActivity.Running => EdgeIdleState.Running,
        _ => EdgeIdleState.Unknown,
    };

    internal static PermanentSection ToPermanentSection(DevSectionKind section) => section switch
    {
        DevSectionKind.GlobalCache => PermanentSection.DevGlobalCache,
        DevSectionKind.ProjectArtifact => PermanentSection.DevProjectArtifact,
        DevSectionKind.AndroidAvd => PermanentSection.DevAndroidAvd,
        _ => PermanentSection.DevOrphanWorktree,
    };

    private bool IsSafeCacheEstimateCandidate(CacheItem item) =>
        PermanentCleanPlanner.IsCacheEntryCandidate(item.Entry, CurrentEdgeIdleState, out _);

    private bool IsSafeDevEstimateCandidate(DevItem item) =>
        item.IsInAutomaticCleanup
        && PermanentCleanPlanner.IsDevEntryCandidate(item.Id, item.Level, ToPermanentSection(item.Section), out _);

    private PermanentIntent SafeEstimateIntent() => new(
        CleanupOrigin.InteractiveCleanHome, CleanupMode.Safe, ModeRevision, CreateScope(),
        PermanentPolicy.CategoryVersion, CurrentEdgeIdleState);

    private CleanupEstimateResult SafeEstimate
    {
        get
        {
            if (_safeEstimate is { } cached) return cached;
            CleanupEstimateResult result;
            if (Mode == CleanupMode.Safe)
            {
                var intent = SafeEstimateIntent();
                var eligibleCaches = CacheItems.Where(IsSafeCacheEstimateCandidate).ToArray();
                var eligibleDev = DevItems.Where(IsSafeDevEstimateCandidate).ToArray();
                if (eligibleCaches.Any(item => item.CleanupTargets is null)
                    || eligibleDev.Any(item => item.CleanupTargets is null))
                {
                    result = default;
                    _safeEstimateCacheCount = 0;
                    _safeEstimateDevCount = 0;
                }
                else
                {
                    var cacheTargets = new List<CleanupTargetSize>();
                    int cacheCount = 0;
                    foreach (var item in eligibleCaches)
                    {
                        bool counted = false;
                        foreach (var target in item.CleanupTargets!)
                        {
                            if (!PermanentCleanPlanner.TryEvaluateCacheTarget(
                                    item.Entry, target.Path, intent, out _, out _)) continue;
                            cacheTargets.Add(target);
                            counted = true;
                        }
                        if (counted) cacheCount++;
                    }
                    var devTargets = new List<CleanupTargetSize>();
                    int devCount = 0;
                    foreach (var item in eligibleDev)
                    {
                        var section = ToPermanentSection(item.Section);
                        bool counted = false;
                        foreach (var target in item.CleanupTargets!)
                        {
                            if (!PermanentCleanPlanner.TryEvaluateDevTarget(
                                    item.Id, item.Level, section, target.Path, intent, out _, out _)) continue;
                            devTargets.Add(target);
                            counted = true;
                        }
                        if (counted) devCount++;
                    }
                    result = CleanupEstimate.Calculate(cacheTargets, devTargets);
                    _safeEstimateCacheCount = cacheCount;
                    _safeEstimateDevCount = devCount;
                }
            }
            else
            {
                var caches = CacheItems.Where(IsInAutomaticCleanupEstimate).ToArray();
                var dev = DevItems.Where(item => item.IsInAutomaticCleanup).ToArray();
                result = caches.Any(item => item.CleanupTargets is null) || dev.Any(item => item.CleanupTargets is null)
                    ? default : CleanupEstimate.Calculate(caches.SelectMany(item => item.CleanupTargets!),
                        dev.SelectMany(item => item.CleanupTargets!));
                _safeEstimateCacheCount = caches.Length;
                _safeEstimateDevCount = dev.Length;
            }
            _safeEstimate = result;
            return result;
        }
    }
    internal bool SafeEstimateAvailable => SafeEstimate.Available;
    internal long SafeCacheBytes => CanViewCleanCategory(CleanCategory.AppCaches) ? SafeEstimate.CacheBytes : 0;
    internal long SafeDevBytes => CanViewCleanCategory(CleanCategory.DevTools) ? SafeEstimate.DevBytes : 0;
    public long SafeBytes => SafeCacheBytes + SafeDevBytes;
    internal int SafeCacheItemEstimateCount { get { _ = SafeEstimate; return _safeEstimateCacheCount; } }
    internal int SafeDevItemEstimateCount { get { _ = SafeEstimate; return _safeEstimateDevCount; } }
    public int SafeCount => Mode == CleanupMode.Safe
        ? (CanViewCleanCategory(CleanCategory.AppCaches) ? SafeCacheItemEstimateCount : 0)
          + (CanViewCleanCategory(CleanCategory.DevTools) ? SafeDevItemEstimateCount : 0)
        : (CanViewCleanCategory(CleanCategory.AppCaches) ? CacheItems.Count(IsInAutomaticCleanupEstimate) : 0)
          + (CanViewCleanCategory(CleanCategory.DevTools) ? DevItems.Count(i => i.IsInAutomaticCleanup) : 0);
    internal bool HasAutomaticCleanupCandidates => CanAutoCleanSafeItems
        && (Mode == CleanupMode.Safe
            ? SafeCacheItemEstimateCount > 0 || SafeDevItemEstimateCount > 0
            : CacheItems.Any(i => AutomaticCleanupPolicy.Includes(i.Entry))
              || DevItems.Any(i => i.IsInAutomaticCleanup));

    private bool IsInAutomaticCleanupEstimate(CacheItem item) => AutomaticCleanupPolicy.Includes(item.Entry)
        && (!AutomaticCleanupPolicy.IsEdge(item.Entry) || _estimatedEdgeActivity == EdgeActivity.Idle);

    internal void RefreshAutomaticCleanupEstimate()
    {
        var edgeActivity = CacheItems.Any(i => AutomaticCleanupPolicy.IsEdge(i.Entry) && AutomaticCleanupPolicy.Includes(i.Entry))
            ? AutomaticCleanupPolicy.CheckEdgeActivity() : EdgeActivity.Idle;
        if (_estimatedEdgeActivity != edgeActivity)
        {
            _estimatedEdgeActivity = edgeActivity;
            _safeEstimate = null;
            OnPropertyChanged(nameof(SafeBytes));
            OnPropertyChanged(nameof(SafeCount));
            OnPropertyChanged(nameof(HasAutomaticCleanupCandidates));
        }
        RefreshModeRestrictions();
    }
    public bool IsScanning => new[] { CachePhase, DevPhase, LargePhase, OneDrivePhase, UninstallPhase, OptimizationPhase, EverythingElsePhase }
        .Contains(ScanPhase.Scanning);
    public string LastScanText => IsScanning ? Loc.T("Analyse en cours…", "Scanning…")
        : LastScan == null ? Loc.T("Pas encore analysé", "Not scanned yet")
        : Loc.T("Analysé ", "Scanned ") + RelativeDate.Format(LastScan.Value);

    private bool AllScanPhasesDone => CachePhase == ScanPhase.Done && DevPhase == ScanPhase.Done
        && LargePhase == ScanPhase.Done && OneDrivePhase == ScanPhase.Done
        && UninstallPhase == ScanPhase.Done && OptimizationPhase == ScanPhase.Done
        && EverythingElsePhase == ScanPhase.Done;

    public bool IsCacheFresh(TimeSpan? maxAge = null)
    {
        if (IsScanning) return false;
        var age = maxAge ?? TimeSpan.FromHours(24);
        return LastScan.HasValue && (DateTime.Now - LastScan.Value) < age && HasActiveDrives && AllScanPhasesDone;
    }

#if PURGE_UX_TEST
    internal bool TestWouldAutoScan => !IsScanning && !IsCleaning && HasActiveDrives && !IsCacheFresh();
#endif

    public async Task ScanEverythingAsync(bool force = true)
    {
        if (IsScanning || IsCleaning || !HasActiveDrives) return;
        if (!force && IsCacheFresh()) return;
        EnsureScanContext();
        var context = _scopeSession.Current;
        (Func<ScanPhase> Phase, Func<Task> Scan)[] scans =
        [
            (() => CachePhase, ScanAppCachesAsync), (() => DevPhase, ScanDevToolsAsync),
            (() => LargePhase, ScanLargeFilesAsync), (() => OneDrivePhase, ScanOneDriveAsync),
            (() => UninstallPhase, ScanUninstallerAsync), (() => OptimizationPhase, ScanOptimizationAsync),
            (() => EverythingElsePhase, ScanEverythingElseAsync)
        ];
        foreach (var scan in scans)
        {
            if (!_scopeSession.IsCurrent(context)) return;
            if (force || scan.Phase() != ScanPhase.Done) await scan.Scan();
        }
    }

    private async Task RunScanAsync<T>(string label, CleanCategory category, Action<ScanPhase> phase,
        Func<ScanContext, ScanVersionStamp, Task<T>> scan, Action<T> apply, bool saveScanCache = true)
    {
        if (IsScanning || IsCleaning || !HasActiveDrives) return;
        EnsureScanContext();
        var context = _scopeSession.Current;
        var stamp = BeginCleanScan(context.Key, category);
        SetScanNotice(ScanNotice.None);
        ScanLabel = label;
        phase(ScanPhase.Scanning);
        NotifyScanState();
        ScanPhase finalPhase = ScanPhase.NotScanned;
        try
        {
            var result = await scan(context, stamp);
            context.Token.ThrowIfCancellationRequested();
            OnUi(() => { if (_scopeSession.IsCurrent(context) && IsCurrentCleanScan(stamp)) apply(result); });
            finalPhase = ScanPhase.Done;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.LogCrash($"Scan: {label}", ex);
            finalPhase = ScanPhase.Failed;
        }
        finally
        {
            OnUi(() =>
            {
                if (!_scopeSession.IsCurrent(context) || !IsCurrentCleanScan(stamp)) return;
                PublishCleanScan(stamp, finalPhase == ScanPhase.Done,
                    finalPhase == ScanPhase.Done && IsCleanableCategory(category));
                phase(finalPhase);
                ScanLabel = "";
                if (finalPhase == ScanPhase.Done)
                {
                    LastScan = DateTime.Now;
                    SaveScopeSnapshot();
                    if (saveScanCache) SaveScanCache();
                }
                if (finalPhase == ScanPhase.Failed)
                {
                    ClearCategoryResults(category);
                    SetScanNotice(ScanNotice.Incomplete);
                }
                RefreshAllFilteredViews();
                NotifyTotals();
                NotifyScanState();
            });
        }
    }

    private void ClearCategoryResults(CleanCategory category)
    {
        switch (category)
        {
            case CleanCategory.AppCaches: CacheItems.Clear(); break;
            case CleanCategory.DevTools:
                _devSelection.Clear();
                DevItems.Clear();
                break;
            case CleanCategory.LargeFiles: LargeFileItems.Clear(); break;
            case CleanCategory.OneDrive: OneDriveItems.Clear(); break;
            case CleanCategory.Uninstaller:
                InstalledApps.Clear();
                OrphanLeftovers.Clear();
                CliTools.Clear();
                break;
            case CleanCategory.EverythingElse: EverythingElseFolders.Clear(); break;
        }
    }

    private Action<T> StreamLive<T>(ObservableCollection<T> collection, ScanContext context, ScanVersionStamp stamp, Action<T>? attach = null)
    {
        long lastTick = 0;
        var buffer = new List<T>();
        return item =>
        {
            List<T>? batch = null;
            lock (buffer)
            {
                buffer.Add(item);
                long now = Environment.TickCount64;
                if (now - lastTick >= 220)
                {
                    lastTick = now;
                    batch = [..buffer];
                    buffer.Clear();
                }
            }
            if (batch is null) return;
            OnUi(() =>
            {
                if (!_scopeSession.IsCurrent(context) || !IsCurrentCleanScan(stamp)) return;
                foreach (var entry in batch)
                {
                    attach?.Invoke(entry);
                    collection.Add(entry);
                }
                RefreshAllFilteredViews();
                NotifyTotals();
            });
        };
    }

    private void ClearForScan(ScanContext context, ScanVersionStamp stamp, Action clear) =>
        OnUi(() =>
        {
            if (!_scopeSession.IsCurrent(context) || !IsCurrentCleanScan(stamp)) return;
            clear();
        });

    public Task ScanAppCachesAsync() => ScanAppCachesAsync(saveScanCache: true);

    private Task ScanAppCachesAsync(bool saveScanCache) => RunScanAsync(Loc.T("Caches d'apps", "App Caches"), CleanCategory.AppCaches, p => CachePhase = p,
        (c, stamp) => { ClearForScan(c, stamp, CacheItems.Clear); return CacheScanner.ScanAsync(StreamLive(CacheItems, c, stamp, item => { item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(CacheItem.IsSelected)) NotifySelection(); }; ApplyCacheModeRestriction(item); }), c.Scope.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase), c.Token, c.Scope.Roots); },
        items =>
        {
            Replace(CacheItems, items, item => item.PropertyChanged += (_, e) =>
            { if (e.PropertyName == nameof(CacheItem.IsSelected)) NotifySelection(); });
            RefreshAutomaticCleanupEstimate();
        }, saveScanCache);

    public Task ScanDevToolsAsync() => RunScanAsync(Loc.T("Outils de dev", "Dev Tools"), CleanCategory.DevTools, p => DevPhase = p,
        (c, stamp) =>
        {
            ClearForScan(c, stamp, () => _filteredDev.ClearForScan(DevItems, _devSelection));
            return DevScanner.ScanAsync(StreamLive(DevItems, c, stamp, item => { _devSelection.Attach(item); ApplyDevModeRestriction(item); }),
                c.Scope.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase), Settings.StaleProjectDays,
                Settings.CustomProjectRoots.ToArray(), c.Scope.Roots, c.Token);
        },
        items =>
        {
            var snapshot = items.ToArray();
            _devSelection.Synchronize(snapshot);
            Replace(DevItems, snapshot);
            RefreshAutomaticCleanupEstimate();
        });

    public Task ScanLargeFilesAsync() => RunScanAsync(Loc.T("Fichiers volumineux", "Large Files"), CleanCategory.LargeFiles, p => LargePhase = p,
        (c, stamp) => { ClearForScan(c, stamp, LargeFileItems.Clear); return LargeFileScanner.ScanAsync(StreamLive(LargeFileItems, c, stamp, item => item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(LargeFileItem.IsSelected)) NotifyLargeSelection(); }), c.Scope.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase), c.Scope.Roots, c.Token); },
        items => Replace(LargeFileItems, items, item => item.PropertyChanged += (_, e) =>
        { if (e.PropertyName == nameof(LargeFileItem.IsSelected)) NotifyLargeSelection(); }));

    public Task ScanUninstallerAsync() => RunScanAsync(Loc.T("Applications et restes", "Apps and leftovers"), CleanCategory.Uninstaller, p => UninstallPhase = p,
        (c, _) => UninstallScanner.ScanAllAsync(c.Scope.Excluded.ToHashSet(StringComparer.OrdinalIgnoreCase), c.Token, c.Scope.Roots,
            c.Key == DriveVolumeItem.AllDrivesKey),
        result =>
        {
            Replace(InstalledApps, result.Apps, item => item.PropertyChanged += (_, _) => NotifyUninstallSelection());
            Replace(OrphanLeftovers, result.Orphans, item => item.PropertyChanged += (_, _) => NotifyUninstallSelection());
            Replace(CliTools, result.CliTools, item => item.PropertyChanged += (_, _) => NotifyUninstallSelection());
        });

    public Task ScanEverythingElseAsync() => RunScanAsync(Loc.T("Carte des dossiers", "Folder map"), CleanCategory.EverythingElse, p => EverythingElsePhase = p,
        (c, _) => EverythingElseScanner.MeasureAsync(c.Scope, c.Token),
        items => Replace(EverythingElseFolders, items));

    private static void Replace<T>(ObservableCollection<T> collection, IEnumerable<T> items, Action<T>? attach = null)
    {
        var snapshot = items.ToArray();
        foreach (var item in snapshot) attach?.Invoke(item);
        if (collection is BulkObservableCollection<T> bulk) bulk.ReplaceAll(snapshot);
        else { collection.Clear(); foreach (var item in snapshot) collection.Add(item); }
    }

    private void NotifyScanState()
    {
        OnPropertyChanged(nameof(IsScanning));
        OnPropertyChanged(nameof(CanSwitchMode));
        OnPropertyChanged(nameof(LastScanText));
        OnPropertyChanged(nameof(ScopeStatus));
    }
}
