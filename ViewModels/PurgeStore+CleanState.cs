using PurgeWin.Services;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    private readonly CleanStateLedger _cleanState = new();

    public CleanHomeState CleanHome => _cleanState.BuildHomeState(ScopeRevision);
    public CleanCategoryState GetCleanCategoryState(CleanCategory category) => _cleanState.Get(category);
    public bool CanViewCleanCategory(CleanCategory category) => _cleanState.Get(category).CanView;
    public bool CanAutoCleanCategory(CleanCategory category) => _cleanState.Get(category).CanAutoClean;
    public bool CanViewCleanEstimate => CanViewCleanCategory(CleanCategory.AppCaches) && CanViewCleanCategory(CleanCategory.DevTools);
    public bool CanAutoCleanSafeItems => CanAutoCleanCategory(CleanCategory.AppCaches) && CanAutoCleanCategory(CleanCategory.DevTools);

    internal void ActivateCleanScope(string scopeKey) => _cleanState.SetActiveScope(scopeKey);
    internal void InvalidateCleanScope() => _cleanState.InvalidateScope(Settings.SelectedDrive);
    internal ScanVersionStamp BeginCleanScan(string scopeKey, CleanCategory category) => _cleanState.BeginScan(scopeKey, category);
    internal bool IsCurrentCleanScan(ScanVersionStamp stamp) => _cleanState.IsCurrent(stamp);
    internal bool PublishCleanScan(ScanVersionStamp stamp, bool complete, bool cleanable) =>
        _cleanState.TryPublish(stamp, complete, cleanable);

    private static bool IsCleanableCategory(CleanCategory category) =>
        category is CleanCategory.AppCaches or CleanCategory.DevTools;

    private void SyncCleanPhase(CleanCategory category, ScanPhase phase)
    {
        if (phase == ScanPhase.Scanning)
        {
            // A new scan round immediately invalidates the completed snapshot
            // for this drive so leaving and returning cannot revive old results.
            _scopeCache.Remove(_scopeSession.Current.Key);
            _cleanState.ClearCurrent(category);
            return;
        }
        if (phase == ScanPhase.Done)
            _cleanState.PublishCurrent(category, complete: true, cleanable: IsCleanableCategory(category));
        else
            _cleanState.ClearCurrent(category);
    }

    private void SyncCleanStateFromPhases()
    {
        SyncCleanPhase(CleanCategory.AppCaches, CachePhase);
        SyncCleanPhase(CleanCategory.DevTools, DevPhase);
        SyncCleanPhase(CleanCategory.LargeFiles, LargePhase);
        SyncCleanPhase(CleanCategory.OneDrive, OneDrivePhase);
        SyncCleanPhase(CleanCategory.Uninstaller, UninstallPhase);
        SyncCleanPhase(CleanCategory.Optimization, OptimizationPhase);
        SyncCleanPhase(CleanCategory.EverythingElse, EverythingElsePhase);
    }

    partial void OnCachePhaseChanged(ScanPhase value) => SyncCleanPhase(CleanCategory.AppCaches, value);
    partial void OnDevPhaseChanged(ScanPhase value) => SyncCleanPhase(CleanCategory.DevTools, value);
    partial void OnLargePhaseChanged(ScanPhase value) => SyncCleanPhase(CleanCategory.LargeFiles, value);
    partial void OnOneDrivePhaseChanged(ScanPhase value) => SyncCleanPhase(CleanCategory.OneDrive, value);
    partial void OnUninstallPhaseChanged(ScanPhase value) => SyncCleanPhase(CleanCategory.Uninstaller, value);
    partial void OnOptimizationPhaseChanged(ScanPhase value) => SyncCleanPhase(CleanCategory.Optimization, value);
    partial void OnEverythingElsePhaseChanged(ScanPhase value) => SyncCleanPhase(CleanCategory.EverythingElse, value);
}
