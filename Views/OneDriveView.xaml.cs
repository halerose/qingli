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

public sealed partial class OneDriveView : UserControl
{
    private PurgeStore Store => PurgeStore.Shared;
    private readonly ComboBoxCoordinator _sortCombo;

    public OneDriveView()
    {
        InitializeComponent();
        DetachedHeaderActions.Children.Remove(HeaderActionsPanel);
        _ = new CleanupModeComboController(ModeCombo, ModeRecycleItem, ModePermanentItem);
        _sortCombo = new ComboBoxCoordinator(SortCombo);
        _sortCombo.SelectionCommitted += OnSortCommitted;
        FilesListView.ItemsSource = Store.FilteredOneDriveItems;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    internal StackPanel HeaderActions => HeaderActionsPanel;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var store = Store;
        store.PropertyChanged -= OnStorePropertyChanged;
        store.PropertyChanged += OnStorePropertyChanged;
        store.FilteredOneDriveItems.CollectionChanged -= OnFilteredItemsChanged;
        store.FilteredOneDriveItems.CollectionChanged += OnFilteredItemsChanged;
        Loc.LanguageChanged -= SyncUi;
        Loc.LanguageChanged += SyncUi;
        ThemeBrushes.ThemeChanged -= SyncUi;
        ThemeBrushes.ThemeChanged += SyncUi;
        SyncUi();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        var store = Store;
        store.PropertyChanged -= OnStorePropertyChanged;
        store.FilteredOneDriveItems.CollectionChanged -= OnFilteredItemsChanged;
        Loc.LanguageChanged -= SyncUi;
        ThemeBrushes.ThemeChanged -= SyncUi;
    }

    private void OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e) => SyncUi();
    private void OnFilteredItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncUi();

    private void SyncUi()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(SyncUi); return; }
        if (!IsLoaded) return;
        TxtSafeModeNotice.Text = Store.Mode == CleanupMode.Safe ? CleanupModeText.RecycleOnlyPageNotice() : "";
        TxtSafeModeNotice.Visibility = Store.Mode == CleanupMode.Safe ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(TxtSafeModeNotice, TxtSafeModeNotice.Text);

        ScanBtn.IsBusy = Store.OneDrivePhase == ScanPhase.Scanning;
        ScanBtn.Content = Store.OneDrivePhase == ScanPhase.Scanning
            ? Loc.T("Analyse en cours...", "Scanning...")
            : Loc.T("Analyser", "Scan");
        ScanBtn.IsEnabled = !Store.IsCleaning && !Store.IsScanning && Store.HasActiveDrives;

        EvictSelectedBtn.Content = Store.SelectedOneDriveLocalCount > 0
            ? Loc.Format($"Libérer ({ByteFormatter.Format(Store.SelectedOneDriveLocalBytes)})",
                    $"Free up ({ByteFormatter.Format(Store.SelectedOneDriveLocalBytes)})")
            : Loc.T("Libérer l'espace local", "Free up local space");
        EvictSelectedBtn.IsEnabled = Store.SelectedOneDriveLocalCount > 0 && !Store.IsScanning && !Store.IsCleaning;

        CleanSelectedBtn.IsBusy = Store.IsCleaning;
        CleanSelectedBtn.Content = Store.IsCleaning
            ? Loc.T("Traitement...", "Processing...", "正在处理…")
            : Loc.T("Nettoyer la sélection", "Clean Selected", "清理所选");
        CleanSelectedBtn.IsEnabled = Store.SelectedOneDriveCount > 0 && !Store.IsScanning && !Store.IsCleaning;

        var totalCount = Store.OneDriveItems.Count;
        var localCount = Store.OneDriveLocalCount;
        var cloudCount = Store.OneDriveCloudOnlyCount;
        var pinnedCount = Store.OneDrivePinnedCount;

        string FileCountText(int count) => Loc.T(
            $"{count} fichier{(count > 1 ? "s" : "")}",
            $"{count} file{(count > 1 ? "s" : "")}",
            $"{count} 个文件");
        void SetFileCount(TextBlock block, int count)
        {
            block.Text = FileCountText(count);
            block.Foreground = ThemeBrushes.Get(this, "BodySecondary");
        }
        TxtAllCardLabel.Text = Loc.T("Tout OneDrive", "All OneDrive");
        TxtAllCardBytes.Text = ByteFormatter.Format(Store.OneDriveTotalBytes);
        SetFileCount(TxtAllCardSub, totalCount);
        SetCardIconTip(AllCardIcon, Loc.T(
            "Tous les fichiers OneDrive du périmètre analysé",
            "All OneDrive files in the scanned scope",
            "已扫描范围内的全部 OneDrive 文件"));

        TxtLocalCardLabel.Text = Loc.T("Sur ce PC", "On this PC");
        TxtLocalCardBytes.Text = ByteFormatter.Format(Store.OneDriveLocalBytes);
        SetFileCount(TxtLocalCardSub, localCount);
        SetCardIconTip(LocalCardIcon, Loc.T(
            "Stocké sur ce PC · espace libérable",
            "Stored on this PC · space can be freed",
            "存储在本机 · 可释放空间"));

        TxtCloudCardLabel.Text = Loc.T("En ligne", "Online-only");
        TxtCloudCardBytes.Text = ByteFormatter.Format(Store.OneDriveCloudOnlyBytes);
        SetFileCount(TxtCloudCardSub, cloudCount);
        SetCardIconTip(CloudCardIcon, Loc.T(
            "Fichiers uniquement en ligne · aucun espace local utilisé",
            "Online-only files · no local space used",
            "仅联机文件 · 不占用本机空间"));

        TxtPinnedCardLabel.Text = Loc.T("Épinglés", "Pinned");
        TxtPinnedCardBytes.Text = ByteFormatter.Format(Store.OneDrivePinnedBytes);
        SetFileCount(TxtPinnedCardSub, pinnedCount);
        SetCardIconTip(PinnedCardIcon, Loc.T(
            "Épinglé et conservé hors ligne",
            "Pinned and kept offline",
            "固定保留 · 可离线使用"));

        UpdateFilterCardsVisualState();
        UpdateStorageBar();

        SelectAllCheck.Content = Loc.T("Tout sélectionner", "Select All");
        SelectAllCheck.IsChecked = Store.IsAllOneDriveSelected;
        SearchBox.PlaceholderText = Loc.T("Rechercher un fichier...", "Search files...");
        SelectionSummary.Text = Store.SelectedOneDriveSummaryText;
        bool hasItems = Store.FilteredOneDriveItems.Count > 0;
        bool hasAnyFiles = Store.OneDriveItems.Count > 0;
        bool hasSearch = !string.IsNullOrWhiteSpace(SearchBox.Text);
        bool showToolbar = hasAnyFiles || hasSearch;
        bool showBatch = hasItems || Store.SelectedOneDriveCount > 0;
        if (!showToolbar)
        {
            _sortCombo.Collapse();
            ComboBoxCoordinator.Collapse(ModeCombo);
        }
        else if (!showBatch)
        {
            ComboBoxCoordinator.Collapse(ModeCombo);
        }
        ListToolbar.Visibility = showToolbar ? Visibility.Visible : Visibility.Collapsed;
        SelectAllCheck.IsEnabled = hasItems;
        BatchActions.Visibility = showBatch ? Visibility.Visible : Visibility.Collapsed;
        SelectionSummary.Visibility = Store.SelectedOneDriveCount > 0 ? Visibility.Visible : Visibility.Collapsed;

        _sortCombo.Refresh(UpdateSortCombo, SyncUi);

        var emptyPhase = Store.OneDrivePhase;
        if (emptyPhase == ScanPhase.NotScanned)
        {
            EmptyTitle.Text = Loc.T("OneDrive n’a pas encore été analysé", "OneDrive hasn’t been scanned yet", "尚未扫描 OneDrive");
            EmptySubtitle.Text = Loc.T(
                "Cliquez sur « Analyser » en haut à droite pour rechercher les fichiers OneDrive sur ce PC.",
                "Click Scan in the top right to check for OneDrive files on this PC.",
                "点击右上角「扫描」检查本机 OneDrive 文件。");
            EmptySubtitle.Visibility = Visibility.Visible;
        }
        else if (!hasAnyFiles)
        {
            EmptyTitle.Text = emptyPhase == ScanPhase.Scanning
                ? Loc.T("Analyse en cours…", "Scanning…", "正在扫描…")
                : Loc.T("Aucun fichier OneDrive à nettoyer sur ce disque", "No cleanable OneDrive files on this disk", "当前磁盘没有可清理的 OneDrive 文件");
            EmptySubtitle.Text = "";
            EmptySubtitle.Visibility = Visibility.Collapsed;
        }
        else
        {
            EmptyTitle.Text = Loc.T("Aucun fichier OneDrive trouvé", "No OneDrive files found", "未找到 OneDrive 文件");
            EmptySubtitle.Text = "";
            EmptySubtitle.Visibility = Visibility.Collapsed;
        }

        EmptyState.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        FilesListView.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void SetCardIconTip(FrameworkElement icon, string text)
    {
        ToolTipService.SetToolTip(icon, text);
        AutomationProperties.SetName(icon, text);
        AutomationProperties.SetHelpText(icon, text);
    }

    private void UpdateFilterCardsVisualState()
    {
        var activeBorder = ThemeBrushes.Get(this, "OneDriveCardSelectedBorder");
        var activeFill = ThemeBrushes.Get(this, "OneDriveCardSelectedFill");
        var subtleBorder = ThemeBrushes.Get(this, "BorderSubtle");
        var cardBackground = ThemeBrushes.Get(this, "SurfaceCard");
        (Border Card, OneDriveFilter Filter)[] cards =
        [
            (CardAll, OneDriveFilter.All),
            (CardLocal, OneDriveFilter.Local),
            (CardCloud, OneDriveFilter.CloudOnly),
            (CardPinned, OneDriveFilter.Pinned),
        ];

        foreach (var (card, filter) in cards)
        {
            bool active = Store.OneDriveStateFilter == filter;
            card.BorderThickness = new Thickness(active ? 1.5 : 1);
            card.BorderBrush = active ? activeBorder : subtleBorder;
            card.Background = active ? activeFill : cardBackground;
        }
    }

    private void UpdateStorageBar()
    {
        if (Store.OneDriveTotalBytes <= 0)
        {
            ColBarLocal.Width = new GridLength(0);
            ColBarPinned.Width = new GridLength(0);
            ColBarCloud.Width = new GridLength(0);
            StorageBarTrack.Visibility = Visibility.Collapsed;
            StorageBar.Visibility = Visibility.Collapsed;
            return;
        }

        double total = Store.OneDriveTotalBytes;
        double localOnly = Math.Max(0, Store.OneDriveLocalBytes - Store.OneDrivePinnedBytes);
        double pinned = Math.Max(0, Store.OneDrivePinnedBytes);
        double cloud = Math.Max(0, Store.OneDriveCloudOnlyBytes);
        StorageBar.Visibility = Visibility.Visible;
        StorageBar.Height = 6;
        StorageBar.CornerRadius = new CornerRadius(3);
        StorageBar.Background = ThemeBrushes.Get(this, "FillSecondary");
        StorageBarTrack.Visibility = Visibility.Visible;
        ColBarLocal.Width = new GridLength(localOnly / total, GridUnitType.Star);
        ColBarPinned.Width = new GridLength(pinned / total, GridUnitType.Star);
        ColBarCloud.Width = new GridLength(Math.Max(0.001, cloud / total), GridUnitType.Star);
    }

    private void OnScanClick(object sender, RoutedEventArgs e) => _ = Store.ScanOneDriveAsync();

    private async void OnEvictSelectedClick(object sender, RoutedEventArgs e) =>
        await Store.EvictSelectedOneDriveAsync();

    private async void OnCleanSelectedClick(object sender, RoutedEventArgs e)
    {
        var selected = Store.OneDriveItems.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0) return;
        var candidates = selected.Select(i =>
            new DeletionConfirmDialog.Candidate(i.Name, i.FullPath, i.Bytes, SafetyLevel.Medium)).ToList();
        using var guard = new ConfirmationGuard(Store, () => selected.SequenceEqual(Store.OneDriveItems.Where(i => i.IsSelected)));
        guard.Watch(Store.OneDriveItems, selections: true);
        if (await DeletionConfirmDialog.ConfirmAsync(XamlRoot, candidates, guard.IsValid) && guard.IsValid())
            await Store.CleanSelectedOneDriveAsync();
    }

    private void OnFilterCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<OneDriveFilter>(tag, out var filter))
        {
            Store.OneDriveStateFilter = filter;
            Store.ApplyOneDriveFilter();
            SyncUi();
        }
    }

    private void OnSelectAllClick(object sender, RoutedEventArgs e) =>
        Store.SelectAllOneDrive(SelectAllCheck.IsChecked == true);

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        Store.OneDriveSearchQuery = SearchBox.Text ?? "";
        Store.ApplyOneDriveFilter();
        SyncUi();
    }

    private void UpdateSortCombo()
    {
        ComboBoxText.SetAutomationName(SortCombo, Loc.T("Trier par :", "Sort by:"));
        bool changed = ComboBoxText.Set(SortSizeItem, Loc.T("Taille (décroissante)", "Size (largest)"));
        changed |= ComboBoxText.Set(SortDateItem, Loc.T("Date de modification", "Date Modified"));
        changed |= ComboBoxText.Set(SortNameItem, Loc.T("Nom (A–Z)", "Name (A–Z)"));
        int sortIndex = Store.OneDriveSort switch
        {
            SortOrder.DateModified => 1,
            SortOrder.Name => 2,
            _ => 0
        };
        if (SortCombo.SelectedIndex != sortIndex) SortCombo.SelectedIndex = sortIndex;
        if (changed) _sortCombo.Reselect();
    }

    private void OnSortCommitted()
    {
        var sort = SortCombo.SelectedIndex switch
        {
            1 => SortOrder.DateModified,
            2 => SortOrder.Name,
            _ => SortOrder.Largest,
        };
        if (Store.OneDriveSort == sort) return;
        Store.OneDriveSort = sort;
        Store.ApplyOneDriveFilter();
    }

    private void OnEvictItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: OneDriveFileItem item })
            Store.EvictOneDriveItem(item);
    }

    private void OnRevealClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string p } && !string.IsNullOrEmpty(p))
            ExplorerReveal.Show(p);
    }

    private void OnRowPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border border)
            border.BorderBrush = ThemeBrushes.Get(this, "BorderStrong");
    }

    private void OnRowPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border border)
            border.BorderBrush = ThemeBrushes.Get(this, "Hairline");
    }
}
