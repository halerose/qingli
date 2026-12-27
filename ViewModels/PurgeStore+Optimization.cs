using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    public ObservableCollection<StartupAppItem> StartupItems { get; } = new BulkObservableCollection<StartupAppItem>();
    public ObservableCollection<StartupAppItem> FilteredStartupItems { get; } = [];
    public ObservableCollection<StartupGroupItem> FilteredStartupGroups { get; } = [];
    public ObservableCollection<MaintenanceTaskItem> MaintenanceTasks { get; } =
        new(MaintenanceRunner.CreateDefaultTasks());

    [ObservableProperty] public partial ScanPhase OptimizationPhase { get; set; }
    [ObservableProperty] public partial OptimizationSubTab OptimizationSubTab { get; set; } = OptimizationSubTab.StartupApps;
    [ObservableProperty] public partial string StartupSearchQuery { get; set; } = "";
    [ObservableProperty] public partial bool IsChangingStartup { get; private set; }

    private void OnStartupItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        NotifyOptimizationChanged();

    private void ClearStartupItems()
    {
        foreach (var item in StartupItems) item.PropertyChanged -= OnStartupItemPropertyChanged;
        StartupItems.Clear();
    }

    public int EnabledStartupCount => StartupItems.Count(i => i.HasKnownState && i.IsEnabled);
    public int DisabledStartupCount => StartupItems.Count(i => i.HasKnownState && !i.IsEnabled);
    public int SelectedMaintenanceCount => MaintenanceTasks.Count(t => t.IsSelected);

    public string OptimizationSubtitle => StartupItems.Count == 0 && OptimizationPhase != ScanPhase.Done
        ? EmptyScanText(OptimizationPhase)
        : Loc.Format(
            $"{EnabledStartupCount} active{(EnabledStartupCount > 1 ? "s" : "")} au démarrage · {DisabledStartupCount} désactivée{(DisabledStartupCount > 1 ? "s" : "")} · {MaintenanceTasks.Count} outils système",
            $"{EnabledStartupCount} enabled at login · {DisabledStartupCount} disabled · {MaintenanceTasks.Count} system tasks");

    public Task ScanOptimizationAsync() => IsChangingStartup
        ? Task.CompletedTask
        : ScanSingleSlotAsync(CleanCategory.Optimization);

    public void ApplyOptimizationFilter()
    {
        var q = StartupSearchQuery.Trim();
        var items = StartupItems.AsEnumerable();
        if (!string.IsNullOrEmpty(q))
        {
            items = items.Where(i =>
                i.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Command.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.ExecutablePath?.Contains(q, StringComparison.OrdinalIgnoreCase) == true ||
                (i.IsPackagedTask &&
                    (i.PackageFamilyName?.Contains(q, StringComparison.OrdinalIgnoreCase) == true ||
                     i.ValueName.Contains(q, StringComparison.OrdinalIgnoreCase))));
        }
        FilteredStartupItems.Clear();
        foreach (var item in items) FilteredStartupItems.Add(item);

        FilteredStartupGroups.Clear();
        foreach (var group in StartupSourceGrouping.OrderedGroups)
        {
            var groupItem = new StartupGroupItem { Group = group };
            foreach (var item in FilteredStartupItems)
            {
                if (StartupSourceGrouping.GroupFor(item.SourceKind) == group)
                    groupItem.Items.Add(item);
            }
            if (groupItem.Items.Count > 0)
                FilteredStartupGroups.Add(groupItem);
        }
        NotifyOptimizationChanged();
    }

    internal async Task<StartupChangeResult> ToggleStartupAppAsync(StartupAppItem item, bool enabled)
    {
        if (item.IsEnabled == enabled) return StartupChangeResult.Applied;
        if (IsChangingStartup || OptimizationPhase == ScanPhase.Scanning) return StartupChangeResult.Cancelled;

        IsChangingStartup = true;
        try
        {
            var result = await StartupManagerService.SetStartupEnabledAsync(item, enabled);
            if (result == StartupChangeResult.Applied) item.IsEnabled = enabled;
            return result;
        }
        finally
        {
            IsChangingStartup = false;
        }
    }

    public async Task RunSingleMaintenanceAsync(MaintenanceTaskItem task)
    {
        if (!TryReserveWriteOperation()) return;
        using var writeOwnership = EnterWriteOwnership();
        try
        {
            var context = _scopeSession.Current;
            var modeRevision = ModeRevision;
            IsCleaning = true;
            CleaningLabel = task.Title;
            NotifyScope();
            using var duplicateSuspension = SuspendDuplicateCheck();
            await CancelAndWaitDuplicateCheckAsync();
            if (!IsWriteOperationConditionValid(context, modeRevision)
                || !MaintenanceTasks.Contains(task))
                return;
            try { await WaitForWriteLeasesDrainedAsync(context.Token); }
            catch (OperationCanceledException) { return; }
            if (!IsWriteOperationConditionValid(context, modeRevision)
                || !MaintenanceTasks.Contains(task))
                return;
            var (freed, _) = await MaintenanceRunner.RunTaskAsync(task);
            if (freed > 0)
                RecordOutcome(new CleanOutcome(freed, 1, [task.Title], [], IsMaintenance: true,
                    Action: CleanAction.Maintenance, MovedEstimatedBytes: freed), "optimization");
            RefreshDisk();
        }
        finally
        {
            ReleaseWriteOperationState(null, optimizationChanged: true);
        }
    }

    public async Task RunSelectedMaintenanceAsync()
    {
        var picked = MaintenanceTasks.Where(t => t.IsSelected).ToList();
        if (picked.Count == 0 || !TryReserveWriteOperation()) return;
        using var writeOwnership = EnterWriteOwnership();
        long totalFreed = 0;
        int okCount = 0;
        var completed = new List<string>();
        try
        {
            var context = _scopeSession.Current;
            var modeRevision = ModeRevision;
            IsCleaning = true;
            NotifyScope();
            using var duplicateSuspension = SuspendDuplicateCheck();
            await CancelAndWaitDuplicateCheckAsync();
            if (!IsWriteOperationConditionValid(context, modeRevision)
                || !picked.All(task => task.IsSelected && MaintenanceTasks.Contains(task)))
                return;
            try { await WaitForWriteLeasesDrainedAsync(context.Token); }
            catch (OperationCanceledException) { return; }
            if (!IsWriteOperationConditionValid(context, modeRevision)
                || !picked.All(task => task.IsSelected && MaintenanceTasks.Contains(task)))
                return;
            for (int i = 0; i < picked.Count; i++)
            {
                var task = picked[i];
                CleaningLabel = $"{task.Title} ({i + 1}/{picked.Count})…";
                var (freed, ok) = await MaintenanceRunner.RunTaskAsync(task);
                totalFreed += freed;
                if (ok) { okCount++; completed.Add(task.Title); }
            }
            if (totalFreed > 0)
                RecordOutcome(new CleanOutcome(totalFreed, okCount, completed, [], IsMaintenance: true,
                    Action: CleanAction.Maintenance, MovedEstimatedBytes: totalFreed), "optimization");
            RefreshDisk();
        }
        finally
        {
            ReleaseWriteOperationState(null, optimizationChanged: true);
        }
    }

    public void RefreshOptimizationLocalization()
    {
        foreach (var item in StartupItems) item.RefreshLocalizedText();
        foreach (var group in FilteredStartupGroups) group.RefreshLocalizedText();
        foreach (var task in MaintenanceTasks) task.RefreshLocalizedText();
        NotifyOptimizationChanged();
    }

    public void NotifyOptimizationChanged()
    {
        OnPropertyChanged(nameof(EnabledStartupCount));
        OnPropertyChanged(nameof(DisabledStartupCount));
        OnPropertyChanged(nameof(SelectedMaintenanceCount));
        OnPropertyChanged(nameof(OptimizationSubtitle));
    }
}
