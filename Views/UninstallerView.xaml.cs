using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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

public sealed partial class UninstallerView : UserControl
{
    private const double AppsGridSlotHeight = 150;
    private PurgeStore Store => PurgeStore.Shared;
    private bool _subscribed;
    private bool _updatingGridMetrics;
    private readonly ComboBoxCoordinator _sortCombo;
    private readonly HashSet<Border> _hoveredCardBorders = [];

    public UninstallerView()
    {
        InitializeComponent();
        DetachedHeaderActions.Children.Remove(HeaderActionsPanel);
        _ = new CleanupModeComboController(ModeCombo, ModeRecycleItem, ModePermanentItem);
        _sortCombo = new ComboBoxCoordinator(SortCombo);
        _sortCombo.SelectionCommitted += OnSortCommitted;
        TabSelection.UseHeaderSolid = true;
        ViewSelection.UseHeaderSolid = true;
        AppsGridView.ItemsSource = Store.FilteredInstalledApps;
        AppsListView.ItemsSource = Store.FilteredInstalledApps;
        LeftoversListView.ItemsSource = Store.FilteredOrphanLeftovers;
        CliListView.ItemsSource = Store.FilteredCliTools;
        AppsGridView.LayoutUpdated += (_, _) => UpdateAppsGridMetrics();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => { if (IsLoaded) OnThemeChanged(); };
    }

    internal StackPanel HeaderActions => HeaderActionsPanel;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Subscribe();
        foreach (var app in Store.InstalledApps) { app.RefreshLocalizedText(); app.RefreshTheme(); }
        foreach (var orphan in Store.OrphanLeftovers) { orphan.RefreshLocalizedText(); orphan.RefreshTheme(); }
        foreach (var cli in Store.CliTools) { cli.RefreshLocalizedText(); cli.RefreshTheme(); }
        SyncUi();
        UpdateAppsGridMetrics();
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
        if (!IsLoaded) return;
        foreach (var app in Store.InstalledApps) app.RefreshLocalizedText();
        foreach (var orphan in Store.OrphanLeftovers) orphan.RefreshLocalizedText();
        foreach (var cli in Store.CliTools) cli.RefreshLocalizedText();
        SyncUi();
    }

    private void OnThemeChanged()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(OnThemeChanged); return; }
        if (!IsLoaded) return;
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
        if (!IsLoaded) return;
        TxtSafeModeNotice.Text = Store.Mode == CleanupMode.Safe ? CleanupModeText.RecycleOnlyPageNotice() : "";
        bool safeNotice = Store.Mode == CleanupMode.Safe;
        TxtSafeModeNotice.Visibility = safeNotice ? Visibility.Visible : Visibility.Collapsed;
        SafeModeNoticeHost.Visibility = safeNotice ? Visibility.Visible : Visibility.Collapsed;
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

        TxtDeleteMethod.Text = CleanupModeText.DeleteMethodLabel();
        SelectAllCheck.Content = Loc.T("Tout sélectionner", "Select All");
        SelectAllCheck.IsChecked = Store.IsAllUninstallSelected;

        TabAppsBtn.Content = $"{Loc.T("Applications installées", "Installed Apps")} ({Store.InstalledApps.Count})";
        TabLeftoversBtn.Content = $"{Loc.T("Restes possibles", "Possible Leftovers")} ({Store.OrphanLeftovers.Count})";
        TabCliBtn.Content = $"{Loc.T("Outils CLI", "CLI Tools")} ({Store.CliTools.Count})";

        var activeTab = Store.UninstallSubTab switch
        {
            UninstallerSubTab.InstalledApps => TabAppsBtn,
            UninstallerSubTab.Leftovers => TabLeftoversBtn,
            _ => TabCliBtn
        };
        TabSelection.Select(activeTab);
        var selectedTabInk = ThemeBrushes.Get(this, "CategoryTabSelectedInk");
        var normalTabInk = ThemeBrushes.Get(this, "HeadingInk");
        TabAppsBtn.Foreground = ReferenceEquals(activeTab, TabAppsBtn) ? selectedTabInk : normalTabInk;
        TabLeftoversBtn.Foreground = ReferenceEquals(activeTab, TabLeftoversBtn) ? selectedTabInk : normalTabInk;
        TabCliBtn.Foreground = ReferenceEquals(activeTab, TabCliBtn) ? selectedTabInk : normalTabInk;

        string searchLabel = Loc.T("Rechercher une application...", "Search apps...", "搜索应用...");
        SearchBox.PlaceholderText = searchLabel;
        AutomationProperties.SetName(SearchBox, searchLabel);
        AutomationProperties.SetName(SelectAllCheck, SelectAllCheck.Content?.ToString() ?? "");
        AutomationProperties.SetName(ScanBtn, ScanBtn.Content?.ToString() ?? "");
        AutomationProperties.SetName(CleanSelectedBtn, CleanSelectedBtn.Content?.ToString() ?? "");
        AutomationProperties.SetName(TabAppsBtn, TabAppsBtn.Content?.ToString() ?? "");
        AutomationProperties.SetName(TabLeftoversBtn, TabLeftoversBtn.Content?.ToString() ?? "");
        AutomationProperties.SetName(TabCliBtn, TabCliBtn.Content?.ToString() ?? "");

        SelectionSummary.Text = Store.SelectedUninstallSummaryText;
        SelectionSummary.Visibility = Store.SelectedUninstallCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        _sortCombo.Refresh(UpdateSortCombo, SyncUi);
        string gridViewLabel = Loc.T("Affichage en grille", "Grid view");
        string listViewLabel = Loc.T("Affichage en liste", "List view");
        ToolTipService.SetToolTip(ViewGridBtn, gridViewLabel);
        ToolTipService.SetToolTip(ViewListBtn, listViewLabel);
        AutomationProperties.SetName(ViewGridBtn, gridViewLabel);
        AutomationProperties.SetName(ViewListBtn, listViewLabel);

        bool isApps = Store.UninstallSubTab == UninstallerSubTab.InstalledApps;
        bool isLeftovers = Store.UninstallSubTab == UninstallerSubTab.Leftovers;
        if (!isApps) _sortCombo.Collapse();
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
            if (ViewGridBtn.Content is FontIcon gi) gi.Foreground = ThemeBrushes.Get(this, Store.IsUninstallGridView ? "HeadingInk" : "InfoIconInk");
            if (ViewListBtn.Content is FontIcon li) li.Foreground = ThemeBrushes.Get(this, !Store.IsUninstallGridView ? "HeadingInk" : "InfoIconInk");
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
        if (AppsGridView.Visibility == Visibility.Visible) DispatcherQueue.TryEnqueue(UpdateAppsGridMetrics);
    }

    private void UpdateAppsGridMetrics()
    {
        if (_updatingGridMetrics || !IsLoaded) return;
        if (AppsGridView.ItemsPanelRoot is not ItemsWrapGrid wrap) return;
        double available = wrap.ActualWidth;
        if (available <= 0) available = AppsGridView.ActualWidth - AppsGridView.Padding.Left - AppsGridView.Padding.Right;
        if (available <= 0) return;
        double itemWidth = Math.Floor(available / 4.0 * 100.0) / 100.0;
        if (Math.Abs(wrap.ItemWidth - itemWidth) < 0.05 && Math.Abs(wrap.ItemHeight - AppsGridSlotHeight) < 0.05) return;
        _updatingGridMetrics = true;
        try
        {
            wrap.ItemWidth = itemWidth;
            wrap.ItemHeight = AppsGridSlotHeight;
        }
        finally
        {
            _updatingGridMetrics = false;
        }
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

    private void UpdateSortCombo()
    {
        ComboBoxText.SetAutomationName(SortCombo, Loc.T("Trier par :", "Sort by:"));
        bool changed = ComboBoxText.Set(SortLargestItem, Loc.T("Taille (décroissante)", "Size (largest first)"));
        changed |= ComboBoxText.Set(SortSmallestItem, Loc.T("Taille (croissante)", "Size (smallest first)"));
        changed |= ComboBoxText.Set(SortNameAZItem, Loc.T("Nom (A à Z)", "Name (A to Z)"));
        int sortIndex = Store.UninstallSortOption switch
        {
            AppSortOption.Smallest => 1,
            AppSortOption.NameAZ => 2,
            _ => 0
        };
        if (SortCombo.SelectedIndex != sortIndex) SortCombo.SelectedIndex = sortIndex;
        if (changed) _sortCombo.Reselect();
    }

    private void OnSortCommitted()
    {
        if (SortCombo.SelectedItem is not ComboBoxItem item
            || !Enum.TryParse<AppSortOption>(item.Tag?.ToString(), out var sort)) return;
        if (Store.UninstallSortOption == sort) return;
        Store.UninstallSortOption = sort;
        Store.ApplyUninstallFilter();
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
            if (FindNamedButton(border, "CardUninstallButton") is { } button) SetCardActionVisible(button, true);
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
            if (FindNamedButton(border, "CardUninstallButton") is { } button) SetCardActionVisible(button, false);
        }
    }

    private void OnCardUninstallGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is Button button) SetCardActionVisible(button, true);
    }

    private void OnCardUninstallLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        Border? card = null;
        for (var current = VisualTreeHelper.GetParent(button) as DependencyObject; current is not null;
             current = VisualTreeHelper.GetParent(current) as DependencyObject)
        {
            if (current is Border { DataContext: InstalledAppItem } border)
            {
                card = border;
                break;
            }
        }
        SetCardActionVisible(button, card is not null && _hoveredCardBorders.Contains(card));
    }

    private static void SetCardActionVisible(Button button, bool visible)
    {
        button.Opacity = visible ? 1 : 0;
        button.IsHitTestVisible = visible;
        button.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Button? FindNamedButton(DependencyObject parent, string name)
    {
        if (parent is Button button && button.Name == name) return button;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindNamedButton(VisualTreeHelper.GetChild(parent, i), name) is { } found) return found;
        return null;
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
