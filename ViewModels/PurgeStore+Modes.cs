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
    public event EventHandler? ModeSwitched;

    public bool TrySwitchMode(CleanupMode target)
    {
        bool blocked = IsCleaning || IsScanning || _isRefreshingAfterClean || ActiveClean is not null;
        if (!_modeState.TrySwitch(target, blocked, out bool changed)) return false;
        if (!changed) return true;
        ResetForModeSwitch();
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(ModeRevision));
        ModeSwitched?.Invoke(this, EventArgs.Empty);
        return true;
    }

    internal ConfirmationSnapshot CaptureConfirmationSnapshot() =>
        ConfirmationSnapshot.Capture(ScopeRevision, CurrentScanContext, ModeRevision, Mode, PermanentPolicy.CategoryVersion);

    private void ResetForModeSwitch()
    {
        ActiveClean = null;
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
