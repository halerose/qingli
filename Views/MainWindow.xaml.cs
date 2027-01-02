using System.Reflection;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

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
    private Button? _hoveredFooterNav;
    private Border? _modeSwitchHost;

    public MainWindow()
    {
        var store = PurgeStore.Shared;
        store.Attach(DispatcherQueue);
        InitializeComponent();
        var informationalVersion = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        BadgePrerelease.Visibility = ReleaseChannel.IsPrereleaseVersion(informationalVersion) ? Visibility.Visible : Visibility.Collapsed;
        RootGrid.Loaded += OnMotionSettingsLoaded;
        RootGrid.Unloaded += OnMotionSettingsUnloaded;
        Closed += (_, _) =>
        {
            store.PropertyChanged -= OnStoreChanged;
            Loc.LanguageChanged -= SyncSidebarTexts;
            ThemeBrushes.ThemeChanged -= OnThemeUpdated;
            SettingsView.ReplayOnboardingRequested -= OnReplayOnboardingRequested;
            Controls.LiquidMotion.PrepareForWindowClose();
            AppExitCoordinator.OnWindowClosed();
        };
        ConfigureWindow();
        Controls.LiquidMenu.Connect(TrashMenu, TrashScopeLabel);
        NavTrash.SizeChanged += (_, _) => ApplyTrashMenuAppearance();
        foreach (var button in NavFooterItems.Children.OfType<Button>())
        {
            button.PointerEntered += OnFooterNavPointerEntered;
            button.PointerExited += OnFooterNavPointerExited;
        }
        ModeSwitchWell.Loaded += (_, _) => ModeSelection.RefreshSelection();

        store.RefreshDisk();
        store.PropertyChanged += OnStoreChanged;
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
                CollapseOpenComboBoxes();
            else store.RefreshAutomaticCleanupEstimate();
        };
        Loc.LanguageChanged += SyncSidebarTexts;
        ThemeBrushes.ThemeChanged += OnThemeUpdated;
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            ThemeBrushes.UpdateWindowTitleBar(this);
            OnThemeUpdated();
        };
        SettingsView.ReplayOnboardingRequested += OnReplayOnboardingRequested;

        ThemeBrushes.ApplyAppearance(store.Settings.Appearance, this);
        CleanupProgress.SetProgress(store.ActiveClean);
        SyncSidebarTexts();
        UpdateModeBar();
        UpdateActiveTabUI();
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

    private void OnReplayOnboardingRequested() => OnboardingControl.ShowWelcome();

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
                int titleBarHeight = Math.Max(38, tb.Height);
                TitleBarRow.Height = new GridLength(titleBarHeight);
                TitleBarDragRegion.Height = titleBarHeight;
                BrandHeader.Margin = new Thickness(16, titleBarHeight + 4, 12, 16);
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

    private void CollapseOpenComboBoxes() => Controls.ComboBoxCoordinator.CollapseAll(RootGrid);

    private void OnThemeUpdated()
    {
        ApplyTrashMenuAppearance();
        UpdateActiveTabUI();
        UpdateModeBar();
    }

    private void SyncSidebarTexts()
    {
        TxtPrereleaseBadge.Text = Loc.T("BETA", "BETA");
        AutomationProperties.SetName(TxtPrereleaseBadge, TxtPrereleaseBadge.Text);
        TxtNavOverview.Text = Loc.T("Nettoyer", "Clean");
        TxtOverviewTitle.Text = TxtNavOverview.Text;
        TxtNavDiskMap.Text = Loc.T("Carte du disque", "Disk Map");
        TxtNavOptimization.Text = Loc.T("Optimisation", "Optimization & Startup", "优化与启动");
        string optimizationDescription = Loc.T("Optimisation & Démarrage", "Optimization & Startup");
        ToolTipService.SetToolTip(NavOptimization, optimizationDescription);
        AutomationProperties.SetHelpText(NavOptimization, optimizationDescription);
        TxtNavTrash.Text = Loc.T("Corbeille", "Recycle Bin");
        TxtNavSettings.Text = Loc.T("Réglages", "Settings");
        TxtNavAbout.Text = Loc.T("À propos", "About");
        string backToClean = Loc.T("Retour au nettoyage", "Back to Clean");
        AutomationProperties.SetName(BtnBackToClean, backToClean);
        ToolTipService.SetToolTip(BtnBackToClean, backToClean);
        UpdateSubpageBar(PurgeStore.Shared.SelectedTab);
        AutomationProperties.SetName(NavOverview, TxtNavOverview.Text);
        AutomationProperties.SetName(NavDiskMap, TxtNavDiskMap.Text);
        AutomationProperties.SetName(NavOptimization, TxtNavOptimization.Text);
        AutomationProperties.SetName(NavTrash, TxtNavTrash.Text);
        AutomationProperties.SetName(NavSettings, TxtNavSettings.Text);
        AutomationProperties.SetName(NavAbout, TxtNavAbout.Text);
        SetModeSegmentText(ModeCarefulBtn, CleanupMode.Careful);
        SetModeSegmentText(ModeSafeBtn, CleanupMode.Safe);
        AutomationProperties.SetName(ModeSwitchWell, CleanupModeText.SwitchAutomationName());
        SyncTrashMenuTexts();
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
        {
            UpdateModeBar();
            UpdateSubpageSummary(PurgeStore.Shared.SelectedTab);
        }
        else if (e.PropertyName == nameof(PurgeStore.SelectedTab))
        {
            CollapseOpenComboBoxes();
            UpdateActiveTabUI();
            RefreshUpdateUI();
        }
        else if (e.PropertyName is nameof(PurgeStore.CacheSubtitle) or nameof(PurgeStore.DevSubtitle)
                 or nameof(PurgeStore.DevBytes) or nameof(PurgeStore.LargeSubtitle)
                 or nameof(PurgeStore.OneDriveSubtitle) or nameof(PurgeStore.UninstallSubtitle))
        {
            UpdateSubpageSummary(PurgeStore.Shared.SelectedTab);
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

    private static void SetModeSegmentText(Button button, CleanupMode mode)
    {
        string label = CleanupModeText.Label(mode);
        string description = CleanupModeText.Description(mode);
        button.Content = CleanupModeText.SegmentLabel(mode);
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetHelpText(button, description);
        ToolTipService.SetToolTip(button, $"{label}\n{description}");
    }

    private void UpdateModeBar()
    {
        var store = PurgeStore.Shared;
        if (ModeCarefulBtn is null || ModeSafeBtn is null) return;
        bool isSafe = store.Mode == CleanupMode.Safe;
        string description = CleanupModeText.Description(store.Mode);
        TxtModeHint.Text = CleanupModeText.InlineDescription(store.Mode);
        AutomationProperties.SetName(TxtModeHint, description);
        ToolTipService.SetToolTip(ModeHintStrip, description);
        ModeHintIcon.Glyph = isSafe ? "\uE7BA" : "\uE946";
        var foreground = ThemeBrushes.Get(RootGrid, isSafe ? "StatusCheckText" : "TextSecondary");
        ModeHintIcon.Foreground = foreground;
        TxtModeHint.Foreground = foreground;
        bool inCard = ModeSwitchWell.RequestedTheme == ElementTheme.Dark;
        ModeCarefulBtn.ContentTemplate = inCard && !isSafe
            ? (DataTemplate)ContentHeader.Resources["OverviewRecycleModeContent"] : null;
        ModeSafeBtn.ContentTemplate = inCard && isSafe
            ? (DataTemplate)ContentHeader.Resources["OverviewPermanentModeContent"] : null;
        bool solidSegment = inCard && !ThemeBrushes.IsHighContrast;
        bool headerSolid = !inCard && !ThemeBrushes.IsHighContrast;
        ModeSelection.UseSolidSegment = solidSegment;
        ModeSelection.UseHeaderSolid = headerSolid;
        if (solidSegment)
        {
            var selected = ThemeBrushes.Get("OverviewOnPanel", true);
            var unselected = ThemeBrushes.Get("OverviewModeUnselected", true);
            ModeCarefulBtn.Foreground = isSafe ? unselected : selected;
            ModeSafeBtn.Foreground = isSafe ? selected : unselected;
        }
        else if (headerSolid)
        {
            var selected = ThemeBrushes.Get(RootGrid, "TextPrimary");
            var unselected = ThemeBrushes.Get(RootGrid, "TextSecondary");
            ModeCarefulBtn.Foreground = isSafe ? unselected : selected;
            ModeSafeBtn.Foreground = isSafe ? selected : unselected;
        }
        else
        {
            ModeCarefulBtn.Foreground = ModeSafeBtn.Foreground = ThemeBrushes.Get(RootGrid, "TextPrimary");
        }
        ModeCarefulBtn.Opacity = 1;
        ModeSafeBtn.Opacity = 1;
        bool enabled = store.CanSwitchMode;
        ModeCarefulBtn.IsEnabled = enabled;
        ModeSafeBtn.IsEnabled = enabled;
        AutomationProperties.SetItemStatus(ModeCarefulBtn, CleanupModeText.SelectionStatus(!isSafe));
        AutomationProperties.SetItemStatus(ModeSafeBtn, CleanupModeText.SelectionStatus(isSafe));
        ModeSelection.Select(isSafe ? ModeSafeBtn : ModeCarefulBtn);
        UpdateModeHintVisibility();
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
        bool onOverview = tab == AppTab.Overview;
        bool hidesPageChrome = tab is AppTab.Optimization or AppTab.Settings or AppTab.About;
        ContentHeader.Visibility = hidesPageChrome ? Visibility.Collapsed : Visibility.Visible;
        bool usesHeaderModeSwitch = !hidesPageChrome && !onOverview && !IsCleanSubpage(tab);
        HeaderModeSwitchHost.Visibility = usesHeaderModeSwitch ? Visibility.Visible : Visibility.Collapsed;
        ContentHeader.Margin = new Thickness(24, onOverview || IsCleanSubpage(tab) ? 0 : 7, 24, 0);
        OverviewBackdrop.Visibility = TxtOverviewTitle.Visibility = onOverview ? Visibility.Visible : Visibility.Collapsed;
        UpdateModeHintVisibility();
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
        PlaceModeSwitch(page as OverviewView, page, tab);
        FrameworkElement? headerActions = page switch
        {
            LargeFilesView largeFiles => largeFiles.HeaderActions,
            OneDriveView oneDrive => oneDrive.HeaderActions,
            UninstallerView uninstaller => uninstaller.HeaderActions,
            _ => null
        };
        if (SubpageHeaderActionHost.Child is { } currentActions && !ReferenceEquals(currentActions, headerActions))
            SubpageHeaderActionHost.Child = null;
        if (headerActions is not null && !ReferenceEquals(SubpageHeaderActionHost.Child, headerActions))
            SubpageHeaderActionHost.Child = headerActions;
        if (DetailHost.Children.Count != 1 || !ReferenceEquals(DetailHost.Children[0], page))
        {
            DetailHost.Children.Clear();
            DetailHost.Children.Add(page);
        }

        UpdateSubpageBar(tab);
        Button nav = tab switch
        {
            AppTab.DiskMap => NavDiskMap,
            AppTab.Optimization => NavOptimization,
            AppTab.Settings => NavSettings,
            AppTab.About => NavAbout,
            _ => NavOverview
        };
        NavSelection.Select(nav);
        UpdateNavLabels(nav);
    }

    private void PlaceModeSwitch(OverviewView? overview, UIElement page, AppTab tab)
    {
        Border? host = overview?.ModeSwitchHost
            ?? (HeaderModeSwitchHost.Visibility == Visibility.Visible ? HeaderModeSwitchHost : null);
        if (host is null)
        {
            if (_modeSwitchHost is not null && ReferenceEquals(_modeSwitchHost.Child, ModeSwitchWell))
                _modeSwitchHost.Child = null;
            if (ReferenceEquals(HeaderModeSwitchHost.Child, ModeSwitchWell))
                HeaderModeSwitchHost.Child = null;
            _modeSwitchHost = null;
            return;
        }
        if (ReferenceEquals(_modeSwitchHost, host) && ReferenceEquals(host.Child, ModeSwitchWell))
        {
            UpdateModeBar();
            ModeSelection.RefreshSelection();
            return;
        }

        if (_modeSwitchHost is not null && !ReferenceEquals(_modeSwitchHost, host)
            && ReferenceEquals(_modeSwitchHost.Child, ModeSwitchWell))
            _modeSwitchHost.Child = null;
        if (!ReferenceEquals(HeaderModeSwitchHost, host) && ReferenceEquals(HeaderModeSwitchHost.Child, ModeSwitchWell))
            HeaderModeSwitchHost.Child = null;
        _modeSwitchHost = host;

        bool inCard = overview is not null;
        ModeSwitchWell.RequestedTheme = inCard ? ElementTheme.Dark : ElementTheme.Default;
        ModeSwitchWell.Style = (Style)ContentHeader.Resources[inCard ? "OverviewModeWellStyle" : "HeaderModeWellStyle"];
        ModeSegments.ColumnSpacing = inCard ? 0 : 2;
        var segmentWidth = inCard ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        foreach (var column in ModeSegments.ColumnDefinitions) column.Width = segmentWidth;
        ModeCarefulBtn.Height = ModeSafeBtn.Height = inCard ? 24 : 30;
        host.Child = ModeSwitchWell;
        UpdateModeBar();
        ModeSelection.RefreshSelection();
    }

    private static bool IsCleanSubpage(AppTab tab) =>
        tab is AppTab.AppCaches or AppTab.DevTools or AppTab.LargeFiles or AppTab.OneDrive or AppTab.Uninstaller;

    private void UpdateModeHintVisibility()
    {
        var store = PurgeStore.Shared;
        bool hiddenChrome = store.SelectedTab is AppTab.Optimization or AppTab.Settings or AppTab.About;
        bool visible = !hiddenChrome && store.SelectedTab != AppTab.Overview
            && (!IsCleanSubpage(store.SelectedTab) || store.Mode == CleanupMode.Safe);
        ModeHintStrip.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSubpageBar(AppTab tab)
    {
        CleanSubpageBar.Visibility = IsCleanSubpage(tab) ? Visibility.Visible : Visibility.Collapsed;
        TxtSubpageCategory.Text = SubpageCategoryTitle(tab);
        UpdateSubpageSummary(tab);
    }

    private void UpdateSubpageSummary(AppTab tab)
    {
        if (TxtSubpageSummary is null) return;
        var store = PurgeStore.Shared;
        TxtSubpageSummary.Visibility = Visibility.Collapsed;
        SubpageStrongSummary.Visibility = Visibility.Collapsed;
        switch (tab)
        {
            case AppTab.AppCaches:
                TxtSubpageSummary.Text = store.CacheSubtitle;
                TxtSubpageSummary.Visibility = Visibility.Visible;
                break;
            case AppTab.DevTools:
                if (store.DevItems.Count > 0)
                {
                    TxtSubpageSummaryStrong.Text = ByteFormatter.Format(store.DevBytes);
                    TxtSubpageSummaryLabel.Text = store.Mode == CleanupMode.Safe
                        ? Loc.T("supprimables définitivement", "permanently deletable", "可永久删除")
                        : Loc.T("récupérable", "reclaimable", "可回收");
                    SubpageStrongSummary.Visibility = Visibility.Visible;
                }
                else
                {
                    TxtSubpageSummary.Text = store.DevSubtitle;
                    TxtSubpageSummary.Visibility = Visibility.Visible;
                }
                break;
            case AppTab.LargeFiles:
                TxtSubpageSummary.Text = store.LargeSubtitle;
                TxtSubpageSummary.Visibility = Visibility.Visible;
                break;
            case AppTab.OneDrive:
                if (store.OneDriveItems.Count > 0)
                {
                    TxtSubpageSummary.Text = store.OneDriveSubtitle;
                    TxtSubpageSummary.Visibility = Visibility.Visible;
                }
                break;
            case AppTab.Uninstaller:
                break;
        }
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
        var inactiveInk = ThemeBrushes.Get(RootGrid, "OverviewMuted");
        var selectedInk = ThemeBrushes.Get(RootGrid, "GlassLabel");
        var selectedGlyph = ThemeBrushes.Get(RootGrid, "SidebarSelectedGlyph");
        foreach (var button in NavItems.Children.OfType<Button>())
        {
            bool active = button == selected;
            SetNavInk(button, active ? selectedInk : inactiveInk, active ? selectedGlyph : inactiveInk, active);
            AutomationProperties.SetItemStatus(button, CleanupModeText.SelectionStatus(active));
        }
        AutomationProperties.SetItemStatus(NavSettings, CleanupModeText.SelectionStatus(selected == NavSettings));
        AutomationProperties.SetItemStatus(NavAbout, CleanupModeText.SelectionStatus(selected == NavAbout));
        UpdateTrashMenuState();
    }

    private void OnFooterNavPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _hoveredFooterNav = (Button)sender;
        UpdateFooterNavInk();
    }

    private void OnFooterNavPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!ReferenceEquals(_hoveredFooterNav, sender)) return;
        _hoveredFooterNav = null;
        UpdateFooterNavInk();
    }

    private void UpdateFooterNavInk()
    {
        var tab = PurgeStore.Shared.SelectedTab;
        var selectedGlyph = ThemeBrushes.Get(RootGrid, "SidebarSelectedGlyph");
        foreach (var (button, active) in new[] { (NavTrash, _trashMenuOpen), (NavSettings, tab == AppTab.Settings), (NavAbout, tab == AppTab.About) })
        {
            string color = active ? "GlassLabel" : button == _hoveredFooterNav ? "OverviewInk" : "SidebarFooterInk";
            var ink = ThemeBrushes.Get(RootGrid, color);
            SetNavInk(button, ink, active ? selectedGlyph : ink, active);
            if (button == NavAbout) BadgeNavAboutUpdate.Background = ink;
        }
    }

    private static void SetNavInk(Button button, Brush ink, Brush glyphInk, bool active)
    {
        if (button.Content is not Grid row) return;
        foreach (var child in row.Children)
        {
            switch (child)
            {
                case ShapePath path:
                    path.Stroke = glyphInk;
                    break;
                case FontIcon icon:
                    icon.Foreground = glyphInk;
                    break;
                case TextBlock label:
                    label.Foreground = ink;
                    label.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
                    break;
            }
        }
    }

    private void BtnBackToClean_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.Overview;

    private void NavOverview_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.Overview;
    private void NavDiskMap_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.DiskMap;
    private void NavOptimization_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.Optimization;
    private void NavSettings_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.Settings;
    private void NavAbout_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.SelectedTab = AppTab.About;
}
