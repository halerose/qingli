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

public sealed partial class DevRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate HeaderTemplate { get; set; } = null!;
    public DataTemplate RowTemplate { get; set; } = null!;

    protected override DataTemplate SelectTemplateCore(object item) =>
        item is DevItemGroup ? HeaderTemplate : RowTemplate;

    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) =>
        SelectTemplateCore(item);
}

public sealed partial class DevToolsView : UserControl
{
    private PurgeStore Store => PurgeStore.Shared;
    private bool _isUpdatingSelectAll;
    private bool _confirmingClean;
    private readonly ComboBoxCoordinator _sortCombo;

    public DevToolsView()
    {
        InitializeComponent();
        TabSelection.UseHeaderSolid = true;
        _ = new CleanupModeComboController(ModeCombo, ModeRecycleItem, ModePermanentItem);
        _sortCombo = new ComboBoxCoordinator(SortCombo);
        _sortCombo.SelectionCommitted += OnSortCommitted;
        DevListView.ItemsSource = Store.FilteredDevRows;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var store = Store;
        store.PropertyChanged -= OnStorePropertyChanged;
        store.PropertyChanged += OnStorePropertyChanged;
        store.FilteredDevItems.CollectionChanged -= OnFilteredDevItemsChanged;
        store.FilteredDevItems.CollectionChanged += OnFilteredDevItemsChanged;
        store.FilteredDevRows.CollectionChanged -= OnFilteredDevRowsChanged;
        store.FilteredDevRows.CollectionChanged += OnFilteredDevRowsChanged;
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
        store.FilteredDevItems.CollectionChanged -= OnFilteredDevItemsChanged;
        store.FilteredDevRows.CollectionChanged -= OnFilteredDevRowsChanged;
        Loc.LanguageChanged -= OnLanguageChanged;
        ThemeBrushes.ThemeChanged -= OnThemeChanged;
    }

    private void OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e) => SyncUi();
    private void OnFilteredDevItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncUi();
    private void OnFilteredDevRowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncUi();
    private void OnLanguageChanged() => SyncUi();
    private void OnThemeChanged() => SyncUi();

    private void SyncUi()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(SyncUi); return; }
        if (!IsLoaded) return;

        ScanBtn.IsBusy = Store.DevPhase == ScanPhase.Scanning;
        ScanBtn.Content = Store.DevPhase == ScanPhase.Scanning
            ? Loc.T("Analyse en cours...", "Scanning...")
            : Loc.T("Analyser", "Scan");
        ScanBtn.IsEnabled = !Store.IsCleaning && !Store.IsScanning && Store.HasActiveDrives;

        CleanSelectedBtn.IsBusy = Store.IsCleaning;
        if (Store.IsCleaning)
        {
            CleanSelectedBtn.Content = Loc.T("Nettoyage en cours", "Cleaning", "正在清理");
        }
        else
        {
            CleanSelectedBtn.Content = Store.SelectedDevCount > 0
                ? Loc.Format($"Nettoyer ({ByteFormatter.Format(Store.SelectedDevBytes)})", $"Clean ({ByteFormatter.Format(Store.SelectedDevBytes)})")
                : Loc.T("Nettoyer la sélection", "Clean Selected");
        }
        CleanSelectedBtn.IsEnabled = !_confirmingClean && Store.IsDevFilterComplete
            && Store.SelectedDevCount > 0 && !Store.IsScanning && !Store.IsCleaning;

        var safeMode = Store.Mode == CleanupMode.Safe;
        string TabLabel(string name, int count, long bytes) => safeMode
            ? Loc.T($"{name} ({count}) · {ByteFormatter.Format(bytes)} supprimables définitivement",
                $"{name} ({count}) · {ByteFormatter.Format(bytes)} permanently deletable",
                $"{name} ({count}) · 可永久删除 {ByteFormatter.Format(bytes)}")
            : $"{name} ({count})";
        string SectionTab(string name, bool complete, string status, int count, long bytes) =>
            complete ? TabLabel(name, count, bytes) : $"{name} · {status}";
        var globalName = Loc.T("Caches globaux", "Global Caches");
        var globalTab = SectionTab(globalName, Store.IsDevGlobalComplete,
            Store.DevSectionStatusText(DevSectionKind.GlobalCache), Store.DevGlobalCacheCount, Store.DevGlobalCacheBytes);
        var projectTab = SectionTab(Loc.T("Artefacts de build", "Project build artifacts"), Store.IsDevDeepComplete,
            Store.DevSectionStatusText(DevSectionKind.ProjectArtifact), Store.DevProjectArtifactCount, Store.DevProjectArtifactBytes);
        var onDemandTab = SectionTab(Loc.T("Émulateurs et espaces IA", "Emulators & AI workspaces"), Store.IsDevDeepComplete,
            Store.DevSectionStatusText(DevSectionKind.AndroidAvd), Store.DevOnDemandCount, Store.DevOnDemandBytes);
        TabGlobalBtn.Content = globalTab;
        TabProjectBtn.Content = projectTab;
        TabOnDemandBtn.Content = onDemandTab;
        AutomationProperties.SetName(TabGlobalBtn, globalTab);
        AutomationProperties.SetName(TabProjectBtn, projectTab);
        AutomationProperties.SetName(TabOnDemandBtn, onDemandTab);

        var activeTab = Store.DevFilter switch
        {
            DevSectionFilter.GlobalCache => TabGlobalBtn,
            DevSectionFilter.ProjectArtifact => TabProjectBtn,
            DevSectionFilter.OnDemand or DevSectionFilter.AndroidAvd or DevSectionFilter.OrphanWorktree => TabOnDemandBtn,
            _ => null
        };
        TabSelection.Select(activeTab);
        var selectedTabInk = ThemeBrushes.Get(this, "CategoryTabSelectedInk");
        var tabInk = ThemeBrushes.Get(this, "HeadingInk");
        var emptyTabInk = ThemeBrushes.Get(this, "ZeroCountInk");
        bool globalEmpty = Store.IsDevGlobalComplete && Store.DevGlobalCacheCount == 0;
        bool projectEmpty = Store.IsDevDeepComplete && Store.DevProjectArtifactCount == 0;
        bool onDemandEmpty = Store.IsDevDeepComplete && Store.DevOnDemandCount == 0;
        TabGlobalBtn.Foreground = ReferenceEquals(activeTab, TabGlobalBtn) ? selectedTabInk : globalEmpty ? emptyTabInk : tabInk;
        TabProjectBtn.Foreground = ReferenceEquals(activeTab, TabProjectBtn) ? selectedTabInk : projectEmpty ? emptyTabInk : tabInk;
        TabOnDemandBtn.Foreground = ReferenceEquals(activeTab, TabOnDemandBtn) ? selectedTabInk : onDemandEmpty ? emptyTabInk : tabInk;

        string hintText = Store.Mode == CleanupMode.Safe
            ? CleanupModeText.SafeModeDevToolsHint()
            : Store.DevFilter switch
            {
                DevSectionFilter.ProjectArtifact => Loc.T(
                    "Regroupés par langage. Les caches de build sont régénérés au prochain build ; les dossiers de dépendances et les environnements virtuels Python (comme node_modules, .venv/venv) nécessitent une réinstallation des dépendances après nettoyage.",
                    "Grouped by language. Build caches regenerate on the next build; dependency folders and Python virtual environments (such as node_modules, .venv/venv) need their dependencies reinstalled after cleaning."),
                DevSectionFilter.OnDemand or DevSectionFilter.AndroidAvd or DevSectionFilter.OrphanWorktree => Loc.T(
                    "À vérifier au cas par cas : émulateurs Android et espaces de travail IA. Les éléments protégés par Git restent verrouillés et ne peuvent pas être sélectionnés.",
                    "Check as needed: Android emulators and AI workspaces. Git-protected items stay locked and cannot be selected."),
                _ => Loc.T(
                    "Regroupés par langage et outil. Les caches se reconstruisent généralement après nettoyage ; vérifiez les éléments marqués « À vérifier ».",
                    "Grouped by language and tool. Caches usually rebuild after cleaning; review items marked \"Check first\".",
                    "缓存清理后通常自动重建；标有「清理前确认」的项目需核对")
            };
        ToolTipService.SetToolTip(BtnTabHint, hintText);
        AutomationProperties.SetName(BtnTabHint, hintText);
        AutomationProperties.SetHelpText(BtnTabHint, hintText);
        bool showSectionBadge = Store.DevFilter != DevSectionFilter.GlobalCache;
        bool showSafeBadge = Store.DevFilter != DevSectionFilter.GlobalCache;
        foreach (var item in Store.DevItems)
        {
            item.ShowSectionBadge = showSectionBadge;
            item.ShowSafeBadge = showSafeBadge;
        }

        var selectAllLabel = Loc.T("Tout sélectionner dans cette catégorie", "Select All in Category", "全选本类");
        SelectAllCheck.Content = selectAllLabel;
        AutomationProperties.SetName(SelectAllCheck, selectAllLabel);
        SelectAllCheck.IsEnabled = Store.IsDevFilterComplete;
        _isUpdatingSelectAll = true;
        SelectAllCheck.IsChecked = Store.IsAllDevSelected;
        _isUpdatingSelectAll = false;
        SelectionSummary.Text = Store.SelectedDevSummaryText;
        SelectionSummary.Visibility = Store.SelectedDevCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        SortLabel.Text = Loc.T("Trier par :", "Sort by:", "排序方式");
        _sortCombo.Refresh(UpdateSortCombo, SyncUi);

        bool filterComplete = Store.IsDevFilterComplete;
        EmptyTitle.Text = filterComplete
            ? Loc.T("Aucun cache ou artefact de développement", "No developer caches or build artifacts found")
            : Store.DevFilterStatusText(Store.DevFilter);
        EmptySubtitle.Text = filterComplete
            ? Loc.T(
                "Lancez une analyse pour inspecter npm, NuGet, Cargo, Gradle et vos projets sur les disques sélectionnés.",
                "Run a scan to inspect npm, NuGet, Cargo, Gradle, and your projects on the selected drives.")
            : "";
        EmptySubtitle.Visibility = filterComplete ? Visibility.Visible : Visibility.Collapsed;

        EmptyState.Visibility = Store.FilteredDevItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DevListView.Visibility = Store.FilteredDevItems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnScanClick(object sender, RoutedEventArgs e) => _ = Store.ScanDevToolsAsync();

    private async void OnCleanSelectedClick(object sender, RoutedEventArgs e)
    {
        if (!Store.IsDevFilterComplete) return;
        var selected = Store.SelectedDevItems.ToList();
        if (_confirmingClean || selected.Count == 0) return;
        if (Store.Mode == CleanupMode.Safe)
        {
            _confirmingClean = true;
            SyncUi();
            try
            {
                using var guard = new ConfirmationGuard(Store, () => selected.SequenceEqual(Store.SelectedDevItems));
                guard.Watch(Store.FilteredDevItems, selections: true);
                var session = await Store.PrepareSafePermanentAsync([], selected, CleanupOrigin.InteractiveDevTools);
                if (!guard.IsValid() || session is null) return;
                if (!session.Plan.HasTargets)
                {
                    await DeletionConfirmDialog.ShowNoPermanentTargetsAsync(XamlRoot, session.Plan);
                    return;
                }
                if (await DeletionConfirmDialog.ConfirmPermanentAsync(XamlRoot, session.Plan, guard.IsValid)
                    && guard.IsValid())
                    await Store.ExecuteSafePermanentAsync(session, () => DeletionConfirmDialog.ShowApprovalRejectedAsync(XamlRoot));
            }
            finally
            {
                _confirmingClean = false;
                SyncUi();
            }
            return;
        }
        var candidates = selected.Select(i =>
            new DeletionConfirmDialog.Candidate(i.Title, i.Subtitle, i.Bytes, i.Level, i.Id)).ToList();
        using var carefulGuard = new ConfirmationGuard(Store, () => selected.SequenceEqual(Store.SelectedDevItems));
        carefulGuard.Watch(Store.FilteredDevItems, selections: true);
        _confirmingClean = true;
        SyncUi();
        try
        {
            if (await DeletionConfirmDialog.ConfirmAsync(XamlRoot, candidates, carefulGuard.IsValid) && carefulGuard.IsValid())
                await Store.CleanSelectedDevAsync();
        }
        finally
        {
            _confirmingClean = false;
            SyncUi();
        }
    }

    private void TabGlobal_Click(object sender, RoutedEventArgs e) => SetDevFilter(DevSectionFilter.GlobalCache);
    private void TabProject_Click(object sender, RoutedEventArgs e) => SetDevFilter(DevSectionFilter.ProjectArtifact);
    private void TabOnDemand_Click(object sender, RoutedEventArgs e) => SetDevFilter(DevSectionFilter.OnDemand);

    private void SetDevFilter(DevSectionFilter filter)
    {
        Store.DevFilter = filter;
        Store.ApplyDevFilter();
    }

    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingSelectAll) return;
        if (!Store.IsDevFilterComplete)
        {
            _isUpdatingSelectAll = true;
            SelectAllCheck.IsChecked = Store.IsAllDevSelected;
            _isUpdatingSelectAll = false;
            return;
        }
        Store.SelectAllDev(SelectAllCheck.IsChecked == true);
    }

    private void UpdateSortCombo()
    {
        ComboBoxText.SetAutomationName(SortCombo, Loc.T("Trier par :", "Sort by:"));
        bool changed = ComboBoxText.Set(SortLargestItem, Loc.T("Plus volumineux", "Largest"));
        changed |= ComboBoxText.Set(SortNameItem, Loc.T("Nom", "Name"));
        changed |= ComboBoxText.Set(SortDateItem, Loc.T("Date de modification", "Date Modified"));
        int sortIndex = Store.DevSort switch
        {
            SortOrder.Name => 1,
            SortOrder.DateModified => 2,
            _ => 0
        };
        if (SortCombo.SelectedIndex != sortIndex) SortCombo.SelectedIndex = sortIndex;
        if (changed) _sortCombo.Reselect();
    }

    private void OnSortCommitted()
    {
        var sort = SortCombo.SelectedIndex switch
        {
            1 => SortOrder.Name,
            2 => SortOrder.DateModified,
            _ => SortOrder.Largest,
        };
        if (Store.DevSort == sort) return;
        Store.DevSort = sort;
        Store.ApplyDevFilter();
    }

    private void OnRevealItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string p } && !string.IsNullOrEmpty(p))
            ExplorerReveal.Show(p);
    }

    private void OnExcludeItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string p } && !string.IsNullOrEmpty(p))
            Store.ExcludePath(p);
    }
}
