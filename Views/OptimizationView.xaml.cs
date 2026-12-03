using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PurgeWin.Controls;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class OptimizationView : UserControl
{
    private PurgeStore Store => PurgeStore.Shared;
    private bool _syncingStartupToggle;
    private bool _startupChangeFailed;

    public OptimizationView()
    {
        InitializeComponent();
        StartupListView.ItemsSource = Store.FilteredStartupItems;
        MaintenanceListView.ItemsSource = Store.MaintenanceTasks;
        foreach (var task in Store.MaintenanceTasks)
            task.PropertyChanged += (_, _) => SyncUi();
        Store.PropertyChanged += (_, _) => SyncUi();
        Store.FilteredStartupItems.CollectionChanged += (_, _) => SyncUi();
        Loc.LanguageChanged += () => { Store.RefreshOptimizationLocalization(); SyncUi(); };
        ThemeBrushes.ThemeChanged += () => { Store.RefreshOptimizationLocalization(); SyncUi(); };
        if (Store.StartupItems.Count == 0 && Store.OptimizationPhase == ScanPhase.NotScanned)
            _ = Store.ScanOptimizationAsync();
        SyncUi();
    }

    private void SyncUi()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(SyncUi); return; }
        PageTitle.Text = Loc.T("Optimisation", "Optimization");
        SubtitleText.Text = Store.OptimizationSubtitle;

        ScanBtn.IsBusy = Store.OptimizationPhase == ScanPhase.Scanning;
        ScanBtn.Content = Store.OptimizationPhase == ScanPhase.Scanning
            ? Loc.T("Analyse en cours…", "Scanning…")
            : Loc.T("Actualiser", "Refresh");
        ScanBtn.IsEnabled = !Store.IsCleaning && !Store.IsScanning && !Store.IsChangingStartup;

        int selTasks = Store.SelectedMaintenanceCount;
        RunMaintenanceBtn.IsBusy = Store.IsCleaning;
        RunMaintenanceBtn.Content = Store.IsCleaning
            ? (!string.IsNullOrWhiteSpace(Store.CleaningLabel) ? Store.CleaningLabel : Loc.T("Maintenance en cours…", "Running maintenance…"))
            : selTasks > 0
                ? Loc.Format($"Exécuter la maintenance ({selTasks})", $"Run maintenance ({selTasks})")
                : Loc.T("Exécuter la maintenance", "Run maintenance");
        RunMaintenanceBtn.IsEnabled = !Store.IsCleaning && !Store.IsScanning && selTasks > 0;

        bool isStartup = Store.OptimizationSubTab == OptimizationSubTab.StartupApps;
        TabStartupBtn.Content = $"{Loc.T("Applications au démarrage", "Startup Apps")} ({Store.StartupItems.Count})";
        TabMaintenanceBtn.Content = $"{Loc.T("Maintenance système", "System Maintenance")} ({Store.MaintenanceTasks.Count})";
        TabStartupBtn.Variant = isStartup ? PurgeButtonVariant.Secondary : PurgeButtonVariant.Ghost;
        TabMaintenanceBtn.Variant = !isStartup ? PurgeButtonVariant.Secondary : PurgeButtonVariant.Ghost;

        SearchBox.Visibility = isStartup ? Visibility.Visible : Visibility.Collapsed;
        SearchBox.PlaceholderText = Loc.T("Rechercher une application…", "Search startup apps…");

        if (!isStartup)
            ToolbarHint.Text = Loc.T("Actions sûres et réversibles pour accélérer Windows et rafraîchir les caches système.",
                "Safe, non-destructive tasks to speed up Windows and refresh system caches.");
        else if (_startupChangeFailed)
            ToolbarHint.Text = Loc.T("Impossible de modifier ce démarrage. Actualisez la liste ou utilisez les paramètres de Windows.",
                "Could not change this startup setting. Refresh the list or use Windows Settings.");
        else
            ToolbarHint.Text = Loc.T("Gérez les applications qui s’exécutent à l’ouverture de session Windows.",
                "Manage apps that run when you sign in to Windows.");

        StartupListView.Visibility = isStartup && Store.FilteredStartupItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        StartupListView.IsHitTestVisible = !Store.IsChangingStartup && Store.OptimizationPhase != ScanPhase.Scanning;
        MaintenanceListView.Visibility = !isStartup ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = isStartup && Store.FilteredStartupItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = Store.OptimizationPhase == ScanPhase.Scanning
            ? Loc.T("Inspection du démarrage Windows…", "Inspecting Windows startup…")
            : Loc.T("Aucune application au démarrage", "No startup applications found");
        EmptySubtitle.Text = Loc.T(
            "Aucune application de démarrage correspondante.",
            "No matching startup apps found.");
    }

    private void OnScanClick(object sender, RoutedEventArgs e)
    {
        _startupChangeFailed = false;
        _ = Store.ScanOptimizationAsync();
    }

    private async void OnRunSelectedMaintenanceClick(object sender, RoutedEventArgs e)
    {
        if (Store.OptimizationSubTab != OptimizationSubTab.Maintenance)
        {
            Store.OptimizationSubTab = OptimizationSubTab.Maintenance;
            SyncUi();
        }
        await Store.RunSelectedMaintenanceAsync();
    }

    private void OnTabStartupClick(object sender, RoutedEventArgs e)
    {
        Store.OptimizationSubTab = OptimizationSubTab.StartupApps;
        SyncUi();
    }

    private void OnTabMaintenanceClick(object sender, RoutedEventArgs e)
    {
        Store.OptimizationSubTab = OptimizationSubTab.Maintenance;
        SyncUi();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        Store.StartupSearchQuery = SearchBox.Text ?? "";
        Store.ApplyOptimizationFilter();
    }

    private void OnStartupToggleLoaded(object sender, RoutedEventArgs e) =>
        SyncStartupToggle((ToggleSwitch)sender);

    private void OnStartupToggleContextChanged(FrameworkElement sender, DataContextChangedEventArgs e) =>
        SyncStartupToggle((ToggleSwitch)sender);

    private void SyncStartupToggle(ToggleSwitch toggle)
    {
        bool wasSyncing = _syncingStartupToggle;
        _syncingStartupToggle = true;
        try
        {
            toggle.IsOn = toggle.DataContext is StartupAppItem { IsEnabled: true };
        }
        finally
        {
            _syncingStartupToggle = wasSyncing;
        }
    }

    private async void OnStartupItemToggled(object sender, RoutedEventArgs e)
    {
        if (_syncingStartupToggle || sender is not ToggleSwitch { IsLoaded: true, IsEnabled: true, DataContext: StartupAppItem item } toggle
            || item.IsEnabled == toggle.IsOn)
            return;
        _startupChangeFailed = false;
        var enabled = toggle.IsOn;
        SyncStartupToggle(toggle);
        var result = await Store.ToggleStartupAppAsync(item, enabled);
        SyncStartupToggle(toggle);
        if (StartupListView.ContainerFromItem(item) is ListViewItem { ContentTemplateRoot: FrameworkElement row }
            && row.FindName("StartupToggle") is ToggleSwitch current && !ReferenceEquals(current, toggle))
            SyncStartupToggle(current);
        _startupChangeFailed = result == StartupChangeResult.Failed;
        SyncUi();
    }

    private async void OnOpenStartupSettingsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:startupapps")))
                return;
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            System.Diagnostics.Debug.WriteLine($"Could not open Windows startup settings: {ex.Message}");
        }

        if (XamlRoot is { } root)
        {
            await new ContentDialog
            {
                XamlRoot = root,
                Content = Loc.T("Impossible d’ouvrir les paramètres de démarrage de Windows.",
                    "Could not open Windows startup settings."),
                CloseButtonText = "OK",
            }.ShowAsync();
        }
    }

    private async void OnRunSingleTaskClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MaintenanceTaskItem task })
            await Store.RunSingleMaintenanceAsync(task);
    }

    private void OnRevealClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path } && !string.IsNullOrWhiteSpace(path))
            ExplorerReveal.Show(path);
    }

    private void OnRowPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border border)
            border.BorderBrush = ThemeBrushes.Get("ActionPrimary");
    }

    private void OnRowPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border border)
            border.BorderBrush = ThemeBrushes.Get("Hairline");
    }
}
