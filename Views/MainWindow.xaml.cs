using System.Reflection;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using PurgeWin.Models;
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
        DispatcherQueue.ShutdownStarting += AppExitCoordinator.OnDispatcherShutdown;
        Closed += async (_, _) =>
        {
            Controls.LiquidMotion.PrepareForWindowClose();
            await AppExitCoordinator.OnWindowClosedAsync();
        };
        ConfigureWindow();
        Controls.LiquidMenu.Connect(NavMore, MoreMenu, MoreOptimizationItem);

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
        UpdateModeBar();
        UpdateActiveTabUI();
        UpdateBadges();
        InitializeUpdateDetection();

#if PURGE_UX_TEST
        var probeArgs = Environment.GetCommandLineArgs();
        if (probeArgs.Contains("--clean-progress-probe"))
        {
            // This fixture uses several temporary roots on the same test disk.
            VolumeIoGate.TestVolumeResolver = _ =>
                new VolumeIdentity("test:single-volume", @"\\?\Volume{purge-test}\", 1, @"C:\");
            store.ResetScopeVolumesCache();
            store.InvalidateAnalysis();
        }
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
        if (Environment.GetCommandLineArgs().Contains("--duplicate-performance-probe"))
        {
            _ = RunDuplicatePerformanceProbeAsync();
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
        if (Environment.GetCommandLineArgs().Contains("--combobox-probe"))
        {
            _ = RunComboBoxProbeAsync();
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
        if (Environment.GetCommandLineArgs().Contains("--volume-gate-probe"))
        {
            _ = VolumeGateProbe.RunAsync(this);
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
            _trayIcon = new TrayIconService(hWnd, appWindow, NavigateToTab, ConfirmEmptyRecycleBinAsync);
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
        ApplyMoreMenuAppearance();
        UpdateActiveTabUI();
        UpdateModeBar();
    }

    private void SyncSidebarTexts()
    {
        TxtPrereleaseBadge.Text = Loc.T("BETA", "BETA");
        AutomationProperties.SetName(TxtPrereleaseBadge, TxtPrereleaseBadge.Text);
        TxtNavOverview.Text = Loc.T("Nettoyer", "Clean");
        TxtNavDiskMap.Text = Loc.T("Carte du disque", "Disk Map");
        TxtNavSettings.Text = Loc.T("Réglages", "Settings");
        TxtNavMore.Text = Loc.T("Plus", "More");
        TxtBackToClean.Text = Loc.T("Retour au nettoyage", "Back to Clean");
        TxtBreadcrumbRoot.Text = Loc.T("Nettoyer", "Clean");
        AutomationProperties.SetName(NavOverview, TxtNavOverview.Text);
        AutomationProperties.SetName(NavDiskMap, TxtNavDiskMap.Text);
        AutomationProperties.SetName(NavSettings, TxtNavSettings.Text);
        AutomationProperties.SetName(BtnBackToClean, TxtBackToClean.Text);
        SyncMoreMenuTexts();
        UpdateBadges();
        UpdateLogoCleaningState();
        CleanupProgress.RefreshProgress();
        UpdateModeBar();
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
        {
            CleanupProgress.SetProgress(PurgeStore.Shared.ActiveClean);
            UpdateModeBar();
        }
        else if (e.PropertyName is nameof(PurgeStore.Mode) or nameof(PurgeStore.ModeRevision)
                 or nameof(PurgeStore.CanSwitchMode)
                 or nameof(PurgeStore.CachePhase) or nameof(PurgeStore.DevPhase) or nameof(PurgeStore.LargePhase)
                 or nameof(PurgeStore.OneDrivePhase) or nameof(PurgeStore.UninstallPhase)
                 or nameof(PurgeStore.OptimizationPhase) or nameof(PurgeStore.EverythingElsePhase))
            UpdateModeBar();
        else if (e.PropertyName == nameof(PurgeStore.SelectedTab))
        {
            UpdateActiveTabUI();
            RefreshUpdateUI();
        }
        else if (e.PropertyName is nameof(PurgeStore.CacheBytes) or nameof(PurgeStore.DevBytes)
                 or nameof(PurgeStore.LargeFileBytes) or nameof(PurgeStore.OneDriveLocalBytes)
                 or nameof(PurgeStore.LeftoverBytes) or nameof(PurgeStore.InstalledAppBytes)
                 or nameof(PurgeStore.EnabledStartupCount) or nameof(PurgeStore.DiskFree))
            UpdateBadges();
        else if (e.PropertyName == nameof(PurgeStore.IsScanning))
        {
            UpdateLogoCleaningState();
            UpdateModeBar();
        }
        else if (e.PropertyName is nameof(PurgeStore.IsCleaning) or nameof(PurgeStore.CleaningLabel))
        {
            UpdateLogoCleaningState();
            RefreshUpdateUI();
            UpdateModeBar();
        }
    }

    private void UpdateModeBar()
    {
        var store = PurgeStore.Shared;
        if (ModeCarefulBtn is null || ModeSafeBtn is null) return;
        string careful = CleanupModeText.Label(CleanupMode.Careful);
        string safe = CleanupModeText.Label(CleanupMode.Safe);
        if (!Equals(ModeCarefulBtn.Content, careful)) ModeCarefulBtn.Content = careful;
        if (!Equals(ModeSafeBtn.Content, safe)) ModeSafeBtn.Content = safe;
        AutomationProperties.SetName(ModeCarefulBtn, careful);
        AutomationProperties.SetName(ModeSafeBtn, safe);
        AutomationProperties.SetName(ModeSwitchWell, CleanupModeText.SwitchAutomationName());
        AutomationProperties.SetName(ModeBar, CleanupModeText.SwitchAutomationName());
        bool isSafe = store.Mode == CleanupMode.Safe;
        string description = CleanupModeText.Description(store.Mode);
        TxtModeHint.Text = description;
        AutomationProperties.SetName(TxtModeHint, description);
        AutomationProperties.SetName(ModeHintStrip, description);
        ModeHintIcon.Glyph = isSafe ? "\uE7BA" : "\uE946";
        var foreground = ThemeBrushes.Get(RootGrid, isSafe ? "StatusCheckText" : "TextSecondary");
        ModeHintIcon.Foreground = foreground;
        TxtModeHint.Foreground = foreground;
        ModeHintStrip.Background = ThemeBrushes.Get(RootGrid, isSafe ? "StatusCheckFill" : "FillSecondary");
        ModeHintStrip.BorderBrush = ThemeBrushes.Get(RootGrid, isSafe ? "StatusCheckText" : "BorderSubtle");
        var primary = ThemeBrushes.Get(RootGrid, "TextPrimary");
        ModeCarefulBtn.Foreground = primary;
        ModeSafeBtn.Foreground = primary;
        ModeCarefulBtn.Opacity = 1;
        ModeSafeBtn.Opacity = 1;
        bool enabled = store.CanSwitchMode;
        ModeCarefulBtn.IsEnabled = enabled;
        ModeSafeBtn.IsEnabled = enabled;
        AutomationProperties.SetItemStatus(ModeCarefulBtn, CleanupModeText.SelectionStatus(!isSafe));
        AutomationProperties.SetItemStatus(ModeSafeBtn, CleanupModeText.SelectionStatus(isSafe));
        ModeSelection.Select(isSafe ? ModeSafeBtn : ModeCarefulBtn);
    }

    private void ModeCarefulBtn_Click(object sender, RoutedEventArgs e)
    {
        PurgeStore.Shared.TrySwitchMode(CleanupMode.Careful);
        UpdateModeBar();
    }

    private void ModeSafeBtn_Click(object sender, RoutedEventArgs e)
    {
        PurgeStore.Shared.TrySwitchMode(CleanupMode.Safe);
        UpdateModeBar();
    }

    private void UpdateBadges()
    {
        var s = PurgeStore.Shared;
        _trayIcon?.UpdateTooltip(Loc.Format(
            $"Purge · {ByteFormatter.Format(s.DiskFree)} libres",
            $"Purge · {ByteFormatter.Format(s.DiskFree)} free"));
    }

    private void UpdateActiveTabUI()
    {
        var store = PurgeStore.Shared;
        var tab = store.SelectedTab;
        OverviewBackdrop.Visibility = tab == AppTab.Overview ? Visibility.Visible : Visibility.Collapsed;
        UIElement page = tab switch
        {
            AppTab.DiskMap => _everythingElseView ??= new(),
            AppTab.AppCaches => _appCachesView ??= new(),
            AppTab.DevTools => _devToolsView ??= new(),
            AppTab.LargeFiles => _largeFilesView ??= new(),
            AppTab.OneDrive => _oneDriveView ??= new(),
            AppTab.Uninstaller => _uninstallerView ??= new(),
            AppTab.Optimization => _optimizationView ??= new(),
            AppTab.Settings => _settingsView ??= new(),
            AppTab.About => _aboutView ??= new(),
            _ => _overviewView ??= new()
        };
        if (DetailHost.Children.Count != 1 || !ReferenceEquals(DetailHost.Children[0], page))
        {
            DetailHost.Children.Clear();
            DetailHost.Children.Add(page);
        }

        UpdateSubpageBar(tab);
        Button nav = tab switch
        {
            AppTab.DiskMap => NavDiskMap,
            AppTab.Settings => NavSettings,
            AppTab.Optimization or AppTab.About => NavMore,
            _ => NavOverview
        };
        NavSelection.Select(nav);
        UpdateNavLabels(nav);
    }

    private void UpdateSubpageBar(AppTab tab)
    {
        bool subpage = tab is AppTab.AppCaches or AppTab.DevTools or AppTab.LargeFiles or AppTab.OneDrive or AppTab.Uninstaller;
        CleanSubpageBar.Visibility = subpage ? Visibility.Visible : Visibility.Collapsed;
        TxtBreadcrumbRoot.Text = Loc.T("Nettoyer", "Clean");
        TxtSubpageCategory.Text = SubpageCategoryTitle(tab);
        AutomationProperties.SetName(BtnBackToClean, TxtBackToClean.Text);
        if (subpage) AutomationProperties.SetName(SubpageBreadcrumb, $"{TxtBreadcrumbRoot.Text} / {TxtSubpageCategory.Text}");
    }

    private static string SubpageCategoryTitle(AppTab tab) => tab switch
    {
        AppTab.AppCaches => Loc.T("Caches d'applications", "App Caches"),
        AppTab.DevTools => Loc.T("Outils de dev", "Dev Tools"),
        AppTab.LargeFiles => Loc.T("Fichiers volumineux", "Large Files"),
        AppTab.OneDrive => "OneDrive",
        AppTab.Uninstaller => Loc.T("Désinstalleur", "Uninstaller"),
        _ => ""
    };

    private void UpdateNavLabels(Button selected)
    {
        var title = ThemeBrushes.Get(RootGrid, "OverviewInk");
        var glyph = ThemeBrushes.Get(RootGrid, "OverviewMuted");
        var context = PurgeStore.Shared.SelectedTab switch
        {
            AppTab.Optimization => Loc.T("Optimisation & Démarrage", "Optimization & Startup"),
            AppTab.About => Loc.T("À propos", "About"),
            _ => ""
        };
        TxtNavMoreSub.Text = context;
        TxtNavMoreSub.Visibility = context.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(NavMore, context.Length > 0 ? $"{TxtNavMore.Text} · {context}" : TxtNavMore.Text);
        foreach (var button in new[] { NavOverview, NavDiskMap, NavSettings, NavMore })
        {
            if (button.Content is not Grid row) continue;
            bool active = button == selected;
            foreach (var child in row.Children)
            {
                if (child is FontIcon icon)
                    icon.Foreground = active ? NavSelection.Foreground : glyph;
                else if (child is TextBlock label)
                {
                    if (ReferenceEquals(label, TxtNavMoreSub))
                    {
                        label.Foreground = active ? NavSelection.Foreground : glyph;
                        continue;
                    }
                    label.Foreground = active ? NavSelection.Foreground : title;
                    label.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Medium;
                }
            }
        }
    }

    private void BtnBackToClean_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.Overview;

    private void NavOverview_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.Overview;
    private void NavDiskMap_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.DiskMap;
    private void NavSettings_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.Settings;
    private void OnMoreOptimization(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.Optimization;
    private void OnMoreAbout(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.About;
}
