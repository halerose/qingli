using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using PurgeWin.Controls;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class LargeFilesView : UserControl
{
    private PurgeStore Store => PurgeStore.Shared;
    private bool _syncQueued;
    private bool _confirmingClean;
    private bool _arrangingChips;
    private ScrollBar? _persistentScrollBar;
    private string _moreItemsSignature = "";
    private string _categoryItemsSignature = "";
    private bool _chipMoreMenuOpen;
    private readonly ComboBoxCoordinator _sizeCombo;
    private readonly ComboBoxCoordinator _ageCombo;
    private readonly ComboBoxCoordinator _categoryCombo;

    public LargeFilesView()
    {
        InitializeComponent();
        DetachedHeaderActions.Children.Remove(HeaderActionsPanel);
        _ = new CleanupModeComboController(ModeCombo, ModeRecycleItem, ModePermanentItem);
        _sizeCombo = new ComboBoxCoordinator(SizeCombo);
        _ageCombo = new ComboBoxCoordinator(AgeCombo);
        _categoryCombo = new ComboBoxCoordinator(CategoryCombo);
        _sizeCombo.SelectionCommitted += OnLargeFilterCommitted;
        _ageCombo.SelectionCommitted += OnLargeFilterCommitted;
        _categoryCombo.SelectionCommitted += OnCategoryComboCommitted;
        FilesListView.ItemsSource = Store.FilteredLargeFiles;
        FilesListView.LayoutUpdated += OnFilesListViewLayoutUpdated;
        ChipMoreFlyout.Opened += (_, _) => _chipMoreMenuOpen = true;
        ChipMoreFlyout.Closed += (_, _) =>
        {
            _chipMoreMenuOpen = false;
            if (DispatcherQueue is { } queue) queue.TryEnqueue(() => { if (IsLoaded) ArrangeChips(); });
        };
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnFilesListViewLayoutUpdated(object? sender, object e)
    {
        HookPersistentScrollBar();
        if (_persistentScrollBar is not null) FilesListView.LayoutUpdated -= OnFilesListViewLayoutUpdated;
    }

    private void HookPersistentScrollBar()
    {
        if (_persistentScrollBar is not null) return;
        var scrollBar = FindVerticalScrollBar(FilesListView);
        if (scrollBar is null) return;
        _persistentScrollBar = scrollBar;
        ForceMouseIndicator(scrollBar);
        scrollBar.RegisterPropertyChangedCallback(ScrollBar.IndicatorModeProperty, (sender, _) =>
        {
            if (sender is ScrollBar bar) ForceMouseIndicator(bar);
        });
    }

    private static void ForceMouseIndicator(ScrollBar bar)
    {
        if (bar.IndicatorMode != ScrollingIndicatorMode.MouseIndicator)
            bar.IndicatorMode = ScrollingIndicatorMode.MouseIndicator;
    }

    private static ScrollBar? FindVerticalScrollBar(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollBar { Orientation: Orientation.Vertical } bar) return bar;
            if (FindVerticalScrollBar(child) is { } found) return found;
        }
        return null;
    }

    internal StackPanel HeaderActions => HeaderActionsPanel;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var store = Store;
        store.PropertyChanged -= OnStorePropertyChanged;
        store.PropertyChanged += OnStorePropertyChanged;
        store.FilteredLargeFiles.CollectionChanged -= OnFilteredLargeFilesChanged;
        store.FilteredLargeFiles.CollectionChanged += OnFilteredLargeFilesChanged;
        Loc.LanguageChanged -= OnLanguageChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        ThemeBrushes.ThemeChanged -= OnThemeChanged;
        ThemeBrushes.ThemeChanged += OnThemeChanged;
        SyncUi();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        var store = Store;
        store.PropertyChanged -= OnStorePropertyChanged;
        store.FilteredLargeFiles.CollectionChanged -= OnFilteredLargeFilesChanged;
        Loc.LanguageChanged -= OnLanguageChanged;
        ThemeBrushes.ThemeChanged -= OnThemeChanged;
    }

    private void OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e) => RequestSyncUi();
    private void OnFilteredLargeFilesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RequestSyncUi();
    private void OnLanguageChanged() => RequestSyncUi();
    private void OnThemeChanged() => RequestSyncUi();

    private void RequestSyncUi()
    {
        if (DispatcherQueue is not { } queue)
        {
            SyncUi();
            return;
        }
        if (!queue.HasThreadAccess)
        {
            queue.TryEnqueue(RequestSyncUi);
            return;
        }
        if (_syncQueued) return;
        _syncQueued = true;
        if (!queue.TryEnqueue(() =>
            {
                _syncQueued = false;
                SyncUi();
            }))
        {
            _syncQueued = false;
            SyncUi();
        }
    }

    private void SyncUi()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(SyncUi); return; }
        if (!IsLoaded) return;

        TxtSafeModeNotice.Text = Store.Mode == CleanupMode.Safe ? CleanupModeText.RecycleOnlyPageNotice() : "";
        TxtSafeModeNotice.Visibility = Store.Mode == CleanupMode.Safe ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(TxtSafeModeNotice, TxtSafeModeNotice.Text);

        ScanBtn.IsBusy = Store.LargePhase == ScanPhase.Scanning;
        ScanBtn.Content = Store.LargePhase == ScanPhase.Scanning
            ? Loc.T("Analyse en cours...", "Scanning...")
            : Loc.T("Analyser", "Scan");
        ScanBtn.IsEnabled = !Store.IsCleaning && !Store.IsScanning && Store.HasActiveDrives;

        var duplicateCategory = Store.LargeCategory == LargeFileCategory.Duplicate;
        var duplicateStatus = Store.DuplicateStatus;
        if (!duplicateCategory)
        {
            KeepOneBtn.Visibility = Visibility.Collapsed;
        }
        else
        {
            KeepOneBtn.Visibility = Visibility.Visible;
            string duplicateAction;
            bool duplicateActionEnabled;
            if (duplicateStatus == DuplicateCheckStatus.Running)
            {
                duplicateAction = Loc.T("Annuler", "Cancel", "取消");
                duplicateActionEnabled = true;
            }
            else if (duplicateStatus == DuplicateCheckStatus.CompletedWithDuplicates)
            {
                duplicateAction = Loc.T("Garder un exemplaire de chaque", "Keep One of Each", "每组保留一份");
                duplicateActionEnabled = !Store.IsCleaning;
            }
            else
            {
                duplicateAction = Loc.T("Rechercher les doublons", "Find duplicates", "开始查重");
                duplicateActionEnabled = Store.CanStartDuplicateCheck;
            }
            KeepOneBtn.Content = duplicateAction;
            AutomationProperties.SetName(KeepOneBtn, duplicateAction);
            KeepOneBtn.IsEnabled = duplicateActionEnabled;
        }

        CleanSelectedBtn.IsBusy = Store.IsCleaning;
        if (Store.IsCleaning)
        {
            CleanSelectedBtn.Content = Loc.T("Nettoyage en cours", "Cleaning", "正在清理");
        }
        else
        {
            CleanSelectedBtn.Content = Store.Mode == CleanupMode.Safe
                ? Loc.T("Supprimer définitivement la sélection", "Delete Selected Permanently", "永久删除所选")
                : Loc.T("Nettoyer la sélection", "Clean Selected", "清理所选");
        }
        CleanSelectedBtn.IsEnabled = !_confirmingClean && Store.SelectedLargeCount > 0 && !Store.IsScanning && !Store.IsCleaning
            && !Store.IsDuplicateCheckRunning;

        PurgeButton[] chips = [ChipAll, ChipVideo, ChipAudio, ChipImage, ChipDoc, ChipArchive, ChipDisk, ChipVm, ChipAi, ChipDup, ChipCloud, ChipOther];
        foreach (var chip in chips)
        {
            if (!Enum.TryParse<LargeFileCategory>(chip.Tag as string, out var category)) continue;
            var showCount = category != LargeFileCategory.Duplicate || Store.HasDuplicateResult;
            var label = showCount
                ? $"{LargeFileCategoryText.Display(category)} ({Store.LargeCategoryCount(category)})"
                : LargeFileCategoryText.Display(category);
            chip.Content = label;
            AutomationProperties.SetName(chip, label);
            chip.Variant = category == Store.LargeCategory ? PurgeButtonVariant.Secondary : PurgeButtonVariant.Ghost;
        }
        TxtChipMore.Text = Loc.T("Plus", "More", "更多");
        UpdateCategoryPresentation();
        if (DispatcherQueue is { } chipQueue) chipQueue.TryEnqueue(UpdateCategoryPresentation);

        SearchBox.PlaceholderText = Loc.T("Rechercher un fichier...", "Search files...");
        AutomationProperties.SetName(SearchBox, Loc.T("Rechercher un fichier...", "Search files..."));
        SelectionSummary.Text = Store.SelectedLargeSummaryText;
        SelectionSummary.Visibility = Store.SelectedLargeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        _sizeCombo.Refresh(UpdateSizeCombo, SyncUi);
        _ageCombo.Refresh(UpdateAgeCombo, SyncUi);

        string emptyTitle;
        string emptySubtitle;
        bool showEmptySubtitle;
        if (duplicateCategory)
        {
            showEmptySubtitle = false;
            emptySubtitle = "";
            emptyTitle = Store.LargePhase == ScanPhase.Scanning
                ? Loc.T("Analyse en cours", "Scanning", "扫描中")
                : duplicateStatus switch
                {
                    DuplicateCheckStatus.Running => Loc.T("Recherche de doublons", "Checking for duplicates", "查重中"),
                    DuplicateCheckStatus.NotChecked => Loc.T("Non vérifié", "Not checked", "未查重"),
                    DuplicateCheckStatus.CompletedNoDuplicates => Loc.T("Aucun doublon trouvé", "No duplicates found", "查无重复"),
                    DuplicateCheckStatus.Cancelled => Loc.T("Annulé", "Cancelled", "已取消"),
                    DuplicateCheckStatus.Failed => Loc.T("Échec de la recherche", "Duplicate check failed", "查重失败"),
                    _ => Loc.T("Aucun fichier correspondant", "No matching files", "无匹配"),
                };
        }
        else
        {
            showEmptySubtitle = true;
            emptyTitle = Loc.T("Aucun fichier volumineux à afficher", "No large files to display");
            emptySubtitle = Loc.T(
                "Lancez une analyse pour repérer vidéos, archives, images système, disques de machines virtuelles et fichiers de modèles IA sur vos disques.",
                "Run a scan to find videos, archives, system images, virtual machine disks, and AI model files across your drives.");
        }
        EmptyTitle.Text = emptyTitle;
        EmptySubtitle.Text = emptySubtitle;
        EmptySubtitle.Visibility = showEmptySubtitle ? Visibility.Visible : Visibility.Collapsed;

        bool hasFiles = Store.FilteredLargeFiles.Count > 0;
        FilesCard.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        FilesListView.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
        if (hasFiles && _persistentScrollBar is null) DispatcherQueue.TryEnqueue(HookPersistentScrollBar);
    }

    private void OnScanClick(object sender, RoutedEventArgs e) => _ = Store.ScanLargeFilesAsync();

    private void OnKeepOneClick(object sender, RoutedEventArgs e)
    {
        if (Store.LargeCategory != LargeFileCategory.Duplicate) return;
        switch (Store.DuplicateStatus)
        {
            case DuplicateCheckStatus.Running:
                Store.CancelDuplicateCheck();
                break;
            case DuplicateCheckStatus.CompletedWithDuplicates:
                Store.KeepOneOfEachDuplicate();
                break;
            default:
                _ = Store.StartDuplicateCheckAsync();
                break;
        }
    }

    private async void OnCleanSelectedClick(object sender, RoutedEventArgs e)
    {
        if (Store.IsDuplicateCheckRunning) return;
        var selected = Store.LargeFileItems.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0) return;
        var candidates = selected.Select(i =>
            new DeletionConfirmDialog.Candidate(i.Name, i.FullPath, i.Bytes, SafetyLevel.Medium)).ToList();
        _confirmingClean = true;
        Store.LargeCleanConfirming = true;
        try
        {
            using var guard = new ConfirmationGuard(Store, () => selected.SequenceEqual(Store.LargeFileItems.Where(i => i.IsSelected)));
            guard.Watch(Store.LargeFileItems, selections: true);
            if (await DeletionConfirmDialog.ConfirmAsync(XamlRoot, candidates, guard.IsValid) && guard.IsValid())
                await Store.CleanSelectedLargeFilesAsync();
        }
        finally
        {
            _confirmingClean = false;
            Store.LargeCleanConfirming = false;
        }
    }

    private void OnChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is PurgeButton { Tag: string tag } && Enum.TryParse<LargeFileCategory>(tag, out var cat))
            SelectChip(cat);
    }

    private void SelectChip(LargeFileCategory category)
    {
        Store.LargeCategory = category;
        Store.ApplyLargeFilter();
    }

    private void OnChipHostSizeChanged(object sender, SizeChangedEventArgs e) => ArrangeChips();

    private void UpdateCategoryPresentation()
    {
        if (!IsLoaded) return;
        PurgeButton[] chips = [ChipAll, ChipVideo, ChipAudio, ChipImage, ChipDoc, ChipArchive, ChipDisk, ChipVm, ChipAi, ChipDup, ChipCloud, ChipOther];
        int CountOf(PurgeButton chip) => Enum.TryParse<LargeFileCategory>(chip.Tag as string, out var category)
            ? Store.LargeCategoryCount(category) : 0;
        int allCount = CountOf(ChipAll);
        var nonEmpty = chips.Where(chip => !ReferenceEquals(chip, ChipAll) && CountOf(chip) > 0).ToList();
        bool collapse = nonEmpty.Count == 1 && CountOf(nonEmpty[0]) == allCount;
        if (!collapse) _categoryCombo.Collapse();
        ChipHost.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
        CategoryCombo.Visibility = collapse ? Visibility.Visible : Visibility.Collapsed;
        if (collapse) _categoryCombo.Refresh(UpdateCategoryCombo, SyncUi);
        else ArrangeChips();
        if (DispatcherQueue is { } chipQueue) chipQueue.TryEnqueue(ArrangeChips);
    }

    private static readonly LargeFileCategory[] CategoryComboOrder =
    [
        LargeFileCategory.All, LargeFileCategory.Video, LargeFileCategory.Audio, LargeFileCategory.Image,
        LargeFileCategory.Document, LargeFileCategory.Archive, LargeFileCategory.DiskImage,
        LargeFileCategory.VirtualMachine, LargeFileCategory.AiModel, LargeFileCategory.Duplicate,
        LargeFileCategory.OneDrive, LargeFileCategory.Other,
    ];

    private void UpdateCategoryCombo()
    {
        if (!IsLoaded) return;
        var allName = Loc.T("Toutes", "All types", "全部类别");
        var items = CategoryComboOrder.Select(category => (
            Category: category,
            Text: category == LargeFileCategory.All
                ? allName
                : $"{LargeFileCategoryText.Display(category)} ({Store.LargeCategoryCount(category)})",
            Enabled: category == LargeFileCategory.All || Store.LargeCategoryCount(category) > 0)).ToList();
        string signature = string.Join("\u001f", items.Select(item => $"{item.Text}|{item.Enabled}"));
        if (signature != _categoryItemsSignature)
        {
            _categoryItemsSignature = signature;
            CategoryCombo.Items.Clear();
            foreach (var (category, text, enabled) in items)
                CategoryCombo.Items.Add(new ComboBoxItem { Tag = category.ToString(), Content = text, IsEnabled = enabled });
        }
        int index = items.FindIndex(item => item.Category == Store.LargeCategory);
        if (index < 0) index = 0;
        if (CategoryCombo.SelectedIndex != index) CategoryCombo.SelectedIndex = index;
        AutomationProperties.SetName(CategoryCombo, Loc.T("Filtrer par catégorie", "Filter by category", "按类别筛选"));
    }

    private void OnCategoryComboCommitted()
    {
        if (CategoryCombo.SelectedItem is not ComboBoxItem { Tag: string tag }
            || !Enum.TryParse<LargeFileCategory>(tag, out var category)) return;
        if (Store.LargeCategory == category) return;
        Store.LargeCategory = category;
        Store.ApplyLargeFilter();
    }

    private static double MeasureChipTextWidth(string text, Control prototype)
    {
        var block = new TextBlock
        {
            Text = text,
            FontFamily = prototype.FontFamily,
            FontSize = prototype.FontSize,
            FontWeight = prototype.FontWeight,
            CharacterSpacing = prototype.CharacterSpacing
        };
        block.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return block.DesiredSize.Width;
    }

    private void ArrangeChips()
    {
        if (_arrangingChips || !IsLoaded || ChipHost.ActualWidth <= 0) return;
        PurgeButton[] chips = [ChipAll, ChipVideo, ChipAudio, ChipImage, ChipDoc, ChipArchive, ChipDisk, ChipVm, ChipAi, ChipDup, ChipCloud, ChipOther];
        double spacing = ChipPanel.Spacing;
        double available = ChipHost.ActualWidth - ChipHost.Padding.Left - ChipHost.Padding.Right;
        if (available <= 0) return;
        double moreWidth = MeasureChipTextWidth(TxtChipMore.Text, ChipMoreButton)
            + 9 + 4 + ChipMoreButton.Padding.Left + ChipMoreButton.Padding.Right + 8;

        int CountOf(PurgeButton chip) => Enum.TryParse<LargeFileCategory>(chip.Tag as string, out var category)
            ? Store.LargeCategoryCount(category) : 0;
        bool IsSelectedChip(PurgeButton chip) => Enum.TryParse<LargeFileCategory>(chip.Tag as string, out var category)
            && category == Store.LargeCategory;

        PurgeButton? selectedChip = chips.FirstOrDefault(IsSelectedChip);
        bool selectedZero = selectedChip is not null && !ReferenceEquals(selectedChip, ChipAll) && CountOf(selectedChip) <= 0;

        // Categories with files come first (largest first) so real results are visible right after All;
        // empty categories and overflow stay in the trailing More menu.
        var rest = chips.Where(chip => !ReferenceEquals(chip, ChipAll)
            && !(selectedZero && ReferenceEquals(chip, selectedChip))).ToList();
        var ordered = new List<PurgeButton> { ChipAll };
        if (selectedZero) ordered.Add(selectedChip!);
        ordered.AddRange(rest.Where(chip => CountOf(chip) > 0).OrderByDescending(chip => CountOf(chip)));
        ordered.AddRange(rest.Where(chip => CountOf(chip) <= 0));

        double[] widths = ordered.Select(chip => MeasureChipTextWidth(chip.Content?.ToString() ?? "", chip)
            + chip.Padding.Left + chip.Padding.Right + 6).ToArray();
        bool[] visible = new bool[ordered.Count];
        bool IsEmptyChip(PurgeButton chip) =>
            !ReferenceEquals(chip, ChipAll) && !ReferenceEquals(chip, selectedChip) && CountOf(chip) <= 0;
        bool hasEmpty = ordered.Any(chip => IsEmptyChip(chip));

        int selectedIndex = ordered.FindIndex(IsSelectedChip);
        double used = 0;
        int count = 0;
        bool Fill(double limit)
        {
            Array.Clear(visible, 0, visible.Length);
            used = 0;
            count = 0;
            for (int i = 0; i < ordered.Count; i++)
            {
                if (IsEmptyChip(ordered[i])) continue;
                double add = count == 0 ? widths[i] : spacing + widths[i];
                if (used + add > limit + 0.01) return false;
                visible[i] = true;
                used += add;
                count++;
            }
            return true;
        }

        _arrangingChips = true;
        try
        {
            double limit = available;
            bool allFit = !hasEmpty && Fill(available);
            if (!allFit)
            {
                limit = available - moreWidth - 8;
                Fill(limit);
            }

            if (selectedIndex >= 0 && !visible[selectedIndex] && count > 0)
            {
                while (count > 1)
                {
                    int last = Array.FindLastIndex(visible, value => value);
                    if (last <= 0) break;
                    used -= widths[last] + spacing;
                    visible[last] = false;
                    count--;
                    if (used + spacing + widths[selectedIndex] <= limit + 0.01) break;
                }
                if (used + (count > 0 ? spacing : 0) + widths[selectedIndex] <= limit + 0.01)
                {
                    visible[selectedIndex] = true;
                    used += (count > 0 ? spacing : 0) + widths[selectedIndex];
                    count++;
                }
            }

            ChipPanel.Children.Clear();
            for (int i = 0; i < ordered.Count; i++)
            {
                ordered[i].Visibility = visible[i] ? Visibility.Visible : Visibility.Collapsed;
                if (visible[i]) ChipPanel.Children.Add(ordered[i]);
            }

            bool anyHidden = visible.Any(value => !value);
            ChipMoreButton.Visibility = anyHidden ? Visibility.Visible : Visibility.Collapsed;
            bool selectedHidden = selectedIndex >= 0 && !visible[selectedIndex];
            ChipMoreButton.Variant = selectedHidden ? PurgeButtonVariant.Secondary : PurgeButtonVariant.Ghost;
            string moreName = TxtChipMore.Text;
            AutomationProperties.SetName(ChipMoreButton, moreName);
            ToolTipService.SetToolTip(ChipMoreButton, moreName);

            var hidden = ordered.Where((_, index) => !visible[index]).ToArray();
            string signature = string.Join("\u001f", hidden.Select(chip => $"{chip.Tag}|{chip.Content}"));
            if (signature == _moreItemsSignature) return;
            if (_chipMoreMenuOpen) return;
            _moreItemsSignature = signature;
            ChipMoreFlyout.Items.Clear();
            foreach (var chip in hidden)
            {
                if (!Enum.TryParse<LargeFileCategory>(chip.Tag as string, out var category)) continue;
                var item = new MenuFlyoutItem { Text = chip.Content?.ToString() ?? "" };
                AutomationProperties.SetName(item, item.Text);
                item.Click += (_, _) => SelectChip(category);
                ChipMoreFlyout.Items.Add(item);
            }
        }
        finally
        {
            _arrangingChips = false;
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        Store.LargeSearchQuery = SearchBox.Text ?? "";
        Store.ApplyLargeFilter();
    }

    private void UpdateSizeCombo()
    {
        bool changed = ComboBoxText.Set(Size5Item, Loc.T("> 5 Mo", "> 5 MB", "> 5 MB"));
        changed |= ComboBoxText.Set(Size50Item, Loc.T("> 50 Mo", "> 50 MB", "> 50 MB"));
        changed |= ComboBoxText.Set(Size250Item, Loc.T("> 250 Mo", "> 250 MB", "> 250 MB"));
        changed |= ComboBoxText.Set(Size1GbItem, Loc.T("> 1 Go", "> 1 GB", "> 1 GB"));
        ComboBoxText.SetAutomationName(SizeCombo, Loc.T("Taille minimale", "Minimum size", "最小大小"));
        int sizeIndex = Store.LargeMinBytes switch
        {
            5L * 1024 * 1024 => 0,
            50L * 1024 * 1024 => 1,
            250L * 1024 * 1024 => 2,
            1024L * 1024 * 1024 => 3,
            _ => -1
        };
        if (sizeIndex >= 0 && SizeCombo.SelectedIndex != sizeIndex) SizeCombo.SelectedIndex = sizeIndex;
        if (changed) _sizeCombo.Reselect();
    }

    private void UpdateAgeCombo()
    {
        bool changed = ComboBoxText.Set(AgeAllItem, Loc.T("Sans limite", "Any age"));
        changed |= ComboBoxText.Set(Age30Item, Loc.T("> 30 jours", "> 30 days"));
        changed |= ComboBoxText.Set(Age90Item, Loc.T("> 90 jours", "> 90 days"));
        changed |= ComboBoxText.Set(Age365Item, Loc.T("> 1 an", "> 1 year"));
        ComboBoxText.SetAutomationName(AgeCombo, Loc.T("Ancienneté minimale", "Minimum age", "最小文件年龄"));
        int ageIndex = Store.LargeMinAgeDays switch { 0 => 0, 30 => 1, 90 => 2, 365 => 3, _ => -1 };
        if (ageIndex >= 0 && AgeCombo.SelectedIndex != ageIndex) AgeCombo.SelectedIndex = ageIndex;
        if (changed) _ageCombo.Reselect();
    }

    private void OnLargeFilterCommitted()
    {
        long minBytes = SizeCombo.SelectedIndex switch
        {
            1 => 50L * 1024 * 1024,
            2 => 250L * 1024 * 1024,
            3 => 1024L * 1024 * 1024,
            _ => 5L * 1024 * 1024,
        };
        int minAge = AgeCombo.SelectedIndex switch { 1 => 30, 2 => 90, 3 => 365, _ => 0 };
        if (Store.LargeMinBytes == minBytes && Store.LargeMinAgeDays == minAge) return;
        Store.LargeMinBytes = minBytes;
        Store.LargeMinAgeDays = minAge;
        Store.ApplyLargeFilter();
    }

    private void OnEvictCloudClick(object sender, RoutedEventArgs e)
    {
        if (Store.IsDuplicateCheckRunning) return;
        if (sender is Button { DataContext: LargeFileItem item })
            Store.EvictOneDriveFile(item);
    }

    private void OnRevealClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string p } && !string.IsNullOrEmpty(p))
            ExplorerReveal.Show(p);
    }
}
