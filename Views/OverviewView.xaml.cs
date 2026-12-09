using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PurgeWin.Controls;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class OverviewView : UserControl
{
    private PurgeStore Store => PurgeStore.Shared;

    public OverviewView()
    {
        InitializeComponent();
        Store.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PurgeStore.ScopeTitle) or nameof(PurgeStore.IsAllDrives) or nameof(PurgeStore.DriveCatalogVersion) or nameof(PurgeStore.IsCleaning)) RebuildDriveButtons();
            if (e.PropertyName is nameof(PurgeStore.ScopeRevision) or nameof(PurgeStore.HasActiveDrives) or nameof(PurgeStore.IsCleaning)) RefreshDiskGrowth();
            UpdateUI();
        };
        Store.Drives.CollectionChanged += (_, _) => RebuildDriveButtons();
        Loc.LanguageChanged += () => { RebuildDriveButtons(); UpdateUI(); RefreshDiskGrowth(); };
        Theme.ThemeBrushes.ThemeChanged += () => { RebuildDriveButtons(); UpdateUI(); };
        Loaded += (_, _) => { RebuildDriveButtons(); UpdateUI(); RefreshDiskGrowth(); };
    }

    private void UpdateUI()
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess) { q.TryEnqueue(UpdateUI); return; }
        TxtPageTitle.Text = Loc.T("Vue d'ensemble", "Overview") + (Store.IsAllDrives ? "" : " · " + Store.ScopeTitle);
        TxtLastScan.Text = Store.LastScanText;
        TxtDrivesLabel.Text = Loc.T("Disques :", "Drives:");

        BtnScanAll.IsBusy = Store.IsScanning;
        BtnScanAll.Content = Store.IsScanning
            ? Loc.T("Analyse en cours...", "Scanning...")
            : Loc.T("Tout analyser", "Scan Everything");
        BtnScanAll.IsEnabled = !Store.IsCleaning && !Store.IsScanning && Store.HasActiveDrives;

        long safeBytes = Store.SafeBytes;
        BtnCleanSafe.IsBusy = Store.IsCleaning;
        if (Store.IsCleaning)
        {
            BtnCleanSafe.Content = Loc.T("Nettoyage en cours", "Cleaning", "正在清理");
            CleaningBanner.Visibility = Store.ActiveClean is null ? Visibility.Visible : Visibility.Collapsed;
            TxtCleaningBannerTitle.Text = Loc.T("Nettoyage en cours...", "Cleaning in progress...");
            TxtCleaningBannerSub.Text = string.IsNullOrWhiteSpace(Store.CleaningLabel)
                ? Loc.T("Suppression sécurisée vers la Corbeille...", "Safe removal to Recycle Bin...")
                : Store.CleaningLabel;
        }
        else
        {
            CleaningBanner.Visibility = Visibility.Collapsed;
            string size = ByteFormatter.Format(safeBytes);
            bool showEstimate = safeBytes > 0 || (Store.CachePhase == ScanPhase.Done && Store.DevPhase == ScanPhase.Done);
            BtnCleanSafe.Content = (Store.AutoEmptyRecycleBin, showEstimate) switch
            {
                (true, true) => Loc.Format($"Nettoyer + vider la Corbeille ({size})", $"Clean + empty Recycle Bin ({size})"),
                (true, false) => Loc.T("Nettoyer + vider la Corbeille", "Clean + empty Recycle Bin"),
                (false, true) => Loc.Format($"Nettoyer ce qui est sûr ({size})", $"Clean Safe Items ({size})"),
                _ => Loc.T("Nettoyer les éléments sûrs", "Clean Safe Items")
            };
        }
        BtnCleanSafe.IsEnabled = safeBytes > 0 && !Store.IsScanning && !Store.IsCleaning && Store.HasActiveDrives;

        TxtCachesTitle.Text = Loc.T("Caches d'applications", "App Caches");
        TxtDevTitle.Text = Loc.T("Outils de développement", "Dev Tools");
        TxtLargeTitle.Text = Loc.T("Fichiers volumineux", "Large Files");
        TxtOneDriveTitle.Text = Loc.T("OneDrive (espace local)", "OneDrive (local space)");
        TxtUninstallTitle.Text = Loc.T("Applications & Restes orphelins", "Installed Apps & Leftovers");
        TxtOptTitle.Text = Loc.T("Optimisation & Démarrage", "Optimization & Startup");
        TxtEverythingTitle.Text = Loc.T("Explorer l'espace disque", "Explore disk space");
        TxtEverythingSubtitle.Text = Loc.T(
            "Parcourir, rechercher et comparer les dossiers du périmètre",
            "Browse, search and compare folders in this scope");

        TxtDiskUsed.Text = Loc.Format($"{ByteFormatter.Format(Store.DiskUsed)} utilisés", $"{ByteFormatter.Format(Store.DiskUsed)} used");
        TxtDiskTotal.Text = Loc.Format($"sur {ByteFormatter.Format(Store.DiskTotal)}", $"of {ByteFormatter.Format(Store.DiskTotal)}");
        TxtDiskFree.Text = Loc.Format($"{ByteFormatter.Format(Store.DiskFree)} libres", $"{ByteFormatter.Format(Store.DiskFree)} free");
        if (Store.DiskTotal >= 0)
        {
            TxtDiskUsed.Text = Loc.Format($"{ByteFormatter.Format(Store.DiskUsed)} utilisés", $"{ByteFormatter.Format(Store.DiskUsed)} used");
            TxtDiskTotal.Text = Loc.Format($"sur {ByteFormatter.Format(Store.DiskTotal)}", $"of {ByteFormatter.Format(Store.DiskTotal)}");
            TxtDiskFree.Text = Loc.Format($"{ByteFormatter.Format(Store.DiskFree)} libres", $"{ByteFormatter.Format(Store.DiskFree)} free");

            double total = Math.Max(1.0, Store.DiskTotal);
            // Scans overlap (e.g. developer caches also appear in app data).
            // Adding their estimates double-counts bytes, so the disk bar
            // shows only the accurate used/free split. Category estimates are
            // presented separately below, without false stacked proportions.
            ColCaches.Width = new GridLength(0);
            ColDev.Width = new GridLength(0);
            ColLarge.Width = new GridLength(0);
            ColApps.Width = new GridLength(0);
            ColLeftovers.Width = new GridLength(0);
            ColRest.Width = new GridLength(Math.Max(0, Store.DiskUsed) / total, GridUnitType.Star);
            ColFree.Width = new GridLength(Math.Max(0, Store.DiskFree) / total, GridUnitType.Star);

            TxtCachesPercent.Text = ByteFormatter.Percent(Store.CacheBytes, Store.DiskTotal);
            TxtDevPercent.Text = ByteFormatter.Percent(Store.DevBytes, Store.DiskTotal);
            TxtLargePercent.Text = ByteFormatter.Percent(Store.LargeFileBytes, Store.DiskTotal);
            TxtUninstallPercent.Text = ByteFormatter.Percent(Store.InstalledAppBytes + Store.LeftoverBytes, Store.DiskTotal);
            TxtRestOfDiskSize.Text = ByteFormatter.Format(Store.DiskUsed);
        }

        TxtDiskBarHint.Text = Loc.T("Espace utilisé / libre · Les estimations par catégorie peuvent se recouper.",
            "Used / free space · Category estimates may overlap.");

        TxtCachesSubtitle.Text = Store.CacheSubtitle;
        TxtCachesSize.Text = ByteFormatter.Format(Store.CacheBytes);

        TxtDevSubtitle.Text = Store.DevSubtitle;
        TxtDevSize.Text = ByteFormatter.Format(Store.DevBytes);

        TxtLargeSubtitle.Text = Store.LargeSubtitle;
        TxtLargeSize.Text = ByteFormatter.Format(Store.LargeFileBytes);

        bool hasOneDrive = Store.IsOneDriveAvailable;
        RowOneDrive.Visibility = SepOneDrive.Visibility = hasOneDrive ? Visibility.Visible : Visibility.Collapsed;
        if (hasOneDrive)
        {
            TxtOneDriveSubtitle.Text = Store.OneDriveSubtitle;
            TxtOneDriveSize.Text = ByteFormatter.Format(Store.OneDriveLocalBytes);
            TxtOneDrivePercent.Text = ByteFormatter.Percent(Store.OneDriveLocalBytes, Store.DiskTotal);
        }

        TxtUninstallSubtitle.Text = Store.UninstallSubtitle;
        TxtUninstallSize.Text = ByteFormatter.Format(Store.InstalledAppBytes + Store.LeftoverBytes);

        TxtOptSubtitle.Text = Store.OptimizationSubtitle;
        TxtOptBadge.Text = Store.StartupItems.Count > 0
            ? Loc.Format($"{Store.EnabledStartupCount} actives", $"{Store.EnabledStartupCount} active")
            : Loc.T("Maintenance", "Maintenance");
    }

    private async void BtnScanAll_Click(object sender, RoutedEventArgs e) =>
        await Store.ScanEverythingAsync();

    private async void BtnCleanSafe_Click(object sender, RoutedEventArgs e)
    {
        var caches = Store.CacheItems.Where(i => i.IsSafe).ToList();
        var dev = Store.DevItems.Where(i => i.IsSafe && i.Section == Models.DevSectionKind.GlobalCache).ToList();
        using var guard = new ConfirmationGuard(Store, () =>
            caches.SequenceEqual(Store.CacheItems.Where(i => i.IsSafe)) &&
            dev.SequenceEqual(Store.DevItems.Where(i => i.IsSafe && i.Section == Models.DevSectionKind.GlobalCache)));
        guard.Watch(Store.CacheItems, selections: false);
        guard.Watch(Store.DevItems, selections: false);
        var keys = caches.Select(i => i.Entry.Key).Concat(dev.Select(i => i.Id));
#if PURGE_UX_TEST
        using var running = DeletionConfirmDialog.TestFindRunning is { } find ? find(keys) : Services.RunningAppDetector.FindRunning(keys);
#else
        using var running = Services.RunningAppDetector.FindRunning(keys);
#endif
        if (running.Apps.Count > 0)
        {
            if (XamlRoot is null) return;
            var panel = DeletionConfirmDialog.CreateRunningAppsPanel(running.Apps, false, out _);
            var dlg = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = Theme.ThemeBrushes.IsDarkTheme() ? ElementTheme.Dark : ElementTheme.Light,
                Title = Loc.T("Applications ouvertes détectées", "Running applications detected", "检测到正在运行的软件"),
                Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    MaxHeight = Math.Max(120, XamlRoot.Size.Height - 200) },
                PrimaryButtonText = Loc.T("Demander la fermeture et nettoyer", "Request close & clean", "请求退出并清理"),
                SecondaryButtonText = Loc.T("Nettoyer sans fermer", "Clean without closing", "不关闭，继续清理"),
                CloseButtonText = Loc.T("Annuler", "Cancel", "取消"),
                DefaultButton = ContentDialogButton.Secondary,
            };
            var res =
#if PURGE_UX_TEST
                DeletionConfirmDialog.TestShow is { } show ? await show(dlg) :
#endif
                await dlg.ShowAsync();
            if (res == ContentDialogResult.None || !guard.IsValid()) return;
            if (res == ContentDialogResult.Primary)
            {
#if PURGE_UX_TEST
                if (!(DeletionConfirmDialog.TestClose is { } close ? await close(running) : await Store.WaitForCleaningAppsAsync(running))) return;
#else
                if (!await Store.WaitForCleaningAppsAsync(running)) return;
#endif
            }
        }
        if (guard.IsValid()) await Store.CleanSafeItemsAsync();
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

    private void RowOptimization_Click(object sender, RoutedEventArgs e) =>
        Store.SelectedTab = AppTab.Optimization;

    private void RowEverythingElse_Click(object sender, RoutedEventArgs e) =>
        Store.OverviewPage = OverviewSubPage.EverythingElse;
}
