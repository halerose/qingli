using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PurgeWin.Controls;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class UninstallerView : UserControl
{
    private PurgeStore Store => PurgeStore.Shared;
    private bool _subscribed;
    private bool _syncingSort;
    private bool _sortQueued;
    private AppSortOption? _pendingSort;
    private bool _comboRefreshPending;
    private readonly HashSet<Border> _hoveredCardBorders = [];

    public UninstallerView()
    {
        InitializeComponent();
        ComboBoxText.WatchClosed(SortCombo, OnSortDropDownClosed);
        AppsGridView.ItemsSource = Store.FilteredInstalledApps;
        AppsListView.ItemsSource = Store.FilteredInstalledApps;
        LeftoversListView.ItemsSource = Store.FilteredOrphanLeftovers;
        CliListView.ItemsSource = Store.FilteredCliTools;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => { if (IsLoaded) OnThemeChanged(); };
        SyncUi();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Subscribe();
        foreach (var app in Store.InstalledApps) { app.RefreshLocalizedText(); app.RefreshTheme(); }
        foreach (var orphan in Store.OrphanLeftovers) { orphan.RefreshLocalizedText(); orphan.RefreshTheme(); }
        foreach (var cli in Store.CliTools) { cli.RefreshLocalizedText(); cli.RefreshTheme(); }
        SyncUi();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Unsubscribe();

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        Store.PropertyChanged += OnStorePropertyChanged;
        Store.FilteredInstalledApps.CollectionChanged += OnFilteredCollectionChanged;
        Store.FilteredOrphanLeftovers.CollectionChanged += OnFilteredCollectionChanged;
        Store.FilteredCliTools.CollectionChanged += OnFilteredCollectionChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        ThemeBrushes.ThemeChanged += OnThemeChanged;
        LiquidMotion.SettingsChanged += OnThemeChanged;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        Store.PropertyChanged -= OnStorePropertyChanged;
        Store.FilteredInstalledApps.CollectionChanged -= OnFilteredCollectionChanged;
        Store.FilteredOrphanLeftovers.CollectionChanged -= OnFilteredCollectionChanged;
        Store.FilteredCliTools.CollectionChanged -= OnFilteredCollectionChanged;
        Loc.LanguageChanged -= OnLanguageChanged;
        ThemeBrushes.ThemeChanged -= OnThemeChanged;
        LiquidMotion.SettingsChanged -= OnThemeChanged;
    }

    private void OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e) => SyncUi();
    private void OnFilteredCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncUi();

    private void OnLanguageChanged()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(OnLanguageChanged); return; }
        foreach (var app in Store.InstalledApps) app.RefreshLocalizedText();
        foreach (var orphan in Store.OrphanLeftovers) orphan.RefreshLocalizedText();
        foreach (var cli in Store.CliTools) cli.RefreshLocalizedText();
        SyncUi();
    }

    private void OnThemeChanged()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(OnThemeChanged); return; }
        foreach (var app in Store.InstalledApps) app.RefreshTheme();
        foreach (var orphan in Store.OrphanLeftovers) orphan.RefreshTheme();
        foreach (var cli in Store.CliTools) cli.RefreshTheme();
        RefreshCardVisuals();
        SyncUi();
    }

    private void RefreshCardVisuals()
    {
        _hoveredCardBorders.RemoveWhere(border => !border.IsLoaded);
        foreach (var app in Store.FilteredInstalledApps)
        {
            if (AppsGridView.ContainerFromItem(app) is not GridViewItem { ContentTemplateRoot: Border border }) continue;
            if (_hoveredCardBorders.Contains(border))
                ApplyHoverVisual(border);
            else
                ApplyRestingVisual(border, app);
        }
    }

    private void SyncUi()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(SyncUi); return; }
        PageTitle.Text = Loc.T("Désinstalleur", "Uninstaller");
        SubtitleText.Text = Store.UninstallSubtitle;
        TxtSafeModeNotice.Text = Store.Mode == CleanupMode.Safe ? CleanupModeText.RecycleOnlyPageNotice() : "";
        TxtSafeModeNotice.Visibility = Store.Mode == CleanupMode.Safe ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(TxtSafeModeNotice, TxtSafeModeNotice.Text);

        ScanBtn.IsBusy = Store.UninstallPhase == ScanPhase.Scanning;
        ScanBtn.Content = Store.UninstallPhase == ScanPhase.Scanning
            ? Loc.T("Analyse en cours...", "Scanning...")
            : Loc.T("Analyser", "Scan");
        ScanBtn.IsEnabled = !Store.IsCleaning && !Store.IsScanning && Store.HasActiveDrives;

        AppsGridView.IsEnabled = AppsListView.IsEnabled = !Store.IsScanning && !Store.IsCleaning;
        CleanSelectedBtn.IsBusy = Store.IsCleaning;
        if (Store.IsCleaning)
        {
            CleanSelectedBtn.Content = !string.IsNullOrWhiteSpace(Store.CleaningLabel)
                ? Store.CleaningLabel
                : Loc.T("Désinstallation en cours...", "Uninstalling...");
        }
        else
        {
            CleanSelectedBtn.Content = Store.SelectedUninstallCount > 0
                ? Store.UninstallSubTab == UninstallerSubTab.InstalledApps
                    ? Loc.Format($"Désinstaller et nettoyer ({Store.SelectedUninstallCount}) · {ByteFormatter.Format(Store.SelectedUninstallBytes)}",
                            $"Uninstall & clean ({Store.SelectedUninstallCount}) · {ByteFormatter.Format(Store.SelectedUninstallBytes)}")
                    : Loc.Format($"Nettoyer ({ByteFormatter.Format(Store.SelectedUninstallBytes)})", $"Clean ({ByteFormatter.Format(Store.SelectedUninstallBytes)})")
                : Store.UninstallSubTab == UninstallerSubTab.InstalledApps
                    ? Loc.T("Désinstaller la sélection", "Uninstall Selected")
                    : Loc.T("Nettoyer la sélection", "Clean Selected");
        }
        CleanSelectedBtn.IsEnabled = Store.SelectedUninstallCount > 0 && !Store.IsScanning && !Store.IsCleaning;

        SelectAllCheck.Content = Loc.T("Tout sélectionner", "Select All");
        SelectAllCheck.IsChecked = Store.IsAllUninstallSelected;

        TabAppsBtn.Content = $"{Loc.T("Applications installées", "Installed Apps")} ({Store.InstalledApps.Count})";
        TabLeftoversBtn.Content = $"{Loc.T("Restes possibles", "Possible Leftovers")} ({Store.OrphanLeftovers.Count})";
        TabCliBtn.Content = $"{Loc.T("Outils CLI", "CLI Tools")} ({Store.CliTools.Count})";

        TabSelection.Select(Store.UninstallSubTab switch
        {
            UninstallerSubTab.InstalledApps => TabAppsBtn,
            UninstallerSubTab.Leftovers => TabLeftoversBtn,
            _ => TabCliBtn
        });

        string searchLabel = Loc.T("Rechercher...", "Search...");
        SearchBox.PlaceholderText = searchLabel;
        AutomationProperties.SetName(SearchBox, searchLabel);
        AutomationProperties.SetName(SelectAllCheck, SelectAllCheck.Content?.ToString() ?? "");
        AutomationProperties.SetName(ScanBtn, ScanBtn.Content?.ToString() ?? "");
        AutomationProperties.SetName(CleanSelectedBtn, CleanSelectedBtn.Content?.ToString() ?? "");
        AutomationProperties.SetName(TabAppsBtn, TabAppsBtn.Content?.ToString() ?? "");
        AutomationProperties.SetName(TabLeftoversBtn, TabLeftoversBtn.Content?.ToString() ?? "");
        AutomationProperties.SetName(TabCliBtn, TabCliBtn.Content?.ToString() ?? "");

        SelectionSummary.Text = Store.SelectedUninstallSummaryText;
        if (SortCombo.IsDropDownOpen)
        {
            _comboRefreshPending = true;
        }
        else
        {
            ComboBoxText.SetAutomationName(SortCombo, Loc.T("Trier par :", "Sort by:"));
            ComboBoxText.Set(SortCombo, SortLargestItem, Loc.T("Taille (décroissante)", "Size (largest first)"));
            ComboBoxText.Set(SortCombo, SortSmallestItem, Loc.T("Taille (croissante)", "Size (smallest first)"));
            ComboBoxText.Set(SortCombo, SortNameAZItem, Loc.T("Nom (A à Z)", "Name (A to Z)"));
            int sortIndex = Store.UninstallSortOption switch
            {
                AppSortOption.Smallest => 1,
                AppSortOption.NameAZ => 2,
                _ => 0
            };
            if (!_sortQueued && SortCombo.SelectedIndex != sortIndex)
            {
                _syncingSort = true;
                try { SortCombo.SelectedIndex = sortIndex; }
                finally { _syncingSort = false; }
            }
        }
        string gridViewLabel = Loc.T("Affichage en grille", "Grid view");
        string listViewLabel = Loc.T("Affichage en liste", "List view");
        ToolTipService.SetToolTip(ViewGridBtn, gridViewLabel);
        ToolTipService.SetToolTip(ViewListBtn, listViewLabel);
        AutomationProperties.SetName(ViewGridBtn, gridViewLabel);
        AutomationProperties.SetName(ViewListBtn, listViewLabel);

        bool isApps = Store.UninstallSubTab == UninstallerSubTab.InstalledApps;
        bool isLeftovers = Store.UninstallSubTab == UninstallerSubTab.Leftovers;
        SortCombo.Visibility = isApps ? Visibility.Visible : Visibility.Collapsed;
        ViewSwitcher.Visibility = isApps ? Visibility.Visible : Visibility.Collapsed;

        LeftoverNotice.Visibility = isLeftovers ? Visibility.Visible : Visibility.Collapsed;
        TxtLeftoverNotice.Text = Loc.T(
            "Ce ne sont que des résidus possibles, pas des éléments confirmés inutiles. Purge ne les liste que lorsque le dossier de niveau supérieur n’a pas été modifié depuis plus de 30 jours (les fichiers internes peuvent avoir été modifiés plus récemment), qu’aucune application installée correspondante n’a été trouvée et que la taille est ≥ 512 Ko. Vérifiez la date de modification récente et le contenu avant de supprimer.",
            "These are possible leftovers, not confirmed junk. Purge lists them only when: the top-level folder has been unchanged for over 30 days (internal files may still have newer modifications), no matching installed app was found, and the size is ≥ 512 KB. Check the recent modification time and contents before deleting.");

        int activeCount = Store.UninstallSubTab switch
        {
            UninstallerSubTab.InstalledApps => Store.FilteredInstalledApps.Count,
            UninstallerSubTab.Leftovers => Store.FilteredOrphanLeftovers.Count,
            _ => Store.FilteredCliTools.Count,
        };

        if (isApps)
        {
            AppsGridView.Visibility = Store.IsUninstallGridView && activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            AppsListView.Visibility = !Store.IsUninstallGridView && activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            LeftoversListView.Visibility = Visibility.Collapsed;
            CliListView.Visibility = Visibility.Collapsed;

            ViewSelection.Select(Store.IsUninstallGridView ? ViewGridBtn : ViewListBtn);
            if (ViewGridBtn.Content is FontIcon gi) gi.Foreground = ThemeBrushes.Get(Store.IsUninstallGridView ? "TextPrimary" : "TextSecondary");
            if (ViewListBtn.Content is FontIcon li) li.Foreground = ThemeBrushes.Get(!Store.IsUninstallGridView ? "TextPrimary" : "TextSecondary");
        }
        else
        {
            AppsGridView.Visibility = Visibility.Collapsed;
            AppsListView.Visibility = Visibility.Collapsed;
            LeftoversListView.Visibility = isLeftovers && activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            CliListView.Visibility = Store.UninstallSubTab == UninstallerSubTab.CliTools && activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        EmptyState.Visibility = activeCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = Loc.T("Aucun élément à afficher", "No items to display");
        EmptySubtitle.Text = Loc.T(
            "Lancez une analyse pour inspecter vos applications, restes orphelins et outils CLI.",
            "Run a scan to inspect your installed apps, orphan leftovers, and CLI tools.");
    }

    private void OnScanClick(object sender, RoutedEventArgs e) => _ = Store.ScanUninstallerAsync();

    private void OnSelectAllClick(object sender, RoutedEventArgs e) =>
        Store.SelectAllUninstall(SelectAllCheck.IsChecked == true);

    private async void OnCleanSelectedClick(object sender, RoutedEventArgs e)
    {
        if (Store.UninstallSubTab == UninstallerSubTab.InstalledApps)
        {
            var picked = Store.InstalledApps.Where(a => a.IsSelected).ToList();
            if (picked.Count > 0)
                await UninstallReviewDialog.ShowBatchAsync(XamlRoot, picked, Store);
            return;
        }

        var tab = Store.UninstallSubTab;
        var candidates = SelectedCandidates();
        List<DeletionConfirmDialog.Candidate> SelectedCandidates() => Store.UninstallSubTab switch
        {
            UninstallerSubTab.Leftovers => Store.OrphanLeftovers.Where(o => o.IsSelected)
                .Select(o => new DeletionConfirmDialog.Candidate(o.FolderName, o.FullPath, o.Bytes, SafetyLevel.Medium)).ToList(),
            _ => Store.CliTools.Where(c => c.IsSelected)
                .Select(c => new DeletionConfirmDialog.Candidate(c.Name, c.Path, c.Bytes, SafetyLevel.Medium)).ToList(),
        };
        if (candidates.Count == 0) return;
        using var guard = new ConfirmationGuard(Store, () => Store.UninstallSubTab == tab && candidates.SequenceEqual(SelectedCandidates()));
        guard.Watch(Store.OrphanLeftovers, selections: true);
        guard.Watch(Store.CliTools, selections: true);
        if (await DeletionConfirmDialog.ConfirmAsync(XamlRoot, candidates, guard.IsValid) && guard.IsValid())
            await Store.CleanSelectedUninstallAsync();
    }

    private void OnTabAppsClick(object sender, RoutedEventArgs e) { Store.UninstallSubTab = UninstallerSubTab.InstalledApps; SyncUi(); }
    private void OnTabLeftoversClick(object sender, RoutedEventArgs e) { Store.UninstallSubTab = UninstallerSubTab.Leftovers; SyncUi(); }
    private void OnTabCliClick(object sender, RoutedEventArgs e) { Store.UninstallSubTab = UninstallerSubTab.CliTools; SyncUi(); }

    private void OnViewGridClick(object sender, RoutedEventArgs e) { Store.IsUninstallGridView = true; SyncUi(); }
    private void OnViewListClick(object sender, RoutedEventArgs e) { Store.IsUninstallGridView = false; SyncUi(); }

    private void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSort || SortCombo?.SelectedItem is not ComboBoxItem item
            || !Enum.TryParse<AppSortOption>(item.Tag?.ToString(), out var sort)) return;
        if (!_sortQueued && Store.UninstallSortOption == sort) return;
        _pendingSort = sort;
        if (_sortQueued) return;
        _sortQueued = true;
        if (DispatcherQueue is not { } queue || !queue.TryEnqueue(ApplyPendingSort))
        {
            _sortQueued = false;
            ApplyPendingSort();
        }
    }

    private void ApplyPendingSort()
    {
        _sortQueued = false;
        if (_pendingSort is not { } sort) return;
        _pendingSort = null;
        Store.UninstallSortOption = sort;
        Store.ApplyUninstallFilter();
    }

    private void OnSortDropDownClosed()
    {
        if (!_comboRefreshPending) return;
        _comboRefreshPending = false;
        if (DispatcherQueue is { } queue && queue.TryEnqueue(SyncUi)) return;
        SyncUi();
    }

    private void OnAppGridItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is InstalledAppItem app)
        {
            app.IsSelected = !app.IsSelected;
            Store.NotifyUninstallSelection();
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        Store.UninstallSearchQuery = SearchBox.Text ?? "";
        Store.ApplyUninstallFilter();
    }

    private async void OnLaunchUninstallClick(object sender, RoutedEventArgs e)
    {
        if (!Store.IsScanning && !Store.IsCleaning && sender is FrameworkElement { DataContext: InstalledAppItem { CanUninstall: true } app })
            await UninstallReviewDialog.ShowAsync(XamlRoot, app, Store);
    }

    private void OnRevealClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string p } && !string.IsNullOrEmpty(p))
            ExplorerReveal.Show(p);
    }

    private void OnCardPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border border)
        {
            _hoveredCardBorders.Add(border);
            ApplyHoverVisual(border);
        }
    }

    private void OnCardPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border border)
        {
            _hoveredCardBorders.Remove(border);
            border.ClearValue(Border.BackgroundProperty);
            border.ClearValue(Border.BorderBrushProperty);
            if (border.DataContext is InstalledAppItem app)
                ApplyRestingVisual(border, app);
        }
    }

    private static void ApplyHoverVisual(Border border)
    {
        border.BorderBrush = ThemeBrushes.Get(border, "ActionPrimary");
        border.Background = ThemeBrushes.Get(border, "SurfaceCardHover");
    }

    private static void ApplyRestingVisual(Border border, InstalledAppItem app)
    {
        border.BorderBrush = ThemeBrushes.Get(border, app.IsSelected ? "ActionPrimary" : "BorderSubtle");
        border.Background = ThemeBrushes.Get(border, app.IsSelected ? "SurfaceRaised" : "SurfaceCard");
    }
}
