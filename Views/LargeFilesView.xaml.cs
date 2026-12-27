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
    private bool _confirmingClean;
    private readonly ComboBoxCoordinator _sizeCombo;
    private readonly ComboBoxCoordinator _ageCombo;

    public LargeFilesView()
    {
        InitializeComponent();
        _sizeCombo = new ComboBoxCoordinator(SizeCombo);
        _ageCombo = new ComboBoxCoordinator(AgeCombo);
        _sizeCombo.SelectionCommitted += OnLargeFilterCommitted;
        _ageCombo.SelectionCommitted += OnLargeFilterCommitted;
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
            CleanSelectedBtn.Content = Store.SelectedLargeCount > 0
                ? Loc.Format($"Corbeille ({ByteFormatter.Format(Store.SelectedLargeBytes)})", $"Move to Trash ({ByteFormatter.Format(Store.SelectedLargeBytes)})")
                : Loc.T("Envoyer à la Corbeille", "Move to Recycle Bin");
        }
        CleanSelectedBtn.IsEnabled = !_confirmingClean && Store.SelectedLargeCount > 0
            && Store.CanCleanSelectedLargeFiles();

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

        SearchBox.PlaceholderText = Loc.T("Rechercher un fichier...", "Search files...");
        AutomationProperties.SetName(SearchBox, Loc.T("Rechercher un fichier...", "Search files..."));
        SelectionSummary.Text = Store.SelectedLargeSummaryText;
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

        EmptyState.Visibility = Store.FilteredLargeFiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FilesListView.Visibility = Store.FilteredLargeFiles.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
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
            var targetPaths = selected.Select(item => item.FullPath).ToList();
            using var guard = new ConfirmationGuard(Store, () => selected.SequenceEqual(Store.LargeFileItems.Where(i => i.IsSelected)),
                targetPaths, [CleanCategory.LargeFiles]);
            guard.Watch(Store.LargeFileItems, selections: true);
            if (await DeletionConfirmDialog.ConfirmAsync(XamlRoot, candidates, guard.IsValid) && guard.IsValid())
                await Store.CleanSelectedLargeFilesAsync(guard.Expected);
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

    private void UpdateSizeCombo()
    {
        int sizeIndex = Store.LargeMinBytes switch
        {
            5L * 1024 * 1024 => 0,
            50L * 1024 * 1024 => 1,
            250L * 1024 * 1024 => 2,
            1024L * 1024 * 1024 => 3,
            _ => -1
        };
        if (sizeIndex >= 0 && SizeCombo.SelectedIndex != sizeIndex) SizeCombo.SelectedIndex = sizeIndex;
    }

    private void UpdateAgeCombo()
    {
        ComboBoxText.Set(AgeAllItem, Loc.T("Sans limite d'ancienneté", "Any age"));
        ComboBoxText.Set(Age30Item, Loc.T("> 30 jours", "> 30 days"));
        ComboBoxText.Set(Age90Item, Loc.T("> 90 jours", "> 90 days"));
        ComboBoxText.Set(Age365Item, Loc.T("> 1 an", "> 1 year"));
        int ageIndex = Store.LargeMinAgeDays switch { 0 => 0, 30 => 1, 90 => 2, 365 => 3, _ => -1 };
        if (ageIndex >= 0 && AgeCombo.SelectedIndex != ageIndex) AgeCombo.SelectedIndex = ageIndex;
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

    private async void OnEvictCloudClick(object sender, RoutedEventArgs e)
    {
        if (Store.IsDuplicateCheckRunning) return;
        if (sender is Button { DataContext: LargeFileItem item })
            await Store.EvictOneDriveFileAsync(item);
    }

    private void OnRevealClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string p } && !string.IsNullOrEmpty(p))
            ExplorerReveal.Show(p);
    }
}
