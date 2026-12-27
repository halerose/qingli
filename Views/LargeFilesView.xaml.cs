using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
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
    private bool _syncingFilters;
    private bool _filterQueued;
    private bool _sizeComboRefreshPending;
    private bool _ageComboRefreshPending;

    public LargeFilesView()
    {
        InitializeComponent();
        ComboBoxText.WatchClosed(SizeCombo, OnSizeComboDropDownClosed);
        ComboBoxText.WatchClosed(AgeCombo, OnAgeComboDropDownClosed);
        FilesListView.ItemsSource = Store.FilteredLargeFiles;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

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

        PageTitle.Text = Loc.T("Fichiers volumineux", "Large Files");
        SubtitleText.Text = Store.LargeSubtitle;
        TxtSafeModeNotice.Text = Store.Mode == CleanupMode.Safe ? CleanupModeText.RecycleOnlyPageNotice() : "";
        TxtSafeModeNotice.Visibility = Store.Mode == CleanupMode.Safe ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(TxtSafeModeNotice, TxtSafeModeNotice.Text);

        ScanBtn.IsBusy = Store.LargePhase == ScanPhase.Scanning;
        ScanBtn.Content = Store.LargePhase == ScanPhase.Scanning
            ? Loc.T("Analyse en cours...", "Scanning...")
            : Loc.T("Analyser", "Scan");
        ScanBtn.IsEnabled = !Store.IsCleaning && !Store.IsScanning && Store.HasActiveDrives;

        KeepOneBtn.Content = Loc.T("Garder un exemplaire de chaque", "Keep One of Each");
        KeepOneBtn.Visibility = Store.LargeCategory == LargeFileCategory.Duplicate ? Visibility.Visible : Visibility.Collapsed;

        CleanSelectedBtn.IsBusy = Store.IsCleaning;
        if (Store.IsCleaning)
        {
            CleanSelectedBtn.Content = Loc.T("Nettoyage en cours", "Cleaning", "正在清理");
        }
        else
        {
            CleanSelectedBtn.Content = Store.SelectedLargeCount > 0
                ? Loc.Format($"Corbeille ({ByteFormatter.Format(Store.SelectedLargeBytes)})", $"Move to Trash ({ByteFormatter.Format(Store.SelectedLargeBytes)})")
                : Loc.T("Envoyer à la Corbeille", "Move to Recycle Bin");
        }
        CleanSelectedBtn.IsEnabled = Store.SelectedLargeCount > 0 && !Store.IsScanning && !Store.IsCleaning;

        PurgeButton[] chips = [ChipAll, ChipVideo, ChipAudio, ChipImage, ChipDoc, ChipArchive, ChipDisk, ChipVm, ChipAi, ChipDup, ChipCloud, ChipOther];
        foreach (var chip in chips)
        {
            if (!Enum.TryParse<LargeFileCategory>(chip.Tag as string, out var category)) continue;
            var label = $"{LargeFileCategoryText.Display(category)} ({Store.LargeCategoryCount(category)})";
            chip.Content = label;
            AutomationProperties.SetName(chip, label);
            chip.Variant = category == Store.LargeCategory ? PurgeButtonVariant.Secondary : PurgeButtonVariant.Ghost;
        }

        SearchBox.PlaceholderText = Loc.T("Rechercher un fichier...", "Search files...");
        AutomationProperties.SetName(SearchBox, Loc.T("Rechercher un fichier...", "Search files..."));
        SelectionSummary.Text = Store.SelectedLargeSummaryText;
        bool sizeOpen = SizeCombo.IsDropDownOpen;
        bool ageOpen = AgeCombo.IsDropDownOpen;
        if (sizeOpen) _sizeComboRefreshPending = true;
        if (ageOpen) _ageComboRefreshPending = true;
        if (!ageOpen)
        {
            ComboBoxText.Set(AgeCombo, AgeAllItem, Loc.T("Sans limite d'ancienneté", "Any age"));
            ComboBoxText.Set(AgeCombo, Age30Item, Loc.T("> 30 jours", "> 30 days"));
            ComboBoxText.Set(AgeCombo, Age90Item, Loc.T("> 90 jours", "> 90 days"));
            ComboBoxText.Set(AgeCombo, Age365Item, Loc.T("> 1 an", "> 1 year"));
        }
        int sizeIndex = Store.LargeMinBytes switch
        {
            5L * 1024 * 1024 => 0,
            50L * 1024 * 1024 => 1,
            250L * 1024 * 1024 => 2,
            1024L * 1024 * 1024 => 3,
            _ => -1
        };
        int ageIndex = Store.LargeMinAgeDays switch { 0 => 0, 30 => 1, 90 => 2, 365 => 3, _ => -1 };
        bool sizeNeeds = !sizeOpen && sizeIndex >= 0 && SizeCombo.SelectedIndex != sizeIndex;
        bool ageNeeds = !ageOpen && ageIndex >= 0 && AgeCombo.SelectedIndex != ageIndex;
        if (!_filterQueued && (sizeNeeds || ageNeeds))
        {
            _syncingFilters = true;
            try
            {
                if (sizeNeeds && SizeCombo.SelectedIndex != sizeIndex) SizeCombo.SelectedIndex = sizeIndex;
                if (ageNeeds && AgeCombo.SelectedIndex != ageIndex) AgeCombo.SelectedIndex = ageIndex;
            }
            finally { _syncingFilters = false; }
        }

        EmptyTitle.Text = Loc.T("Aucun fichier volumineux à afficher", "No large files to display");
        EmptySubtitle.Text = Loc.T(
            "Lancez une analyse pour repérer vidéos, archives, images système, disques de machines virtuelles, fichiers de modèles IA et doublons sur vos disques.",
            "Run a scan to find videos, archives, system images, virtual machine disks, AI model files, and duplicates across your drives.");

        EmptyState.Visibility = Store.FilteredLargeFiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FilesListView.Visibility = Store.FilteredLargeFiles.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnScanClick(object sender, RoutedEventArgs e) => _ = Store.ScanLargeFilesAsync();
    private void OnKeepOneClick(object sender, RoutedEventArgs e) => Store.KeepOneOfEachDuplicate();

    private async void OnCleanSelectedClick(object sender, RoutedEventArgs e)
    {
        var selected = Store.LargeFileItems.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0) return;
        var candidates = selected.Select(i =>
            new DeletionConfirmDialog.Candidate(i.Name, i.FullPath, i.Bytes, SafetyLevel.Medium)).ToList();
        using var guard = new ConfirmationGuard(Store, () => selected.SequenceEqual(Store.LargeFileItems.Where(i => i.IsSelected)));
        guard.Watch(Store.LargeFileItems, selections: true);
        if (await DeletionConfirmDialog.ConfirmAsync(XamlRoot, candidates, guard.IsValid) && guard.IsValid())
            await Store.CleanSelectedLargeFilesAsync();
    }

    private void OnChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is PurgeButton { Tag: string tag } && Enum.TryParse<LargeFileCategory>(tag, out var cat))
        {
            Store.LargeCategory = cat;
            Store.ApplyLargeFilter();
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        Store.LargeSearchQuery = SearchBox.Text ?? "";
        Store.ApplyLargeFilter();
    }

    private void OnSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SizeCombo is null || _syncingFilters) return;
        QueueLargeFilter();
    }

    private void OnAgeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AgeCombo is null || _syncingFilters) return;
        QueueLargeFilter();
    }

    private void OnSizeComboDropDownClosed()
    {
        if (!_sizeComboRefreshPending) return;
        _sizeComboRefreshPending = false;
        if (DispatcherQueue is { } queue && queue.TryEnqueue(SyncUi)) return;
        SyncUi();
    }

    private void OnAgeComboDropDownClosed()
    {
        if (!_ageComboRefreshPending) return;
        _ageComboRefreshPending = false;
        if (DispatcherQueue is { } queue && queue.TryEnqueue(SyncUi)) return;
        SyncUi();
    }

    private void QueueLargeFilter()
    {
        if (_filterQueued) return;
        _filterQueued = true;
        if (DispatcherQueue is not { } queue || !queue.TryEnqueue(ApplyPendingLargeFilters))
        {
            _filterQueued = false;
            ApplyPendingLargeFilters();
        }
    }

    private void ApplyPendingLargeFilters()
    {
        _filterQueued = false;
        if (SizeCombo is null || AgeCombo is null) return;
        long minBytes = SizeCombo.SelectedIndex switch
        {
            1 => 50L * 1024 * 1024,
            2 => 250L * 1024 * 1024,
            3 => 1024L * 1024 * 1024,
            _ => 5L * 1024 * 1024,
        };
        int minAge = AgeCombo.SelectedIndex switch { 1 => 30, 2 => 90, 3 => 365, _ => 0 };
        bool changed = Store.LargeMinBytes != minBytes || Store.LargeMinAgeDays != minAge;
        Store.LargeMinBytes = minBytes;
        Store.LargeMinAgeDays = minAge;
        if (changed) Store.ApplyLargeFilter();
    }

    private void OnEvictCloudClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LargeFileItem item })
            Store.EvictOneDriveFile(item);
    }

    private void OnRevealClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string p } && !string.IsNullOrEmpty(p))
            ExplorerReveal.Show(p);
    }
}
