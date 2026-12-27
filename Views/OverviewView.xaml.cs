using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using PurgeWin.Controls;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class OverviewView : UserControl
{
    private PurgeStore Store => PurgeStore.Shared;
    private readonly InsetClip _usedClip;
    private float _lastInset;
    private bool _confirmingClean;
    private bool _scanRefreshQueued;

    public OverviewView()
    {
        InitializeComponent();

        // Clip a fixed set of ticks so their width and spacing never change with disk usage.
        foreach (var path in new[] { FreeSpace, UsedSpace })
        {
            var ticks = new GeometryGroup();
            for (int x = 5; x < CapacityScale.Width; x += 10)
                ticks.Children.Add(new LineGeometry { StartPoint = new(x, 3), EndPoint = new(x, 23) });
            path.Data = ticks;
        }
        var visual = ElementCompositionPreview.GetElementVisual(UsedSpace);
        _usedClip = visual.Compositor.CreateInsetClip();
        visual.Clip = _usedClip;

        Store.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PurgeStore.ScopeTitle) or nameof(PurgeStore.IsAllDrives) or nameof(PurgeStore.DriveCatalogVersion) or nameof(PurgeStore.IsCleaning)) RebuildDriveButtons();
            // One volume publication raises totals and selection notifications
            // for many rows. Render the latest state once per dispatcher turn.
            if (Store.IsScanning && e.PropertyName is not (nameof(PurgeStore.IsScanning)
                or nameof(PurgeStore.IsCleaning) or nameof(PurgeStore.ActiveClean)))
            {
                if (_scanRefreshQueued) return;
                _scanRefreshQueued = DispatcherQueue.TryEnqueue(() =>
                {
                    _scanRefreshQueued = false;
                    UpdateUI();
                });
                if (_scanRefreshQueued) return;
            }
            UpdateUI();
        };
        Store.Drives.CollectionChanged += (_, _) => RebuildDriveButtons();
        Loc.LanguageChanged += () => { RebuildDriveButtons(); UpdateUI(); };
        Theme.ThemeBrushes.ThemeChanged += () =>
        {
            RebuildDriveButtons();
            BtnScanAll.Refresh();
            BtnCleanSafe.Refresh();
            UpdateUI();
        };
        Loaded += (_, _) => { Store.RefreshAutomaticCleanupEstimate(); RebuildDriveButtons(); UpdateUI(); };
    }

    private void Summary_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Available content width can be much smaller than the window at high display scaling.
        bool stacked = e.NewSize.Width < 540;
        if (stacked == (Grid.GetRow(CleanupPanel) == 1)) return;
        Grid.SetRow(CleanupPanel, stacked ? 1 : 0);
        Grid.SetColumn(CleanupPanel, stacked ? 0 : 1);
        CleanupDetails.MaxWidth = stacked ? double.PositiveInfinity : 296;
        Summary.ColumnSpacing = stacked ? 0 : 16;
        Summary.RowSpacing = stacked ? 14 : 0;
    }

    private void UpdateUI()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(UpdateUI); return; }
        TxtPageTitle.Text = Loc.T("Nettoyer", "Clean") + (Store.IsAllDrives ? "" : " · " + Store.ScopeTitle);
        TxtLastScan.Text = Store.HasActiveDrives && !Store.IsScanning ? Store.LastScanText : Store.ScopeStatus;
        AutomationProperties.SetName(DrivePillsPanel, Loc.T("Disques :", "Drives:"));

        BtnScanAll.IsBusy = Store.IsScanning;
        BtnScanAll.Content = Store.IsScanning
            ? Loc.T("Analyse en cours...", "Scanning...")
            : Loc.T("Tout analyser", "Scan Everything");
        BtnScanAll.IsEnabled = !Store.IsCleaning && !Store.IsScanning && Store.HasActiveDrives;

        UpdateCleanup();
        UpdateCapacity();
        UpdateCategories();
    }

    private void UpdateCleanup()
    {
        long safeBytes = Store.SafeBytes;
        bool canView = Store.CanViewCleanEstimate;
        bool showEstimate = Store.SafeEstimateAvailable && Store.HasActiveDrives && canView;
        string size = ByteFormatter.Format(safeBytes);
        TxtEstimateLabel.Text = CleanupModeText.OverviewEstimateLabel(Store.Mode);
        TxtEstimate.Text = showEstimate ? size : "—";
        BtnCleanSafe.IsBusy = Store.IsCleaning;
        BtnCleanSafe.IsEnabled = !_confirmingClean && Store.CanRequestHomeClean;
        BtnCleanSafe.Role = Store.Mode == CleanupMode.Safe ? ButtonRole.Warning : ButtonRole.Safe;
        if (Store.IsCleaning)
        {
            BtnCleanSafe.Content = Loc.T("Nettoyage en cours", "Cleaning", "正在清理");
            CleaningBanner.Visibility = Store.ActiveClean is null ? Visibility.Visible : Visibility.Collapsed;
            TxtCleaningBannerTitle.Text = Loc.T("Nettoyage en cours...", "Cleaning in progress...");
            TxtCleaningBannerSub.Text = string.IsNullOrWhiteSpace(Store.CleaningLabel)
                ? (Store.Mode == CleanupMode.Safe
                    ? Loc.T("Suppression définitive en cours...", "Permanent deletion in progress...", "正在永久删除...")
                    : Loc.T("Suppression sécurisée vers la Corbeille...", "Safe removal to Recycle Bin..."))
                : Store.CleaningLabel;
        }
        else
        {
            CleaningBanner.Visibility = Visibility.Collapsed;
            BtnCleanSafe.Content = CleanupModeText.OverviewSafeAction(Store.Mode, showEstimate, size);
        }
        AutomationProperties.SetName(BtnCleanSafe, Store.IsCleaning
            ? CleanupModeText.OverviewSafeActionAutomation(Store.Mode, showEstimate, size, true)
            : CleanupModeText.OverviewSafeActionAutomation(Store.Mode, showEstimate, size, false));
        AutomationProperties.SetHelpText(BtnCleanSafe, "");
    }

    private void UpdateCapacity()
    {
        var used = ByteFormatter.Format(Store.DiskUsed);
        var total = ByteFormatter.Format(Store.DiskTotal);
        var free = ByteFormatter.Format(Store.DiskFree);
        var percent = ByteFormatter.Percent(Store.DiskUsed, Store.DiskTotal);
        bool available = Store.HasActiveDrives && Store.DiskTotal > 0;
        TxtDiskUsed.Text = available ? Loc.Format($"{used} utilisés", $"{used} used") : "—";
        TxtDiskTotal.Text = available ? Loc.Format($"sur {total}", $"of {total}") : "";
        TxtDiskFree.Text = available ? Loc.Format($"{free} libres", $"{free} free") : "";
        TxtDiskPercent.Text = available ? Loc.Format($"{percent} utilisés", $"{percent} used") : "";
        TxtDiskBarHint.Text = Loc.T("Les estimations par catégorie peuvent se recouper. Ne les additionnez pas.",
            "Category estimates can overlap and should not be added together.");

        // Only the filesystem's used/free split belongs on the scale.
        double fraction = available ? Math.Clamp((double)Store.DiskUsed / Store.DiskTotal, 0, 1) : 0;
        float inset = (float)(CapacityScale.Width * (1 - fraction));
        if (_lastInset == inset) return;
        float previous = _lastInset;
        _lastInset = inset;
        _usedClip.RightInset = inset;
        if (IsLoaded && LiquidMotion.Enabled && available)
        {
            var slide = _usedClip.Compositor.CreateScalarKeyFrameAnimation();
            slide.Duration = TimeSpan.FromMilliseconds(420);
            slide.InsertKeyFrame(0, previous);
            slide.InsertKeyFrame(1, inset);
            _usedClip.StartAnimation(nameof(InsetClip.RightInset), slide);
        }
    }

    private void UpdateCategories()
    {
        TxtCachesTitle.Text = Loc.T("Caches d'applications", "App Caches");
        TxtDevTitle.Text = Loc.T("Outils de développement", "Dev Tools");
        TxtLargeTitle.Text = Loc.T("Fichiers volumineux", "Large Files");
        TxtOneDriveTitle.Text = Loc.T("OneDrive (espace local)", "OneDrive (local space)");
        TxtUninstallTitle.Text = Loc.T("Applications & Restes orphelins", "Installed Apps & Leftovers");
        TxtCleanupScopeHint.Text = Loc.T(
            "Seuls les montants indiqués comptent pour le nettoyage en un clic. Les chemins communs ne sont comptés qu'une fois, dans une seule catégorie ; les autres éléments sont à examiner.",
            "Only the marked amounts count toward one-click cleanup. Shared paths are counted once in one category; other items are for review.");

        TxtCachesSubtitle.Text = Store.CanViewCleanCategory(CleanCategory.AppCaches)
            ? (Store.CacheItems.Count == 0 || !Store.SafeEstimateAvailable
                ? Store.CacheSubtitle : SafeEstimate(
                    Store.Mode == CleanupMode.Safe ? Store.SafeCacheItemEstimateCount : Store.CacheItems.Count,
                    Store.SafeCacheBytes))
            : Store.CategoryStatusText(CleanCategory.AppCaches);
        ShowAmount(TxtCachesSize, TxtCachesPercent, () => Store.CacheBytes, CleanCategory.AppCaches);

        bool devGlobalViewable = Store.CanViewCleanCategory(CleanCategory.DevGlobalCaches);
        bool devAllViewable = Store.CanViewCleanCategory(CleanCategory.DevTools);
        TxtDevSubtitle.Text = devGlobalViewable
            ? (Store.DevItems.Count == 0 || !Store.SafeEstimateAvailable
                ? (devAllViewable ? Store.DevSubtitle : Store.DevGlobalSubtitle)
                : SafeEstimate(
                    Store.Mode == CleanupMode.Safe ? Store.SafeDevItemEstimateCount : Store.DevItems.Count,
                    Store.SafeDevBytes))
            : Store.CategoryStatusText(CleanCategory.DevGlobalCaches);
        ShowAmount(TxtDevSize, TxtDevPercent, () => Store.DevBytes, CleanCategory.DevGlobalCaches);

        TxtLargeSubtitle.Text = Store.CanViewCleanCategory(CleanCategory.LargeFiles)
            ? Store.LargeSubtitle : Store.CategoryStatusText(CleanCategory.LargeFiles);
        ShowAmount(TxtLargeSize, TxtLargePercent, () => Store.LargeFileBytes, CleanCategory.LargeFiles);

        bool hasOneDrive = Store.IsOneDriveAvailable;
        RowOneDrive.Visibility = SepOneDrive.Visibility = hasOneDrive ? Visibility.Visible : Visibility.Collapsed;
        TxtOneDriveSubtitle.Text = Store.CanViewCleanCategory(CleanCategory.OneDrive)
            ? Store.OneDriveSubtitle : Store.CategoryStatusText(CleanCategory.OneDrive);
        ShowAmount(TxtOneDriveSize, TxtOneDrivePercent, () => Store.OneDriveLocalBytes, CleanCategory.OneDrive);

        TxtUninstallSubtitle.Text = Store.CanViewCleanCategory(CleanCategory.Uninstaller)
            ? Store.UninstallSubtitle : Store.CategoryStatusText(CleanCategory.Uninstaller);
        ShowAmount(TxtUninstallSize, TxtUninstallPercent, () => Store.InstalledAppBytes + Store.LeftoverBytes, CleanCategory.Uninstaller);

        static string SafeEstimate(int count, long bytes)
        {
            var size = ByteFormatter.Format(bytes);
            return Loc.Format($"{count} éléments · {size} comptés dans l'estimation", $"{count} items · {size} counted in the estimate");
        }

        void ShowAmount(TextBlock size, TextBlock percent, Func<long> bytes, CleanCategory category)
        {
            bool measured = Store.DiskTotal > 0 && Store.GetCleanCategoryState(category).CanView;
            if (!measured)
            {
                size.Text = "—";
                percent.Text = "";
                return;
            }
            long value = bytes();
            size.Text = ByteFormatter.Format(value);
            percent.Text = ByteFormatter.Percent(value, Store.DiskTotal);
        }
    }

    private async void BtnScanAll_Click(object sender, RoutedEventArgs e) =>
        await Store.ScanEverythingAsync();

    private async void BtnCleanSafe_Click(object sender, RoutedEventArgs e)
    {
        if (Store.Mode != CleanupMode.Safe)
        {
            await Store.CleanSafeItemsAsync();
            return;
        }
        if (_confirmingClean || !Store.CanRequestHomeClean) return;
        _confirmingClean = true;
        UpdateUI();
        try
        {
            using var lease = await Store.AcquireHomeCleanAsync();
            if (lease is null) return;
            var targetPaths = Store.HomeAutomaticTargetPaths();
            using var guard = new ConfirmationGuard(Store, () =>
                Store.CanAutoCleanSafeItems && Store.HasAutomaticCleanupCandidates,
                targetPaths, [CleanCategory.AppCaches, CleanCategory.DevGlobalCaches], trackSelection: false);
            guard.Watch(Store.CacheItems, selections: true);
            guard.Watch(Store.DevItems, selections: true);
            var session = await Store.PrepareSafeHomeAsync(lease, guard.Expected);
            if (!guard.IsValid() || session is null) return;
            if (!session.Plan.HasTargets)
            {
                await DeletionConfirmDialog.ShowNoPermanentTargetsAsync(XamlRoot, session.Plan);
                return;
            }
            if (await DeletionConfirmDialog.ConfirmPermanentAsync(XamlRoot, session.Plan, guard.IsValid)
                && guard.IsValid())
                await Store.ExecuteSafePermanentAsync(session, () => DeletionConfirmDialog.ShowApprovalRejectedAsync(XamlRoot),
                    lease, guard.Expected);
        }
        finally
        {
            _confirmingClean = false;
            UpdateUI();
        }
    }

    private void RowAppCaches_Click(object sender, RoutedEventArgs e) =>
        Store.SelectedTab = AppTab.AppCaches;

    private void RowDevTools_Click(object sender, RoutedEventArgs e) =>
        Store.SelectedTab = AppTab.DevTools;

    private void RowLargeFiles_Click(object sender, RoutedEventArgs e) =>
        Store.SelectedTab = AppTab.LargeFiles;

    private void RowOneDrive_Click(object sender, RoutedEventArgs e) =>
        Store.SelectedTab = AppTab.OneDrive;

    private void RowUninstaller_Click(object sender, RoutedEventArgs e) =>
        Store.SelectedTab = AppTab.Uninstaller;
}
