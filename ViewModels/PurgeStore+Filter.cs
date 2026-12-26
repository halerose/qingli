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
    [ObservableProperty] public partial bool? IsAllDevSelected { get; set; } = false;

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
    public BulkObservableCollection<DevItem> FilteredDevItems { get; } = [];
    public BulkObservableCollection<DevItemGroup> FilteredDevGroups { get; } = [];
    public ObservableCollection<LargeFileItem> FilteredLargeFiles { get; } = [];
    public ObservableCollection<InstalledAppItem> FilteredInstalledApps { get; } = [];
    public ObservableCollection<OrphanLeftoverItem> FilteredOrphanLeftovers { get; } = [];
    public ObservableCollection<CliToolItem> FilteredCliTools { get; } = [];
    private readonly Dictionary<LargeFileCategory, int> _largeCategoryCounts = new();

    public int LargeCategoryCount(LargeFileCategory category) =>
        _largeCategoryCounts.TryGetValue(category, out var count) ? count : 0;

    public int AllCount => CacheItems.Count;
    public int SafeCacheFilterCount => CacheItems.Count(item => MatchesCacheFilter(item, SafetyFilter.Safe));
    public int CheckFirstCount => CacheItems.Count(item => MatchesCacheFilter(item, SafetyFilter.CheckFirst));
    public int ManualCleanupCount => CacheItems.Count(item => MatchesCacheFilter(item, SafetyFilter.ManualOnly));
    public long SafeCacheFilterBytes => CacheItems.Where(item => MatchesCacheFilter(item, SafetyFilter.Safe)).Sum(item => item.Bytes);
    public long CheckFirstBytes => CacheItems.Where(item => MatchesCacheFilter(item, SafetyFilter.CheckFirst)).Sum(item => item.Bytes);
    public long ManualCleanupBytes => CacheItems.Where(item => MatchesCacheFilter(item, SafetyFilter.ManualOnly)).Sum(item => item.Bytes);
    public int SelectedCount => CacheItems.Count(i => i.IsSelected && CacheLayerPolicy.CanBatchSelect(i.Entry));
    public long SelectedBytes => CacheItems.Where(i => i.IsSelected && CacheLayerPolicy.CanBatchSelect(i.Entry)).Sum(i => i.Bytes);

    public int SelectedDevCount => FilteredDevItems.Count(i => i.IsSelected);
    public long SelectedDevBytes => FilteredDevItems.Where(i => i.IsSelected).Sum(i => i.Bytes);
    public IReadOnlyList<DevItem> SelectedDevItems => FilteredDevItems.Where(i => i.IsSelected).ToList();

    public int DevGlobalCacheCount => DevItems.Count(i => i.Section == DevSectionKind.GlobalCache);
    public long DevGlobalCacheBytes => DevItems.Where(i => i.Section == DevSectionKind.GlobalCache).Sum(i => i.Bytes);
    public int DevProjectArtifactCount => DevItems.Count(i => i.Section == DevSectionKind.ProjectArtifact);
    public long DevProjectArtifactBytes => DevItems.Where(i => i.Section == DevSectionKind.ProjectArtifact).Sum(i => i.Bytes);
    public int DevOnDemandCount => DevItems.Count(i => i.Section is DevSectionKind.AndroidAvd or DevSectionKind.OrphanWorktree);
    public long DevOnDemandBytes => DevItems.Where(i => i.Section is DevSectionKind.AndroidAvd or DevSectionKind.OrphanWorktree).Sum(i => i.Bytes);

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
        : Loc.T($"{CacheItems.Count} éléments · {ByteFormatter.Format(CacheBytes)} détectés",
                $"{CacheItems.Count} items · {ByteFormatter.Format(CacheBytes)} scanned",
                $"{CacheItems.Count} 项 · 扫描到 {ByteFormatter.Format(CacheBytes)}");

    public string DevSubtitle => !CanViewCleanCategory(CleanCategory.DevTools) || DevItems.Count == 0
        ? CategoryStatusText(CleanCategory.DevTools)
        : Loc.Format($"{DevItems.Count} éléments · {ByteFormatter.Format(DevBytes)} récupérables",
                $"{DevItems.Count} items · {ByteFormatter.Format(DevBytes)} reclaimable");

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

    public string SelectedSummaryText => FormatSelected(SelectedCount, SelectedBytes);
    public string SelectedDevSummaryText => FormatSelected(SelectedDevCount, SelectedDevBytes);
    public string SelectedLargeSummaryText => FormatSelected(SelectedLargeCount, SelectedLargeBytes);
    public string SelectedUninstallSummaryText => FormatSelected(SelectedUninstallCount, SelectedUninstallBytes);

    private static string FormatSelected(int count, long bytes) => count == 0
        ? Loc.T("Aucun élément sélectionné", "No items selected")
        : Loc.Format($"{count} sélectionné{(count > 1 ? "s" : "")} ({ByteFormatter.Format(bytes)})",
                $"{count} selected ({ByteFormatter.Format(bytes)})");

    public void SetFilter(SafetyFilter filter) { CurrentFilter = filter; ApplyFilter(); }
    public void SetSort(SortOrder sort) { CurrentSort = sort; ApplyFilter(); }

    private static bool MatchesCacheFilter(CacheItem item, SafetyFilter filter) => filter switch
    {
        SafetyFilter.Safe => CacheLayerPolicy.Matches(item.Entry, CacheLayer.Safe),
        SafetyFilter.CheckFirst => CacheLayerPolicy.Matches(item.Entry, CacheLayer.CheckFirst),
        _ => CacheLayerPolicy.Matches(item.Entry, CacheLayer.ManualOnly),
    };

    public void ApplyFilter()
    {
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
        var filtered = items.ToList();

        var groups = new List<DevItemGroup>();
        foreach (var group in GroupsForDevFilter(DevFilter))
        {
            var members = filtered.Where(i => i.Group == group).ToList();
            if (members.Count > 0) groups.Add(new DevItemGroup { Key = group, Items = members });
        }
        var ungrouped = filtered.Where(i => i.Group == DevGroup.Unspecified).ToList();
        if (ungrouped.Count > 0) groups.Add(new DevItemGroup { Key = DevGroup.Unspecified, Items = ungrouped });

        FilteredDevGroups.ReplaceAll(groups);
        FilteredDevItems.ReplaceAll(filtered);
        NotifyDevSelection();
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
        var baseItems = LargeBaseFilteredItems().ToList();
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
        FilteredLargeFiles.Clear();
        foreach (var item in items.OrderByDescending(i => i.Bytes)) FilteredLargeFiles.Add(item);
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
            item.IsSelected = select && CacheLayerPolicy.CanBatchSelect(item.Entry);
        UpdateSelectAllState();
        NotifySelection();
    }

    public void SelectAllDev(bool select)
    {
        foreach (var item in FilteredDevItems)
            item.IsSelected = DevTabSelection.ShouldSelect(item.CanSelect, select);
        NotifyDevSelection();
    }

    public void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedBytes));
        OnPropertyChanged(nameof(SelectedSummaryText));
        UpdateSelectAllState();
    }

    public void NotifyDevSelection()
    {
        UpdateDevSelectAllState();
        OnPropertyChanged(nameof(SelectedDevCount));
        OnPropertyChanged(nameof(SelectedDevBytes));
        OnPropertyChanged(nameof(SelectedDevSummaryText));
    }

    public void NotifyLargeSelection()
    {
        OnPropertyChanged(nameof(SelectedLargeCount));
        OnPropertyChanged(nameof(SelectedLargeBytes));
        OnPropertyChanged(nameof(SelectedLargeSummaryText));
    }

    public void NotifyUninstallSelection()
    {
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

    private void UpdateSelectAllState()
    {
        var selectable = FilteredCacheItems.Where(i => CacheLayerPolicy.CanBatchSelect(i.Entry)).ToList();
        if (selectable.Count == 0) IsAllSelected = false;
        else
        {
            var sel = selectable.Count(i => i.IsSelected);
            IsAllSelected = sel == selectable.Count ? true : sel == 0 ? false : null;
        }
    }

    private void UpdateDevSelectAllState() =>
        IsAllDevSelected = DevTabSelection.SelectAllState(FilteredDevItems.Select(i => (i.CanSelect, i.IsSelected)));
}
