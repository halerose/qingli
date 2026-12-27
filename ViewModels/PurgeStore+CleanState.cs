using PurgeWin.Services;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    private readonly CleanStateLedger _cleanState = new();

    public CleanHomeState CleanHome => _cleanState.BuildHomeState(ScopeRevision);
    public CleanCategoryState GetCleanCategoryState(CleanCategory category) => _cleanState.Get(category);
    public bool CanViewCleanCategory(CleanCategory category) => _cleanState.Get(category).CanView;
    public bool CanAutoCleanCategory(CleanCategory category) => _cleanState.Get(category).CanAutoClean;
    public bool CanViewCleanEstimate => CanViewCleanCategory(CleanCategory.AppCaches) && CanViewCleanCategory(CleanCategory.DevGlobalCaches);
    public bool CanAutoCleanSafeItems => CanAutoCleanCategory(CleanCategory.AppCaches) && CanAutoCleanCategory(CleanCategory.DevGlobalCaches);

    internal void ActivateCleanScope(string scopeKey) => _cleanState.SetActiveScope(scopeKey);
    internal void InvalidateCleanScope() => _cleanState.InvalidateScope(Settings.SelectedDrive);
    internal ScanVersionStamp BeginCleanScan(string scopeKey, CleanCategory category) => _cleanState.BeginScan(scopeKey, category);
    internal bool IsCurrentCleanScan(ScanVersionStamp stamp) => _cleanState.IsCurrent(stamp);
    internal bool PublishCleanScan(ScanVersionStamp stamp, bool complete, bool cleanable) =>
        _cleanState.TryPublish(stamp, complete, cleanable);
    internal bool TryGetCurrentCleanStamp(CleanCategory category, out ScanVersionStamp stamp) =>
        _cleanState.TryGetCurrentStamp(category, out stamp);

    private static bool IsCleanableCategory(CleanCategory category) =>
        category is CleanCategory.AppCaches or CleanCategory.DevGlobalCaches;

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
        if (phase != ScanPhase.Done)
            _cleanState.ClearCurrent(category);
    }

    partial void OnCachePhaseChanged(ScanPhase value) => SyncCleanPhase(CleanCategory.AppCaches, value);
    partial void OnDevGlobalPhaseChanged(ScanPhase value)
    {
        SyncCleanPhase(CleanCategory.DevGlobalCaches, value);
        OnPropertyChanged(nameof(DevPhase));
    }
    partial void OnDevDeepPhaseChanged(ScanPhase value)
    {
        SyncCleanPhase(CleanCategory.DevDeep, value);
        OnPropertyChanged(nameof(DevPhase));
    }
    partial void OnLargePhaseChanged(ScanPhase value) => SyncCleanPhase(CleanCategory.LargeFiles, value);
    partial void OnOneDrivePhaseChanged(ScanPhase value) => SyncCleanPhase(CleanCategory.OneDrive, value);
    partial void OnUninstallPhaseChanged(ScanPhase value) => SyncCleanPhase(CleanCategory.Uninstaller, value);
    partial void OnOptimizationPhaseChanged(ScanPhase value) => SyncCleanPhase(CleanCategory.Optimization, value);
    partial void OnEverythingElsePhaseChanged(ScanPhase value) => SyncCleanPhase(CleanCategory.EverythingElse, value);

#if PURGE_UX_TEST
    internal void TestSetSlotPhase(CleanCategory category, ScanPhase phase)
    {
        if (category == CleanCategory.DevTools)
        {
            if (phase == ScanPhase.Done)
            {
                TestPublishCleanSlot(CleanCategory.DevGlobalCaches);
                TestPublishCleanSlot(CleanCategory.DevDeep);
            }
            else
            {
                DevGlobalPhase = phase;
                DevDeepPhase = phase;
                NotifyScanState();
            }
            return;
        }
        if (phase == ScanPhase.Done) TestPublishCleanSlot(category);
        else
        {
            SetSlotPhase(category, phase);
            NotifyScanState();
        }
    }

    internal void TestPublishCleanSlot(CleanCategory category)
    {
        var stamp = BeginCleanScan(_scopeSession.Current.Key, category);
        SetSlotPhase(category, ScanPhase.Done);
        PublishCleanScan(stamp, complete: true, cleanable: IsCleanableCategory(category));
        NotifyScanState();
    }
#endif
}
