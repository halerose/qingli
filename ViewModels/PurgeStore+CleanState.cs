using PurgeWin.Services;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    private readonly CleanStateLedger _cleanState = new();
    private bool _aggregatingPhases;

    public CleanHomeState CleanHome => _cleanState.BuildHomeState(ScopeRevision);
    public CleanCategoryState GetCleanCategoryState(CleanCategory category) => _cleanState.Get(category);
    public bool CanViewCleanCategory(CleanCategory category) => _cleanState.Get(category).CanView;
    public bool CanAutoCleanCategory(CleanCategory category) => _cleanState.Get(category).CanAutoClean;
    public bool CanViewCleanEstimate => CanViewCleanCategory(CleanCategory.AppCaches) && CanViewCleanCategory(CleanCategory.DevGlobalCaches);
    public bool CanAutoCleanSafeItems => CanAutoCleanCategory(CleanCategory.AppCaches) && CanAutoCleanCategory(CleanCategory.DevGlobalCaches);

    internal void ActivateCleanScope(string scopeKey) =>
        _cleanState.SetActiveScope(scopeKey, _scopeSession.Current.Generation > 0 ? GetScopeVolumeKeys(_scopeSession.Current) : null);

    internal void InvalidateCleanScope()
    {
        _cleanState.InvalidateScope(Settings.SelectedDrive);
        if (_scopeSession.Current.Generation > 0)
            _cleanState.InvalidateVolumes(GetScopeVolumeKeys(_scopeSession.Current));
    }

    internal void InvalidateCleanVolumes(IEnumerable<string> volumeKeys, IEnumerable<CleanCategory>? categories = null) =>
        _cleanState.InvalidateVolumes(volumeKeys, categories);

    internal ScanVersionStamp BeginCleanScan(string scopeKey, CleanCategory category) =>
        _cleanState.BeginScan(scopeKey, category);

    internal ScanVersionStamp BeginCleanScan(string scopeKey, string volumeKey, CleanCategory category) =>
        _cleanState.BeginScan(scopeKey, volumeKey, category);

    internal bool IsCurrentCleanScan(ScanVersionStamp stamp) => _cleanState.IsCurrent(stamp);

    internal bool PublishCleanScan(ScanVersionStamp stamp, bool complete, bool cleanable) =>
        _cleanState.TryPublish(stamp, complete, cleanable);

    internal bool TryGetCurrentCleanStamp(CleanCategory category, out ScanVersionStamp stamp) =>
        _cleanState.TryGetCurrentStamp(category, out stamp);

    internal bool TryGetCurrentCleanStamp(CleanCategory category, string volumeKey, out ScanVersionStamp stamp) =>
        _cleanState.TryGetCurrentStamp(category, volumeKey, out stamp);

    internal bool TryGetCompletedScanVector(string scopeKey, IEnumerable<string> volumeKeys,
        IEnumerable<CleanCategory> categories, out ScanVersionVector vector) =>
        _cleanState.TryGetCompletedVector(scopeKey, volumeKeys, categories, out vector);

    internal bool TryGetCurrentCompletedStamps(CleanCategory category, out IReadOnlyList<ScanVersionStamp> stamps)
    {
        var result = new List<ScanVersionStamp>();
        foreach (var volumeKey in GetScopeVolumeKeys(_scopeSession.Current))
        {
            if (!TryGetCurrentCleanStamp(category, volumeKey, out var stamp)) { stamps = []; return false; }
            result.Add(stamp);
        }
        stamps = result;
        return result.Count > 0;
    }

    private static bool IsCleanableCategory(CleanCategory category) =>
        category is CleanCategory.AppCaches or CleanCategory.DevGlobalCaches;

    private void SyncCleanPhase(CleanCategory category, ScanPhase phase)
    {
        if (_aggregatingPhases) return;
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
        var volumes = GetScopeVolumeKeys(_scopeSession.Current);
        if (category == CleanCategory.DevTools)
        {
            if (phase == ScanPhase.Done)
            {
                TestPublishCleanSlot(CleanCategory.DevGlobalCaches);
                TestPublishCleanSlot(CleanCategory.DevDeep);
            }
            else
            {
                foreach (var volume in volumes)
                {
                    SetVolumePhase(volume, CleanCategory.DevGlobalCaches, phase);
                    SetVolumePhase(volume, CleanCategory.DevDeep, phase);
                }
                DevGlobalPhase = phase;
                DevDeepPhase = phase;
                NotifyScanState();
            }
            return;
        }
        if (phase == ScanPhase.Done) TestPublishCleanSlot(category);
        else
        {
            foreach (var volume in volumes) SetVolumePhase(volume, category, phase);
            SetSlotPhase(category, phase);
            NotifyScanState();
        }
    }

    internal void TestPublishCleanSlot(CleanCategory category)
    {
        var context = _scopeSession.Current;
        var volumes = GetScopeVolumeKeys(context);
        if (volumes.Count == 0) volumes = [context.Key];
        var effective = category == CleanCategory.DevTools ? CleanCategory.DevGlobalCaches : category;
        if (category == CleanCategory.DevTools) TestPublishCleanSlot(CleanCategory.DevDeep);
        foreach (var volumeKey in volumes)
        {
            var stamp = BeginCleanScan(context.Key, volumeKey, effective);
            PublishCleanScan(stamp, complete: true, cleanable: IsCleanableCategory(effective));
            SetVolumePhase(volumeKey, effective, ScanPhase.Done);
        }
        _aggregatingPhases = true;
        try { SetSlotPhase(category, ScanPhase.Done); }
        finally { _aggregatingPhases = false; }
        NotifyScanState();
    }
#endif
}
