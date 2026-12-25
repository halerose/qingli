using System.Reflection;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class MainWindow : Window
{
    private OverviewView? _overviewView;
    private EverythingElseView? _everythingElseView;
    private AppCachesView? _appCachesView;
    private DevToolsView? _devToolsView;
    private LargeFilesView? _largeFilesView;
    private OneDriveView? _oneDriveView;
    private UninstallerView? _uninstallerView;
    private OptimizationView? _optimizationView;
    private SettingsView? _settingsView;
    private AboutView? _aboutView;
    private AppWindow? _appWindow;
    private TrayIconService? _trayIcon;

    public MainWindow()
    {
        var store = PurgeStore.Shared;
        store.Attach(DispatcherQueue);
        InitializeComponent();
        var informationalVersion = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        BadgePrerelease.Visibility = ReleaseChannel.IsPrereleaseVersion(informationalVersion) ? Visibility.Visible : Visibility.Collapsed;
        RootGrid.Loaded += OnMotionSettingsLoaded;
        RootGrid.Unloaded += OnMotionSettingsUnloaded;
        Closed += (_, _) => Controls.LiquidMotion.PrepareForWindowClose();
        ConfigureWindow();
        Controls.LiquidMenu.Connect(BtnOpenRecycleBin, TrashMenu, TrashScopeLabel);

        store.RefreshDisk();
        store.PropertyChanged += OnStoreChanged;
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated) store.RefreshAutomaticCleanupEstimate();
        };
        Loc.LanguageChanged += SyncSidebarTexts;
        ThemeBrushes.ThemeChanged += OnThemeUpdated;
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            ThemeBrushes.UpdateWindowTitleBar(this);
            UpdateActiveTabUI();
        };
        SettingsView.ReplayOnboardingRequested += () => OnboardingControl.ShowWelcome();

        ThemeBrushes.ApplyAppearance(store.Settings.Appearance, this);
        CleanupProgress.SetProgress(store.ActiveClean);
        SyncSidebarTexts();
        UpdateActiveTabUI();
        UpdateTrashSummary();
        UpdateBadges();
        InitializeUpdateDetection();

#if PURGE_UX_TEST
        if (Environment.GetCommandLineArgs().Contains("--beta-badge-probe"))
        {
            _ = RunBetaBadgeProbeAsync();
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--refresh-performance-probe"))
        {
            _ = RunRefreshPerformanceProbeAsync();
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--clean-performance-probe"))
        {
            _ = RunCleanPerformanceProbeAsync();
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--disk-map-probe"))
        {
            _ = RunDiskMapProbeAsync();
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--clean-progress-probe"))
        {
            _ = RunCleanProgressProbeAsync();
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--overview-visual-probe"))
        {
            _ = RunOverviewVisualProbeAsync();
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--scope-probe"))
        {
            _ = ScopeIntegrationProbe.RunAsync(this);
            return;
        }
#endif

#if PURGE_UPDATE_PREVIEW
        _ = UpdateService.Shared.CheckAsync();
#else

        bool isSelfTest = Environment.GetCommandLineArgs().Any(a => string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase));
        bool isScreenshots = Environment.GetCommandLineArgs().Any(a => string.Equals(a, "--screenshots", StringComparison.OrdinalIgnoreCase));
        if (!store.Settings.HasCompletedOnboarding && !isSelfTest && !isScreenshots && !Program.SafeMode)
            OnboardingControl.ShowWelcome();

        if (isSelfTest)
            _ = RunSelfTestAsync();
        else if (isScreenshots)
            _ = ScreenshotCapturer.RunAsync(this);
        else if (!Program.SafeMode)
            _ = store.ScanEverythingAsync();
#endif
    }

    private void ConfigureWindow()
    {
        Title = "Purge";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragRegion);

        var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hWnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        if (appWindow is not null)
        {
            _appWindow = appWindow;
            _trayIcon = new TrayIconService(hWnd, appWindow, NavigateToTab);
            appWindow.Closing += OnAppWindowClosing;
            Closed += (_, _) => _trayIcon?.Dispose();

            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(icoPath)) appWindow.SetIcon(icoPath);
            if (appWindow.TitleBar is { } tb && AppWindowTitleBar.IsCustomizationSupported())
            {
                tb.ExtendsContentIntoTitleBar = true;
                tb.PreferredHeightOption = TitleBarHeightOption.Standard;
                int h = tb.Height > 0 ? tb.Height : 38;
                TitleBarRow.Height = new GridLength(Math.Max(38, h));
                TitleBarDragRegion.Height = Math.Max(38, h);
            }
            if (appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.PreferredMinimumWidth = 860;
                presenter.PreferredMinimumHeight = 560;
            }
            appWindow.Resize(new Windows.Graphics.SizeInt32(1040, 720));
            var displayArea = DisplayArea.GetFromWindowId(windowId, DisplayAreaFallback.Primary);
            if (displayArea is not null)
            {
                var pos = appWindow.Position;
                pos.X = (displayArea.WorkArea.Width - 1040) / 2;
                pos.Y = (displayArea.WorkArea.Height - 720) / 2;
                appWindow.Move(pos);
            }
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_trayIcon is { IsExiting: true }) { Controls.LiquidMotion.PrepareForWindowClose(); return; }
        var cmdArgs = Environment.GetCommandLineArgs();
        if (cmdArgs.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--screenshots", StringComparison.OrdinalIgnoreCase)))
        {
            Controls.LiquidMotion.PrepareForWindowClose();
            return;
        }

        args.Cancel = true;
        _appWindow?.Hide();
    }

    public void BringToFront() => _trayIcon?.ShowWindow();

    public void NavigateToTab(AppTab tab)
    {
        BringToFront();
        PurgeStore.Shared.SelectedTab = tab;
    }

    private void OnThemeUpdated()
    {
        bool dark = ThemeBrushes.IsDarkTheme(RootGrid);
        ApplyTrashMenuAppearance();
        IconThemeToggle.Glyph = dark ? "\uE706" : "\uE708"; // Sun in dark mode, Moon in light mode
        UpdateActiveTabUI();
    }

    private void SyncSidebarTexts()
    {
        TxtPrereleaseBadge.Text = Loc.T("BETA", "BETA");
        AutomationProperties.SetName(TxtPrereleaseBadge, TxtPrereleaseBadge.Text);
        TxtLangBadge.Text = Loc.CurrentLanguage switch { "zh" => "中文", "fr" => "FR", _ => "EN" };
        var switchLanguage = Loc.T("Passer en anglais", "Switch to Simplified Chinese", "切换为法语");
        ToolTipService.SetToolTip(BtnThemeToggle, Loc.T("Changer le thème clair ou sombre", "Switch between light and dark themes"));
        ToolTipService.SetToolTip(BtnLangToggle, switchLanguage);
        ToolTipService.SetToolTip(BtnOpenRecycleBin, Loc.T("Gérer la Corbeille Windows", "Manage Windows Recycle Bin"));
        AutomationProperties.SetName(BtnThemeToggle, Loc.T("Changer de thème", "Change theme"));
        AutomationProperties.SetName(BtnLangToggle, switchLanguage);
        AutomationProperties.SetName(BtnOpenRecycleBin, Loc.T("Gérer la Corbeille Windows", "Manage Windows Recycle Bin"));
        TxtNavOverview.Text = Loc.T("Vue d'ensemble", "Overview");
        TxtNavDiskMap.Text = Loc.T("Carte du disque", "Disk Map");
        AutomationProperties.SetName(NavDiskMap, TxtNavDiskMap.Text);
        TxtSecClean.Text = Loc.T("Nettoyer", "Clean");
        TxtNavCaches.Text = Loc.T("Caches d'apps", "App Caches");
        TxtNavDev.Text = Loc.T("Outils de dev", "Dev Tools");
        TxtSecReview.Text = Loc.T("Vérifier", "Review");
        TxtNavLarge.Text = Loc.T("Fichiers volumineux", "Large Files");
        TxtNavOneDrive.Text = "OneDrive";
        NavOneDrive.Visibility = PurgeStore.Shared.IsOneDriveAvailable ? Visibility.Visible : Visibility.Collapsed;
        TxtNavUninstall.Text = Loc.T("Désinstalleur", "Uninstaller");
        TxtNavOptimization.Text = Loc.T("Optimisation", "Optimization");
        TxtNavSettings.Text = Loc.T("Réglages", "Settings");
        TxtNavAbout.Text = Loc.T("À propos", "About");
        UpdateTrashSummary();
        UpdateBadges();
        UpdateLogoCleaningState();
        CleanupProgress.RefreshProgress();
        OnThemeUpdated();
    }

    private void OnStoreChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (DispatcherQueue is { } q && !q.HasThreadAccess)
        {
            q.TryEnqueue(() => OnStoreChanged(sender, e));
            return;
        }

        if (e.PropertyName == nameof(PurgeStore.ActiveClean))
            CleanupProgress.SetProgress(PurgeStore.Shared.ActiveClean);
        else if (e.PropertyName == nameof(PurgeStore.SelectedTab))
        {
            UpdateActiveTabUI();
            RefreshUpdateUI();
        }
        else if (e.PropertyName is nameof(PurgeStore.TrashBytes) or nameof(PurgeStore.TrashItemCount))
            UpdateTrashSummary();
        else if (e.PropertyName is nameof(PurgeStore.CacheBytes) or nameof(PurgeStore.DevBytes)
                 or nameof(PurgeStore.LargeFileBytes) or nameof(PurgeStore.OneDriveLocalBytes)
                 or nameof(PurgeStore.LeftoverBytes) or nameof(PurgeStore.InstalledAppBytes)
                 or nameof(PurgeStore.EnabledStartupCount) or nameof(PurgeStore.DiskFree))
            UpdateBadges();
        else if (e.PropertyName == nameof(PurgeStore.IsScanning))
            UpdateLogoCleaningState();
        else if (e.PropertyName is nameof(PurgeStore.IsCleaning) or nameof(PurgeStore.CleaningLabel))
        {
            UpdateLogoCleaningState();
            RefreshUpdateUI();
        }
    }

    private void UpdateTrashSummary()
    {
        var bytes = PurgeStore.Shared.TrashBytes;
        TxtTrashSummary.Text = bytes > 0
            ? Loc.Format($"Corbeille · {ByteFormatter.Format(bytes)}", $"Recycle Bin · {ByteFormatter.Format(bytes)}")
            : PurgeStore.Shared.TrashItemCount > 0 ? Loc.Format($"Corbeille · {PurgeStore.Shared.TrashItemCount} éléments", $"Recycle Bin · {PurgeStore.Shared.TrashItemCount} items")
            : Loc.T("Corbeille · vide", "Recycle Bin · empty");
    }

    private void UpdateBadges()
    {
        var s = PurgeStore.Shared;
        TxtAppCachesBadge.Text = s.CacheBytes > 0 ? ByteFormatter.Format(s.CacheBytes) : "";
        TxtDevToolsBadge.Text = s.DevBytes > 0 ? ByteFormatter.Format(s.DevBytes) : "";
        TxtLargeFilesBadge.Text = s.LargeFileBytes > 0 ? ByteFormatter.Format(s.LargeFileBytes) : "";
        TxtOneDriveBadge.Text = s.OneDriveLocalBytes > 0 ? ByteFormatter.Format(s.OneDriveLocalBytes) : "";
        long uninstTotal = s.InstalledAppBytes + s.LeftoverBytes;
        TxtUninstallBadge.Text = uninstTotal > 0 ? ByteFormatter.Format(uninstTotal) : "";
        TxtOptimizationBadge.Text = s.EnabledStartupCount > 0 ? s.EnabledStartupCount.ToString() : "";
        _trayIcon?.UpdateTooltip(Loc.Format(
            $"Purge · {ByteFormatter.Format(s.DiskFree)} libres",
            $"Purge · {ByteFormatter.Format(s.DiskFree)} free"));
    }

    private void UpdateActiveTabUI()
    {
        var store = PurgeStore.Shared;
        var tab = store.SelectedTab;
        OverviewBackdrop.Visibility = tab == AppTab.Overview ? Visibility.Visible : Visibility.Collapsed;
        (UIElement Page, Button Nav) active = tab switch
        {
            AppTab.DiskMap => (_everythingElseView ??= new(), NavDiskMap),
            AppTab.AppCaches => (_appCachesView ??= new(), NavAppCaches),
            AppTab.DevTools => (_devToolsView ??= new(), NavDevTools),
            AppTab.LargeFiles => (_largeFilesView ??= new(), NavLargeFiles),
            AppTab.OneDrive => (_oneDriveView ??= new(), NavOneDrive),
            AppTab.Uninstaller => (_uninstallerView ??= new(), NavUninstaller),
            AppTab.Optimization => (_optimizationView ??= new(), NavOptimization),
            AppTab.Settings => (_settingsView ??= new(), NavSettings),
            AppTab.About => (_aboutView ??= new(), NavAbout),
            _ => (_overviewView ??= new(), NavOverview)
        };
        if (DetailHost.Children.Count != 1 || !ReferenceEquals(DetailHost.Children[0], active.Page))
        {
            DetailHost.Children.Clear();
            DetailHost.Children.Add(active.Page);
        }

        NavSelection.Select(active.Nav);
        UpdateNavLabels(active.Nav);
    }

    private void UpdateNavLabels(Button selected)
    {
        var title = ThemeBrushes.Get(RootGrid, "OverviewInk");
        var glyph = ThemeBrushes.Get(RootGrid, "OverviewMuted");
        foreach (var button in NavItems.Children.OfType<Button>())
        {
            if (button.Content is not Grid row) continue;
            bool active = button == selected;
            foreach (var child in row.Children)
            {
                if (child is FontIcon icon)
                    icon.Foreground = active ? NavSelection.Foreground : glyph;
                else if (child is TextBlock label)
                {
                    bool badge = Grid.GetColumn(label) == 2;
                    label.Foreground = active ? NavSelection.Foreground : badge ? glyph : title;
                    if (!badge) label.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Medium;
                }
            }
        }
    }

    private void BtnThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        bool currentlyDark = ThemeBrushes.IsDarkTheme(RootGrid);
        PurgeStore.Shared.SetAppearance(currentlyDark ? "light" : "dark");
    }

    private void BtnLangToggle_Click(object sender, RoutedEventArgs e) =>
        PurgeStore.Shared.SetLanguage(Loc.CurrentLanguage switch { "fr" => "en", "en" => "zh", _ => "fr" });

    private void BtnOpenRecycleBin_Click(object sender, RoutedEventArgs e)
    {
        // The native flyout exposes open, restore and empty actions.
    }

    private void NavOverview_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.Overview;
    private void NavDiskMap_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.DiskMap;
    private void NavAppCaches_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.AppCaches;
    private void NavDevTools_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.DevTools;
    private void NavLargeFiles_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.LargeFiles;
    private void NavOneDrive_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.OneDrive;
    private void NavUninstaller_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.Uninstaller;
    private void NavOptimization_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.Optimization;
    private void NavSettings_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.Settings;
    private void NavAbout_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.About;
}
