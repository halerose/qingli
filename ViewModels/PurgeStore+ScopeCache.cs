using PurgeWin.Models;
using PurgeWin.Services;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    public sealed class ScanCacheRecord
    {
        public int SchemaVersion { get; set; }
        public DateTime? LastScan { get; set; }
        public string ScopeKey { get; set; } = "";
        public List<LargeFileCacheDto> LargeFiles { get; set; } = [];
    }

    public sealed record LargeFileCacheDto(string FullPath, string Name, string FolderDisplay,
        long Bytes, DateTime LastModified, LargeFileCategory Category, string? SpecialLabel,
        string? SpecialExplanation, bool IsOneDriveSynced, string? NameEn = null,
        string? FolderDisplayEn = null, string? SpecialLabelEn = null, string? SpecialExplanationEn = null,
        string? FolderPath = null);

    private static readonly CleanCategory[] NamedCleanSlots =
    [
        CleanCategory.AppCaches, CleanCategory.DevGlobalCaches, CleanCategory.DevDeep,
        CleanCategory.LargeFiles, CleanCategory.OneDrive, CleanCategory.Uninstaller,
        CleanCategory.Optimization, CleanCategory.EverythingElse,
    ];

    private sealed record ScopePhases(
        ScanPhase AppCaches, ScanPhase DevGlobalCaches, ScanPhase DevDeep,
        ScanPhase LargeFiles, ScanPhase OneDrive, ScanPhase Uninstaller,
        ScanPhase Optimization, ScanPhase EverythingElse)
    {
        public ScanPhase Get(CleanCategory category) => category switch
        {
            CleanCategory.AppCaches => AppCaches,
            CleanCategory.DevGlobalCaches => DevGlobalCaches,
            CleanCategory.DevDeep => DevDeep,
            CleanCategory.LargeFiles => LargeFiles,
            CleanCategory.OneDrive => OneDrive,
            CleanCategory.Uninstaller => Uninstaller,
            CleanCategory.Optimization => Optimization,
            CleanCategory.EverythingElse => EverythingElse,
            _ => ScanPhase.NotScanned,
        };

        public bool AllDone => AppCaches == ScanPhase.Done && DevGlobalCaches == ScanPhase.Done
            && DevDeep == ScanPhase.Done && LargeFiles == ScanPhase.Done && OneDrive == ScanPhase.Done
            && Uninstaller == ScanPhase.Done && Optimization == ScanPhase.Done && EverythingElse == ScanPhase.Done;
    }

    private sealed record ScopeSnapshot(List<CacheItem> Caches, List<DevItem> Dev,
        List<LargeFileItem> Large, List<OneDriveFileItem> OneDrive, List<InstalledAppItem> Apps, List<OrphanLeftoverItem> Orphans,
        List<CliToolItem> Cli, List<EverythingElseFolder> Folders, ScopePhases Phases, DateTime? LastScan);
    private readonly ScopeSnapshotCache<ScopeSnapshot> _scopeCache = new();

    public void SaveScanCache()
    {
        try
        {
            if (LargePhase != ScanPhase.Done) return;
            if (LargeFileItems.Count == 0 && LastScan == null) return;
            var record = new ScanCacheRecord
            {
                LastScan = LastScan,
                SchemaVersion = 2,
                ScopeKey = _scopeSession.Current.Key,
                LargeFiles = LargeFileItems.Select(l => new LargeFileCacheDto(l.FullPath, l.NameFr,
                    l.FolderDisplayFr, l.Bytes, l.LastModified, l.Category, l.SpecialLabelFr,
                    l.SpecialExplanationFr, l.IsOneDriveSynced, l.NameEn, l.FolderDisplayEn,
                    l.SpecialLabelEn, l.SpecialExplanationEn, l.FolderPath)).ToList()
            };
            AppData.Save("scan-cache.json", record);
        }
        catch { }
    }

    public void LoadScanCache()
    {
        try
        {
            var cache = AppData.Load<ScanCacheRecord>("scan-cache.json");
            if (HasActiveDrives && cache?.SchemaVersion == 2 && cache.LastScan != null
                && string.Equals(cache.ScopeKey, _scopeSession.Current.Key, StringComparison.OrdinalIgnoreCase)
                && (DateTime.Now - cache.LastScan.Value) < TimeSpan.FromHours(24)
                && cache.LargeFiles.Count > 0)
            {
                var scope = CreateScope();
                // Cached entries may have been deleted, excluded or moved since
                // the last session. Never expose entries from another scope.
                var items = cache.LargeFiles.Where(d => scope.CanDelete(d.FullPath)
                        && (File.Exists(d.FullPath) || Directory.Exists(d.FullPath)))
                    .Select(d =>
                    {
                        var folder = LargeFileDisplay.RestoreFolderDisplay(d.FolderDisplay, d.FolderDisplayEn, d.FolderPath);
                        return new LargeFileItem
                        {
                            FullPath = d.FullPath,
                            Name = d.Name,
                            NameEn = d.NameEn,
                            FolderDisplay = folder.LabelFr,
                            FolderDisplayEn = folder.LabelEn,
                            FolderPath = folder.Path,
                            Bytes = d.Bytes,
                            LastModified = d.LastModified,
                            Category = d.Category,
                            SpecialLabel = d.SpecialLabel,
                            SpecialLabelEn = d.SpecialLabelEn ?? LargeFileDisplay.LegacySpecialLabelEn(d.SpecialLabel),
                            SpecialExplanation = d.SpecialExplanation,
                            SpecialExplanationEn = d.SpecialExplanationEn,
                            IsOneDriveSynced = d.IsOneDriveSynced
                        };
                    }).ToList();
                if (items.Count == 0) return;
                LastScan = cache.LastScan;
                Replace(LargeFileItems, items);
                ClearDuplicateMarkers(LargeFileItems);
                DuplicateStatus = DuplicateCheckStatus.NotChecked;
                var stamp = BeginCleanScan(_scopeSession.Current.Key, CleanCategory.LargeFiles);
                LargePhase = ScanPhase.Done;
                PublishCleanScan(stamp, complete: true, cleanable: false);
                RefreshAllFilteredViews();
                NotifyTotals();
                NotifyScanState();
            }
        }
        catch { }
    }

    private void SaveScopeSnapshot()
    {
        var key = _scopeSession.Current.Key;
        if (_scopeSession.Current.Generation == 0)
        {
            _scopeCache.Remove(key);
            return;
        }
        var phases = new ScopePhases(CachePhase, DevGlobalPhase, DevDeepPhase, LargePhase, OneDrivePhase,
            UninstallPhase, OptimizationPhase, EverythingElsePhase);
        var dev = DevItems.Where(item => item.Section == DevSectionKind.GlobalCache
            ? DevGlobalPhase == ScanPhase.Done
            : DevDeepPhase == ScanPhase.Done).ToList();
        _scopeCache.TrySave(key, new(
            CachePhase == ScanPhase.Done ? CacheItems.ToList() : [],
            dev,
            LargePhase == ScanPhase.Done ? LargeFileItems.ToList() : [],
            OneDrivePhase == ScanPhase.Done ? OneDriveItems.ToList() : [],
            UninstallPhase == ScanPhase.Done ? InstalledApps.ToList() : [],
            UninstallPhase == ScanPhase.Done ? OrphanLeftovers.ToList() : [],
            UninstallPhase == ScanPhase.Done ? CliTools.ToList() : [],
            EverythingElsePhase == ScanPhase.Done ? EverythingElseFolders.ToList() : [],
            phases, phases.AllDone ? LastScan : null), IsScanning);
    }

    private void RestoreScopeSnapshot(string key)
    {
        ClearSelections();
        _devSelection.Clear();
        CacheItems.Clear(); DevItems.Clear(); LargeFileItems.Clear(); OneDriveItems.Clear(); InstalledApps.Clear();
        OrphanLeftovers.Clear(); CliTools.Clear(); EverythingElseFolders.Clear();
        CachePhase = DevGlobalPhase = DevDeepPhase = LargePhase = OneDrivePhase = UninstallPhase = OptimizationPhase = EverythingElsePhase = ScanPhase.NotScanned;
        LastScan = null;
        ScanLabel = "";
        SetScanNotice(ScanNotice.None);
        if (HasActiveDrives && _scopeCache.TryGet(key, out var saved))
        {
            // Load only slots that actually completed; a slot interrupted mid-scan
            // must never be restored as a completed result.
            if (saved.Phases.AppCaches == ScanPhase.Done) Replace(CacheItems, saved.Caches);
            var dev = saved.Dev.Where(item => item.Section == DevSectionKind.GlobalCache
                ? saved.Phases.DevGlobalCaches == ScanPhase.Done
                : saved.Phases.DevDeep == ScanPhase.Done).ToList();
            Replace(DevItems, dev);
            if (saved.Phases.LargeFiles == ScanPhase.Done)
            {
                Replace(LargeFileItems, saved.Large);
                ClearDuplicateMarkers(LargeFileItems);
            }
            DuplicateStatus = DuplicateCheckStatus.NotChecked;
            _devSelection.Synchronize(DevItems);
            if (saved.Phases.OneDrive == ScanPhase.Done) Replace(OneDriveItems, saved.OneDrive);
            if (saved.Phases.Uninstaller == ScanPhase.Done)
            {
                Replace(InstalledApps, saved.Apps);
                Replace(OrphanLeftovers, saved.Orphans);
                Replace(CliTools, saved.Cli);
            }
            if (saved.Phases.EverythingElse == ScanPhase.Done) Replace(EverythingElseFolders, saved.Folders);
            foreach (var category in NamedCleanSlots)
            {
                if (saved.Phases.Get(category) == ScanPhase.Done)
                {
                    var stamp = BeginCleanScan(key, category);
                    SetSlotPhase(category, ScanPhase.Done);
                    PublishCleanScan(stamp, complete: true, cleanable: IsCleanableCategory(category));
                }
                else
                {
                    SetSlotPhase(category, ScanPhase.NotScanned);
                }
            }
            LastScan = NamedCleanSlots.All(category => saved.Phases.Get(category) == ScanPhase.Done) ? saved.LastScan : null;
            ClearSelections();
        }
        RefreshAllFilteredViews();
        RefreshAutomaticCleanupEstimate();
        NotifyTotals();
        NotifyScanState();
    }

#if PURGE_UX_TEST
    internal bool TestHasScopeSnapshot(string key) => _scopeCache.Contains(key);
#endif

    private void ClearSelections()
    {
        foreach (var item in CacheItems) item.IsSelected = false;
        _devSelection.SelectAll(DevItems, false);
        foreach (var item in LargeFileItems) item.IsSelected = false;
        foreach (var item in OneDriveItems) item.IsSelected = false;
        foreach (var item in InstalledApps)
        {
            item.IsSelected = false;
            foreach (var leftover in item.Leftovers) leftover.IsSelected = false;
        }
        foreach (var item in OrphanLeftovers) item.IsSelected = false;
        foreach (var item in CliTools) item.IsSelected = false;
        IsAllSelected = false;
        IsAllDevSelected = false;
        IsAllOneDriveSelected = false;
    }

    private void ClearScopeSnapshotSelections()
    {
        _scopeCache.ForEach(snapshot =>
        {
            foreach (var item in snapshot.Caches) item.IsSelected = false;
            foreach (var item in snapshot.Dev) item.IsSelected = false;
            foreach (var item in snapshot.Large) item.IsSelected = false;
            foreach (var item in snapshot.OneDrive) item.IsSelected = false;
            foreach (var item in snapshot.Apps)
            {
                item.IsSelected = false;
                foreach (var leftover in item.Leftovers) leftover.IsSelected = false;
            }
            foreach (var item in snapshot.Orphans) item.IsSelected = false;
            foreach (var item in snapshot.Cli) item.IsSelected = false;
        });
    }

#if PURGE_UX_TEST
    internal void TestCaptureCurrentScopeSnapshot() => SaveScopeSnapshot();

    internal bool TestAnyScopeSnapshotHasSelection()
    {
        bool any = false;
        _scopeCache.ForEach(snapshot =>
        {
            any |= snapshot.Caches.Any(item => item.IsSelected)
                || snapshot.Dev.Any(item => item.IsSelected)
                || snapshot.Large.Any(item => item.IsSelected)
                || snapshot.OneDrive.Any(item => item.IsSelected)
                || snapshot.Apps.Any(item => item.IsSelected || item.Leftovers.Any(leftover => leftover.IsSelected))
                || snapshot.Orphans.Any(item => item.IsSelected)
                || snapshot.Cli.Any(item => item.IsSelected);
        });
        return any;
    }
#endif
}
