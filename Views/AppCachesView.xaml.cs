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

public sealed partial class AppCachesView : UserControl
{
    private static readonly HashSet<string> RelevantStoreProperties = new(StringComparer.Ordinal)
    {
        nameof(PurgeStore.CurrentFilter),
        nameof(PurgeStore.CacheSubtitle),
        nameof(PurgeStore.SafeCacheFilterCount),
        nameof(PurgeStore.CheckFirstCount),
        nameof(PurgeStore.ManualCleanupCount),
        nameof(PurgeStore.SafeCacheFilterBytes),
        nameof(PurgeStore.CheckFirstBytes),
        nameof(PurgeStore.ManualCleanupBytes),
        nameof(PurgeStore.CachePhase),
        nameof(PurgeStore.IsCleaning),
        nameof(PurgeStore.IsScanning),
        nameof(PurgeStore.HasActiveDrives),
        nameof(PurgeStore.SelectedCount),
        nameof(PurgeStore.SelectedBytes),
        nameof(PurgeStore.SelectedSummaryText),
        nameof(PurgeStore.IsAllSelected),
        nameof(PurgeStore.Mode),
        nameof(PurgeStore.ModeRevision),
    };

    private bool _isUpdatingSelectAll;
    private bool _confirmingClean;
    private bool _syncingSort;
    private bool _sortQueued;
    private SortOrder? _pendingSort;
    private bool _comboRefreshPending;

    public AppCachesView()
    {
        InitializeComponent();
        ComboBoxText.WatchClosed(CmbSort, OnSortDropDownClosed);
        ItemsList.ItemsSource = PurgeStore.Shared.FilteredCacheItems;
        ActualThemeChanged += (_, _) => { if (IsLoaded) UpdateUI(); };
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var store = PurgeStore.Shared;
        store.PropertyChanged -= OnStoreChanged;
        store.PropertyChanged += OnStoreChanged;
        Loc.LanguageChanged -= UpdateUI;
        Loc.LanguageChanged += UpdateUI;
        ThemeBrushes.ThemeChanged -= UpdateUI;
        ThemeBrushes.ThemeChanged += UpdateUI;
        UpdateUI();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        var store = PurgeStore.Shared;
        store.PropertyChanged -= OnStoreChanged;
        Loc.LanguageChanged -= UpdateUI;
        ThemeBrushes.ThemeChanged -= UpdateUI;
    }

    private void OnStoreChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (e.PropertyName is { Length: > 0 } name && !RelevantStoreProperties.Contains(name)) return;
        UpdateUI();
    }

    private void UpdateUI()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(UpdateUI); return; }
        var store = PurgeStore.Shared;
        var filter = store.CurrentFilter;
        var isManual = filter == SafetyFilter.ManualOnly;
        var isCheckFirst = filter == SafetyFilter.CheckFirst;
        var safeMode = store.Mode == CleanupMode.Safe;

        TxtPageTitle.Text = Loc.T("Caches d'applications", "App Caches");
        TxtSubtitle.Text = store.CacheSubtitle;

        var safeName = Loc.T("Sûr à nettoyer", "Safe to clean");
        string TabLabel(string name, int count, long bytes) => safeMode
            ? Loc.T($"{name} ({count}) · {ByteFormatter.Format(bytes)} supprimables définitivement",
                $"{name} ({count}) · {ByteFormatter.Format(bytes)} permanently deletable",
                $"{name} ({count}) · 可永久删除 {ByteFormatter.Format(bytes)}")
            : $"{name} ({count}) · {ByteFormatter.Format(bytes)}";
        var safeTab = TabLabel(safeName, store.SafeCacheFilterCount, store.SafeCacheFilterBytes);
        var checkTab = TabLabel(Loc.T("À vérifier", "Check first"), store.CheckFirstCount, store.CheckFirstBytes);
        var manualTab = TabLabel(Loc.T("Nettoyage manuel", "Manual cleanup"), store.ManualCleanupCount, store.ManualCleanupBytes);
        TabSafeBtn.Content = safeTab;
        TabCheckBtn.Content = checkTab;
        TabManualBtn.Content = manualTab;
        AutomationProperties.SetName(TabSafeBtn, safeTab);
        AutomationProperties.SetName(TabCheckBtn, checkTab);
        AutomationProperties.SetName(TabManualBtn, manualTab);

        TabSelection.Select(filter switch
        {
            SafetyFilter.Safe => TabSafeBtn,
            SafetyFilter.CheckFirst => TabCheckBtn,
            _ => TabManualBtn
        });
        TabCheckBtn.IsEnabled = !safeMode;
        ToolTipService.SetToolTip(TabCheckBtn, safeMode
            ? Loc.T("Passez en mode prudent pour traiter les éléments « À vérifier »",
                "Switch to Careful mode to handle Check first items",
                "如需处理「清理前确认」项，请切换至谨慎模式")
            : null);

        HintSafe.Visibility = filter == SafetyFilter.Safe ? Visibility.Visible : Visibility.Collapsed;
        HintCheck.Visibility = isCheckFirst ? Visibility.Visible : Visibility.Collapsed;
        HintManual.Visibility = isManual ? Visibility.Visible : Visibility.Collapsed;
        TxtHintSafe.Text = safeMode ? CleanupModeText.SafeModeAppCachesHint() : Loc.T(
            "Ces caches se reconstruisent automatiquement ; seul le premier lancement est un peu plus lent après le nettoyage.",
            "These caches rebuild automatically; only the first launch is slightly slower after cleaning.");
        AutomationProperties.SetName(TxtHintSafe, TxtHintSafe.Text);
        AutomationProperties.SetName(HintSafe, TxtHintSafe.Text);
        TxtHintCheck.Text = Loc.T(
            "Ces éléments demandent une confirmation : vérifiez pourquoi chacun est listé et la boîte de confirmation avant de nettoyer.",
            "These items need a check: review why each one is listed and the confirmation dialog before cleaning.");
        TxtHintManual.Text = Loc.T(
            "Les éléments ci-dessous ne sont pas inclus dans le nettoyage en un clic ou groupé ; suivez les étapes pour les nettoyer manuellement.",
            "Items below are not included in one-click or batch cleaning; follow the steps to clean them manually.");

        BtnScan.IsBusy = store.CachePhase == ScanPhase.Scanning;
        BtnScan.Content = store.CachePhase == ScanPhase.Scanning
            ? Loc.T("Analyse en cours...", "Scanning...")
            : Loc.T("Analyser", "Scan");
        BtnScan.IsEnabled = !store.IsCleaning && !store.IsScanning && store.HasActiveDrives;

        BtnCleanSelected.Visibility = isManual ? Visibility.Collapsed : Visibility.Visible;
        BtnCleanSelected.IsBusy = store.IsCleaning;
        if (store.IsCleaning)
        {
            BtnCleanSelected.Content = Loc.T("Nettoyage en cours", "Cleaning", "正在清理");
        }
        else
        {
            if (store.CacheItems.Any(item => item.IsSelected && CacheLayerPolicy.CanBatchSelect(item.Entry) && item.Entry.Key == "user-temp"))
                BtnCleanSelected.Content = Loc.T("Vérifier et nettoyer", "Check and clean", "检查并清理");
            else
                BtnCleanSelected.Content = store.SelectedBytes > 0
                    ? Loc.Format($"Nettoyer ({ByteFormatter.Format(store.SelectedBytes)})", $"Clean ({ByteFormatter.Format(store.SelectedBytes)})")
                    : Loc.T("Nettoyer la sélection", "Clean Selected");
        }
        BtnCleanSelected.IsEnabled = !isManual && !_confirmingClean && store.SelectedCount > 0 && !store.IsScanning && !store.IsCleaning;

        ChkSelectAll.Visibility = isManual ? Visibility.Collapsed : Visibility.Visible;
        ChkSelectAll.Content = Loc.T("Tout sélectionner", "Select All");
        TxtSelectionSummary.Text = store.SelectedSummaryText;
        TxtSelectionSummary.Visibility = isManual ? Visibility.Collapsed : Visibility.Visible;
        if (CmbSort.IsDropDownOpen)
        {
            _comboRefreshPending = true;
        }
        else
        {
            ComboBoxText.Set(CmbSort, SortLargestItem, Loc.T("Plus volumineux", "Largest"));
            ComboBoxText.Set(CmbSort, SortNameItem, Loc.T("Nom", "Name"));
            ComboBoxText.Set(CmbSort, SortDateItem, Loc.T("Date de modification", "Date Modified"));
            ComboBoxText.SetAutomationName(CmbSort, Loc.T("Trier par :", "Sort by:"));
            int sortIndex = store.CurrentSort switch
            {
                SortOrder.Name => 1,
                SortOrder.DateModified => 2,
                _ => 0
            };
            if (!_sortQueued && CmbSort.SelectedIndex != sortIndex)
            {
                _syncingSort = true;
                try { CmbSort.SelectedIndex = sortIndex; }
                finally { _syncingSort = false; }
            }
        }

        _isUpdatingSelectAll = true;
        ChkSelectAll.IsChecked = store.IsAllSelected;
        _isUpdatingSelectAll = false;
    }

    private async void BtnScan_Click(object sender, RoutedEventArgs e) =>
        await PurgeStore.Shared.ScanAppCachesAsync();

    private async void BtnCleanSelected_Click(object sender, RoutedEventArgs e)
    {
        var store = PurgeStore.Shared;
        var selected = store.CacheItems.Where(i => i.IsSelected && i.CanSelect).ToList();
        if (_confirmingClean || selected.Count == 0) return;
        if (store.Mode == CleanupMode.Safe)
        {
            _confirmingClean = true;
            UpdateUI();
            try
            {
                using var guard = new ConfirmationGuard(store, () => selected.SequenceEqual(
                    store.CacheItems.Where(i => i.IsSelected && i.CanSelect)));
                guard.Watch(store.CacheItems, selections: true);
                var session = await store.PrepareSafePermanentAsync(selected, [], CleanupOrigin.InteractiveAppCaches);
                if (!guard.IsValid() || session is null) return;
                if (!session.Plan.HasTargets)
                {
                    await DeletionConfirmDialog.ShowNoPermanentTargetsAsync(XamlRoot, session.Plan);
                    return;
                }
                if (await DeletionConfirmDialog.ConfirmPermanentAsync(XamlRoot, session.Plan, guard.IsValid)
                    && guard.IsValid())
                    await store.ExecuteSafePermanentAsync(session, () => DeletionConfirmDialog.ShowApprovalRejectedAsync(XamlRoot));
            }
            finally
            {
                _confirmingClean = false;
                UpdateUI();
            }
            return;
        }
        var context = store.CurrentScanContext;
        var temporary = selected.FirstOrDefault(item => item.Entry.Key == "user-temp");
        FileDeleter.TemporaryCleanupPlan? preview = null;
        var candidates = selected.Select(i =>
            new DeletionConfirmDialog.Candidate(i.Title, i.PathSummary, i.Bytes, i.Level, i.Entry.Key)).ToList();
        using var carefulGuard = new ConfirmationGuard(store, () => selected.SequenceEqual(
            store.CacheItems.Where(i => i.IsSelected && i.CanSelect)));
        carefulGuard.Watch(store.CacheItems, selections: true);
        _confirmingClean = true;
        UpdateUI();
        try
        {
            if (!await DeletionConfirmDialog.ConfirmAsync(XamlRoot, candidates, carefulGuard.IsValid, temporary is null
                ? null : async token => preview = await store.PreviewTemporaryAsync(temporary, context, token)) || !carefulGuard.IsValid())
                return;
            if (preview is not null) await store.CleanSelectedAsync(preview, context);
            else if (temporary is null) await store.CleanSelectedAsync();
        }
        finally
        {
            _confirmingClean = false;
            UpdateUI();
        }
    }

    private void TabSafe_Click(object sender, RoutedEventArgs e) =>
        PurgeStore.Shared.SetFilter(SafetyFilter.Safe);

    private void TabCheck_Click(object sender, RoutedEventArgs e)
    {
        if (PurgeStore.Shared.Mode == CleanupMode.Safe) return;
        PurgeStore.Shared.SetFilter(SafetyFilter.CheckFirst);
    }

    private void TabManual_Click(object sender, RoutedEventArgs e) =>
        PurgeStore.Shared.SetFilter(SafetyFilter.ManualOnly);

    private void ChkSelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingSelectAll) return;
        PurgeStore.Shared.SelectAll(ChkSelectAll.IsChecked == true);
    }

    private void CmbSort_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbSort is null || _syncingSort) return;
        var sort = CmbSort.SelectedIndex switch
        {
            1 => SortOrder.Name,
            2 => SortOrder.DateModified,
            _ => SortOrder.Largest
        };
        if (!_sortQueued && PurgeStore.Shared.CurrentSort == sort) return;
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
        PurgeStore.Shared.SetSort(sort);
    }

    private void OnSortDropDownClosed()
    {
        if (!_comboRefreshPending) return;
        _comboRefreshPending = false;
        if (DispatcherQueue is { } queue && queue.TryEnqueue(UpdateUI)) return;
        UpdateUI();
    }

    private void OnRevealClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CacheItem item } || item.Paths.Count == 0) return;
        var target = item.Paths.FirstOrDefault(Directory.Exists)
            ?? item.Paths.FirstOrDefault(path => Path.GetDirectoryName(path) is { } parent && Directory.Exists(parent))
            ?? item.Paths[0];
        ExplorerReveal.Show(target);
    }

    private void OnExcludeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: CacheItem item } && item.Paths.Count > 0)
            PurgeStore.Shared.ExcludePath(item.Paths[0]);
    }
}
