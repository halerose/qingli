using PurgeWin.Models;
using PurgeWin.Services;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    private readonly CleanupModeState _modeState = new();
    private bool _isRefreshingAfterClean;
#if PURGE_UX_TEST
    internal int TestSafeEstimateResetCount { get; private set; }
    internal bool TestRefreshingAfterClean { get => _isRefreshingAfterClean; set => _isRefreshingAfterClean = value; }
#endif

    public CleanupMode Mode => _modeState.Mode;
    public long ModeRevision => _modeState.ModeRevision;
    public bool CanSwitchMode => !(IsCleaning || IsScanning || _isRefreshingAfterClean || ActiveClean is not null
        || Volatile.Read(ref _homeCleanRequest) != 0);
    public event EventHandler? ModeSwitched;

    public bool TrySwitchMode(CleanupMode target)
    {
        bool blocked = !CanSwitchMode;
        if (!_modeState.TrySwitch(target, blocked, out bool changed)) return false;
        if (!changed) return true;
        CancelSafePreparation();
        ResetForModeSwitch();
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(ModeRevision));
        OnPropertyChanged(nameof(CanSwitchMode));
        ModeSwitched?.Invoke(this, EventArgs.Empty);
        return true;
    }

    internal ConfirmationSnapshot CaptureConfirmationSnapshot() =>
        ConfirmationSnapshot.Capture(ScopeRevision, CurrentScanContext, ModeRevision, Mode, PermanentPolicy.CategoryVersion);

    partial void OnIsCleaningChanged(bool value) => OnPropertyChanged(nameof(CanSwitchMode));
    partial void OnActiveCleanChanged(CleanProgress? value) => OnPropertyChanged(nameof(CanSwitchMode));

    private bool _refreshingRestrictions;

    internal void RefreshModeRestrictions()
    {
        var safe = Mode == CleanupMode.Safe;
        PermanentIntent? intent = safe
            ? new PermanentIntent(CleanupOrigin.InteractiveCleanHome, CleanupMode.Safe, ModeRevision,
                CreateScope(), PermanentPolicy.CategoryVersion, CurrentEdgeIdleState)
            : null;
        bool cacheChanged = false, devChanged = false;
        // Restrictions can clear selections synchronously. Publish only the final state.
        _refreshingRestrictions = true;
        try
        {
            foreach (var item in CacheItems)
            {
                var reason = intent is null ? PermanentSkipReason.None
                    : PermanentCleanPlanner.ClassifyCacheEntry(item.Entry, item.Paths, item.CleanupTargets,
                        item.Bytes, CurrentEdgeIdleState, intent);
                if (item.PermanentRestriction == reason) continue;
                var wasSelectable = item.CanSelect;
                item.PermanentRestriction = reason;
                cacheChanged |= wasSelectable != item.CanSelect;
            }
            foreach (var item in DevItems)
            {
                var reason = intent is null ? PermanentSkipReason.None
                    : PermanentCleanPlanner.ClassifyDevEntry(item.Id, item.Level,
                        ToPermanentSection(item.Section), item.Paths, item.CleanupTargets, item.Bytes, intent);
                if (item.PermanentRestriction == reason) continue;
                var wasSelectable = item.CanSelect;
                item.PermanentRestriction = reason;
                devChanged |= wasSelectable != item.CanSelect;
            }
        }
        finally
        {
            _refreshingRestrictions = false;
        }
        if (cacheChanged)
        {
            NotifySelection();
            OnPropertyChanged(nameof(SafeCacheFilterCount));
            OnPropertyChanged(nameof(SafeCacheFilterBytes));
        }
        if (devChanged) NotifyDevSelection();
    }

    internal void ApplyCacheModeRestriction(CacheItem item)
    {
        PermanentSkipReason reason;
        if (Mode != CleanupMode.Safe)
            reason = PermanentSkipReason.None;
        else
        {
            var intent = new PermanentIntent(CleanupOrigin.InteractiveCleanHome, CleanupMode.Safe, ModeRevision,
                CreateScope(), PermanentPolicy.CategoryVersion, CurrentEdgeIdleState);
            reason = PermanentCleanPlanner.ClassifyCacheEntry(item.Entry, item.Paths, item.CleanupTargets,
                item.Bytes, CurrentEdgeIdleState, intent);
        }
        if (item.PermanentRestriction != reason) item.PermanentRestriction = reason;
    }

    internal void ApplyDevModeRestriction(DevItem item)
    {
        PermanentSkipReason reason;
        if (Mode != CleanupMode.Safe)
            reason = PermanentSkipReason.None;
        else
        {
            var intent = new PermanentIntent(CleanupOrigin.InteractiveCleanHome, CleanupMode.Safe, ModeRevision,
                CreateScope(), PermanentPolicy.CategoryVersion, CurrentEdgeIdleState);
            reason = PermanentCleanPlanner.ClassifyDevEntry(item.Id, item.Level,
                ToPermanentSection(item.Section), item.Paths, item.CleanupTargets, item.Bytes, intent);
        }
        if (item.PermanentRestriction != reason) item.PermanentRestriction = reason;
    }

    private void ResetForModeSwitch()
    {
        ActiveClean = null;
        InvalidateDuplicateCheck(clearMarkers: true);
        ClearSelections();
        ClearScopeSnapshotSelections();
        CurrentFilter = SafetyFilter.Safe;
        CurrentSort = SortOrder.Largest;
        IsAllSelected = false;
        DevFilter = DevSectionFilter.GlobalCache;
        DevSort = SortOrder.Largest;
        IsAllDevSelected = false;
        LargeCategory = LargeFileCategory.All;
        LargeMinBytes = LargeFileScannerThreshold;
        LargeMinAgeDays = 0;
        LargeSearchQuery = "";
        UninstallSubTab = UninstallerSubTab.InstalledApps;
        UninstallSearchQuery = "";
        UninstallSortOption = AppSortOption.Largest;
        OneDriveStateFilter = OneDriveFilter.All;
        OneDriveSearchQuery = "";
        OneDriveSort = SortOrder.Largest;
        IsAllOneDriveSelected = false;
        OptimizationSubTab = OptimizationSubTab.StartupApps;
        StartupSearchQuery = "";
        _safeEstimate = null;
#if PURGE_UX_TEST
        TestSafeEstimateResetCount++;
#endif
        ShowCelebration = false;
        LastCleanOutcome = null;
        RefreshAllFilteredViews();
        RefreshAutomaticCleanupEstimate();
        NotifyTotals();
    }
}
