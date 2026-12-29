using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public enum SafetyFilter { Safe, CheckFirst, ManualOnly }
public enum SortOrder { Largest, Name, DateModified }
public enum DevSectionFilter { All, GlobalCache, AndroidAvd, ProjectArtifact, OrphanWorktree, OnDemand }

public sealed partial class PurgeStore
{
    [ObservableProperty] public partial SafetyFilter CurrentFilter { get; set; } = SafetyFilter.Safe;
    [ObservableProperty] public partial SortOrder CurrentSort { get; set; } = SortOrder.Largest;
    [ObservableProperty] public partial bool? IsAllSelected { get; set; } = false;

    [ObservableProperty] public partial DevSectionFilter DevFilter { get; set; } = DevSectionFilter.GlobalCache;
    [ObservableProperty] public partial SortOrder DevSort { get; set; } = SortOrder.Largest;
    private bool? _isAllDevSelected = false;
    public bool? IsAllDevSelected
    {
        get => _isAllDevSelected;
        private set => _isAllDevSelected = value;
    }

    [ObservableProperty] public partial LargeFileCategory LargeCategory { get; set; } = LargeFileCategory.All;
    [ObservableProperty] public partial long LargeMinBytes { get; set; } = LargeFileScannerThreshold;
    [ObservableProperty] public partial int LargeMinAgeDays { get; set; } = 0;
    [ObservableProperty] public partial string LargeSearchQuery { get; set; } = "";

    [ObservableProperty] public partial UninstallerSubTab UninstallSubTab { get; set; } = UninstallerSubTab.InstalledApps;
    [ObservableProperty] public partial string UninstallSearchQuery { get; set; } = "";
    [ObservableProperty] public partial AppSortOption UninstallSortOption { get; set; } = AppSortOption.Largest;
    [ObservableProperty] public partial bool IsUninstallGridView { get; set; } = true;

    private const long LargeFileScannerThreshold = 5L * 1024 * 1024;

    public ObservableCollection<CacheItem> FilteredCacheItems { get; } = [];
    private readonly DevFilteredList<DevItem> _filteredDev;
    public BulkObservableCollection<DevItem> FilteredDevItems => _filteredDev.Items;
    public BulkObservableCollection<object> FilteredDevRows => _filteredDev.Rows;
    public BulkObservableCollection<LargeFileItem> FilteredLargeFiles { get; } = [];
    public ObservableCollection<InstalledAppItem> FilteredInstalledApps { get; } = [];
    public ObservableCollection<OrphanLeftoverItem> FilteredOrphanLeftovers { get; } = [];
    public ObservableCollection<CliToolItem> FilteredCliTools { get; } = [];
    private readonly Dictionary<LargeFileCategory, int> _largeCategoryCounts = new();

    public int LargeCategoryCount(LargeFileCategory category) =>
        _largeCategoryCounts.TryGetValue(category, out var count) ? count : 0;

    public int AllCount => CacheItems.Count;
    private static long SaturatingCapacityAdd(long left, long right)
    {
        try { return checked(left + right); }
        catch (OverflowException) { return long.MaxValue; }
    }

    private long CleanableCacheBytes(CacheItem item, PermanentIntent? intent) =>
        PermanentCleanPlanner.CacheRowCleanableBytes(item.Entry, item.Paths, item.CleanupTargets,
            item.Bytes, Mode, intent);

    private long CleanableDevBytes(DevItem item, PermanentIntent? intent) =>
        PermanentCleanPlanner.DevRowCleanableBytes(item.Id, item.Level, ToPermanentSection(item.Section),
            item.Paths, item.CleanupTargets, item.Bytes, Mode, intent);

    public int SafeCacheFilterCount
    {
        get
        {
            if (Mode != CleanupMode.Safe)
                return CacheItems.Count(item => MatchesCacheFilter(item, SafetyFilter.Safe));
            var intent = SafeEstimateIntent();
            return CacheItems.Count(item => MatchesCacheFilter(item, SafetyFilter.Safe)
                && CleanableCacheBytes(item, intent) > 0);
        }
    }
    public int CheckFirstCount
    {
        get
        {
            var items = CacheItems.Where(item => MatchesCacheFilter(item, SafetyFilter.CheckFirst));
            if (Mode != CleanupMode.Safe) return items.Count();
            var intent = SafeEstimateIntent();
            return items.Count(i => CleanableCacheBytes(i, intent) > 0);
        }
    }
    public int ManualCleanupCount
    {
        get
        {
            var items = CacheItems.Where(item => MatchesCacheFilter(item, SafetyFilter.ManualOnly));
            if (Mode != CleanupMode.Safe) return items.Count();
            var intent = SafeEstimateIntent();
            return items.Count(i => CleanableCacheBytes(i, intent) > 0);
        }
    }
    public long SafeCacheFilterBytes
    {
        get
        {
            if (Mode != CleanupMode.Safe)
                return CacheItems.Where(item => MatchesCacheFilter(item, SafetyFilter.Safe)).Sum(item => item.Bytes);
            var intent = SafeEstimateIntent();
            long total = 0;
            foreach (var item in CacheItems.Where(item => MatchesCacheFilter(item, SafetyFilter.Safe)))
            {
                var bytes = CleanableCacheBytes(item, intent);
                if (bytes > 0) total = SaturatingCapacityAdd(total, bytes);
            }
            return total;
        }
    }
    public long CheckFirstBytes
    {
        get
        {
            var items = CacheItems.Where(item => MatchesCacheFilter(item, SafetyFilter.CheckFirst));
            if (Mode != CleanupMode.Safe) return items.Sum(item => item.Bytes);
            var intent = SafeEstimateIntent();
            long total = 0;
            foreach (var item in items)
            {
                var bytes = CleanableCacheBytes(item, intent);
                if (bytes > 0) total = SaturatingCapacityAdd(total, bytes);
            }
            return total;
        }
    }
    public long ManualCleanupBytes
    {
        get
        {
            var items = CacheItems.Where(item => MatchesCacheFilter(item, SafetyFilter.ManualOnly));
            if (Mode != CleanupMode.Safe) return items.Sum(item => item.Bytes);
            var intent = SafeEstimateIntent();
            long total = 0;
            foreach (var item in items)
            {
                var bytes = CleanableCacheBytes(item, intent);
                if (bytes > 0) total = SaturatingCapacityAdd(total, bytes);
            }
            return total;
        }
    }
    public int SelectedCount => CacheItems.Count(i => i.IsSelected && i.CanSelect);
    public long SelectedBytes
    {
        get
        {
            if (Mode != CleanupMode.Safe)
                return CacheItems.Where(i => i.IsSelected && i.CanSelect).Sum(i => i.Bytes);
            var intent = SafeEstimateIntent();
            long total = 0;
            foreach (var item in CacheItems.Where(i => i.IsSelected && i.CanSelect))
            {
                var bytes = CleanableCacheBytes(item, intent);
                if (bytes > 0) total = SaturatingCapacityAdd(total, bytes);
            }
            return total;
        }
    }

    public int SelectedDevCount
    {
        get
        {
            var items = FilteredDevItems.Where(i => i.IsSelected && IsDevItemComplete(i));
            if (Mode != CleanupMode.Safe) return items.Count();
            return items.Count(i => i.CanSelect);
        }
    }
    public long SelectedDevBytes
    {
        get
        {
            var items = FilteredDevItems.Where(i => i.IsSelected && IsDevItemComplete(i));
            if (Mode != CleanupMode.Safe) return items.Sum(i => i.Bytes);
            var intent = SafeEstimateIntent();
            long total = 0;
            foreach (var item in items.Where(i => i.CanSelect))
            {
                var bytes = CleanableDevBytes(item, intent);
                if (bytes > 0) total = SaturatingCapacityAdd(total, bytes);
            }
            return total;
        }
    }
    public IReadOnlyList<DevItem> SelectedDevItems =>
        FilteredDevItems.Where(i => i.IsSelected && IsDevItemComplete(i)).ToList();

    public int DevGlobalCacheCount
    {
        get
        {
            var items = DevItems.Where(i => i.Section == DevSectionKind.GlobalCache);
            if (Mode != CleanupMode.Safe) return items.Count();
            var intent = SafeEstimateIntent();
            return items.Count(i => CleanableDevBytes(i, intent) > 0);
        }
    }
    public long DevGlobalCacheBytes
    {
        get
        {
            var items = DevItems.Where(i => i.Section == DevSectionKind.GlobalCache);
            if (Mode != CleanupMode.Safe) return items.Sum(i => i.Bytes);
            var intent = SafeEstimateIntent();
            long total = 0;
            foreach (var item in items)
            {
                var bytes = CleanableDevBytes(item, intent);
                if (bytes > 0) total = SaturatingCapacityAdd(total, bytes);
            }
            return total;
        }
    }
    public int DevProjectArtifactCount
    {
        get
        {
            var items = DevItems.Where(i => i.Section == DevSectionKind.ProjectArtifact);
            if (Mode != CleanupMode.Safe) return items.Count();
            var intent = SafeEstimateIntent();
            return items.Count(i => CleanableDevBytes(i, intent) > 0);
        }
    }
    public long DevProjectArtifactBytes
    {
        get
        {
            var items = DevItems.Where(i => i.Section == DevSectionKind.ProjectArtifact);
            if (Mode != CleanupMode.Safe) return items.Sum(i => i.Bytes);
            var intent = SafeEstimateIntent();
            long total = 0;
            foreach (var item in items)
            {
                var bytes = CleanableDevBytes(item, intent);
                if (bytes > 0) total = SaturatingCapacityAdd(total, bytes);
            }
            return total;
        }
    }
    public int DevOnDemandCount
    {
        get
        {
            var items = DevItems.Where(i => i.Section is DevSectionKind.AndroidAvd or DevSectionKind.OrphanWorktree);
            if (Mode != CleanupMode.Safe) return items.Count();
            var intent = SafeEstimateIntent();
            return items.Count(i => CleanableDevBytes(i, intent) > 0);
        }
    }
    public long DevOnDemandBytes
    {
        get
        {
            var items = DevItems.Where(i => i.Section is DevSectionKind.AndroidAvd or DevSectionKind.OrphanWorktree);
            if (Mode != CleanupMode.Safe) return items.Sum(i => i.Bytes);
            var intent = SafeEstimateIntent();
            long total = 0;
            foreach (var item in items)
            {
                var bytes = CleanableDevBytes(item, intent);
                if (bytes > 0) total = SaturatingCapacityAdd(total, bytes);
            }
            return total;
        }
    }

    public int SelectedLargeCount => LargeFileItems.Count(i => i.IsSelected);
    public long SelectedLargeBytes => LargeFileItems.Where(i => i.IsSelected).Sum(i => i.Bytes);

    public int SelectedUninstallCount => UninstallSubTab switch
    {
        UninstallerSubTab.InstalledApps => InstalledApps.Count(i => i.IsSelected),
        UninstallerSubTab.Leftovers => OrphanLeftovers.Count(i => i.IsSelected),
        _ => CliTools.Count(i => i.IsSelected),
    };

    public long SelectedUninstallBytes => UninstallSubTab switch
    {
        UninstallerSubTab.InstalledApps => InstalledApps.Where(i => i.IsSelected)
            .Sum(i => i.TotalBytes),
        UninstallerSubTab.Leftovers => OrphanLeftovers.Where(i => i.IsSelected).Sum(i => i.Bytes),
        _ => CliTools.Where(i => i.IsSelected).Sum(i => i.Bytes),
    };

    public string CacheSubtitle => !CanViewCleanCategory(CleanCategory.AppCaches) || CacheItems.Count == 0
        ? CategoryStatusText(CleanCategory.AppCaches)
        : Mode == CleanupMode.Safe
            ? Loc.T($"{CacheItems.Count} éléments · {ByteFormatter.Format(CacheBytes)} analysés au total",
                $"{CacheItems.Count} items · {ByteFormatter.Format(CacheBytes)} scanned total",
                $"{CacheItems.Count} 项 · 扫描总量 {ByteFormatter.Format(CacheBytes)}")
            : Loc.T($"{CacheItems.Count} éléments · {ByteFormatter.Format(CacheBytes)} détectés",
                $"{CacheItems.Count} items · {ByteFormatter.Format(CacheBytes)} scanned",
                $"{CacheItems.Count} 项 · 扫描到 {ByteFormatter.Format(CacheBytes)}");

    public string DevSubtitle => !CanViewCleanCategory(CleanCategory.DevTools) || DevItems.Count == 0
        ? CategoryStatusText(CleanCategory.DevTools)
        : Mode == CleanupMode.Safe
            ? Loc.T($"{DevItems.Count} éléments · {ByteFormatter.Format(DevBytes)} analysés au total",
                $"{DevItems.Count} items · {ByteFormatter.Format(DevBytes)} scanned total",
                $"{DevItems.Count} 项 · 扫描总量 {ByteFormatter.Format(DevBytes)}")
            : Loc.Format($"{DevItems.Count} éléments · {ByteFormatter.Format(DevBytes)} récupérables",
                $"{DevItems.Count} items · {ByteFormatter.Format(DevBytes)} reclaimable");

    public string DevGlobalSubtitle
    {
        get
        {
            var items = DevItems.Where(i => i.Section == DevSectionKind.GlobalCache).ToList();
            var bytes = items.Sum(i => i.Bytes);
            return !CanViewCleanCategory(CleanCategory.DevGlobalCaches) || items.Count == 0
                ? CategoryStatusText(CleanCategory.DevGlobalCaches)
                : Mode == CleanupMode.Safe
                    ? Loc.T($"{items.Count} éléments · {ByteFormatter.Format(bytes)} analysés au total",
                        $"{items.Count} items · {ByteFormatter.Format(bytes)} scanned total",
                        $"{items.Count} 项 · 扫描总量 {ByteFormatter.Format(bytes)}")
                    : Loc.Format($"{items.Count} éléments · {ByteFormatter.Format(bytes)} récupérables",
                        $"{items.Count} items · {ByteFormatter.Format(bytes)} reclaimable");
        }
    }

    public bool IsDevGlobalComplete => CanViewCleanCategory(CleanCategory.DevGlobalCaches);
    public bool IsDevDeepComplete => CanViewCleanCategory(CleanCategory.DevDeep);
    public bool IsDevFilterComplete => DevFilter switch
    {
        DevSectionFilter.GlobalCache => IsDevGlobalComplete,
        DevSectionFilter.ProjectArtifact => IsDevDeepComplete,
        DevSectionFilter.OnDemand or DevSectionFilter.AndroidAvd or DevSectionFilter.OrphanWorktree => IsDevDeepComplete,
        _ => IsDevGlobalComplete && IsDevDeepComplete,
    };
    private bool IsDevItemComplete(DevItem item)
    {
        if (IsDevSectionComplete(item.Section)) return true;
        bool global = item.Section == DevSectionKind.GlobalCache;
        return item.Paths.Count > 0 && TryGetCompletedScanVector(CurrentScanContext.Key,
                VolumeIoGate.Shared.ResolveMany(item.Paths).Select(volume => volume.Key),
                [global ? CleanCategory.DevGlobalCaches : CleanCategory.DevDeep], out _);
    }

    public bool IsDevSectionComplete(DevSectionKind section) =>
        section == DevSectionKind.GlobalCache ? IsDevGlobalComplete : IsDevDeepComplete;
    public string DevSectionStatusText(DevSectionKind section) =>
        ScanStatusText(section == DevSectionKind.GlobalCache ? DevGlobalPhase : DevDeepPhase);
    public string DevFilterStatusText(DevSectionFilter filter) => filter switch
    {
        DevSectionFilter.GlobalCache => DevSectionStatusText(DevSectionKind.GlobalCache),
        DevSectionFilter.ProjectArtifact => DevSectionStatusText(DevSectionKind.ProjectArtifact),
        DevSectionFilter.OnDemand or DevSectionFilter.AndroidAvd or DevSectionFilter.OrphanWorktree =>
            DevSectionStatusText(DevSectionKind.AndroidAvd),
        _ => ScanStatusText(DevPhase),
    };

    public string LargeSubtitle => !CanViewCleanCategory(CleanCategory.LargeFiles) || LargeFileItems.Count == 0
        ? CategoryStatusText(CleanCategory.LargeFiles)
        : Loc.Format($"{LargeFileItems.Count} fichiers · {ByteFormatter.Format(LargeFileBytes)} au total",
                $"{LargeFileItems.Count} files · {ByteFormatter.Format(LargeFileBytes)} total");

    public string UninstallSubtitle => !CanViewCleanCategory(CleanCategory.Uninstaller)
        || (InstalledApps.Count + OrphanLeftovers.Count + CliTools.Count) == 0
        ? CategoryStatusText(CleanCategory.Uninstaller)
        : Loc.Format($"{InstalledApps.Count} apps · {OrphanLeftovers.Count} restes possibles · {CliTools.Count} outils CLI",
                $"{InstalledApps.Count} apps · {OrphanLeftovers.Count} possible leftovers · {CliTools.Count} CLI tools");

    internal string CategoryStatusText(CleanCategory category) => ScanStatusText(CategoryPhase(category));

    private ScanPhase CategoryPhase(CleanCategory category) => category switch
    {
        CleanCategory.AppCaches => CachePhase,
        CleanCategory.DevTools => DevPhase,
        CleanCategory.DevGlobalCaches => DevGlobalPhase,
        CleanCategory.DevDeep => DevDeepPhase,
        CleanCategory.LargeFiles => LargePhase,
        CleanCategory.OneDrive => OneDrivePhase,
        CleanCategory.Uninstaller => UninstallPhase,
        CleanCategory.Optimization => OptimizationPhase,
        _ => EverythingElsePhase,
    };

    private string ScanStatusText(ScanPhase phase) =>
        phase == ScanPhase.NotScanned && _scanNotice != ScanNotice.None && !string.IsNullOrEmpty(ScanError)
            ? ScanError
            : EmptyScanText(phase);

    private static string EmptyScanText(ScanPhase phase) => phase switch
    {
        ScanPhase.Scanning => Loc.T("Analyse de ce périmètre en cours…", "Scanning this scope…"),
        ScanPhase.Done => Loc.T("Aucun élément détecté sur ce périmètre", "No items found in this scope"),
        ScanPhase.Failed => Loc.T("Analyse incomplète — actualisez pour réessayer", "Incomplete scan — refresh to retry"),
        _ => Loc.T("Pas encore analysé sur ce périmètre", "This scope has not been scanned yet")
    };

    public string SelectedSummaryText => Mode == CleanupMode.Safe
        ? FormatSelectedPermanent(SelectedCount, SelectedBytes)
        : FormatSelected(SelectedCount, SelectedBytes);
    public string SelectedDevSummaryText => Mode == CleanupMode.Safe
        ? FormatSelectedPermanent(SelectedDevCount, SelectedDevBytes)
        : FormatSelected(SelectedDevCount, SelectedDevBytes);
    public string SelectedLargeSummaryText => FormatSelected(SelectedLargeCount, SelectedLargeBytes);
    public string SelectedUninstallSummaryText => FormatSelected(SelectedUninstallCount, SelectedUninstallBytes);

    private static string FormatSelected(int count, long bytes) => count == 0
        ? Loc.T("Aucun élément sélectionné", "No items selected")
        : Loc.Format($"{count} sélectionné{(count > 1 ? "s" : "")} ({ByteFormatter.Format(bytes)})",
                $"{count} selected ({ByteFormatter.Format(bytes)})");

    private static string FormatSelectedPermanent(int count, long bytes) => count == 0
        ? Loc.T("Aucun élément sélectionné", "No items selected", "未选择任何项目")
        : Loc.T($"{count} sélectionné{(count > 1 ? "s" : "")} · {ByteFormatter.Format(bytes)} supprimables définitivement",
            $"{count} selected · {ByteFormatter.Format(bytes)} permanently deletable",
            $"{count} 项已选 · 可永久删除 {ByteFormatter.Format(bytes)}");

    public void SetFilter(SafetyFilter filter)
    {
        if (Mode == CleanupMode.Safe && filter == SafetyFilter.CheckFirst) return;
        CurrentFilter = filter;
        ApplyFilter();
    }
    public void SetSort(SortOrder sort) { CurrentSort = sort; ApplyFilter(); }

    private static bool MatchesCacheFilter(CacheItem item, SafetyFilter filter) => filter switch
    {
        SafetyFilter.Safe => CacheLayerPolicy.Matches(item.Entry, CacheLayer.Safe),
        SafetyFilter.CheckFirst => CacheLayerPolicy.Matches(item.Entry, CacheLayer.CheckFirst),
        _ => CacheLayerPolicy.Matches(item.Entry, CacheLayer.ManualOnly),
    };

    public void ApplyFilter()
    {
        if (Mode == CleanupMode.Safe && CurrentFilter == SafetyFilter.CheckFirst)
            CurrentFilter = SafetyFilter.Safe;
        var items = CacheItems.Where(item => MatchesCacheFilter(item, CurrentFilter));
        items = CurrentSort switch
        {
            SortOrder.Name => items.OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase),
            SortOrder.DateModified => items.OrderByDescending(i => i.LastModified),
            _ => items.OrderByDescending(i => i.Bytes)
        };
        FilteredCacheItems.Clear();
        foreach (var item in items) FilteredCacheItems.Add(item);
        UpdateSelectAllState();
        NotifySelection();
    }

    public void ApplyDevFilter()
    {
        var items = DevFilter switch
        {
            DevSectionFilter.GlobalCache => DevItems.Where(i => i.Section == DevSectionKind.GlobalCache),
            DevSectionFilter.AndroidAvd => DevItems.Where(i => i.Section == DevSectionKind.AndroidAvd),
            DevSectionFilter.ProjectArtifact => DevItems.Where(i => i.Section == DevSectionKind.ProjectArtifact),
            DevSectionFilter.OrphanWorktree => DevItems.Where(i => i.Section == DevSectionKind.OrphanWorktree),
            DevSectionFilter.OnDemand => DevItems.Where(i => i.Section is DevSectionKind.AndroidAvd or DevSectionKind.OrphanWorktree),
            _ => DevItems
        };
        items = DevSort switch
        {
            SortOrder.Name => items.OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase),
            SortOrder.DateModified => items.OrderByDescending(i => i.LastModified),
            _ => items.OrderByDescending(i => i.Bytes)
        };
        _filteredDev.Replace(items.ToList(), GroupsForDevFilter(DevFilter));
    }

    private static IReadOnlyList<DevGroup> GroupsForDevFilter(DevSectionFilter filter) => filter switch
    {
        DevSectionFilter.GlobalCache => DevGroupInfo.GlobalCacheGroups,
        DevSectionFilter.ProjectArtifact => DevGroupInfo.ProjectGroups,
        DevSectionFilter.OnDemand or DevSectionFilter.AndroidAvd or DevSectionFilter.OrphanWorktree => DevGroupInfo.OnDemandGroups,
        _ => DevGroupInfo.AllGroups
    };

    public void ApplyLargeFilter()
    {
        var published = LargePhase == ScanPhase.Done ? null : _volumeLargeResults
            .Where(pair => TryGetCompletedScanVector(CurrentScanContext.Key, [pair.Key], [CleanCategory.LargeFiles], out _))
            .SelectMany(pair => pair.Value).ToHashSet();
        var baseItems = LargeBaseFilteredItems()
            .Where(item => LargePhase == ScanPhase.Done || published?.Contains(item) == true).ToList();
        _largeCategoryCounts.Clear();
        _largeCategoryCounts[LargeFileCategory.All] = baseItems.Count;
        _largeCategoryCounts[LargeFileCategory.Duplicate] = baseItems.Count(i => i.IsDuplicate);
        _largeCategoryCounts[LargeFileCategory.OneDrive] = baseItems.Count(i => i.IsOneDriveSynced);
        foreach (var category in Enum.GetValues<LargeFileCategory>())
        {
            if (category is LargeFileCategory.All or LargeFileCategory.Duplicate or LargeFileCategory.OneDrive) continue;
            _largeCategoryCounts[category] = baseItems.Count(i => i.Category == category);
        }

        var items = LargeCategory switch
        {
            LargeFileCategory.All => baseItems,
            LargeFileCategory.Duplicate => baseItems.Where(i => i.IsDuplicate),
            LargeFileCategory.OneDrive => baseItems.Where(i => i.IsOneDriveSynced),
            _ => baseItems.Where(i => i.Category == LargeCategory)
        };
        FilteredLargeFiles.ReplaceAll(items.OrderByDescending(i => i.Bytes));
        NotifyLargeSelection();
    }

    private IEnumerable<LargeFileItem> LargeBaseFilteredItems()
    {
        var cutoff = LargeMinAgeDays <= 0 ? DateTime.MaxValue : DateTime.Now.AddDays(-LargeMinAgeDays);
        var q = LargeSearchQuery.Trim();
        var items = LargeFileItems.Where(i => i.Bytes >= LargeMinBytes && (LargeMinAgeDays <= 0 || i.LastModified <= cutoff));
        if (!string.IsNullOrEmpty(q))
            items = items.Where(i => i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || i.FolderDisplay.Contains(q, StringComparison.OrdinalIgnoreCase));
        return items;
    }

    public void KeepOneOfEachDuplicate()
    {
        foreach (var item in LargeFileItems.Where(i => i.IsDuplicate))
            item.IsSelected = !item.IsDuplicateKeeper;
        NotifyLargeSelection();
    }

    public void ApplyUninstallFilter()
    {
        var q = UninstallSearchQuery.Trim();
        var apps = InstalledApps.Where(a => string.IsNullOrEmpty(q) || a.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase));
        apps = UninstallSortOption switch
        {
            AppSortOption.Smallest => apps.OrderBy(a => a.TotalBytes),
            AppSortOption.NameAZ => apps.OrderBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            _ => apps.OrderByDescending(a => a.TotalBytes)
        };
        FilteredInstalledApps.Clear();
        foreach (var a in apps) FilteredInstalledApps.Add(a);

        FilteredOrphanLeftovers.Clear();
        foreach (var o in OrphanLeftovers.Where(o => string.IsNullOrEmpty(q) || o.FolderName.Contains(q, StringComparison.OrdinalIgnoreCase)))
            FilteredOrphanLeftovers.Add(o);

        FilteredCliTools.Clear();
        foreach (var c in CliTools.Where(c => string.IsNullOrEmpty(q) || c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)))
            FilteredCliTools.Add(c);

        NotifyUninstallSelection();
    }

    public void SelectAll(bool select)
    {
        foreach (var item in FilteredCacheItems)
            item.IsSelected = select && item.CanSelect;
        UpdateSelectAllState();
        NotifySelection();
    }

    public void SelectAllDev(bool select)
    {
        if (!IsDevFilterComplete) return;
        _devSelection.SelectAll(FilteredDevItems, select);
    }

    public void NotifySelection()
    {
        EnsureSelectionFingerprint();
        if (_refreshingRestrictions) return;
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedBytes));
        OnPropertyChanged(nameof(SelectedSummaryText));
        UpdateSelectAllState();
    }

    public void NotifyDevSelection()
    {
        if (_refreshingRestrictions) return;
        UpdateDevSelectAllState();
        EnsureSelectionFingerprint();
        OnPropertyChanged(string.Empty);
    }

    public void NotifyLargeSelection()
    {
        EnsureSelectionFingerprint();
        OnPropertyChanged(string.Empty);
    }

    public void NotifyUninstallSelection()
    {
        EnsureSelectionFingerprint();
        OnPropertyChanged(nameof(SelectedUninstallCount));
        OnPropertyChanged(nameof(SelectedUninstallBytes));
        OnPropertyChanged(nameof(SelectedUninstallSummaryText));
        OnPropertyChanged(nameof(IsAllUninstallSelected));
    }

    private void NotifyTotals()
    {
        OnPropertyChanged(nameof(CacheBytes));
        OnPropertyChanged(nameof(DevBytes));
        OnPropertyChanged(nameof(LargeFileBytes));
        OnPropertyChanged(nameof(InstalledAppBytes));
        OnPropertyChanged(nameof(LeftoverBytes));
        OnPropertyChanged(nameof(TotalReclaimableBytes));
        OnPropertyChanged(nameof(SafeBytes));
        OnPropertyChanged(nameof(SafeCount));
        OnPropertyChanged(nameof(AllCount));
        OnPropertyChanged(nameof(SafeCacheFilterCount));
        OnPropertyChanged(nameof(CheckFirstCount));
        OnPropertyChanged(nameof(ManualCleanupCount));
        OnPropertyChanged(nameof(SafeCacheFilterBytes));
        OnPropertyChanged(nameof(CheckFirstBytes));
        OnPropertyChanged(nameof(ManualCleanupBytes));
        OnPropertyChanged(nameof(HasAutomaticCleanupCandidates));
        OnPropertyChanged(nameof(CacheSubtitle));
        OnPropertyChanged(nameof(DevSubtitle));
        OnPropertyChanged(nameof(DevGlobalCacheCount));
        OnPropertyChanged(nameof(DevGlobalCacheBytes));
        OnPropertyChanged(nameof(DevProjectArtifactCount));
        OnPropertyChanged(nameof(DevProjectArtifactBytes));
        OnPropertyChanged(nameof(DevOnDemandCount));
        OnPropertyChanged(nameof(DevOnDemandBytes));
        OnPropertyChanged(nameof(LargeSubtitle));
        OnPropertyChanged(nameof(UninstallSubtitle));
        NotifySelection();
        NotifyDevSelection();
        NotifyLargeSelection();
        NotifyOneDriveSelection();
        NotifyUninstallSelection();
    }

    private void UpdateSelectAllState() =>
        IsAllSelected = DevTabSelection.SelectAllState(FilteredCacheItems.Select(i => (i.CanSelect, i.IsSelected)));

    private void UpdateDevSelectAllState() =>
        IsAllDevSelected = DevTabSelection.SelectAllState(FilteredDevItems.Select(i => (i.CanSelect, i.IsSelected)));
}
