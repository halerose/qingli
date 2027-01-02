using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PurgeWin.Controls;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class StartupRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate HeaderTemplate { get; set; } = null!;
    public DataTemplate RowTemplate { get; set; } = null!;

    protected override DataTemplate SelectTemplateCore(object item) =>
        item is StartupGroupItem ? HeaderTemplate : RowTemplate;

    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) =>
        SelectTemplateCore(item);
}

public sealed partial class OptimizationView : UserControl
{
    private PurgeStore Store => PurgeStore.Shared;
    private bool _syncingStartupToggle;
    private bool _startupChangeFailed;
    private bool _subscribed;

    public OptimizationView()
    {
        InitializeComponent();
        StartupListView.ItemsSource = Store.FilteredStartupRows;
        MaintenanceListView.ItemsSource = Store.MaintenanceTasks;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        if (Store.StartupItems.Count == 0 && Store.OptimizationPhase == ScanPhase.NotScanned)
            _ = Store.ScanOptimizationAsync();
        SyncUi();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Subscribe();
        Store.RefreshOptimizationLocalization();
        SyncUi();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Unsubscribe();

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        Store.PropertyChanged += OnStorePropertyChanged;
        Store.FilteredStartupRows.CollectionChanged += OnFilteredCollectionChanged;
        Store.MaintenanceTasks.CollectionChanged += OnFilteredCollectionChanged;
        foreach (var task in Store.MaintenanceTasks) task.PropertyChanged += OnItemPropertyChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        ThemeBrushes.ThemeChanged += OnThemeChanged;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        Store.PropertyChanged -= OnStorePropertyChanged;
        Store.FilteredStartupRows.CollectionChanged -= OnFilteredCollectionChanged;
        Store.MaintenanceTasks.CollectionChanged -= OnFilteredCollectionChanged;
        foreach (var task in Store.MaintenanceTasks) task.PropertyChanged -= OnItemPropertyChanged;
        Loc.LanguageChanged -= OnLanguageChanged;
        ThemeBrushes.ThemeChanged -= OnThemeChanged;
    }

    private void OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e) => SyncUi();
    private void OnFilteredCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncUi();
    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e) => SyncUi();

    private void OnLanguageChanged()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(OnLanguageChanged); return; }
        Store.RefreshOptimizationLocalization();
        SyncUi();
    }

    private void OnThemeChanged()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(OnThemeChanged); return; }
        Store.RefreshOptimizationLocalization();
        SyncUi();
    }

    private void SyncUi()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(SyncUi); return; }
        PageTitle.Text = Loc.T("Optimisation", "Optimization & Startup", "优化与启动");
        SubtitleText.Text = Store.OptimizationSubtitle;

        bool isStartup = Store.OptimizationSubTab == OptimizationSubTab.StartupApps;

        ScanBtn.IsBusy = Store.OptimizationPhase == ScanPhase.Scanning;
        ScanBtn.Content = Store.OptimizationPhase == ScanPhase.Scanning
            ? Loc.T("Analyse en cours…", "Scanning…")
            : Loc.T("Actualiser", "Refresh");
        ScanBtn.IsEnabled = !Store.IsCleaning && !Store.IsScanning && !Store.IsChangingStartup;

        int selTasks = Store.SelectedMaintenanceCount;
        RunMaintenanceBtn.Visibility = isStartup ? Visibility.Collapsed : Visibility.Visible;
        RunMaintenanceBtn.IsBusy = Store.IsCleaning;
        RunMaintenanceBtn.Content = Store.IsCleaning
            ? (!string.IsNullOrWhiteSpace(Store.CleaningLabel) ? Store.CleaningLabel : Loc.T("Maintenance en cours…", "Running maintenance…"))
            : selTasks > 0
                ? Loc.Format($"Exécuter la maintenance ({selTasks})", $"Run maintenance ({selTasks})")
                : Loc.T("Exécuter la maintenance", "Run maintenance");
        RunMaintenanceBtn.IsEnabled = !isStartup && !Store.IsCleaning && !Store.IsScanning && selTasks > 0;

        TabStartupBtn.Content = $"{Loc.T("Applications au démarrage", "Startup Apps")} ({Store.StartupItems.Count})";
        TabMaintenanceBtn.Content = $"{Loc.T("Maintenance système", "System Maintenance")} ({Store.MaintenanceTasks.Count})";
        TabSelection.Select(isStartup ? TabStartupBtn : TabMaintenanceBtn);

        SearchBox.Visibility = isStartup ? Visibility.Visible : Visibility.Collapsed;
        SearchBox.PlaceholderText = Loc.T("Rechercher une application…", "Search startup apps…");

        if (!isStartup)
        {
            ToolbarHint.Text = Loc.T("Actions sûres et réversibles pour accélérer Windows et rafraîchir les caches système.",
                "Safe, non-destructive tasks to speed up Windows and refresh system caches.");
            ToolbarHost.Visibility = Visibility.Visible;
        }
        else if (_startupChangeFailed)
        {
            ToolbarHint.Text = Loc.T("Impossible de modifier ce démarrage. Actualisez la liste ou utilisez les paramètres de Windows.",
                "Could not change this startup setting. Refresh the list or use Windows Settings.");
            ToolbarHost.Visibility = Visibility.Visible;
        }
        else
        {
            ToolbarHint.Text = "";
            ToolbarHost.Visibility = Visibility.Collapsed;
        }

        StartupListView.Visibility = isStartup && Store.FilteredStartupItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        StartupListView.IsHitTestVisible = !Store.IsChangingStartup && Store.OptimizationPhase != ScanPhase.Scanning;
        MaintenanceListView.Visibility = !isStartup ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = isStartup && Store.FilteredStartupItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (Store.OptimizationPhase == ScanPhase.Scanning)
        {
            EmptyTitle.Text = Loc.T("Inspection du démarrage Windows…", "Inspecting Windows startup…");
            EmptySubtitle.Text = Loc.T("Lecture des applications au démarrage…", "Reading startup applications…", "正在读取启动应用…");
        }
        else if (Store.OptimizationPhase == ScanPhase.Failed)
        {
            EmptyTitle.Text = Loc.T("Analyse incomplète — actualisez pour réessayer", "Incomplete scan — refresh to retry");
            EmptySubtitle.Text = Loc.T("La lecture des applications au démarrage a échoué. Utilisez Actualiser pour réessayer.",
                "Reading startup apps failed. Use Refresh to try again.", "无法读取启动应用，请点击「刷新」重试。");
        }
        else if (Store.OptimizationPhase == ScanPhase.NotScanned)
        {
            EmptyTitle.Text = Loc.T("Pas encore analysé sur ce périmètre", "This scope has not been scanned yet");
            EmptySubtitle.Text = Loc.T("Cliquez sur Actualiser pour lire les applications de démarrage.",
                "Click Refresh to read startup applications.", "点击「刷新」读取登录时启动的应用。");
        }
        else if (Store.StartupItems.Count > 0)
        {
            EmptyTitle.Text = Loc.T("Aucune application au démarrage", "No startup applications found");
            EmptySubtitle.Text = Loc.T("Aucune application de démarrage correspondante.", "No matching startup apps found.");
        }
        else
        {
            EmptyTitle.Text = Loc.T("Aucune application au démarrage", "No startup applications found");
            EmptySubtitle.Text = Loc.T("Aucune application ne se lance automatiquement à l’ouverture de session.",
                "No apps are set to launch at sign-in on this scope.", "此范围内没有随 Windows 登录自动启动的应用。");
        }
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
        if (FindRealizedStartupToggle(item) is { } current && !ReferenceEquals(current, toggle))
            SyncStartupToggle(current);
        _startupChangeFailed = result == StartupChangeResult.Failed;
        SyncUi();
    }

    private ToggleSwitch? FindRealizedStartupToggle(StartupAppItem item)
    {
        if (StartupListView.ContainerFromItem(item) is ListViewItem { ContentTemplateRoot: FrameworkElement row }
            && row.FindName("StartupToggle") is ToggleSwitch containerToggle)
            return containerToggle;
        return FindToggleInTree(StartupListView, item);
    }

    private static ToggleSwitch? FindToggleInTree(DependencyObject parent, StartupAppItem item)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ToggleSwitch { Name: "StartupToggle" } toggle && ReferenceEquals(toggle.DataContext, item))
                return toggle;
            if (FindToggleInTree(child, item) is { } found)
                return found;
        }
        return null;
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
            border.BorderBrush = ThemeBrushes.Get(border, "ActionPrimary");
    }

    private void OnRowPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border border)
            border.BorderBrush = ThemeBrushes.Get(border, "BorderSubtle");
    }
}
