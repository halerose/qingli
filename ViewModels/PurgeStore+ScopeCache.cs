using PurgeWin.Models;
using PurgeWin.Services;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    public sealed class ScanCacheRecord
    {
        public string[] VolumeBindings { get; set; } = [];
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
        List<CliToolItem> Cli, List<EverythingElseFolder> Folders, List<StartupAppItem>? Startup,
        ScopePhases Phases, DateTime? LastScan, IReadOnlyList<string> VolumeKeys,
        string[] VolumeBindings, Dictionary<string, List<CacheItem>>? CacheParts = null,
        Dictionary<string, List<DevItem>>? GlobalParts = null, Dictionary<string, List<DevItem>>? DeepParts = null,
        Dictionary<string, UninstallVolumeResult>? UninstallParts = null);

    private string[] ScopeBindings()
    {
        var volumes = GetScopeVolumes(CurrentScanContext);
        if (volumes.Any(v => !v.Identity.HasPhysicalIdentity)) return [];
        return volumes.SelectMany(v => v.Roots.Select(root => root + "|" + v.Key))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private bool MatchesLiveVolumes(string[]? bindings)
    {
        if (bindings is not { Length: > 0 } ||
            !bindings.SequenceEqual(ScopeBindings(), StringComparer.OrdinalIgnoreCase)) return false;
        return GetScopeVolumes(CurrentScanContext).All(v => v.Roots.All(root =>
        {
            var live = VolumeIoGate.Shared.ResolveFresh(root);
            return live.HasPhysicalIdentity && StringComparer.OrdinalIgnoreCase.Equals(live.Key, v.Key);
        }));
    }

    private static Dictionary<string, List<T>> CopyParts<T>(Dictionary<string, List<T>> source) =>
        source.ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), StringComparer.OrdinalIgnoreCase);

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
                VolumeBindings = ScopeBindings(),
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
                && cache.LargeFiles.Count > 0 && MatchesLiveVolumes(cache.VolumeBindings))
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
                ResetScanContributions();
                var volumes = GetScopeVolumeKeys(_scopeSession.Current);
                if (volumes.Count == 0) volumes = [_scopeSession.Current.Key];
                var stamps = new List<ScanVersionStamp>();
                foreach (var volumeKey in volumes)
                    stamps.Add(BeginCleanScan(_scopeSession.Current.Key, volumeKey, CleanCategory.LargeFiles));
                _aggregatingPhases = true;
                try { LargePhase = ScanPhase.Done; }
                finally { _aggregatingPhases = false; }
                foreach (var volumeKey in volumes) SetVolumePhase(volumeKey, CleanCategory.LargeFiles, ScanPhase.Done);
                foreach (var stamp in stamps) PublishCleanScan(stamp, complete: true, cleanable: false);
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
        var volumeKeys = GetScopeVolumeKeys(_scopeSession.Current);
        if (!IsScanning) EnsureVolumeContributionsSeeded();
        _scopeCache.TrySave(key, new(
            CachePhase == ScanPhase.Done ? CacheItems.ToList() : [],
            dev,
            LargePhase == ScanPhase.Done ? LargeFileItems.ToList() : [],
            OneDrivePhase == ScanPhase.Done ? OneDriveItems.ToList() : [],
            UninstallPhase == ScanPhase.Done ? InstalledApps.ToList() : [],
            UninstallPhase == ScanPhase.Done ? OrphanLeftovers.ToList() : [],
            UninstallPhase == ScanPhase.Done ? CliTools.ToList() : [],
            EverythingElsePhase == ScanPhase.Done ? EverythingElseFolders.ToList() : [],
            OptimizationPhase == ScanPhase.Done ? StartupItems.ToList() : [],
            phases, phases.AllDone ? LastScan : null, volumeKeys, ScopeBindings(),
            !IsScanning && CachePhase == ScanPhase.Done ? CopyParts(_volumeCacheResults) : null,
            !IsScanning && DevGlobalPhase == ScanPhase.Done ? CopyParts(_volumeDevGlobalResults) : null,
            !IsScanning && DevDeepPhase == ScanPhase.Done ? CopyParts(_volumeDevDeepResults) : null,
            !IsScanning && UninstallPhase == ScanPhase.Done
                ? _volumeUninstallResults.ToDictionary(pair => pair.Key, pair => new UninstallVolumeResult(
                    [.. pair.Value.Apps], [.. pair.Value.Orphans], [.. pair.Value.CliTools]), StringComparer.OrdinalIgnoreCase)
                : null), IsScanning);
    }

    private void RestoreScopeSnapshot(string key)
    {
        ClearSelections();
        _devSelection.Clear();
        CacheItems.Clear(); DevItems.Clear(); LargeFileItems.Clear(); OneDriveItems.Clear(); InstalledApps.Clear();
        OrphanLeftovers.Clear(); CliTools.Clear(); EverythingElseFolders.Clear();
        ClearStartupItems();
        ResetScanContributions();
        ResetVolumePhases();
        _aggregatingPhases = true;
        try
        {
            CachePhase = DevGlobalPhase = DevDeepPhase = LargePhase = OneDrivePhase = UninstallPhase = OptimizationPhase = EverythingElsePhase = ScanPhase.NotScanned;
        }
        finally
        {
            _aggregatingPhases = false;
        }
        foreach (var category in NamedCleanSlots)
            _cleanState.ClearCurrent(category);
        LastScan = null;
        ScanLabel = "";
        SetScanNotice(ScanNotice.None);
        var volumes = GetScopeVolumeKeys(_scopeSession.Current);
        if (volumes.Count == 0) volumes = [key];
        if (HasActiveDrives && _scopeCache.TryGet(key, out var saved)
            && MatchesLiveVolumes(saved.VolumeBindings))
        {
            // Load only slots that actually completed and whose snapshot data
            // is present; a slot interrupted mid-scan or a legacy snapshot
            // missing its data must never be restored as a completed result.
            bool cacheDone = saved.Phases.AppCaches == ScanPhase.Done;
            bool devGlobalDone = saved.Phases.DevGlobalCaches == ScanPhase.Done;
            bool devDeepDone = saved.Phases.DevDeep == ScanPhase.Done;
            bool largeDone = saved.Phases.LargeFiles == ScanPhase.Done;
            bool oneDriveDone = saved.Phases.OneDrive == ScanPhase.Done;
            bool uninstallDone = saved.Phases.Uninstaller == ScanPhase.Done;
            bool optimizationDone = saved.Phases.Optimization == ScanPhase.Done && saved.Startup is not null;
            bool everythingDone = saved.Phases.EverythingElse == ScanPhase.Done;

            if (cacheDone) Replace(CacheItems, saved.Caches);
            var dev = saved.Dev.Where(item => item.Section == DevSectionKind.GlobalCache
                ? devGlobalDone
                : devDeepDone).ToList();
            Replace(DevItems, dev);
            if (largeDone)
            {
                Replace(LargeFileItems, saved.Large);
                ClearDuplicateMarkers(LargeFileItems);
            }
            DuplicateStatus = DuplicateCheckStatus.NotChecked;
            _devSelection.Synchronize(DevItems);
            if (oneDriveDone) Replace(OneDriveItems, saved.OneDrive);
            if (uninstallDone)
            {
                Replace(InstalledApps, saved.Apps);
                Replace(OrphanLeftovers, saved.Orphans);
                Replace(CliTools, saved.Cli);
            }
            if (optimizationDone)
                Replace(StartupItems, saved.Startup!, item => item.PropertyChanged += OnStartupItemPropertyChanged);
            if (everythingDone) Replace(EverythingElseFolders, saved.Folders);
            EnsureVolumeContributionsSeeded();
            static void RestoreParts<T>(Dictionary<string, List<T>> target, Dictionary<string, List<T>>? parts)
            {
                if (parts is null) return;
                target.Clear();
                foreach (var pair in parts)
                {
                    foreach (var item in pair.Value)
                    {
                        if (item is CacheItem cache) cache.IsSelected = false;
                        if (item is DevItem devItem) devItem.IsSelected = false;
                    }
                    target[pair.Key] = pair.Value.ToList();
                }
            }
            RestoreParts(_volumeCacheResults, saved.CacheParts);
            RestoreParts(_volumeDevGlobalResults, saved.GlobalParts);
            RestoreParts(_volumeDevDeepResults, saved.DeepParts);
            if (uninstallDone && saved.UninstallParts is { } uninstallParts)
            {
                _volumeUninstallResults.Clear();
                foreach (var (volume, part) in uninstallParts)
                {
                    foreach (var app in part.Apps)
                    {
                        app.IsSelected = false;
                        foreach (var leftover in app.Leftovers) leftover.IsSelected = false;
                    }
                    foreach (var orphan in part.Orphans) orphan.IsSelected = false;
                    foreach (var cli in part.CliTools) cli.IsSelected = false;
                    _volumeUninstallResults[volume] = new([.. part.Apps], [.. part.Orphans], [.. part.CliTools]);
                }
            }
            var restored = new ScopePhases(
                cacheDone ? ScanPhase.Done : ScanPhase.NotScanned,
                devGlobalDone ? ScanPhase.Done : ScanPhase.NotScanned,
                devDeepDone ? ScanPhase.Done : ScanPhase.NotScanned,
                largeDone ? ScanPhase.Done : ScanPhase.NotScanned,
                oneDriveDone ? ScanPhase.Done : ScanPhase.NotScanned,
                uninstallDone ? ScanPhase.Done : ScanPhase.NotScanned,
                optimizationDone ? ScanPhase.Done : ScanPhase.NotScanned,
                everythingDone ? ScanPhase.Done : ScanPhase.NotScanned);
            foreach (var category in NamedCleanSlots)
            {
                var phase = restored.Get(category);
                foreach (var volumeKey in volumes)
                    SetVolumePhase(volumeKey, category, phase);
                if (phase == ScanPhase.Done)
                {
                    var stamps = new List<ScanVersionStamp>();
                    foreach (var volumeKey in volumes)
                        stamps.Add(BeginCleanScan(key, volumeKey, category));
                    _aggregatingPhases = true;
                    try { SetSlotPhase(category, ScanPhase.Done); }
                    finally { _aggregatingPhases = false; }
                    foreach (var stamp in stamps)
                        PublishCleanScan(stamp, complete: true, cleanable: IsCleanableCategory(category));
                }
            }
            LastScan = NamedCleanSlots.All(category => restored.Get(category) == ScanPhase.Done) ? saved.LastScan : null;
            ClearSelections();
            NotifyOptimizationChanged();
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
        EnsureSelectionFingerprint();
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
    internal void TestRestoreCurrentScopeSnapshot() => RestoreScopeSnapshot(CurrentScanContext.Key);
    internal void TestCaptureCurrentScopeSnapshot() => SaveScopeSnapshot();

    internal void TestCaptureLegacyScopeSnapshotWithoutStartup(string? key = null)
    {
        key ??= _scopeSession.Current.Key;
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
            null,
            phases, phases.AllDone ? LastScan : null, GetScopeVolumeKeys(_scopeSession.Current), ScopeBindings()), IsScanning);
    }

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
