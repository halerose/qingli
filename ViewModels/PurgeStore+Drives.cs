using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    public IReadOnlyList<string> ActiveDriveRoots => Drives.Where(d => !d.IsAllDrives && d.IsAvailable
        && (IsAllDrives || d.Key.Equals(Settings.SelectedDrive, StringComparison.OrdinalIgnoreCase))).Select(d => d.Key).ToArray();
    public bool IsAllDrives => Settings.SelectedDrive == DriveVolumeItem.AllDrivesKey;
    public bool HasActiveDrives => ActiveDriveRoots.Count > 0;
    public string ScopeTitle => Drives.FirstOrDefault(d => d.Key == Settings.SelectedDrive)?.DisplayTitle
        ?? Settings.SelectedDrive.TrimEnd('\\');
    public string ScopeStatus => !HasActiveDrives ? Loc.T("Disque indisponible. Reconnectez-le puis actualisez.", "Drive unavailable. Reconnect it and refresh.")
        : IsCleaning ? Loc.T("Nettoyage en cours — le disque reste verrouillé.", "Cleaning — drive selection is locked.")
        : IsScanning ? Loc.Format($"Analyse de {ScopeTitle} · {LocalizedScanLabel}…", $"Scanning {ScopeTitle} · {LocalizedScanLabel}…")
        : new[] { CachePhase, DevPhase, LargePhase, OneDrivePhase, UninstallPhase, EverythingElsePhase }.Contains(ScanPhase.Failed)
            ? Loc.T("Certaines analyses ont échoué. Actualisez pour réessayer.", "Some scans failed. Refresh to try again.")
        : !string.IsNullOrEmpty(ScanError) ? ScanError
        : Loc.Format($"{LastScanText} · Toutes les vues suivent ce choix.", $"{LastScanText} · All views follow this selection.");
    private string LocalizedScanLabel => CachePhase == ScanPhase.Scanning ? Loc.T("Caches d'apps", "App Caches")
        : DevPhase == ScanPhase.Scanning ? Loc.T("Outils de dev", "Dev Tools")
        : LargePhase == ScanPhase.Scanning ? Loc.T("Fichiers volumineux", "Large Files")
        : OneDrivePhase == ScanPhase.Scanning ? "OneDrive"
        : UninstallPhase == ScanPhase.Scanning ? Loc.T("Applications et restes", "Apps and leftovers")
        : OptimizationPhase == ScanPhase.Scanning ? Loc.T("Optimisation", "Optimization")
        : EverythingElsePhase == ScanPhase.Scanning ? Loc.T("Carte des dossiers", "Folder map")
        : "";
    public int DriveCatalogVersion { get; private set; }
    public ScanContext CurrentScanContext => _scopeSession.Current;
    public long ScopeRevision => _scopeSession.Current.Generation;
    private PathScope CreateScope() => new(ActiveDriveRoots, Settings.ExcludedPaths ?? []);

#if PURGE_UX_TEST
    internal bool TestSkipScopeScan { get; set; }
    internal string[]? TestDriveRoots { get; set; }
#endif

    private void StartScopeScanIfAllowed()
    {
#if PURGE_UX_TEST
        if (TestSkipScopeScan) return;
#endif
        _ = ScanEverythingAsync(force: false);
    }

    public void SetLanguage(string language)
    {
        Settings.Language = language;
        SaveSettings();
        Loc.SetLanguage(language);
        foreach (var item in CacheItems) item.RefreshLocalizedText();
        foreach (var item in DevItems) item.RefreshLocalizedText();
        foreach (var item in LargeFileItems) item.RefreshLocalizedText();
        foreach (var item in OneDriveItems) item.RefreshLocalizedText();
        foreach (var item in InstalledApps) item.RefreshLocalizedText();
        foreach (var item in OrphanLeftovers) item.RefreshLocalizedText();
        foreach (var item in CliTools) item.RefreshLocalizedText();
        RefreshOptimizationLocalization();
        OnPropertyChanged(nameof(ScanError));
        OnPropertyChanged(nameof(TrashActionMessage));
        if (IsCleaning)
            CleaningLabel = Loc.T("Opération en cours…", "Operation in progress…");
        RefreshDisk();
        RefreshAllFilteredViews();
        NotifyTotals();
        NotifyScope();
    }

    public void SetAppearance(string appearance)
    {
        Settings.Appearance = appearance;
        SaveSettings();
        ThemeBrushes.ApplyAppearance(appearance);
        RefreshAllFilteredViews();
    }

    public void RefreshAllFilteredViews() => OnUi(() =>
    {
        ApplyFilter(); ApplyDevFilter(); ApplyLargeFilter(); ApplyOneDriveFilter(); ApplyUninstallFilter(); ApplyOptimizationFilter();
    });

    public void SetDrive(string key)
    {
        if (IsCleaning || string.Equals(key, Settings.SelectedDrive, StringComparison.OrdinalIgnoreCase)) return;
        if (!Drives.Any(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase))) return;
        CancelActiveScanBatch();
        InvalidateDuplicateCheck(clearMarkers: true);
        SaveScopeSnapshot();
        ClearSelections();
        Settings.SelectedDrive = key;
        _scopeSession.Change(key, CreateScope());
        ActivateCleanScope(key);
        RestoreScopeSnapshot(key);
        RefreshDisk();
        SaveSettings();
        NotifyScope();
        StartScopeScanIfAllowed();
    }

    public void RefreshDrives() => RefreshDisk();

    public void RefreshDisk()
    {
        var items = new List<DriveVolumeItem>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                long freeBytes = drive.AvailableFreeSpace;
                items.Add(new() { Key = drive.RootDirectory.FullName, Name = drive.Name,
                    VolumeLabel = drive.VolumeLabel, TotalBytes = drive.TotalSize, FreeBytes = freeBytes,
                    IsAllDrives = false, IsActive = drive.Name.Equals(Settings.SelectedDrive, StringComparison.OrdinalIgnoreCase) });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
#if PURGE_UX_TEST
        if (TestDriveRoots is { } testRoots)
            items = testRoots.Select(key => new DriveVolumeItem { Key = key, Name = key,
                VolumeLabel = "Fixture", TotalBytes = 4096, FreeBytes = 1024,
                IsAllDrives = false, IsActive = key == Settings.SelectedDrive }).ToList();
#endif
        if (!IsAllDrives && !items.Any(d => d.IsActive))
            items.Add(new() { Key = Settings.SelectedDrive, Name = Settings.SelectedDrive, VolumeLabel = Loc.T("Indisponible", "Unavailable"),
                TotalBytes = 0, FreeBytes = 0, IsAllDrives = false, IsActive = true, IsAvailable = false });
        items.Insert(0, new() { Key = DriveVolumeItem.AllDrivesKey, Name = Loc.T("Tous les disques", "All drives"),
            VolumeLabel = "", TotalBytes = items.Sum(d => d.TotalBytes), FreeBytes = items.Sum(d => d.FreeBytes),
            IsAllDrives = true, IsActive = IsAllDrives });
        Replace(Drives, items);
        var active = items.First(d => d.IsActive);
        DiskTotal = active.TotalBytes;
        DiskFree = active.FreeBytes;
        OnPropertyChanged(nameof(DiskUsed));
        var roots = ActiveDriveRoots;
        if (_scopeSession.Current.Generation > 0 && !_scopeSession.Current.Scope.Roots.SequenceEqual(roots, StringComparer.OrdinalIgnoreCase))
        {
            CancelActiveScanBatch();
            InvalidateDuplicateCheck(clearMarkers: true);
            _scopeCache.Clear();
            InvalidateCleanScope();
            _scopeSession.Change(Settings.SelectedDrive, CreateScope());
            ActivateCleanScope(Settings.SelectedDrive);
            RestoreScopeSnapshot(Settings.SelectedDrive);
            StartScopeScanIfAllowed();
        }
        DriveCatalogVersion++;
        OnPropertyChanged(nameof(DriveCatalogVersion));
        NotifyScope();
        var context = _scopeSession.Current;
        _ = Task.Run(() => RecycleBin.Summarize(roots, RecycleBin.Query)).ContinueWith(task => OnUi(() =>
        {
            if (task.IsCompletedSuccessfully && ReferenceEquals(context, _scopeSession.Current))
            { TrashBytes = task.Result.Bytes; TrashItemCount = task.Result.Count; }
        }));
    }

    public async Task RefreshCurrentScopeAsync()
    {
        if (IsCleaning) return;
        CancelActiveScanBatch();
        InvalidateDuplicateCheck(clearMarkers: true);
        _scopeCache.Remove(Settings.SelectedDrive);
        InvalidateCleanScope();
        _scopeSession.Change(Settings.SelectedDrive, CreateScope());
        ActivateCleanScope(Settings.SelectedDrive);
        RestoreScopeSnapshot(Settings.SelectedDrive);
        RefreshDisk();
        await ScanEverythingAsync();
    }

    public void CancelScan()
    {
        var batch = CancelActiveScanBatch();
        if (batch is not null) ClearInterruptedSlots(batch);
        _scopeSession.Cancel();
        if (CachePhase == ScanPhase.Scanning) { ClearCategoryResults(CleanCategory.AppCaches); CachePhase = ScanPhase.NotScanned; }
        if (DevGlobalPhase == ScanPhase.Scanning) { ClearCategoryResults(CleanCategory.DevGlobalCaches); DevGlobalPhase = ScanPhase.NotScanned; }
        if (DevDeepPhase == ScanPhase.Scanning) { ClearCategoryResults(CleanCategory.DevDeep); DevDeepPhase = ScanPhase.NotScanned; }
        if (LargePhase == ScanPhase.Scanning) { InvalidateDuplicateCheck(clearMarkers: true); ClearCategoryResults(CleanCategory.LargeFiles); LargePhase = ScanPhase.NotScanned; }
        if (OneDrivePhase == ScanPhase.Scanning) { ClearCategoryResults(CleanCategory.OneDrive); OneDrivePhase = ScanPhase.NotScanned; }
        if (UninstallPhase == ScanPhase.Scanning) { ClearCategoryResults(CleanCategory.Uninstaller); UninstallPhase = ScanPhase.NotScanned; }
        if (OptimizationPhase == ScanPhase.Scanning) { ClearCategoryResults(CleanCategory.Optimization); OptimizationPhase = ScanPhase.NotScanned; }
        if (EverythingElsePhase == ScanPhase.Scanning) { ClearCategoryResults(CleanCategory.EverythingElse); EverythingElsePhase = ScanPhase.NotScanned; }
        _safeEstimate = null;
        SetScanNotice(ScanNotice.Stopped);
        ScanLabel = "";
        RefreshAllFilteredViews();
        NotifyTotals();
        NotifyScanState();
    }

    private void EnsureScanContext()
    {
        if (_scopeSession.Current.Token.IsCancellationRequested)
            _scopeSession.Change(Settings.SelectedDrive, CreateScope());
    }

    public void InvalidateAnalysis()
    {
        if (IsCleaning) return;
        CancelActiveScanBatch();
        InvalidateDuplicateCheck(clearMarkers: true);
        _scopeCache.Clear();
        InvalidateCleanScope();
        _scopeSession.Change(Settings.SelectedDrive, CreateScope());
        ActivateCleanScope(Settings.SelectedDrive);
        RestoreScopeSnapshot(Settings.SelectedDrive);
        NotifyScope();
    }

    private void NotifyScope()
    {
        OnPropertyChanged(nameof(ScopeTitle)); OnPropertyChanged(nameof(ScopeStatus));
        OnPropertyChanged(nameof(HasActiveDrives)); OnPropertyChanged(nameof(IsAllDrives));
        OnPropertyChanged(nameof(ScopeRevision));
    }

    public void SaveSettings() => AppData.Save("settings.json", Settings);
    public void ExcludePath(string path)
    {
        var full = PathScope.Normalize(path);
        if (full == null || IsCleaning) return;
        if (!Settings.ExcludedPaths.Contains(full, StringComparer.OrdinalIgnoreCase)) Settings.ExcludedPaths.Add(full);
        SaveSettings();
        CancelActiveScanBatch();
        InvalidateDuplicateCheck(clearMarkers: true);
        _scopeCache.Clear();
        _ = RefreshCurrentScopeAsync();
    }
}
