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
    [ObservableProperty] public partial ScanPhase DevGlobalPhase { get; set; }
    [ObservableProperty] public partial ScanPhase DevDeepPhase { get; set; }
    public ScanPhase DevPhase => AggregateDevPhase(DevGlobalPhase, DevDeepPhase);
    private static ScanPhase AggregateDevPhase(ScanPhase global, ScanPhase deep)
    {
        if (global == ScanPhase.Scanning || deep == ScanPhase.Scanning) return ScanPhase.Scanning;
        if (global == ScanPhase.Done && deep == ScanPhase.Done) return ScanPhase.Done;
        if (global == ScanPhase.Failed || deep == ScanPhase.Failed) return ScanPhase.Failed;
        return ScanPhase.NotScanned;
    }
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
        LargeFileItems.CollectionChanged += (_, _) => OnLargeFilesCollectionChanged();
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
    internal long SafeDevBytes => CanViewCleanCategory(CleanCategory.DevGlobalCaches) ? SafeEstimate.DevBytes : 0;
    public long SafeBytes => SafeCacheBytes + SafeDevBytes;
    internal int SafeCacheItemEstimateCount { get { _ = SafeEstimate; return _safeEstimateCacheCount; } }
    internal int SafeDevItemEstimateCount { get { _ = SafeEstimate; return _safeEstimateDevCount; } }
    public int SafeCount => Mode == CleanupMode.Safe
        ? (CanViewCleanCategory(CleanCategory.AppCaches) ? SafeCacheItemEstimateCount : 0)
          + (CanViewCleanCategory(CleanCategory.DevGlobalCaches) ? SafeDevItemEstimateCount : 0)
        : (CanViewCleanCategory(CleanCategory.AppCaches) ? CacheItems.Count(IsInAutomaticCleanupEstimate) : 0)
          + (CanViewCleanCategory(CleanCategory.DevGlobalCaches) ? DevItems.Count(i => i.IsInAutomaticCleanup) : 0);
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
    public bool IsScanning => _scanBatch is not null
        || new[] { CachePhase, DevPhase, LargePhase, OneDrivePhase, UninstallPhase, OptimizationPhase, EverythingElsePhase }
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

    internal event Action? ManualScanCompleted;

    public async Task ScanEverythingAsync(bool force = true, bool announceCompletion = false)
    {
        if (Volatile.Read(ref _homeCleanRequest) != 0) return;
        if (IsCleaning || !HasActiveDrives) return;
        if (!force && IsCacheFresh()) return;
        EnsureScanContext();
        var context = _scopeSession.Current;
        var categories = new List<CleanCategory>();
        if (force || CachePhase != ScanPhase.Done) categories.Add(CleanCategory.AppCaches);
        if (force || DevGlobalPhase != ScanPhase.Done) categories.Add(CleanCategory.DevGlobalCaches);
        if (force || DevDeepPhase != ScanPhase.Done) categories.Add(CleanCategory.DevDeep);
        if (force || LargePhase != ScanPhase.Done) categories.Add(CleanCategory.LargeFiles);
        if (force || OneDrivePhase != ScanPhase.Done) categories.Add(CleanCategory.OneDrive);
        if (force || UninstallPhase != ScanPhase.Done) categories.Add(CleanCategory.Uninstaller);
        if (force || OptimizationPhase != ScanPhase.Done) categories.Add(CleanCategory.Optimization);
        if (force || EverythingElsePhase != ScanPhase.Done) categories.Add(CleanCategory.EverythingElse);
        await StartScanBatchAsync(context, categories, announceCompletion: announceCompletion);
    }

    private void ClearCategoryResults(CleanCategory category)
    {
        switch (category)
        {
            case CleanCategory.AppCaches: CacheItems.Clear(); break;
            case CleanCategory.DevGlobalCaches: ClearDevSectionResults(clearGlobal: true, clearDeep: false); break;
            case CleanCategory.DevDeep: ClearDevSectionResults(clearGlobal: false, clearDeep: true); break;
            case CleanCategory.DevTools: ClearDevSectionResults(clearGlobal: true, clearDeep: true); break;
            case CleanCategory.LargeFiles: LargeFileItems.Clear(); break;
            case CleanCategory.OneDrive: OneDriveItems.Clear(); break;
            case CleanCategory.Uninstaller:
                InstalledApps.Clear();
                OrphanLeftovers.Clear();
                CliTools.Clear();
                break;
            case CleanCategory.EverythingElse: EverythingElseFolders.Clear(); break;
            case CleanCategory.Optimization: ClearStartupItems(); break;
        }
    }

    private Action<T> StreamLive<T>(ObservableCollection<T> collection, ScanSlotRun slot, Action<T>? attach = null)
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
                if (!slot.Running || slot.Batch.IsStopped || !_scopeSession.IsCurrent(slot.Context) || !IsCurrentCleanScan(slot.Stamp)) return;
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

    public Task ScanAppCachesAsync() => ScanAppCachesAsync(saveScanCache: true, allowDuringHomeRequest: false);

    private async Task ScanAppCachesAsync(bool saveScanCache, bool allowDuringHomeRequest)
    {
        if (!allowDuringHomeRequest && Volatile.Read(ref _homeCleanRequest) != 0) return;
        if (IsCleaning || !HasActiveDrives) return;
        EnsureScanContext();
        await StartScanBatchAsync(_scopeSession.Current, [CleanCategory.AppCaches], allowDuringHomeRequest, saveScanCache);
    }

    public async Task ScanDevToolsAsync()
    {
        if (Volatile.Read(ref _homeCleanRequest) != 0) return;
        if (IsCleaning || !HasActiveDrives) return;
        EnsureScanContext();
        await StartScanBatchAsync(_scopeSession.Current, [CleanCategory.DevGlobalCaches, CleanCategory.DevDeep]);
    }

    private Task ScanDevGlobalCachesAsync(bool allowDuringHomeRequest = false, bool saveScanCache = true) =>
        ScanSingleSlotAsync(CleanCategory.DevGlobalCaches, allowDuringHomeRequest, saveScanCache);

    private Task ScanDevDeepAsync(bool allowDuringHomeRequest = false, bool saveScanCache = true) =>
        ScanSingleSlotAsync(CleanCategory.DevDeep, allowDuringHomeRequest, saveScanCache);

    private async Task ScanSingleSlotAsync(CleanCategory category, bool allowDuringHomeRequest = false, bool saveScanCache = true)
    {
        if (!allowDuringHomeRequest && Volatile.Read(ref _homeCleanRequest) != 0) return;
        if (IsCleaning || !HasActiveDrives) return;
        EnsureScanContext();
        await StartScanBatchAsync(_scopeSession.Current, [category], allowDuringHomeRequest, saveScanCache);
    }

    public Task ScanLargeFilesAsync() => ScanSingleSlotAsync(CleanCategory.LargeFiles);

    public Task ScanUninstallerAsync() => ScanSingleSlotAsync(CleanCategory.Uninstaller);

    public Task ScanEverythingElseAsync() => ScanSingleSlotAsync(CleanCategory.EverythingElse);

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
