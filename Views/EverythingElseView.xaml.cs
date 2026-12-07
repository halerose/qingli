using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media.Animation;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;
using Windows.UI.ViewManagement;

namespace PurgeWin.Views;

public sealed partial class EverythingElseView : UserControl
{
    private PurgeStore Store => PurgeStore.Shared;
    private List<EverythingElseFolder> _entries = [];
    private List<EverythingElseFolder> _visible = [];
    private List<EverythingElseFolder>? _rootEntries;
    private EverythingElseFolder? _selected;
    private string? _path;
    private readonly Dictionary<string, double> _offsets = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _load;
    private long _revision = -1;
    private bool _syncing, _busy, _loadFailed, _hasResults;
    private int _bucket;
    private readonly Storyboard _mapEntrance = new();
    private readonly UISettings _motionSettings = new();
    private int _breadcrumbNavigationVersion;
#if PURGE_UX_TEST
    internal bool? MapAnimationsOverride { get; set; }
    internal bool? BreadcrumbAnimationsOverride { get; set; }
    private bool BreadcrumbAnimationsEnabled => BreadcrumbAnimationsOverride ?? _motionSettings.AnimationsEnabled;
    internal int MapEntranceCount { get; private set; }
    internal bool MapEntranceIsPlaying => _mapEntrance.GetCurrentState() == ClockState.Active;
    private bool MapAnimationsEnabled => MapAnimationsOverride ?? _motionSettings.AnimationsEnabled;
#else
    private bool MapAnimationsEnabled => _motionSettings.AnimationsEnabled;
    private bool BreadcrumbAnimationsEnabled => _motionSettings.AnimationsEnabled;
#endif

    public EverythingElseView()
    {
        InitializeComponent();
        if (Store.Settings.SmallFileThresholdBytes <= 0 || Store.Settings.SmallFileThresholdBytes > SmallFileGrouping.MaximumThreshold)
            Store.Settings.SmallFileThresholdBytes = SmallFileGrouping.DefaultThreshold;
        BreadcrumbScroll.AddHandler(UIElement.PointerWheelChangedEvent,
            new PointerEventHandler(OnBreadcrumbWheelChanged), true);
        InitializeMapEntrance();
        Loaded += (_, _) =>
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                _motionSettings.AnimationsEnabledChanged += OnAnimationsEnabledChanged;
            Store.PropertyChanged += OnStoreChanged;
            Store.EverythingElseFolders.CollectionChanged += OnRootChanged;
            Loc.LanguageChanged += SyncTexts;
            ThemeBrushes.ThemeChanged += RenderTreemap;
            SyncTexts(); ResetScope();
        };
        Unloaded += (_, _) =>
        {
            _breadcrumbNavigationVersion++;
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                _motionSettings.AnimationsEnabledChanged -= OnAnimationsEnabledChanged;
            Store.PropertyChanged -= OnStoreChanged;
            Store.EverythingElseFolders.CollectionChanged -= OnRootChanged;
            Loc.LanguageChanged -= SyncTexts;
            ThemeBrushes.ThemeChanged -= RenderTreemap;
            _load?.Cancel();
            _mapEntrance.Stop();
        };
    }

    private void OnAnimationsEnabledChanged(UISettings sender, object args)
    {
        if (!sender.AnimationsEnabled)
            DispatcherQueue.TryEnqueue(() => { if (!_motionSettings.AnimationsEnabled) _mapEntrance.Stop(); });
    }

    private void OnStoreChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PurgeStore.ScopeRevision) && _revision != Store.ScopeRevision) ResetScope();
        else if (e.PropertyName == nameof(PurgeStore.DiskUsed) && _revision == Store.ScopeRevision) UpdateCoverage();
    }
    private void OnRootChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_revision != Store.ScopeRevision) return;
        if (_path == null && !_busy) SetEntries(Store.EverythingElseFolders);
        else _rootEntries = Store.EverythingElseFolders.ToList();
    }

    private void ResetScope()
    {
        _breadcrumbNavigationVersion++;
        _revision = Store.ScopeRevision;
        _mapEntrance.Stop();
        _load?.Cancel(); _offsets.Clear(); _path = null; _selected = null; _rootEntries = null;
        _bucket = 0; FolderSearch.Text = "";
        if (Store.EverythingElsePhase == ScanPhase.Done || Store.EverythingElseFolders.Count > 0)
        {
            _busy = false;
            SetEntries(Store.EverythingElseFolders);
            UpdateBusy();
        }
        else _ = NavigateAsync(null);
        BuildBreadcrumbs();
    }

    private async Task NavigateAsync(string? path, bool restoreOffset = false, bool refreshRoot = false)
    {
        var context = Store.CurrentScanContext;
        if (path != null && !context.Scope.Allows(path)) return;
        bool pathChanged = !string.Equals(path, _path, StringComparison.OrdinalIgnoreCase);
        bool enteringFolder = path != null && !restoreOffset
            && !string.Equals(path, _path, StringComparison.OrdinalIgnoreCase);
        _mapEntrance.Stop();
        if (!string.Equals(path, _path, StringComparison.OrdinalIgnoreCase))
            _offsets[_path ?? ""] = ExplorerScroll.VerticalOffset;
        var offset = restoreOffset ? _offsets.GetValueOrDefault(path ?? "") : 0;
        _load?.Cancel(); _load?.Dispose();
        var load = _load = CancellationTokenSource.CreateLinkedTokenSource(context.Token);
        _path = path; _selected = null; _bucket = 0;
        _loadFailed = _hasResults = false;
        _busy = true; _entries = []; FolderSearch.Text = "";
        RefreshEntries(); BuildBreadcrumbs(); UpdateBusy();
        if (pathChanged) RevealCurrentBreadcrumb();
        try
        {
            var entries = path == null
                ? (!refreshRoot && _rootEntries is { } cached
                    ? cached : await EverythingElseScanner.MeasureAsync(context.Scope, load.Token))
                : await FolderExplorer.ReadAsync(path, context.Scope, load.Token);
            if (load.IsCancellationRequested || !ReferenceEquals(context, Store.CurrentScanContext)) return;
            SetEntries(entries);
            if (enteringFolder) PlayMapEntrance();
            // Recalculate the newly restored list before clamping its scroll offset.
            ExplorerScroll.UpdateLayout();
            ExplorerScroll.ChangeView(null, offset, null, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!load.IsCancellationRequested)
            {
                _loadFailed = true;
                FolderStatus.Text = Loc.T("Dossier inaccessible. Revenez en arrière ou actualisez.", "Folder unavailable. Go back or refresh.");
                App.LogCrash("Folder explorer", ex);
            }
        }
        finally
        {
            if (ReferenceEquals(load, _load))
            {
                _busy = false; UpdateBusy();
            }
        }
    }

    private void SetEntries(IEnumerable<EverythingElseFolder> entries)
    {
        _loadFailed = false;
        _hasResults = true;
        _entries = entries.ToList();
        if (_path == null) _rootEntries = _entries;
        _selected = _entries.FirstOrDefault(i => i.IsDirectory && i.Bytes > 0) ?? _entries.FirstOrDefault();
        FolderStatus.Text = FolderReadyText();
        RefreshEntries();
    }

    private void SyncTexts()
    {
        _syncing = true;
        PageTitle.Text = Loc.T("Explorer l'espace disque", "Explore disk space");
        PageSubtitle.Text = Loc.T("Carte, recherche et navigation dans les dossiers. Aucune suppression ici.",
            "Map, search and folder navigation. Nothing is deleted here.");
        RefreshBtn.Content = Loc.T("Actualiser", "Refresh");
        Bucket1Title.Text = Loc.T("Géré dans les apps", "Managed in apps");
        Bucket2Title.Text = Loc.T("Vos fichiers", "Your files");
        Bucket3Title.Text = Loc.T("Profils et données d'apps", "App profiles and data");
        Bucket4Title.Text = Loc.T("Géré par Windows", "Managed by Windows");
        BucketPicker.ItemsSource = new[] { Loc.T("Tout", "All"), Bucket1Title.Text, Bucket2Title.Text,
            Bucket3Title.Text, Bucket4Title.Text };
        BucketPicker.SelectedIndex = _bucket;
        FolderSearch.PlaceholderText = Loc.T("Rechercher un dossier ou un chemin", "Search folders or paths");
        GroupSmallFilesCheck.Content = Loc.T("Regrouper les petits fichiers", "Group small files");
        GroupSmallFilesCheck.IsChecked = Store.Settings.GroupSmallFiles;
        SmallFileThreshold.Text = (Store.Settings.SmallFileThresholdBytes / 1_000_000m).ToString(Loc.FormattingCulture);
        SmallFileThreshold.IsEnabled = ApplyThresholdBtn.IsEnabled = Store.Settings.GroupSmallFiles;
        ApplyThresholdBtn.Content = Loc.T("Appliquer", "Apply");
        ThresholdHelp.Text = Loc.T("Seuil en Mo (décimal) : fichiers strictement inférieurs. La vue de tous les disques n'est pas regroupée.",
            "Threshold in MB (decimal): files strictly smaller. The all-drives view is not grouped.");
        ThresholdError.Text = Loc.T("Entrez un nombre de 0,000001 à 1 000 000 Mo, précis à l'octet.",
            "Enter a number from 0.000001 to 1,000,000 MB, precise to one byte.");
        AutomationProperties.SetName(SmallFileThreshold, Loc.T("Seuil des petits fichiers en Mo", "Small file threshold in MB"));
        CloseGroupBtn.Content = Loc.T("Fermer la liste", "Close list");
        ExploreBtn.Content = Loc.T("Explorer le dossier", "Explore folder");
        RevealBtn.Content = Loc.T("Afficher dans Windows", "Show in Windows");
        UnmappedEntries.Header = Loc.T("Éléments hors carte", "Items outside the map");
        AutomationProperties.SetName(BucketPicker, Loc.T("Catégorie de dossiers", "Folder category"));
        AutomationProperties.SetName(CopyPathBtn, Loc.T("Copier le chemin", "Copy path"));
        CoverageNote.Text = Loc.T(
            "L’écart peut inclure des fichiers ignorés et des métadonnées du disque.",
            "The difference can include skipped files and disk metadata.");
        MapEmpty.Text = Loc.T("Aucun élément de taille positive à afficher sur la carte.", "No items with a size to show on the map.");
        if (_loadFailed)
            FolderStatus.Text = Loc.T("Dossier inaccessible. Revenez en arrière ou actualisez.", "Folder unavailable. Go back or refresh.");
        else if (_busy)
            FolderStatus.Text = Loc.T("Lecture des dossiers… Vous pouvez toujours faire défiler ou revenir en arrière.",
                "Reading folders… You can still scroll or go back.");
        else
            FolderStatus.Text = FolderReadyText();
        _syncing = false;
        RefreshEntries(); BuildBreadcrumbs();
    }

    private string FolderReadyText() =>
        Loc.T("Lecture seule · L’analyse peut être partielle. Les tailles affichées sont arrondies au supérieur.",
            "Read only · Scans can be partial. Displayed sizes are rounded up.")
        + (_path != null && _entries.Count >= 2000 ? Loc.T(" · 2 000 premiers éléments.", " · First 2,000 items.") : "");

    private void UpdateBusy()
    {
        FolderBusy.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed; FolderBusy.IsActive = _busy;
        RefreshBtn.IsEnabled = !_busy && Store.HasActiveDrives; RefreshBtn.IsBusy = _busy;
        if (_busy) FolderStatus.Text = Loc.T("Lecture des dossiers… Vous pouvez toujours faire défiler ou revenir en arrière.",
            "Reading folders… You can still scroll or go back.");
    }

    private async void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (_path == null)
        {
            Store.OverviewPage = OverviewSubPage.Summary;
            return;
        }

        string? parent = Path.GetDirectoryName(_path);
        var roots = Store.CurrentScanContext.Scope.Roots;
        if (roots.Count == 1 && string.Equals(roots[0], parent, StringComparison.OrdinalIgnoreCase))
            parent = null;
        await NavigateAsync(parent, restoreOffset: true);
    }
    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await RefreshCurrentFolderAsync();
    public Task RefreshCurrentFolderAsync()
    {
        if (_path == null) Store.RefreshDisk();
        return NavigateAsync(_path, refreshRoot: true);
    }
}
