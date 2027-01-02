using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PurgeWin.Controls;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class OverviewView : UserControl
{
    private PurgeStore Store => PurgeStore.Shared;
    internal Border ModeSwitchHost => OverviewModeSwitchHost;
    private readonly DispatcherQueueTimer _scanCaptionTimer;
    private long? _scanCaptionScope;
    private bool _confirmingClean;

    public OverviewView()
    {
        InitializeComponent();
        _scanCaptionTimer = DispatcherQueue.CreateTimer();
        _scanCaptionTimer.Interval = TimeSpan.FromSeconds(5);
        _scanCaptionTimer.IsRepeating = false;
        _scanCaptionTimer.Tick += (_, _) => HideScanCaption();

        Store.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PurgeStore.ScopeTitle) or nameof(PurgeStore.IsAllDrives) or nameof(PurgeStore.DriveCatalogVersion) or nameof(PurgeStore.IsCleaning)) RebuildDriveButtons();
            UpdateUI();
        };
        Store.Drives.CollectionChanged += (_, _) => RebuildDriveButtons();
        Loc.LanguageChanged += () => { RebuildDriveButtons(); UpdateUI(); };
        ThemeBrushes.ThemeChanged += RefreshAppearance;
        ActualThemeChanged += (_, _) => RefreshAppearance();
        Loaded += (_, _) =>
        {
            LiquidMotion.SettingsChanged += RefreshAppearance;
            Store.ManualScanCompleted += ShowScanCaption;
            Store.RefreshAutomaticCleanupEstimate();
            RebuildDriveButtons();
            UpdateUI();
        };
        Unloaded += (_, _) =>
        {
            Store.ManualScanCompleted -= ShowScanCaption;
            HideScanCaption();
            LiquidMotion.SettingsChanged -= RefreshAppearance;
        };
    }

    private void RefreshAppearance()
    {
        if (DispatcherQueue is { HasThreadAccess: false } queue) { queue.TryEnqueue(RefreshAppearance); return; }
        RebuildDriveButtons();
        BtnScanAll.Refresh();
        BtnCleanSafe.Refresh();
        UpdateUI();
    }

    private void ScanToolbar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool stacked = e.NewSize.Width < 460;
        if (stacked == (Grid.GetRow(ScanActions) == 1)) return;
        Grid.SetRow(ScanActions, stacked ? 1 : 0);
        Grid.SetColumn(ScanActions, stacked ? 0 : 1);
        ScanToolbar.ColumnSpacing = stacked ? 0 : 12;
        ScanToolbar.RowSpacing = stacked ? 8 : 0;
    }

    private void Summary_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Available content width can be much smaller than the window at high display scaling.
        bool stacked = e.NewSize.Width < 540;
        if (stacked == (Grid.GetRow(CleanupPanel) == 1)) return;
        Grid.SetRow(CleanupPanel, stacked ? 1 : 0);
        Grid.SetColumn(CleanupPanel, stacked ? 0 : 1);
        CleanupPanel.MinWidth = stacked ? 0 : 280;
        CleanupPanel.MaxWidth = stacked ? double.PositiveInfinity : 324;
        Summary.ColumnSpacing = stacked ? 0 : 16;
        Summary.RowSpacing = stacked ? 14 : 0;
    }

    private void UpdateUI()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(UpdateUI); return; }
        AutomationProperties.SetName(DrivePillsPanel, Loc.T("Disques :", "Drives:"));

        bool hasDrives = Store.HasActiveDrives;
        if (_scanCaptionScope is { } scope && (Store.IsScanning || !hasDrives || scope != Store.ScopeRevision))
            HideScanCaption();
        TxtOverviewLastScan.Text = Loc.T("Mis à jour à l'instant", "Updated just now", "刚刚更新");
        BtnScanAll.IsBusy = Store.IsScanning;
        TxtScanAll.Text = Store.IsScanning
            ? Loc.T("Analyse en cours...", "Scanning...")
            : Loc.T("Analyser", "Scan");
        ScanAllIcon.Visibility = Store.IsScanning ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(BtnScanAll, TxtScanAll.Text);
        string scanDetails = ScanTimeDescription();
        if (AutomationProperties.GetHelpText(BtnScanAll) != scanDetails)
        {
            ToolTipService.SetToolTip(BtnScanAll, scanDetails);
            AutomationProperties.SetHelpText(BtnScanAll, scanDetails);
        }
        BtnScanAll.IsEnabled = !Store.IsCleaning && !Store.IsScanning && hasDrives;

        bool showEstimate = hasDrives && Store.CanViewCleanEstimate && Store.SafeEstimateAvailable;
        UpdateCleanup(showEstimate);
        UpdateCapacity();
        UpdateCategories(showEstimate);
    }

    private string ScanTimeDescription()
    {
        if (Store.LastScan is not { } lastScan)
            return Loc.T("Pas encore analysé", "Not scanned yet", "尚未扫描");
        string when = lastScan.ToString("G", Loc.FormattingCulture);
        return Loc.T($"Dernière analyse {when}", $"Last scanned {when}", $"上次扫描 {when}");
    }

    private void ShowScanCaption()
    {
        _scanCaptionScope = Store.ScopeRevision;
        TxtOverviewLastScan.Visibility = Visibility.Visible;
        _scanCaptionTimer.Stop();
        _scanCaptionTimer.Start();
    }

    private void HideScanCaption()
    {
        _scanCaptionTimer.Stop();
        _scanCaptionScope = null;
        TxtOverviewLastScan.Visibility = Visibility.Collapsed;
    }

    private void UpdateCleanup(bool showEstimate)
    {
        string? estimate = showEstimate ? ByteFormatter.Format(Store.SafeBytes) : null;
        var mode = Store.Mode;
        bool permanent = mode == CleanupMode.Safe;
        TxtEstimateLabel.Text = CleanupModeText.OverviewEstimateLabel();
        string modeExplanation = CleanupModeText.Description(mode);
        PermanentWarning.Visibility = permanent ? Visibility.Visible : Visibility.Collapsed;
        PermanentWarning.Foreground = ThemeBrushes.Get(this, "OverviewPanelWarning");
        ToolTipService.SetToolTip(PermanentWarning, permanent ? CleanupModeText.InlineDescription(mode) : null);
        ToolTipService.SetToolTip(BtnCleanSafe, permanent ? modeExplanation : null);
        AutomationProperties.SetHelpText(BtnCleanSafe, modeExplanation);
        string estimateExplanation = Loc.T(
            "Seule la colonne « Nettoyable » compte dans l’estimation. Les chemins communs ne sont comptés qu’une fois dans une seule catégorie. Les autres éléments sont à examiner.",
            "Only the Cleanable column counts toward the estimate. Shared paths are counted once in one category. Other items are for review.",
            "仅「可清理」列计入估算。重叠路径只在一个类别中计一次，其他项目需审阅。");
        ToolTipService.SetToolTip(EstimateHeading, estimateExplanation);
        AutomationProperties.SetHelpText(TxtEstimateLabel, estimateExplanation);
        TxtEstimate.Text = estimate ?? "—";
        BtnCleanSafe.IsBusy = Store.IsCleaning;
        BtnCleanSafe.IsEnabled = !_confirmingClean && Store.CanRequestHomeClean;
        BtnCleanSafe.Role = permanent ? ButtonRole.Warning : ButtonRole.Safe;
        if (Store.IsCleaning)
        {
            BtnCleanSafe.Content = Loc.T("Nettoyage en cours", "Cleaning", "正在清理");
            CleaningBanner.Visibility = Store.ActiveClean is null ? Visibility.Visible : Visibility.Collapsed;
            TxtCleaningBannerTitle.Text = Loc.T("Nettoyage en cours...", "Cleaning in progress...");
            TxtCleaningBannerSub.Text = string.IsNullOrWhiteSpace(Store.CleaningLabel)
                ? (permanent
                    ? Loc.T("Suppression définitive en cours...", "Permanent deletion in progress...", "正在永久删除...")
                    : Loc.T("Suppression sécurisée vers la Corbeille...", "Safe removal to Recycle Bin..."))
                : Store.CleaningLabel;
        }
        else
        {
            CleaningBanner.Visibility = Visibility.Collapsed;
            BtnCleanSafe.Content = CleanupModeText.OverviewAction(mode);
        }
        AutomationProperties.SetName(BtnCleanSafe, Store.IsCleaning
            ? (string)BtnCleanSafe.Content
            : CleanupModeText.OverviewActionAutomation(mode, estimate));
    }

    private void UpdateCapacity()
    {
        var (used, free, total) = ByteFormatter.FormatCapacity(Store.DiskUsed, Store.DiskFree, Store.DiskTotal);
        var percent = ByteFormatter.Percent(Store.DiskUsed, Store.DiskTotal);
        bool available = Store.HasActiveDrives && Store.DiskTotal > 0;
        TxtDiskUsedLabel.Text = Loc.T("Utilisé", "Used", "已用");
        DiskUsedValue.Text = available ? used : "—";
        DiskTotalValue.Text = available ? Loc.Format($"sur {total}", $"of {total}") : "";
        TxtDiskFree.Text = available ? Loc.Format($"{free} libres", $"{free} free") : "";
        TxtDiskPercent.Text = available ? percent : "";

        // Only the filesystem's used/free split belongs on the scale.
        double fraction = available ? Math.Clamp((double)Store.DiskUsed / Store.DiskTotal, 0, 1) : 0;
        UsedCapacityColumn.Width = new GridLength(fraction, GridUnitType.Star);
        FreeCapacityColumn.Width = new GridLength(1 - fraction, GridUnitType.Star);
    }

    private void UpdateCategories(bool showEstimate)
    {
        TxtCachesTitle.Text = Loc.T("Caches d'applications", "App Caches");
        TxtDevTitle.Text = Loc.T("Outils de développement", "Dev Tools");
        TxtLargeTitle.Text = Loc.T("Fichiers volumineux", "Large Files");
        TxtOneDriveTitle.Text = Loc.T("OneDrive (local)", "OneDrive (Local)");
        TxtUninstallTitle.Text = Loc.T("Applications & Restes orphelins", "Installed Apps & Leftovers");
        TxtCategoryColumn.Text = Loc.T("Catégorie", "Category", "类别");
        TxtCleanableColumn.Text = Loc.T("Nettoyable", "Cleanable", "可清理");
        TxtTotalColumn.Text = Loc.T("Total", "Total", "总占用");
        var estimateInk = ThemeBrushes.Get(this, "OverviewInk");
        var reviewInk = ThemeBrushes.Get(this, "OverviewReviewInk");

        bool cachesReady = Store.CanViewCleanCategory(CleanCategory.AppCaches);
        int cacheCount = Store.CacheItems.Count;
        TxtCachesSubtitle.Text = cachesReady && cacheCount > 0
            ? CleanupModeText.OverviewItemCount(cacheCount) : Store.CategoryStatusText(CleanCategory.AppCaches);
        SetAutomaticCleanable(TxtCachesCleanable, showEstimate ? Store.SafeCacheBytes : null, Store.CachePhase);
        SetTotal(TxtCachesSize, cachesReady ? Store.CacheBytes : null);

        bool devGlobalReady = Store.CanViewCleanCategory(CleanCategory.DevGlobalCaches);
        bool devReady = Store.CanViewCleanCategory(CleanCategory.DevTools);
        int devCount = devReady ? Store.DevItems.Count : devGlobalReady
            ? Store.DevItems.Count(item => item.Section == DevSectionKind.GlobalCache) : 0;
        TxtDevSubtitle.Text = devGlobalReady && devCount > 0
            ? CleanupModeText.OverviewItemCount(devCount)
            : Store.CategoryStatusText(devReady ? CleanCategory.DevTools : CleanCategory.DevGlobalCaches);
        SetAutomaticCleanable(TxtDevCleanable, showEstimate ? Store.SafeDevBytes : null, Store.DevGlobalPhase);
        SetTotal(TxtDevSize, devReady ? Store.DevBytes : devGlobalReady
            ? Store.DevItems.Where(item => item.Section == DevSectionKind.GlobalCache).Sum(item => item.Bytes) : null);

        bool largeReady = Store.CanViewCleanCategory(CleanCategory.LargeFiles);
        int largeCount = Store.LargeFileItems.Count;
        TxtLargeSubtitle.Text = largeReady && largeCount > 0 ? FileCount(largeCount)
            : Store.CategoryStatusText(CleanCategory.LargeFiles);
        SetManualCleanable(TxtLargeCleanable, largeReady, largeCount > 0, Store.LargePhase);
        SetTotal(TxtLargeSize, largeReady ? Store.LargeFileBytes : null);

        bool hasOneDrive = Store.IsOneDriveAvailable;
        RowOneDrive.Visibility = SepOneDrive.Visibility = hasOneDrive ? Visibility.Visible : Visibility.Collapsed;
        bool oneDriveReady = Store.HasActiveDrives && Store.CanViewCleanCategory(CleanCategory.OneDrive);
        int oneDriveCount = Store.OneDriveItems.Count;
        bool emptyOneDrive = oneDriveReady && oneDriveCount == 0;
        long? oneDriveLocalBytes = oneDriveReady ? Store.OneDriveLocalBytes : null;
        TxtOneDriveSubtitle.Text = emptyOneDrive ? "" : oneDriveReady && oneDriveCount > 0
            ? FileCount(oneDriveCount) : Store.CategoryStatusText(CleanCategory.OneDrive);
        TxtOneDriveSubtitle.Visibility = emptyOneDrive ? Visibility.Collapsed : Visibility.Visible;
        if (oneDriveLocalBytes == 0)
            SetCleanable(TxtOneDriveCleanable, null, CleanupModeText.OverviewEmptyCleanableLabel(), ThemeBrushes.Get(this, "TextTertiary"));
        else
            SetManualCleanable(TxtOneDriveCleanable, oneDriveReady, oneDriveReady && Store.OneDriveLocalCount > 0, Store.OneDrivePhase);
        SetAmount(TxtOneDriveSize, oneDriveLocalBytes, TxtTotalColumn.Text);
        bool dimOneDrive = emptyOneDrive && !ThemeBrushes.IsHighContrast;
        OneDriveIcon.Opacity = OneDriveChevron.Opacity = dimOneDrive ? .65 : 1;
        TxtOneDriveSize.Opacity = dimOneDrive ? .92 : 1;
        TxtOneDriveTitle.FontWeight = dimOneDrive ? FontWeights.Medium : FontWeights.SemiBold;

        int apps = Store.InstalledApps.Count;
        int leftovers = Store.OrphanLeftovers.Count;
        bool uninstallReady = Store.CanViewCleanCategory(CleanCategory.Uninstaller);
        bool hasUninstallItems = apps + leftovers + Store.CliTools.Count > 0;
        TxtUninstallSubtitle.Text = uninstallReady && hasUninstallItems
            ? CleanupModeText.OverviewUninstallerSubtitle(apps, leftovers)
            : Store.CategoryStatusText(CleanCategory.Uninstaller);
        SetManualCleanable(TxtUninstallCleanable, uninstallReady, hasUninstallItems, Store.UninstallPhase);
        SetTotal(TxtUninstallSize, uninstallReady ? Store.InstalledAppBytes + Store.LeftoverBytes : null);

        void SetAutomaticCleanable(TextBlock amount, long? bytes, ScanPhase phase) =>
            SetCleanable(amount, bytes, bytes.HasValue ? "" : PendingCleanableText(phase));

        void SetManualCleanable(TextBlock amount, bool ready, bool hasChoices, ScanPhase phase)
        {
            if (!ready) SetCleanable(amount, null, PendingCleanableText(phase));
            else if (hasChoices) SetCleanable(amount, null, CleanupModeText.OverviewReviewLabel(), reviewInk);
            else SetCleanable(amount, 0, "");
        }

        void SetCleanable(TextBlock amount, long? bytes, string fallback, Brush? statusInk = null)
        {
            SetAmount(amount, bytes, TxtCleanableColumn.Text, fallback);
            amount.FontWeight = bytes is > 0 ? FontWeights.SemiBold : FontWeights.Normal;
            var ink = bytes is > 0 ? estimateInk : statusInk;
            if (ink is not null) amount.Foreground = ink;
            else amount.ClearValue(TextBlock.ForegroundProperty);
        }

        void SetTotal(TextBlock amount, long? bytes) =>
            SetAmount(amount, Store.DiskTotal > 0 ? bytes : null, TxtTotalColumn.Text);

        static void SetAmount(TextBlock amount, long? bytes, string column, string fallback = "—")
        {
            amount.Text = bytes.HasValue ? ByteFormatter.Format(bytes.Value) : fallback;
            AutomationProperties.SetName(amount, Loc.T($"{column} : {amount.Text}", $"{column}: {amount.Text}", $"{column} {amount.Text}"));
        }

        static string PendingCleanableText(ScanPhase phase) => phase switch
        {
            ScanPhase.NotScanned => "—",
            ScanPhase.Scanning => Loc.T("Analyse", "Scanning", "扫描中"),
            ScanPhase.Failed => Loc.T("Incomplet", "Incomplete", "未完成"),
            _ => Loc.T("À estimer", "Pending", "待估算"),
        };

        static string FileCount(int count) => Loc.T(count == 1 ? "1 fichier" : $"{count} fichiers",
            count == 1 ? "1 file" : $"{count} files", $"{count} 个文件");
    }

    private async void BtnScanAll_Click(object sender, RoutedEventArgs e) =>
        await Store.ScanEverythingAsync(announceCompletion: true);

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
            using var guard = new ConfirmationGuard(Store, () =>
                Store.CanAutoCleanSafeItems && Store.HasAutomaticCleanupCandidates);
            guard.Watch(Store.CacheItems, selections: true);
            guard.Watch(Store.DevItems, selections: true);
            var session = await Store.PrepareSafeHomeAsync(lease);
            if (!guard.IsValid() || session is null) return;
            if (!session.Plan.HasTargets)
            {
                await DeletionConfirmDialog.ShowNoPermanentTargetsAsync(XamlRoot, session.Plan);
                return;
            }
            if (await DeletionConfirmDialog.ConfirmPermanentAsync(XamlRoot, session.Plan, guard.IsValid)
                && guard.IsValid())
                await Store.ExecuteSafePermanentAsync(session, () => DeletionConfirmDialog.ShowApprovalRejectedAsync(XamlRoot), lease);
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
