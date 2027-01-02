#if PURGE_UX_TEST
using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views
{
public sealed partial class MainWindow
{
    private async Task RunBetaBadgeProbeAsync()
    {
        var results = new List<string>();
        void Check(bool passed, string label) => results.Add((passed ? "PASS " : "FAIL ") + label);
        try
        {
            await Task.Delay(500);
            bool expectBeta = Environment.GetCommandLineArgs().Contains("--expect-beta");
            Check((BadgePrerelease.Visibility == Visibility.Visible) == expectBeta, "Assembly version controls badge visibility");

            var sidebar = (Grid)VisualTreeHelper.GetParent(NavSelection);
            var navigation = sidebar.Children.OfType<ScrollViewer>().Single();
            foreach (int width in new[] { 1040, 860 })
            {
                AppWindow.Resize(new(width, 720));
                BadgePrerelease.Visibility = Visibility.Collapsed;
                await Task.Delay(250);
                var titleBefore = TxtBrandTitle.TransformToVisual(RootGrid).TransformPoint(new());
                var navBefore = navigation.TransformToVisual(RootGrid).TransformPoint(new());

                BadgePrerelease.Visibility = Visibility.Visible;
                await Task.Delay(250);
                var title = TxtBrandTitle.TransformToVisual(RootGrid).TransformPoint(new());
                var badge = BadgePrerelease.TransformToVisual(RootGrid).TransformPoint(new());
                var nav = navigation.TransformToVisual(RootGrid).TransformPoint(new());
                Check(Math.Abs(title.X - titleBefore.X) < 1 && Math.Abs(title.Y - titleBefore.Y) < 1
                    && Math.Abs(nav.Y - navBefore.Y) < 1, $"Badge leaves title and navigation in place at {width}px");
                double titleGap = badge.X - (title.X + TxtBrandTitle.ActualWidth);
                Check(titleGap >= 7 && titleGap <= 9
                    && Math.Abs(badge.Y + BadgePrerelease.ActualHeight / 2 - title.Y - TxtBrandTitle.ActualHeight / 2) < 1
                    && badge.X + BadgePrerelease.ActualWidth <= sidebar.ActualWidth - 12,
                    $"Badge follows the measured title with an 8px gap at {width}px");
                Check(!BadgePrerelease.IsHitTestVisible && TitleBarDragRegion.IsHitTestVisible
                    && badge.Y >= TitleBarDragRegion.ActualHeight
                    && RootGrid.Children.IndexOf(TitleBarDragRegion) > RootGrid.Children.IndexOf(sidebar),
                    $"Badge stays clear of the window drag region at {width}px");
            }

            foreach (var (language, expected) in new[] { ("zh", "测试版"), ("en", "BETA"), ("fr", "BETA") })
            {
                Loc.SetLanguage(language);
                Check(TxtPrereleaseBadge.Text == expected && AutomationProperties.GetName(TxtPrereleaseBadge) == expected,
                    $"Badge text and accessible name follow {language}");
            }

            Loc.SetLanguage("zh");
            foreach (string theme in new[] { "light", "dark" })
            {
                Theme.ThemeBrushes.ApplyAppearance(theme, this);
                await Task.Delay(250);
                var background = ((SolidColorBrush)BadgePrerelease.Background).Color;
                var foreground = ((SolidColorBrush)TxtPrereleaseBadge.Foreground).Color;
                var border = ((SolidColorBrush)BadgePrerelease.BorderBrush).Color;
                Check(Contrast(background, foreground) >= 4.5 && Contrast(background, border) >= 3,
                    $"Badge text and border contrast in {theme}");
                await SaveDiskMapImageAsync(RootGrid, Path.Combine(AppData.Folder, $"beta-badge-{theme}.png"));
            }
        }
        catch (Exception ex) { results.Add("FAIL " + ex); }
        File.WriteAllLines(Path.Combine(AppData.Folder, "beta-badge-probe.txt"), results);
        Environment.ExitCode = results.Any(r => r.StartsWith("FAIL")) ? 1 : 0;
        Close();
    }

    private static double Contrast(Windows.UI.Color first, Windows.UI.Color second)
    {
        static double Linear(byte component)
        {
            double value = component / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Windows.UI.Color color) => 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private async Task RunOverviewVisualProbeAsync()
    {
        var store = PurgeStore.Shared;
        var results = new List<string>();
        void Check(bool passed, string label) => results.Add((passed ? "PASS " : "FAIL ") + label);
        try
        {
            await Task.Delay(500);
            Loc.SetLanguage("zh");
            VerifySafeCleanEstimate(store, Check);
            await VerifyLiquidSwitchAsync(Check);
            await VerifyMotionSettingsAsync(store, Check);

            if (Environment.GetEnvironmentVariable("PURGE_GUIDE_TEST_DRIVE") is { Length: > 0 } guideDrive)
            {
                // Exercise the documented Overview-to-drive route on a disposable drive only.
                foreach (var (language, expected) in new[] { ("en", "Clean"), ("fr", "Nettoyer"), ("zh", "清理") })
                {
                    store.CancelScan();
                    store.Settings.SelectedDrive = DriveVolumeItem.AllDrivesKey;
                    Loc.SetLanguage(language);
                    var navigationPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(NavOverview);
                    var navigation = navigationPeer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                        as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider;
                    navigation?.Invoke();
                    var page = DetailHost.Children.OfType<OverviewView>().Single();
                    var pills = (StackPanel)page.FindName("DrivePillsPanel");
                    var drive = pills.Children.OfType<Button>().Single(button =>
                        AutomationProperties.GetName(button).StartsWith(guideDrive.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                    drive.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                    await Task.Delay(200);
                    var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(drive);
                    var invoke = peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                        as Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider;
                    bool available = navigation is not null && TxtNavOverview.Text == expected && drive.IsEnabled
                        && peer?.IsOffscreen() == false && invoke is not null;
                    invoke?.Invoke();
                    Check(available && store.Settings.SelectedDrive.Equals(guideDrive, StringComparison.OrdinalIgnoreCase),
                        $"{language} documented Overview and drive selection works on the isolated fixture");
                }
                store.CancelScan();
            }

            // All displayed values below are fixtures; no scan or cleanup is run.
            store.Settings.SelectedDrive = DriveVolumeItem.AllDrivesKey;
            store.Drives.Clear();
            store.Drives.Add(new() { Key = "ALL", Name = "All", VolumeLabel = "", IsAllDrives = true,
                IsActive = true, TotalBytes = 996_600_000_000, FreeBytes = 225_300_000_000 });
            store.Drives.Add(new() { Key = @"C:\", Name = @"C:\", VolumeLabel = "", IsAllDrives = false,
                TotalBytes = 500_000_000_000, FreeBytes = 125_300_000_000 });
            store.Drives.Add(new() { Key = @"D:\", Name = @"D:\", VolumeLabel = "", IsAllDrives = false,
                TotalBytes = 496_600_000_000, FreeBytes = 100_000_000_000 });
            store.DiskTotal = 996_600_000_000;
            store.DiskFree = 225_300_000_000;
            store.TrashBytes = 640_000_000;
            store.LastScan = DateTime.Now;
            store.CacheItems.Add(new() { Entry = new() { Key = "fixture-safe", Tag = "safe" },
                Paths = [], Bytes = 5_000_000_000, LastModified = DateTime.Now,
                CleanupTargets = [new(@"C:\fixture-cache", 5_000_000_000)] });
            store.CacheItems.Add(new() { Entry = new() { Key = "fixture-manual", Tag = "safe", ManualOnly = true },
                Paths = [], Bytes = 2_500_000_000, LastModified = DateTime.Now });
            store.DevItems.Add(new() { Id = "fixture-cache", Title = "Cache", Subtitle = "", Explanation = "", Paths = [],
                Bytes = 4_800_000_000, LastModified = DateTime.Now, Level = SafetyLevel.Safe, Section = DevSectionKind.GlobalCache,
                CleanupTargets = [new(@"C:\fixture-dev", 4_800_000_000)] });
            store.DevItems.Add(new() { Id = "fixture-project", Title = "Project", Subtitle = "", Explanation = "", Paths = [],
                Bytes = 6_400_000_000, LastModified = DateTime.Now, Level = SafetyLevel.Safe, Section = DevSectionKind.ProjectArtifact });
            for (int i = 0; i < 2; i++)
            {
                store.LargeFileItems.Add(new() { FullPath = $@"C:\fixture-{i}", Name = "Fixture", FolderDisplay = "Fixture",
                    Bytes = 38_400_000_000, LastModified = DateTime.Now, Category = LargeFileCategory.Other });
                store.InstalledApps.Add(new() { Key = $"fixture-{i}", DisplayName = "Fixture", Publisher = "", DisplayVersion = "",
                    AppBytes = 50_500_000_000, Leftovers = [] });
            }
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.Done);
            store.RefreshAllFilteredViews();
            double scale = RootGrid.XamlRoot.RasterizationScale;
            AppWindow.Resize(new((int)Math.Ceiling(1040 * scale), (int)Math.Ceiling(720 * scale)));
            await Task.Delay(250);

            foreach (var (language, theme) in new[] { ("en", "dark"), ("fr", "light"), ("zh", "light") })
            {
                Loc.SetLanguage(language);
                Theme.ThemeBrushes.ApplyAppearance(theme, this);
                await SaveDiskMapImageAsync(RootGrid, Path.Combine(AppData.Folder, $"overview-{language}.png"), 400);
            }

            var overview = DetailHost.Children.OfType<OverviewView>().Single();
            var scroll = (ScrollViewer)overview.FindName("OverviewScroll");
            var categories = (Border)overview.FindName("CategoryCard");
            var categoryBounds = categories.TransformToVisual(scroll)
                .TransformBounds(new(0, 0, categories.ActualWidth, categories.ActualHeight));
            Check(categoryBounds.Bottom + 24 <= scroll.ViewportHeight + 1,
                "The category card and 24px bottom clearance are visible in the 1040 × 720 viewport");
            var categoryHeading = (TextBlock)overview.FindName("TxtCategoryColumn");
            var cacheTitle = (TextBlock)overview.FindName("TxtCachesTitle");
            var cleanableHeading = (TextBlock)overview.FindName("TxtCleanableColumn");
            var totalHeading = (TextBlock)overview.FindName("TxtTotalColumn");
            double RightEdge(FrameworkElement cell) => cell.TransformToVisual(categories).TransformPoint(new(cell.ActualWidth, 0)).X;
            var rowPrefixes = new[] { "Caches", "Dev", "Large", "OneDrive", "Uninstall" };
            var chevronInk = Theme.ThemeBrushes.Get(overview, "OverviewChevron").Color;
            Check(categoryHeading.Text == "类别" && cleanableHeading.Text == "可清理" && totalHeading.Text == "总占用"
                && new[] { categoryHeading, cleanableHeading, totalHeading }.All(heading => heading.FontSize == 13
                    && heading.FontWeight.Weight == Microsoft.UI.Text.FontWeights.Normal.Weight)
                && Math.Abs(categoryHeading.TransformToVisual(categories).TransformPoint(default).X
                    - cacheTitle.TransformToVisual(categories).TransformPoint(default).X) < 1
                && rowPrefixes.Where(prefix => prefix != "OneDrive" || store.IsOneDriveAvailable).All(prefix =>
                {
                    var cleanable = (TextBlock)overview.FindName($"Txt{prefix}Cleanable");
                    var total = (TextBlock)overview.FindName($"Txt{prefix}Size");
                    var row = (Grid)overview.FindName($"{prefix}RowContent");
                    var chevron = row.Children.OfType<FontIcon>().SingleOrDefault(icon => Grid.GetColumn(icon) == 5);
                    var presenter = VisualTreeHelper.GetParent(row) as ContentPresenter;
                    return Math.Abs(RightEdge(cleanableHeading) - RightEdge(cleanable)) < 1
                        && Math.Abs(RightEdge(totalHeading) - RightEdge(total)) < 1
                        && Math.Abs(RightEdge(total) - total.ActualWidth - RightEdge(cleanable) - 32) < 1
                        && presenter?.Foreground is SolidColorBrush rowInk && rowInk.Color == chevronInk
                        && chevron is { Glyph: "\uE76C", Visibility: Visibility.Visible }
                        && Math.Abs(RightEdge(chevron) - RightEdge(totalHeading) - 23) < 1
                        && cleanable.TextAlignment == TextAlignment.Right && total.TextAlignment == TextAlignment.Right;
                })
                && ((StackPanel)categories.Child).Children.OfType<Button>()
                    .Where(row => row.Visibility == Visibility.Visible).All(row => Math.Abs(row.ActualHeight - 64) < 1),
                "The five rows share aligned amount columns and one chevron column at the far right");
            var uninstallSubtitle = (TextBlock)overview.FindName("TxtUninstallSubtitle");
            var reviewInk = Theme.ThemeBrushes.Get(overview, "OverviewReviewInk").Color;
            Check(new[] { "Large", "Uninstall" }.All(prefix =>
                    overview.FindName($"Txt{prefix}Cleanable") is TextBlock { Text: "未选择", Foreground: SolidColorBrush ink }
                        review && ink.Color == reviewInk && review.FontWeight.Weight == Microsoft.UI.Text.FontWeights.Normal.Weight
                        && Grid.GetColumn(review) == 2)
                && uninstallSubtitle.Text == "2 个应用",
                "The two actions for manual review retain a distinct plain-text status");
            Check(rowPrefixes.Where(prefix => prefix != "OneDrive").All(prefix =>
                {
                    var row = (Grid)overview.FindName($"{prefix}RowContent");
                    var title = (TextBlock)overview.FindName($"Txt{prefix}Title");
                    var subtitle = (TextBlock)overview.FindName($"Txt{prefix}Subtitle");
                    double titleTop = title.TransformToVisual(row).TransformPoint(default).Y;
                    double subtitleTop = subtitle.TransformToVisual(row).TransformPoint(default).Y;
                    return subtitle.FontSize == 13 && subtitle.FontWeight.Weight == Microsoft.UI.Text.FontWeights.Normal.Weight
                        && Math.Abs(subtitleTop - titleTop - title.ActualHeight - 4) < 1
                        && Math.Abs(titleTop + subtitleTop + subtitle.ActualHeight - row.ActualHeight) < 1;
                }), "All two-line entries share a centered 4px gap");
            var leftover = new OrphanLeftoverItem { FolderName = "Fixture leftover", FullPath = @"C:\fixture-leftover",
                LocationKind = "Local", Bytes = 40_000_000, LastModified = DateTime.Now };
            store.OrphanLeftovers.Add(leftover);
            store.RefreshAllFilteredViews();
            Check(uninstallSubtitle.Text == "疑似残留 1 项", "The uninstall row puts the leftover label before the count");
            store.OrphanLeftovers.Remove(leftover);
            store.RefreshAllFilteredViews();
            if (overview.FindName("RowOneDrive") is Button { Visibility: Visibility.Visible })
            {
                var row = (Grid)overview.FindName("OneDriveRowContent");
                var status = (TextBlock)overview.FindName("TxtOneDriveSubtitle");
                var title = (TextBlock)overview.FindName("TxtOneDriveTitle");
                var cleanable = (TextBlock)overview.FindName("TxtOneDriveCleanable");
                var total = (TextBlock)overview.FindName("TxtOneDriveSize");
                double titleCenter = title.TransformToVisual(row).TransformPoint(new(0, title.ActualHeight / 2)).Y;
                Check(title.Text == "OneDrive（本机）" && status.Visibility == Visibility.Collapsed
                    && Math.Abs(titleCenter - row.ActualHeight / 2) < 1
                    && cleanable.Text == "无可清理项" && cleanable.Text == CleanupModeText.OverviewEmptyCleanableLabel()
                    && cleanable.Foreground is SolidColorBrush emptyInk
                    && emptyInk.Color == Theme.ThemeBrushes.Get(overview, "TextTertiary").Color
                    && cleanable.FontWeight.Weight == Microsoft.UI.Text.FontWeights.Normal.Weight
                    && cleanable.TextAlignment == TextAlignment.Right
                    && total.Text == "0 KB" && total.Opacity < 1,
                    "Measured empty OneDrive shows a centered title, an explicit muted Cleanable label and one zero total");
            }
            Check(((Run)overview.FindName("DiskUsedValue")).Text == "771 GB"
                && ((TextBlock)overview.FindName("TxtDiskFree")).Text == "可用 226 GB"
                && overview.FindName("DiskTotalValue") is Run { Text: "共 997 GB", FontSize: 13 },
                "The displayed storage split adds up to the total");
            var track = (Grid)overview.FindName("CapacityTrack");
            var fill = (Border)overview.FindName("UsedSpace");
            Check(track.Height == 6 && track.CornerRadius.TopLeft == 3 && fill.CornerRadius.TopLeft == 3
                && Math.Abs(fill.ActualWidth - track.ActualWidth * store.DiskUsed / store.DiskTotal) < 1.5
                && ((TextBlock)overview.FindName("TxtDiskPercent")).Text == ByteFormatter.Percent(store.DiskUsed, store.DiskTotal),
                "The round 6px disk bar tracks the actual ratio and the caption shows just the percentage");
            var driveWell = (Grid)overview.FindName("DriveWell");
            var scan = (Button)overview.FindName("BtnScanAll");
            var scanCaption = (TextBlock)overview.FindName("TxtOverviewLastScan");
            var drivePills = (StackPanel)overview.FindName("DrivePillsPanel");
            var driveY = driveWell.TransformToVisual(overview).TransformPoint(default).Y;
            var scanStart = scan.TransformToVisual(overview).TransformPoint(default);
            Check(Math.Abs(driveWell.ActualHeight - 36) < 1 && Math.Abs(scan.ActualHeight - 36) < 1
                && Math.Abs(driveY - scanStart.Y) < 1
                && scanCaption.Visibility == Visibility.Collapsed && scanCaption.Margin.Right == 16
                && scanCaption.FontSize == 13 && scanCaption.Text == "刚刚更新"
                && overview.UseLayoutRounding && RootGrid.UseLayoutRounding
                && ((TextBlock)overview.FindName("TxtScanAll")).Text == "扫描"
                && drivePills.Spacing == 4
                && drivePills.Children.OfType<Button>().All(pill => pill.Content is StackPanel { Spacing: 6 } content
                    && content.Children[0] is TextBlock { FontSize: 13 } name
                    && name.FontWeight.Weight == (name.Text.EndsWith(':')
                        ? Microsoft.UI.Text.FontWeights.Medium.Weight : Microsoft.UI.Text.FontWeights.Normal.Weight)
                    && (content.Children.Count == 1 || content.Children[1] is TextBlock { FontSize: 13 } amount
                        && amount.FontWeight.Weight == Microsoft.UI.Text.FontWeights.Normal.Weight
                        && Microsoft.UI.Xaml.Documents.Typography.GetNumeralAlignment(amount) == FontNumeralAlignment.Tabular))
                && drivePills.Children.OfType<Button>().Any(pill => AutomationProperties.GetName(pill) == "C: 500 GB"
                    && AutomationProperties.GetHelpText(pill).Contains("总容量 500 GB")),
                "Drive choices show medium letters and tabular amounts on the same line as Scan");
            store.LastScan = DateTime.Now.AddMinutes(-5);
            string scanDetails = AutomationProperties.GetHelpText(scan);
            Check(scanCaption.Visibility == Visibility.Collapsed
                && scanDetails == $"上次扫描 {store.LastScan.Value.ToString("G", Loc.FormattingCulture)}"
                && Equals(ToolTipService.GetToolTip(scan), scanDetails),
                "The exact last scan time stays in the Scan tooltip and its accessibility description");
            store.LastScan = DateTime.Now;
            var driveEdge = driveWell.TransformToVisual(ContentHeader).TransformPoint(default);
            var capacity = (Border)overview.FindName("CapacityPanel");
            double CenterY(FrameworkElement element) => element.TransformToVisual(RootGrid)
                .TransformPoint(new(0, element.ActualHeight / 2)).Y;
            Check(Math.Abs(CenterY(TxtOverviewTitle) - CenterY(TxtBrandTitle)) < 1
                && TxtOverviewTitle.FontWeight.Weight == Microsoft.UI.Text.FontWeights.SemiBold.Weight
                && ContentHeader.Margin.Top == 0 && Math.Abs(driveEdge.Y - ContentHeader.ActualHeight - 8) < 1
                && Math.Abs(driveEdge.X - TxtOverviewTitle.TransformToVisual(ContentHeader).TransformPoint(default).X) < .5
                && Math.Abs(driveEdge.X - capacity.TransformToVisual(ContentHeader).TransformPoint(default).X) < .5
                && driveWell.BorderThickness.Left == 1,
                "The filter's visible outer edge starts on the same left axis as the Clean title and storage card");
            var summary = (Grid)overview.FindName("Summary");
            var cleanup = (Border)overview.FindName("CleanupPanel");
            var diskLabel = (TextBlock)overview.FindName("TxtDiskUsedLabel");
            var estimateLabel = (TextBlock)overview.FindName("TxtEstimateLabel");
            var diskNumber = (TextBlock)overview.FindName("TxtDiskUsed");
            var estimateNumber = (TextBlock)overview.FindName("TxtEstimate");
            double Baseline(TextBlock text) => text.TransformToVisual(summary).TransformPoint(default).Y + text.BaselineOffset;
            double Top(FrameworkElement element) => element.TransformToVisual(summary).TransformPoint(default).Y;
            var usageCaption = (TextBlock)overview.FindName("TxtDiskPercent");
            var freeCaption = (TextBlock)overview.FindName("TxtDiskFree");
            var usageGroup = (StackPanel)overview.FindName("CapacityProgressGroup");
            var safeButton = (Button)overview.FindName("BtnCleanSafe");
            double Bottom(FrameworkElement element) => Top(element) + element.ActualHeight;
            Check(usageCaption.FontSize == 13 && freeCaption.FontSize == 13
                && usageCaption.FontWeight.Weight == Microsoft.UI.Text.FontWeights.Normal.Weight
                && freeCaption.FontWeight.Weight == Microsoft.UI.Text.FontWeights.Normal.Weight
                && capacity.Padding.Left == cleanup.Padding.Left && capacity.Padding.Right == cleanup.Padding.Right
                && capacity.Padding.Top == 18 && capacity.Padding.Bottom == 18
                && cleanup.Padding.Top == 18 && cleanup.Padding.Bottom == 14
                && usageGroup.Margin.Top == 12 && usageGroup.Margin.Bottom == 12
                && Top(usageCaption) - Bottom(track) is >= 10 and <= 12
                && Math.Abs(Bottom(cleanup) - Bottom(safeButton) - cleanup.Padding.Bottom - cleanup.BorderThickness.Bottom) < 1
                && Math.Abs(Bottom(capacity) - Bottom(usageGroup) - capacity.Padding.Bottom - capacity.BorderThickness.Bottom - usageGroup.Margin.Bottom) < 1
                && Math.Abs(Bottom(safeButton) - Bottom(usageGroup) - 16) < 1
                && Math.Abs(Top(capacity) - Top(cleanup)) < 1 && Math.Abs(Bottom(capacity) - Bottom(cleanup)) < 1,
                "The two summary cards keep equal height with balanced 12px/4px bottom rhythm");
            Loc.SetLanguage("fr");
            overview.Width = 620;
            await Task.Delay(500);
            bool Aligned(TextBlock left, TextBlock right) =>
                Math.Abs(left.TransformToVisual(summary).TransformPoint(default).Y
                    - right.TransformToVisual(summary).TransformPoint(default).Y) < 1
                && left.FontSize == right.FontSize && left.LineHeight == right.LineHeight
                && left.FontWeight.Weight == right.FontWeight.Weight;
            Check(Grid.GetRow(cleanup) == 0 && Aligned(diskLabel, estimateLabel)
                && diskNumber.FontSize == 30 && Aligned(diskNumber, estimateNumber)
                && Math.Abs(Baseline(diskLabel) - Baseline(estimateLabel)) < .5
                && Math.Abs(Baseline(diskNumber) - Baseline(estimateNumber)) < .5
                && diskNumber.FontWeight.Weight == Microsoft.UI.Text.FontWeights.SemiBold.Weight
                && estimateNumber.FontWeight.Weight == Microsoft.UI.Text.FontWeights.SemiBold.Weight,
                "The summary labels and the two 30px values use matching baselines");
            Check(overview.FindName("TxtEmptyWarning") is null && Equals(safeButton.Content, "Mettre à la Corbeille")
                && scanCaption.Visibility == Visibility.Collapsed && scanCaption.Text == "Mis à jour à l'instant"
                && AutomationProperties.GetHelpText(scan).StartsWith("Dernière analyse ", StringComparison.Ordinal),
                "French overview describes the recycling action and localizes the last scan tooltip");
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(AppData.Folder, "overview-fr-side-by-side.png"));
            overview.Width = 524;
            await Task.Delay(500);
            Check(summary.ActualWidth <= 485 && Grid.GetRow(cleanup) == 1,
                "At roughly 480 pixels the cards stack without the retired auto-empty warning");
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(AppData.Folder, "overview-fr-480.png"));
            overview.Width = 440;
            await Task.Delay(250);
            Check(Grid.GetRow((Grid)overview.FindName("ScanActions")) == 1,
                "Scan and its caption move below the drive selector when the toolbar narrows");
            overview.Width = double.NaN;
            await VerifyModeBarVisualsAsync(store, Check);
        }
        catch (Exception ex) { results.Add("FAIL " + ex); }
        File.WriteAllLines(Path.Combine(AppData.Folder, "overview-visual-probe.txt"), results);
        Environment.ExitCode = results.Any(r => r.StartsWith("FAIL")) ? 1 : 0;
        Close();
    }

    private async Task VerifyModeBarVisualsAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalTab = store.SelectedTab;
        var originalMode = store.Mode;
        var originalLanguage = Loc.CurrentLanguage;
        var originalAppearance = store.Settings.Appearance;
        var originalSize = AppWindow.Size;
        bool MarkerCovers(Button button)
        {
            if (ModeSelection.FindName("Marker") is not Border { Visibility: Visibility.Visible, Opacity: > 0.95 } marker)
                return false;
            var bounds = marker.TransformToVisual(button).TransformBounds(new(0, 0, marker.ActualWidth, marker.ActualHeight));
            return Math.Abs(bounds.X) < 1 && Math.Abs(bounds.Y) < 1
                && Math.Abs(bounds.Width - button.ActualWidth) < 1 && Math.Abs(bounds.Height - button.ActualHeight) < 1;
        }
        static IReadOnlyList<Windows.UI.Color> BrushColors(Brush? brush) => brush switch
        {
            SolidColorBrush solid => [solid.Color],
            LinearGradientBrush gradient => gradient.GradientStops.Select(stop => stop.Color).ToArray(),
            RadialGradientBrush radial => radial.GradientStops.Select(stop => stop.Color).ToArray(),
            _ => []
        };
        static double WorstContrast(Windows.UI.Color foreground, IReadOnlyList<Windows.UI.Color> backgrounds) =>
            backgrounds.Count == 0 ? 0 : backgrounds.Min(background => Contrast(foreground, background));
        try
        {
            Loc.SetLanguage("zh");
            store.SelectedTab = AppTab.Overview;
            if (store.Mode != CleanupMode.Careful && !store.TrySwitchMode(CleanupMode.Careful))
                throw new InvalidOperationException("Fixture could not return to Careful mode.");
            AppWindow.Resize(new(1040, 800));
            Theme.ThemeBrushes.ApplyAppearance("light", this);
            await Task.Delay(320);
            var overview = DetailHost.Children.OfType<OverviewView>().Single();
            var cleanup = (Border)overview.FindName("CleanupPanel");
            var cardWarning = (FontIcon)overview.FindName("PermanentWarning");
            var estimateLabel = (TextBlock)overview.FindName("TxtEstimateLabel");
            var estimate = (TextBlock)overview.FindName("TxtEstimate");
            var safeButton = (Controls.PurgeButton)overview.FindName("BtnCleanSafe");
            check(ModeSwitchWell.Visibility == Visibility.Visible && ModeSwitchWell.ActualHeight > 0
                && HeaderModeSwitchHost.Child is null && ReferenceEquals(overview.ModeSwitchHost.Child, ModeSwitchWell)
                && ModeSwitchWell.RequestedTheme == ElementTheme.Dark
                && Equals(ModeCarefulBtn.Content, "回收站")
                && Equals(ModeSafeBtn.Content, "永久删除")
                && AutomationProperties.GetName(ModeCarefulBtn) == "移入回收站（默认）"
                && AutomationProperties.GetName(ModeSafeBtn) == "永久删除（本次会话生效）"
                && AutomationProperties.GetHelpText(ModeCarefulBtn) == CleanupModeText.Description(CleanupMode.Careful)
                && AutomationProperties.GetHelpText(ModeSafeBtn) == CleanupModeText.Description(CleanupMode.Safe)
                && ToolTipService.GetToolTip(ModeSafeBtn) is string tip && tip.Contains("确认后不可恢复")
                && AutomationProperties.GetItemStatus(ModeCarefulBtn) == "已选中"
                && AutomationProperties.GetItemStatus(ModeSafeBtn) == "未选中"
                && FindProbeDescendant<FontIcon>(ModeCarefulBtn) is { Glyph: "\uE73E", FontSize: 11 }
                && FindProbeDescendant<FontIcon>(ModeSafeBtn) is null
                && ModeHintStrip.Visibility == Visibility.Collapsed && cardWarning.Visibility == Visibility.Collapsed
                && AutomationProperties.GetHelpText(safeButton) == CleanupModeText.Description(CleanupMode.Careful)
                && AutomationProperties.GetName(ModeSwitchWell) == "清理模式"
                && MarkerCovers(ModeCarefulBtn)
                && ModeCarefulBtn.IsEnabled && ModeSafeBtn.IsEnabled && ModeCarefulBtn.IsTabStop && ModeSafeBtn.IsTabStop
                && ModeCarefulBtn.Opacity == 1 && ModeSafeBtn.Opacity == 1,
                "Mode bar shows the default Careful segment with localized copy, accessible names, selection status and selection marker");
            foreach (var theme in new[] { "light", "dark" })
            {
                bool dark = theme == "dark";
                Theme.ThemeBrushes.ApplyAppearance(theme, this);
                await Task.Delay(260);
                var selectedInk = Theme.ThemeBrushes.Get("OverviewOnPanel", true).Color;
                var unselectedInk = Theme.ThemeBrushes.Get("OverviewModeUnselected", true).Color;
                var surfaces = BrushColors(cleanup.Background);
                var wellColors = surfaces
                    .SelectMany(surface => BrushColors(ModeSwitchWell.Background).Select(well => CompositeColor(well, surface)))
                    .Distinct().ToArray();
                var marker = ModeSelection.FindName("Marker") as Border;
                var selectedColors = BrushColors(marker?.Background)
                    .SelectMany(segment => wellColors.Select(well => CompositeColor(segment, well))).Distinct().ToArray();
                var reflection = ModeSelection.FindName("Reflection") as Border;
                var disabledForeground = Theme.ThemeBrushes.Get("SegmentDisabledForeground", true).Color;
                bool statesOk = true;
                string stateDetail = "";
                bool disabledOk = true;
                string disabledDetail = "";
                foreach (var button in new[] { ModeCarefulBtn, ModeSafeBtn })
                {
                    var expectedInk = ReferenceEquals(button, ModeCarefulBtn) ? selectedInk : unselectedInk;
                    foreach (var state in new[] { "Normal", "PointerOver", "Pressed" })
                    {
                        VisualStateManager.GoToState(button, state, false);
                        button.UpdateLayout();
                        var presenter = FindProbeDescendant<ContentPresenter>(button);
                        if (presenter is null || presenter.Opacity < 0.999 || button.Opacity < 0.999
                            || presenter.Foreground is not SolidColorBrush fg || fg.Color != expectedInk)
                        {
                            statesOk = false;
                            stateDetail = $"{button.Name}:{state}";
                            break;
                        }
                    }
                    VisualStateManager.GoToState(button, "Normal", false);
                    button.UpdateLayout();
                    if (!statesOk) break;
                }
                foreach (var button in new[] { ModeCarefulBtn, ModeSafeBtn })
                {
                    VisualStateManager.GoToState(button, "Disabled", false);
                    button.UpdateLayout();
                    var presenter = FindProbeDescendant<ContentPresenter>(button);
                    if (presenter is null || presenter.Opacity < 0.999 || button.Opacity < 0.999
                        || presenter.Foreground is not SolidColorBrush dfg || dfg.Color != disabledForeground
                            || WorstContrast(dfg.Color, wellColors) < 4.8
                            || WorstContrast(dfg.Color, selectedColors) < 4.8)
                    {
                        disabledOk = false;
                        disabledDetail = $"{button.Name}: fg={(presenter?.Foreground as SolidColorBrush)?.Color} opacity={presenter?.Opacity}";
                    }
                    VisualStateManager.GoToState(button, "Normal", false);
                    button.UpdateLayout();
                }
                check(statesOk && disabledOk && ModeSelection.UseSolidSegment
                    && ModeSwitchWell.Background is SolidColorBrush { Color.A: 18 }
                    && ModeSwitchWell.BorderBrush is SolidColorBrush { Color.A: 31 }
                    && ModeSwitchWell.BorderThickness.Equals(new Thickness(1))
                    && marker is { BorderThickness.Top: 0, Background: SolidColorBrush { Color.A: 255 } fill }
                    && fill.Color == Theme.ThemeBrushes.Get("OverviewModeSelected", true).Color
                    && ModeSelection.FindName("Transfer") is Microsoft.UI.Xaml.Shapes.Path { Fill: SolidColorBrush transfer }
                    && transfer.Color == fill.Color && reflection is { Opacity: 0 }
                    && ModeCarefulBtn.FontWeight.Weight == Microsoft.UI.Text.FontWeights.Medium.Weight
                    && WorstContrast(fill.Color, wellColors) >= 1.5
                    && WorstContrast(selectedInk, selectedColors) >= 4.8
                    && WorstContrast(unselectedInk, wellColors) >= 4.8
                    && WorstContrast(selectedInk, wellColors) >= 4.5
                    && WorstContrast(unselectedInk, selectedColors) >= 4.5,
                    $"{theme} the selected fill stands out and both labels keep contrast during transfer"
                    + (statesOk ? "" : $" ({stateDetail})") + (disabledOk ? "" : $" (disabled {disabledDetail})"));
                check(ModeHintStrip.Visibility == Visibility.Collapsed
                    && cardWarning.Visibility == Visibility.Collapsed && Equals(safeButton.Content, "移入回收站"),
                    $"{theme} the recycling button names its action and the warning appears only for permanent deletion");
                var buttonInk = Theme.ThemeBrushes.Get("OnActionSafe", dark).Color;
                check(new[] { "ActionSafe", "ActionSafeHover", "ActionSafePressed" }
                        .All(token => Contrast(buttonInk, Theme.ThemeBrushes.Get(token, dark).Color) >= 9),
                    $"{theme} Careful mode mint action keeps at least 9:1 text contrast");
                check(store.TrySwitchMode(CleanupMode.Safe), "Fixture can switch to Safe mode for visual checks");
                await Task.Delay(650);
                var amberText = Theme.ThemeBrushes.Get("OverviewPanelWarning", dark).Color;
                var safeText = Theme.ThemeBrushes.Get("StatusSafeText", dark).Color;
                bool safeHintOk = ModeHintStrip.Visibility == Visibility.Collapsed
                    && cardWarning.Visibility == Visibility.Visible
                    && cardWarning.Foreground is SolidColorBrush safeFg && safeFg.Color == amberText
                    && WorstContrast(safeFg.Color, BrushColors(cleanup.Background)) >= 4.5 && safeFg.Color != safeText
                    && Equals(ToolTipService.GetToolTip(cardWarning), "仅永久删除白名单缓存，无法恢复")
                    && Equals(ToolTipService.GetToolTip(safeButton), CleanupModeText.Description(CleanupMode.Safe))
                    && AutomationProperties.GetHelpText(safeButton) == CleanupModeText.Description(CleanupMode.Safe)
                    && FindProbeDescendant<FontIcon>(ModeSafeBtn) is { Glyph: "\uE73E", Foreground: SolidColorBrush checkInk }
                    && checkInk.Color == Theme.ThemeBrushes.FromHex(0xFFE09C)
                    && WorstContrast(checkInk.Color, selectedColors) >= 4.5
                    && FindProbeDescendant<FontIcon>(ModeCarefulBtn) is null
                    && MarkerCovers(ModeSafeBtn)
                    && AutomationProperties.GetItemStatus(ModeSafeBtn) == "已选中"
                    && AutomationProperties.GetItemStatus(ModeCarefulBtn) == "未选中";
                check(safeHintOk,
                    $"{theme} Safe mode shows an amber warning with irreversible-deletion tooltips on the cleanup card"
                    + (safeHintOk ? "" : $" [fg={(cardWarning.Foreground as SolidColorBrush)?.Color};amber={amberText};marker={MarkerCovers(ModeSafeBtn)}]"));
                safeButton.TestSetState(false, false);
                var warningBg = Theme.ThemeBrushes.Get("ActionWarning", dark).Color;
                var warningFg = Theme.ThemeBrushes.Get("OnActionWarning", dark).Color;
                check(safeButton.Role == Controls.ButtonRole.Warning
                    && safeButton.Background is SolidColorBrush actionBg && actionBg.Color == warningBg
                    && safeButton.Foreground is SolidColorBrush actionFg && actionFg.Color == warningFg
                    && Contrast(actionBg.Color, actionFg.Color) >= 4.5,
                    $"{theme} Safe mode overview action uses the amber warning role");
                foreach (var (hover, pressed, token) in new[]
                {
                    (true, false, "ActionWarningHover"), (true, true, "ActionWarningPressed")
                })
                {
                    safeButton.TestSetState(hover, pressed);
                    var expected = Theme.ThemeBrushes.Get(token, dark).Color;
                    check(safeButton.Background is SolidColorBrush stateBg && stateBg.Color == expected
                        && safeButton.Foreground is SolidColorBrush stateFg
                        && Contrast(stateBg.Color, stateFg.Color) >= 4.5,
                        $"{theme} Safe mode overview action keeps readable contrast in {token}");
                }
                safeButton.TestSetState(false, false);
                store.SelectedTab = AppTab.AppCaches;
                await Task.Delay(260);
                var subpageCacheView = DetailHost.Children.OfType<AppCachesView>().Single();
                var subpageModeCombo = subpageCacheView.FindName("ModeCombo") as ComboBox;
                var expectedComboAmber = Theme.ThemeBrushes.Get("StatusCheckText", dark).Color;
                bool subpageComboOk = subpageModeCombo is { SelectedIndex: 1, Height: 32 }
                    && subpageModeCombo.Visibility == Visibility.Visible && subpageModeCombo.ActualWidth > 0
                    && subpageModeCombo.Foreground is SolidColorBrush comboFg && comboFg.Color == expectedComboAmber
                    && subpageModeCombo.BorderBrush is SolidColorBrush comboEdge && comboEdge.Color == expectedComboAmber
                    && ToolTipService.GetToolTip(subpageModeCombo) is string comboTip
                    && comboTip == CleanupModeText.Description(CleanupMode.Safe);
                check(HeaderModeSwitchHost.Child is null && overview.ModeSwitchHost.Child is null
                    && ModeHintStrip.Visibility == Visibility.Visible && ModeHintStrip.Background is null
                    && ModeHintIcon.Glyph == "\uE7BA" && TxtModeHint.Text == CleanupModeText.InlineDescription(CleanupMode.Safe)
                    && TxtModeHint.Foreground is SolidColorBrush subpageFg
                    && subpageFg.Color == Theme.ThemeBrushes.Get("StatusCheckText", dark).Color
                    && Contrast(subpageFg.Color, Theme.ThemeBrushes.Get("SurfaceBase", dark).Color) >= 4.5
                    && subpageComboOk,
                    $"{theme} cleanup subpages show the selected permanent mode in the compact amber delete-mode ComboBox with warning");
                store.SelectedTab = AppTab.Overview;
                check(store.TrySwitchMode(CleanupMode.Careful), "Fixture returns to Careful mode after visual checks");
                await Task.Delay(650);
            }

            bool layoutPassed = true;
            string layoutFailure = "";
            double scale = RootGrid.XamlRoot.RasterizationScale;
            static Windows.Foundation.Rect BoundsIn(FrameworkElement element, FrameworkElement parent) => element.TransformToVisual(parent)
                .TransformBounds(new(0, 0, element.ActualWidth, element.ActualHeight));
            foreach (int width in new[] { 1040, 860 })
            {
                AppWindow.Resize(new((int)Math.Ceiling(width * scale), (int)Math.Ceiling(720 * scale)));
                await Task.Delay(280);
                foreach (var language in new[] { "zh", "en", "fr" })
                {
                    Loc.SetLanguage(language);
                    foreach (var mode in new[] { CleanupMode.Careful, CleanupMode.Safe })
                    {
                        if (store.Mode != mode && !store.TrySwitchMode(mode))
                        {
                            layoutPassed = false;
                            layoutFailure = $"{width}/{language}/{mode}: switch";
                            break;
                        }
                        await Task.Delay(140);
                        var careful = BoundsIn(ModeCarefulBtn, cleanup);
                        var safe = BoundsIn(ModeSafeBtn, cleanup);
                        var title = BoundsIn(TxtOverviewTitle, ContentHeader);
                        var well = BoundsIn(ModeSwitchWell, cleanup);
                        var amount = BoundsIn(estimate, cleanup);
                        var action = BoundsIn(safeButton, cleanup);
                        bool fits = ModeSwitchWell.Visibility == Visibility.Visible && TxtOverviewTitle.Visibility == Visibility.Visible
                            && TxtOverviewTitle.Text == TxtNavOverview.Text && title.Width > 0
                            && HeaderModeSwitchHost.Child is null && ReferenceEquals(overview.ModeSwitchHost.Child, ModeSwitchWell)
                            && ModeHintStrip.Visibility == Visibility.Collapsed && Math.Abs(ContentHeader.ActualHeight - 44) < 1
                            && ModeCarefulBtn.ActualWidth >= ModeCarefulBtn.DesiredSize.Width - 1
                            && ModeSafeBtn.ActualWidth >= ModeSafeBtn.DesiredSize.Width - 1
                            && ModeCarefulBtn.FontSize == 13 && ModeSafeBtn.FontSize == 13
                            && Math.Abs(careful.Width - safe.Width) < 1 && Math.Abs(careful.Right - safe.Left) < 1
                            && Math.Abs(careful.Left - well.Left - 3) < 1 && Math.Abs(well.Right - safe.Right - 3) < 1
                            && Math.Abs(well.X - amount.X) < 1 && Math.Abs(well.X - BoundsIn(estimateLabel, cleanup).X) < 1
                            && Math.Abs(well.Top - amount.Bottom - 5) < 1 && Math.Abs(action.Top - well.Bottom - 10) < 1
                            && Math.Abs(cleanup.ActualHeight - action.Bottom - cleanup.Padding.Bottom - cleanup.BorderThickness.Bottom) < 1
                            && well.Width > 0 && Math.Abs(well.Left - action.Left) < 1 && Math.Abs(well.Right - action.Right) < 1
                            && Math.Abs(well.Height - 30) < 1
                            && (mode == CleanupMode.Safe
                                ? cardWarning.Visibility == Visibility.Visible && BoundsIn(cardWarning, cleanup).Right <= action.Right + 1
                                : cardWarning.Visibility == Visibility.Collapsed);
                        if (!fits)
                        {
                            layoutPassed = false;
                            layoutFailure = $"{width}/{language}/{mode}";
                            break;
                        }
                    }
                    if (!layoutPassed) break;
                }
                if (!layoutPassed) break;
            }
            check(layoutPassed,
                "The 30px card switch has two equal halves and aligns with the action in zh/en/fr"
                + (layoutPassed ? "" : $" ({layoutFailure})"));
            Loc.SetLanguage("zh");

            var palette = new Theme.ThemeBrushes.HighContrastPalette(
                Window: Windows.UI.Color.FromArgb(255, 255, 255, 255),
                WindowText: Windows.UI.Color.FromArgb(255, 0, 0, 0),
                Highlight: Windows.UI.Color.FromArgb(255, 0, 0, 192),
                HighlightText: Windows.UI.Color.FromArgb(255, 255, 255, 255),
                GrayText: Windows.UI.Color.FromArgb(255, 96, 96, 96));
            Theme.ThemeBrushes.TestHighContrastOverride = true;
            Theme.ThemeBrushes.TestHighContrastPaletteOverride = palette;
            Controls.LiquidMotion.TestNotifySettingsChanged();
            if (store.Mode != CleanupMode.Safe && !store.TrySwitchMode(CleanupMode.Safe))
                throw new InvalidOperationException("Fixture could not enter Safe mode for high-contrast checks.");
            await Task.Delay(220);
            ResourceDictionary? highContrastColors = null;
            try
            {
                var colors = new ResourceDictionary { Source = new Uri("ms-appx:///Theme/Colors.xaml") };
                if (colors.ThemeDictionaries.TryGetValue("HighContrast", out var hcRaw))
                    highContrastColors = hcRaw as ResourceDictionary;
            }
            catch { }
            bool highContrastTokens = highContrastColors is not null
                && highContrastColors.ContainsKey("GlassWell") && highContrastColors.ContainsKey("GlassSegment")
                && highContrastColors.ContainsKey("TextPrimary") && highContrastColors.ContainsKey("StatusCheckFill")
                && highContrastColors.ContainsKey("StatusCheckText") && highContrastColors.ContainsKey("ActionWarning")
                && highContrastColors.ContainsKey("OnActionWarning") && highContrastColors.ContainsKey("OverviewPanelWarning")
                && highContrastColors.ContainsKey("OverviewModeWarningCheck")
                && highContrastColors.ContainsKey("SegmentDisabledForeground")
                && highContrastColors["GlassWell"] is SolidColorBrush
                && highContrastColors["GlassSegment"] is SolidColorBrush
                && highContrastColors["TextPrimary"] is SolidColorBrush
                && highContrastColors["SegmentDisabledForeground"] is SolidColorBrush;
            bool hcDisabledOpacity = true;
            foreach (var button in new[] { ModeCarefulBtn, ModeSafeBtn })
            {
                VisualStateManager.GoToState(button, "Disabled", false);
                button.UpdateLayout();
                var presenter = FindProbeDescendant<ContentPresenter>(button);
                hcDisabledOpacity &= presenter is not null && presenter.Opacity >= 0.999 && button.Opacity >= 0.999;
                VisualStateManager.GoToState(button, "Normal", false);
                button.UpdateLayout();
            }
            check(ModeCarefulBtn.Foreground is SolidColorBrush hcCareful && hcCareful.Color == palette.WindowText
                && ModeSafeBtn.Foreground is SolidColorBrush hcSafe && hcSafe.Color == palette.WindowText
                && !ModeSelection.UseSolidSegment && ModeHintStrip.Visibility == Visibility.Collapsed
                && cardWarning.Foreground is SolidColorBrush hcHintFg && hcHintFg.Color == palette.WindowText
                && Contrast(palette.WindowText, palette.Window) >= 4.5
                && Theme.ThemeBrushes.Get("TextPrimary").Color == palette.WindowText
                && Theme.ThemeBrushes.Get("SegmentDisabledForeground").Color == palette.WindowText
                && Contrast(Theme.ThemeBrushes.Get("SegmentDisabledForeground").Color, palette.Window) >= 4.5
                && Theme.ThemeBrushes.Get("StatusCheckFill").Color == palette.Window
                && Theme.ThemeBrushes.Get("StatusCheckText").Color == palette.WindowText
                && highContrastTokens && hcDisabledOpacity
                && ModeCarefulBtn.Opacity == 1 && ModeSafeBtn.Opacity == 1
                && AutomationProperties.GetItemStatus(ModeSafeBtn) == "已选中"
                && AutomationProperties.GetItemStatus(ModeCarefulBtn) == "未选中",
                "High-contrast mode bar follows paired system colors for segments, disabled state and hint with readable contrast");
        }
        finally
        {
            Theme.ThemeBrushes.TestHighContrastOverride = null;
            Theme.ThemeBrushes.TestHighContrastPaletteOverride = null;
            Controls.LiquidMotion.TestNotifySettingsChanged();
            if (store.Mode != originalMode && store.CanSwitchMode) store.TrySwitchMode(originalMode);
            store.SelectedTab = originalTab;
            AppWindow.Resize(originalSize);
            Theme.ThemeBrushes.ApplyAppearance(originalAppearance, this);
            Loc.SetLanguage(originalLanguage);
            await Task.Delay(220);
        }
    }

    private bool NavMarkerCovers(Button button)
    {
        if (NavSelection.FindName("Marker") is not Border { Visibility: Visibility.Visible, Opacity: > 0.95 } marker)
            return false;
        var bounds = marker.TransformToVisual(button).TransformBounds(new(0, 0, marker.ActualWidth, marker.ActualHeight));
        var expected = NavPillBounds(button);
        return Math.Abs(bounds.X) < 1 && Math.Abs(bounds.Y - expected.Y) < 1
            && Math.Abs(bounds.Width - expected.Width) < 1 && Math.Abs(bounds.Height - expected.Height) < 1;
    }

    private static Windows.Foundation.Rect NavPillBounds(Button button)
    {
        double height = Math.Min(34, button.ActualHeight);
        return new(0, (button.ActualHeight - height) / 2, button.ActualWidth, height);
    }

    private bool NavSidebarHighlights(Button button, TextBlock label)
    {
        if (!NavMarkerCovers(button) || label.Foreground is not SolidColorBrush ink) return false;
        return ((Border)NavSelection.FindName("Marker")).Background switch
        {
            LinearGradientBrush gradient => gradient.GradientStops.Count > 0
                && gradient.GradientStops.All(stop => stop.Color.A > 230 && Contrast(new(stop.Color), ink) >= 4.5),
            SolidColorBrush fill => fill.Color.A > 230 && Contrast(fill, ink) >= 4.5,
            _ => false
        };
    }

    private static Windows.UI.Color CompositeColor(Windows.UI.Color top, Windows.UI.Color bottom)
    {
        double alpha = top.A / 255.0;
        byte Channel(byte upper, byte lower) => (byte)Math.Round(upper * alpha + lower * (1 - alpha));
        return Windows.UI.Color.FromArgb(255, Channel(top.R, bottom.R), Channel(top.G, bottom.G), Channel(top.B, bottom.B));
    }

    private bool SidebarSelectionContrast(Button button, TextBlock label, string theme, bool hover, bool pressed,
        out double worst, out string detail)
    {
        worst = 0;
        detail = "";
        if (NavSelection.FindName("Marker") is not Border marker
            || NavSelection.FindName("Reflection") is not Border reflection
            || label.Foreground is not SolidColorBrush ink
            || reflection.Background is not RadialGradientBrush radial
            || radial.GradientStops.Count == 0)
        {
            detail = "missing lens or label brushes";
            return false;
        }
        string state = pressed ? "Pressed" : hover ? "PointerOver" : "Normal";
        VisualStateManager.GoToState(button, state, false);
        button.UpdateLayout();
        var presenter = FindProbeDescendant<ContentPresenter>(button);
        if (presenter is null)
        {
            detail = "missing content presenter";
            return false;
        }
        Windows.UI.Color[] stops = marker.Background switch
        {
            LinearGradientBrush gradient => gradient.GradientStops.Select(stop => stop.Color).ToArray(),
            SolidColorBrush solid => [solid.Color],
            _ => Array.Empty<Windows.UI.Color>()
        };
        if (stops.Length == 0)
        {
            detail = "missing lens background";
            return false;
        }
        var surface = PurgeWin.Theme.ThemeBrushes.Get("SurfaceCard", theme == "dark").Color;
        var reflectionColor = radial.GradientStops[0].Color;
        double reflectionAlpha = reflectionColor.A / 255.0 * Controls.LiquidSelection.PointerReflectionOpacity;
        var reflectionBrush = Windows.UI.Color.FromArgb((byte)Math.Round(reflectionAlpha * 255), 255, 255, 255);
        double textAlpha = presenter.Opacity;
        worst = double.MaxValue;
        foreach (var stop in stops)
        {
            var baseColor = stop.A < 255 ? CompositeColor(stop, surface) : stop;
            var reflected = CompositeColor(reflectionBrush, baseColor);
            var text = CompositeColor(Windows.UI.Color.FromArgb((byte)Math.Round(textAlpha * 255), ink.Color.R, ink.Color.G, ink.Color.B), reflected);
            worst = Math.Min(worst, Contrast(text, reflected));
        }
        detail = $"worst={worst:F2} opacity={textAlpha:F2} reflectionAlpha={reflectionAlpha:F3}";
        VisualStateManager.GoToState(button, "Normal", false);
        button.UpdateLayout();
        return worst >= 4.5;
    }

    private async Task VerifySidebarSelectionContrastAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalTab = store.SelectedTab;
        var originalAppearance = store.Settings.Appearance;
        try
        {
            foreach (var theme in new[] { "light", "dark" })
            {
                PurgeWin.Theme.ThemeBrushes.ApplyAppearance(theme, this);
                await Task.Delay(260);
                foreach (var (tab, button, label) in new[]
                {
                    (AppTab.Overview, NavOverview, TxtNavOverview),
                    (AppTab.DiskMap, NavDiskMap, TxtNavDiskMap),
                    (AppTab.Optimization, NavOptimization, TxtNavOptimization),
                    (AppTab.Settings, NavSettings, TxtNavSettings),
                    (AppTab.About, NavAbout, TxtNavAbout)
                })
                {
                    store.SelectedTab = tab;
                    var canvas = Theme.ThemeBrushes.Get("SidebarSurface", theme == "dark").Color;
                    check(label.Foreground is SolidColorBrush ink && Contrast(ink.Color, canvas) >= 4.5
                        && AutomationProperties.GetItemStatus(button) == CleanupModeText.SelectionStatus(true),
                        $"{theme} {button.Name} is readable and announced as selected from the first frame");
                    await Task.Delay(440);
                    bool passed = true;
                    string detail = "";
                    foreach (var (state, hover, pressed) in new[]
                    {
                        ("normal", false, false), ("hover", true, false), ("pressed", true, true)
                    })
                    {
                        if (!SidebarSelectionContrast(button, label, theme, hover, pressed, out _, out var info))
                        {
                            passed = false;
                            detail = $"{state}: {info}";
                            break;
                        }
                    }
                    check(passed,
                        $"{theme} {button.Name} selected lens stays readable in normal, hover and pressed states" + (passed ? "" : $" ({detail})"));
                }
            }
        }
        finally
        {
            PurgeWin.Theme.ThemeBrushes.ApplyAppearance(originalAppearance, this);
            store.SelectedTab = originalTab;
            await Task.Delay(250);
        }
    }

    private async Task VerifyHighContrastAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalTab = store.SelectedTab;
        var originalAppearance = store.Settings.Appearance;
        var palette = new PurgeWin.Theme.ThemeBrushes.HighContrastPalette(
            Window: Windows.UI.Color.FromArgb(255, 255, 255, 255),
            WindowText: Windows.UI.Color.FromArgb(255, 0, 0, 0),
            Highlight: Windows.UI.Color.FromArgb(255, 0, 0, 192),
            HighlightText: Windows.UI.Color.FromArgb(255, 255, 255, 255),
            GrayText: Windows.UI.Color.FromArgb(255, 96, 96, 96));
        void CheckPair(Controls.PurgeButton button, bool hover, bool pressed,
            Windows.UI.Color background, Windows.UI.Color foreground, Windows.UI.Color border, string stateName)
        {
            button.TestSetState(hover, pressed);
            var transition = TransitionOf(button);
            bool matched = button.Background is SolidColorBrush bg && bg.Color == background
                && button.Foreground is SolidColorBrush fg && fg.Color == foreground
                && button.BorderBrush is SolidColorBrush edge && edge.Color == border
                && button.Opacity >= 0.95 && transition is null;
            check(matched && Contrast(foreground, background) >= 4.5,
                $"High contrast {button.Name} {stateName} uses paired system colors without a brush transition");
        }
        static Microsoft.UI.Xaml.BrushTransition? TransitionOf(Button button) =>
            VisualTreeHelper.GetChild(button, 0) is Border root ? root.BackgroundTransition : null;
        try
        {
            var system = PurgeWin.Theme.ThemeBrushes.HighContrastColors();
            PurgeWin.Theme.ThemeBrushes.ApplyAppearance("dark", this);
            store.SelectedTab = AppTab.AppCaches;
            await Task.Delay(300);
            BtnBannerDownload.TestSetState(false, false);
            PurgeWin.Theme.ThemeBrushes.TestHighContrastOverride = true;
            PurgeWin.Theme.ThemeBrushes.TestHighContrastPaletteOverride = palette;
            Controls.LiquidMotion.TestNotifySettingsChanged();
            await Task.Delay(120);
            check(BtnBannerDownload.Background is SolidColorBrush autoBg && autoBg.Color == palette.Highlight
                && BtnBannerDownload.Foreground is SolidColorBrush autoFg && autoFg.Color == palette.HighlightText
                && TransitionOf(BtnBannerDownload) is null,
                "Switching the Windows high-contrast scheme refreshes loaded buttons without interaction");

            var colors = new ResourceDictionary { Source = new Uri("ms-appx:///Theme/Colors.xaml") };
            var hcResources = colors.ThemeDictionaries.TryGetValue("HighContrast", out var raw)
                ? raw as ResourceDictionary : null;
            check(hcResources is not null && hcResources.ContainsKey("GlassNavigation") && hcResources.ContainsKey("GlassLabel"),
                "Sidebar defines high-contrast lens and label resources");
            if (hcResources?.ContainsKey("GlassNavigation") == true && hcResources["GlassNavigation"] is SolidColorBrush hcNav
                && hcResources.ContainsKey("GlassLabel") && hcResources["GlassLabel"] is SolidColorBrush hcLabel)
            {
                check(hcNav.Color == system.Highlight && hcLabel.Color == system.HighlightText
                    && Contrast(hcLabel.Color, hcNav.Color) >= 4.5,
                    "Sidebar high-contrast resources resolve to the paired highlight system colors");
            }

            var text = PurgeWin.Theme.ThemeBrushes.Get("TextPrimary");
            var surface = PurgeWin.Theme.ThemeBrushes.Get("SurfaceCard");
            var border = PurgeWin.Theme.ThemeBrushes.Get("BorderStrong");
            var action = PurgeWin.Theme.ThemeBrushes.Get("ActionPrimary");
            var onAction = PurgeWin.Theme.ThemeBrushes.Get("OnActionPrimary");
            check(PurgeWin.Theme.ThemeBrushes.IsHighContrast
                && text.Color == palette.WindowText && surface.Color == palette.Window
                && border.Color == palette.WindowText && action.Color == palette.Highlight
                && onAction.Color == palette.HighlightText
                && Contrast(text.Color, surface.Color) >= 4.5
                && Contrast(onAction.Color, action.Color) >= 4.5,
                "High-contrast palette lookups return paired system colors instead of light/dark values");

            var back = BtnBackToClean;
            back.Refresh();
            CheckPair(back, false, false, palette.Window, palette.WindowText, palette.WindowText, "back normal");
            CheckPair(back, true, false, palette.Highlight, palette.HighlightText, palette.HighlightText, "back hover");
            CheckPair(back, true, true, palette.WindowText, palette.Window, palette.WindowText, "back pressed");
            check(back.Foreground is SolidColorBrush backInk && backInk.Color == palette.Window
                && back.BorderThickness.Equals(new Thickness(1)),
                "High contrast back glyph follows its paired foreground");

            var primary = BtnBannerDownload;
            primary.Refresh();
            CheckPair(primary, false, false, palette.Highlight, palette.HighlightText, palette.HighlightText, "primary normal");
            CheckPair(primary, true, false, palette.HighlightText, palette.Highlight, palette.HighlightText, "primary hover");
            CheckPair(primary, true, true, palette.WindowText, palette.Window, palette.WindowText, "primary pressed");

            PurgeWin.Theme.ThemeBrushes.TestHighContrastOverride = null;
            PurgeWin.Theme.ThemeBrushes.TestHighContrastPaletteOverride = null;
            BtnBackToClean.TestSetState(false, false);
            BtnBannerDownload.TestSetState(false, false);
            await Task.Delay(120);
            check(TransitionOf(BtnBackToClean) is BrushTransition { } restored
                && restored.Duration == TimeSpan.FromMilliseconds(140),
                "Leaving high contrast restores the 140 ms button background transition");
        }
        finally
        {
            PurgeWin.Theme.ThemeBrushes.TestHighContrastOverride = null;
            PurgeWin.Theme.ThemeBrushes.TestHighContrastPaletteOverride = null;
            BtnBackToClean.TestSetState(false, false);
            BtnBannerDownload.TestSetState(false, false);
            PurgeWin.Theme.ThemeBrushes.ApplyAppearance(originalAppearance, this);
            store.SelectedTab = originalTab;
            await Task.Delay(250);
        }
    }

    private bool NavMarkerMatchesViewport(Button button, ScrollViewer scroll)
    {
        if (NavSelection.FindName("Marker") is not Border marker) return false;
        var target = button.TransformToVisual(NavSelection).TransformBounds(NavPillBounds(button));
        var viewport = scroll.TransformToVisual(NavSelection).TransformBounds(
            new Windows.Foundation.Rect(0, 0, scroll.ViewportWidth, scroll.ViewportHeight));
        double left = Math.Max(target.X, viewport.X), top = Math.Max(target.Y, viewport.Y);
        double right = Math.Min(target.X + target.Width, viewport.X + viewport.Width);
        double bottom = Math.Min(target.Y + target.Height, viewport.Y + viewport.Height);
        double expectedWidth = Math.Max(0, right - left), expectedHeight = Math.Max(0, bottom - top);
        if (expectedWidth <= 0.01 || expectedHeight <= 0.01)
            return marker.Visibility != Visibility.Visible
                || (marker.Clip is RectangleGeometry clip && (clip.Rect.Width <= 0.01 || clip.Rect.Height <= 0.01));
        if (marker.Visibility != Visibility.Visible || marker.Opacity < 0.95) return false;
        if (marker.RenderTransform is not CompositeTransform transform) return false;
        var local = marker.Clip is RectangleGeometry geometry
            ? geometry.Rect
            : new Windows.Foundation.Rect(0, 0, marker.Width, marker.Height);
        var visible = new Windows.Foundation.Rect(transform.TranslateX + local.X, transform.TranslateY + local.Y,
            local.Width, local.Height);
        return Math.Abs(visible.X - left) < 1 && Math.Abs(visible.Y - top) < 1
            && Math.Abs(visible.Width - expectedWidth) < 1 && Math.Abs(visible.Height - expectedHeight) < 1;
    }

    private bool NavMarkerVisibleWithinViewport(ScrollViewer scroll)
    {
        if (NavSelection.FindName("Marker") is not Border marker) return false;
        if (marker.Visibility != Visibility.Visible) return true;
        var viewport = scroll.TransformToVisual(NavSelection).TransformBounds(
            new Windows.Foundation.Rect(0, 0, scroll.ViewportWidth, scroll.ViewportHeight));
        if (marker.RenderTransform is not CompositeTransform transform) return false;
        var local = marker.Clip is RectangleGeometry geometry
            ? geometry.Rect
            : new Windows.Foundation.Rect(0, 0, marker.Width, marker.Height);
        var visible = new Windows.Foundation.Rect(
            transform.TranslateX + local.X * transform.ScaleX,
            transform.TranslateY + local.Y * transform.ScaleY,
            local.Width * transform.ScaleX,
            local.Height * transform.ScaleY);
        return visible.Width <= 0.01 || visible.Height <= 0.01
            || (visible.X >= viewport.X - 1 && visible.Y >= viewport.Y - 1
                && visible.X + visible.Width <= viewport.X + viewport.Width + 1
                && visible.Y + visible.Height <= viewport.Y + viewport.Height + 1);
    }

    private async Task VerifySidebarScrollAlignmentAsync(PurgeStore store, Grid sidebar, Action<bool, string> check)
    {
        var scroll = sidebar.Children.OfType<ScrollViewer>().Single();
        double originalHeight = scroll.Height;
        try
        {
            scroll.Height = 64;
            await Task.Delay(300);
            check(scroll.ScrollableHeight > 0, "Constrained sidebar exposes a scrollable navigation region");
            store.SelectedTab = AppTab.Optimization;
            await Task.Delay(480);
            scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
            await Task.Delay(380);
            check(scroll.VerticalOffset > 0 && NavMarkerMatchesViewport(NavOptimization, scroll),
                "Scrolling the sidebar keeps the selected lens aligned with its target");
            store.SelectedTab = AppTab.Overview;
            await Task.Delay(480);
            check(NavMarkerMatchesViewport(NavOverview, scroll),
                "Selecting an out-of-view entry hides its lens instead of drawing it over another row");
            scroll.ChangeView(null, scroll.ScrollableHeight * 0.4, null, true);
            await Task.Delay(380);
            check(NavMarkerMatchesViewport(NavOverview, scroll),
                "A partially visible selected entry is clipped to the sidebar viewport");
            scroll.ChangeView(null, 0, null, true);
            await Task.Delay(380);
            check(NavMarkerMatchesViewport(NavOverview, scroll),
                "Scrolling a selected entry back into view restores its full lens");

            store.SelectedTab = AppTab.About;
            check(!NavSelection.TestMoving && NavMarkerCovers(NavAbout),
                "Selection lands immediately in the bottom group");
            await Task.Delay(480);
            scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
            await Task.Delay(380);
            check(NavMarkerCovers(NavAbout), "About is highlighted outside the scroll region");
            scroll.ChangeView(null, 0, null, true);
            await Task.Delay(180);
            store.SelectedTab = AppTab.Overview;
            check(!NavSelection.TestMoving && NavMarkerCovers(NavOverview),
                "Selection lands immediately back in the top group");
            var contentTop = NavDiskMap.TransformToVisual((UIElement)scroll.Content).TransformPoint(default).Y;
            double partialOffset = Math.Clamp(contentTop + NavDiskMap.ActualHeight * 0.5 - scroll.ViewportHeight, 0, scroll.ScrollableHeight);
            scroll.ChangeView(null, partialOffset, null, true);
            await Task.Delay(200);
            var diskMapRect = NavDiskMap.TransformToVisual(NavSelection).TransformBounds(NavPillBounds(NavDiskMap));
            var viewport = scroll.TransformToVisual(NavSelection).TransformBounds(
                new Windows.Foundation.Rect(0, 0, scroll.ViewportWidth, scroll.ViewportHeight));
            bool partiallyVisible = diskMapRect.Y < viewport.Y + viewport.Height - 1
                && diskMapRect.Y + diskMapRect.Height > viewport.Y + 1
                && (diskMapRect.Y < viewport.Y || diskMapRect.Y + diskMapRect.Height > viewport.Y + viewport.Height);
            store.SelectedTab = AppTab.DiskMap;
            bool movingStarted = NavSelection.TestMoving;
            bool confined = true;
            for (int sample = 0; sample < 14; sample++)
            {
                await Task.Delay(25);
                if (sample == 3)
                    scroll.ChangeView(null, Math.Min(scroll.ScrollableHeight, partialOffset + 12), null, true);
                confined &= NavMarkerVisibleWithinViewport(scroll);
            }
            check(movingStarted && partiallyVisible && confined,
                "A sidebar lens moving for 360 ms stays clipped inside the viewport while the sidebar scrolls");
            await Task.Delay(420);
            check(NavMarkerMatchesViewport(NavDiskMap, scroll),
                "A mid-animation scroll retargets the lens onto the scrolled selected entry");

            // A pure position change (same size, no scroll event) still realigns.
            store.SelectedTab = AppTab.About;
            await Task.Delay(480);
            var originalMargin = NavAbout.Margin;
            try
            {
                check(NavMarkerCovers(NavAbout), "About stays highlighted before a pure layout move");
                NavAbout.Margin = new Thickness(originalMargin.Left, originalMargin.Top, originalMargin.Right, originalMargin.Bottom + 24);
                RootGrid.UpdateLayout();
                await Task.Delay(120);
                check(NavMarkerCovers(NavAbout), "The lens realigns when its target only changes position");
            }
            finally
            {
                NavAbout.Margin = originalMargin;
                RootGrid.UpdateLayout();
                await Task.Delay(180);
            }
        }
        finally
        {
            scroll.ChangeView(null, 0, null, true);
            scroll.Height = originalHeight;
            await Task.Delay(280);
        }
    }

    private static T? FindProbeDescendant<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent is null) return null;
        if (parent is T match) return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindProbeDescendant<T>(VisualTreeHelper.GetChild(parent, i)) is { } found) return found;
        return null;
    }

    private static T? FindNamedProbeDescendant<T>(DependencyObject? parent, string name) where T : FrameworkElement
    {
        if (parent is null) return null;
        if (parent is T match && match.Name == name) return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindNamedProbeDescendant<T>(VisualTreeHelper.GetChild(parent, i), name) is { } found) return found;
        return null;
    }

    private static IEnumerable<T> ProbeDescendants<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent is null) yield break;
        if (parent is T match) yield return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var child in ProbeDescendants<T>(VisualTreeHelper.GetChild(parent, i))) yield return child;
    }

    private async Task VerifyNavigationChromeAsync(PurgeStore store, Grid sidebar, Action<bool, string> check)
    {
        var originalTab = store.SelectedTab;
        var originalLanguage = Loc.CurrentLanguage;
        var originalAppearance = store.Settings.Appearance;
        var originalSize = AppWindow.Size;
        try
        {
            Loc.SetLanguage("zh");
            store.SelectedTab = AppTab.Overview;
            await Task.Delay(450);
            var primary = ((StackPanel)NavOverview.Parent).Children.OfType<Button>().ToArray();
            var footer = ((StackPanel)NavSettings.Parent).Children.OfType<Button>().ToArray();
            check(Math.Abs(sidebar.ActualWidth - 200) < 1
                && primary.SequenceEqual(new[] { NavOverview, NavDiskMap, NavOptimization })
                && footer.SequenceEqual(new[] { NavTrash, NavSettings, NavAbout })
                && TxtNavOverview.Text == "清理" && TxtNavDiskMap.Text == "磁盘地图" && TxtNavOptimization.Text == "优化与启动"
                && TxtNavTrash.Text == "回收站" && TxtNavSettings.Text == "设置" && TxtNavAbout.Text == "关于"
                && sidebar.FindName("NavFooterDivider") is Microsoft.UI.Xaml.Shapes.Rectangle
                && sidebar.FindName("NavMore") is null && sidebar.FindName("MoreMenu") is null
                && sidebar.FindName("TxtSecClean") is null && sidebar.FindName("TxtSecReview") is null
                && sidebar.FindName("BtnOpenRecycleBin") is null && sidebar.FindName("BtnThemeToggle") is null
                && sidebar.FindName("BtnLangToggle") is null,
                "Sidebar keeps Clean, Disk Map and Optimization above Recycle Bin, Settings and About without More or old quick controls");
            bool entriesAccessible = true;
            foreach (var (button, label) in new (Button, TextBlock)[]
            {
                (NavOverview, TxtNavOverview), (NavDiskMap, TxtNavDiskMap), (NavOptimization, TxtNavOptimization),
                (NavTrash, TxtNavTrash), (NavSettings, TxtNavSettings), (NavAbout, TxtNavAbout)
            })
                entriesAccessible &= button.IsTabStop && AutomationProperties.GetName(button) == label.Text
                    && button.Focus(FocusState.Programmatic) && button.FocusState == FocusState.Programmatic;
            check(entriesAccessible,
                "All six sidebar entries are keyboard-focusable with localized accessible names");
            check(primary.Concat(footer.Skip(1)).All(button =>
                    AutomationProperties.GetItemStatus(button) == CleanupModeText.SelectionStatus(button == NavOverview)),
                "All five sidebar pages expose their selected state");
            var footerInk = Theme.ThemeBrushes.Get(RootGrid, "SidebarFooterInk").Color;
            var mainInk = Theme.ThemeBrushes.Get(RootGrid, "OverviewMuted").Color;
            var sidebarSurface = Theme.ThemeBrushes.Get(RootGrid, "SidebarSurface").Color;
            _hoveredFooterNav = null;
            UpdateFooterNavInk();
            check(new[] { TxtNavTrash, TxtNavSettings, TxtNavAbout }.All(label =>
                    label.Foreground is SolidColorBrush ink && ink.Color == footerInk)
                && TxtNavDiskMap.Foreground is SolidColorBrush primaryInk && primaryInk.Color == mainInk
                && Contrast(footerInk, sidebarSurface) >= 4.5 && Contrast(footerInk, sidebarSurface) <= Contrast(mainInk, sidebarSurface),
                "Footer labels use quieter ink while retaining readable contrast");
            OnFooterNavPointerEntered(NavSettings, null!);
            check(TxtNavSettings.Foreground is SolidColorBrush hoverInk
                && hoverInk.Color == Theme.ThemeBrushes.Get(RootGrid, "OverviewInk").Color,
                "Hover restores the primary ink on a footer entry");
            OnFooterNavPointerExited(NavSettings, null!);
            var sidebarLabels = new (Button Button, TextBlock Label, string Zh, string En, string Fr)[]
            {
                (NavOverview, TxtNavOverview, "清理", "Clean", "Nettoyer"),
                (NavDiskMap, TxtNavDiskMap, "磁盘地图", "Disk Map", "Carte du disque"),
                (NavOptimization, TxtNavOptimization, "优化与启动", "Optimization & Startup", "Optimisation"),
                (NavTrash, TxtNavTrash, "回收站", "Recycle Bin", "Corbeille"),
                (NavSettings, TxtNavSettings, "设置", "Settings", "Réglages"),
                (NavAbout, TxtNavAbout, "关于", "About", "À propos")
            };
            bool sidebarFit = true;
            string sidebarFitFailure = "";
            foreach (int width in new[] { 1040, 860 })
            {
                AppWindow.Resize(new(width, 720));
                await Task.Delay(320);
                foreach (string code in new[] { "zh", "en", "fr" })
                {
                    Loc.SetLanguage(code);
                    await Task.Delay(130);
                    foreach (var (button, label, zh, en, fr) in sidebarLabels)
                    {
                        string expected = code switch { "zh" => zh, "en" => en, _ => fr };
                        var bounds = button.TransformToVisual(sidebar)
                            .TransformBounds(new(0, 0, button.ActualWidth, button.ActualHeight));
                        var icon = (FrameworkElement)((Grid)button.Content).Children[0];
                        double iconX = icon.TransformToVisual(button).TransformPoint(default).X;
                        double labelX = label.TransformToVisual(button).TransformPoint(default).X;
                        var singleLine = MeasureText(label, double.PositiveInfinity, TextWrapping.NoWrap);
                        var activeWidth = MeasureText(label, double.PositiveInfinity, TextWrapping.NoWrap,
                            Microsoft.UI.Text.FontWeights.SemiBold).Width;
                        bool fits = button.Visibility == Visibility.Visible && button.IsEnabled
                            && label.Text == expected && label.FontSize == 13 && label.TextTrimming == TextTrimming.None
                            && label.FontWeight.Weight == (button == NavOverview
                                ? Microsoft.UI.Text.FontWeights.SemiBold.Weight : Microsoft.UI.Text.FontWeights.Normal.Weight)
                            && label.ActualWidth >= Math.Max(singleLine.Width, activeWidth) - 1
                            && Math.Abs(label.ActualHeight - singleLine.Height) < 1
                            && Math.Abs(bounds.Left - 12) < 1 && Math.Abs(sidebar.ActualWidth - bounds.Right - 12) < 1
                            && Math.Abs(iconX - 12) < 1 && Math.Abs(labelX - iconX - icon.ActualWidth - 10) < 1;
                        if (!fits)
                        {
                            sidebarFit = false;
                            sidebarFitFailure = $"{button.Name}/{code}/{width}";
                            break;
                        }
                    }
                    if (!sidebarFit) break;
                }
                if (!sidebarFit) break;
            }
            AppWindow.Resize(originalSize);
            Loc.SetLanguage("zh");
            await Task.Delay(250);
            check(sidebarFit,
                "The six 13px sidebar labels stay on one line with 12px insets and a 10px icon gap in zh/en/fr"
                + (sidebarFit ? "" : $" ({sidebarFitFailure})"));
            var cleanGlyph = (Microsoft.UI.Xaml.Shapes.Path)((Grid)NavOverview.Content).Children[0];
            check(cleanGlyph.Stroke is SolidColorBrush selectedIcon
                && selectedIcon.Color == Theme.ThemeBrushes.Get(RootGrid, "SidebarSelectedGlyph").Color
                && TxtNavOverview.Foreground is SolidColorBrush selectedText && selectedText.Color != selectedIcon.Color,
                "The selected sidebar icon uses a softer ink than the label in light mode");
            check(TrashMenu.Items.Count == 5
                && TrashMenu.Items[0] == TrashScopeLabel && !TrashScopeLabel.IsEnabled
                && TrashMenu.Items[1] == OpenTrashItem && OpenTrashItem.Text == "在 Windows 中打开"
                && TrashMenu.Items[2] == RestoreTrashItem && RestoreTrashItem.Text == "恢复项目…"
                && TrashMenu.Items[3] == TrashMenuDivider
                && TrashMenu.Items[4] == EmptyTrashItem && EmptyTrashItem.Text == "清空回收站…"
                && !TrashMenu.Items.OfType<ToggleMenuFlyoutItem>().Any()
                && !TrashMenu.Items.OfType<MenuFlyoutSubItem>().Any()
                && TrashMenu.MenuFlyoutPresenterStyle is not null && OpenTrashItem.Style is not null
                && RestoreTrashItem.Style is not null && TrashScopeLabel.Style is not null
                && EmptyTrashItem.Style is not null && TrashMenuDivider.Style is not null
                && !TrashMenu.AreOpenCloseAnimationsEnabled && NavTrash.Flyout == TrashMenu,
                "Recycle Bin entry opens a flat menu with scope, open, restore, a divider and destructive empty last");
            check(NavSidebarHighlights(NavOverview, TxtNavOverview) && CleanSubpageBar.Visibility == Visibility.Collapsed,
                "Clean uses the centered 34px sidebar highlight while its row keeps its original height");
            check(NavSelection.FindName("Marker") is Border { CornerRadius.TopLeft: 10, Height: 34 }
                && NavTrash.CornerRadius.TopLeft == 10,
                "The navigation highlight and active Recycle Bin share 10px corners");
            double trashChevronRight = NavTrashChevron.TransformToVisual(NavTrash)
                .TransformPoint(new(NavTrashChevron.ActualWidth, 0)).X;
            check(NavTrashChevron.Margin.Right == 8 && Math.Abs(NavTrash.ActualWidth - trashChevronRight - NavTrash.Padding.Left) < 1,
                "The upward Recycle Bin chevron and leading icon have symmetric 12px insets");

            async Task<MenuFlyoutPresenter?> OpenTrashMenuAsync()
            {
                MenuFlyoutPresenter? presenter = null;
                for (int i = 0; i < 60 && presenter is null; i++)
                {
                    await Task.Delay(50);
                    presenter = VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
                        .Select(popup => FindProbeDescendant<MenuFlyoutPresenter>(popup.Child))
                        .FirstOrDefault(found => found is not null);
                }
                return presenter;
            }
            TrashScopeLabel.Text = "stale";
            TrashMenu.ShowAt(NavTrash);
            var firstPresenter = await OpenTrashMenuAsync();
            bool firstRefresh = TrashScopeLabel.Text == "回收站 · " + store.ScopeTitle;
            check(firstPresenter is not null && firstPresenter.ActualWidth >= NavTrash.ActualWidth - 1
                && AutomationProperties.GetItemStatus(NavTrash) == "已展开"
                && NavTrash.Background is SolidColorBrush trashFill
                && FindNamedProbeDescendant<Border>(NavTrash, "SidebarSelectionPill") is { ActualHeight: 34 }
                && trashFill.Color == Theme.ThemeBrushes.Get(RootGrid, "GlassNavigation").Color,
                "Recycle Bin menu matches its trigger width and keeps the expanded entry highlighted");
            TrashMenu.Hide();
            await Task.Delay(250);
            TrashScopeLabel.Text = "stale again";
            TrashMenu.ShowAt(NavTrash);
            var secondPresenter = await OpenTrashMenuAsync();
            bool secondRefresh = TrashScopeLabel.Text == "回收站 · " + store.ScopeTitle;
            TrashMenu.Hide();
            await Task.Delay(250);
            check(firstPresenter is not null && secondPresenter is not null && firstRefresh && secondRefresh
                && AutomationProperties.GetItemStatus(NavTrash) == "已收起",
                "Recycle Bin menu refreshes the current scope on every open and resets after close");

            store.SelectedTab = AppTab.Overview;
            await Task.Delay(250);
            var optimizationPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(NavOptimization);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)optimizationPeer.GetPattern(
                Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            await Task.Delay(500);
            check(store.SelectedTab == AppTab.Optimization && DetailHost.Children.OfType<OptimizationView>().Any()
                && NavSidebarHighlights(NavOptimization, TxtNavOptimization) && !NavSidebarHighlights(NavOverview, TxtNavOverview)
                && CleanSubpageBar.Visibility == Visibility.Collapsed && TxtOverviewTitle.Visibility == Visibility.Collapsed
                && ContentHeader.Visibility == Visibility.Collapsed && HeaderModeSwitchHost.Visibility == Visibility.Collapsed
                && ModeHintStrip.Visibility == Visibility.Collapsed,
                "Optimization & Startup is a direct sidebar entry that opens its page and highlights itself without cleanup chrome");
            store.SelectedTab = AppTab.About;
            await Task.Delay(500);
            check(NavSidebarHighlights(NavAbout, TxtNavAbout) && CleanSubpageBar.Visibility == Visibility.Collapsed,
                "About highlights its own bottom sidebar entry");

            foreach (var (tab, category) in new[]
            {
                (AppTab.AppCaches, "应用缓存"),
                (AppTab.DevTools, "开发工具"),
                (AppTab.LargeFiles, "大文件"),
                (AppTab.OneDrive, "OneDrive"),
                (AppTab.Uninstaller, "应用卸载")
            })
            {
                store.SelectedTab = tab;
                await Task.Delay(450);
                var view = (FrameworkElement)DetailHost.Children.Single();
                bool viewMatches = tab switch
                {
                    AppTab.AppCaches => view is AppCachesView,
                    AppTab.DevTools => view is DevToolsView,
                    AppTab.LargeFiles => view is LargeFilesView,
                    AppTab.OneDrive => view is OneDriveView,
                    _ => view is UninstallerView
                };
                var subpageModeCombo = view.FindName("ModeCombo") as ComboBox;
                bool largeHeaderActionsHosted = tab is not (AppTab.LargeFiles or AppTab.OneDrive or AppTab.Uninstaller) || SubpageHeaderActionHost.Child is not null;
                check(viewMatches && CleanSubpageBar.Visibility == Visibility.Visible
                    && TxtOverviewTitle.Visibility == Visibility.Collapsed
                    && HeaderModeSwitchHost.Child is null
                    && subpageModeCombo is not null && subpageModeCombo.ActualWidth > 0 && subpageModeCombo.Height == 32
                    && subpageModeCombo.SelectedIndex == (store.Mode == CleanupMode.Safe ? 1 : 0)
                    && largeHeaderActionsHosted
                    && ModeHintStrip.Visibility == (store.Mode == CleanupMode.Safe ? Visibility.Visible : Visibility.Collapsed)
                    && ContentHeader.ActualHeight <= (store.Mode == CleanupMode.Safe ? 72 : 45)
                    && TxtSubpageCategory.Text == category
                    && AutomationProperties.GetName(BtnBackToClean) == "返回清理"
                    && ToolTipService.GetToolTip(BtnBackToClean) is string backTip && backTip == "返回清理"
                    && NavSidebarHighlights(NavOverview, TxtNavOverview),
                    $"{tab} shows its inline back button, single title and per-page delete-mode ComboBox on the Clean header");
                var titleBounds = TxtSubpageCategory.TransformToVisual(ContentHeader)
                    .TransformBounds(new Windows.Foundation.Rect(0, 0, TxtSubpageCategory.ActualWidth, TxtSubpageCategory.ActualHeight));
                check(titleBounds.Height > 0 && titleBounds.Width > 0 && titleBounds.Right <= ContentHeader.ActualWidth - 4,
                    $"{tab} keeps the back title inside the Clean header row");
            }

            store.SelectedTab = AppTab.DiskMap;
            await Task.Delay(500);
            check(NavSidebarHighlights(NavDiskMap, TxtNavDiskMap) && !NavSidebarHighlights(NavOverview, TxtNavOverview)
                && CleanSubpageBar.Visibility == Visibility.Collapsed,
                "Disk Map highlights its own primary entry");
            store.SelectedTab = AppTab.Settings;
            await Task.Delay(500);
            check(NavSidebarHighlights(NavSettings, TxtNavSettings) && CleanSubpageBar.Visibility == Visibility.Collapsed
                && ContentHeader.Visibility == Visibility.Collapsed && HeaderModeSwitchHost.Visibility == Visibility.Collapsed,
                "Settings highlights its own bottom sidebar entry without cleanup chrome");
            await VerifySidebarScrollAlignmentAsync(store, sidebar, check);

            store.SelectedTab = AppTab.AppCaches;
            await Task.Delay(500);
            foreach (var (language, back, category) in new[]
            {
                ("en", "Back to Clean", "App Caches"),
                ("fr", "Retour au nettoyage", "Caches d'applications"),
                ("zh", "返回清理", "应用缓存")
            })
            {
                Loc.SetLanguage(language);
                await Task.Delay(180);
                check(CleanSubpageBar.Visibility == Visibility.Visible
                    && TxtSubpageCategory.Text == category
                    && AutomationProperties.GetName(BtnBackToClean) == back
                    && ToolTipService.GetToolTip(BtnBackToClean) is string backTip && backTip == back,
                    $"Subpage back bar follows {language} in real time");
            }
            Loc.SetLanguage("zh");
            await Task.Delay(180);
            static Windows.Foundation.Size MeasureText(TextBlock source, double width, TextWrapping wrap,
                Windows.UI.Text.FontWeight? weight = null)
            {
                var measure = new TextBlock
                {
                    Text = source.Text, FontFamily = source.FontFamily, FontSize = source.FontSize,
                    FontWeight = weight ?? source.FontWeight, FontStyle = source.FontStyle, CharacterSpacing = source.CharacterSpacing,
                    TextWrapping = wrap,
                };
                measure.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
                return measure.DesiredSize;
            }
            static double TextWidth(TextBlock source) => MeasureText(source, double.PositiveInfinity, TextWrapping.NoWrap).Width;
            var subpages = new (AppTab Tab, string Zh, string En, string Fr)[]
            {
                (AppTab.AppCaches, "应用缓存", "App Caches", "Caches d'applications"),
                (AppTab.DevTools, "开发工具", "Dev Tools", "Outils de dev"),
                (AppTab.LargeFiles, "大文件", "Large Files", "Fichiers volumineux"),
                (AppTab.OneDrive, "OneDrive", "OneDrive", "OneDrive"),
                (AppTab.Uninstaller, "应用卸载", "Uninstaller", "Désinstalleur"),
            };
            var languages = new (string Code, string Back)[]
            {
                ("zh", "返回清理"),
                ("en", "Back to Clean"),
                ("fr", "Retour au nettoyage"),
            };
            bool matrixPassed = true;
            string matrixFailure = "";
            foreach (int width in new[] { 1040, 860 })
            {
                AppWindow.Resize(new(width, 720));
                await Task.Delay(320);
                foreach (var (code, back) in languages)
                {
                    Loc.SetLanguage(code);
                    await Task.Delay(130);
                    foreach (var (tab, zh, en, fr) in subpages)
                    {
                        store.SelectedTab = tab;
                        await Task.Delay(110);
                        string category = code switch { "zh" => zh, "en" => en, _ => fr };
                        var titleRight = TxtSubpageCategory.TransformToVisual(ContentHeader)
                            .TransformPoint(new Windows.Foundation.Point(TxtSubpageCategory.ActualWidth, 0)).X;
                        bool fits = CleanSubpageBar.Visibility == Visibility.Visible
                            && ContentHeader.ActualWidth > 0
                            && AutomationProperties.GetName(BtnBackToClean) == back
                            && ToolTipService.GetToolTip(BtnBackToClean) is string backTip && backTip == back
                            && TxtSubpageCategory.Text == category
                            && TxtSubpageCategory.ActualWidth >= TextWidth(TxtSubpageCategory) - 1
                            && TxtSubpageCategory.ActualWidth > 0
                            && BtnBackToClean.ActualWidth >= BtnBackToClean.DesiredSize.Width - 1
                            && titleRight <= ContentHeader.ActualWidth - 4;
                        if (!fits)
                        {
                            matrixPassed = false;
                            matrixFailure = $"{tab}/{code}/{width}";
                            break;
                        }
                    }
                    if (!matrixPassed) break;
                }
                if (!matrixPassed) break;
            }
            check(matrixPassed,
                "All five Clean subpages fit the back bar in zh/en/fr at 1040 and 860px without clipping"
                + (matrixPassed ? "" : $" ({matrixFailure})"));
            AppWindow.Resize(originalSize);
            Loc.SetLanguage("zh");
            await Task.Delay(250);

            foreach (var theme in new[] { "light", "dark" })
            {
                Theme.ThemeBrushes.ApplyAppearance(theme, this);
                await Task.Delay(260);
                var background = Theme.ThemeBrushes.Get(RootGrid, "SurfaceBase").Color;
                var categoryInk = ((SolidColorBrush)TxtSubpageCategory.Foreground).Color;
                var backInk = ((SolidColorBrush)BtnBackToClean.Foreground).Color;
                check(Contrast(categoryInk, background) >= 4.5
                    && Contrast(backInk, background) >= 4.5,
                    $"Clean subpage header keeps readable contrast in {theme}");
            }
            Theme.ThemeBrushes.ApplyAppearance(originalAppearance, this);
            await Task.Delay(180);
            await VerifySidebarSelectionContrastAsync(store, check);
            await VerifyHighContrastAsync(store, check);

            var backPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(BtnBackToClean);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)backPeer.GetPattern(
                Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            await Task.Delay(300);
            check(store.SelectedTab == AppTab.Overview && CleanSubpageBar.Visibility == Visibility.Collapsed
                && DetailHost.Children.OfType<OverviewView>().Any() && NavSidebarHighlights(NavOverview, TxtNavOverview),
                "Back to Clean returns to the Clean home and its sidebar parent");

            _updateOverride = new UpdateState(UpdateStage.Available, new UpdateInfo("9.9.9", "Purge 9.9.9", "", "", null));
            RefreshUpdateUI();
            check(BadgeNavAboutUpdate.Visibility == Visibility.Visible
                && BadgeNavAboutUpdate.Width == 8 && BadgeNavAboutUpdate.Height == 8
                && TxtNavAbout.Text == "关于"
                && AutomationProperties.GetName(BadgeNavAboutUpdate) == "有可用更新"
                && UpdateBanner.Visibility == Visibility.Visible,
                "An available update shows its badge on About without renaming the entry");
            store.SelectedTab = AppTab.About;
            await Task.Delay(250);
            check(UpdateBanner.Visibility == Visibility.Collapsed && BadgeNavAboutUpdate.Visibility == Visibility.Visible
                && NavSidebarHighlights(NavAbout, TxtNavAbout),
                "About hides the top update banner while the About badge remains");
            _updateOverride = new UpdateState();
            RefreshUpdateUI();
            check(BadgeNavAboutUpdate.Visibility == Visibility.Collapsed
                && TxtNavAbout.Text == "关于" && NavSidebarHighlights(NavAbout, TxtNavAbout),
                "No update hides the About badge and keeps the plain About label");
        }
        finally
        {
            _updateOverride = null;
            AppWindow.Resize(originalSize);
            Theme.ThemeBrushes.ApplyAppearance(originalAppearance, this);
            Loc.SetLanguage(originalLanguage);
            store.SelectedTab = originalTab;
            RefreshUpdateUI();
            await Task.Delay(250);
        }
    }

    private async Task RunCleanProgressProbeAsync()
    {
        var store = PurgeStore.Shared;
        var results = new List<string>();
        void Check(bool passed, string label) => results.Add((passed ? "PASS " : "FAIL ") + label);
        try
        {
            await Task.Delay(300);
            Loc.SetLanguage("zh");
            for (int i = 0; i < 50 && VisualTreeHelper.GetParent(NavOverview) is null; i++) await Task.Delay(100);
            var sidebar = (Grid)VisualTreeHelper.GetParent(NavSelection);
            Check(sidebar.Children.OfType<ScrollViewer>().SingleOrDefault() is not null,
                "Sidebar navigation scroll region remains present");
            await VerifyNavigationChromeAsync(store, sidebar, Check);

            var content = (Grid)VisualTreeHelper.GetParent(DetailHost);
            int pageRow = Grid.GetRow(DetailHost);
            Check(content.RowDefinitions[pageRow].Height.IsStar && pageRow == Grid.GetRow(CleanupProgress),
                "Page and cleanup card share the fill-height viewport");
            Check(CleanupProgress.Visibility == Visibility.Collapsed, "Cleanup card stays hidden while idle");
            VerifySafeCleanEstimate(store, Check);
            await VerifyInterruptedScanGatingAsync(store, Check);
            await VerifyScopeCacheDuringScanAsync(store, Check);
            await VerifyScopeStartupSnapshotAsync(store, Check);
            await CleanupProgress.VerifyProgressAsync(store, DetailHost, Check);
            await VerifyEmptyingAsync(store, Check);
            await VerifyTrayTrashConfirmationAsync(store, Check);
            await VerifyRefreshDiskLiveSpaceAsync(store, Check);
            await VerifyRefreshAfterMixedCleanAsync(store, Check);
            await VerifyRunningConfirmationAsync(Check);
            await VerifyEntryPointsAsync(store, Check);
            await VerifyTemporaryCleanupPreviewAsync(Check);
            await VerifyTemporaryReviewDialogAsync(Check);
            await VerifyTemporaryAppCachesFlowAsync(store, Check);
            await VerifyAutomaticCleanupAsync(store, Check);
            await VerifyManualCleanupFilterAsync(store, Check);
            await VerifyMixedResultsAsync(store, Check);
            await VerifyGpuResultsAsync(Check);
            VerifyActiveCacheFolders(Check);
            await VerifyResultLayoutAsync(store, Check);
            await VerifyHistoryFailureDetailsAsync(store, Check);
            await VerifyModeSwitchAsync(store, Check);
            await VerifySafeModeUiAsync(store, Check);
            await VerifyPermanentReviewListsAsync(store, Check);
            await VerifySafeModeCapacitySummariesAsync(store, Check);
            await VerifyZeroCleanableSafeModeUiAsync(store, Check);
            await VerifySafePreparationCancellationAsync(store, Check);
            await VerifyResultCtaAsync(store, Check);
            await VerifyRecycleOnlyEntryPointsAsync(store, Check);
            await VerifyUninstallVolumeAccountingAsync(store, Check);
            await VerifyPostCleanReentrancyAsync(store, Check);
            await VerifyThrowingListenerRecoveryAsync(store, Check);
            await VerifyFastScanLayerAsync(store, Check);
            await VerifyDuplicateCheckAsync(store, Check);
            await VerifyScanBatchContractAsync(store, Check);
            await VerifyDuplicateConcurrencyAsync(store, Check);
            await VerifyWriteGateAndExitAsync(store, Check);

            var folder = Directory.CreateTempSubdirectory("Purge-clean-progress-");
            var paths = Enumerable.Range(0, 300).Select(i => Path.Combine(folder.FullName, i + ".txt")).ToArray();
            try
            {
                foreach (var path in paths) File.WriteAllText(path, "fixture");
                // Inventory the allowed parent, but never move any excluded child.
                var scope = new PathScope([folder.FullName], paths);
                var cache = new CacheItem { Entry = new() { DisplayNameEn = "Fixture", Mode = "contents", Paths = [folder.FullName] },
                    Paths = [folder.FullName], Bytes = 0, LastModified = DateTime.Now };
                var selected = new List<(string Title, string Path)> { ("Missing", Path.Combine(folder.FullName, "missing")), ("Invalid", "\0") };
                for (int repeat = 0; repeat < 2; repeat++)
                {
                    var batch = new CleanProgress(0);
                    var snapshots = new List<CleanProgressSnapshot>();
                    batch.Observer = snapshots.Add;
                    Check(batch.Snapshot is { Stage: CleanStage.Preparing, Total: 0 }, "Inventory starts without a percentage");
                    var plan = await FileDeleter.PlanAsync([cache], selected, scope);
                    Check(batch.Snapshot.Stage == CleanStage.Preparing && plan.Targets.Count == 302,
                        "Inventory fixes the expanded target total before processing");
                    var result = await FileDeleter.ExecutePlanAsync(plan, scope, batch);
                    var settled = snapshots.Where(s => s.Total == 302).Select(s => s.Processed).Distinct().ToArray();
                    Check(settled.SequenceEqual(Enumerable.Range(0, 303)), "Cache targets advance individually and monotonically, run " + repeat);
                    Check(batch.Snapshot is { Total: 302, Processed: 302 } && result.MovedCount == 0 && result.Failures.Count == 301
                        && result.SkippedCount == 301 && result.FailedCount == 1,
                        "Mixed skipped and failed targets settle once without claiming moves");
                }

                var allowed = new PathScope([folder.FullName]);
                var replaced = paths[0];
                var vanished = paths[1];
                var backup = Path.Combine(folder.FullName, "original-backup");
                var newcomer = Path.Combine(folder.FullName, "new-after-inventory");
                var appeared = Path.Combine(folder.FullName, "missing-at-inventory");
                var changing = FileDeleter.CreatePlan([cache], [("Replaced", replaced), ("Vanished", vanished), ("Appeared", appeared)], allowed);
                Check(changing.Targets.Count == 303 && changing.Targets.Take(302).All(t => t.Identity is not null)
                    && changing.Targets.Last().Identity is null,
                    "Inventory captures file identities for cache and direct targets");
                File.Move(replaced, backup);
                File.WriteAllText(replaced, "replacement");
                File.Delete(vanished);
                File.WriteAllText(newcomer, "new");
                File.WriteAllText(appeared, "appeared");
                // Exclude every original path for this execution except the replacement.
                var guarded = new PathScope([folder.FullName], paths.Skip(2));
                var changedRun = new CleanProgress(0);
                var changedResult = FileDeleter.ExecutePlan(changing, guarded, changedRun);
                Check(changedResult.MovedCount == 0 && File.Exists(replaced) && File.Exists(backup) && File.Exists(newcomer) && File.Exists(appeared)
                    && changedRun.Snapshot is { Processed: 303, Total: 303 }
                    && changedResult.Failures.Any(f => f.Path == replaced && f.Reason.Contains("盘点后"))
                    && changedResult.Failures.Any(f => f.Path == appeared && f.Reason.Contains("盘点后")),
                    "Replaced, vanished and newly appeared files cannot expand deletion");
                File.Delete(backup);
                File.Delete(newcomer);
                File.Delete(appeared);

                var emptyPlan = FileDeleter.CreatePlan([], [], allowed);
                var emptyRun = new CleanProgress(0);
                var emptyResult = FileDeleter.ExecutePlan(emptyPlan, allowed, emptyRun);
                Check(emptyRun.Snapshot is { Total: 0, Processed: 0 } && emptyResult.MovedCount == 0,
                    "Zero targets finish without a fabricated percentage");

                var batchFolder = Directory.CreateDirectory(Path.Combine(folder.FullName, "eligible-batch"));
                var archive = Directory.CreateDirectory(Path.Combine(folder.FullName, "fixture-archive"));
                var successful = Path.Combine(batchFolder.FullName, "success");
                var failed = Path.Combine(batchFolder.FullName, "failure");
                var missing = Path.Combine(batchFolder.FullName, "missing");
                foreach (var path in new[] { successful, failed, missing }) File.WriteAllText(path, "fixture");
                var eligibleCache = new CacheItem { Entry = new() { Mode = "contents", Paths = [batchFolder.FullName] },
                    Paths = [batchFolder.FullName], Bytes = 0, LastModified = DateTime.Now };
                var eligiblePlan = FileDeleter.CreatePlan([eligibleCache], [], allowed);
                File.Delete(missing);
                var eligibleRun = new CleanProgress(0);
                var eligibleSnapshots = new List<CleanProgressSnapshot>();
                eligibleRun.Observer = eligibleSnapshots.Add;
                try
                {
                    // Replace only the Shell boundary in this isolated probe; all checks are real.
                    FileDeleter.TestMove = path =>
                    {
                        if (path == failed) throw new InvalidOperationException("fixture failure");
                        File.Move(path, Path.Combine(archive.FullName, Path.GetFileName(path)));
                        return null;
                    };
                    var eligibleResult = FileDeleter.ExecutePlan(eligiblePlan, allowed, eligibleRun);
                    Check(eligibleSnapshots.Where(s => s.Total == 3).Select(s => s.Processed).Distinct().SequenceEqual(Enumerable.Range(0, 4))
                        && eligibleResult.MovedCount == 1 && eligibleResult.MovedPaths.Single() == successful
                        && eligibleResult.Failures.Count == 1 && eligibleResult.SkippedCount == 1 && eligibleResult.FailedCount == 1 && File.Exists(failed),
                        "Eligible cache group preserves successes after a target exception and separates vanished targets");
                    var resultView = new CelebrationOverlay();
                    store.LastCleanOutcome = eligibleResult;
                    store.ShowCelebration = true;
                    var subtitle = (TextBlock)resultView.FindName("TxtItemCount");
                    Check(subtitle.Text.Contains("跳过 1 项") && subtitle.Text.Contains("未清理 1 项"),
                        "Chinese result distinguishes skipped and failed targets");
                    Loc.SetLanguage("en");
                    Check(subtitle.Text.Contains("1 skipped") && subtitle.Text.Contains("1 not cleaned"), "English result distinguishes outcomes");
                    Loc.SetLanguage("fr");
                    Check(subtitle.Text.Contains("1 ignoré") && subtitle.Text.Contains("1 non nettoyé"), "French result distinguishes outcomes");
                    store.ShowCelebration = false;
                    store.LastCleanOutcome = null;
                    Loc.SetLanguage("zh");
                }
                finally
                {
                    FileDeleter.TestMove = null;
                    File.Delete(failed);
                    File.Delete(Path.Combine(archive.FullName, "success"));
                    batchFolder.Delete();
                    archive.Delete();
                }

                var longFolder = Directory.CreateDirectory(Path.Combine(folder.FullName, "long-target"));
                File.WriteAllText(Path.Combine(longFolder.FullName, "child"), "fixture");
                var longPlan = FileDeleter.CreatePlan([], [("Large folder", longFolder.FullName)], allowed);
                var longRun = new CleanProgress(0);
                var stages = new List<CleanProgressSnapshot>();
                longRun.Observer = state =>
                {
                    stages.Add(state);
                    // Stop before the Shell call; the fixture stays untouched.
                    if (state.Stage == CleanStage.Recycling) throw new OperationCanceledException("fixture interruption");
                };
                try { FileDeleter.ExecutePlan(longPlan, allowed, longRun); }
                catch (OperationCanceledException ex) when (ex.Message == "fixture interruption") { }
                Check(stages.Any(s => s is { Stage: CleanStage.Measuring, Processed: 0, Total: 1 })
                    && stages.Any(s => s is { Stage: CleanStage.Recycling, Processed: 0, Total: 1 })
                    && longRun.Snapshot.Processed == 0 && Directory.Exists(longFolder.FullName),
                    "Long target exposes stages and interruption does not claim completion");
                using var cancelled = new CancellationTokenSource();
                var cancelledRun = new CleanProgress(0);
                cancelledRun.Observer = state => { if (state.Stage == CleanStage.Recycling) cancelled.Cancel(); };
                var cancelledResult = FileDeleter.ExecutePlan(longPlan, allowed, cancelledRun, token: cancelled.Token);
                Check(cancelledResult.MovedCount == 0 && cancelledResult.Failures.Count == 1
                    && Directory.Exists(longFolder.FullName), "Cancellation before Shell keeps the target and records the stop");
                using var cancelMeasuring = new CancellationTokenSource();
                var measuringRun = new CleanProgress(0);
                measuringRun.Observer = state => { if (state.Stage == CleanStage.Measuring) cancelMeasuring.Cancel(); };
                var measuringResult = FileDeleter.ExecutePlan(longPlan, allowed, measuringRun, token: cancelMeasuring.Token);
                Check(measuringResult.MovedCount == 0 && measuringResult.SkippedCount == 1
                    && measuringResult.Failures.Count == 1 && Directory.Exists(longFolder.FullName),
                    "Cancellation during measurement stops before Shell and preserves the skipped result");
                bool inventoryCancelled = false;
                try { FileDeleter.CreatePlan([cache], [], allowed, cancelled.Token); }
                catch (OperationCanceledException) { inventoryCancelled = true; }
                Check(inventoryCancelled, "Cancellation during inventory never starts execution");
                File.Delete(Path.Combine(longFolder.FullName, "child"));
                longFolder.Delete();

                var worktree = Directory.CreateDirectory(Path.Combine(folder.FullName, "unknown-worktree"));
                var protectedPlan = FileDeleter.CreatePlan([], [("Duplicate", replaced), ("Worktree", worktree.FullName)], allowed);
                var keepers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [replaced] = Path.Combine(folder.FullName, "missing-keeper") };
                var worktrees = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { worktree.FullName };
                var protectedResult = FileDeleter.ExecutePlan(protectedPlan, allowed, new CleanProgress(0), keepers, worktrees);
                Check(protectedResult.MovedCount == 0 && protectedResult.Failures.Count == 2
                    && File.Exists(replaced) && Directory.Exists(worktree.FullName),
                    "Duplicate keeper and Git worktree checks still apply at execution");
                worktree.Delete();

                var outside = Directory.CreateTempSubdirectory("Purge-progress-outside-");
                try
                {
                    File.WriteAllText(Path.Combine(outside.FullName, "unselected"), "fixture");
                    var outsideCache = new CacheItem { Entry = new() { Mode = "contents" }, Paths = [outside.FullName], Bytes = 0, LastModified = DateTime.Now };
                    var outsidePlan = FileDeleter.CreatePlan([outsideCache], [("Outside", outside.FullName)], allowed);
                    var outsideResult = FileDeleter.ExecutePlan(outsidePlan, allowed, new CleanProgress(0));
                    Check(outsidePlan.Targets.Count == 1 && outsideResult.Failures.Count == 2 && outsideResult.SkippedCount == 2
                        && File.Exists(Path.Combine(outside.FullName, "unselected")),
                        "Inventory does not enumerate outside scope and execution refuses it");
                }
                finally { File.Delete(Path.Combine(outside.FullName, "unselected")); outside.Delete(); }
            }
            finally
            {
                foreach (var path in paths) File.Delete(path);
                folder.Delete();
            }
        }
        catch (Exception ex) { results.Add("FAIL " + ex); }
        File.WriteAllLines(Path.Combine(AppData.Folder, "clean-progress-probe.txt"), results);
        Environment.ExitCode = results.Any(r => r.StartsWith("FAIL")) ? 1 : 0;
        Close();
    }

    private async Task VerifyRefreshAfterMixedCleanAsync(PurgeStore store, Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory("Purge-refresh-regression-");
        var originalLargePhase = store.LargePhase;
        try
        {
            string selected = Directory.CreateDirectory(Path.Combine(folder.FullName, "selected-cache")).FullName;
            string other = Directory.CreateDirectory(Path.Combine(folder.FullName, "other-cache")).FullName;
            string archive = Directory.CreateDirectory(Path.Combine(folder.FullName, "archive")).FullName;
            File.WriteAllBytes(Path.Combine(selected, "cache"), new byte[70000]);
            File.WriteAllBytes(Path.Combine(other, "cache"), new byte[70000]);
            string moved = Path.Combine(folder.FullName, "moved-file");
            string failed = Path.Combine(folder.FullName, "failed-file");
            File.WriteAllText(moved, "moved fixture");
            File.WriteAllText(failed, "failed fixture");
            var entries = new[]
            {
                new CatalogEntry { Key = "fixture-selected", DisplayNameEn = "Selected", Tag = "safe", Mode = "folder", Paths = [selected] },
                new CatalogEntry { Key = "fixture-other", DisplayNameEn = "Other", Tag = "safe", Mode = "folder", Paths = [other] }
            };
            CacheCatalog.TestEntries = entries;
            await store.ScanAppCachesAsync();
            store.TestPublishCleanSlot(CleanCategory.LargeFiles);
            var cache = store.CacheItems.Single(i => i.Entry == entries[0]);
            cache.IsSelected = true;
            foreach (string path in new[] { moved, failed })
                store.LargeFileItems.Add(new LargeFileItem { FullPath = path, Name = Path.GetFileName(path), FolderDisplay = folder.FullName,
                    Bytes = 6 * 1024 * 1024, LastModified = DateTime.Now, Category = LargeFileCategory.Other, IsSelected = true });
            File.WriteAllBytes(Path.Combine(other, "new"), new byte[4096]);
            int writes = 0;
            AppData.TestSaveObserver = (name, _) => { if (name == "scan-cache.json") writes++; };
            FileDeleter.TestMoveDetailed = path =>
            {
                if (path == failed) return new(0x7C, false, true);
                string destination = Path.Combine(archive, Path.GetFileName(path));
                if (Directory.Exists(path)) Directory.Move(path, destination); else File.Move(path, destination);
                return new(0, false, false);
            };
            var result = await store.CleanMixedFixtureAsync(cache, moved, failed);
            AppData.TestSaveObserver = null;
            var saved = System.Text.Json.JsonSerializer.Deserialize<PurgeStore.ScanCacheRecord>(
                File.ReadAllText(Path.Combine(AppData.Folder, "scan-cache.json")));
            check(result is { MovedCount: 2, FailedCount: 1, RecycleBinEmptyRequested: false }
                && result.MovedPaths.Contains(moved) && result.Failures.Single().Path == failed
                && !Directory.Exists(selected) && !File.Exists(moved) && File.Exists(failed),
                "Mixed cleanup preserves successful and failed outcomes and fixture files");
            check(store.CachePhase == ScanPhase.Done && store.CacheItems.Count == 1
                && store.CacheItems.Single().Bytes == 74096 && store.CacheItems.Single().Entry == entries[1]
                && store.LargeFileItems.Count == 1 && store.LargeFileItems.Single().FullPath == failed
                && store.LargeFileItems.Single().IsSelected && store.FilteredLargeFiles.Single().FullPath == failed,
                "Refresh rescans unrelated changes, removes moved rows and retains failed selection");
            check(writes == 2 && saved?.ScopeKey == store.CurrentScanContext.Key && saved.LastScan == store.LastScan
                && saved.LargeFiles.Count == 1 && saved.LargeFiles[0].FullPath == failed,
                "Mixed cleanup persists the final updated scoped list");
        }
        finally
        {
            AppData.TestSaveObserver = null;
            FileDeleter.TestMoveDetailed = null;
            CacheCatalog.TestEntries = null;
            store.CacheItems.Clear();
            store.LargeFileItems.Clear();
            store.TestSetSlotPhase(CleanCategory.LargeFiles, originalLargePhase);
            store.RefreshAllFilteredViews();
            store.DismissCelebration();
            folder.Delete(true);
        }
    }

    private void VerifySafeCleanEstimate(PurgeStore store, Action<bool, string> check)
    {
        var overview = DetailHost.Children.OfType<OverviewView>().Single();
        var button = (Button)overview.FindName("BtnCleanSafe");
        var estimateLabel = (TextBlock)overview.FindName("TxtEstimateLabel");
        var estimateHeading = (Grid)overview.FindName("EstimateHeading");
        var estimate = (TextBlock)overview.FindName("TxtEstimate");
        var safeCache = new CacheItem
        {
            Entry = new() { Tag = "safe" }, Paths = [], Bytes = 3_500_000_000, LastModified = DateTime.Now,
            CleanupTargets = [new(@"C:\test-cache", 3_500_000_000)]
        };
        var shader = new CacheItem { Entry = CacheCatalog.Entries.Single(entry => entry.Key == "gpu-driver-cache"),
            Paths = [], Bytes = 800_000_000, LastModified = DateTime.Now };
        var safeDev = new DevItem { Id = "safe-dev", Title = "Safe dev cache", Subtitle = "", Explanation = "",
            Paths = [], Bytes = 400_000_000, LastModified = DateTime.Now,
            Level = SafetyLevel.Safe, Section = DevSectionKind.GlobalCache,
            CleanupTargets = [new(@"C:\test-dev", 400_000_000)] };
        var project = new DevItem { Id = "project", Title = "Project", Subtitle = "", Explanation = "",
            Paths = [], Bytes = 6_400_000_000, LastModified = DateTime.Now,
            Level = SafetyLevel.Safe, Section = DevSectionKind.ProjectArtifact };
        var overlappingDev = new DevItem { Id = "overlap", Title = "Overlapping cache", Subtitle = "", Explanation = "",
            Paths = [], Bytes = 900_000_000, LastModified = DateTime.Now,
            Level = SafetyLevel.Safe, Section = DevSectionKind.GlobalCache,
            CleanupTargets = [new(@"C:\test-cache\NuGetScratch", 900_000_000)] };
        var cachePhase = store.CachePhase;
        var devPhase = store.DevPhase;
        try
        {
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
            store.CacheItems.Add(safeCache);
            store.CacheItems.Add(shader);
            store.RefreshAllFilteredViews();
            check(Equals(button.Content, "移入回收站") && estimateLabel.Text == "本次将清理" && estimate.Text == "3.5 GB"
                && overview.FindName("TxtEmptyWarning") is null && button.IsEnabled
                && AutomationProperties.GetName(button) == "移入回收站（3.5 GB）",
                "Overview shows the estimate separately and announces it with the action");
            var cacheSize = (TextBlock)overview.FindName("TxtCachesSize");
            var devSize = (TextBlock)overview.FindName("TxtDevSize");
            var cacheCleanable = (TextBlock)overview.FindName("TxtCachesCleanable");
            var devCleanable = (TextBlock)overview.FindName("TxtDevCleanable");
            var cachesSubtitle = (TextBlock)overview.FindName("TxtCachesSubtitle");
            var devSubtitle = (TextBlock)overview.FindName("TxtDevSubtitle");
            check(cachesSubtitle.Text == "2 项" && cacheCleanable.Text == "3.5 GB" && cacheSize.Text == "4.3 GB"
                && cacheCleanable.FontWeight.Weight > cacheSize.FontWeight.Weight
                && AutomationProperties.GetName(cacheCleanable) == "可清理 3.5 GB"
                && AutomationProperties.GetName(cacheSize) == "总占用 4.3 GB",
                "The cache cleanable amount excludes manual shaders while the total includes them");
            Loc.SetLanguage("en");
            check(Equals(button.Content, "Move to Recycle Bin") && estimateLabel.Text == "Will clean" && estimate.Text == "3.5 GB"
                && overview.FindName("TxtEmptyWarning") is null
                && ((TextBlock)overview.FindName("TxtScanAll")).Text == "Scan"
                && ((TextBlock)overview.FindName("TxtCategoryColumn")).Text == "Category"
                && ((TextBlock)overview.FindName("TxtCleanableColumn")).Text == "Cleanable"
                && ((TextBlock)overview.FindName("TxtTotalColumn")).Text == "Total"
                && AutomationProperties.GetName(button) == "Move to Recycle Bin (3.5 GB)",
                "The estimate and cleanable column are labeled in English");
            Loc.SetLanguage("fr");
            check(Equals(button.Content, "Mettre à la Corbeille") && estimateLabel.Text == "Prêt à nettoyer" && estimate.Text == "3,5 Go"
                && overview.FindName("TxtEmptyWarning") is null
                && ((TextBlock)overview.FindName("TxtScanAll")).Text == "Analyser"
                && ((TextBlock)overview.FindName("TxtCategoryColumn")).Text == "Catégorie"
                && ((TextBlock)overview.FindName("TxtCleanableColumn")).Text == "Nettoyable"
                && ((TextBlock)overview.FindName("TxtTotalColumn")).Text == "Total"
                && AutomationProperties.GetName(button) == "Mettre à la Corbeille (3,5 Go)",
                "The estimate and cleanable column are labeled in French");
            store.DevItems.Add(safeDev);
            store.DevItems.Add(project);
            store.RefreshAllFilteredViews();
            Loc.SetLanguage("zh");
            check(estimate.Text == "3.9 GB" && devSize.Text == "6.8 GB" && devCleanable.Text == "400 MB"
                && devSubtitle.Text == "2 项"
                && overview.FindName("TxtCleanupScopeHint") is null
                && ToolTipService.GetToolTip(estimateHeading) is string hint && hint.Contains("仅「可清理」列计入估算")
                && AutomationProperties.GetHelpText(estimateLabel) == hint,
                "Overview distinguishes the dev total and explains the one-click estimate on demand");
            Loc.SetLanguage("en");
            check(devCleanable.Text == "400 MB" && devSubtitle.Text == "2 items"
                && AutomationProperties.GetHelpText(estimateLabel).Contains("Cleanable column"),
                "The estimate explanation is available in English");
            Loc.SetLanguage("fr");
            check(devCleanable.Text == "400 Mo" && devSubtitle.Text == "2 éléments"
                && AutomationProperties.GetHelpText(estimateLabel).Contains("colonne « Nettoyable »"),
                "The estimate explanation is available in French");
            store.DevItems.Add(overlappingDev);
            store.RefreshAllFilteredViews();
            Loc.SetLanguage("zh");
            check(estimate.Text == "3.9 GB" && devSize.Text == "7.7 GB" && devCleanable.Text == "400 MB"
                && devSubtitle.Text == "3 项"
                && AutomationProperties.GetHelpText(estimateLabel).Contains("重叠路径只在一个类别中计一次"),
                "Shared paths are included once and the category contributions match the total");
            store.DevItems.Remove(safeDev);
            store.DevItems.Remove(project);
            store.DevItems.Remove(overlappingDev);
            store.RefreshAllFilteredViews();
            store.CacheItems.Remove(safeCache);
            store.RefreshAllFilteredViews();
            Loc.SetLanguage("zh");
            check(estimate.Text == "0 KB" && cacheCleanable.Text == "0 KB" && devCleanable.Text == "0 KB"
                && !button.IsEnabled && AutomationProperties.GetName(button) == "移入回收站（0 KB）",
                "Completed scan shows a zero estimate without enabling cleanup");
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            check(estimate.Text == "—" && cacheCleanable.Text == "—" && devCleanable.Text == "—"
                && !button.IsEnabled && AutomationProperties.GetName(button) == "移入回收站",
                "Estimate is unavailable before scanning");
            var incomplete = new CacheItem { Entry = new() { Tag = "safe" }, Paths = [], Bytes = 100, LastModified = DateTime.Now };
            store.CacheItems.Add(incomplete);
            store.RefreshAllFilteredViews();
            check(estimate.Text == "—", "Missing target measurements never produce a misleading estimate");
            store.CacheItems.Remove(incomplete);
        }
        finally
        {
            store.CacheItems.Remove(safeCache);
            store.CacheItems.Remove(shader);
            store.DevItems.Remove(safeDev);
            store.DevItems.Remove(project);
            store.DevItems.Remove(overlappingDev);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.AppCaches, cachePhase);
            store.TestSetSlotPhase(CleanCategory.DevTools, devPhase);
            Loc.SetLanguage("zh");
        }
    }

    private async Task VerifyInterruptedScanGatingAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalCache = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalLarge = store.LargeFileItems.ToArray();
        var originalOneDrive = store.OneDriveItems.ToArray();
        var originalApps = store.InstalledApps.ToArray();
        var originalOrphans = store.OrphanLeftovers.ToArray();
        var originalCli = store.CliTools.ToArray();
        var originalPhases = new[] { store.CachePhase, store.DevPhase, store.LargePhase, store.OneDrivePhase,
            store.UninstallPhase, store.OptimizationPhase, store.EverythingElsePhase };
        var originalLastScan = store.LastScan;
        var categories = new[] { CleanCategory.AppCaches, CleanCategory.DevTools, CleanCategory.LargeFiles,
            CleanCategory.OneDrive, CleanCategory.Uninstaller };
        int moves = 0;
        try
        {
            store.CacheItems.Clear();
            store.DevItems.Clear();
            store.InvalidateAnalysis();
            store.LastScan = null;
            store.SelectedTab = AppTab.Overview;
            await Task.Delay(160);
            var overview = DetailHost.Children.OfType<OverviewView>().Single();
            var estimate = (TextBlock)overview.FindName("TxtEstimate");
            var button = (Button)overview.FindName("BtnCleanSafe");
            var subtitles = new[] { "TxtCachesSubtitle", "TxtDevSubtitle", "TxtLargeSubtitle",
                    "TxtOneDriveSubtitle", "TxtUninstallSubtitle" }
                .Select(name => (TextBlock)overview.FindName(name)).ToArray();
            var sizes = new[] { "TxtCachesSize", "TxtDevSize", "TxtLargeSize", "TxtOneDriveSize", "TxtUninstallSize" }
                .Select(name => (TextBlock)overview.FindName(name)).ToArray();
            var cleanable = new[] { "TxtCachesCleanable", "TxtDevCleanable", "TxtLargeCleanable", "TxtOneDriveCleanable", "TxtUninstallCleanable" }
                .Select(name => (TextBlock)overview.FindName(name)).ToArray();
            static string Subtitle(TextBlock element) => AutomationProperties.GetName(element) is { Length: > 0 } name ? name : element.Text;
            static bool IsStatusOnly(string text) =>
                !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsDigit) && !text.Contains('%') && !text.Contains('·');
            bool MatchesStatus()
            {
                for (int i = 0; i < categories.Length; i++)
                    if (!IsStatusOnly(Subtitle(subtitles[i])) || Subtitle(subtitles[i]) != store.CategoryStatusText(categories[i]))
                        return false;
                return sizes.All(size => size.Text == "—") && categories.All(category => !store.CanViewCleanCategory(category));
            }
            var safeCache = new CacheItem
            {
                Entry = new() { Key = "fixture-gating", Tag = "safe", DisplayNameEn = "Gating" },
                Paths = [], Bytes = 1_000_000, LastModified = DateTime.Now,
                CleanupTargets = [new(@"C:\fixture-gating", 1_000_000)]
            };
            var safeDev = new DevItem
            {
                Id = "fixture-gating-dev", Title = "Gating dev", Subtitle = "", Explanation = "",
                Paths = [], Bytes = 500_000, LastModified = DateTime.Now, Level = SafetyLevel.Safe,
                Section = DevSectionKind.GlobalCache, CleanupTargets = [new(@"C:\fixture-gating-dev", 500_000)]
            };
            store.CacheItems.Add(safeCache);
            store.DevItems.Add(safeDev);
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            check(!store.CleanHome.CanView(CleanCategory.AppCaches) && !store.CleanHome.CanView(CleanCategory.DevTools)
                && !store.CanViewCleanEstimate && !store.CanAutoCleanSafeItems
                && store.SafeBytes == 0 && store.SafeCount == 0 && !store.HasAutomaticCleanupCandidates
                && estimate.Text == "—" && !button.IsEnabled
                && ((TextBlock)overview.FindName("TxtCachesSize")).Text == "—"
                && ((TextBlock)overview.FindName("TxtDevSize")).Text == "—",
                "Unqualified scan state cannot bypass CanView to show or enable the home estimate");
            check(MatchesStatus() && cleanable.All(amount => amount.Text == "—") && subtitles.All(subtitle => Subtitle(subtitle) == Loc.T(
                    "Pas encore analysé sur ce périmètre", "This scope has not been scanned yet")),
                "Every home category subtitle stays status-only before scanning");
            FileDeleter.TestMoveDetailed = _ => { moves++; return new(0, false, false); };
            var blocked = await store.CleanSafeItemsAsync();
            check(blocked is null && moves == 0 && !store.IsCleaning,
                "Home one-click cleanup refuses an incomplete scan state");

            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
            await Task.Delay(120);
            check(store.CanViewCleanEstimate && store.CanAutoCleanSafeItems
                && store.HasAutomaticCleanupCandidates && store.SafeBytes == 1_500_000 && store.SafeCount == 2
                && estimate.Text == ByteFormatter.Format(1_500_000) && button.IsEnabled,
                "Qualified completed scan restores the home estimate and enables cleanup");

            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Scanning);
            store.CacheItems.Add(new CacheItem
            {
                Entry = new() { Key = "fixture-partial", Tag = "safe" }, Paths = [],
                Bytes = 9_000_000, LastModified = DateTime.Now, CleanupTargets = [new(@"C:\fixture-partial", 9_000_000)]
            });
            store.RefreshAllFilteredViews();
            check(!store.CanViewCleanCategory(CleanCategory.AppCaches) && store.SafeCacheBytes == 0
                && store.SafeBytes == 500_000 && store.SafeCount == 1
                && estimate.Text == "—" && !button.IsEnabled,
                "In-progress streamed results do not contribute to the home estimate");
            store.CancelScan();
            await Task.Delay(120);
            check(store.CachePhase == ScanPhase.NotScanned && store.CacheItems.Count == 0
                && !store.CanViewCleanCategory(CleanCategory.AppCaches)
                && store.SafeCacheBytes == 0 && store.SafeBytes == 500_000
                && estimate.Text == "—" && !button.IsEnabled,
                "Stopping a scan clears partial results and hides the incomplete estimate");
            moves = 0;
            var interrupted = await store.CleanSafeItemsAsync();
            check(interrupted is null && moves == 0,
                "Interrupted scan cannot trigger home one-click cleanup");

            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Scanning);
            check(!store.CanAutoCleanSafeItems && !store.CanViewCleanEstimate
                && !store.HasAutomaticCleanupCandidates && estimate.Text == "—" && !button.IsEnabled,
                "A partially qualified scan does not enable home one-click cleanup");
            moves = 0;
            var partial = await store.CleanSafeItemsAsync();
            check(partial is null && moves == 0, "Partially qualified scan cannot clean home items");

            store.CacheItems.Add(new CacheItem
            {
                Entry = new() { Key = "fixture-partial-cache", Tag = "safe" }, Paths = [],
                Bytes = 8_000_000, LastModified = DateTime.Now, CleanupTargets = [new(@"C:\fixture-partial-cache", 8_000_000)]
            });
            store.LargeFileItems.Add(new LargeFileItem
            {
                FullPath = @"C:\fixture-large-probe", Name = "Fixture large", FolderDisplay = "Fixture",
                Bytes = 9_000_000, LastModified = DateTime.Now, Category = LargeFileCategory.Other
            });
            store.OneDriveItems.Add(new OneDriveFileItem
            {
                FullPath = @"C:\fixture-cloud-probe", Name = "Fixture cloud", FolderDisplay = "Fixture",
                Bytes = 7_000_000, LastModified = DateTime.Now, Category = LargeFileCategory.Other
            });
            store.InstalledApps.Add(new InstalledAppItem
            {
                Key = "fixture-app-probe", DisplayName = "Fixture app", Publisher = "", DisplayVersion = "",
                AppBytes = 6_000_000, Leftovers = []
            });
            store.RefreshAllFilteredViews();
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Scanning);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Scanning);
            store.LargePhase = ScanPhase.Scanning;
            store.OneDrivePhase = ScanPhase.Scanning;
            store.UninstallPhase = ScanPhase.Scanning;
            await Task.Delay(120);
            check(MatchesStatus() && cleanable.All(amount => amount.Text == Loc.T("Analyse", "Scanning", "扫描中")),
                "All five cleanable cells identify an in-progress scan without surfacing partial totals");
            store.CancelScan();
            await Task.Delay(120);
            check(MatchesStatus() && subtitles.All(subtitle => subtitle.Text == store.ScanError),
                "All five home category subtitles show only the stopped status with no partial metrics");
        }
        finally
        {
            FileDeleter.TestMoveDetailed = null;
            store.CacheItems.Clear();
            foreach (var item in originalCache) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.LargeFileItems.Clear();
            foreach (var item in originalLarge) store.LargeFileItems.Add(item);
            store.OneDriveItems.Clear();
            foreach (var item in originalOneDrive) store.OneDriveItems.Add(item);
            store.InstalledApps.Clear();
            foreach (var item in originalApps) store.InstalledApps.Add(item);
            store.OrphanLeftovers.Clear();
            foreach (var item in originalOrphans) store.OrphanLeftovers.Add(item);
            store.CliTools.Clear();
            foreach (var item in originalCli) store.CliTools.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned); store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            store.LargePhase = ScanPhase.NotScanned; store.OneDrivePhase = ScanPhase.NotScanned;
            store.UninstallPhase = ScanPhase.NotScanned; store.OptimizationPhase = ScanPhase.NotScanned;
            store.EverythingElsePhase = ScanPhase.NotScanned;
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalPhases[0]); store.TestSetSlotPhase(CleanCategory.DevTools, originalPhases[1]);
            store.LargePhase = originalPhases[2]; store.OneDrivePhase = originalPhases[3];
            store.UninstallPhase = originalPhases[4]; store.OptimizationPhase = originalPhases[5];
            store.EverythingElsePhase = originalPhases[6];
            store.LastScan = originalLastScan;
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
        }
    }

    private async Task VerifyScopeCacheDuringScanAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalDrive = store.Settings.SelectedDrive;
        var originalCache = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalPhases = new[] { store.CachePhase, store.DevPhase, store.LargePhase, store.OneDrivePhase,
            store.UninstallPhase, store.OptimizationPhase, store.EverythingElsePhase };
        var originalLastScan = store.LastScan;
        var originalSkip = store.TestSkipScopeScan;
        try
        {
            store.TestSkipScopeScan = true;
            store.RefreshDisk();
            var drive = store.Drives.FirstOrDefault(d => !d.IsAllDrives && d.IsAvailable)?.Key;
            if (drive is null) { check(false, "A local drive exists for the scope cache probe"); return; }
            var alternate = DriveVolumeItem.AllDrivesKey;
            store.Settings.SelectedDrive = alternate;
            store.InvalidateAnalysis();
            await Task.Delay(120);

            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.Done);
            store.LastScan = DateTime.Now;
            store.CacheItems.Add(new CacheItem
            {
                Entry = new() { Key = "fixture-partial", Tag = "safe" }, Paths = [], Bytes = 7_000_000,
                LastModified = DateTime.Now, CleanupTargets = [new(@"C:\fixture-partial", 7_000_000)]
            });
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Scanning);
            store.SetDrive(drive);
            store.SetDrive(alternate);
            await Task.Delay(120);
            check(!store.TestHasScopeSnapshot(alternate)
                && store.CacheItems.Count == 0 && store.CachePhase == ScanPhase.NotScanned
                && store.LastScan is null && !store.IsCacheFresh()
                && !store.CanViewCleanCategory(CleanCategory.AppCaches) && !store.CanAutoCleanSafeItems,
                "Switching drives during a scan never caches partial rows or a stale LastScan");
            check(store.HasActiveDrives && store.Settings.SelectedDrive == alternate,
                "Switching back restores the requested scope so the pending scan is not skipped");

            store.CacheItems.Clear();
            store.DevItems.Clear();
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.Done);
            store.LastScan = DateTime.Now;
            store.CacheItems.Add(new CacheItem
            {
                Entry = new() { Key = "fixture-complete", Tag = "safe" }, Paths = [], Bytes = 3_000_000,
                LastModified = DateTime.Now, CleanupTargets = [new(@"C:\fixture-complete", 3_000_000)]
            });
            store.RefreshAllFilteredViews();
            store.SetDrive(drive);
            await Task.Delay(120);
            check(store.TestHasScopeSnapshot(alternate), "A completed scope is cached when leaving it");
            store.SetDrive(alternate);
            await Task.Delay(120);
            check(store.CacheItems.Any(item => item.Entry.Key == "fixture-complete")
                && store.CachePhase == ScanPhase.Done
                && store.CanViewCleanCategory(CleanCategory.AppCaches)
                && store.CanAutoCleanSafeItems && store.IsCacheFresh(),
                "A completed scope snapshot restores its rows, qualification and freshness");

            // Full regression: a recent complete snapshot exists, then a rescan
            // starts and the drive is switched away and back mid-scan.
            check(store.TestHasScopeSnapshot(alternate) && store.IsCacheFresh(),
                "The completed snapshot is available before the rescan starts");
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Scanning);
            check(!store.TestHasScopeSnapshot(alternate) && !store.IsCacheFresh(),
                "Starting a rescan invalidates the completed scope snapshot immediately");
            store.SetDrive(drive);
            store.SetDrive(alternate);
            await Task.Delay(120);
            check(!store.TestHasScopeSnapshot(alternate) && store.CacheItems.Count == 0
                && store.CachePhase == ScanPhase.NotScanned && store.LastScan is null
                && !store.IsCacheFresh() && store.TestWouldAutoScan
                && !store.CanViewCleanCategory(CleanCategory.AppCaches) && !store.CanAutoCleanSafeItems,
                "An interrupted rescan cannot revive the old snapshot or skip the catch-up scan");
        }
        finally
        {
            store.TestSkipScopeScan = true;
            store.Settings.SelectedDrive = originalDrive;
            store.InvalidateAnalysis();
            store.RefreshDisk();
            store.CacheItems.Clear();
            foreach (var item in originalCache) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned); store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            store.LargePhase = ScanPhase.NotScanned; store.OneDrivePhase = ScanPhase.NotScanned;
            store.UninstallPhase = ScanPhase.NotScanned; store.OptimizationPhase = ScanPhase.NotScanned;
            store.EverythingElsePhase = ScanPhase.NotScanned;
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalPhases[0]); store.TestSetSlotPhase(CleanCategory.DevTools, originalPhases[1]);
            store.LargePhase = originalPhases[2]; store.OneDrivePhase = originalPhases[3];
            store.UninstallPhase = originalPhases[4]; store.OptimizationPhase = originalPhases[5];
            store.EverythingElsePhase = originalPhases[6];
            store.LastScan = originalLastScan;
            store.TestSkipScopeScan = originalSkip;
            store.SaveSettings();
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
        }
    }

    private async Task VerifyLiquidSwitchAsync(Action<bool, string> check)
    {
        var toggle = new ToggleSwitch { Style = (Style)Application.Current.Resources["LiquidSwitch"], OnContent = "", OffContent = "" };
        RootGrid.Children.Add(toggle);
        try
        {
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                toggle.RequestedTheme = theme;
                foreach (bool isOn in new[] { false, true })
                {
                    toggle.IsOn = isOn;
                    await Task.Delay(400);
                    var template = (FrameworkElement)VisualTreeHelper.GetChild(toggle, 0);
                    var track = (Microsoft.UI.Xaml.Shapes.Rectangle)template.FindName(isOn ? "SwitchOnTrack" : "SwitchKnobBounds");
                    var knob = (Border)template.FindName("Knob");
                    uint trackColor = (theme, isOn) switch
                    {
                        (ElementTheme.Light, true) => 0x334155,
                        (ElementTheme.Light, false) => 0xE2E8F0,
                        (ElementTheme.Dark, true) => 0xE6E6E6,
                        _ => 0x525252
                    };
                    uint knobColor = isOn
                        ? (theme == ElementTheme.Dark ? 0x202020u : 0xFFFFFFu)
                        : (theme == ElementTheme.Light ? 0x64748Bu : 0xFFFFFFu);
                    check(((SolidColorBrush)track.Fill).Color == Theme.ThemeBrushes.FromHex(trackColor)
                        && ((SolidColorBrush)knob.Background).Color == Theme.ThemeBrushes.FromHex(knobColor),
                        $"{theme} liquid switch renders its {(isOn ? "on" : "off")} track and knob colors");
                }
            }
        }
        finally { RootGrid.Children.Remove(toggle); }
    }

    private async Task VerifyMotionSettingsAsync(PurgeStore store, Action<bool, string> check)
    {
        var oldPhase = store.CachePhase;
        var oldTab = store.SelectedTab;
        try
        {
            check(Controls.LiquidMotion.TestHasAnimationNotifications && Controls.LiquidMotion.TestHasContrastNotifications,
                "Windows animation and desktop high-contrast notifications are subscribed");
            Controls.LiquidMotion.TestEnabledOverride = true;
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Scanning);
            store.SelectedTab = AppTab.AppCaches;
            UpdateLogoCleaningState();
            await Task.Delay(150);
            var appCachesView = DetailHost.Children.OfType<AppCachesView>().Single();
            var scopeBar = (Controls.DriveScopeBar)appCachesView.FindName("ScopeBar");
            check(_pulsing && scopeBar.TestSpinning, "Scanning starts both motion effects when animations are enabled");
            Controls.LiquidMotion.TestEnabledOverride = false;
            Controls.LiquidMotion.TestNotifySettingsChanged();
            await Task.Delay(150);
            check(!_pulsing && !scopeBar.TestSpinning, "Changing motion settings stops both running effects");
            Controls.LiquidMotion.TestEnabledOverride = true;
            Controls.LiquidMotion.TestNotifySettingsChanged();
            await Task.Delay(150);
            check(_pulsing && scopeBar.TestSpinning, "Motion resumes during the same scan when settings allow it");

            int listeners = Controls.LiquidMotion.TestSubscriberCount;
            var extra = new Controls.DriveScopeBar();
            RootGrid.Children.Add(extra);
            await Task.Delay(150);
            bool attached = Controls.LiquidMotion.TestSubscriberCount == listeners + 1;
            RootGrid.Children.Remove(extra);
            await Task.Delay(150);
            check(attached && Controls.LiquidMotion.TestSubscriberCount == listeners,
                "Unloading a scope bar removes its motion settings subscription");

            int buttonListeners = Controls.LiquidMotion.TestSubscriberCount;
            var extraButton = new Controls.PurgeButton();
            RootGrid.Children.Add(extraButton);
            await Task.Delay(150);
            bool buttonAttached = Controls.LiquidMotion.TestSubscriberCount == buttonListeners + 1;
            RootGrid.Children.Remove(extraButton);
            await Task.Delay(150);
            check(buttonAttached && Controls.LiquidMotion.TestSubscriberCount == buttonListeners,
                "Unloading a purge button removes its theme settings subscription");
        }
        finally
        {
            Controls.LiquidMotion.TestEnabledOverride = null;
            store.TestSetSlotPhase(CleanCategory.AppCaches, oldPhase);
            store.SelectedTab = oldTab;
            Controls.LiquidMotion.TestNotifySettingsChanged();
            UpdateLogoCleaningState();
        }
    }

    private static void VerifyActiveCacheFolders(Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("Purge-active-cache-");
        try
        {
            var edge = Directory.CreateDirectory(Path.Combine(root.FullName, "edge"));
            var leaf = Directory.CreateDirectory(Path.Combine(edge.FullName, "nested"));
            string locked = Path.Combine(leaf.FullName, "journal");
            File.WriteAllText(locked, "keep locked content");
            var temp = Directory.CreateDirectory(Path.Combine(root.FullName, "temp"));
            string active = Path.Combine(temp.FullName, "busy"), available = Path.Combine(temp.FullName, "available");
            File.WriteAllText(active, "keep busy content");
            File.WriteAllText(available, "available content");
            CacheItem Item(string key, string folder, string mode) => new()
            {
                Entry = new() { Key = key, Mode = mode, Paths = [folder] }, Paths = [folder], Bytes = 1, LastModified = DateTime.Now
            };
            var scope = new PathScope([root.FullName]);
            var plan = FileDeleter.CreatePlan([Item("edge", edge.FullName, "folder"), Item("user-temp", temp.FullName, "contents")], [], scope);
            var calls = new List<string>();
            FileDeleter.TestMoveDetailed = path =>
            {
                calls.Add(path);
                return path == available ? new(0, false, false) : new(0x7C, false, true);
            };
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            using (new FileStream(active, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var result = FileDeleter.ExecutePlan(plan, scope, new CleanProgress(0));
                check(calls.SequenceEqual([available]) && result is { MovedCount: 1, SkippedCount: 2, FailedCount: 0 }
                    && result.Failures.Any(f => f.Path == locked && f.Kind == CleanFailureKind.SharingSkipped && f.WindowsErrorCode == 32)
                    && result.Failures.Any(f => f.Path == active && f.Kind == CleanFailureKind.SharingSkipped && f.WindowsErrorCode == 32),
                    "Quick protection leaves an Edge folder with a busy child and a busy temp file untouched");
            }
            check(File.ReadAllText(locked) == "keep locked content" && File.ReadAllText(active) == "keep busy content",
                "Protected fixture content is preserved");
            check(FileDeleter.InspectCacheTarget(edge, 0, default, out _, entryLimit: 1)?.Kind == CleanFailureKind.UnverifiedSkipped,
                "Reaching the directory inspection limit keeps the target without claiming a lock");
            Directory.SetLastWriteTimeUtc(edge.FullName, DateTime.UtcNow.AddDays(-2));
            check(FileDeleter.InspectCacheTarget(edge, 24, default, out _)?.Kind == CleanFailureKind.Skipped,
                "A recently changed child preserves an otherwise old temporary directory");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            bool stopped = false;
            try { FileDeleter.InspectCacheTarget(edge, 0, cancelled.Token, out _); }
            catch (OperationCanceledException) { stopped = true; }
            check(stopped, "Directory inspection respects cancellation before touching a target");
        }
        finally
        {
            FileDeleter.TestMoveDetailed = null;
            root.Delete(true);
        }
    }

    private async Task VerifyRunningConfirmationAsync(Action<bool, string> check)
    {
        int closeRequests = 0;
        bool defaultUnchecked = false;
        var app = new RunningAppDetector.RunningAppInfo("Google Chrome", 1, 1);
        var candidate = new DeletionConfirmDialog.Candidate("Google Chrome", "fixture", 1, SafetyLevel.Safe, "chrome");
        try
        {
            DeletionConfirmDialog.TestFindRunning = _ => { var snapshot = new RunningAppDetector.Snapshot(); snapshot.Items.Add(app); return snapshot; };
            DeletionConfirmDialog.TestClose = _ => { closeRequests++; return Task.FromResult(true); };
            DeletionConfirmDialog.TestShow = dlg =>
            {
                var panel = (StackPanel)((ScrollViewer)dlg.Content).Content;
                var warning = panel.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>().First();
                var box = warning.Children.OfType<CheckBox>().Single();
                defaultUnchecked = box.IsChecked == false;
                check(((TextBlock)warning.Children[0]).Text.Contains("可能"), "Association warns only of possible cache use");
                return Task.FromResult(ContentDialogResult.Primary);
            };
            bool continued = await DeletionConfirmDialog.ConfirmAsync(RootGrid.XamlRoot, [candidate]);
            check(defaultUnchecked && continued && closeRequests == 0, "Default confirmation continues without requesting closure");
            DeletionConfirmDialog.TestShow = dlg =>
            {
                var panel = (StackPanel)((ScrollViewer)dlg.Content).Content;
                var warning = panel.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>().First();
                warning.Children.OfType<CheckBox>().Single().IsChecked = true;
                return Task.FromResult(ContentDialogResult.Primary);
            };
            bool requested = await DeletionConfirmDialog.ConfirmAsync(RootGrid.XamlRoot, [candidate]);
            check(requested && closeRequests == 1, "Opt-in requests normal application closure");
            DeletionConfirmDialog.TestShow = _ => Task.FromResult(ContentDialogResult.None);
            bool cancelled = await DeletionConfirmDialog.ConfirmAsync(RootGrid.XamlRoot, [candidate]);
            check(!cancelled && closeRequests == 1, "Cancel does not clean or request closure");

            DeletionConfirmDialog.TestShow = dlg =>
            {
                var panel = (StackPanel)((ScrollViewer)dlg.Content).Content;
                var warning = panel.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>().First();
                warning.Children.OfType<CheckBox>().Single().IsChecked = true;
                return Task.FromResult(ContentDialogResult.Primary);
            };
            check(!await DeletionConfirmDialog.ConfirmAsync(RootGrid.XamlRoot, [candidate], () => false) && closeRequests == 1,
                "Changed scope blocks both close and cleanup");
            DeletionConfirmDialog.TestClose = _ => { closeRequests++; return Task.FromResult(true); };
            int validityChecks = 0;
            check(!await DeletionConfirmDialog.ConfirmAsync(RootGrid.XamlRoot, [candidate], () => ++validityChecks == 1),
                "Changed scope during bounded wait blocks cleanup");

            var selected = new CacheItem { Entry = new() { Key = "chrome" }, Paths = [], Bytes = 1, LastModified = DateTime.Now, IsSelected = true };
            var items = new System.Collections.ObjectModel.ObservableCollection<CacheItem> { selected };
            using (var guard = new ConfirmationGuard(PurgeStore.Shared, () => true))
            {
                guard.Watch(items, selections: true);
                selected.IsSelected = false;
                selected.IsSelected = true;
                check(!guard.IsValid(), "Changing selection invalidates confirmation even if restored");
            }
            using (var guard = new ConfirmationGuard(PurgeStore.Shared, () => true))
            {
                guard.Watch(items, selections: true);
                items.Add(new CacheItem { Entry = new(), Paths = [], Bytes = 1, LastModified = DateTime.Now });
                check(!guard.IsValid(), "Changed target collection invalidates confirmation");
            }
            using (var guard = new ConfirmationGuard(PurgeStore.Shared, () => true))
            {
                PurgeStore.Shared.InvalidateAnalysis();
                check(!guard.IsValid(), "Changed drive or scan scope invalidates confirmation");
            }

            DeletionConfirmDialog.TestFindRunning = _ => new RunningAppDetector.Snapshot();
            DeletionConfirmDialog.TestShow = dlg =>
            {
                var panel = (StackPanel)((ScrollViewer)dlg.Content).Content;
                check(!panel.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>()
                    .Any(p => p.Children.OfType<CheckBox>().Any()), "Files without associated apps have no exit option");
                return Task.FromResult(ContentDialogResult.None);
            };
            await DeletionConfirmDialog.ConfirmAsync(RootGrid.XamlRoot,
                [new("Large file", "fixture", 1, SafetyLevel.Medium)]);

            DeletionConfirmDialog.TestFindRunning = _ =>
            {
                var snapshot = new RunningAppDetector.Snapshot();
                snapshot.Items.AddRange(Enumerable.Range(1, 18).Select(i => new RunningAppDetector.RunningAppInfo("测试软件 " + i, i, i + 1)));
                return snapshot;
            };
            DeletionConfirmDialog.TestShow = async dlg =>
            {
                dlg.MaxWidth = 340; // Exercise a narrow dialog without changing system display settings.
                var showing = dlg.ShowAsync().AsTask();
                await Task.Delay(400);
                var panel = (StackPanel)((ScrollViewer)dlg.Content).Content;
                var warning = panel.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>().First();
                var list = warning.Children.OfType<ScrollViewer>().Single();
                var names = (StackPanel)list.Content;
                check(names.Children.Count == 18 && ((TextBlock)names.Children[17]).Text.Contains("18 个进程，19 个窗口"),
                    "Complete long list includes software and instance/window counts");
                check(dlg.DefaultButton == ContentDialogButton.Primary && list.IsTabStop && list.ScrollableHeight > 0,
                    "Continue is default and long list can receive focus and scroll");
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(dlg);
                var path = Path.Combine(AppData.Folder, "task58-confirmation-zh.png");
                using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
                using (var random = stream.AsRandomAccessStream())
                {
                    var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, random);
                    encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                        (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
                    await encoder.FlushAsync();
                }
                list.ChangeView(null, list.ScrollableHeight, null, true);
                await Task.Delay(100);
                check(list.VerticalOffset > 0, "Long list scrolls to the final software");
                dlg.Hide();
                return await showing;
            };
            await DeletionConfirmDialog.ConfirmAsync(RootGrid.XamlRoot, [candidate]);

            DeletionConfirmDialog.TestFindRunning = _ => { var snapshot = new RunningAppDetector.Snapshot(); snapshot.Items.Add(app); return snapshot; };
            int realCloseCalls = 0;
            DeletionConfirmDialog.TestClose = _ => { realCloseCalls++; return Task.FromResult(true); };
            DeletionConfirmDialog.TestShow = async dlg =>
            {
                var showing = dlg.ShowAsync().AsTask();
                await Task.Delay(300);
                var panel = (StackPanel)((ScrollViewer)dlg.Content).Content;
                var warning = panel.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>().First();
                var box = warning.Children.OfType<CheckBox>().Single();
                var boxPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(box);
                ((Microsoft.UI.Xaml.Automation.Provider.IToggleProvider)boxPeer).Toggle();
                IEnumerable<DependencyObject> Descendants(DependencyObject parent)
                {
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                    {
                        var child = VisualTreeHelper.GetChild(parent, i);
                        yield return child;
                        foreach (var nested in Descendants(child)) yield return nested;
                    }
                }
                var button = Descendants(dlg).OfType<Button>().First(b => b.Content?.ToString()?.StartsWith("移入回收站") == true);
                var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(button);
                ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer).Invoke();
                return await showing;
            };
            check(await DeletionConfirmDialog.ConfirmAsync(RootGrid.XamlRoot, [candidate]) && realCloseCalls == 1,
                "Actual Chinese checkbox and Move to Recycle Bin button invoke the opt-in request");

        }
        finally
        {
            DeletionConfirmDialog.TestFindRunning = null;
            DeletionConfirmDialog.TestShow = null;
            DeletionConfirmDialog.TestClose = null;
        }
    }

    private static async Task VerifyTemporaryCleanupPreviewAsync(Action<bool, string> check)
    {
        using var files = new CancellationTokenSource();
        var root = Directory.CreateTempSubdirectory("Purge-temp-preview-");
        var group = root.CreateSubdirectory("large");
        var excluded = group.CreateSubdirectory("excluded");
        var changed = Path.Combine(group.FullName, "changed.txt");
        var recent = Path.Combine(group.FullName, "recent.txt");
        var locked = Path.Combine(group.FullName, "locked.txt");
        var excludedFile = Path.Combine(excluded.FullName, "keep.txt");
        var redirected = Path.Combine(group.FullName, "redirected");
        const int fileCount = 6100;
        var old = DateTime.UtcNow.AddDays(-2);
        void WriteOld(string path)
        {
            File.WriteAllText(path, "fixture");
            File.SetLastWriteTimeUtc(path, old);
        }
        try
        {
            for (int i = 0; i < fileCount; i++) WriteOld(Path.Combine(group.FullName, $"{i}.tmp"));
            WriteOld(changed); WriteOld(locked); WriteOld(excludedFile);
            File.WriteAllText(recent, "recent");
            using var junction = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe", Arguments = $"/d /c mklink /J \"{redirected}\" \"{excluded.FullName}\"",
                CreateNoWindow = true, UseShellExecute = false,
            })!;
            await junction.WaitForExitAsync();
            if (junction.ExitCode != 0) throw new InvalidOperationException("Could not create the isolated junction fixture");
            Directory.SetLastWriteTimeUtc(group.FullName, old);
            var item = new CacheItem
            {
                Entry = new() { Key = "user-temp", DisplayNameEn = "Temporary files", Mode = "contents",
                    Paths = [root.FullName], MinAgeHours = 24 },
                Paths = [root.FullName], Bytes = fileCount * 7, LastModified = old,
            };
            var scope = new PathScope([root.FullName], [excluded.FullName]);
            using var held = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);
            var preview = await FileDeleter.PlanTemporaryAsync(item, scope, files.Token);
            check(preview.Targets.Count == fileCount + 1 && preview.Targets.All(t => t.Info is FileInfo),
                "Manual temporary cleanup previews individual files even above the old folder inspection cap");
            check(preview.Failures.Any(f => f.Path == locked) && preview.Failures.Any(f => f.Path == recent) &&
                preview.Failures.Any(f => f.Path == excluded.FullName) && preview.Failures.Any(f => f.Path == redirected),
                "Preview identifies the locked, recent, excluded and redirected entries");

            File.Delete(changed);
            WriteOld(changed);
            var unexpected = Path.Combine(group.FullName, "appeared-after-preview.txt");
            WriteOld(unexpected);
            var plan = FileDeleter.CreatePlan([item], [], scope, temporary: preview);
            var moved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            FileDeleter.TestMoveDetailed = path =>
            {
                moved.Add(path);
                return new(0, false, false);
            };
            var run = new CleanProgress(0);
            var outcome = await FileDeleter.ExecutePlanAsync(plan, scope, run);
            check(outcome.MovedCount == fileCount && outcome.FreedBytes == fileCount * 7 &&
                !moved.Contains(changed) && !moved.Contains(unexpected) && !moved.Contains(excludedFile) &&
                run.Snapshot is { Processed: fileCount + 1, Total: fileCount + 1 },
                "Execution reuses the preview, verifies replacement identity and settles the fixed progress total");
            check(Directory.Exists(group.FullName) && File.Exists(recent) && File.Exists(locked) && File.Exists(excludedFile),
                "Temporary files that fail a check and their containing folders stay in place");
            var groups = CleanResultText.SummarizeRetained(outcome.Failures).ToList();
            check(groups.Any(g => g.Reason == CleanRetentionReason.RecentlyModified && g.KnownBytes == 6) &&
                groups.Any(g => g.Reason == CleanRetentionReason.ProtectedLocation && g.UnknownSizes == 2) &&
                groups.Any(g => g.Reason == CleanRetentionReason.ChangedAfterPreview),
                "Retained summaries preserve reasons and separate known and unknown sizes");
        }
        finally
        {
            FileDeleter.TestMoveDetailed = null;
            if (Directory.Exists(redirected)) Directory.Delete(redirected);
            root.Delete(true);
        }
    }

    private async Task VerifyTemporaryReviewDialogAsync(Action<bool, string> check)
    {
        const string tempKey = "user-temp";
        var item = new CacheItem
        {
            Entry = new() { Key = tempKey, DisplayNameEn = "Temporary files", Tag = "safe", Mode = "contents" },
            Paths = [@"C:\fixture"], Bytes = 2_600_000_000, LastModified = DateTime.Now,
        };
        var preserved = new CleanFailure(@"C:\fixture\kept.txt", "", CleanFailureKind.Skipped, Bytes: 7,
            RetentionReason: CleanRetentionReason.RecentlyModified);
        var review = new TaskCompletionSource<FileDeleter.TemporaryCleanupPlan?>();
        try
        {
            DeletionConfirmDialog.TestFindRunning = _ => new RunningAppDetector.Snapshot();
            DeletionConfirmDialog.TestShow = async dialog =>
            {
                var showing = dialog.ShowAsync().AsTask();
                await Task.Delay(250);
                var panel = (StackPanel)((ScrollViewer)dialog.Content).Content;
                var reviewPanel = panel.Children.OfType<Border>().Select(border => border.Child).OfType<StackPanel>().Single();
                check(dialog is { IsPrimaryButtonEnabled: false, DefaultButton: ContentDialogButton.Close } &&
                    reviewPanel.Children.OfType<TextBlock>().Any(text => text.Text == "正在检查临时文件…"),
                    "Temporary confirmation blocks the action while checking and defaults to cancel");
                review.TrySetResult(new(item, [], [preserved], 0));
                await Task.Delay(200);
                check(!dialog.IsPrimaryButtonEnabled && reviewPanel.Children.OfType<TextBlock>().Any(text => text.Text == "扫描到 2.6 GB") &&
                    reviewPanel.Children.OfType<TextBlock>().Any(text => text.Text.Contains("近期修改")),
                    "All-retained review uses Chinese scanned size and retention reasons without enabling cleanup");
                dialog.Hide();
                return await showing;
            };
            var accepted = await DeletionConfirmDialog.ConfirmAsync(RootGrid.XamlRoot,
                [new("临时文件", @"C:\fixture", item.Bytes, SafetyLevel.Safe, tempKey)], () => true, _ => review.Task);
            check(!accepted && PurgeStore.Shared.Mode == CleanupMode.Careful && !PurgeStore.Shared.ShowCelebration,
                "Closing an empty temporary review cancels without cleaning or changing mode");
            int handlersBefore = ModeSwitchedHandlerCount(PurgeStore.Shared);
            DeletionConfirmDialog.TestShow = _ => Task.FromResult(ContentDialogResult.None);
            Exception? previewFailure = null;
            try
            {
                await DeletionConfirmDialog.ConfirmAsync(RootGrid.XamlRoot,
                    [new("临时文件", @"C:\fixture", item.Bytes, SafetyLevel.Safe, tempKey)], () => true,
                    _ => Task.FromException<FileDeleter.TemporaryCleanupPlan?>(new InvalidOperationException("fixture preview failure")));
            }
            catch (Exception ex) { previewFailure = ex; }
            check(previewFailure is InvalidOperationException
                && ModeSwitchedHandlerCount(PurgeStore.Shared) == handlersBefore
                && PurgeStore.Shared.Mode == CleanupMode.Careful && !PurgeStore.Shared.ShowCelebration,
                "A throwing temporary preview unsubscribes mode invalidation and disposes its cancellation source");
        }
        finally
        {
            DeletionConfirmDialog.TestShow = null;
            DeletionConfirmDialog.TestFindRunning = null;
        }
    }

    private async Task VerifyTemporaryAppCachesFlowAsync(PurgeStore store, Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("Purge-temp-app-caches-");
        var folder = root.CreateSubdirectory("cached");
        var oldFile = Path.Combine(folder.FullName, "old.txt");
        var newFile = Path.Combine(folder.FullName, "recent.txt");
        File.WriteAllText(oldFile, "old");
        File.WriteAllText(newFile, "recent");
        DateTime old = DateTime.UtcNow.AddDays(-2);
        File.SetLastWriteTimeUtc(oldFile, old);
        Directory.SetLastWriteTimeUtc(folder.FullName, old);
        var item = new CacheItem
        {
            Entry = new() { Key = "user-temp", DisplayNameEn = "Temporary files", Tag = "safe", Mode = "contents",
                Paths = [root.FullName], MinAgeHours = 24 },
            Paths = [root.FullName], Bytes = 9, LastModified = old, IsSelected = true,
        };
        CleanOutcome? priorOutcome = store.LastCleanOutcome;
        string? moved = null;
        try
        {
            foreach (var cache in store.CacheItems) cache.IsSelected = false;
            store.CacheItems.Add(item);
            DeletionConfirmDialog.TestFindRunning = _ => new RunningAppDetector.Snapshot();
            DeletionConfirmDialog.TestShow = async dialog =>
            {
                var showing = dialog.ShowAsync().AsTask();
                for (int i = 0; i < 80 && !dialog.IsPrimaryButtonEnabled; i++) await Task.Delay(50);
                var panel = (StackPanel)((ScrollViewer)dialog.Content).Content;
                var reviewPanel = panel.Children.OfType<Border>().Select(border => border.Child).OfType<StackPanel>().Single();
                bool ready = dialog.IsPrimaryButtonEnabled && reviewPanel.Children.OfType<TextBlock>()
                    .Any(text => text.Text.Contains("预计移入回收站 1 项"));
                check(ready, ready ? "The real application-cache action previews only the eligible temporary file"
                    : "The real application-cache action previews only the eligible temporary file" +
                      $" [primary={dialog.IsPrimaryButtonEnabled};cleaning={store.IsCleaning};scanning={store.IsScanning};active={store.ActiveClean is not null};mode={store.Mode};rev={store.ModeRevision};panel={string.Join("|", reviewPanel.Children.OfType<TextBlock>().Select(t => t.Text))}]");
                if (!ready) { dialog.Hide(); return await showing; }
                var primary = FindButton(dialog, "移入回收站");
                if (primary is null) { dialog.Hide(); return await showing; }
                Invoke(primary);
                return await showing;
            };
            FileDeleter.TestMoveDetailed = path =>
            {
                if (!string.Equals(path, oldFile, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Only the reviewed, disposable test file may reach the mover");
                moved = path;
                return new(0, false, false);
            };
            store.SelectedTab = AppTab.AppCaches;
            await Task.Delay(200);
            var view = (FrameworkElement)DetailHost.Children.Single();
            var button = (Button)view.FindName("BtnCleanSelected");
            check(CleanSubpageBar.Visibility == Visibility.Visible && TxtSubpageCategory.Text == "应用缓存"
                && button.IsEnabled && Equals(button.Content, "检查并清理"),
                "Chinese Application Caches shows Check and clean for a selected temporary-file row");
            Invoke(button);
            for (int i = 0; i < 120 && !store.ShowCelebration; i++) await Task.Delay(75);
            check(moved == oldFile && store.LastCleanOutcome is { MovedCount: 1, FreedBytes: 3 } &&
                store.ShowCelebration && File.Exists(newFile),
                "Confirming uses the reviewed file list and shows the result while keeping the recently modified file");
        }
        finally
        {
            FileDeleter.TestMoveDetailed = null;
            DeletionConfirmDialog.TestShow = null;
            DeletionConfirmDialog.TestFindRunning = null;
            store.DismissCelebration();
            store.LastCleanOutcome = priorOutcome;
            store.CacheItems.Remove(item);
            store.SelectedTab = AppTab.Overview;
            root.Delete(true);
        }

        static void Invoke(Button button)
        {
            var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(button);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer).Invoke();
        }
        static Button? FindButton(DependencyObject parent, string label)
        {
            if (parent is Button button && Equals(button.Content, label)) return button;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                if (FindButton(VisualTreeHelper.GetChild(parent, i), label) is { } found) return found;
            return null;
        }
    }

    private async Task VerifyEntryPointsAsync(PurgeStore store, Action<bool, string> check)
    {
        var cache = new CacheItem { Entry = new() { Key = "chrome", Tag = "safe", DisplayNameEn = "Fixture Chrome" },
            Paths = [Path.Combine(Path.GetTempPath(), "fixture-cache")], Bytes = 1234, LastModified = DateTime.Now, IsSelected = true };
        var dev = new DevItem { Id = "dev-vscode", Title = "Fixture Code", Subtitle = "fixture", Explanation = "fixture",
            Paths = [Path.Combine(Path.GetTempPath(), "fixture-dev")], Bytes = 1234, LastModified = DateTime.Now,
            Level = SafetyLevel.Safe, Section = DevSectionKind.GlobalCache, IsSelected = true };
        var large = new LargeFileItem { FullPath = Path.Combine(Path.GetTempPath(), "fixture-large"), Name = "fixture",
            FolderDisplay = "fixture", Bytes = 1, LastModified = DateTime.Now, Category = LargeFileCategory.Other, IsSelected = true };
        var cloud = new OneDriveFileItem { FullPath = Path.Combine(Path.GetTempPath(), "fixture-cloud"), Name = "fixture",
            FolderDisplay = "fixture", Bytes = 1, LastModified = DateTime.Now, Category = LargeFileCategory.Other, IsSelected = true };
        int dialogs = 0, closes = 0;
        string[] seenKeys = [];
        bool hasExitOption = false;
        try
        {
            store.CacheItems.Add(cache); store.DevItems.Add(dev);
            store.LargeFileItems.Add(large); store.OneDriveItems.Add(cloud);
            store.TestPublishCleanSlot(CleanCategory.DevGlobalCaches);
            store.TestPublishCleanSlot(CleanCategory.DevDeep);
            store.RefreshAllFilteredViews();
            DeletionConfirmDialog.TestFindRunning = keys =>
            {
                seenKeys = keys.ToArray();
                var snapshot = new RunningAppDetector.Snapshot();
                if (seenKeys.Length > 0) snapshot.Items.Add(new("Fixture App", 1, 1));
                return snapshot;
            };
            DeletionConfirmDialog.TestClose = _ => { closes++; return Task.FromResult(true); };
            DeletionConfirmDialog.TestShow = dlg =>
            {
                dialogs++;
                var outer = (ScrollViewer)dlg.Content;
                var content = outer.Content;
                var warning = content is Border b ? (StackPanel)b.Child :
                    ((StackPanel)content).Children.OfType<Border>().Select(x => x.Child).OfType<StackPanel>().FirstOrDefault();
                hasExitOption = warning?.Children.OfType<ScrollViewer>().Any() == true;
                return Task.FromResult(ContentDialogResult.None);
            };
            async Task Invoke(AppTab tab, string buttonName)
            {
                store.SelectedTab = tab;
                await Task.Delay(120);
                var view = (FrameworkElement)DetailHost.Children.Single();
                var button = (Button)view.FindName(buttonName);
                check(button.IsEnabled, tab + " action is enabled for fixture selection");
                var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(button);
                ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer).Invoke();
                await Task.Delay(100);
            }
            await Invoke(AppTab.AppCaches, "BtnCleanSelected");
            check(dialogs == 1 && seenKeys.SequenceEqual(["chrome"]) && hasExitOption, "App Caches action shows its associated application");
            await Invoke(AppTab.DevTools, "CleanSelectedBtn");
            check(dialogs == 2 && seenKeys.SequenceEqual(["dev-vscode"]) && hasExitOption, "Dev Tools action shows its associated application");
            await Invoke(AppTab.LargeFiles, "CleanSelectedBtn");
            check(dialogs == 3 && seenKeys.Length == 0 && !hasExitOption, "Large Files has no exit action without associations");
            await Invoke(AppTab.OneDrive, "CleanSelectedBtn");
            check(dialogs == 4 && seenKeys.Length == 0 && !hasExitOption && closes == 0,
                "OneDrive has no exit action without associations; cancellation sends no requests");
        }
        finally
        {
            DeletionConfirmDialog.TestFindRunning = null;
            DeletionConfirmDialog.TestShow = null;
            DeletionConfirmDialog.TestClose = null;
            store.CacheItems.Remove(cache); store.DevItems.Remove(dev);
            store.LargeFileItems.Remove(large); store.OneDriveItems.Remove(cloud);
            store.SelectedTab = AppTab.Overview;
        }
    }

    private async Task VerifyAutomaticCleanupAsync(PurgeStore store, Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("Purge-automatic-fixture-");
        var originalSettings = AppData.Load<AppSettings>("settings.json");
        var originalHistory = AppData.Load<HistoryLog>("history.json");
        var originalEntries = CacheCatalog.TestEntries;
        var originalCaches = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalCachePhase = store.CachePhase;
        var originalDevPhase = store.DevPhase;
        var originalVolumePolicy = CarefulRecycleAdapter.TestVolumePolicyProbe;
        var originalUsage = CarefulRecycleAdapter.TestRecycleBinUsageProbe;
        var originalOperation = CarefulRecycleAdapter.TestRecycleOperation;
        try
        {
            CatalogEntry Entry(string key, string folder, bool manualOnly = false, string mode = "folder")
            {
                string path = Directory.CreateDirectory(Path.Combine(root.FullName, folder)).FullName;
                File.WriteAllBytes(Path.Combine(path, "fixture.cache"), new byte[80_000]);
                return new() { Key = key, Tag = "safe", Paths = [path], ManualOnly = manualOnly, Mode = mode };
            }

            var edge = Entry("edge", "edge");
            var shader = Entry("gpu-driver-cache", "shader", manualOnly: true, mode: "contents");
            var temp = Entry("user-temp", "temp", mode: "contents");
            string available = Path.Combine(temp.Paths.Single(), "fixture.cache");
            var entries = new[] { edge, shader, temp };
            CacheCatalog.TestEntries = entries;
            store.CacheItems.Clear();
            store.DevItems.Clear();
            foreach (var entry in entries)
                store.CacheItems.Add(new CacheItem { Entry = entry, Paths = entry.Paths, Bytes = 80_000, LastModified = DateTime.Now,
                    CleanupTargets = [new(entry.Paths[0], 80_000)] });
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
            AutomaticCleanupPolicy.TestEdgeActivity = () => EdgeActivity.Running;
            store.RefreshAutomaticCleanupEstimate();
            check(store.SafeBytes == 80_000 && store.SafeCount == 1,
                "The estimate excludes active Edge and manual-only graphics caches");

            var calls = new List<string>();
            FileDeleter.TestMoveDetailed = path =>
            {
                calls.Add(path);
                return path == available ? new(0, false, false) : new(0x7C, false, true);
            };
            int prompts = 0, closeRequests = 0;
            DeletionConfirmDialog.TestShow = _ => { prompts++; return Task.FromResult(ContentDialogResult.None); };
            DeletionConfirmDialog.TestClose = _ => { closeRequests++; return Task.FromResult(false); };
            var wasOutcome = store.LastCleanOutcome;
            store.SelectedTab = AppTab.Overview;
            await Task.Delay(120);
            var view = DetailHost.Children.OfType<OverviewView>().Single();
            var button = (Button)view.FindName("BtnCleanSafe");
            var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(button);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer).Invoke();
            for (int i = 0; i < 150 && (ReferenceEquals(wasOutcome, store.LastCleanOutcome) || store.ActiveClean is not null); i++)
                await Task.Delay(20);
            bool overviewCleanOk = calls.SequenceEqual([available]) && prompts == 0 && closeRequests == 0
                && store.LastCleanOutcome is { MovedCount: 1, SkippedCount: 1 } ran
                && ran.Failures.Single().Kind == CleanFailureKind.AppInUseSkipped;
            check(overviewCleanOk, overviewCleanOk
                ? "Overview quick cleanup defers active Edge, omits graphics and continues without a prompt"
                : "Overview quick cleanup defers active Edge, omits graphics and continues without a prompt" +
                  $" [calls={string.Join(",", calls)};last={(store.LastCleanOutcome is null ? "null" : $"{store.LastCleanOutcome.MovedCount}/{store.LastCleanOutcome.Failures.Count}")};prompts={prompts};closes={closeRequests};enabled={button.IsEnabled};canAuto={store.CanAutoCleanSafeItems};cleaning={store.IsCleaning};scanning={store.IsScanning}]");
            var text = (TextBlock)CelebrationControl.FindName("TxtFailureSummary");
            check(text.Text == "Microsoft Edge 正在运行，已保留它的缓存。",
                "Quick cleanup explains an active browser separately from a file lock");
            store.DismissCelebration();

            var rootDrive = Path.GetPathRoot(root.FullName)!;
            var devItems = await DevScanner.ScanAsync(null, new HashSet<string>(), 0, [], [rootDrive],
                CancellationToken.None, globalCachesOnly: true);
            AppData.Save("settings.json", new AppSettings { SelectedDrive = rootDrive, Language = "zh",
                ExcludedPaths = devItems.SelectMany(item => item.Paths).ToList() });
            var legacySettings = AppData.Load<AppSettings>("settings.json");
            var legacyNode = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(legacySettings))!.AsObject();
            legacyNode["EmptyRecycleBinAfterCleaning"] = true;
            File.WriteAllText(Path.Combine(AppData.Folder, "settings.json"), legacyNode.ToJsonString());
            calls.Clear();
            RecycleBin.TestEmptyAsync = _ => throw new InvalidOperationException("Auto-empty is retired");
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 4096);
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);
            CarefulRecycleAdapter.TestRecycleOperation = path =>
            {
                calls.Add(path);
                return path == available
                    ? new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "")
                    : new CarefulRecycleResult(false, false, CarefulRecycleError.RecycleTargetNotInRecycleBin,
                        unchecked((int)0x80004005), "The recycled item could not be verified in the Recycle Bin");
            };
            await SystemIntegration.RunHeadlessScheduledCleanAsync();
            var scheduled = AppData.Load<HistoryLog>("history.json").Entries.FirstOrDefault();
            check(calls.SequenceEqual([available]) && scheduled is { Trigger: "scheduled", ItemCount: 1, SkippedCount: 1,
                    RecycleBinEmptied: false, RecycleBinEmptyRequested: false, Action: CleanAction.RecycleBin }
                && scheduled.Failures.Single().Kind == CleanFailureKind.AppInUseSkipped
                && scheduled.MovedEstimatedBytes == 80_000 && scheduled.Volumes.Count == 1,
                "Scheduled cleanup protects active Edge and manual graphics, ignores legacy auto-empty config and recycles only");

            var edgeItem = new CacheItem { Entry = edge, Paths = edge.Paths, Bytes = 80_000, LastModified = DateTime.Now };
            var scope = new PathScope([root.FullName]);
            AutomaticCleanupPolicy.TestEdgeActivity = () => EdgeActivity.Idle;
            var plan = await FileDeleter.PlanAsync([edgeItem], [], scope, automatic: true);
            AutomaticCleanupPolicy.TestEdgeActivity = () => EdgeActivity.Running;
            calls.Clear();
            var late = await FileDeleter.ExecutePlanAsync(plan, scope, new CleanProgress(0));
            check(late.Failures.Single().Kind == CleanFailureKind.AppInUseSkipped && calls.Count == 0,
                "Edge starting after the cleanup plan was prepared still protects its cache");
            AutomaticCleanupPolicy.TestEdgeActivity = () => EdgeActivity.Unknown;
            var uncertain = await FileDeleter.PlanAsync([edgeItem], [], scope, automatic: true);
            check(uncertain.Targets.Count == 0 && uncertain.Failures.Single().Kind == CleanFailureKind.UnverifiedSkipped,
                "An unidentifiable Edge owner defers its cache without claiming a lock");
        }
        finally
        {
            FileDeleter.TestMoveDetailed = null;
            CarefulRecycleAdapter.TestVolumePolicyProbe = originalVolumePolicy;
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = originalUsage;
            CarefulRecycleAdapter.TestRecycleOperation = originalOperation;
            DeletionConfirmDialog.TestShow = null;
            DeletionConfirmDialog.TestClose = null;
            AutomaticCleanupPolicy.TestEdgeActivity = null;
            CacheCatalog.TestEntries = originalEntries;
            store.DismissCelebration();
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalCachePhase);
            store.TestSetSlotPhase(CleanCategory.DevTools, originalDevPhase);
            RecycleBin.TestEmptyAsync = null;
            store.RefreshAutomaticCleanupEstimate();
            AppData.Save("settings.json", originalSettings);
            AppData.Save("history.json", originalHistory);
            root.Delete(true);
        }
    }

    private async Task VerifyManualCleanupFilterAsync(PurgeStore store, Action<bool, string> check)
    {
        var original = store.CacheItems.ToArray();
        var originalFilter = store.CurrentFilter;
        var originalTheme = RootGrid.RequestedTheme;
        var originalLanguage = Loc.CurrentLanguage;
        var originalSize = AppWindow.Size;
        CacheItem Item(string key, string path, long bytes) => new()
        {
            Entry = CacheCatalog.Entries.Single(entry => entry.Key == key), Paths = [path], Bytes = bytes, LastModified = DateTime.Now
        };
        var safe = Item("edge", @"C:\fixture\Edge\Cache", 231_000_000);
        var manual = Item("directx-shader-cache", @"C:\fixture\D3DSCache", 202_000_000);
        var checkFirst = Item("windows-update-download", @"C:\fixture\WindowsUpdate\Download", 50_000_000);
        static Windows.UI.Color ColorOf(Brush brush) => ((SolidColorBrush)brush).Color;
        static bool ContrastAtLeast(Brush foreground, Brush background, double minimum = 4.5) =>
            foreground is SolidColorBrush fg && background is SolidColorBrush bg
            && Contrast(ColorOf(fg), ColorOf(bg)) >= minimum;
        static Windows.UI.Color Composite(Windows.UI.Color top, Windows.UI.Color bottom)
        {
            double alpha = top.A / 255.0;
            byte Channel(byte upper, byte lower) => (byte)Math.Round(upper * alpha + lower * (1 - alpha));
            return Windows.UI.Color.FromArgb(255, Channel(top.R, bottom.R), Channel(top.G, bottom.G), Channel(top.B, bottom.B));
        }
        static IReadOnlyList<Windows.UI.Color> BrushColors(Brush? brush) => brush switch
        {
            SolidColorBrush solid => [solid.Color],
            LinearGradientBrush gradient => gradient.GradientStops.Select(stop => stop.Color).ToArray(),
            RadialGradientBrush radial => radial.GradientStops.Select(stop => stop.Color).ToArray(),
            _ => []
        };
        static double WorstContrast(Windows.UI.Color foreground, IReadOnlyList<Windows.UI.Color> backgrounds) =>
            backgrounds.Count == 0 ? 0 : backgrounds.Min(background => Contrast(foreground, background));
        static T? FindDescendant<T>(DependencyObject? parent) where T : DependencyObject
        {
            if (parent is null) return null;
            if (parent is T match) return match;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                if (FindDescendant<T>(VisualTreeHelper.GetChild(parent, i)) is { } found) return found;
            return null;
        }
        static T? FindNamed<T>(DependencyObject? parent, string name) where T : FrameworkElement
        {
            if (parent is null) return null;
            if (parent is T match && match.Name == name) return match;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                if (FindNamed<T>(VisualTreeHelper.GetChild(parent, i), name) is { } found) return found;
            return null;
        }
        try
        {
            store.SetLanguage("zh");
            RootGrid.RequestedTheme = ElementTheme.Light;
            store.CacheItems.Clear();
            foreach (var item in new[] { safe, manual, checkFirst }) store.CacheItems.Add(item);
            store.SetFilter(SafetyFilter.Safe);

            void Invoke(Button button)
            {
                var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(button);
                ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer).Invoke();
            }

            store.SelectedTab = AppTab.AppCaches;
            await Task.Delay(220);
            var view = DetailHost.Children.OfType<AppCachesView>().Single();
            var list = (ListView)view.FindName("ItemsList");
            var tabSafe = (Button)view.FindName("TabSafeBtn");
            var tabCheck = (Button)view.FindName("TabCheckBtn");
            var tabManual = (Button)view.FindName("TabManualBtn");
            var tabWell = (Grid)view.FindName("TabWell");
            var tabScroller = (ScrollViewer)view.FindName("TabScroller");
            var tabSelection = view.FindName("TabSelection") as PurgeWin.Controls.LiquidSelection;
            var btnClean = (Button)view.FindName("BtnCleanSelected");
            var chkSelectAll = (CheckBox)view.FindName("ChkSelectAll");
            var layerHintButton = (Button)view.FindName("BtnLayerHint");
            var layerHintIcon = (FontIcon)view.FindName("LayerHintIcon");
            var txtSelectionSummary = (TextBlock)view.FindName("TxtSelectionSummary");
            var cmbSort = (ComboBox)view.FindName("CmbSort");
            string LayerHint() => ToolTipService.GetToolTip(layerHintButton) as string ?? "";

            FrameworkElement? Row(CacheItem item) =>
                ((list.ContainerFromItem(item) as ListViewItem)?.ContentTemplateRoot as FrameworkElement);
            Border? Badge(CacheItem item, string name) => Row(item)?.FindName(name) as Border;
            void RefreshLayout()
            {
                view.UpdateLayout();
                list.UpdateLayout();
            }
            async Task SaveScreenshotAsync(string name)
            {
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(view);
                using var stream = new FileStream(Path.Combine(AppData.Folder, name), FileMode.Create);
                using var random = stream.AsRandomAccessStream();
                var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, random);
                encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                    (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
                await encoder.FlushAsync();
            }

            check(tabSafe is { IsEnabled: true, Visibility: Visibility.Visible }
                && tabCheck is { IsEnabled: true, Visibility: Visibility.Visible }
                && tabManual is { IsEnabled: true, Visibility: Visibility.Visible }
                && tabWell?.Background is not null && tabSelection is not null,
                "App Caches exposes three enabled liquid-glass segmented tabs");
            check(store.CurrentFilter == SafetyFilter.Safe && store.FilteredCacheItems.SequenceEqual([safe])
                && Equals(tabSafe.Content, $"可放心清理 (1 · {ByteFormatter.Format(safe.Bytes)})")
                && Equals(tabCheck.Content, "清理前确认 (1)")
                && Equals(tabManual.Content, "需要手动处理 (1)")
                && LayerHint().Contains("自动重建")
                && AutomationProperties.GetName(layerHintButton) == LayerHint()
                && AutomationProperties.GetHelpText(layerHintButton) == LayerHint()
                && txtSelectionSummary.Visibility == Visibility.Collapsed && txtSelectionSummary.Text == ""
                && AutomationProperties.GetName(cmbSort) == "排序方式",
                "Safe to clean is the default tab with per-layer counts, capacity and guidance in its info tooltip");

            await Task.Delay(120);
            RefreshLayout();
            var safeRoot = Row(safe);
            var safeCheckBox = FindDescendant<CheckBox>(safeRoot);
            var safeBadge = Badge(safe, "SafeStatusBadge");
            check(safeRoot is not null && safeCheckBox is not null,
                "Safe items render a selection checkbox");
            check(safe.IsSafe && safe.IsSafeBadge && safeBadge is not null && safeBadge.Visibility == Visibility.Collapsed,
                "Safe tab omits the repeated green safe badge because every row in this view is safe");
            var safeManualBadge = FindNamed<Border>(safeRoot, "ManualStatusBadge");
            check(safeManualBadge is null || !safeManualBadge.IsLoaded || safeManualBadge.Visibility != Visibility.Visible,
                "Safe items do not load the manual cleanup badge");
            check(btnClean.Visibility == Visibility.Visible && chkSelectAll.Visibility == Visibility.Visible,
                "Safe tab keeps batch controls visible");

            store.SelectAll(true);
            check(safe.IsSelected && !manual.IsSelected && store.SelectedCount == 1,
                "Select all on the safe tab selects only safe items");

            Invoke(tabCheck);
            await Task.Delay(140);
            RefreshLayout();
            check(store.FilteredCacheItems.SequenceEqual([checkFirst])
                && LayerHint().Contains("确认") && AutomationProperties.GetName(layerHintButton) == LayerHint()
                && layerHintIcon.Foreground is SolidColorBrush checkHintFg
                && checkHintFg.Color == PurgeWin.Theme.ThemeBrushes.Get("InfoIconInk", false).Color
                && btnClean.Visibility == Visibility.Visible && chkSelectAll.Visibility == Visibility.Visible,
                "Check first tab filters its layer, explains the confirmation in its tooltip, and keeps batch controls");
            var checkRoot = Row(checkFirst);
            var checkCheckBox = FindDescendant<CheckBox>(checkRoot);
            var checkBadge = Badge(checkFirst, "CheckStatusBadge");
            var checkExplanation = checkRoot?.FindName("TxtExplanation") as TextBlock;
            var expectedCheckFill = PurgeWin.Theme.ThemeBrushes.Get("StatusCheckFill", false);
            var expectedCheckText = PurgeWin.Theme.ThemeBrushes.Get("StatusCheckText", false);
            check(checkCheckBox is not null && checkBadge?.Background is SolidColorBrush cbg && cbg.Color == expectedCheckFill.Color
                && checkBadge.Child is TextBlock { Foreground: SolidColorBrush cfg } && cfg.Color == expectedCheckText.Color
                && ContrastAtLeast(cfg, cbg) && checkExplanation is { Visibility: Visibility.Visible }
                && !string.IsNullOrWhiteSpace(checkExplanation.Text),
                "Check first items render amber confirmation badges, checkboxes and their reason");
            store.SelectAll(true);
            check(safe.IsSelected && checkFirst.IsSelected && !manual.IsSelected && store.SelectedCount == 2,
                "Select all on the check-first tab adds only selectable items");
            int confirmDialogs = 0;
            var priorOutcome = store.LastCleanOutcome;
            DeletionConfirmDialog.TestFindRunning = _ => new RunningAppDetector.Snapshot();
            DeletionConfirmDialog.TestShow = _ => { confirmDialogs++; return Task.FromResult(ContentDialogResult.None); };
            try
            {
                await Task.Delay(60);
                check(btnClean.IsEnabled, "Check first selection enables the existing confirmation action");
                Invoke(btnClean);
                await Task.Delay(140);
                check(confirmDialogs == 1 && !store.IsCleaning && ReferenceEquals(store.LastCleanOutcome, priorOutcome),
                    "Check first uses the existing confirmation dialog and cancelling cleans nothing");
            }
            finally
            {
                DeletionConfirmDialog.TestFindRunning = null;
                DeletionConfirmDialog.TestShow = null;
            }

            manual.IsSelected = true;
            check(!manual.IsSelected && store.SelectedCount == 2,
                "Manual-only items reject programmatic selection");
            var earlySelected = new CacheItem
            {
                IsSelected = true,
                Entry = new() { Key = "directx-shader-cache", ManualOnly = true },
                Paths = [], Bytes = 0, LastModified = DateTime.Now
            };
            check(!earlySelected.IsSelected,
                "Manual-only items reject selection even when IsSelected is initialized before Entry");
            foreach (var item in store.CacheItems) item.IsSelected = false;

            Invoke(tabManual);
            await Task.Delay(160);
            RefreshLayout();
            check(store.FilteredCacheItems.SequenceEqual([manual])
                && LayerHint() == "以下项目不参与一键/批量清理，请按步骤手动处理。"
                && btnClean.Visibility == Visibility.Collapsed && chkSelectAll.Visibility == Visibility.Collapsed
                && txtSelectionSummary.Visibility == Visibility.Collapsed,
                "Manual cleanup tab hides bulk cleaning controls and explains Option A in its tooltip");
            store.SelectAll(true);
            check(!manual.IsSelected && store.SelectedCount == 0 && store.IsAllSelected != true,
                "Select all on the manual tab selects no manual items");

            var manualRoot = Row(manual);
            var manualCheckBox = FindDescendant<CheckBox>(manualRoot);
            var manualBadge = Badge(manual, "ManualStatusBadge");
            var guidance = manualRoot?.FindName("ManualGuidance") as Border;
            var lblWhat = manualRoot?.FindName("LblManualWhat") as TextBlock;
            var lblSteps = manualRoot?.FindName("LblManualSteps") as TextBlock;
            var lblImpact = manualRoot?.FindName("LblManualImpact") as TextBlock;
            var txtWhat = manualRoot?.FindName("TxtManualWhat") as TextBlock;
            var txtSteps = manualRoot?.FindName("TxtManualSteps") as TextBlock;
            var txtImpact = manualRoot?.FindName("TxtManualImpact") as TextBlock;
            var btnReveal = manualRoot?.FindName("BtnManualReveal") as Button;
            var expectedManualFill = PurgeWin.Theme.ThemeBrushes.Get("StatusManualFill", false);
            var expectedManualText = PurgeWin.Theme.ThemeBrushes.Get("StatusManualText", false);
            check(manualRoot is not null && manualCheckBox is null,
                "Manual-only items render without a selection checkbox");
            check(manualBadge?.Background is SolidColorBrush mbg && mbg.Color == expectedManualFill.Color
                && manualBadge.Child is TextBlock { Foreground: SolidColorBrush mfg } && mfg.Color == expectedManualText.Color
                && ContrastAtLeast(mfg, mbg),
                "Manual cleanup badge uses blue semantic tokens with readable contrast");
            check(guidance is { Visibility: Visibility.Visible } && btnReveal is not null
                && lblWhat?.Text == "这是什么" && lblSteps?.Text == "怎么清理" && lblImpact?.Text == "会影响什么"
                && txtWhat?.Text.Contains("着色器") == true && txtSteps?.Text.Contains("设置") == true
                && txtSteps?.Text.Contains("D3DSCache") == true && txtImpact?.Text.Contains("重新编译") == true
                && txtWhat?.TextWrapping == TextWrapping.Wrap && txtSteps?.TextWrapping == TextWrapping.Wrap
                && txtImpact?.TextWrapping == TextWrapping.Wrap,
                "Manual cleanup card shows the three-step guidance in Chinese");
            check(btnReveal?.Content is StackPanel revealPanel
                && revealPanel.Children.OfType<TextBlock>().Any(text => text.Text == "打开所在位置"),
                "Manual cleanup open-location button is labeled");

            foreach (var (language, labelWhat, labelSteps, labelImpact, labelOpen, tabPrefix, hintPart, labelExclude, labelSort) in new[]
            {
                ("en", "What is this", "How to clean", "What it affects", "Open location", "Manual cleanup (1 · ", "not included in one-click or batch cleaning", "Exclude from scans", "Sort by:"),
                ("fr", "De quoi s'agit-il", "Comment nettoyer", "Ce que cela affecte", "Ouvrir l'emplacement", "Nettoyage manuel (1 · ", "nettoyage en un clic", "Exclure des analyses", "Trier par :"),
                ("zh", "这是什么", "怎么清理", "会影响什么", "打开所在位置", "需要手动处理 (1 · ", "不参与一键/批量清理", "从扫描中排除", "排序方式")
            })
            {
                store.SetLanguage(language);
                await Task.Delay(160);
                RefreshLayout();
                var localizedRoot = Row(manual);
                var stepsText = localizedRoot?.FindName("TxtManualSteps") as TextBlock;
                var impactText = localizedRoot?.FindName("TxtManualImpact") as TextBlock;
                var whatText = localizedRoot?.FindName("TxtManualWhat") as TextBlock;
                var open = localizedRoot?.FindName("BtnManualReveal") as Button;
                var exclude = localizedRoot?.FindName("BtnExclude") as Button;
                var tabContent = tabManual.Content?.ToString() ?? "";
                check(localizedRoot?.FindName("LblManualWhat") is TextBlock lw && lw.Text == labelWhat
                    && localizedRoot.FindName("LblManualSteps") is TextBlock ls && ls.Text == labelSteps
                    && localizedRoot.FindName("LblManualImpact") is TextBlock li && li.Text == labelImpact
                    && open is not null && open.Content is StackPanel panel && panel.Children.OfType<TextBlock>().Any(t => t.Text == labelOpen)
                    && AutomationProperties.GetName(open) == labelOpen
                    && exclude is not null && AutomationProperties.GetName(exclude) == labelExclude
                    && AutomationProperties.GetName(cmbSort) == labelSort
                    && tabContent.StartsWith(tabPrefix) && tabContent.Contains(ByteFormatter.Format(manual.Bytes))
                    && LayerHint().Contains(hintPart)
                    && AutomationProperties.GetName(layerHintButton) == LayerHint()
                    && !string.IsNullOrWhiteSpace(whatText?.Text) && !string.IsNullOrWhiteSpace(stepsText?.Text)
                    && !string.IsNullOrWhiteSpace(impactText?.Text) && stepsText.Text.Contains("D3DSCache"),
                    $"Manual guidance, tab labels, automation names and hint refresh live in {language}");
            }

            store.SetLanguage("zh");
            await Task.Delay(140);
            foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light })
            {
                RootGrid.RequestedTheme = theme;
                await Task.Delay(240);
                RefreshLayout();
                var isDark = theme == ElementTheme.Dark;
                var themeManualRoot = Row(manual);
                var themeBadge = themeManualRoot?.FindName("ManualStatusBadge") as Border;
                var themeGuidance = themeManualRoot?.FindName("ManualGuidance") as Border;
                var themeSteps = themeManualRoot?.FindName("TxtManualSteps") as TextBlock;
                var themeLabel = themeManualRoot?.FindName("LblManualSteps") as TextBlock;
                var expectedFill = PurgeWin.Theme.ThemeBrushes.Get("StatusManualFill", isDark);
                var expectedText = PurgeWin.Theme.ThemeBrushes.Get("StatusManualText", isDark);
                var expectedBody = PurgeWin.Theme.ThemeBrushes.Get("TextSecondary", isDark);
                var expectedSurface = PurgeWin.Theme.ThemeBrushes.Get("FillSecondary", isDark);
                var expectedTabForeground = PurgeWin.Theme.ThemeBrushes.Get("TextPrimary", isDark);
                var surfaceColor = PurgeWin.Theme.ThemeBrushes.Get("SurfaceBase", isDark).Color;
                var wellBackgrounds = BrushColors(tabWell?.Background)
                    .Select(well => Composite(well, surfaceColor)).ToArray();
                var selectedBackgrounds = BrushColors(FindNamed<Border>(tabSelection, "Marker")?.Background)
                    .SelectMany(segment => wellBackgrounds.Select(well => Composite(segment, well))).ToArray();
                check(themeBadge?.Background is SolidColorBrush tbg && tbg.Color == expectedFill.Color
                    && themeBadge.Child is TextBlock { Foreground: SolidColorBrush tfg } && tfg.Color == expectedText.Color
                    && ContrastAtLeast(tfg, tbg),
                    $"Manual cleanup badge uses its {theme} color with readable contrast");
                var expectedHintInk = PurgeWin.Theme.ThemeBrushes.Get("InfoIconInk", isDark);
                check(layerHintIcon.Foreground is SolidColorBrush hfg && hfg.Color == expectedHintInk.Color
                    && ContrastAtLeast(hfg, PurgeWin.Theme.ThemeBrushes.Get("SurfaceBase", isDark)),
                    $"Manual cleanup hint uses its {theme} color with readable contrast");
                check(tabSafe.Foreground is SolidColorBrush tsafe && tsafe.Color == expectedTabForeground.Color
                    && tabCheck.Foreground is SolidColorBrush tcheck && tcheck.Color == expectedTabForeground.Color
                    && tabManual.Foreground is SolidColorBrush tmanual && tmanual.Color == expectedTabForeground.Color
                    && wellBackgrounds.Length > 0 && selectedBackgrounds.Length > 0
                    && new[] { tsafe.Color, tcheck.Color, tmanual.Color }.All(foreground =>
                        WorstContrast(foreground, wellBackgrounds) >= 4.5
                        && WorstContrast(foreground, selectedBackgrounds) >= 4.5),
                    $"Layered tabs keep readable TextPrimary contrast over composited glass in {theme}");
                check(themeGuidance?.Background is SolidColorBrush gbg && gbg.Color == expectedSurface.Color
                    && themeSteps?.Foreground is SolidColorBrush stepsFg && stepsFg.Color == expectedBody.Color
                    && themeLabel?.Foreground is SolidColorBrush labelFg && labelFg.Color == expectedText.Color
                    && ContrastAtLeast(stepsFg, gbg) && ContrastAtLeast(labelFg, gbg),
                    $"Manual guidance body remains readable in {theme}");
                var themeRevealButton = themeManualRoot?.FindName("BtnManualReveal") as Button;
                var themeRevealIcon = themeRevealButton is null ? null : FindDescendant<FontIcon>(themeRevealButton);
                var themeRevealText = themeRevealButton is null ? null : FindDescendant<TextBlock>(themeRevealButton);
                check(themeRevealButton?.Foreground is SolidColorBrush revealFg && revealFg.Color == expectedText.Color
                    && themeRevealIcon is not null
                    && themeRevealIcon.ReadLocalValue(IconElement.ForegroundProperty) == DependencyProperty.UnsetValue
                    && themeRevealIcon.Foreground is SolidColorBrush revealIconFg && revealIconFg.Color == expectedText.Color
                    && themeRevealText is not null
                    && themeRevealText.ReadLocalValue(TextBlock.ForegroundProperty) == DependencyProperty.UnsetValue
                    && themeRevealText.Foreground is SolidColorBrush revealTextFg && revealTextFg.Color == expectedText.Color,
                    $"Manual cleanup button children inherit the semantic button foreground in {theme}");
                await SaveScreenshotAsync($"manual-cleanup-{theme}.png");
            }

            foreach (int width in new[] { 1040, 860 })
            {
                AppWindow.Resize(new(width, 800));
                await Task.Delay(320);
                RefreshLayout();
                var tabsIntrinsic = tabSafe.ActualWidth >= tabSafe.DesiredSize.Width - 1
                    && tabCheck.ActualWidth >= tabCheck.DesiredSize.Width - 1
                    && tabManual.ActualWidth >= tabManual.DesiredSize.Width - 1
                    && tabSafe.ActualWidth > 0 && tabCheck.ActualWidth > 0 && tabManual.ActualWidth > 0;
                check(tabsIntrinsic && (tabScroller.ExtentWidth <= tabScroller.ViewportWidth + 1 || tabScroller.ScrollableWidth > 0),
                    $"Layered tabs retain full labels without squeezing at {width}px");
                var widthRoot = Row(manual);
                var widthSteps = widthRoot?.FindName("TxtManualSteps") as TextBlock;
                var widthImpact = widthRoot?.FindName("TxtManualImpact") as TextBlock;
                var widthGuidance = widthRoot?.FindName("ManualGuidance") as Border;
                double RightEdge(FrameworkElement element) =>
                    element.TransformToVisual(view).TransformPoint(new Windows.Foundation.Point(element.ActualWidth, 0)).X;
                check(widthSteps is { ActualWidth: > 80, ActualHeight: > 0 } && widthImpact is { ActualWidth: > 80, ActualHeight: > 0 }
                    && RightEdge(widthSteps) <= view.ActualWidth + 1 && RightEdge(widthImpact) <= view.ActualWidth + 1
                    && widthGuidance is { ActualWidth: > 0 } && RightEdge(widthGuidance) <= view.ActualWidth + 1,
                    $"Manual cleanup guidance stays inside the card without clipping at {width}px");
                await SaveScreenshotAsync($"manual-cleanup-{width}.png");
            }

            store.SetLanguage("fr");
            await Task.Delay(180);
            AppWindow.Resize(new(860, 800));
            await Task.Delay(320);
            RefreshLayout();
            var frenchWidths = tabSafe.ActualWidth >= tabSafe.DesiredSize.Width - 1
                && tabCheck.ActualWidth >= tabCheck.DesiredSize.Width - 1
                && tabManual.ActualWidth >= tabManual.DesiredSize.Width - 1;
            check(frenchWidths && (tabScroller.ExtentWidth <= tabScroller.ViewportWidth + 1 || tabScroller.ScrollableWidth > 0),
                "French layered tabs remain unsqueezed at 860px");
            await SaveScreenshotAsync("manual-cleanup-fr-860.png");

            foreach (var (language, revealLabel, excludeLabel, sortLabel, selectPrefix) in new[]
            {
                ("zh", "打开所在位置", "从扫描中排除", "排序方式", "选择 "),
                ("en", "Open location", "Exclude from scans", "Sort by:", "Select "),
                ("fr", "Ouvrir l'emplacement", "Exclure des analyses", "Trier par :", "Sélectionner ")
            })
            {
                store.SetLanguage(language);
                await Task.Delay(160);
                if (store.CurrentFilter != SafetyFilter.ManualOnly)
                {
                    Invoke(tabManual);
                    await Task.Delay(220);
                }
                RefreshLayout();
                var manualContainer = list.ContainerFromItem(manual) as ListViewItem;
                var switchingManualRoot = Row(manual);
                var switchingReveal = switchingManualRoot?.FindName("BtnManualReveal") as Button;
                var switchingExclude = switchingManualRoot?.FindName("BtnExclude") as Button;
                check(switchingManualRoot is not null && switchingReveal is not null
                    && AutomationProperties.GetName(switchingReveal) == revealLabel
                    && switchingReveal.Content is StackPanel switchingPanel
                    && switchingPanel.Children.OfType<TextBlock>().Any(text => text.Text == revealLabel)
                    && switchingExclude is not null && AutomationProperties.GetName(switchingExclude) == excludeLabel
                    && AutomationProperties.GetName(cmbSort) == sortLabel
                    && txtSelectionSummary.Visibility == Visibility.Collapsed,
                    $"Manual cleanup row actions and sort expose localized automation names in {language}");

                Invoke(tabSafe);
                await Task.Delay(240);
                RefreshLayout();
                var reusedSafeRoot = Row(safe);
                var reusedSafeContainer = list.ContainerFromItem(safe) as ListViewItem;
                var reusedSafeCheckBox = FindDescendant<CheckBox>(reusedSafeRoot);
                var reusedSafeBadge = reusedSafeRoot?.FindName("SafeStatusBadge") as Border;
                var reusedManualBadge = FindNamed<Border>(reusedSafeRoot, "ManualStatusBadge");
                var reusedManualGuidance = FindNamed<Border>(reusedSafeRoot, "ManualGuidance");
                var reusedReveal = reusedSafeRoot?.FindName("BtnReveal") as Button;
                var reusedExclude = reusedSafeRoot?.FindName("BtnExclude") as Button;
                var reusedRevealIcon = reusedReveal is null ? null : FindDescendant<FontIcon>(reusedReveal);
                var reusedExcludeIcon = reusedExclude is null ? null : FindDescendant<FontIcon>(reusedExclude);
                check(store.CurrentFilter == SafetyFilter.Safe
                    && store.FilteredCacheItems.SequenceEqual([safe])
                    && reusedSafeContainer is not null && ReferenceEquals(reusedSafeContainer, manualContainer)
                    && reusedSafeRoot is not null
                    && reusedSafeCheckBox is { IsLoaded: true }
                    && AutomationProperties.GetName(reusedSafeCheckBox).StartsWith(selectPrefix, StringComparison.Ordinal)
                    && reusedSafeBadge is not null && reusedSafeBadge.Visibility == Visibility.Collapsed
                    && (reusedManualBadge is null || !reusedManualBadge.IsLoaded || reusedManualBadge.Visibility != Visibility.Visible)
                    && (reusedManualGuidance is null || !reusedManualGuidance.IsLoaded || reusedManualGuidance.Visibility != Visibility.Visible)
                    && reusedReveal is not null && AutomationProperties.GetName(reusedReveal) == revealLabel
                    && reusedReveal.Foreground is SolidColorBrush reusedRevealFg
                    && reusedRevealIcon is not null
                    && reusedRevealIcon.ReadLocalValue(IconElement.ForegroundProperty) == DependencyProperty.UnsetValue
                    && reusedRevealIcon.Foreground is SolidColorBrush reusedRevealIconFg
                    && reusedRevealIconFg.Color == reusedRevealFg.Color
                    && reusedExclude is not null && AutomationProperties.GetName(reusedExclude) == excludeLabel
                    && reusedExclude.Foreground is SolidColorBrush reusedExcludeFg
                    && reusedExcludeIcon is not null
                    && reusedExcludeIcon.ReadLocalValue(IconElement.ForegroundProperty) == DependencyProperty.UnsetValue
                    && reusedExcludeIcon.Foreground is SolidColorBrush reusedExcludeIconFg
                    && reusedExcludeIconFg.Color == reusedExcludeFg.Color
                    && txtSelectionSummary.Visibility == Visibility.Collapsed
                    && btnClean.Visibility == Visibility.Visible && chkSelectAll.Visibility == Visibility.Visible,
                    $"ManualOnly to Safe reuses the ListView container and refreshes localized names in {language}");

                Invoke(tabCheck);
                await Task.Delay(240);
                RefreshLayout();
                var reusedCheckRoot = Row(checkFirst);
                var reusedCheckContainer = list.ContainerFromItem(checkFirst) as ListViewItem;
                var reusedCheckBox = FindDescendant<CheckBox>(reusedCheckRoot);
                var reusedCheckBadge = reusedCheckRoot?.FindName("CheckStatusBadge") as Border;
                var reusedCheckGuidance = FindNamed<Border>(reusedCheckRoot, "ManualGuidance");
                check(store.CurrentFilter == SafetyFilter.CheckFirst
                    && store.FilteredCacheItems.SequenceEqual([checkFirst])
                    && reusedCheckContainer is not null && ReferenceEquals(reusedCheckContainer, reusedSafeContainer)
                    && reusedCheckRoot is not null
                    && reusedCheckBox is { IsLoaded: true }
                    && AutomationProperties.GetName(reusedCheckBox).StartsWith(selectPrefix, StringComparison.Ordinal)
                    && reusedCheckBadge is { Visibility: Visibility.Visible }
                    && (reusedCheckGuidance is null || !reusedCheckGuidance.IsLoaded
                        || reusedCheckGuidance.Visibility != Visibility.Visible)
                    && LayerHint().Contains("确认")
                    && txtSelectionSummary.Visibility == Visibility.Collapsed,
                    $"Safe to CheckFirst keeps reusing the ListView container in {language}");
            }
        }
        finally
        {
            AppWindow.Resize(originalSize);
            RootGrid.RequestedTheme = originalTheme;
            store.CacheItems.Clear();
            foreach (var item in original) store.CacheItems.Add(item);
            store.SetFilter(originalFilter);
            store.SetLanguage(originalLanguage);
            store.SelectedTab = AppTab.Overview;
        }
    }

    private async Task VerifyMixedResultsAsync(PurgeStore store, Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory("Purge-task57-");
        var archive = Directory.CreateTempSubdirectory("Purge-task57-archive-");
        try
        {
            var files = Enumerable.Range(0, 32).Select(i => Path.Combine(folder.FullName, $"fixture-{i:D2}")).ToArray();
            foreach (var file in files) File.WriteAllText(file, "fixture");
            var unknown = Path.Combine(archive.FullName, "unknown");
            File.WriteAllText(unknown, "fixture");
            var item = new CacheItem { Entry = new() { Key = "chrome", DisplayNameEn = "Cache", Mode = "contents", Paths = [folder.FullName] },
                Paths = [folder.FullName], Bytes = 0, LastModified = DateTime.Now };
            var scope = new PathScope([folder.FullName, archive.FullName]);
            var plan = FileDeleter.CreatePlan([item], [("unknown", unknown)], scope);
            FileDeleter.TestMoveDetailed = path =>
            {
                if (path == unknown || files.Take(23).Contains(path)) return new(0x20, false, true);
                if (files.Skip(23).Take(8).Contains(path)) return new(0x7C, false, true);
                File.Move(path, Path.Combine(archive.FullName, "moved"));
                return new(0, false, false);
            };
            var run = new CleanProgress(0);
            var result = FileDeleter.ExecutePlan(plan, scope, run);
            check(result.MovedCount == 1 && result.FailedCount == 32 && result.SkippedCount == 0
                && result.Failures.Count(f => f.WindowsErrorCode == 0x20 && f.SourceName == "Google Chrome") == 23
                && result.Failures.Count(f => f.WindowsErrorCode == 0x7C && f.Kind == CleanFailureKind.MoveError) == 8
                && result.Moves?.Single().SourceName == "Google Chrome"
                && File.Exists(unknown) && File.Exists(Path.Combine(archive.FullName, "moved"))
                && run.Snapshot.Processed == 33, "Mixed 23 sharing and 8 0x7C failures keep processing remaining targets");
            store.LastCleanOutcome = result;
            store.ShowCelebration = true;
            var summary = (TextBlock)CelebrationControl.FindName("TxtFailureSummary");
            check(summary.Text.Contains("正在使用") && summary.Text.Contains("移入回收站")
                && summary.Text.Count(c => c == '。') == 1 && !summary.Text.Contains("0x7C") && !summary.Text.Contains("fixture-"),
                "Mixed outcomes explain known causes in one plain Chinese sentence");
            Loc.SetLanguage("en");
            check(summary.Text.Contains("files are in use") && !summary.Text.Contains("0x7C"), "English summary is concise");
            Loc.SetLanguage("fr");
            check(summary.Text.Contains("fichiers sont utilisés") && !summary.Text.Contains("0x7C"), "French summary is concise");
            var oldHistory = System.Text.Json.JsonSerializer.Deserialize<HistoryLog>("{\"Entries\":[{\"Skipped\":[\"old detail\"]}]}");
            var newHistory = System.Text.Json.JsonSerializer.Deserialize<HistoryLog>(System.Text.Json.JsonSerializer.Serialize(new HistoryLog
                { Entries = [new HistoryEntry { Failures = result.Failures.ToList(), SkippedCount = 22, FailedCount = 5 }] }));
            check(oldHistory?.Entries[0].Skipped.Single() == "old detail" && oldHistory.Entries[0].Failures.Count == 0
                && newHistory?.Entries[0].Failures.Count(f => f.WindowsErrorCode == 0x7C) == 8
                && newHistory.Entries[0].SkippedCount == 22 && newHistory.Entries[0].FailedCount == 5,
                "Old history loads and new history retains structured error codes");
            var unattendedFolder = Directory.CreateDirectory(Path.Combine(folder.FullName, "unattended"));
            var unattendedBad = Path.Combine(unattendedFolder.FullName, "blocked");
            var unattendedGood = Path.Combine(unattendedFolder.FullName, "good");
            File.WriteAllText(unattendedBad, "fixture");
            File.WriteAllText(unattendedGood, "fixture");
            var unattendedItem = new CacheItem { Entry = new() { Key = "chrome", Mode = "contents", Paths = [unattendedFolder.FullName] },
                Paths = [unattendedFolder.FullName], Bytes = 0, LastModified = DateTime.Now };
            FileDeleter.TestMoveDetailed = path =>
            {
                if (path == unattendedBad) return new(0x20, false, true);
                File.Move(path, Path.Combine(archive.FullName, "unattended-good"));
                return new(0, false, false);
            };
            var unattended = await FileDeleter.CleanAsync([unattendedItem], scope: scope);
            check(unattended.MovedCount == 1 && unattended.Failures.Single().Kind == CleanFailureKind.Sharing
                && File.Exists(unattendedBad), "Noninteractive cleanup continues after a sharing failure without closing apps");
        }
        finally
        {
            FileDeleter.TestMoveDetailed = null;
            store.ShowCelebration = false;
            store.LastCleanOutcome = null;
            Loc.SetLanguage("zh");
            folder.Delete(true);
            archive.Delete(true);
        }
    }

    private async Task VerifyResultLayoutAsync(PurgeStore store, Action<bool, string> check)
    {
        var issues = new List<CleanFailure>();
        issues.AddRange(Enumerable.Range(0, 3).Select(i => new CleanFailure($@"C:\fixture\edge-{i}", "", CleanFailureKind.MoveError, 0x7C, "Microsoft Edge", "edge", true)));
        issues.AddRange(Enumerable.Range(0, 22).Select(i => new CleanFailure($@"C:\fixture\gpu-{i}", "", CleanFailureKind.SharingSkipped, 0x20, "显卡驱动缓存", "gpu-driver-cache", true)));
        var partialMove = new CleanFailure(@"C:\fixture\gpu-folder", "", CleanFailureKind.MoveError, 0x7C, "显卡驱动缓存", "gpu-driver-cache", true, true);
        issues.Add(partialMove);
        issues.Add(new CleanFailure(@"C:\fixture\temp", "", CleanFailureKind.MoveError, 0x7C, "临时文件", "user-temp", true));
        var volume = new VolumeSpaceDelta(@"C:\", @"\\?\Volume{fixture}\", 7, 1_000_000, 1_000_000 + 287_000_000);
        var result = new CleanOutcome(287_000_000, 99, [], issues, SkippedCount: 22, FailedCount: 5,
            Action: CleanAction.RecycleBin, MovedEstimatedBytes: 287_000_000, Volumes: [volume]);
        try
        {
            Loc.SetLanguage("zh");
            store.LastCleanOutcome = result;
            store.ShowCelebration = true;
            var summary = (TextBlock)CelebrationControl.FindName("TxtFailureSummary");
            var counts = (TextBlock)CelebrationControl.FindName("TxtItemCount");
            var subtitle = (TextBlock)CelebrationControl.FindName("TxtSubtitle");
            var disposition = (TextBlock)CelebrationControl.FindName("TxtDisposition");
            var volumeSpace = (TextBlock)CelebrationControl.FindName("TxtVolumeSpace");
            check(CelebrationControl.FindName("BtnUncleanedItems") is Button
                { Visibility: Visibility.Visible, Content: "查看详情" } && summary.Visibility == Visibility.Visible,
                "Failure sentence and the shared details action are visible");
            check(counts.Text.Contains("已清理 99 项") && counts.Text.Contains("跳过 22 项") && counts.Text.Contains("未清理 4 项")
                && counts.Text.Contains("1 项结果未完全确认")
                && subtitle.Text.Contains("估算") && disposition.Text.Contains("已移入回收站 99 项")
                && disposition.Text.Contains("估算大小 287 MB") && volumeSpace.Visibility == Visibility.Visible
                && volumeSpace.Text.Contains("目标盘可用空间实测变化") && volumeSpace.Text.Contains("+287 MB")
                && volumeSpace.Text.Contains("并发写入") && summary.Text.Contains("正在使用")
                && summary.Text.Contains("可能已移入") && !summary.Text.Contains("0x7C")
                && CelebrationControl.FindName("TxtStatus") is null,
                "Mixed result separates estimated movement, counts, partial outcomes and measured volume change");
            async Task Capture(string name)
            {
                await Task.Delay(250);
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(CelebrationControl);
                using var stream = new FileStream(Path.Combine(AppData.Folder, name), FileMode.Create);
                using var random = stream.AsRandomAccessStream();
                var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, random);
                encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                    (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
                await encoder.FlushAsync();
            }
            await Capture("cleanup-result-mixed.png");
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                CelebrationControl.RequestedTheme = theme;
                CelebrationControl.Width = 360;
                await Capture($"task59-{theme}-narrow.png");
                check(CelebrationControl.ActualWidth <= 360 && summary.ActualWidth > 0 && counts.ActualWidth > 0
                    && disposition.ActualWidth > 0 && volumeSpace.ActualWidth > 0,
                    $"{theme} narrow result remains laid out");
            }
            foreach (var lang in new[] { "en", "fr", "zh" })
            {
                Loc.SetLanguage(lang);
                await Capture($"task59-{lang}-narrow.png");
                string expectedReason = lang switch { "en" => "files are in use", "fr" => "fichiers sont utilisés", _ => "正在使用" };
                string expectedCount = lang switch { "en" => "99 items cleaned", "fr" => "99 éléments nettoyés", _ => "已清理 99 项" };
                string expectedDisposition = lang switch
                {
                    "en" => "Moved 99 item(s) to Recycle Bin",
                    "fr" => "99 élément(s) déplacé(s) vers la Corbeille",
                    _ => "已移入回收站 99 项"
                };
                string expectedVolume = lang switch
                {
                    "en" => "Measured free-space change",
                    "fr" => "Variation mesurée",
                    _ => "目标盘可用空间实测变化"
                };
                check(summary.Text.Contains(expectedReason) && counts.Text.Contains(expectedCount)
                    && disposition.Text.Contains(expectedDisposition) && volumeSpace.Text.Contains(expectedVolume)
                    && (lang != "en" || summary.Text.Contains("may have been moved"))
                    && !summary.Text.Contains("0x7C"),
                    $"{lang} uses the plain localized split summary");
            }
            store.ShowCelebration = false;
            store.LastCleanOutcome = new CleanOutcome(0, 0, [], [new("locked", "", CleanFailureKind.SharingSkipped, 0x20)], SkippedCount: 1, FailedCount: 0);
            store.ShowCelebration = true;
            check(counts.Text == "跳过 1 项" && summary.Text == "有些文件正在使用。" && subtitle.Text.Contains("没有项目")
                && disposition.Text.Contains("没有项目")
                && ((TextBlock)CelebrationControl.FindName("TxtFreedBytes")).Visibility == Visibility.Collapsed
                && volumeSpace.Visibility == Visibility.Collapsed,
                "All skipped shows no success icon, misleading size or volume claim");
            store.ShowCelebration = false;
            store.LastCleanOutcome = new CleanOutcome(0, 0, [], [new("failed", "error")], SkippedCount: 0, FailedCount: 1);
            store.ShowCelebration = true;
            check(counts.Text == "未清理 1 项" && subtitle.Text.Contains("没有项目") && summary.Text.Contains("原因不明"),
                "Unknown failures do not guess a cause or display the raw message");
            store.ShowCelebration = false;
            store.LastCleanOutcome = new CleanOutcome(0, 0, [], [], SkippedCount: 1, FailedCount: 0);
            store.ShowCelebration = true;
            check(summary.Visibility == Visibility.Visible && summary.Text.Contains("未通过清理检查"),
                "A skipped item without a failure record gets a plain explanation");
            store.ShowCelebration = false;
            store.LastCleanOutcome = new CleanOutcome(100, 1, [], [], MovedEstimatedBytes: 100,
                Volumes: [new VolumeSpaceDelta(@"C:\", "guid", 1, 1000, 1000)]);
            store.ShowCelebration = true;
            check(subtitle.Text.Contains("尚未释放") && summary.Visibility == Visibility.Collapsed
                && disposition.Text.Contains("已移入回收站 1 项") && volumeSpace.Visibility == Visibility.Visible
                && volumeSpace.Text.Contains(" 0"),
                "Successful Recycle Bin-only result reports zero measured change and hides the failure sentence");
            store.ShowCelebration = false;
            store.LastCleanOutcome = new CleanOutcome(0, 1, [], [], MovedEstimatedBytes: 0,
                Volumes: [new VolumeSpaceDelta(@"D:\", "", 0, null, null)]);
            store.ShowCelebration = true;
            check(volumeSpace.Visibility == Visibility.Visible && volumeSpace.Text.Contains("未能测量")
                && disposition.Text.Contains("已移入回收站 1 项"),
                "An unmeasured target volume stays explicit in the result");
            store.ShowCelebration = false;
            var partialVolume = new VolumeSpaceDelta(@"C:\", @"\\?\Volume{fixture}\", 7, 2_000_000, 2_000_000 + 4096);
            store.LastCleanOutcome = new CleanOutcome(0, 0, [], [partialMove], SkippedCount: 0, FailedCount: 1,
                Action: CleanAction.RecycleBin, Volumes: [partialVolume]);
            store.ShowCelebration = true;
            var partialEntry = new HistoryEntry
            {
                Trigger = "manual", ItemCount = 0, Failures = [partialMove],
                Action = CleanAction.RecycleBin, Volumes = [partialVolume]
            };
            check(summary.Text.Contains("可能已移入") && subtitle.Visibility == Visibility.Visible
                && subtitle.Text.Contains("已确认移入回收站 0 项") && subtitle.Text.Contains("可能已移入回收站")
                && disposition.Text.Contains("已确认移入回收站 0 项") && disposition.Text.Contains("可能已移入回收站")
                && !disposition.Text.Contains("没有项目移入回收站")
                && partialEntry.SummaryText.Contains("已确认移入回收站 0 项")
                && !partialEntry.SummaryText.Contains("没有项目移入回收站")
                && volumeSpace.Visibility == Visibility.Visible && volumeSpace.Text.Contains("+4 KB")
                && volumeSpace.Text.Contains("目标盘可用空间实测变化"),
                "A possible partial move is disclosed without claiming nothing moved and keeps the measured volume change");
            foreach (var (partialLanguage, confirmedText, uncertainText, forbidden) in new[]
            {
                ("en", "Confirmed 0 item(s) moved to the Recycle Bin", "may have been moved", "No items moved"),
                ("fr", "0 élément(s) confirmé(s) déplacé(s) vers la Corbeille", "peut-être été déplacée", "Aucun élément déplacé"),
                ("zh", "已确认移入回收站 0 项", "部分内容可能已移入回收站", "没有项目移入回收站")
            })
            {
                Loc.SetLanguage(partialLanguage);
                check(disposition.Text.Contains(confirmedText) && disposition.Text.Contains(uncertainText)
                    && subtitle.Text.Contains(confirmedText) && subtitle.Text.Contains(uncertainText)
                    && partialEntry.SummaryText.Contains(confirmedText) && partialEntry.SummaryText.Contains(uncertainText)
                    && !disposition.Text.Contains(forbidden) && !subtitle.Text.Contains(forbidden)
                    && !partialEntry.SummaryText.Contains(forbidden)
                    && (partialLanguage != "fr" || !disposition.Text.Any(ch => ch is >= '\u4e00' and <= '\u9fff'))
                    && volumeSpace.Visibility == Visibility.Visible,
                    $"{partialLanguage} partial-move wording confirms zero moves and keeps uncertainty");
            }
            Loc.SetLanguage("zh");
            store.ShowCelebration = false;
            store.LastCleanOutcome = new CleanOutcome(0, 0, [], [partialMove], SkippedCount: 0, FailedCount: 1,
                Action: CleanAction.RecycleBin, Volumes: null);
            store.ShowCelebration = true;
            check(volumeSpace.Visibility == Visibility.Visible && volumeSpace.Text.Contains("未能测量")
                && disposition.Text.Contains("已确认移入回收站 0 项") && !disposition.Text.Contains("没有项目移入回收站"),
                "Zero confirmed moves with a possible partial move keeps the not-measured volume hint visible");
            foreach (var (hintLanguage, notMeasured, confirmed) in new[]
            {
                ("en", "not measured", "Confirmed 0 item(s)"),
                ("fr", "non mesurée", "0 élément(s) confirmé(s)"),
                ("zh", "未能测量", "已确认移入回收站 0 项")
            })
            {
                Loc.SetLanguage(hintLanguage);
                check(volumeSpace.Visibility == Visibility.Visible && volumeSpace.Text.Contains(notMeasured)
                    && disposition.Text.Contains(confirmed),
                    $"{hintLanguage} partial-move outcome with no measured volume shows the unknown hint");
            }
            Loc.SetLanguage("zh");
            store.ShowCelebration = false;
            var longFailures = Enumerable.Range(1, 50).Select(i => new CleanFailure($"fixture-{i}", "error"))
                .Append(partialMove).ToList();
            store.LastCleanOutcome = new CleanOutcome(1024, 1, ["fixture-success"], longFailures, FailedCount: 51);
            store.ShowCelebration = true;
            var saved = new HistoryEntry { ItemCount = 1, Action = CleanAction.RecycleBin, Failures = [.. longFailures] };
            HistoryRetention.TrimEntry(saved);
            var reloaded = System.Text.Json.JsonSerializer.Deserialize<HistoryEntry>(
                System.Text.Json.JsonSerializer.Serialize(saved))!;
            foreach (var (lang, warning, uncertain, failedText) in new[] {
                ("en", "may have been moved", "1 unconfirmed", "50 not cleaned"),
                ("fr", "peut-être été déplacée", "1 résultat(s) non confirmé(s)", "50 non nettoyé(s)"),
                ("zh", "部分内容可能已移入回收站", "1 项结果未完全确认", "未清理 50 项") })
            {
                Loc.SetLanguage(lang);
                check(disposition.Text.Contains(warning) && counts.Text.Contains(uncertain) && counts.Text.Contains(failedText)
                    && reloaded.Failures.Count == 50 && reloaded.SummaryText.Contains(warning),
                    $"{lang} one success and a partial 51st failure survive history truncation and split result counts");
            }
            store.ShowCelebration = false;
            store.LastCleanOutcome = new CleanOutcome(0, 0, [], [], Action: CleanAction.PermanentDelete,
                DeletedCount: 3, DeletedLogicalBytes: 2048);
            store.ShowCelebration = true;
            check(counts.Text.Contains("已永久删除 3 项") && subtitle.Text.Contains("逻辑大小")
                && disposition.Text.Contains("已永久删除 3 项，逻辑大小 2 KB")
                && ((TextBlock)CelebrationControl.FindName("TxtFreedBytes")).Text == "2 KB",
                "Permanent deletion result uses deleted count and logical size");
        }
        finally { CelebrationControl.Width = double.NaN; CelebrationControl.RequestedTheme = ElementTheme.Default; store.ShowCelebration = false; store.LastCleanOutcome = null; Loc.SetLanguage("zh"); }
    }

    private async Task VerifyHistoryFailureDetailsAsync(PurgeStore store, Action<bool, string> check)
    {
        var path = @"C:\fixture\busy-cache";
        var entry = new HistoryEntry { Date = DateTime.Now, Failures = [new(path, "", CleanFailureKind.Sharing, 0x20)] };
        var volumeEntry = new HistoryEntry
        {
            Date = DateTime.Now, Trigger = "scheduled", ItemCount = 0, Action = CleanAction.RecycleBin,
            Failures = [new(@"C:\fixture\partial-folder", "", CleanFailureKind.MoveError, MayBePartial: true)],
            Volumes =
            [
                new VolumeSpaceDelta(@"C:\", @"\\?\Volume{fixture-a}\", 11, 1000, 1000),
                new VolumeSpaceDelta(@"D:\", "", 0, null, null),
                new VolumeSpaceDelta(@"Opera", "", 0, null, null),
                new VolumeSpaceDelta(@"\\server\share\folder", "", 0, null, null),
            ],
        };
        store.History.Entries.Insert(0, entry);
        store.History.Entries.Insert(0, volumeEntry);
        ContentDialog? dialog = null;
        try
        {
            var navPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(NavSettings);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)navPeer).Invoke();
            await Task.Delay(250);
            var list = (ListView)_settingsView!.FindName("HistoryList");
            list.ScrollIntoView(entry);
            await Task.Delay(250);
            var container = (ListViewItem)list.ContainerFromItem(entry);
            var button = FindChild<Button>(container, "HistoryFailureButton");
            check(button is { IsEnabled: true, Visibility: Visibility.Visible } && Equals(button.Content, "查看未清理项"),
                "A cleanup with recorded failures has a localized entry in Settings history");
            if (button is not null)
            {
                button.StartBringIntoView();
                var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(button);
                ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer).Invoke();
                for (int i = 0; i < 20 && dialog is null; i++)
                {
                    await Task.Delay(50);
                    dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
                        .Select(popup => FindChild<ContentDialog>(popup.Child)).FirstOrDefault(popup => popup is not null);
                }
                check(dialog?.Content is ScrollViewer { Content: StackPanel groups } &&
                    groups.Children.OfType<Expander>().Any(group => group.Header.ToString()!.Contains("正在使用") &&
                        group.Content is TextBlock { IsTextSelectionEnabled: true } text &&
                        text.Text.Contains(path) && text.Text.Contains("0x20")),
                    "History groups copyable paths and raw error codes by reason");
                dialog?.Hide();
                await Task.Delay(200);
            }
            var legacy = new HistoryEntry { Skipped = ["old path and error"] };
            check(legacy.FailureDetailsText == "old path and error" && legacy.FailureDetailsVisibility == Visibility.Visible
                && new HistoryEntry().FailureDetailsVisibility == Visibility.Collapsed,
                "Older history keeps its details and successful records hide the action");

            var lifetime = (TextBlock)_settingsView!.FindName("TxtLifetimeTotal");
            check(lifetime.TextWrapping == TextWrapping.Wrap && lifetime.TextTrimming == TextTrimming.None
                && lifetime.Text.Contains("部分实测合计") && lifetime.Text.Contains("3 个未测目标")
                && lifetime.ActualWidth <= RootGrid.ActualWidth,
                "Lifetime history total wraps without ellipsis and keeps every unknown-volume hint");
            ListViewItem? volumeContainer = null;
            list.ScrollIntoView(volumeEntry);
            for (int i = 0; i < 20 && volumeContainer is null; i++)
            {
                await Task.Delay(50);
                volumeContainer = list.ContainerFromItem(volumeEntry) as ListViewItem;
            }
            var volumeBlock = FindChild<TextBlock>(volumeContainer,
                predicate: text => text.Text.Contains("Opera") && text.Text.Contains("未能测量"));
            var summaryBlock = FindChild<TextBlock>(volumeContainer,
                predicate: text => text.Text.Contains("已确认移入回收站 0 项"));
            check(volumeBlock is { TextWrapping: TextWrapping.Wrap, TextTrimming: TextTrimming.None, MaxLines: 0 }
                && volumeBlock.Text.Contains("D:") && volumeBlock.Text.Contains("Opera")
                && volumeBlock.Text.Contains(@"\\server\share\folder") && volumeBlock.Text.Contains("未能测量")
                && summaryBlock is { TextWrapping: TextWrapping.Wrap, TextTrimming: TextTrimming.None }
                && volumeContainer is not null && volumeContainer.ActualWidth <= list.ActualWidth + 1,
                "History volume details wrap without a two-line cap and keep the full unknown-volume text");
        }
        finally
        {
            dialog?.Hide();
            store.History.Entries.Remove(entry);
            store.History.Entries.Remove(volumeEntry);
            store.SelectedTab = AppTab.Overview;
        }

        static T? FindChild<T>(DependencyObject? parent, string? name = null, Func<T, bool>? predicate = null) where T : FrameworkElement
        {
            if (parent is null) return null;
            if (parent is T match && (name is null || match.Name == name) && (predicate is null || predicate(match))) return match;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                if (FindChild<T>(VisualTreeHelper.GetChild(parent, i), name, predicate) is { } child) return child;
            return null;
        }
    }

    private async Task VerifyModeSwitchAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalCaches = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalLarge = store.LargeFileItems.ToArray();
        var originalOneDrive = store.OneDriveItems.ToArray();
        var originalApps = store.InstalledApps.ToArray();
        var originalOrphans = store.OrphanLeftovers.ToArray();
        var originalCli = store.CliTools.ToArray();
        var originalPhases = new[] { store.CachePhase, store.DevPhase, store.LargePhase, store.OneDrivePhase,
            store.UninstallPhase, store.OptimizationPhase, store.EverythingElsePhase };
        var selectedDrive = store.Settings.SelectedDrive;
        var excluded = store.Settings.ExcludedPaths.ToArray();
        var priorOutcome = store.LastCleanOutcome;
        var priorCelebration = store.ShowCelebration;
        var startRevision = store.ModeRevision;
        var cache = new CacheItem
        {
            Entry = new() { Key = "fixture-mode", Tag = "safe", DisplayNameEn = "Mode cache" },
            Paths = [], Bytes = 1_000_000, LastModified = DateTime.Now, IsSelected = true,
            CleanupTargets = [new(@"C:\fixture-mode", 1_000_000)]
        };
        var dev = new DevItem
        {
            Id = "fixture-mode-dev", Title = "Mode dev", Subtitle = "", Explanation = "",
            Paths = [], Bytes = 2_000_000, LastModified = DateTime.Now, Level = SafetyLevel.Safe,
            Section = DevSectionKind.GlobalCache, IsSelected = true
        };
        var large = new LargeFileItem
        {
            FullPath = @"C:\fixture-mode-large", Name = "Fixture large", FolderDisplay = "Fixture",
            Bytes = 3_000_000, LastModified = DateTime.Now, Category = LargeFileCategory.Video, IsSelected = true
        };
        var cloud = new OneDriveFileItem
        {
            FullPath = @"C:\fixture-mode-cloud", Name = "Fixture cloud", FolderDisplay = "Fixture",
            Bytes = 4_000_000, LastModified = DateTime.Now, Category = LargeFileCategory.Document, IsSelected = true
        };
        var leftover = new AppLeftoverItem { Path = @"C:\fixture-leftover", ScopeLabel = "Local", Bytes = 5, IsExactMatch = true, IsSelected = true };
        var app = new InstalledAppItem
        {
            Key = "fixture-mode-app", DisplayName = "Fixture app", Publisher = "", DisplayVersion = "",
            AppBytes = 6_000_000, Leftovers = [leftover], IsSelected = true
        };
        var orphan = new OrphanLeftoverItem
        {
            FolderName = "Fixture orphan", FullPath = @"C:\fixture-orphan", LocationKind = "Local",
            Bytes = 7, LastModified = DateTime.Now, IsSelected = true
        };
        var cli = new CliToolItem { Name = "Fixture CLI", Manager = "npm", Path = @"C:\fixture-cli", Bytes = 8, IsSelected = true };
        int events = 0;
        void OnModeSwitched(object? sender, EventArgs e) => events++;
        try
        {
            check(store.Mode == CleanupMode.Careful && !store.TrySwitchMode((CleanupMode)99),
                "Session starts in Careful mode and rejects undefined modes");

            store.IsCleaning = true;
            check(!store.TrySwitchMode(CleanupMode.Safe) && store.Mode == CleanupMode.Careful,
                "Mode switch is refused while cleaning or waiting for applications");
            store.IsCleaning = false;
            store.TestRefreshingAfterClean = true;
            check(!store.TrySwitchMode(CleanupMode.Safe) && store.Mode == CleanupMode.Careful,
                "Mode switch is refused during post-clean refresh");
            store.TestRefreshingAfterClean = false;
            store.ActiveClean = new CleanProgress(0);
            check(!store.TrySwitchMode(CleanupMode.Safe) && store.Mode == CleanupMode.Careful,
                "Mode switch is refused while a cleanup progress handle remains active");
            store.ActiveClean = null;
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Scanning);
            check(!store.TrySwitchMode(CleanupMode.Safe) && store.Mode == CleanupMode.Careful,
                "Mode switch is refused while a scan is running");
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            store.LargePhase = ScanPhase.NotScanned;
            store.OneDrivePhase = ScanPhase.NotScanned;
            store.UninstallPhase = ScanPhase.NotScanned;
            store.OptimizationPhase = ScanPhase.NotScanned;
            store.EverythingElsePhase = ScanPhase.NotScanned;

            store.CacheItems.Add(cache);
            store.DevItems.Add(dev);
            store.LargeFileItems.Add(large);
            store.OneDriveItems.Add(cloud);
            store.InstalledApps.Add(app);
            store.OrphanLeftovers.Add(orphan);
            store.CliTools.Add(cli);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
            _ = store.SafeBytes;
            store.SetFilter(SafetyFilter.ManualOnly);
            store.SetSort(SortOrder.Name);
            store.DevFilter = DevSectionFilter.ProjectArtifact;
            store.DevSort = SortOrder.DateModified;
            store.LargeCategory = LargeFileCategory.Video;
            store.LargeMinBytes = 50L * 1024 * 1024;
            store.LargeMinAgeDays = 30;
            store.LargeSearchQuery = "fixture";
            store.UninstallSubTab = UninstallerSubTab.Leftovers;
            store.UninstallSearchQuery = "fixture";
            store.UninstallSortOption = AppSortOption.NameAZ;
            store.IsUninstallGridView = false;
            store.OneDriveStateFilter = OneDriveFilter.CloudOnly;
            store.OneDriveSearchQuery = "fixture";
            store.OneDriveSort = SortOrder.Name;
            store.OptimizationSubTab = OptimizationSubTab.Maintenance;
            store.StartupSearchQuery = "fixture";
            store.ShowCelebration = true;
            store.LastCleanOutcome = new CleanOutcome(1, 1, ["fixture"], []);
            store.RefreshAllFilteredViews();
            store.TestCaptureCurrentScopeSnapshot();
            check(store.TestAnyScopeSnapshotHasSelection(),
                "Selected fixtures are present in the captured scope snapshot before switching");
            var resetCount = store.TestSafeEstimateResetCount;
            store.ModeSwitched += OnModeSwitched;
            using (var guard = new ConfirmationGuard(store, () => true))
            {
                check(guard.IsValid(), "Store confirmation guard is valid before the mode switch");
                check(store.TrySwitchMode(CleanupMode.Safe) && store.Mode == CleanupMode.Safe && events == 1
                    && store.ModeRevision == startRevision + 1,
                    "Allowed mode switch emits one event and enters Safe mode");
                check(!guard.IsValid(), "Mode switch invalidates the guard created before it");
                check(store.TestSafeEstimateResetCount == resetCount + 1,
                    "Mode switch clears the cached safe estimate");
                check(!cache.IsSelected && !dev.IsSelected && !large.IsSelected && !cloud.IsSelected
                    && !app.IsSelected && !leftover.IsSelected && !orphan.IsSelected && !cli.IsSelected,
                    "Mode switch clears selections on every full collection including leftovers");
                check(!store.TestAnyScopeSnapshotHasSelection(),
                    "Mode switch clears selections in every drive scope snapshot");
                check(store.CurrentFilter == SafetyFilter.Safe && store.CurrentSort == SortOrder.Largest
                    && store.DevFilter == DevSectionFilter.GlobalCache && store.DevSort == SortOrder.Largest
                    && store.LargeCategory == LargeFileCategory.All && store.LargeMinBytes == 5L * 1024 * 1024
                    && store.LargeMinAgeDays == 0 && store.LargeSearchQuery == ""
                    && store.UninstallSubTab == UninstallerSubTab.InstalledApps && store.UninstallSearchQuery == ""
                    && store.UninstallSortOption == AppSortOption.Largest && store.IsUninstallGridView == false
                    && store.OneDriveStateFilter == OneDriveFilter.All && store.OneDriveSearchQuery == ""
                    && store.OneDriveSort == SortOrder.Largest
                    && store.OptimizationSubTab == OptimizationSubTab.StartupApps && store.StartupSearchQuery == "",
                    "Mode switch resets filters, sorting and searches while keeping the layout preference");
                check(store.Settings.SelectedDrive == selectedDrive
                    && store.Settings.ExcludedPaths.SequenceEqual(excluded),
                    "Mode switch keeps the selected drive and exclusions");
                check(!store.ShowCelebration && store.LastCleanOutcome is null,
                    "Mode switch dismisses the old result overlay and outcome");
                check(store.TrySwitchMode(CleanupMode.Careful) && store.Mode == CleanupMode.Careful && events == 2
                    && store.ModeRevision == startRevision + 2,
                    "Returning to Careful advances ModeRevision monotonically");
                check(!guard.IsValid(), "Careful -> Safe -> Careful round trip leaves the old guard invalid");
                check(store.TrySwitchMode(CleanupMode.Careful) && store.ModeRevision == startRevision + 2 && events == 2,
                    "Selecting the current mode is a no-op");
            }
        }
        finally
        {
            store.ModeSwitched -= OnModeSwitched;
            store.IsCleaning = false;
            store.TestRefreshingAfterClean = false;
            store.ActiveClean = null;
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.LargeFileItems.Clear();
            foreach (var item in originalLarge) store.LargeFileItems.Add(item);
            store.OneDriveItems.Clear();
            foreach (var item in originalOneDrive) store.OneDriveItems.Add(item);
            store.InstalledApps.Clear();
            foreach (var item in originalApps) store.InstalledApps.Add(item);
            store.OrphanLeftovers.Clear();
            foreach (var item in originalOrphans) store.OrphanLeftovers.Add(item);
            store.CliTools.Clear();
            foreach (var item in originalCli) store.CliTools.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned); store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            store.LargePhase = ScanPhase.NotScanned; store.OneDrivePhase = ScanPhase.NotScanned;
            store.UninstallPhase = ScanPhase.NotScanned; store.OptimizationPhase = ScanPhase.NotScanned;
            store.EverythingElsePhase = ScanPhase.NotScanned;
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalPhases[0]); store.TestSetSlotPhase(CleanCategory.DevTools, originalPhases[1]);
            store.LargePhase = originalPhases[2]; store.OneDrivePhase = originalPhases[3];
            store.UninstallPhase = originalPhases[4]; store.OptimizationPhase = originalPhases[5];
            store.EverythingElsePhase = originalPhases[6];
            store.ShowCelebration = priorCelebration;
            store.LastCleanOutcome = priorOutcome;
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
        }
    }

    private async Task VerifySafeModeUiAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalCaches = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalPhases = new[] { store.CachePhase, store.DevPhase, store.LargePhase, store.OneDrivePhase,
            store.UninstallPhase, store.OptimizationPhase, store.EverythingElsePhase };
        var originalFilter = store.CurrentFilter;
        var originalDevFilter = store.DevFilter;
        var originalTab = store.SelectedTab;
        var originalLanguage = Loc.CurrentLanguage;
        var originalAppearance = store.Settings.Appearance;
        var originalMode = store.Mode;
        var originalSize = AppWindow.Size;
        var originalEdge = AutomaticCleanupPolicy.TestEdgeActivity;
        var originalTestEntries = CacheCatalog.TestEntries;
        var originalOutcome = store.LastCleanOutcome;
        var originalShowCelebration = store.ShowCelebration;
        var originalHistory = store.History.Entries.ToList();
        var originalLocalAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        var originalTestShow = DeletionConfirmDialog.TestShow;
        string? sandboxRoot = null;
        CleanProgress? observedRun = null;
        var snapshots = new List<CleanProgressSnapshot>();
        PropertyChangedEventHandler cleanObserver = (_, e) =>
        {
            if (e.PropertyName == nameof(PurgeStore.ActiveClean) && store.ActiveClean is { } run && !ReferenceEquals(run, observedRun))
            {
                observedRun = run;
                run.Observer = state => snapshots.Add(state);
            }
        };
        try
        {
            Loc.SetLanguage("zh");
            Theme.ThemeBrushes.ApplyAppearance("light", this);
            store.SelectedTab = AppTab.Overview;
            if (store.Mode != CleanupMode.Careful && !store.TrySwitchMode(CleanupMode.Careful))
                throw new InvalidOperationException("Fixture could not start in Careful mode.");
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.NotScanned);
            await Task.Delay(220);

            // A. Mode bar switching, cleanup/scan lock and status wording.
            var overview = DetailHost.Children.OfType<OverviewView>().Single();
            var cardWarning = (FontIcon)overview.FindName("PermanentWarning");
            var revisionBefore = store.ModeRevision;
            check(ModeSwitchWell.Visibility == Visibility.Visible
                && Equals(ModeCarefulBtn.Content, "回收站")
                && Equals(ModeSafeBtn.Content, "永久删除")
                && ReferenceEquals(overview.ModeSwitchHost.Child, ModeSwitchWell) && HeaderModeSwitchHost.Child is null
                && ModeHintStrip.Visibility == Visibility.Collapsed && cardWarning.Visibility == Visibility.Collapsed
                && ModeCarefulBtn.IsEnabled && ModeSafeBtn.IsEnabled,
                "Mode bar starts in Careful mode with the default wording and enabled segments");
            store.IsCleaning = true;
            await Task.Delay(140);
            check(!ModeCarefulBtn.IsEnabled && !ModeSafeBtn.IsEnabled && !store.CanSwitchMode
                && !store.TrySwitchMode(CleanupMode.Safe) && store.Mode == CleanupMode.Careful,
                "Mode switch is disabled and refused while cleaning or waiting for apps");
            store.IsCleaning = false;
            await Task.Delay(140);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Scanning);
            await Task.Delay(140);
            check(!ModeCarefulBtn.IsEnabled && !ModeSafeBtn.IsEnabled && store.IsScanning
                && !store.TrySwitchMode(CleanupMode.Safe) && store.Mode == CleanupMode.Careful,
                "Mode switch is disabled and refused while a scan is running");
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            await Task.Delay(140);
            var safePeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(ModeSafeBtn);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)safePeer.GetPattern(
                Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            await Task.Delay(260);
            check(store.Mode == CleanupMode.Safe && store.ModeRevision == revisionBefore + 1
                && cardWarning.Visibility == Visibility.Visible
                && Equals(ToolTipService.GetToolTip(cardWarning), "仅永久删除白名单缓存，无法恢复")
                && ModeHintStrip.Visibility == Visibility.Collapsed
                && cardWarning.Foreground is SolidColorBrush safeHintFg
                && safeHintFg.Color == PurgeWin.Theme.ThemeBrushes.Get("OverviewPanelWarning", false).Color,
                "The card switch invokes permanent deletion mode and shows its amber warning");

            // B. Safe-mode App Caches / Dev Tools allowlist gating.
            var catalogPath = Path.Combine(AppContext.BaseDirectory, "Resources", "windows-cache-catalog.json");
            var realCatalog = PermanentPolicy.ParseCatalog(File.ReadAllText(catalogPath));
            CatalogEntry Real(string key) => realCatalog.Single(entry => entry.Key == key);
            string local = Environment.GetEnvironmentVariable("LOCALAPPDATA")!;
            string chromePath = Path.Combine(local, "Google", "Chrome", "User Data", "Probe", "Cache");
            string edgePath = Path.Combine(local, "Microsoft", "Edge", "User Data", "Probe", "Cache");
            string tempPath = Path.Combine(Path.GetTempPath(), "purge-safe-probe-temp");
            string npmPath = Path.Combine(local, "npm-cache");
            var chrome = new CacheItem
            {
                Entry = Real("chrome"), Paths = [chromePath], Bytes = 1_200_000_000, LastModified = DateTime.Now,
                CleanupTargets = [new(chromePath, 1_200_000_000)]
            };
            var edge = new CacheItem
            {
                Entry = Real("edge"), Paths = [edgePath], Bytes = 800_000_000, LastModified = DateTime.Now,
                CleanupTargets = [new(edgePath, 800_000_000)]
            };
            var temp = new CacheItem
            {
                Entry = Real("user-temp"), Paths = [tempPath], Bytes = 900_000_000, LastModified = DateTime.Now,
                CleanupTargets = [new(tempPath, 900_000_000)]
            };
            var shader = new CacheItem
            {
                Entry = Real("directx-shader-cache"), Paths = [Path.Combine(local, "D3DSCache")],
                Bytes = 700_000_000, LastModified = DateTime.Now
            };
            var spotify = new CacheItem
            {
                Entry = Real("spotify"), Paths = [Path.Combine(local, "Spotify", "Storage")],
                Bytes = 500_000_000, LastModified = DateTime.Now
            };
            var npm = new DevItem
            {
                Id = "dev-npm", Title = "npm Cache", Subtitle = "", Explanation = "fixture",
                Paths = [npmPath], Bytes = 400_000_000, LastModified = DateTime.Now,
                Level = SafetyLevel.Safe, Section = DevSectionKind.GlobalCache,
                CleanupTargets = [new(npmPath, 400_000_000)]
            };
            var pnpm = new DevItem
            {
                Id = "dev-pnpm", Title = "pnpm Store", Subtitle = "", Explanation = "fixture",
                Paths = [Path.Combine(local, "pnpm", "store")], Bytes = 300_000_000, LastModified = DateTime.Now,
                Level = SafetyLevel.Medium, Section = DevSectionKind.GlobalCache
            };
            var project = new DevItem
            {
                Id = "node_modules", Title = "Node.js", Subtitle = "", Explanation = "fixture",
                Paths = [Path.Combine(local, "project", "node_modules")], Bytes = 600_000_000,
                LastModified = DateTime.Now, Level = SafetyLevel.Safe, Section = DevSectionKind.ProjectArtifact
            };
            var avd = new DevItem
            {
                Id = "avd-probe", Title = "Android AVD", Subtitle = "", Explanation = "fixture",
                Paths = [Path.Combine(local, "Android", "avd")], Bytes = 200_000_000, LastModified = DateTime.Now,
                Level = SafetyLevel.Safe, Section = DevSectionKind.AndroidAvd
            };
            store.CacheItems.Clear();
            foreach (var item in new[] { chrome, edge, temp, shader, spotify }) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in new[] { npm, pnpm, project, avd }) store.DevItems.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.Done);
            AutomaticCleanupPolicy.TestEdgeActivity = () => EdgeActivity.Running;
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            await Task.Delay(240);
            string expectedSafeSize = ByteFormatter.Format(1_600_000_000);
            var safeEstimate = (TextBlock)overview.FindName("TxtEstimate");
            var safeButton = (Controls.PurgeButton)overview.FindName("BtnCleanSafe");
            check(store.SafeBytes == 1_600_000_000 && store.SafeCount == 2
                && safeEstimate.Text == expectedSafeSize
                && ((TextBlock)overview.FindName("TxtCachesCleanable")).Text == "1.2 GB"
                && ((TextBlock)overview.FindName("TxtDevCleanable")).Text == "400 MB"
                && Equals(safeButton.Content, "永久删除")
                && AutomationProperties.GetName(safeButton) == $"永久删除（{expectedSafeSize}）"
                && safeButton.Role == Controls.ButtonRole.Warning && safeButton.IsEnabled,
                "Safe mode overview estimate counts only allowlisted safe caches and labels the warning action"
                + $" [bytes={store.SafeBytes};count={store.SafeCount};text={safeEstimate.Text};button={safeButton.Content};enabled={safeButton.IsEnabled}]");
            Loc.SetLanguage("en");
            await Task.Delay(180);
            string expectedEnSize = ByteFormatter.Format(1_600_000_000);
            check(Equals(safeButton.Content, "Permanently delete") && safeEstimate.Text == expectedEnSize
                && ((TextBlock)overview.FindName("TxtEstimateLabel")).Text == "Will clean",
                "Safe mode overview action is localized in English");
            Loc.SetLanguage("fr");
            await Task.Delay(180);
            string expectedFrSize = ByteFormatter.Format(1_600_000_000);
            check(Equals(safeButton.Content, "Supprimer définitivement") && safeEstimate.Text == expectedFrSize
                && ((TextBlock)overview.FindName("TxtEstimateLabel")).Text == "Prêt à nettoyer",
                "Safe mode overview action is localized in French");
            Loc.SetLanguage("zh");
            await Task.Delay(180);

            store.SelectedTab = AppTab.AppCaches;
            await Task.Delay(260);
            var cacheView = DetailHost.Children.OfType<AppCachesView>().Single();
            var tabSafe = (Button)cacheView.FindName("TabSafeBtn");
            var tabCheck = (Button)cacheView.FindName("TabCheckBtn");
            var tabManual = (Button)cacheView.FindName("TabManualBtn");
            var cacheHintButton = (Button)cacheView.FindName("BtnLayerHint");
            var cacheHint = ToolTipService.GetToolTip(cacheHintButton) as string ?? "";
            var cacheList = (ListView)cacheView.FindName("ItemsList");
            check(!tabCheck.IsEnabled && tabSafe.IsEnabled && tabManual.IsEnabled
                && store.CurrentFilter == SafetyFilter.Safe
                && cacheHint.Contains("切换至「回收站」") && cacheHint.Contains("白名单")
                && AutomationProperties.GetName(cacheHintButton) == cacheHint
                && AutomationProperties.GetHelpText(cacheHintButton) == cacheHint,
                "Safe mode disables the Check first tab and explains switching to Careful mode");
            store.SetFilter(SafetyFilter.CheckFirst);
            await Task.Delay(100);
            check(store.CurrentFilter == SafetyFilter.Safe,
                "Safe mode refuses to open the Check first filter programmatically");
            async Task<FrameworkElement?> RowAsync(ListView list, object item)
            {
                for (int i = 0; i < 20; i++)
                {
                    list.UpdateLayout();
                    if (list.ContainerFromItem(item) is ListViewItem { ContentTemplateRoot: FrameworkElement root })
                        return root;
                    list.ScrollIntoView(item);
                    await Task.Delay(50);
                }
                return null;
            }
            cacheList.UpdateLayout();
            await Task.Delay(120);
            var chromeRoot = await RowAsync(cacheList, chrome);
            var tempRoot = await RowAsync(cacheList, temp);
            var edgeRoot = await RowAsync(cacheList, edge);
            var chromeCheck = FindProbeDescendant<CheckBox>(chromeRoot);
            var tempCheck = FindProbeDescendant<CheckBox>(tempRoot);
            var edgeCheck = FindProbeDescendant<CheckBox>(edgeRoot);
            var tempHint = FindNamedProbeDescendant<TextBlock>(tempRoot, "TxtPermanentHint");
            var edgeHint = FindNamedProbeDescendant<TextBlock>(edgeRoot, "TxtPermanentHint");
            check(chromeCheck is { IsEnabled: true } && tempCheck is { IsEnabled: false } && edgeCheck is { IsEnabled: false },
                "Safe mode disables checkboxes for non-allowlisted caches and running Edge"
                + $" [chrome={chromeCheck?.IsEnabled};temp={tempCheck?.IsEnabled};edge={edgeCheck?.IsEnabled}]");
            check(tempHint is { Visibility: Visibility.Visible } && tempHint.Text == "仅支持移入回收站"
                && edgeHint is { Visibility: Visibility.Visible } && edgeHint.Text == "关闭 Edge 后可永久清理"
                && tempHint.Foreground is SolidColorBrush hintFg && edgeHint.Foreground is SolidColorBrush edgeHintFg
                && hintFg.Color == PurgeWin.Theme.ThemeBrushes.Get("StatusCheckText").Color
                && edgeHintFg.Color == hintFg.Color,
                "Safe mode rows show amber plain-language whitelist and Edge hints");
            store.SelectAll(true);
            await Task.Delay(100);
            check(chrome.IsSelected && !temp.IsSelected && !edge.IsSelected && !spotify.IsSelected
                && store.SelectedCount == 1,
                "Select all in Safe mode only selects whitelisted eligible caches");

            store.SelectedTab = AppTab.DevTools;
            store.DevFilter = DevSectionFilter.GlobalCache;
            store.ApplyDevFilter();
            await Task.Delay(260);
            var devView = DetailHost.Children.OfType<DevToolsView>().Single();
            var devList = (ListView)devView.FindName("DevListView");
            var devHintButton = (Button)devView.FindName("BtnTabHint");
            var devHint = ToolTipService.GetToolTip(devHintButton) as string ?? "";
            devList.UpdateLayout();
            await Task.Delay(160);
            var npmRoot = await RowAsync(devList, npm);
            var pnpmRoot = await RowAsync(devList, pnpm);
            var npmCheck = FindProbeDescendant<CheckBox>(npmRoot);
            var pnpmCheck = FindProbeDescendant<CheckBox>(pnpmRoot);
            var pnpmHint = FindNamedProbeDescendant<TextBlock>(pnpmRoot, "TxtPermanentHint");
            check(npmCheck is { IsEnabled: true } && pnpmCheck is { IsEnabled: false }
                && pnpmHint is { Visibility: Visibility.Visible } && pnpmHint.Text == "仅支持移入回收站"
                && devHint.Contains("可永久删除") && devHint.Contains("切换至「回收站」")
                && AutomationProperties.GetName(devHintButton) == devHint
                && npm.PermanentRestriction == PermanentSkipReason.None
                && pnpm.PermanentRestriction == PermanentSkipReason.OnlyCarefulMode,
                "Dev Tools Safe mode enables only allowlisted global caches and explains the pnpm restriction");
            store.SelectAllDev(true);
            await Task.Delay(120);
            check(npm.IsSelected && !pnpm.IsSelected && store.SelectedDevCount == 1,
                "Dev Tools select all in Safe mode only selects allowlisted global caches");
            store.DevFilter = DevSectionFilter.ProjectArtifact;
            store.ApplyDevFilter();
            await Task.Delay(180);
            devList.UpdateLayout();
            await Task.Delay(80);
            var projectRoot = await RowAsync(devList, project);
            var projectCheck = FindProbeDescendant<CheckBox>(projectRoot);
            var projectHint = FindNamedProbeDescendant<TextBlock>(projectRoot, "TxtPermanentHint");
            store.SelectAllDev(true);
            await Task.Delay(100);
            check(projectCheck is { IsEnabled: false }
                && projectHint is { Visibility: Visibility.Visible } && projectHint.Text == "仅支持移入回收站"
                && !project.IsSelected && store.SelectedDevCount == 0,
                "Dev Tools project artifacts stay disabled, excluded from select-all and explained in Safe mode");
            store.DevFilter = DevSectionFilter.OnDemand;
            store.ApplyDevFilter();
            await Task.Delay(180);
            devList.UpdateLayout();
            await Task.Delay(80);
            var avdRoot = await RowAsync(devList, avd);
            var avdCheck = FindProbeDescendant<CheckBox>(avdRoot);
            var avdHint = FindNamedProbeDescendant<TextBlock>(avdRoot, "TxtPermanentHint");
            check(avdCheck is { IsEnabled: false }
                && avdHint is { Visibility: Visibility.Visible } && avdHint.Text == "仅支持移入回收站"
                && avd.PermanentRestriction == PermanentSkipReason.OnlyCarefulMode,
                "Dev Tools AVD and on-demand items stay disabled and explained in Safe mode");
            check(store.TrySwitchMode(CleanupMode.Careful),
                "Fixture returns to Careful mode before the dialog checks");
            await Task.Delay(180);
            check(chrome.PermanentRestriction == PermanentSkipReason.None
                && temp.PermanentRestriction == PermanentSkipReason.None
                && pnpm.PermanentRestriction == PermanentSkipReason.None,
                "Returning to Careful mode clears every Safe-mode row restriction");

            // C. Irreversible confirmation: default cancel, mode-switch invalidation and real execution.
            sandboxRoot = Path.Combine(Path.GetTempPath(), "PurgeSafeProbe-" + Guid.NewGuid().ToString("N"));
            string sandboxLocal = Path.Combine(sandboxRoot, "Local");
            string sandboxChrome = Path.Combine(sandboxLocal, "Google", "Chrome", "User Data", "Default", "Cache");
            Directory.CreateDirectory(sandboxChrome);
            string sandboxFile = Path.Combine(sandboxChrome, "cache.bin");
            File.WriteAllBytes(sandboxFile, new byte[2048]);
            Environment.SetEnvironmentVariable("LOCALAPPDATA", sandboxLocal);
            store.CacheItems.Clear();
            store.DevItems.Clear();
            var sandboxChromeItem = new CacheItem
            {
                Entry = Real("chrome"), Paths = [sandboxChrome], Bytes = 2048, LastModified = DateTime.Now,
                CleanupTargets = [new(sandboxChrome, 2048)]
            };
            var sandboxTempItem = new CacheItem
            {
                Entry = Real("user-temp"), Paths = [Path.Combine(sandboxRoot, "Temp")], Bytes = 123,
                LastModified = DateTime.Now
            };
            store.CacheItems.Add(sandboxChromeItem);
            store.CacheItems.Add(sandboxTempItem);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            AutomaticCleanupPolicy.TestEdgeActivity = () => EdgeActivity.Idle;
            store.TrySwitchMode(CleanupMode.Safe);
            await Task.Delay(200);
            var outcomeBeforeDialog = store.LastCleanOutcome;
            var session = await store.PrepareSafePermanentAsync(
                [sandboxChromeItem, sandboxTempItem], [], CleanupOrigin.InteractiveAppCaches);
            check(session is { Plan.Targets.Count: 1 }
                && session.Plan.Denied.Any(item => item.Title == sandboxTempItem.Title
                    && item.Reason == PermanentSkipReason.OnlyCarefulMode),
                "Safe-mode preparation includes only Chrome and records the skipped temporary-files item");
            bool defaultCancelled = false, dialogDefaultsClose = false, dialogAmber = false, dialogLists = false;
            if (session is not null)
            {
                DeletionConfirmDialog.TestShow = async dialog =>
                {
                    var showing = dialog.ShowAsync().AsTask();
                    await Task.Delay(240);
                    var warning = FindNamedProbeDescendant<Border>(dialog.Content as DependencyObject, "PermanentWarningStrip");
                    var warningStack = warning?.Child as StackPanel;
                    var warningTexts = warningStack?.Children.OfType<TextBlock>().ToList() ?? [];
                    var warningBg = warning?.Background as SolidColorBrush;
                    var warningFg = warningTexts.FirstOrDefault()?.Foreground as SolidColorBrush;
                    dialogDefaultsClose = dialog.DefaultButton == ContentDialogButton.Close
                        && Equals(dialog.CloseButtonText, "取消")
                        && Equals(dialog.PrimaryButtonText, "永久删除")
                        && (dialog.Title?.ToString()?.Contains("永久删除") ?? false);
                    dialogAmber = warning is not null && warningBg is not null && warningFg is not null
                        && Contrast(warningBg.Color, warningFg.Color) >= 4.5
                        && warningBg.Color != PurgeWin.Theme.ThemeBrushes.Get("StatusSafeFill", false).Color
                        && warningBg.Color != PurgeWin.Theme.ThemeBrushes.Get("StatusSafeFill", true).Color
                        && warningFg.Color != PurgeWin.Theme.ThemeBrushes.Get("StatusSafeText", false).Color
                        && warningFg.Color != PurgeWin.Theme.ThemeBrushes.Get("StatusSafeText", true).Color
                        && warningTexts.Any(text => text.Text.Contains("直接永久删除")
                            && text.Text.Contains("不会进入 Windows 回收站")
                            && text.Text.Contains("确认后无法恢复"));
                    var allText = string.Join("\n", ProbeDescendants<TextBlock>(dialog.Content as DependencyObject)
                        .Select(text => text.Text));
                    dialogLists = allText.Contains("Google Chrome")
                        && allText.Contains(sandboxChromeItem.Title)
                        && allText.Contains("将被永久删除的白名单项目")
                        && allText.Contains(sandboxTempItem.Title)
                        && allText.Contains("仅支持移入回收站");
                    dialog.Hide();
                    return await showing;
                };
                bool accepted = await DeletionConfirmDialog.ConfirmPermanentAsync(
                    RootGrid.XamlRoot, session.Plan, () => true);
                defaultCancelled = !accepted && File.Exists(sandboxFile)
                    && ReferenceEquals(store.LastCleanOutcome, outcomeBeforeDialog);
            }
            check(defaultCancelled && dialogDefaultsClose && dialogAmber && dialogLists,
                "Safe-mode confirmation defaults to Close, warns in amber never green, lists allowlisted and skipped items"
                + $" [cancelled={defaultCancelled};close={dialogDefaultsClose};amber={dialogAmber};lists={dialogLists}]");

            bool modeSwitchClosedDialog = false;
            if (session is not null && store.Mode == CleanupMode.Safe)
            {
                DeletionConfirmDialog.TestShow = async dialog =>
                {
                    var showing = dialog.ShowAsync().AsTask();
                    await Task.Delay(200);
                    bool switched = store.TrySwitchMode(CleanupMode.Careful);
                    var result = await showing.WaitAsync(TimeSpan.FromSeconds(4));
                    modeSwitchClosedDialog = switched && result == ContentDialogResult.None;
                    return result;
                };
                bool acceptedAfterSwitch = await DeletionConfirmDialog.ConfirmPermanentAsync(
                    RootGrid.XamlRoot, session.Plan, () => true);
                await Task.Delay(140);
                check(!acceptedAfterSwitch && modeSwitchClosedDialog
                    && store.Mode == CleanupMode.Careful && File.Exists(sandboxFile),
                    "Switching mode during the Safe-mode confirmation closes the dialog and discards the unconsumed plan"
                    + $" [accepted={acceptedAfterSwitch};closed={modeSwitchClosedDialog};mode={store.Mode};exists={File.Exists(sandboxFile)}]");
            }
            else check(false, "Switching mode during the Safe-mode confirmation closes the dialog and discards the unconsumed plan");

            check(store.TrySwitchMode(CleanupMode.Safe), "Fixture re-enters Safe mode for the real confirmation");
            await Task.Delay(140);
            CacheCatalog.TestEntries = [];
            store.PropertyChanged += cleanObserver;
            using (var guard = new ConfirmationGuard(store, () => !store.IsScanning && !store.IsCleaning && store.HasActiveDrives))
            {
                guard.Watch(store.CacheItems, selections: true);
                var verifySession = await store.PrepareSafePermanentAsync(
                    [sandboxChromeItem, sandboxTempItem], [], CleanupOrigin.InteractiveAppCaches);
                bool clickedPrimary = false;
                DeletionConfirmDialog.TestShow = async dialog =>
                {
                    var showing = dialog.ShowAsync().AsTask();
                    await Task.Delay(220);
                    var (invoked, _) = await InvokeDialogButtonAsync(dialog, "永久删除");
                    clickedPrimary = invoked;
                    return await showing;
                };
                bool confirmed = verifySession is not null
                    && await DeletionConfirmDialog.ConfirmPermanentAsync(RootGrid.XamlRoot, verifySession.Plan, guard.IsValid)
                    && guard.IsValid();
                CleanOutcome? outcome = null;
                if (confirmed && verifySession is not null)
                    outcome = await store.ExecuteSafePermanentAsync(verifySession);
                store.PropertyChanged -= cleanObserver;
                check(clickedPrimary && confirmed
                    && outcome is { Action: CleanAction.PermanentDelete, DeletedCount: 1, DeletedLogicalBytes: 2048,
                        MovedCount: 0, Cancelled: false, MayBePartial: false, SkippedCount: 1 }
                    && outcome.Failures.Any(f => f.SourceName == sandboxTempItem.Title
                        && f.Kind == CleanFailureKind.Skipped)
                    && outcome.Volumes is { Count: > 0 } && !File.Exists(sandboxFile),
                    "Confirmed Safe mode deletion executes through the single-use permanent plan and reports deleted bytes, volumes and skipped denied items"
                    + $" [clicked={clickedPrimary};confirmed={confirmed};outcome={(outcome is null ? "null" : $"{outcome.Action}/{outcome.DeletedCount}/{outcome.DeletedLogicalBytes}/{outcome.Volumes?.Count}/{outcome.SkippedCount}/{outcome.Failures.Count}")};exists={File.Exists(sandboxFile)}]");
                var recordedHistory = store.History.Entries.FirstOrDefault();
                check(recordedHistory is { SkippedCount: 1 }
                    && recordedHistory.Failures.Any(f => f.SourceName == sandboxTempItem.Title
                        && f.Kind == CleanFailureKind.Skipped),
                    "History records preparation-denied items in the independent skipped accounting");
                check(snapshots.Any(state => state.Stage == CleanStage.Deleting && state.Total == 1 && state.Processed == 1),
                    "Safe mode permanent deletion reports the Deleting stage with leaf progress");
                await Task.Delay(220);
                var recoveryPanel = CelebrationControl.FindName("RecoveryPanel") as StackPanel;
                var emptyButton = CelebrationControl.FindName("BtnEmptyRecycleBin") as Button;
                var disposition = (TextBlock)CelebrationControl.FindName("TxtDisposition");
                var volumeSpace = (TextBlock)CelebrationControl.FindName("TxtVolumeSpace");
                check(store.ShowCelebration
                    && recoveryPanel is { Visibility: Visibility.Collapsed }
                    && emptyButton is { Visibility: Visibility.Collapsed }
                    && disposition.Text.Contains("已永久删除 1 项") && disposition.Text.Contains("逻辑大小 2 KB")
                    && volumeSpace.Text.Contains("目标盘可用空间实测变化"),
                    "Safe mode permanent result shows deleted count/logical size and measured volume change without the Recycle Bin CTA");
            }

            // D. Edge started or became unverifiable after approval and before execution.
            string sandboxEdge = Path.Combine(sandboxLocal, "Microsoft", "Edge", "User Data", "Default", "Cache");
            Directory.CreateDirectory(sandboxEdge);
            string sandboxEdgeFile = Path.Combine(sandboxEdge, "edge.bin");
            var sandboxEdgeItem = new CacheItem
            {
                Entry = Real("edge"), Paths = [sandboxEdge], Bytes = 512, LastModified = DateTime.Now,
                CleanupTargets = [new(sandboxEdge, 512)]
            };
            if (store.Mode != CleanupMode.Safe) store.TrySwitchMode(CleanupMode.Safe);
            await Task.Delay(140);
            AutomaticCleanupPolicy.TestEdgeActivity = () => EdgeActivity.Idle;
            async Task<CleanOutcome?> RunEdgeRaceAsync(EdgeIdleState live)
            {
                File.WriteAllBytes(sandboxEdgeFile, new byte[512]);
                store.RefreshAutomaticCleanupEstimate();
                var edgeSession = await store.PrepareSafePermanentAsync(
                    [sandboxEdgeItem], [], CleanupOrigin.InteractiveAppCaches);
                if (edgeSession is null || !edgeSession.Plan.HasTargets) return null;
                store.TestEdgeIdleProbe = () => live;
                try { return await store.ExecuteSafePermanentAsync(edgeSession); }
                finally { store.TestEdgeIdleProbe = null; }
            }
            var runningOutcome = await RunEdgeRaceAsync(EdgeIdleState.Running);
            check(runningOutcome is { DeletedCount: 0, MayBePartial: false, SkippedCount: 1 }
                && runningOutcome.Failures.Any(f => f.SourceKey == "edge" && f.Kind == CleanFailureKind.AppInUseSkipped)
                && File.Exists(sandboxEdgeFile),
                "Edge starting after approval and before execution rejects the Edge target and keeps every file");
            var unknownOutcome = await RunEdgeRaceAsync(EdgeIdleState.Unknown);
            check(unknownOutcome is { DeletedCount: 0, SkippedCount: 1 }
                && unknownOutcome.Failures.Any(f => f.SourceKey == "edge" && f.Kind == CleanFailureKind.UnverifiedSkipped)
                && File.Exists(sandboxEdgeFile),
                "Edge state becoming Unknown after approval rejects the Edge target and keeps every file");
            var idleOutcome = await RunEdgeRaceAsync(EdgeIdleState.Idle);
            check(idleOutcome is { DeletedCount: 1, SkippedCount: 0 } && !File.Exists(sandboxEdgeFile),
                "Edge confirmed idle at execution still deletes the allowlisted Edge target once");

            // E. A selection whose every target is denied during preparation explains why instead of returning silently.
            string missingChrome = Path.Combine(sandboxLocal, "Google", "Chrome", "User Data", "Missing", "Cache");
            var missingItem = new CacheItem
            {
                Entry = Real("chrome"), Paths = [missingChrome], Bytes = 1024, LastModified = DateTime.Now,
                CleanupTargets = [new(missingChrome, 1024)]
            };
            store.CacheItems.Clear();
            store.CacheItems.Add(missingItem);
            missingItem.IsSelected = true;
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
            store.RefreshAutomaticCleanupEstimate();
            store.RefreshAllFilteredViews();
            store.NotifySelection();
            store.SelectedTab = AppTab.AppCaches;
            await Task.Delay(220);
            ContentDialog? noTargetDialog = null;
            string noTargetText = "";
            DeletionConfirmDialog.TestShow = async dlg =>
            {
                var showing = dlg.ShowAsync().AsTask();
                await Task.Delay(240);
                noTargetDialog = dlg;
                noTargetText = string.Join("\n", ProbeDescendants<TextBlock>(dlg.Content as DependencyObject).Select(text => text.Text));
                dlg.Hide();
                return await showing;
            };
            var noTargetCacheView = DetailHost.Children.OfType<AppCachesView>().Single();
            var cleanButton = (Button)noTargetCacheView.FindName("BtnCleanSelected");
            var cleanPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(cleanButton);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)cleanPeer.GetPattern(
                Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            for (int i = 0; i < 80 && noTargetDialog is null; i++) await Task.Delay(50);
            DeletionConfirmDialog.TestShow = originalTestShow;
            check(noTargetDialog is not null
                && (noTargetDialog.Title?.ToString()?.Contains("没有可永久删除") ?? false)
                && noTargetText.Contains(missingItem.Title)
                && noTargetText.Contains("目标不可用或已变化"),
                "A selection denied entirely by preparation shows the explicit reason prompt"
                + $" [dialog={noTargetDialog is not null};title={noTargetDialog?.Title};enabled={cleanButton.IsEnabled};selected={store.SelectedCount};bytes={store.SelectedBytes};restriction={missingItem.PermanentRestriction};mode={store.Mode};filter={store.CurrentFilter};cleaning={store.IsCleaning};scanning={store.IsScanning};active={store.ActiveClean is not null};text={noTargetText.Replace("\r", " ").Replace("\n", " | ")}]");
        }
        catch (Exception ex) { check(false, "Safe mode UI probe threw: " + ex); }
        finally
        {
            store.PropertyChanged -= cleanObserver;
            DeletionConfirmDialog.TestShow = originalTestShow;
            if (sandboxRoot is not null)
            {
                Environment.SetEnvironmentVariable("LOCALAPPDATA", originalLocalAppData);
                try { if (Directory.Exists(sandboxRoot)) Directory.Delete(sandboxRoot, recursive: true); } catch { }
            }
            AutomaticCleanupPolicy.TestEdgeActivity = originalEdge;
            CacheCatalog.TestEntries = originalTestEntries;
            store.History.Entries.Clear();
            store.History.Entries.AddRange(originalHistory);
            AppData.Save("history.json", store.History);
            store.LastCleanOutcome = originalOutcome;
            store.ShowCelebration = originalShowCelebration;
            if (store.IsCleaning) { store.IsCleaning = false; store.CleaningLabel = ""; }
            if (store.ActiveClean is not null) store.ActiveClean = null;
            if (store.Mode != originalMode)
            {
                try { store.TrySwitchMode(originalMode); } catch { }
            }
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalPhases[0]); store.TestSetSlotPhase(CleanCategory.DevTools, originalPhases[1]);
            store.LargePhase = originalPhases[2]; store.OneDrivePhase = originalPhases[3];
            store.UninstallPhase = originalPhases[4]; store.OptimizationPhase = originalPhases[5];
            store.EverythingElsePhase = originalPhases[6];
            store.DevFilter = originalDevFilter;
            store.SetFilter(originalFilter == SafetyFilter.CheckFirst ? SafetyFilter.Safe : originalFilter);
            store.SelectedTab = originalTab;
            AppWindow.Resize(originalSize);
            Theme.ThemeBrushes.ApplyAppearance(originalAppearance, this);
            Loc.SetLanguage(originalLanguage);
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            await Task.Delay(200);
        }
    }

    private async Task VerifyPermanentReviewListsAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalMode = store.Mode;
        var originalOutcome = store.LastCleanOutcome;
        var originalShow = store.ShowCelebration;
        var originalLanguage = Loc.CurrentLanguage;
        var originalTestShow = DeletionConfirmDialog.TestShow;
        var originalLocalAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        string? sandboxRoot = null;
        try
        {
            Loc.SetLanguage("zh");
            sandboxRoot = Path.Combine(Path.GetTempPath(), "PurgePermanentList-" + Guid.NewGuid().ToString("N"));
            string sandboxLocal = Path.Combine(sandboxRoot, "Local");
            Directory.CreateDirectory(sandboxLocal);
            Environment.SetEnvironmentVariable("LOCALAPPDATA", sandboxLocal);
            if (store.Mode != CleanupMode.Safe && !store.TrySwitchMode(CleanupMode.Safe))
                throw new InvalidOperationException("Fixture could not enter Safe mode for permanent review lists.");
            await Task.Delay(140);
            var scope = new PathScope([Path.GetPathRoot(sandboxRoot)!]);
            var chromeEntry = CacheCatalog.Entries.Single(entry => entry.Key == "chrome");
            var targetInputs = new List<PermanentCacheInput>();
            for (int i = 0; i < 32; i++)
            {
                string dir = Path.Combine(sandboxLocal, "Google", "Chrome", "User Data", $"Profile{i:D2}", "Cache");
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, "cache.bin"), new byte[100 + i]);
                targetInputs.Add(new PermanentCacheInput(chromeEntry, [dir], $"Chrome target {i:D2}", 100 + i));
            }
            var deniedEntry = new CatalogEntry { Key = "user-temp", Tag = "safe", Mode = "contents", Paths = ["%TEMP%"] };
            var deniedInputs = Enumerable.Range(0, 32)
                .Select(i => new PermanentCacheInput(deniedEntry, [Path.Combine(sandboxRoot, $"denied-{i:D2}")], $"Denied item {i:D2}", 1))
                .ToArray();
            var plan = PermanentCleanPlanner.Build(CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe,
                store.ModeRevision, scope, PermanentPolicy.CategoryVersion, EdgeIdleState.Idle,
                targetInputs.Concat(deniedInputs));
            bool targetListOk = false, deniedListOk = false;
            bool targetNameOk = false, deniedNameOk = false;
            string targetDetail = "", deniedDetail = "";
            DeletionConfirmDialog.TestShow = async dialog =>
            {
                var showing = dialog.ShowAsync().AsTask();
                await Task.Delay(320);
                static string ItemText(object item) => item is DependencyObject element
                    ? string.Join("|", ProbeDescendants<TextBlock>(element).Select(text => text.Text))
                    : "";
                var targetList = FindNamedProbeDescendant<ListView>(dialog.Content as DependencyObject, "PermanentTargetList");
                var deniedList = FindNamedProbeDescendant<ListView>(dialog.Content as DependencyObject, "PermanentDeniedList");
                targetNameOk = targetList is not null && AutomationProperties.GetName(targetList) == "将永久删除的项目";
                deniedNameOk = deniedList is not null && AutomationProperties.GetName(deniedList) == "自动跳过的项目";
                if (targetList is not null)
                {
                    int count = targetList.Items.Count;
                    targetList.ScrollIntoView(targetList.Items[count - 1]);
                    await Task.Delay(220);
                    targetList.UpdateLayout();
                    var last = targetList.ContainerFromIndex(count - 1) as ListViewItem;
                    targetListOk = count == 32 && targetList.MaxHeight <= 260
                        && (ScrollBarVisibility)targetList.GetValue(ScrollViewer.VerticalScrollBarVisibilityProperty) == ScrollBarVisibility.Auto
                        && ItemText(targetList.Items[count - 1]).Contains("Chrome target 00")
                        && last is not null;
                    targetDetail = $"count={count};max={targetList.MaxHeight};last={last is not null};text={ItemText(targetList.Items[count - 1])};name={AutomationProperties.GetName(targetList)}";
                }
                if (deniedList is not null)
                {
                    int count = deniedList.Items.Count;
                    deniedList.ScrollIntoView(deniedList.Items[count - 1]);
                    await Task.Delay(220);
                    deniedList.UpdateLayout();
                    var last = deniedList.ContainerFromIndex(count - 1) as ListViewItem;
                    deniedListOk = count == 32 && deniedList.MaxHeight <= 160
                        && (ScrollBarVisibility)deniedList.GetValue(ScrollViewer.VerticalScrollBarVisibilityProperty) == ScrollBarVisibility.Auto
                        && ItemText(deniedList.Items[count - 1]).Contains("Denied item 31")
                        && last is not null;
                    deniedDetail = $"count={count};max={deniedList.MaxHeight};last={last is not null};text={ItemText(deniedList.Items[count - 1])};name={AutomationProperties.GetName(deniedList)}";
                }
                dialog.Hide();
                return await showing;
            };
            bool accepted = await DeletionConfirmDialog.ConfirmPermanentAsync(RootGrid.XamlRoot, plan, () => true);
            check(plan.Targets.Count == 32 && plan.Denied.Count == 32 && targetListOk && deniedListOk
                && targetNameOk && deniedNameOk && !accepted,
                "Safe-mode irreversible confirmation lists all 32 targets and 32 skipped items in scrollable virtualized ListViews without truncation and with localized automation names"
                + (targetListOk && deniedListOk && targetNameOk && deniedNameOk ? "" : $" [target={targetDetail};denied={deniedDetail}]"));

            var deniedOnly = PermanentCleanPlanner.Build(CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe,
                store.ModeRevision, scope, PermanentPolicy.CategoryVersion, EdgeIdleState.Idle,
                [new PermanentCacheInput(deniedEntry, [Path.Combine(sandboxRoot, "only-denied")], "Denied only", 1)]);
            bool zeroNameOk = false;
            var zeroShown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseZero = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int zeroShowCalls = 0;
            DeletionConfirmDialog.TestShow = async dialog =>
            {
                zeroShowCalls++;
                var showing = dialog.ShowAsync().AsTask();
                await Task.Delay(160);
                var zeroList = FindNamedProbeDescendant<ListView>(dialog.Content as DependencyObject, "PermanentDeniedList");
                zeroNameOk = zeroList is not null && AutomationProperties.GetName(zeroList) == "无法删除的项目及原因";
                zeroShown.TrySetResult(true);
                await releaseZero.Task;
                dialog.Hide();
                return await showing;
            };
            var firstZero = DeletionConfirmDialog.ShowNoPermanentTargetsAsync(RootGrid.XamlRoot, deniedOnly);
            bool zeroShownOk = await Task.WhenAny(zeroShown.Task, Task.Delay(TimeSpan.FromSeconds(5))) == zeroShown.Task;
            await DeletionConfirmDialog.ShowNoPermanentTargetsAsync(RootGrid.XamlRoot, deniedOnly);
            bool confirmWhileZero = await DeletionConfirmDialog.ConfirmPermanentAsync(RootGrid.XamlRoot, plan, () => true);
            bool zeroBlocked = zeroShownOk && zeroShowCalls == 1 && zeroNameOk && !confirmWhileZero;
            releaseZero.TrySetResult(true);
            await firstZero.WaitAsync(TimeSpan.FromSeconds(5));
            check(zeroBlocked,
                "A permanent confirmation and a duplicate zero-target dialog cannot open while the zero-target dialog is on screen"
                + (zeroBlocked ? "" : $" [shown={zeroShownOk};calls={zeroShowCalls};name={zeroNameOk};confirm={confirmWhileZero}]"));

            var confirmShown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseConfirm = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int confirmShowCalls = 0;
            DeletionConfirmDialog.TestShow = async dialog =>
            {
                confirmShowCalls++;
                var showing = dialog.ShowAsync().AsTask();
                await Task.Delay(160);
                confirmShown.TrySetResult(true);
                await releaseConfirm.Task;
                dialog.Hide();
                return await showing;
            };
            var firstConfirm = DeletionConfirmDialog.ConfirmPermanentAsync(RootGrid.XamlRoot, plan, () => true);
            bool confirmShownOk = await Task.WhenAny(confirmShown.Task, Task.Delay(TimeSpan.FromSeconds(5))) == confirmShown.Task;
            bool secondConfirm = await DeletionConfirmDialog.ConfirmPermanentAsync(RootGrid.XamlRoot, plan, () => true);
            await DeletionConfirmDialog.ShowNoPermanentTargetsAsync(RootGrid.XamlRoot, deniedOnly);
            bool confirmBlocked = confirmShownOk && confirmShowCalls == 1 && !secondConfirm;
            releaseConfirm.TrySetResult(true);
            bool firstConfirmResult = await firstConfirm.WaitAsync(TimeSpan.FromSeconds(5));
            check(confirmBlocked && !firstConfirmResult,
                "A second permanent confirmation or zero-target dialog cannot open while a permanent confirmation is on screen"
                + (confirmBlocked ? "" : $" [shown={confirmShownOk};calls={confirmShowCalls};second={secondConfirm}]"));

            DeletionConfirmDialog.TestShow = null;
            var blocker = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot, Title = "Fixture dialog",
                Content = new TextBlock { Text = "Occupied" }, CloseButtonText = "OK",
            };
            var blockerTask = blocker.ShowAsync().AsTask();
            await Task.Delay(240);
            bool blockerConflict = false, blockerStillOpen = false;
            string blockerDetail = "";
            try
            {
                bool acceptedDuringBlocker = await DeletionConfirmDialog.ConfirmPermanentAsync(RootGrid.XamlRoot, plan, () => true);
                await DeletionConfirmDialog.ShowNoPermanentTargetsAsync(RootGrid.XamlRoot, deniedOnly);
                blockerStillOpen = !blockerTask.IsCompleted;
                blockerConflict = !acceptedDuringBlocker;
            }
            catch (Exception ex) { blockerDetail = ex.GetType().Name + ": " + ex.Message; }
            finally
            {
                blocker.Hide();
                try { await blockerTask.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            }
            await Task.Delay(200);
            check(blockerConflict && blockerStillOpen,
                "Permanent and zero-target dialogs neither throw nor bypass confirmation while another window dialog occupies the XAML root"
                + (blockerConflict && blockerStillOpen ? "" : $" [conflict={blockerConflict};open={blockerStillOpen};{blockerDetail}]"));
        }
        catch (Exception ex) { check(false, "Permanent review list probe threw: " + ex); }
        finally
        {
            DeletionConfirmDialog.TestShow = originalTestShow;
            Environment.SetEnvironmentVariable("LOCALAPPDATA", originalLocalAppData);
            if (store.Mode != originalMode && store.CanSwitchMode) store.TrySwitchMode(originalMode);
            store.LastCleanOutcome = originalOutcome;
            store.ShowCelebration = originalShow;
            Loc.SetLanguage(originalLanguage);
            if (sandboxRoot is not null)
                try { if (Directory.Exists(sandboxRoot)) Directory.Delete(sandboxRoot, recursive: true); } catch { }
            await Task.Delay(160);
        }
    }

    private async Task VerifySafeModeCapacitySummariesAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalCaches = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalPhases = new[] { store.CachePhase, store.DevPhase, store.LargePhase, store.OneDrivePhase,
            store.UninstallPhase, store.OptimizationPhase, store.EverythingElsePhase };
        var originalMode = store.Mode;
        var originalTab = store.SelectedTab;
        var originalLanguage = Loc.CurrentLanguage;
        var originalLocalAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        var originalAppData = Environment.GetEnvironmentVariable("APPDATA");
        var originalUserProfile = Environment.GetEnvironmentVariable("USERPROFILE");
        var originalDrive = store.Settings.SelectedDrive;
        var originalExcluded = store.Settings.ExcludedPaths.ToArray();
        var originalSkip = store.TestSkipScopeScan;
        var originalOutcome = store.LastCleanOutcome;
        var originalShow = store.ShowCelebration;
        string? sandboxRoot = null;
        try
        {
            Loc.SetLanguage("zh");
            store.TestSkipScopeScan = true;
            sandboxRoot = Path.Combine(Path.GetTempPath(), "PurgeSafeCapacity-" + Guid.NewGuid().ToString("N"));
            string sandboxLocal = Path.Combine(sandboxRoot, "Local");
            string sandboxRoaming = Path.Combine(sandboxRoot, "Roaming");
            string sandboxHome = Path.Combine(sandboxRoot, "Home");
            Directory.CreateDirectory(sandboxLocal);
            Directory.CreateDirectory(sandboxRoaming);
            Directory.CreateDirectory(sandboxHome);
            Environment.SetEnvironmentVariable("LOCALAPPDATA", sandboxLocal);
            Environment.SetEnvironmentVariable("APPDATA", sandboxRoaming);
            Environment.SetEnvironmentVariable("USERPROFILE", sandboxHome);
            store.Settings.SelectedDrive = DriveVolumeItem.AllDrivesKey;
            store.Settings.ExcludedPaths.Clear();
            store.RefreshDisk();
            if (store.Mode != CleanupMode.Safe && !store.TrySwitchMode(CleanupMode.Safe))
                throw new InvalidOperationException("Fixture could not enter Safe mode for capacity summaries.");
            await Task.Delay(140);

            var realCatalog = CacheCatalog.Entries;
            CatalogEntry Real(string key) => realCatalog.Single(entry => entry.Key == key);
            string chromePath = Path.Combine(sandboxLocal, "Google", "Chrome", "User Data", "Probe", "Cache");
            string slackCache = Path.Combine(sandboxRoaming, "Slack", "Cache");
            string slackStorage = Path.Combine(sandboxRoaming, "Slack", "Service Worker", "CacheStorage");
            string tempPath = Path.Combine(Path.GetTempPath(), "purge-safe-capacity-temp");
            string npmPath = Path.Combine(sandboxLocal, "npm-cache");
            string nugetCache = Path.Combine(sandboxLocal, "NuGet", "v3-cache");
            string nugetScratch = Path.Combine(sandboxLocal, "Temp", "NuGetScratch");
            string pnpmPath = Path.Combine(sandboxLocal, "pnpm", "store");
            var chrome = new CacheItem
            {
                Entry = Real("chrome"), Paths = [chromePath], Bytes = 1_200_000_000, LastModified = DateTime.Now,
                CleanupTargets = [new(chromePath, 1_200_000_000)]
            };
            var slack = new CacheItem
            {
                Entry = Real("slack"), Paths = [slackCache, slackStorage], Bytes = 400_000_000, LastModified = DateTime.Now,
                CleanupTargets = [new(slackCache, 300_000_000), new(slackStorage, 100_000_000)]
            };
            var temp = new CacheItem
            {
                Entry = Real("user-temp"), Paths = [tempPath], Bytes = 900_000_000, LastModified = DateTime.Now,
                CleanupTargets = [new(tempPath, 900_000_000)]
            };
            var npm = new DevItem
            {
                Id = "dev-npm", Title = "npm Cache", Subtitle = "", Explanation = "fixture",
                Paths = [npmPath], Bytes = 400_000_000, LastModified = DateTime.Now,
                Level = SafetyLevel.Safe, Section = DevSectionKind.GlobalCache,
                CleanupTargets = [new(npmPath, 400_000_000)]
            };
            var nuget = new DevItem
            {
                Id = "dev-nuget-http", Title = "NuGet HTTP Cache", Subtitle = "", Explanation = "fixture",
                Paths = [nugetCache, nugetScratch], Bytes = 1_000_000_000, LastModified = DateTime.Now,
                Level = SafetyLevel.Safe, Section = DevSectionKind.GlobalCache,
                CleanupTargets = [new(nugetCache, 700_000_000), new(nugetScratch, 300_000_000)]
            };
            var pnpm = new DevItem
            {
                Id = "dev-pnpm", Title = "pnpm Store", Subtitle = "", Explanation = "fixture",
                Paths = [pnpmPath], Bytes = 300_000_000, LastModified = DateTime.Now,
                Level = SafetyLevel.Medium, Section = DevSectionKind.GlobalCache,
                CleanupTargets = [new(pnpmPath, 300_000_000)]
            };
            store.CacheItems.Clear();
            foreach (var item in new[] { chrome, slack, temp }) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in new[] { npm, nuget, pnpm }) store.DevItems.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
            store.RefreshAutomaticCleanupEstimate();
            store.RefreshAllFilteredViews();
            store.SelectedTab = AppTab.AppCaches;
            await Task.Delay(240);
            var cacheView = DetailHost.Children.OfType<AppCachesView>().Single();
            var tabSafe = (Button)cacheView.FindName("TabSafeBtn");
            var tabCheck = (Button)cacheView.FindName("TabCheckBtn");
            var tabManual = (Button)cacheView.FindName("TabManualBtn");
            var btnClean = (Button)cacheView.FindName("BtnCleanSelected");
            var selectionSummary = (TextBlock)cacheView.FindName("TxtSelectionSummary");
            var cacheSubtitle = TxtSubpageSummary;
            string safeSize = ByteFormatter.Format(1_500_000_000);
            string scannedCaches = ByteFormatter.Format(2_500_000_000);
            check(store.SafeCacheFilterCount == 2 && store.SafeCacheFilterBytes == 1_500_000_000
                && cacheSubtitle.Text.Contains("全部 3 项") && cacheSubtitle.Text.Contains(scannedCaches)
                && Equals(tabSafe.Content, $"可放心清理 (2 · {safeSize})")
                && Equals(tabCheck.Content, "清理前确认 (0)")
                && Equals(tabManual.Content, "需要手动处理 (0)"),
                "Safe-mode App Caches tabs count only allowlisted cleanable rows and show the selected category capacity"
                + $" [count={store.SafeCacheFilterCount};bytes={store.SafeCacheFilterBytes};tab={tabSafe.Content};check={tabCheck.Content};manual={tabManual.Content};subtitle={cacheSubtitle.Text}]");

            slack.IsSelected = true;
            store.NotifySelection();
            await Task.Delay(120);
            string slackBytes = ByteFormatter.Format(300_000_000);
            check(store.SelectedCount == 1 && store.SelectedBytes == 300_000_000
                && selectionSummary.Text.Contains("已选") && selectionSummary.Text.Contains(slackBytes)
                && (btnClean.Content?.ToString()?.Contains(slackBytes) ?? false),
                "Safe-mode App Caches selection size and button exclude the forbidden Slack CacheStorage subpath"
                + $" [selected={store.SelectedBytes};summary={selectionSummary.Text};button={btnClean.Content}]");

            store.SelectedTab = AppTab.DevTools;
            store.DevFilter = DevSectionFilter.GlobalCache;
            store.ApplyDevFilter();
            await Task.Delay(240);
            var devView = DetailHost.Children.OfType<DevToolsView>().Single();
            var tabGlobal = (Button)devView.FindName("TabGlobalBtn");
            var tabProject = (Button)devView.FindName("TabProjectBtn");
            var tabOnDemand = (Button)devView.FindName("TabOnDemandBtn");
            var cleanDev = (Button)devView.FindName("CleanSelectedBtn");
            var devSelection = (TextBlock)devView.FindName("SelectionSummary");
            var devSubtitleStrong = TxtSubpageSummaryStrong;
            var devSubtitleLabel = TxtSubpageSummaryLabel;
            string devSize = ByteFormatter.Format(1_100_000_000);
            string scannedDev = ByteFormatter.Format(1_700_000_000);
            check(store.DevGlobalCacheCount == 2 && store.DevGlobalCacheBytes == 1_100_000_000
                && devSubtitleStrong.Text == scannedDev && devSubtitleLabel.Text == "可永久删除"
                && Equals(tabGlobal.Content, $"全局缓存 (2) · 可永久删除 {devSize}")
                && tabProject.Content?.ToString()?.Contains("(0) · 可永久删除 ") == true
                && tabOnDemand.Content?.ToString()?.Contains("(0) · 可永久删除 ") == true,
                "Safe-mode Dev Tools tabs count only allowlisted per-path cleanable bytes and separate scanned totals"
                + $" [count={store.DevGlobalCacheCount};bytes={store.DevGlobalCacheBytes};global={tabGlobal.Content};project={tabProject.Content};onDemand={tabOnDemand.Content};subtitle={devSubtitleStrong.Text} {devSubtitleLabel.Text}]");

            nuget.IsSelected = true;
            store.NotifyDevSelection();
            await Task.Delay(120);
            string nugetBytes = ByteFormatter.Format(700_000_000);
            check(store.SelectedDevCount == 1 && store.SelectedDevBytes == 700_000_000
                && devSelection.Text.Contains("已选") && devSelection.Text.Contains(nugetBytes)
                && (cleanDev.Content?.ToString()?.Contains(nugetBytes) ?? false),
                "Safe-mode Dev Tools selection size and button exclude NuGetScratch and disabled rows"
                + $" [selected={store.SelectedDevBytes};summary={devSelection.Text};button={cleanDev.Content}]");

            check(store.TrySwitchMode(CleanupMode.Careful), "Fixture returns to Careful mode for scanned capacity comparison");
            await Task.Delay(200);
            slack.IsSelected = true;
            store.NotifySelection();
            nuget.IsSelected = true;
            store.NotifyDevSelection();
            store.SelectedTab = AppTab.AppCaches;
            await Task.Delay(220);
            var carefulCacheView = DetailHost.Children.OfType<AppCachesView>().Single();
            var carefulSafeTab = (Button)carefulCacheView.FindName("TabSafeBtn");
            store.SelectedTab = AppTab.DevTools;
            store.DevFilter = DevSectionFilter.GlobalCache;
            store.ApplyDevFilter();
            await Task.Delay(220);
            var carefulDevView = DetailHost.Children.OfType<DevToolsView>().Single();
            var carefulGlobalTab = (Button)carefulDevView.FindName("TabGlobalBtn");
            check(store.SafeCacheFilterCount == 3 && store.SafeCacheFilterBytes == 2_500_000_000
                && store.DevGlobalCacheCount == 3 && store.DevGlobalCacheBytes == 1_700_000_000
                && store.SelectedBytes == 400_000_000 && store.SelectedDevBytes == 1_000_000_000
                && Equals(carefulSafeTab.Content, $"可放心清理 (3 · {scannedCaches})")
                && Equals(carefulGlobalTab.Content, "全局缓存 (3)"),
                "Careful-mode tab summaries and selected sizes return to full scanned rows including excluded subpaths"
                + $" [safeTab={carefulSafeTab.Content};devTab={carefulGlobalTab.Content};selected={store.SelectedBytes}/{store.SelectedDevBytes}]");
        }
        catch (Exception ex) { check(false, "Safe-mode capacity summary probe threw: " + ex); }
        finally
        {
            if (store.Mode != originalMode && store.CanSwitchMode)
            {
                try { store.TrySwitchMode(originalMode); } catch { }
            }
            Environment.SetEnvironmentVariable("LOCALAPPDATA", originalLocalAppData);
            Environment.SetEnvironmentVariable("APPDATA", originalAppData);
            Environment.SetEnvironmentVariable("USERPROFILE", originalUserProfile);
            store.Settings.SelectedDrive = originalDrive;
            store.Settings.ExcludedPaths.Clear();
            store.Settings.ExcludedPaths.AddRange(originalExcluded);
            store.TestSkipScopeScan = true;
            store.InvalidateAnalysis();
            store.RefreshDisk();
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalPhases[0]); store.TestSetSlotPhase(CleanCategory.DevTools, originalPhases[1]);
            store.LargePhase = originalPhases[2]; store.OneDrivePhase = originalPhases[3];
            store.UninstallPhase = originalPhases[4]; store.OptimizationPhase = originalPhases[5];
            store.EverythingElsePhase = originalPhases[6];
            store.LastCleanOutcome = originalOutcome;
            store.ShowCelebration = originalShow;
            store.SelectedTab = originalTab;
            store.TestSkipScopeScan = originalSkip;
            Loc.SetLanguage(originalLanguage);
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            if (sandboxRoot is not null)
                try { if (Directory.Exists(sandboxRoot)) Directory.Delete(sandboxRoot, recursive: true); } catch { }
            await Task.Delay(180);
        }
    }

    private async Task VerifyZeroCleanableSafeModeUiAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalEdge = AutomaticCleanupPolicy.TestEdgeActivity;
        var originalCaches = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalPhases = new[] { store.CachePhase, store.DevPhase, store.LargePhase, store.OneDrivePhase,
            store.UninstallPhase, store.OptimizationPhase, store.EverythingElsePhase };
        var originalMode = store.Mode;
        var originalTab = store.SelectedTab;
        var originalLanguage = Loc.CurrentLanguage;
        var originalLocalAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        var originalAppData = Environment.GetEnvironmentVariable("APPDATA");
        var originalUserProfile = Environment.GetEnvironmentVariable("USERPROFILE");
        var originalDrive = store.Settings.SelectedDrive;
        var originalExcluded = store.Settings.ExcludedPaths.ToArray();
        var originalSkip = store.TestSkipScopeScan;
        var originalOutcome = store.LastCleanOutcome;
        var originalShow = store.ShowCelebration;
        var originalFilter = store.CurrentFilter;
        var originalDevFilter = store.DevFilter;
        string? sandboxRoot = null;
        try
        {
            Loc.SetLanguage("zh");
            store.TestSkipScopeScan = true;
            sandboxRoot = Path.Combine(Path.GetTempPath(), "PurgeZeroSafe-" + Guid.NewGuid().ToString("N"));
            string sandboxLocal = Path.Combine(sandboxRoot, "Local");
            string sandboxRoaming = Path.Combine(sandboxRoot, "Roaming");
            string sandboxHome = Path.Combine(sandboxRoot, "Home");
            Directory.CreateDirectory(sandboxLocal);
            Directory.CreateDirectory(sandboxRoaming);
            Directory.CreateDirectory(sandboxHome);
            Environment.SetEnvironmentVariable("LOCALAPPDATA", sandboxLocal);
            Environment.SetEnvironmentVariable("APPDATA", sandboxRoaming);
            Environment.SetEnvironmentVariable("USERPROFILE", sandboxHome);
            store.Settings.SelectedDrive = DriveVolumeItem.AllDrivesKey;
            store.Settings.ExcludedPaths.Clear();
            store.RefreshDisk();
            if (store.Mode != CleanupMode.Safe && !store.TrySwitchMode(CleanupMode.Safe))
                throw new InvalidOperationException("Fixture could not enter Safe mode for zero-cleanable rows.");
            await Task.Delay(140);
            var realCatalog = CacheCatalog.Entries;
            CatalogEntry Real(string key) => realCatalog.Single(entry => entry.Key == key);
            string slackCache = Path.Combine(sandboxRoaming, "Slack", "Cache");
            string slackStorage = Path.Combine(sandboxRoaming, "Slack", "Service Worker", "CacheStorage");
            string nugetCache = Path.Combine(sandboxLocal, "NuGet", "v3-cache");
            string nugetScratch = Path.Combine(sandboxLocal, "Temp", "NuGetScratch");
            var zeroSlack = new CacheItem
            {
                Entry = Real("slack"), Paths = [slackCache, slackStorage], Bytes = 300_000_000,
                LastModified = DateTime.Now,
                CleanupTargets = [new(slackCache, 0), new(slackStorage, 300_000_000)],
            };
            var zeroNuget = new DevItem
            {
                Id = "dev-nuget-http", Title = "NuGet HTTP Cache", Subtitle = "", Explanation = "fixture",
                Paths = [nugetCache, nugetScratch], Bytes = 300_000_000, LastModified = DateTime.Now,
                Level = SafetyLevel.Safe, Section = DevSectionKind.GlobalCache,
                CleanupTargets = [new(nugetCache, 0), new(nugetScratch, 300_000_000)],
            };
            store.CacheItems.Clear();
            store.CacheItems.Add(zeroSlack);
            store.DevItems.Clear();
            store.DevItems.Add(zeroNuget);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.Done);
            store.SetFilter(SafetyFilter.Safe);
            store.DevFilter = DevSectionFilter.GlobalCache;
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            store.NotifySelection();
            store.NotifyDevSelection();
            await Task.Delay(240);
            const string expectedHint = "当前无可永久清理内容，剩余文件仅支持移入回收站";
            bool restrictionOk = zeroSlack.PermanentRestriction == PermanentSkipReason.NoPermanentContent
                && zeroNuget.PermanentRestriction == PermanentSkipReason.NoPermanentContent
                && !zeroSlack.CanSelect && !zeroNuget.CanSelect
                && zeroSlack.PermanentHintText == expectedHint && zeroNuget.PermanentHintText == expectedHint;

            store.SelectedTab = AppTab.AppCaches;
            await Task.Delay(220);
            var cacheView = DetailHost.Children.OfType<AppCachesView>().Single();
            var cacheList = (ListView)cacheView.FindName("ItemsList");
            var btnClean = (Button)cacheView.FindName("BtnCleanSelected");
            var summary = (TextBlock)cacheView.FindName("TxtSelectionSummary");
            async Task<FrameworkElement?> RowAsync(ListView list, object item)
            {
                for (int i = 0; i < 20; i++)
                {
                    list.UpdateLayout();
                    if (list.ContainerFromItem(item) is ListViewItem { ContentTemplateRoot: FrameworkElement root })
                        return root;
                    list.ScrollIntoView(item);
                    await Task.Delay(50);
                }
                return null;
            }
            cacheList.UpdateLayout();
            await Task.Delay(100);
            var slackRow = await RowAsync(cacheList, zeroSlack);
            var slackCheck = FindProbeDescendant<CheckBox>(slackRow);
            var slackHint = FindNamedProbeDescendant<TextBlock>(slackRow, "TxtPermanentHint");
            bool slackUi = slackCheck is { IsEnabled: false }
                && slackHint is { Visibility: Visibility.Visible } && slackHint.Text == expectedHint;
            store.SelectAll(true);
            await Task.Delay(100);
            bool slackSelect = !zeroSlack.IsSelected && store.SelectedCount == 0 && store.SelectedBytes == 0
                && !btnClean.IsEnabled && summary.Visibility == Visibility.Collapsed && summary.Text == "";
            check(restrictionOk && slackUi && slackSelect,
                "A zero-cleanable app-cache row is disabled with a plain-language hint, excluded from select-all and never counted as selected"
                + $" [restriction={zeroSlack.PermanentRestriction};hint={slackHint?.Text};check={slackCheck?.IsEnabled};selected={store.SelectedCount}/{store.SelectedBytes};button={btnClean.IsEnabled};summary={summary.Text}]");

            string chromePath = Path.Combine(sandboxLocal, "Google", "Chrome", "User Data", "Default", "Cache");
            string edgePath = Path.Combine(sandboxLocal, "Microsoft", "Edge", "User Data", "Default", "Cache");
            CacheItem Browser(string key, string path, long bytes) => new()
            {
                Entry = Real(key), Paths = [path], Bytes = bytes, LastModified = DateTime.Now,
                CleanupTargets = [new(path, bytes)],
            };
            var chrome = Browser("chrome", chromePath, 120_000_000);
            var edge = Browser("edge", edgePath, 80_000_000);
            var selectAll = (CheckBox)cacheView.FindName("ChkSelectAll");
            AutomaticCleanupPolicy.TestEdgeActivity = () => EdgeActivity.Running;
            store.CacheItems.Add(chrome);
            store.CacheItems.Add(edge);
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            store.SelectAll(true);
            bool Matches(bool? all) => store.IsAllSelected == all && selectAll.IsChecked == all
                && chrome.IsSelected && !edge.IsSelected && !zeroSlack.IsSelected
                && store.SelectedCount == 1 && store.SelectedBytes == chrome.Bytes
                && summary.Text == store.SelectedSummaryText;
            bool initialAll = Matches(true);
            AutomaticCleanupPolicy.TestEdgeActivity = () => EdgeActivity.Idle;
            store.RefreshAutomaticCleanupEstimate();
            check(initialAll && edge.CanSelect && Matches(null),
                "Running to idle Edge immediately changes select-all to partial and keeps the Chrome summary");
            AutomaticCleanupPolicy.TestEdgeActivity = () => EdgeActivity.Running;
            store.RefreshAutomaticCleanupEstimate();
            check(!edge.CanSelect && Matches(true),
                "Idle to running Edge restores select-all while ignoring a zero-cleanable row");
            AutomaticCleanupPolicy.TestEdgeActivity = () => EdgeActivity.Idle;
            store.RefreshAutomaticCleanupEstimate();
            store.SelectAll(true);
            bool bothSelected = store.SelectedBytes == chrome.Bytes + edge.Bytes;
            AutomaticCleanupPolicy.TestEdgeActivity = () => EdgeActivity.Running;
            store.RefreshAutomaticCleanupEstimate();
            check(bothSelected && Matches(true), "Starting Edge clears its selection and removes its bytes");

            store.SelectedTab = AppTab.DevTools;
            store.DevFilter = DevSectionFilter.GlobalCache;
            store.ApplyDevFilter();
            await Task.Delay(240);
            var devView = DetailHost.Children.OfType<DevToolsView>().Single();
            var devList = (ListView)devView.FindName("DevListView");
            var cleanDev = (Button)devView.FindName("CleanSelectedBtn");
            var devSummary = (TextBlock)devView.FindName("SelectionSummary");
            devList.UpdateLayout();
            await Task.Delay(100);
            var nugetRow = await RowAsync(devList, zeroNuget);
            var nugetCheck = FindProbeDescendant<CheckBox>(nugetRow);
            var nugetHint = FindNamedProbeDescendant<TextBlock>(nugetRow, "TxtPermanentHint");
            store.SelectAllDev(true);
            await Task.Delay(100);
            bool nugetUi = nugetCheck is { IsEnabled: false }
                && nugetHint is { Visibility: Visibility.Visible } && nugetHint.Text == expectedHint
                && !zeroNuget.IsSelected && store.SelectedDevCount == 0 && store.SelectedDevBytes == 0
                && !cleanDev.IsEnabled && devSummary.Visibility == Visibility.Collapsed && devSummary.Text == ""
                && store.DevGlobalCacheCount == 0 && store.DevGlobalCacheBytes == 0;
            check(nugetUi,
                "A NuGet row with v3-cache = 0 and NuGetScratch = 300 MB is disabled, excluded from select-all and matches its count/button state"
                + $" [restriction={zeroNuget.PermanentRestriction};hint={nugetHint?.Text};check={nugetCheck?.IsEnabled};selected={store.SelectedDevCount}/{store.SelectedDevBytes};button={cleanDev.IsEnabled};summary={devSummary.Text};count={store.DevGlobalCacheCount}]");
        }
        catch (Exception ex) { check(false, "Zero-cleanable Safe-mode probe threw: " + ex); }
        finally
        {
            AutomaticCleanupPolicy.TestEdgeActivity = originalEdge;
            if (store.Mode != originalMode && store.CanSwitchMode)
            {
                try { store.TrySwitchMode(originalMode); } catch { }
            }
            Environment.SetEnvironmentVariable("LOCALAPPDATA", originalLocalAppData);
            Environment.SetEnvironmentVariable("APPDATA", originalAppData);
            Environment.SetEnvironmentVariable("USERPROFILE", originalUserProfile);
            store.Settings.SelectedDrive = originalDrive;
            store.Settings.ExcludedPaths.Clear();
            store.Settings.ExcludedPaths.AddRange(originalExcluded);
            store.TestSkipScopeScan = true;
            store.InvalidateAnalysis();
            store.RefreshDisk();
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalPhases[0]); store.TestSetSlotPhase(CleanCategory.DevTools, originalPhases[1]);
            store.LargePhase = originalPhases[2]; store.OneDrivePhase = originalPhases[3];
            store.UninstallPhase = originalPhases[4]; store.OptimizationPhase = originalPhases[5];
            store.EverythingElsePhase = originalPhases[6];
            store.DevFilter = originalDevFilter;
            store.SetFilter(originalFilter == SafetyFilter.CheckFirst ? SafetyFilter.Safe : originalFilter);
            store.SelectedTab = originalTab;
            store.LastCleanOutcome = originalOutcome;
            store.ShowCelebration = originalShow;
            store.TestSkipScopeScan = originalSkip;
            Loc.SetLanguage(originalLanguage);
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            if (sandboxRoot is not null)
                try { if (Directory.Exists(sandboxRoot)) Directory.Delete(sandboxRoot, recursive: true); } catch { }
            await Task.Delay(180);
        }
    }

    private async Task VerifySafePreparationCancellationAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalMode = store.Mode;
        var originalGate = store.TestPermanentBuildGate;
        var originalPreparedGate = store.TestPermanentPreparedGate;
        var originalCaches = store.CacheItems.ToArray();
        var originalPhases = new[] { store.CachePhase, store.DevPhase, store.LargePhase, store.OneDrivePhase,
            store.UninstallPhase, store.OptimizationPhase, store.EverythingElsePhase };
        var originalLanguage = Loc.CurrentLanguage;
        try
        {
            Loc.SetLanguage("zh");
            for (int i = 0; i < 100 && (store.IsScanning || store.IsCleaning || store.ActiveClean is not null); i++)
                await Task.Delay(25);
            if (store.Mode != CleanupMode.Safe && !store.TrySwitchMode(CleanupMode.Safe))
                throw new InvalidOperationException("Fixture could not enter Safe mode for the preparation cancellation probe.");
            await Task.Delay(120);
            var chrome = new CacheItem
            {
                Entry = CacheCatalog.Entries.Single(entry => entry.Key == "chrome"),
                Paths = [], Bytes = 1024, LastModified = DateTime.Now,
                CleanupTargets = [new(@"C:\fixture-cancel", 1024)]
            };
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken observed = default;
            store.TestPermanentBuildGate = async token =>
            {
                observed = token;
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
            };
            var pending = store.PrepareSafePermanentAsync([chrome], [], CleanupOrigin.InteractiveAppCaches);
            bool startedOk = await Task.WhenAny(started.Task, Task.Delay(TimeSpan.FromSeconds(5))) == started.Task;
            bool switched = store.TrySwitchMode(CleanupMode.Careful);
            SafeCleanPreparation? prepared = null;
            if (startedOk)
            {
                try { prepared = await pending.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (OperationCanceledException) { }
            }
            check(startedOk && switched && prepared is null && observed.IsCancellationRequested
                && store.Mode == CleanupMode.Careful,
                "Switching mode cancels the Safe-mode background preparation immediately"
                + $" [started={startedOk};switched={switched};prepared={(prepared is null ? "null" : "value")};cancelled={observed.IsCancellationRequested};mode={store.Mode}]");

            if (store.Mode != CleanupMode.Safe && !store.TrySwitchMode(CleanupMode.Safe))
                throw new InvalidOperationException("Fixture could not re-enter Safe mode for the generation recheck probe.");
            await Task.Delay(120);
            store.TestPermanentBuildGate = null;
            var preparedStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releasePrepared = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestPermanentPreparedGate = async _ =>
            {
                preparedStarted.TrySetResult(true);
                await releasePrepared.Task;
            };
            var pendingAfterBuild = store.PrepareSafePermanentAsync([chrome], [], CleanupOrigin.InteractiveAppCaches);
            bool preparedReached = await Task.WhenAny(preparedStarted.Task, Task.Delay(TimeSpan.FromSeconds(5))) == preparedStarted.Task;
            store.CancelSafePreparation();
            releasePrepared.TrySetResult(true);
            SafeCleanPreparation? cancelledAfterBuild = null;
            if (preparedReached)
            {
                try { cancelledAfterBuild = await pendingAfterBuild.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (OperationCanceledException) { }
            }
            check(preparedReached && cancelledAfterBuild is null,
                "Cancellation after preparation completed but before returning discards the prepared session"
                + $" [prepared={preparedReached};result={(cancelledAfterBuild is null ? "null" : "value")}]");

            store.TestPermanentPreparedGate = null;
            var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestPermanentPreparedGate = async _ =>
            {
                firstStarted.TrySetResult(true);
                await releaseFirst.Task;
            };
            var firstPending = store.PrepareSafePermanentAsync([chrome], [], CleanupOrigin.InteractiveAppCaches);
            bool firstReached = await Task.WhenAny(firstStarted.Task, Task.Delay(TimeSpan.FromSeconds(5))) == firstStarted.Task;
            store.TestPermanentPreparedGate = null;
            var latest = await store.PrepareSafePermanentAsync([chrome], [], CleanupOrigin.InteractiveAppCaches);
            releaseFirst.TrySetResult(true);
            SafeCleanPreparation? older = null;
            if (firstReached)
            {
                try { older = await firstPending.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (OperationCanceledException) { }
            }
            check(firstReached && older is null && latest is not null,
                "A superseding Safe-mode preparation cancels the older generation so only the latest session returns"
                + $" [first={firstReached};older={(older is null ? "null" : "value")};latest={(latest is null ? "null" : "value")}]");
        }
        catch (Exception ex) { check(false, "Safe-mode preparation cancellation probe threw: " + ex); }
        finally
        {
            store.TestPermanentBuildGate = originalGate;
            store.TestPermanentPreparedGate = originalPreparedGate;
            if (store.Mode != originalMode && store.CanSwitchMode)
            {
                try { store.TrySwitchMode(originalMode); } catch { }
            }
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned); store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            store.LargePhase = ScanPhase.NotScanned; store.OneDrivePhase = ScanPhase.NotScanned;
            store.UninstallPhase = ScanPhase.NotScanned; store.OptimizationPhase = ScanPhase.NotScanned;
            store.EverythingElsePhase = ScanPhase.NotScanned;
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalPhases[0]); store.TestSetSlotPhase(CleanCategory.DevTools, originalPhases[1]);
            store.LargePhase = originalPhases[2]; store.OneDrivePhase = originalPhases[3];
            store.UninstallPhase = originalPhases[4]; store.OptimizationPhase = originalPhases[5];
            store.EverythingElsePhase = originalPhases[6];
            Loc.SetLanguage(originalLanguage);
            store.RefreshAllFilteredViews();
            await Task.Delay(160);
        }
    }

    private async Task VerifyResultCtaAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalOutcome = store.LastCleanOutcome;
        var originalShow = store.ShowCelebration;
        var originalMode = store.Mode;
        var originalLanguage = Loc.CurrentLanguage;
        var originalHistory = store.History.Entries.ToList();
        var priorEmpty = RecycleBin.TestEmptyAsync;
        var priorProbe = RecycleBin.TestVolumeProbe;
        var originalSize = AppWindow.Size;
        var originalAppearance = store.Settings.Appearance;
        ContentDialog? FindDialog(Func<ContentDialog, bool>? predicate = null) =>
            VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
                .Select(popup => FindProbeDescendant<ContentDialog>(popup.Child))
                .FirstOrDefault(dialog => dialog is not null && (predicate is null || predicate(dialog)));
        async Task<ContentDialog?> WaitDialog(Func<ContentDialog, bool>? predicate = null)
        {
            for (int i = 0; i < 80; i++)
            {
                var found = FindDialog(predicate);
                if (found is not null) return found;
                await Task.Delay(50);
            }
            return null;
        }
        try
        {
            Loc.SetLanguage("zh");
            if (store.Mode != CleanupMode.Careful && !store.TrySwitchMode(CleanupMode.Careful))
                throw new InvalidOperationException("Fixture could not enter Careful mode for the CTA probe.");
            AppWindow.Resize(new(1040, 720));
            await Task.Delay(220);
            var volumeA = new VolumeSpaceDelta(@"C:\", @"\\?\Volume{cta-a}\", 101, 1000, 1200);
            var volumeY = new VolumeSpaceDelta(@"Y:\", @"\\?\Volume{cta-y}\", 202, 5000, 5200);
            var unlocated = new VolumeSpaceDelta("Opera", "", 0, null, null);
            var outcome = new CleanOutcome(200, 2, ["a", "b"], [], Action: CleanAction.RecycleBin,
                MovedEstimatedBytes: 200, Volumes: [volumeA, volumeY, unlocated],
                CleanedVolumes: [
                    new CleanVolumeIdentity(@"C:\", @"\\?\Volume{cta-a}\", 101),
                    new CleanVolumeIdentity(@"Y:\", @"\\?\Volume{cta-y}\", 202)]);
            var historyBefore = new HistoryEntry
            {
                Date = DateTime.Now, Trigger = "manual", ItemCount = 2, Action = CleanAction.RecycleBin,
                MovedEstimatedBytes = 200, Volumes = [volumeA, volumeY]
            };
            store.History.Entries.Clear();
            store.History.Entries.Add(historyBefore);
            store.LastCleanOutcome = outcome;
            store.ShowCelebration = true;
            await Task.Delay(260);
            var recoveryPanel = CelebrationControl.FindName("RecoveryPanel") as StackPanel;
            var recoveryHint = CelebrationControl.FindName("TxtRecoveryHint") as TextBlock;
            var emptyButton = CelebrationControl.FindName("BtnEmptyRecycleBin") as Button;
            check(recoveryPanel is { Visibility: Visibility.Visible }
                && recoveryHint is { Visibility: Visibility.Visible }
                && recoveryHint.Text == "可尝试在 Windows 回收站恢复，清空或系统移除后可能无法恢复"
                && emptyButton is { Visibility: Visibility.Visible }
                && Equals(emptyButton.Content, "清空回收站释放空间")
                && AutomationProperties.GetName(emptyButton) == "清空回收站释放空间",
                "Careful result shows the honest recovery hint and the result-scoped Recycle Bin CTA");
            store.TrySwitchMode(CleanupMode.Safe);
            store.LastCleanOutcome = outcome;
            store.ShowCelebration = true;
            await Task.Delay(200);
            bool safeModeHidden = store.Mode == CleanupMode.Safe
                && recoveryPanel is { Visibility: Visibility.Collapsed }
                && emptyButton is { Visibility: Visibility.Collapsed };
            check(safeModeHidden, "Safe mode recycle-style result hides the Recycle Bin CTA");
            store.TrySwitchMode(CleanupMode.Careful);
            store.LastCleanOutcome = outcome;
            store.ShowCelebration = true;
            await Task.Delay(200);
            store.ShowCelebration = false;
            await Task.Delay(80);
            store.LastCleanOutcome = new CleanOutcome(0, 0, [], [], Action: CleanAction.PermanentDelete,
                DeletedCount: 1, DeletedLogicalBytes: 2048, Volumes: [volumeA]);
            store.ShowCelebration = true;
            await Task.Delay(180);
            check(recoveryPanel is { Visibility: Visibility.Collapsed }
                && emptyButton is { Visibility: Visibility.Collapsed },
                "Permanent deletion result hides the recovery hint and the Recycle Bin CTA");
            store.ShowCelebration = false;
            await Task.Delay(80);
            store.LastCleanOutcome = outcome;
            store.ShowCelebration = true;
            await Task.Delay(180);

            bool swapProbe = false;
            RecycleBin.TestVolumeProbe = root => swapProbe
                ? new VolumeSpaceProbe(@"\\?\Volume{swapped}\", 999, 9000)
                : root.StartsWith(@"C:", StringComparison.OrdinalIgnoreCase)
                    ? new VolumeSpaceProbe(@"\\?\Volume{cta-a}\", 101, 1000)
                    : new VolumeSpaceProbe(@"\\?\Volume{cta-y}\", 202, 5000);
            int emptyCalls = 0;
            var capturedRoots = new List<string>();
            RecycleBin.TestEmptyAsync = roots =>
            {
                emptyCalls++;
                capturedRoots.AddRange(roots);
                return Task.FromResult(new TrashActionResult(roots.Count, []));
            };

            swapProbe = true;
            var preClickPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(emptyButton!);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)preClickPeer.GetPattern(
                Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            var preClickDialog = await WaitDialog(dialog => Equals(dialog.CloseButtonText, "OK"));
            bool preClickRefused = preClickDialog?.Content is TextBlock { Text: var preClickText }
                && preClickText.Contains("清理后发生变化") && emptyCalls == 0
                && FindDialog(dialog => Equals(dialog.CloseButtonText, "取消")) is null;
            check(preClickRefused,
                "A drive swapped after cleanup and before clicking the CTA is refused without emptying"
                + (preClickRefused ? "" : $" [empty={emptyCalls};dialog={(preClickDialog?.Content as TextBlock)?.Text ?? "null"}]"));
            preClickDialog?.Hide();
            await Task.Delay(220);
            swapProbe = false;
            await Task.Delay(80);

            var buttonPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(emptyButton!);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)buttonPeer.GetPattern(
                Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            var confirmation = await WaitDialog(dialog => Equals(dialog.CloseButtonText, "取消"));
            bool confirmationDefaultsCancel = confirmation is { DefaultButton: ContentDialogButton.Close }
                && Equals(confirmation.Title, "清空回收站释放空间？")
                && confirmation.Content is TextBlock { Text: var detail }
                && detail.Contains(@"C:\") && detail.Contains(@"Y:\");
            swapProbe = true;
            var (swappedInvoked, _) = confirmation is not null
                ? await InvokeDialogButtonAsync(confirmation, "永久清空") : (false, "no confirmation");
            var resultDialog = await WaitDialog(dialog => Equals(dialog.CloseButtonText, "OK"));
            bool swappedAborted = confirmationDefaultsCancel && swappedInvoked && emptyCalls == 0
                && resultDialog?.Content is TextBlock { Text: var swappedText }
                && swappedText.Contains("清理后发生变化");
            check(swappedAborted,
                "Result Recycle Bin CTA opens a default-canceled confirmation and aborts when the frozen volume identity changes"
                + (swappedAborted ? "" : $" [cancel={confirmationDefaultsCancel};invoked={swappedInvoked};empty={emptyCalls};text={(resultDialog?.Content as TextBlock)?.Text ?? "null"}]"));
            resultDialog?.Hide();
            await Task.Delay(260);

            swapProbe = false;
            emptyCalls = 0;
            capturedRoots.Clear();
            buttonPeer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(emptyButton!);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)buttonPeer.GetPattern(
                Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            confirmation = await WaitDialog(dialog => Equals(dialog.CloseButtonText, "取消")
                && !ReferenceEquals(dialog, resultDialog));
            var (okInvoked, _) = confirmation is not null
                ? await InvokeDialogButtonAsync(confirmation, "永久清空") : (false, "no confirmation");
            resultDialog = await WaitDialog(dialog => Equals(dialog.CloseButtonText, "OK"));
            bool rootsBound = capturedRoots.SequenceEqual([@"C:\", @"Y:\"])
                && capturedRoots.SequenceEqual(CleanResultCta.ResultRoots(outcome))
                && !capturedRoots.Contains("ALL");
            bool successDialog = resultDialog?.Content is TextBlock { Text: var doneText }
                && doneText.Contains("回收站已清空") && doneText.Contains("目标盘可用空间实测变化");
            bool historyUntouched = store.History.Entries.Count == 1
                && ReferenceEquals(store.History.Entries[0], historyBefore)
                && historyBefore.ItemCount == 2 && historyBefore.MovedEstimatedBytes == 200
                && historyBefore.Volumes.Count == 2
                && ReferenceEquals(store.LastCleanOutcome, outcome)
                && outcome.MovedCount == 2 && outcome.Volumes is { Count: 3 }
                && outcome.CleanedVolumes is { Count: 2 }
                && outcome.MovedEstimatedBytes == 200;
            check(okInvoked && rootsBound && successDialog && historyUntouched,
                "Result Recycle Bin CTA empties only the result volume roots and leaves the prior result/history untouched"
                + (okInvoked && rootsBound && successDialog && historyUntouched ? "" :
                    $" [invoked={okInvoked};roots={string.Join(",", capturedRoots)};empty={emptyCalls};dialog={(resultDialog?.Content as TextBlock)?.Text ?? "null"};history={historyUntouched}]"));
            resultDialog?.Hide();
            await Task.Delay(220);

            string volumeDir = Path.Combine(Path.GetTempPath(), "PurgeCtaIdentity-" + Guid.NewGuid().ToString("N"));
            var originalVolumePolicy = CarefulRecycleAdapter.TestVolumePolicyProbe;
            var originalVolumeUsage = CarefulRecycleAdapter.TestRecycleBinUsageProbe;
            var originalVolumeOperation = CarefulRecycleAdapter.TestRecycleOperation;
            try
            {
                Directory.CreateDirectory(volumeDir);
                string volumeFile = Path.Combine(volumeDir, "cache.bin");
                File.WriteAllBytes(volumeFile, new byte[64]);
                CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 4096);
                CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);
                CarefulRecycleAdapter.TestRecycleOperation = _ =>
                    new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
                string volumeRoot = Path.GetPathRoot(volumeDir)!;
                var volumeScope = new PathScope([volumeRoot]);
                var volumeEntry = new CatalogEntry
                {
                    Key = "fixture-cta-volume", Tag = "safe", Mode = "folder", Paths = [volumeDir],
                };
                var volumeItem = new CacheItem
                {
                    Entry = volumeEntry, Paths = [volumeDir], Bytes = 64, LastModified = DateTime.Now,
                    CleanupTargets = [new(volumeDir, 64)],
                };
                var volumePlan = FileDeleter.CreatePlan([volumeItem], [], volumeScope, carefulRecycle: true);
                var volumeOutcome = FileDeleter.ExecutePlan(volumePlan, volumeScope, new CleanProgress(0));
                var realProbe = VolumeSpaceSampler.DefaultProbe(volumeRoot);
                var executionIdentity = volumeOutcome.ExecutionVolumes?.SingleOrDefault();
                var wrongSample = VolumeSpaceSampler.Begin([volumeDir],
                    _ => new VolumeSpaceProbe(@"\\?\Volume{cta-unrelated}", 999, 1000), _ => volumeRoot);
                var wrongBinding = CleanResultCta.BindResultVolumes(wrongSample.Complete(), volumeOutcome.ExecutionVolumes);
                var wrongOutcome = new CleanOutcome(64, 1, [volumeDir], [], Action: CleanAction.RecycleBin,
                    MovedEstimatedBytes: 64, ExecutionVolumes: volumeOutcome.ExecutionVolumes, CleanedVolumes: wrongBinding);
                bool identityCarried = volumeOutcome.MovedCount == 1 && executionIdentity is { HasIdentity: true }
                    && executionIdentity.RootPath.Equals(volumeRoot, StringComparison.OrdinalIgnoreCase)
                    && realProbe.VolumeGuid is not null
                    && VolumeSpaceSampler.NormalizeVolumeGuid(executionIdentity.VolumeGuid)
                        == VolumeSpaceSampler.NormalizeVolumeGuid(realProbe.VolumeGuid)
                    && executionIdentity.SerialNumber == realProbe.SerialNumber;
                bool mismatchRejected = wrongBinding.Count == 0
                    && CleanResultCta.ResultRoots(wrongOutcome).Count == 0
                    && !CleanResultCta.ShouldShowEmptyButton(wrongOutcome, CleanupMode.Careful);
                check(identityCarried && mismatchRejected,
                    "FileDeleter returns the execution-verified volume identity and a sampled volume A never enters CleanedVolumes or the CTA when execution verified volume B"
                    + (identityCarried && mismatchRejected ? "" :
                        $" [carried={identityCarried};execution={executionIdentity};probe={realProbe.VolumeGuid}/{realProbe.SerialNumber};wrong={wrongBinding.Count};roots={string.Join(",", CleanResultCta.ResultRoots(wrongOutcome))}]"));
            }
            finally
            {
                CarefulRecycleAdapter.TestVolumePolicyProbe = originalVolumePolicy;
                CarefulRecycleAdapter.TestRecycleBinUsageProbe = originalVolumeUsage;
                CarefulRecycleAdapter.TestRecycleOperation = originalVolumeOperation;
                try { if (Directory.Exists(volumeDir)) Directory.Delete(volumeDir, recursive: true); } catch { }
            }
        }
        finally
        {
            FindDialog()?.Hide();
            RecycleBin.TestEmptyAsync = priorEmpty;
            RecycleBin.TestVolumeProbe = priorProbe;
            store.ShowCelebration = originalShow;
            store.LastCleanOutcome = originalOutcome;
            store.History.Entries.Clear();
            store.History.Entries.AddRange(originalHistory);
            AppData.Save("history.json", store.History);
            if (store.Mode != originalMode && store.CanSwitchMode) store.TrySwitchMode(originalMode);
            AppWindow.Resize(originalSize);
            Theme.ThemeBrushes.ApplyAppearance(originalAppearance, this);
            Loc.SetLanguage(originalLanguage);
            await Task.Delay(220);
        }
    }

    private async Task VerifyRecycleOnlyEntryPointsAsync(PurgeStore store, Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("Purge-isolated-entry-");
        var originalEntries = CacheCatalog.TestEntries;
        var originalCaches = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalCachePhase = store.CachePhase;
        var originalDevPhase = store.DevPhase;
        var originalVolumePolicy = CarefulRecycleAdapter.TestVolumePolicyProbe;
        var originalUsage = CarefulRecycleAdapter.TestRecycleBinUsageProbe;
        var originalOperation = CarefulRecycleAdapter.TestRecycleOperation;
        bool emptyCalled = false;
        try
        {
            RecycleBin.TestEmptyAsync = _ => { emptyCalled = true; return Task.FromResult(new TrashActionResult(1, [])); };
            var modes = new[] { CleanupMode.Careful, CleanupMode.Safe };
            var origins = new[] { CleanupOrigin.TrayQuickClean, CleanupOrigin.OnboardingQuickClean, CleanupOrigin.ScheduledClean };
            foreach (var mode in modes)
            {
                if (store.Mode != mode)
                    check(store.TrySwitchMode(mode), $"Fixture can enter {mode} mode for isolated entry points");
                foreach (var origin in origins)
                {
                    string cacheFolder = Directory.CreateDirectory(Path.Combine(root.FullName, $"{mode}-{origin}-cache")).FullName;
                    string devFolder = Directory.CreateDirectory(Path.Combine(root.FullName, $"{mode}-{origin}-dev")).FullName;
                    File.WriteAllBytes(Path.Combine(cacheFolder, "cache.bin"), new byte[2048]);
                    File.WriteAllBytes(Path.Combine(devFolder, "dev.bin"), new byte[1024]);
                    var entry = new CatalogEntry
                    {
                        Key = "fixture-isolated", Tag = "safe", Mode = "folder", Paths = [cacheFolder], DisplayNameEn = "Fixture"
                    };
                    CacheCatalog.TestEntries = [entry];
                    store.CacheItems.Clear();
                    store.CacheItems.Add(new CacheItem { Entry = entry, Paths = [cacheFolder], Bytes = 2048, LastModified = DateTime.Now });
                    store.DevItems.Clear();
                    store.DevItems.Add(new DevItem
                    {
                        Id = "fixture-isolated-dev", Title = "Fixture dev", Subtitle = "", Explanation = "",
                        Paths = [devFolder], Bytes = 1024, LastModified = DateTime.Now, Level = SafetyLevel.Safe,
                        Section = DevSectionKind.GlobalCache,
                    });
                    store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
                    store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
                    store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
                    store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
                    store.RefreshAutomaticCleanupEstimate();
                    var moved = new List<string>();
                    CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 4096);
                    CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);
                    CarefulRecycleAdapter.TestRecycleOperation = path =>
                    {
                        moved.Add(path);
                        if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path);
                        return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
                    };
                    emptyCalled = false;
                    var outcome = await store.CleanSafeToRecycleBinAsync(origin);
                    bool isolatedOk = outcome is { MovedCount: 2, Action: CleanAction.RecycleBin, RecycleBinEmptyRequested: false,
                            RecycleBinEmptied: false, DeletedCount: 0 } && moved.Count == 2 && !emptyCalled
                        && outcome.Failures.Count == 0 && outcome.MovedPaths.Contains(cacheFolder) && outcome.MovedPaths.Contains(devFolder)
                        && outcome.MovedEstimatedBytes == 3072 && outcome.Volumes is not null;
                    check(isolatedOk, isolatedOk
                        ? $"{origin} in {mode} mode routes app cache and dev cache through the careful recycle-only adapter"
                        : $"{origin} in {mode} mode routes app cache and dev cache through the careful recycle-only adapter" +
                          $" [outcome={(outcome is null ? "null" : $"{outcome.MovedCount}/{outcome.FreedBytes}/{outcome.MovedEstimatedBytes}/{outcome.Action}/{outcome.DeletedCount}")};moved={moved.Count};empty={emptyCalled};canAuto={store.CanAutoCleanSafeItems};scanning={store.IsScanning};cleaning={store.IsCleaning};active={store.ActiveClean is not null};mode={store.Mode};rev={store.ModeRevision};phases={store.CachePhase}/{store.DevPhase}]");
                }
            }
            string homeFolder = Directory.CreateDirectory(Path.Combine(root.FullName, "home-origin")).FullName;
            File.WriteAllBytes(Path.Combine(homeFolder, "cache.bin"), new byte[512]);
            var homeEntry = new CatalogEntry
            {
                Key = "fixture-isolated", Tag = "safe", Mode = "folder", Paths = [homeFolder], DisplayNameEn = "Fixture"
            };
            CacheCatalog.TestEntries = [homeEntry];
            store.CacheItems.Clear();
            store.DevItems.Clear();
            var homeItem = new CacheItem { Entry = homeEntry, Paths = [homeFolder], Bytes = 512, LastModified = DateTime.Now, IsSelected = true };
            store.CacheItems.Add(homeItem);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
            var homeMoved = 0;
            FileDeleter.TestMoveDetailed = _ => { homeMoved++; return new RecycleBin.MoveResult(0, false, false); };
            check(await store.CleanSafeToRecycleBinAsync(CleanupOrigin.InteractiveCleanHome) is null
                && homeMoved == 0 && store.CacheItems.Contains(homeItem),
                "Home interactive origin does not use the recycle-only isolated entry point");

            if (store.Mode != CleanupMode.Careful) check(store.TrySwitchMode(CleanupMode.Careful), "Fixture returns to Careful mode for gate refusals");
            string refusalFolder = Directory.CreateDirectory(Path.Combine(root.FullName, "refusal-cache")).FullName;
            File.WriteAllBytes(Path.Combine(refusalFolder, "cache.bin"), new byte[80_000]);
            var refusalEntry = new CatalogEntry
            {
                Key = "fixture-isolated", Tag = "safe", Mode = "folder", Paths = [refusalFolder], DisplayNameEn = "Fixture"
            };
            CacheCatalog.TestEntries = [refusalEntry];
            store.CacheItems.Clear();
            store.DevItems.Clear();
            store.CacheItems.Add(new CacheItem { Entry = refusalEntry, Paths = [refusalFolder], Bytes = 80_000, LastModified = DateTime.Now });
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
            store.RefreshAutomaticCleanupEstimate();
            int operations = 0;
            CarefulRecycleAdapter.TestRecycleOperation = _ =>
            {
                Interlocked.Increment(ref operations);
                return new CarefulRecycleResult(false, false, CarefulRecycleError.OperationFailed, unchecked((int)0x80004005), "unexpected");
            };
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 1, 4096);
            emptyCalled = false;
            var disabled = await store.CleanSafeToRecycleBinAsync(CleanupOrigin.TrayQuickClean);
            bool disabledOk = disabled is { MovedCount: 0, DeletedCount: 0 } && disabled.Failures.Count == 1
                && !disabled.Failures[0].MayBePartial && operations == 0 && !emptyCalled
                && Directory.Exists(refusalFolder) && File.Exists(Path.Combine(refusalFolder, "cache.bin"));
            check(disabledOk, disabledOk
                ? "A disabled Recycle Bin refuses a recycle-only entry with no permanent fallback or success count"
                : "A disabled Recycle Bin refuses a recycle-only entry with no permanent fallback or success count" +
                  $" [outcome={(disabled is null ? "null" : $"{disabled.MovedCount}/{disabled.Failures.Count}/{disabled.DeletedCount}")};ops={operations};mayPartial={(disabled is { Failures.Count: > 0 } ? disabled.Failures[0].MayBePartial : false)};exists={Directory.Exists(refusalFolder)};canAuto={store.CanAutoCleanSafeItems};items={store.CacheItems.Count};phases={store.CachePhase}/{store.DevPhase};cleaning={store.IsCleaning};scanning={store.IsScanning}]");
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 1);
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 2L * 1024 * 1024, 0);
            var full = await store.CleanSafeToRecycleBinAsync(CleanupOrigin.TrayQuickClean);
            bool fullOk = full is { MovedCount: 0, DeletedCount: 0 } && full.Failures.Count == 1
                && !full.Failures[0].MayBePartial && operations == 0 && !emptyCalled
                && Directory.Exists(refusalFolder) && File.Exists(Path.Combine(refusalFolder, "cache.bin"));
            check(fullOk, fullOk
                ? "A full Recycle Bin refuses a recycle-only entry with no permanent fallback or success count"
                : "A full Recycle Bin refuses a recycle-only entry with no permanent fallback or success count" +
                  $" [outcome={(full is null ? "null" : $"{full.MovedCount}/{full.Failures.Count}/{full.DeletedCount}")};ops={operations};exists={Directory.Exists(refusalFolder)};canAuto={store.CanAutoCleanSafeItems};items={store.CacheItems.Count};phases={store.CachePhase}/{store.DevPhase};cleaning={store.IsCleaning};scanning={store.IsScanning}]");
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 4096);
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);
            CarefulRecycleAdapter.TestRecycleOperation = _ =>
                new CarefulRecycleResult(false, false, CarefulRecycleError.RecycleTargetNotInRecycleBin, unchecked((int)0x80004005),
                    "The recycled item could not be verified in the Recycle Bin");
            var unverified = await store.CleanSafeToRecycleBinAsync(CleanupOrigin.TrayQuickClean);
            bool unverifiedOk = unverified is { MovedCount: 0, DeletedCount: 0 } && unverified.Failures.Count == 1
                && unverified.Failures[0].MayBePartial && !emptyCalled
                && Directory.Exists(refusalFolder) && File.Exists(Path.Combine(refusalFolder, "cache.bin"));
            check(unverifiedOk, unverifiedOk
                ? "A failed recycle verification is refused, recorded as a possibly partial failure and never counted as moved"
                : "A failed recycle verification is refused, recorded as a possibly partial failure and never counted as moved" +
                  $" [outcome={(unverified is null ? "null" : $"{unverified.MovedCount}/{unverified.Failures.Count}/{unverified.DeletedCount}")};mayPartial={(unverified is { Failures.Count: > 0 } ? unverified.Failures[0].MayBePartial : false)};exists={Directory.Exists(refusalFolder)};canAuto={store.CanAutoCleanSafeItems};items={store.CacheItems.Count};phases={store.CachePhase}/{store.DevPhase}]");
            store.DismissCelebration();
            store.LastCleanOutcome = null;
        }
        finally
        {
            FileDeleter.TestMoveDetailed = null;
            CarefulRecycleAdapter.TestVolumePolicyProbe = originalVolumePolicy;
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = originalUsage;
            CarefulRecycleAdapter.TestRecycleOperation = originalOperation;
            RecycleBin.TestEmptyAsync = null;
            CacheCatalog.TestEntries = originalEntries;
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalCachePhase);
            store.TestSetSlotPhase(CleanCategory.DevTools, originalDevPhase);
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            root.Delete(true);
        }
    }

    private async Task VerifyUninstallVolumeAccountingAsync(PurgeStore store, Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("Purge-uninstall-volume-");
        var originalCaches = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalApps = store.InstalledApps.ToArray();
        var originalLeftovers = store.OrphanLeftovers.ToArray();
        var originalCli = store.CliTools.ToArray();
        var originalPhases = new[] { store.CachePhase, store.DevPhase, store.LargePhase, store.OneDrivePhase,
            store.UninstallPhase, store.OptimizationPhase, store.EverythingElsePhase };
        var originalHistory = store.History.Entries.ToList();
        var originalSettings = AppData.Load<AppSettings>("settings.json");
        var originalLastScan = store.LastScan;
        var originalSkip = store.TestSkipScopeScan;
        var priorOutcome = store.LastCleanOutcome;
        var priorCelebration = store.ShowCelebration;
        try
        {
            store.TestSkipScopeScan = true;
            Loc.SetLanguage("zh");
            for (int i = 0; i < 100 && (store.IsScanning || store.IsCleaning || store.ActiveClean is not null); i++)
                await Task.Delay(25);
            var plan = UninstallLeftoverRules.PlanCleanup([], [], []).Freeze();
            var noPathApp = new InstalledAppItem
            {
                Key = "fixture-no-path", DisplayName = "Fixture no path", Publisher = "", DisplayVersion = "",
                AppBytes = 1000, Leftovers = [], InstallLocation = null, UninstallString = null,
            };
            var pure = await store.UninstallAppsAndCleanAsync([noPathApp], plan, cleanLeftovers: false, preferUnattended: false);
            var pureVolumes = pure?.Volumes?.ToList() ?? [];
            var pureSummary = CleanAccounting.SummarizeMeasuredSpace([new HistoryEntry { Volumes = pureVolumes }]);
            check(pureVolumes.Count == 1 && pureVolumes[0] is { RootPath: "Fixture no path", VolumeGuid: "", Delta: null }
                && pureSummary is { HasMeasurement: false, IsComplete: false, MeasuredVolumes: 0, UnknownVolumes: 1 }
                && CleanAccounting.MeasuredSpaceText(pureSummary).Contains("未能测量"),
                "A pure no-install-location uninstall batch records an explicit unknown volume");
            string? locatedRoot = Directory.CreateDirectory(Path.Combine(root.FullName, "installed")).FullName;
            var locatedApp = new InstalledAppItem
            {
                Key = "fixture-located", DisplayName = "Fixture located", Publisher = "", DisplayVersion = "",
                AppBytes = 2000, Leftovers = [], InstallLocation = locatedRoot, UninstallString = null,
            };
            var mixed = await store.UninstallAppsAndCleanAsync([locatedApp, noPathApp], plan, cleanLeftovers: false, preferUnattended: false);
            var mixedVolumes = mixed?.Volumes?.ToList() ?? [];
            var mixedSummary = CleanAccounting.SummarizeMeasuredSpace([new HistoryEntry { Volumes = mixedVolumes }]);
            check(mixedVolumes.Count == 2 && mixedVolumes.Count(volume => volume.IsMeasured) == 1
                && mixedVolumes.Count(volume => !volume.IsMeasured) == 1
                && mixedVolumes.Any(volume => volume.RootPath == "Fixture no path" && volume.Delta is null)
                && mixedSummary is { HasMeasurement: true, IsComplete: false, UnknownVolumes: 1, MeasuredVolumes: 1 }
                && CleanAccounting.MeasuredSpaceText(mixedSummary).Contains("部分实测合计")
                && CleanAccounting.MeasuredSpaceText(mixedSummary).Contains("1 个未测目标"),
                "A mixed known and unknown install-location uninstall batch stays a partial measured total");
            var recorded = store.History.Entries.FirstOrDefault(entry => entry.Trigger == "uninstall");
            check(recorded is not null && recorded.Volumes.Any(volume => !volume.IsMeasured)
                && CleanAccounting.SummarizeMeasuredSpace([recorded]) is { IsComplete: false, UnknownVolumes: 1 },
                "Uninstall history keeps the unlocalized volume marker as partial");
            var firstApp = new InstalledAppItem
            {
                Key = "fixture-first", DisplayName = "Fixture first", Publisher = "", DisplayVersion = "",
                AppBytes = 1234, Leftovers = [], InstallLocation = locatedRoot, UninstallString = "fixture-only",
            };
            PurgeStore.TestUninstall = _ => true;
            void ThrowOnSecond(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(PurgeStore.CleaningLabel) && store.CleaningLabel.Contains(noPathApp.DisplayName))
                    throw new InvalidOperationException("fixture interrupted");
            }
            store.PropertyChanged += ThrowOnSecond;
            try
            {
                var interrupted = await store.UninstallAppsAndCleanAsync([firstApp, noPathApp], plan, cleanLeftovers: false);
                var persisted = AppData.Load<HistoryLog>("history.json").Entries.First();
                check(interrupted is { MovedCount: 1, Failures.Count: 1, Cancelled: false }
                    && persisted is { Trigger: "uninstall", ItemCount: 1, MovedEstimatedBytes: 1234, Action: CleanAction.Mixed }
                    && persisted.Failures.Single().Reason == "fixture interrupted"
                    && persisted.Volumes.Any(v => v.IsMeasured)
                    && persisted.Volumes.Any(v => v.RootPath == noPathApp.DisplayName && !v.IsMeasured)
                    && !store.IsCleaning && store.ActiveClean is null && store.CleaningLabel.Length == 0,
                    "An uninstall PropertyChanged exception after one success persists the mixed batch and releases locks");
            }
            finally
            {
                store.PropertyChanged -= ThrowOnSecond;
                PurgeStore.TestUninstall = null;
            }
        }
        finally
        {
            store.TestSkipScopeScan = originalSkip;
            store.DismissCelebration();
            store.LastCleanOutcome = priorOutcome;
            store.ShowCelebration = priorCelebration;
            store.History.Entries.Clear();
            store.History.Entries.AddRange(originalHistory);
            AppData.Save("history.json", store.History);
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.InstalledApps.Clear();
            foreach (var item in originalApps) store.InstalledApps.Add(item);
            store.OrphanLeftovers.Clear();
            foreach (var item in originalLeftovers) store.OrphanLeftovers.Add(item);
            store.CliTools.Clear();
            foreach (var item in originalCli) store.CliTools.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned); store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.NotScanned);
            store.LargePhase = ScanPhase.NotScanned; store.OneDrivePhase = ScanPhase.NotScanned;
            store.UninstallPhase = ScanPhase.NotScanned; store.OptimizationPhase = ScanPhase.NotScanned;
            store.EverythingElsePhase = ScanPhase.NotScanned;
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalPhases[0]); store.TestSetSlotPhase(CleanCategory.DevTools, originalPhases[1]);
            store.LargePhase = originalPhases[2]; store.OneDrivePhase = originalPhases[3];
            store.UninstallPhase = originalPhases[4]; store.OptimizationPhase = originalPhases[5];
            store.EverythingElsePhase = originalPhases[6];
            store.LastScan = originalLastScan;
            AppData.Save("settings.json", originalSettings);
            store.RefreshAllFilteredViews();
            root.Delete(true);
        }
    }

    private async Task VerifyThrowingListenerRecoveryAsync(PurgeStore store, Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("Purge-throwing-listener-");
        var fixture = Path.Combine(root.FullName, "fixture.txt");
        var originalOutcome = store.LastCleanOutcome;
        var originalCelebration = store.ShowCelebration;
        var originalHistory = store.History.Entries.ToList();
        var originalMode = store.Mode;
        int thrown = 0;
        void ThrowOnStateChange(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(PurgeStore.IsCleaning) or nameof(PurgeStore.ActiveClean)
                or nameof(PurgeStore.ScopeTitle) or nameof(PurgeStore.CleaningLabel))
            {
                thrown++;
                throw new InvalidOperationException("fixture listener failure");
            }
        }
        try
        {
            Loc.SetLanguage("zh");
            for (int i = 0; i < 100 && (store.IsScanning || store.IsCleaning || store.ActiveClean is not null); i++)
                await Task.Delay(25);
            File.WriteAllText(fixture, "fixture");
            FileDeleter.TestMoveDetailed = path =>
            {
                if (string.Equals(path, fixture, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
                return new(0, false, false);
            };
            store.PropertyChanged += ThrowOnStateChange;
            // A throwing listener during ActiveClean/IsCleaning notifications
            // escapes RunCleanAsync, but the outer finally must still release
            // IsCleaning, the refresh lock and ActiveClean so a mode switch works.
            Exception? observed = null;
            try { await store.CleanFixtureAsync(fixture); }
            catch (Exception ex) { observed = ex; }
            store.PropertyChanged -= ThrowOnStateChange;
            bool reset = !store.IsCleaning && store.ActiveClean is null && !store.TestRefreshingAfterClean
                && store.CleaningLabel == "";
            bool switched = store.TrySwitchMode(CleanupMode.Safe) && store.Mode == CleanupMode.Safe;
            bool switchedBack = store.TrySwitchMode(originalMode) && store.Mode == originalMode;
            bool ok = observed is InvalidOperationException && thrown > 0 && reset && switched && switchedBack;
            check(ok, ok
                ? "A throwing PropertyChanged listener cannot leak the clean lock and mode switching recovers"
                : "A throwing PropertyChanged listener cannot leak the clean lock and mode switching recovers" +
                  $" [observed={observed?.GetType().Name};thrown={thrown};cleaning={store.IsCleaning};active={store.ActiveClean is not null};refreshing={store.TestRefreshingAfterClean};label={store.CleaningLabel};mode={store.Mode};switched={switched};back={switchedBack}]");
        }
        finally
        {
            store.PropertyChanged -= ThrowOnStateChange;
            FileDeleter.TestMoveDetailed = null;
            store.DismissCelebration();
            store.LastCleanOutcome = originalOutcome;
            store.ShowCelebration = originalCelebration;
            store.History.Entries.Clear();
            store.History.Entries.AddRange(originalHistory);
            AppData.Save("history.json", store.History);
            if (store.ActiveClean is not null) store.ActiveClean = null;
            if (store.IsCleaning) { store.IsCleaning = false; store.CleaningLabel = ""; }
            store.TestRefreshingAfterClean = false;
            if (store.Mode != originalMode) store.TrySwitchMode(originalMode);
            if (Directory.Exists(root.FullName)) root.Delete(true);
        }
    }

    private async Task VerifyFastScanLayerAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalCaches = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalPhases = new[] { store.CachePhase, store.DevGlobalPhase, store.DevDeepPhase, store.LargePhase,
            store.OneDrivePhase, store.UninstallPhase, store.OptimizationPhase, store.EverythingElsePhase };
        var originalLastScan = store.LastScan;
        var originalMode = store.Mode;
        var originalOutcome = store.LastCleanOutcome;
        var originalShow = store.ShowCelebration;
        var originalHistory = store.History.Entries.ToList();
        var originalAppCachesScan = store.TestAppCachesScan;
        var originalDevGlobalScan = store.TestDevGlobalScan;
        var originalDevDeepScan = store.TestDevDeepScan;
        var originalSkip = store.TestSkipScopeScan;
        var originalEntries = CacheCatalog.TestEntries;
        var originalMove = FileDeleter.TestMoveDetailed;
        var originalSettings = AppData.Load<AppSettings>("settings.json");
        var originalLocalAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        var originalAppData = Environment.GetEnvironmentVariable("APPDATA");
        var originalUserProfile = Environment.GetEnvironmentVariable("USERPROFILE");
        var originalDrive = store.Settings.SelectedDrive;
        var originalExcluded = store.Settings.ExcludedPaths.ToArray();
        var originalFilter = store.DevFilter;
        string? sandboxRoot = null;
        try
        {
            Loc.SetLanguage("zh");
            store.TestSkipScopeScan = true;
            sandboxRoot = Path.Combine(Path.GetTempPath(), "PurgeFastScan-" + Guid.NewGuid().ToString("N"));
            string sandboxLocal = Path.Combine(sandboxRoot, "Local");
            string sandboxRoaming = Path.Combine(sandboxRoot, "Roaming");
            string sandboxHome = Path.Combine(sandboxRoot, "Home");
            Directory.CreateDirectory(sandboxLocal);
            Directory.CreateDirectory(sandboxRoaming);
            Directory.CreateDirectory(sandboxHome);
            Environment.SetEnvironmentVariable("LOCALAPPDATA", sandboxLocal);
            Environment.SetEnvironmentVariable("APPDATA", sandboxRoaming);
            Environment.SetEnvironmentVariable("USERPROFILE", sandboxHome);
            store.Settings.SelectedDrive = DriveVolumeItem.AllDrivesKey;
            store.Settings.ExcludedPaths.Clear();
            store.RefreshDisk();
            if (store.Mode != CleanupMode.Careful && !store.TrySwitchMode(CleanupMode.Careful))
                throw new InvalidOperationException("Fixture could not enter Careful mode.");
            await Task.Delay(120);

            CacheCatalog.TestEntries = null;
            var chromeEntry = CacheCatalog.Entries.Single(entry => entry.Key == "chrome");
            string chromeDir = Directory.CreateDirectory(Path.Combine(sandboxLocal, "Google", "Chrome", "User Data", "Default", "Cache")).FullName;
            string chromeFile = Path.Combine(chromeDir, "cache.bin");
            File.WriteAllBytes(chromeFile, new byte[2048]);
            string npmDir = Directory.CreateDirectory(Path.Combine(sandboxLocal, "npm-cache")).FullName;
            string npmFile = Path.Combine(npmDir, "pkg.tgz");
            File.WriteAllBytes(npmFile, new byte[1024]);
            string deepDir = Directory.CreateDirectory(Path.Combine(sandboxRoot, "deep-artifact")).FullName;
            File.WriteAllBytes(Path.Combine(deepDir, "artifact.bin"), new byte[4096]);

            CacheItem ChromeItem() => new()
            {
                Entry = chromeEntry, Paths = [chromeDir], Bytes = 2048, LastModified = DateTime.Now,
                CleanupTargets = [new(chromeDir, 2048)]
            };
            DevItem NpmItem() => new()
            {
                Id = "dev-npm", Title = "npm Cache", Subtitle = "", Explanation = "fixture",
                Paths = [npmDir], Bytes = 1024, LastModified = DateTime.Now, Level = SafetyLevel.Safe,
                Section = DevSectionKind.GlobalCache, CleanupTargets = [new(npmDir, 1024)]
            };
            DevItem DeepItem() => new()
            {
                Id = "proj:deep", Title = "Deep project", Subtitle = "", Explanation = "fixture",
                Paths = [deepDir], Bytes = 4096, LastModified = DateTime.Now, Level = SafetyLevel.Safe,
                Section = DevSectionKind.ProjectArtifact
            };

            // 1. Out-of-order fast slot completion.
            var appGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var devGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestAppCachesScan = async (_, _) => { await appGate.Task; return Directory.Exists(chromeDir) ? [ChromeItem()] : []; };
            store.TestDevGlobalScan = async (_, _) => { await devGate.Task; return Directory.Exists(npmDir) ? [NpmItem()] : []; };
            store.TestDevDeepScan = (_, _) => Task.FromResult(new List<DevItem> { DeepItem() });
            var scanTask = store.TestStartScanBatchAsync(CleanCategory.AppCaches, CleanCategory.DevGlobalCaches, CleanCategory.DevDeep);
            await Task.Delay(80);
            check(store.IsScanning && store.CachePhase == ScanPhase.Scanning && store.DevGlobalPhase == ScanPhase.Scanning,
                "Fast slots start concurrently in one scan batch");
            appGate.SetResult(true);
            for (int i = 0; i < 80 && store.CachePhase != ScanPhase.Done; i++) await Task.Delay(25);
            check(store.CachePhase == ScanPhase.Done && store.CanViewCleanCategory(CleanCategory.AppCaches)
                && store.DevGlobalPhase == ScanPhase.Scanning && !store.CanViewCleanCategory(CleanCategory.DevGlobalCaches)
                && !store.CanViewCleanEstimate && !store.CanAutoCleanSafeItems,
                "App Caches completes independently while Dev global caches are still scanning");
            devGate.SetResult(true);
            for (int i = 0; i < 80 && store.DevGlobalPhase != ScanPhase.Done; i++) await Task.Delay(25);
            check(store.DevGlobalPhase == ScanPhase.Done && store.CanViewCleanCategory(CleanCategory.DevGlobalCaches)
                && store.CanViewCleanEstimate && store.CanAutoCleanSafeItems && store.CanRequestHomeClean,
                "Both fast slots complete out of order and enable the home estimate and cleanup");
            await scanTask;
            check(store.DevDeepPhase == ScanPhase.Done && store.CanViewCleanCategory(CleanCategory.DevTools)
                && store.DevItems.Any(i => i.Section == DevSectionKind.ProjectArtifact),
                "Deep scan merges into DevItems after the fast slots complete");

            // 2. Failure and cancellation never fake Done.
            store.TestDevDeepScan = (_, _) => Task.FromException<List<DevItem>>(new InvalidOperationException("fixture deep failure"));
            await store.TestStartScanBatchAsync(CleanCategory.DevGlobalCaches, CleanCategory.DevDeep);
            check(store.DevGlobalPhase == ScanPhase.Done && store.DevDeepPhase == ScanPhase.Failed
                && !store.CanViewCleanCategory(CleanCategory.DevDeep) && !store.CanViewCleanCategory(CleanCategory.DevTools)
                && store.CanViewCleanCategory(CleanCategory.DevGlobalCaches),
                "A failed deep scan never fakes a completed DevTools aggregate");
            var cancelGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestDevDeepScan = async (_, token) =>
            {
                using var registration = token.Register(() => cancelGate.TrySetCanceled());
                await cancelGate.Task;
                return [DeepItem()];
            };
            var cancelTask = store.TestStartScanBatchAsync(CleanCategory.DevGlobalCaches, CleanCategory.DevDeep);
            for (int i = 0; i < 80 && store.DevDeepPhase != ScanPhase.Scanning; i++) await Task.Delay(25);
            store.CancelScan();
            await cancelTask;
            check(store.DevDeepPhase == ScanPhase.NotScanned && !store.CanViewCleanCategory(CleanCategory.DevDeep)
                && !store.CanViewCleanCategory(CleanCategory.DevTools),
                "A cancelled deep scan never fakes a completed DevTools aggregate");

            // 3. A late completion from a stopped batch cannot publish.
            var lateGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestDevDeepScan = async (_, _) => { await lateGate.Task; return [DeepItem()]; };
            var lateTask = store.TestStartScanBatchAsync(CleanCategory.DevDeep);
            for (int i = 0; i < 80 && store.DevDeepPhase != ScanPhase.Scanning; i++) await Task.Delay(25);
            store.CancelScan();
            lateGate.SetResult(true);
            await lateTask;
            check(store.DevDeepPhase == ScanPhase.NotScanned && !store.CanViewCleanCategory(CleanCategory.DevDeep),
                "A late completion from a stopped scan batch cannot publish");

            // 4. Unfinished tab select-all and manual cleanup are disabled.
            store.TestDevDeepScan = (_, _) => Task.FromResult(new List<DevItem> { DeepItem() });
            await store.TestStartScanBatchAsync(CleanCategory.DevGlobalCaches, CleanCategory.DevDeep);
            var deepGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestDevDeepScan = async (_, token) =>
            {
                using var registration = token.Register(() => deepGate.TrySetCanceled());
                await deepGate.Task;
                return [DeepItem()];
            };
            var deepScanTask = store.TestStartScanBatchAsync(CleanCategory.DevDeep);
            for (int i = 0; i < 80 && store.DevDeepPhase != ScanPhase.Scanning; i++) await Task.Delay(25);
            store.DevFilter = DevSectionFilter.ProjectArtifact;
            store.ApplyDevFilter();
            store.SelectAllDev(true);
            check(!store.IsDevFilterComplete && store.DevGlobalPhase == ScanPhase.Done
                && store.CanViewCleanCategory(CleanCategory.DevGlobalCaches)
                && !store.CanViewCleanCategory(CleanCategory.DevDeep)
                && store.SelectedDevCount == 0 && store.SelectedDevItems.Count == 0,
                "An unfinished deep tab disables select-all and manual cleanup at the store layer");
            store.DevFilter = DevSectionFilter.GlobalCache;
            store.ApplyDevFilter();
            store.SelectAllDev(true);
            check(store.IsDevFilterComplete && store.SelectedDevCount == 1 && store.SelectedDevItems.Count == 1,
                "A completed global cache tab still allows select-all while the deep slot is scanning");
            store.SelectAllDev(false);
            deepGate.TrySetResult(true);
            await deepScanTask;

            // 5. Deep scan pending: Careful home cleanup stops the batch, cleans, and resumes the deep scan.
            store.TestDevDeepScan = (_, _) => Task.FromResult(new List<DevItem> { DeepItem() });
            await store.TestStartScanBatchAsync(CleanCategory.AppCaches, CleanCategory.DevGlobalCaches, CleanCategory.DevDeep);
            var carefulGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var carefulCancelled = false;
            int carefulDeepCalls = 0;
            store.TestDevDeepScan = async (_, token) =>
            {
                if (Interlocked.Increment(ref carefulDeepCalls) == 1)
                {
                    using var registration = token.Register(() => { carefulCancelled = true; carefulGate.TrySetCanceled(); });
                    await carefulGate.Task;
                }
                return [DeepItem()];
            };
            var carefulScan = store.TestStartScanBatchAsync(CleanCategory.AppCaches, CleanCategory.DevGlobalCaches, CleanCategory.DevDeep);
            for (int i = 0; i < 80 && !(store.CanAutoCleanSafeItems && store.DevDeepPhase == ScanPhase.Scanning); i++) await Task.Delay(25);
            check(store.CanRequestHomeClean && store.IsScanning && store.DevDeepPhase == ScanPhase.Scanning,
                "Home cleanup is requestable while the deep scan is still pending");
            var moved = new List<string>();
            FileDeleter.TestMoveDetailed = path =>
            {
                moved.Add(path);
                if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path);
                return new(0, false, false);
            };
            var carefulOutcome = await store.CleanSafeItemsAsync();
            await carefulScan;
            check(carefulCancelled && carefulOutcome is { MovedCount: 2 } && moved.Count == 2
                && !Directory.Exists(chromeDir) && !Directory.Exists(npmDir),
                "Careful home cleanup stops the pending deep scan, cleans the fast slots, and completes");
            for (int i = 0; i < 160 && store.IsScanning; i++) await Task.Delay(25);
            check(store.DevDeepPhase == ScanPhase.Done && store.DevItems.Any(i => i.Section == DevSectionKind.ProjectArtifact),
                "The interrupted deep scan resumes automatically after Careful home cleanup");

            // 6. Deep scan pending: Safe mode home cleanup stops the batch, cleans, and resumes the deep scan.
            Directory.CreateDirectory(chromeDir);
            File.WriteAllBytes(chromeFile, new byte[2048]);
            Directory.CreateDirectory(npmDir);
            File.WriteAllBytes(npmFile, new byte[1024]);
            if (store.Mode != CleanupMode.Safe && !store.TrySwitchMode(CleanupMode.Safe))
                throw new InvalidOperationException("Fixture could not enter Safe mode.");
            await Task.Delay(120);
            store.TestDevDeepScan = (_, _) => Task.FromResult(new List<DevItem> { DeepItem() });
            await store.TestStartScanBatchAsync(CleanCategory.AppCaches, CleanCategory.DevGlobalCaches, CleanCategory.DevDeep);
            var safeGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var safeCancelled = false;
            int safeDeepCalls = 0;
            store.TestDevDeepScan = async (_, token) =>
            {
                if (Interlocked.Increment(ref safeDeepCalls) == 1)
                {
                    using var registration = token.Register(() => { safeCancelled = true; safeGate.TrySetCanceled(); });
                    await safeGate.Task;
                }
                return [DeepItem()];
            };
            var safeScan = store.TestStartScanBatchAsync(CleanCategory.AppCaches, CleanCategory.DevGlobalCaches, CleanCategory.DevDeep);
            for (int i = 0; i < 80 && !(store.CanAutoCleanSafeItems && store.DevDeepPhase == ScanPhase.Scanning); i++) await Task.Delay(25);
            check(store.CanRequestHomeClean && store.IsScanning && store.DevDeepPhase == ScanPhase.Scanning,
                "Safe mode home cleanup is requestable while the deep scan is still pending");
            using (var lease = await store.AcquireHomeCleanAsync())
            {
                check(lease is not null && safeCancelled && !store.IsScanning && store.DevDeepPhase == ScanPhase.NotScanned,
                    "Acquiring the Safe home cleanup stops the pending deep scan without cancelling the scan context");
                using var guard = new ConfirmationGuard(store, () =>
                    store.CanAutoCleanSafeItems && store.HasAutomaticCleanupCandidates);
                guard.Watch(store.CacheItems, selections: true);
                guard.Watch(store.DevItems, selections: true);
                var session = lease is null ? null : await store.PrepareSafeHomeAsync(lease);
                check(session is { Plan.HasTargets: true } && guard.IsValid(),
                    "Safe home cleanup builds a whitelisted plan after stopping the deep scan");
                var probeItem = new CacheItem { Entry = new() { Key = "fixture-probe", Tag = "safe" }, Paths = [], Bytes = 1, LastModified = DateTime.Now };
                store.CacheItems.Add(probeItem);
                bool invalidated = !guard.IsValid();
                store.CacheItems.Remove(probeItem);
                check(invalidated, "Changing the target collection invalidates the home confirmation guard");
                using var freshGuard = new ConfirmationGuard(store, () =>
                    store.CanAutoCleanSafeItems && store.HasAutomaticCleanupCandidates);
                freshGuard.Watch(store.CacheItems, selections: true);
                freshGuard.Watch(store.DevItems, selections: true);
                var safeOutcome = session is null ? null : await store.ExecuteSafePermanentAsync(session, null, lease);
                check(safeOutcome is { Action: CleanAction.PermanentDelete, DeletedCount: 2 }
                    && !File.Exists(chromeFile) && !File.Exists(npmFile),
                    "Safe home cleanup permanently deletes the whitelisted fast-slot targets");
            }
            await safeScan;
            for (int i = 0; i < 160 && store.IsScanning; i++) await Task.Delay(25);
            check(store.DevDeepPhase == ScanPhase.Done && store.DevItems.Any(i => i.Section == DevSectionKind.ProjectArtifact),
                "The interrupted deep scan resumes automatically after Safe home cleanup");

            // 7. Drive switch restore keeps named slots and never leaks a half-finished aggregate.
            if (store.Mode != CleanupMode.Careful && store.CanSwitchMode && !store.TrySwitchMode(CleanupMode.Careful))
                throw new InvalidOperationException("Fixture could not return to Careful mode.");
            await Task.Delay(120);
            store.TestAppCachesScan = null;
            store.TestDevGlobalScan = null;
            store.TestDevDeepScan = null;
            store.RefreshDisk();
            var drive = store.Drives.FirstOrDefault(d => !d.IsAllDrives && d.IsAvailable)?.Key;
            if (drive is null) { check(false, "A local drive exists for the fast scan restore probe"); return; }
            store.Settings.SelectedDrive = DriveVolumeItem.AllDrivesKey;
            store.InvalidateAnalysis();
            await Task.Delay(120);
            store.TestPublishCleanSlot(CleanCategory.AppCaches);
            store.TestPublishCleanSlot(CleanCategory.DevGlobalCaches);
            store.TestSetSlotPhase(CleanCategory.DevDeep, ScanPhase.NotScanned);
            store.DevItems.Clear();
            store.DevItems.Add(NpmItem());
            store.RefreshAllFilteredViews();
            store.SetDrive(drive);
            store.SetDrive(DriveVolumeItem.AllDrivesKey);
            await Task.Delay(120);
            check(store.CanViewCleanCategory(CleanCategory.AppCaches)
                && store.CanViewCleanCategory(CleanCategory.DevGlobalCaches)
                && !store.CanViewCleanCategory(CleanCategory.DevDeep)
                && !store.CanViewCleanCategory(CleanCategory.DevTools)
                && store.DevItems.All(i => i.Section == DevSectionKind.GlobalCache)
                && store.DevGlobalPhase == ScanPhase.Done && store.DevDeepPhase == ScanPhase.NotScanned,
                "Restoring a scope snapshot publishes each named slot without inferring the aggregate from DevPhase");
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Scanning);
            store.TestCaptureCurrentScopeSnapshot();
            check(!store.TestHasScopeSnapshot(DriveVolumeItem.AllDrivesKey),
                "A snapshot is never saved while a slot is scanning");
        }
        catch (Exception ex) { check(false, "Fast scan layer probe threw: " + ex); }
        finally
        {
            store.TestAppCachesScan = originalAppCachesScan;
            store.TestDevGlobalScan = originalDevGlobalScan;
            store.TestDevDeepScan = originalDevDeepScan;
            store.TestSkipScopeScan = originalSkip;
            CacheCatalog.TestEntries = originalEntries;
            FileDeleter.TestMoveDetailed = originalMove;
            Environment.SetEnvironmentVariable("LOCALAPPDATA", originalLocalAppData);
            Environment.SetEnvironmentVariable("APPDATA", originalAppData);
            Environment.SetEnvironmentVariable("USERPROFILE", originalUserProfile);
            store.Settings.SelectedDrive = originalDrive;
            store.Settings.ExcludedPaths.Clear();
            store.Settings.ExcludedPaths.AddRange(originalExcluded);
            store.InvalidateAnalysis();
            store.RefreshDisk();
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevGlobalCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevDeep, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalPhases[0]);
            store.TestSetSlotPhase(CleanCategory.DevGlobalCaches, originalPhases[1]);
            store.TestSetSlotPhase(CleanCategory.DevDeep, originalPhases[2]);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, originalPhases[3]);
            store.TestSetSlotPhase(CleanCategory.OneDrive, originalPhases[4]);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, originalPhases[5]);
            store.TestSetSlotPhase(CleanCategory.Optimization, originalPhases[6]);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, originalPhases[7]);
            store.LastScan = originalLastScan;
            store.DevFilter = originalFilter;
            store.DismissCelebration();
            store.LastCleanOutcome = originalOutcome;
            store.ShowCelebration = originalShow;
            store.History.Entries.Clear();
            store.History.Entries.AddRange(originalHistory);
            AppData.Save("history.json", store.History);
            AppData.Save("settings.json", originalSettings);
            if (store.IsCleaning) { store.IsCleaning = false; store.CleaningLabel = ""; }
            if (store.ActiveClean is not null) store.ActiveClean = null;
            if (store.Mode != originalMode && store.CanSwitchMode)
            {
                try { store.TrySwitchMode(originalMode); } catch { }
            }
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            if (sandboxRoot is not null)
                try { if (Directory.Exists(sandboxRoot)) Directory.Delete(sandboxRoot, recursive: true); } catch { }
            await Task.Delay(160);
        }
    }

    private async Task VerifyDuplicateCheckAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalCaches = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalLarge = store.LargeFileItems.ToArray();
        var originalPhases = new[] { store.CachePhase, store.DevGlobalPhase, store.DevDeepPhase, store.LargePhase,
            store.OneDrivePhase, store.UninstallPhase, store.OptimizationPhase, store.EverythingElsePhase };
        var originalLastScan = store.LastScan;
        var originalMode = store.Mode;
        var originalOutcome = store.LastCleanOutcome;
        var originalShow = store.ShowCelebration;
        var originalHistory = store.History.Entries.ToList();
        var originalGate = store.TestDuplicateCheckGate;
        var originalMove = FileDeleter.TestMoveDetailed;
        var originalEvict = OneDriveScanner.TestEvictLocalCopy;
        var originalSettings = AppData.Load<AppSettings>("settings.json");
        var originalDrive = store.Settings.SelectedDrive;
        var originalExcluded = store.Settings.ExcludedPaths.ToArray();
        var originalCategory = store.LargeCategory;
        var originalSearch = store.LargeSearchQuery;
        var originalMinBytes = store.LargeMinBytes;
        var originalSkip = store.TestSkipScopeScan;
        string? root = null;
        try
        {
            Loc.SetLanguage("zh");
            store.TestSkipScopeScan = true;
            store.Settings.SelectedDrive = DriveVolumeItem.AllDrivesKey;
            store.Settings.ExcludedPaths.Clear();
            store.RefreshDisk();
            if (store.Mode != CleanupMode.Careful && store.CanSwitchMode) store.TrySwitchMode(CleanupMode.Careful);
            store.InvalidateAnalysis();
            await Task.Delay(120);

            root = Path.Combine(Path.GetTempPath(), "PurgeDuplicateProbe-" + Guid.NewGuid().ToString("N"));
            string folder = Directory.CreateDirectory(root).FullName;
            string dupA = Path.Combine(folder, "dup-a.bin");
            string dupB = Path.Combine(folder, "dup-b.bin");
            string unique = Path.Combine(folder, "unique.bin");
            byte[] payload = new byte[6 * 1024 * 1024];
            new Random(21).NextBytes(payload);
            File.WriteAllBytes(dupA, payload);
            File.WriteAllBytes(dupB, payload);
            byte[] other = new byte[payload.Length];
            new Random(22).NextBytes(other);
            File.WriteAllBytes(unique, other);
            File.SetLastWriteTimeUtc(dupA, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(dupB, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(unique, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));

            LargeFileItem Item(string path) => new()
            {
                FullPath = path, Name = Path.GetFileName(path), FolderDisplay = folder, FolderPath = folder,
                Bytes = new FileInfo(path).Length, LastModified = File.GetLastWriteTime(path),
                Category = LargeFileCategory.Other
            };
            void ResetLargeFiles()
            {
                store.LargeFileItems.Clear();
                store.LargeFileItems.Add(Item(dupA));
                store.LargeFileItems.Add(Item(dupB));
                store.LargeFileItems.Add(Item(unique));
                store.TestPublishCleanSlot(CleanCategory.LargeFiles);
                store.LargeCategory = LargeFileCategory.Duplicate;
                store.LargeSearchQuery = "";
                store.LargeMinBytes = 5L * 1024 * 1024;
                store.ApplyLargeFilter();
            }
            ResetLargeFiles();
            store.SelectedTab = AppTab.LargeFiles;
            await Task.Delay(220);
            var view = DetailHost.Children.OfType<LargeFilesView>().Single();
            var keepOne = (Button)view.FindName("KeepOneBtn");
            var emptyTitle = (TextBlock)view.FindName("EmptyTitle");
            var emptySubtitle = (TextBlock)view.FindName("EmptySubtitle");
            var emptyState = (StackPanel)view.FindName("EmptyState");
            var chipDup = (Button)view.FindName("ChipDup");
            var cleanSelected = (Button)view.FindName("CleanSelectedBtn");
            void Invoke(Button button)
            {
                var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(button);
                ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer.GetPattern(
                    Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            }

            check(keepOne.Visibility == Visibility.Visible && Equals(keepOne.Content, "开始查重")
                && AutomationProperties.GetName(keepOne) == "开始查重"
                && emptyTitle.Text == "未查重" && emptySubtitle.Visibility == Visibility.Collapsed
                && Equals(chipDup.Content, "重复文件")
                && !cleanSelected.IsEnabled,
                "Entering the duplicate category shows Not checked, Find duplicates and no misleading (0) count");

            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestDuplicateCheckGate = async token =>
            {
                using var registration = token.Register(() => gate.TrySetCanceled());
                await gate.Task;
            };
            var startTask = store.StartDuplicateCheckAsync();
            for (int i = 0; i < 80 && store.DuplicateStatus != DuplicateCheckStatus.Running; i++) await Task.Delay(25);
            await Task.Delay(120);
            check(store.DuplicateStatus == DuplicateCheckStatus.Running
                && Equals(keepOne.Content, "取消") && AutomationProperties.GetName(keepOne) == "取消"
                && emptyTitle.Text == "查重中" && emptySubtitle.Visibility == Visibility.Collapsed
                && Equals(chipDup.Content, "重复文件")
                && !cleanSelected.IsEnabled && !store.CanStartDuplicateCheck,
                "A running duplicate check shows Cancel and Checking for duplicates without a (0) count");
            gate.TrySetResult(true);
            await startTask;
            await Task.Delay(120);
            bool completedOk = store.DuplicateStatus == DuplicateCheckStatus.CompletedWithDuplicates
                && Equals(keepOne.Content, "每组保留一份") && AutomationProperties.GetName(keepOne) == "每组保留一份"
                && store.FilteredLargeFiles.Count == 2 && store.FilteredLargeFiles.All(i => i.IsDuplicate)
                && Equals(chipDup.Content, "重复文件 (2)")
                && emptyState.Visibility == Visibility.Collapsed;
            check(completedOk,
                "A completed duplicate check shows the duplicate list and Keep One of Each"
                + (completedOk ? "" : $" [status={store.DuplicateStatus};content={keepOne.Content};name={AutomationProperties.GetName(keepOne)};filtered={store.FilteredLargeFiles.Count};allDup={store.FilteredLargeFiles.All(i => i.IsDuplicate)};chip={chipDup.Content};empty={emptyState.Visibility}]"));
            check(store.LargeFileItems.Single(i => i.FullPath == dupA).IsDuplicateKeeper
                && !store.LargeFileItems.Single(i => i.FullPath == dupB).IsDuplicateKeeper,
                "The older non-Downloads duplicate is kept");
            Invoke(keepOne);
            await Task.Delay(120);
            check(store.SelectedLargeCount == 1 && store.LargeFileItems.Single(i => i.FullPath == dupB).IsSelected,
                "Keep One of Each selects only the non-keeper duplicate");
            foreach (var item in store.LargeFileItems) item.IsSelected = false;
            store.NotifyLargeSelection();

            store.LargeSearchQuery = "no-such-file";
            store.ApplyLargeFilter();
            await Task.Delay(120);
            check(store.FilteredLargeFiles.Count == 0 && emptyTitle.Text == "无匹配"
                && emptySubtitle.Visibility == Visibility.Collapsed,
                "A search filter with no duplicate matches shows only No matching");
            store.LargeSearchQuery = "";
            store.LargeMinBytes = 50L * 1024 * 1024;
            store.ApplyLargeFilter();
            await Task.Delay(120);
            check(store.FilteredLargeFiles.Count == 0 && emptyTitle.Text == "无匹配",
                "A size sub-filter with no duplicate matches shows only No matching");
            store.LargeMinBytes = 5L * 1024 * 1024;
            store.ApplyLargeFilter();

            var cancelGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestDuplicateCheckGate = async token =>
            {
                using var registration = token.Register(() => cancelGate.TrySetCanceled());
                await cancelGate.Task;
            };
            var cancelTask = store.StartDuplicateCheckAsync();
            for (int i = 0; i < 80 && store.DuplicateStatus != DuplicateCheckStatus.Running; i++) await Task.Delay(25);
            await Task.Delay(80);
            Invoke(keepOne);
            await cancelTask;
            await Task.Delay(120);
            check(store.DuplicateStatus == DuplicateCheckStatus.Cancelled
                && Equals(keepOne.Content, "开始查重")
                && emptyTitle.Text == "已取消" && emptySubtitle.Visibility == Visibility.Collapsed
                && store.LargeFileItems.All(i => !i.IsDuplicate),
                "Cancelling a duplicate check shows Cancelled and allows retrying");
            store.TestDuplicateCheckGate = null;
            await store.StartDuplicateCheckAsync();
            await Task.Delay(120);
            check(store.DuplicateStatus == DuplicateCheckStatus.CompletedWithDuplicates
                && store.FilteredLargeFiles.Count == 2,
                "A cancelled duplicate check can be retried and completes");

            var modeGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestDuplicateCheckGate = async token =>
            {
                using var registration = token.Register(() => modeGate.TrySetCanceled());
                await modeGate.Task;
            };
            var modeTask = store.StartDuplicateCheckAsync();
            for (int i = 0; i < 80 && store.DuplicateStatus != DuplicateCheckStatus.Running; i++) await Task.Delay(25);
            check(store.TrySwitchMode(CleanupMode.Safe), "Fixture switches mode while a duplicate check is running");
            await modeTask;
            await Task.Delay(120);
            check(store.DuplicateStatus == DuplicateCheckStatus.NotChecked
                && store.LargeFileItems.All(i => !i.IsDuplicate)
                && store.LargeCategory == LargeFileCategory.All,
                "Switching mode interrupts the duplicate check and discards its result");
            store.TestDuplicateCheckGate = null;
            if (store.Mode != CleanupMode.Careful && store.CanSwitchMode) store.TrySwitchMode(CleanupMode.Careful);
            await Task.Delay(120);

            store.LargeCategory = LargeFileCategory.Duplicate;
            store.ApplyLargeFilter();
            var deleteGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestDuplicateCheckGate = async token =>
            {
                using var registration = token.Register(() => deleteGate.TrySetCanceled());
                await deleteGate.Task;
            };
            var deleteTask = store.StartDuplicateCheckAsync();
            for (int i = 0; i < 80 && store.DuplicateStatus != DuplicateCheckStatus.Running; i++) await Task.Delay(25);
            store.LargeFileItems.Remove(store.LargeFileItems.Single(i => i.FullPath == unique));
            await deleteTask;
            await Task.Delay(120);
            check(store.DuplicateStatus == DuplicateCheckStatus.NotChecked
                && store.LargeFileItems.All(i => !i.IsDuplicate),
                "Removing a large file interrupts the duplicate check and discards its result");
            store.TestDuplicateCheckGate = null;

            var blockGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestDuplicateCheckGate = async token =>
            {
                using var registration = token.Register(() => blockGate.TrySetCanceled());
                await blockGate.Task;
            };
            var blockTask = store.StartDuplicateCheckAsync();
            for (int i = 0; i < 80 && store.DuplicateStatus != DuplicateCheckStatus.Running; i++) await Task.Delay(25);
            int blockedEvictCalls = 0;
            OneDriveScanner.TestEvictLocalCopy = _ => { blockedEvictCalls++; return true; };
            var blockedClean = await store.CleanSelectedLargeFilesAsync();
            check(blockedClean is null && store.IsDuplicateCheckRunning
                && !store.EvictOneDriveFile(new LargeFileItem
                {
                    FullPath = dupA, Name = "x", FolderDisplay = folder, Bytes = 1,
                    LastModified = DateTime.Now, Category = LargeFileCategory.Other, IsOneDriveSynced = true
                }) && blockedEvictCalls == 0,
                "Large-file cleanup and cloud release are blocked while the duplicate check is running");
            store.CancelDuplicateCheck();
            await blockTask;
            store.TestDuplicateCheckGate = null;
            OneDriveScanner.TestEvictLocalCopy = originalEvict;

            ResetLargeFiles();
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.Scanning);
            check(!store.CanStartDuplicateCheck, "A scanning large-files slot blocks starting the duplicate check");
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.Failed);
            check(!store.CanStartDuplicateCheck, "A failed large-files slot blocks starting the duplicate check");
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.NotScanned);
            check(!store.CanStartDuplicateCheck, "A missing large-files snapshot blocks starting the duplicate check");
            store.TestPublishCleanSlot(CleanCategory.LargeFiles);
            store.LargeCleanConfirming = true;
            check(!store.CanStartDuplicateCheck, "An open large-file confirmation blocks starting the duplicate check");
            store.LargeCleanConfirming = false;
            check(store.CanStartDuplicateCheck, "A valid large-files snapshot allows starting the duplicate check");

            await store.StartDuplicateCheckAsync();
            await Task.Delay(120);
            check(store.DuplicateStatus == DuplicateCheckStatus.CompletedWithDuplicates,
                "A fresh duplicate check completes before the deletion normalization check");
            var selected = store.LargeFileItems.Single(i => i.FullPath == dupB);
            selected.IsSelected = true;
            FileDeleter.TestMoveDetailed = path =>
            {
                if (string.Equals(path, dupB, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
                return new(0, false, false);
            };
            var cleanOutcome = await store.CleanSelectedLargeFilesAsync();
            await Task.Delay(120);
            check(cleanOutcome is { MovedCount: 1 } && !File.Exists(dupB)
                && store.LargeFileItems.All(i => !i.IsDuplicate)
                && store.DuplicateStatus == DuplicateCheckStatus.CompletedNoDuplicates,
                "Deleting a duplicate normalizes the remaining group and advances the duplicate version");
            var cachePath = Path.Combine(AppData.Folder, "scan-cache.json");
            var savedText = File.ReadAllText(cachePath);
            var saved = System.Text.Json.JsonSerializer.Deserialize<PurgeStore.ScanCacheRecord>(savedText);
            check(saved is not null && saved.LargeFiles.Count > 0
                && !savedText.Contains("DuplicateGroupId")
                && !savedText.Contains("IsDuplicateKeeper")
                && !savedText.Contains("DuplicateGroupCount"),
                "New schema 2 scan cache files omit all legacy duplicate fields");

            var oldRecord = new
            {
                SchemaVersion = 2,
                LastScan = DateTime.Now,
                ScopeKey = store.CurrentScanContext.Key,
                LargeFiles = new[]
                {
                    new
                    {
                        FullPath = dupA, Name = "dup-a.bin", FolderDisplay = folder,
                        Bytes = new FileInfo(dupA).Length, LastModified = File.GetLastWriteTime(dupA),
                        Category = LargeFileCategory.Other, SpecialLabel = (string?)null, SpecialExplanation = (string?)null,
                        IsOneDriveSynced = false, NameEn = (string?)null, FolderDisplayEn = (string?)null,
                        SpecialLabelEn = (string?)null, SpecialExplanationEn = (string?)null,
                        DuplicateGroupId = "dup-1", IsDuplicateKeeper = true, DuplicateGroupCount = 2,
                        FolderPath = folder
                    }
                }
            };
            AppData.Save("scan-cache.json", oldRecord);
            var oldText = File.ReadAllText(cachePath);
            store.LargeFileItems.Clear();
            store.DuplicateStatus = DuplicateCheckStatus.CompletedNoDuplicates;
            store.LoadScanCache();
            check(oldText.Contains("DuplicateGroupId") && oldText.Contains("DuplicateGroupCount")
                && store.LargeFileItems.Count == 1
                && store.LargeFileItems[0].DuplicateGroupId is null
                && !store.LargeFileItems[0].IsDuplicateKeeper
                && store.LargeFileItems[0].DuplicateGroupCount == 0
                && store.DuplicateStatus == DuplicateCheckStatus.NotChecked,
                "Old schema 2 cache files with legacy duplicate keys still load and reset to NotChecked");

            if (!File.Exists(dupB)) File.WriteAllBytes(dupB, payload);
            File.SetLastWriteTimeUtc(dupB, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            ResetLargeFiles();
            await store.StartDuplicateCheckAsync();
            await Task.Delay(120);
            check(store.DuplicateStatus == DuplicateCheckStatus.CompletedWithDuplicates,
                "A duplicate check completes before the scope restore check");
            var drive = store.Drives.FirstOrDefault(d => !d.IsAllDrives && d.IsAvailable)?.Key;
            if (drive is not null)
            {
                store.SetDrive(drive);
                store.SetDrive(DriveVolumeItem.AllDrivesKey);
                await Task.Delay(120);
                check(store.LargeFileItems.All(i => !i.IsDuplicate)
                    && store.DuplicateStatus == DuplicateCheckStatus.NotChecked,
                    "Restoring a scope snapshot clears duplicate markers and returns to NotChecked");
            }
        }
        catch (Exception ex) { check(false, "Duplicate check probe threw: " + ex); }
        finally
        {
            store.TestDuplicateCheckGate = originalGate;
            store.TestSkipScopeScan = originalSkip;
            FileDeleter.TestMoveDetailed = originalMove;
            OneDriveScanner.TestEvictLocalCopy = originalEvict;
            store.Settings.SelectedDrive = originalDrive;
            store.Settings.ExcludedPaths.Clear();
            store.Settings.ExcludedPaths.AddRange(originalExcluded);
            store.InvalidateAnalysis();
            store.RefreshDisk();
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.LargeFileItems.Clear();
            foreach (var item in originalLarge) store.LargeFileItems.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevGlobalCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevDeep, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalPhases[0]);
            store.TestSetSlotPhase(CleanCategory.DevGlobalCaches, originalPhases[1]);
            store.TestSetSlotPhase(CleanCategory.DevDeep, originalPhases[2]);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, originalPhases[3]);
            store.TestSetSlotPhase(CleanCategory.OneDrive, originalPhases[4]);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, originalPhases[5]);
            store.TestSetSlotPhase(CleanCategory.Optimization, originalPhases[6]);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, originalPhases[7]);
            store.LargeCategory = originalCategory;
            store.LargeSearchQuery = originalSearch;
            store.LargeMinBytes = originalMinBytes;
            store.LargeCleanConfirming = false;
            store.LastScan = originalLastScan;
            store.DismissCelebration();
            store.LastCleanOutcome = originalOutcome;
            store.ShowCelebration = originalShow;
            store.History.Entries.Clear();
            store.History.Entries.AddRange(originalHistory);
            AppData.Save("history.json", store.History);
            AppData.Save("settings.json", originalSettings);
            if (store.IsCleaning) { store.IsCleaning = false; store.CleaningLabel = ""; }
            if (store.ActiveClean is not null) store.ActiveClean = null;
            if (store.Mode != originalMode && store.CanSwitchMode)
            {
                try { store.TrySwitchMode(originalMode); } catch { }
            }
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            if (root is not null)
                try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
            await Task.Delay(160);
        }
    }

    private async Task VerifyScanBatchContractAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalCaches = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalLarge = store.LargeFileItems.ToArray();
        var originalOneDrive = store.OneDriveItems.ToArray();
        var originalApps = store.InstalledApps.ToArray();
        var originalOrphans = store.OrphanLeftovers.ToArray();
        var originalCli = store.CliTools.ToArray();
        var originalStartup = store.StartupItems.ToArray();
        var originalFolders = store.EverythingElseFolders.ToArray();
        var originalPhases = new[] { store.CachePhase, store.DevGlobalPhase, store.DevDeepPhase, store.LargePhase,
            store.OneDrivePhase, store.UninstallPhase, store.OptimizationPhase, store.EverythingElsePhase };
        var originalLastScan = store.LastScan;
        var originalMode = store.Mode;
        var originalOutcome = store.LastCleanOutcome;
        var originalShow = store.ShowCelebration;
        var originalHistory = store.History.Entries.ToList();
        var originalAppCachesScan = store.TestAppCachesScan;
        var originalDevGlobalScan = store.TestDevGlobalScan;
        var originalDevDeepScan = store.TestDevDeepScan;
        var originalLargeScan = store.TestLargeFilesScan;
        var originalOneDriveScan = store.TestOneDriveScan;
        var originalUninstallScan = store.TestUninstallScan;
        var originalOptimizationScan = store.TestOptimizationScan;
        var originalEverythingScan = store.TestEverythingElseScan;
        var originalSkip = store.TestSkipScopeScan;
        var originalMove = FileDeleter.TestMoveDetailed;
        var originalEvict = OneDriveScanner.TestEvictLocalCopy;
        var originalSettings = AppData.Load<AppSettings>("settings.json");
        var originalDrive = store.Settings.SelectedDrive;
        var originalExcluded = store.Settings.ExcludedPaths.ToArray();
        var originalLanguage = Loc.CurrentLanguage;
        string? root = null;
        try
        {
            Loc.SetLanguage("en");
            store.TestSkipScopeScan = true;
            store.Settings.SelectedDrive = DriveVolumeItem.AllDrivesKey;
            store.Settings.ExcludedPaths.Clear();
            store.RefreshDisk();
            if (store.Mode != CleanupMode.Careful && store.CanSwitchMode) store.TrySwitchMode(CleanupMode.Careful);
            store.InvalidateAnalysis();
            await Task.Delay(120);

            root = Directory.CreateTempSubdirectory("Purge-scan-batch-contract-").FullName;
            string cacheDir = Directory.CreateDirectory(Path.Combine(root, "cache")).FullName;
            string devDir = Directory.CreateDirectory(Path.Combine(root, "dev")).FullName;
            string partialA = Path.Combine(root, "partial-a.bin");
            string partialB = Path.Combine(root, "partial-b.bin");
            File.WriteAllBytes(partialA, new byte[4096]);
            File.WriteAllBytes(partialB, new byte[4096]);
            var cacheEntry = new CatalogEntry { Key = "fixture-scan-cache", DisplayNameEn = "Fixture cache", Tag = "safe", Mode = "folder", Paths = [cacheDir] };
            CacheItem CacheFixture() => new() { Entry = cacheEntry, Paths = [cacheDir], Bytes = 4096, LastModified = DateTime.Now, CleanupTargets = [new(cacheDir, 4096)] };
            DevItem DevFixture() => new() { Id = "dev-npm", Title = "npm Cache", Subtitle = "", Explanation = "fixture", Paths = [devDir], Bytes = 4096, LastModified = DateTime.Now, Level = SafetyLevel.Safe, Section = DevSectionKind.GlobalCache, CleanupTargets = [new(devDir, 4096)] };
            DevItem DeepItem() => new() { Id = "proj:deep", Title = "Deep project", Subtitle = "", Explanation = "fixture", Paths = [root], Bytes = 1024, LastModified = DateTime.Now, Level = SafetyLevel.Safe, Section = DevSectionKind.ProjectArtifact };
            LargeFileItem LargeItem(string path) => new() { FullPath = path, Name = Path.GetFileName(path), FolderDisplay = root, FolderPath = root, Bytes = 4096, LastModified = DateTime.Now, Category = LargeFileCategory.Other };

            void SetQuickHooks()
            {
                store.TestAppCachesScan = (_, _) => Task.FromResult(new List<CacheItem> { CacheFixture() });
                store.TestDevGlobalScan = (_, _) => Task.FromResult(new List<DevItem> { DevFixture() });
                store.TestDevDeepScan = (_, _) => Task.FromResult(new List<DevItem> { DeepItem() });
                store.TestLargeFilesScan = (_, _, _) => Task.FromResult(new List<LargeFileItem>());
                store.TestOneDriveScan = (_, _) => Task.FromResult(new List<OneDriveFileItem>());
                store.TestUninstallScan = (_, _) => Task.FromResult((new List<InstalledAppItem>(), new List<OrphanLeftoverItem>(), new List<CliToolItem>()));
                store.TestOptimizationScan = (_, _) => Task.FromResult(new List<StartupAppItem>());
                store.TestEverythingElseScan = (_, _) => Task.FromResult(new List<EverythingElseFolder>());
            }
            SetQuickHooks();
            var drive = store.Drives.FirstOrDefault(d => !d.IsAllDrives && d.IsAvailable)?.Key;
            if (drive is null) { check(false, "A local drive exists for the scan batch contract probe"); return; }

            // 1. Cancelling a streaming large-file scan clears partial rows and never publishes the late result as Done.
            var cancelGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestLargeFilesScan = async (emit, _, _) =>
            {
                emit(LargeItem(partialA));
                await Task.Delay(260);
                emit(LargeItem(partialB));
                cancelEntered.TrySetResult(true);
                await cancelGate.Task;
                return [LargeItem(partialA), LargeItem(partialB)];
            };
            var cancelScanTask = store.TestStartScanBatchAsync(CleanCategory.LargeFiles);
            await cancelEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 0; i < 100 && store.LargeFileItems.Count < 2; i++) await Task.Delay(10);
            bool cancelStreamedPartial = store.LargePhase == ScanPhase.Scanning && store.LargeFileItems.Count == 2;
            store.CancelScan();
            bool cancelRetainedBatch = store.TestHasScanBatch && store.IsScanning;
            cancelGate.TrySetResult(true);
            await cancelScanTask;
            check(cancelStreamedPartial && cancelRetainedBatch && store.LargePhase == ScanPhase.NotScanned
                && store.LargeFileItems.Count == 0 && store.FilteredLargeFiles.Count == 0,
                "Cancelling a streaming large-file scan clears partial rows, keeps the batch until exit, and never publishes Done");

            // 2. Home cleanup interrupts a partially streamed large-file scan and resumes without partial rows.
            var homeGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var homeStreamed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int homeLargeCalls = 0;
            store.TestLargeFilesScan = async (emit, _, _) =>
            {
                if (Interlocked.Increment(ref homeLargeCalls) == 1)
                {
                    emit(LargeItem(partialA));
                    await Task.Delay(260);
                    emit(LargeItem(partialB));
                    homeStreamed.TrySetResult(true);
                    await homeGate.Task;
                    return [LargeItem(partialA), LargeItem(partialB)];
                }
                return [];
            };
            var cachePath = Path.Combine(AppData.Folder, "scan-cache.json");
            const string sentinelCache = "{\"SchemaVersion\":2,\"LastScan\":null,\"ScopeKey\":\"sentinel\",\"LargeFiles\":[]}";
            File.WriteAllText(cachePath, sentinelCache);
            var homeScanTask = store.TestStartScanBatchAsync(CleanCategory.AppCaches, CleanCategory.DevGlobalCaches, CleanCategory.LargeFiles);
            await homeStreamed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 0; i < 100 && !(store.CanAutoCleanSafeItems && store.LargeFileItems.Count == 2); i++) await Task.Delay(10);
            bool homeReady = store.CanAutoCleanSafeItems && store.LargeFileItems.Count == 2 && store.LargePhase == ScanPhase.Scanning;
            store.SaveScanCache();
            bool sentinelKept = File.ReadAllText(cachePath) == sentinelCache;
            var acquireTask = store.AcquireHomeCleanAsync();
            for (int i = 0; i < 100 && store.CanRequestHomeClean; i++) await Task.Delay(10);
            bool acquireBlocked = store.TestHasScanBatch && !acquireTask.IsCompleted;
            homeGate.TrySetResult(true);
            var lease = await acquireTask;
            bool leaseOk = lease is not null && lease.Interrupted.Contains(CleanCategory.LargeFiles)
                && store.LargePhase == ScanPhase.NotScanned
                && store.LargeFileItems.Count == 0 && store.FilteredLargeFiles.Count == 0;
            lease?.Dispose();
            for (int i = 0; i < 200 && store.IsScanning; i++) await Task.Delay(10);
            await homeScanTask;
            bool resumedNoPartial = homeLargeCalls == 2 && store.LargePhase == ScanPhase.Done
                && store.LargeFileItems.Count == 0 && store.FilteredLargeFiles.Count == 0;
            var cacheAfter = File.Exists(cachePath) ? File.ReadAllText(cachePath) : "";
            check(homeReady && sentinelKept && acquireBlocked && leaseOk && resumedNoPartial
                && !cacheAfter.Contains("partial-a.bin") && !cacheAfter.Contains("partial-b.bin"),
                "Home cleanup interrupts a streaming large-file scan, preserves a completed cache, and resumes without partial rows");

            // 2b. End-to-end home cleanup removes fast-slot targets, interrupts the partial scan,
            //     and leaves no partial rows after a drive switch or simulated restart.
            string movedCache = Directory.CreateDirectory(Path.Combine(root, "home-cache")).FullName;
            string movedDev = Directory.CreateDirectory(Path.Combine(root, "home-dev")).FullName;
            File.WriteAllBytes(Path.Combine(movedCache, "cache.bin"), new byte[64]);
            File.WriteAllBytes(Path.Combine(movedDev, "dev.bin"), new byte[64]);
            var homeEntry = new CatalogEntry { Key = "fixture-home-clean", DisplayNameEn = "Home fixture", Tag = "safe", Mode = "folder", Paths = [movedCache] };
            CacheItem HomeCache() => new() { Entry = homeEntry, Paths = [movedCache], Bytes = 64, LastModified = DateTime.Now, CleanupTargets = [new(movedCache, 64)] };
            DevItem HomeDev() => new() { Id = "dev-npm", Title = "npm Cache", Subtitle = "", Explanation = "fixture", Paths = [movedDev], Bytes = 64, LastModified = DateTime.Now, Level = SafetyLevel.Safe, Section = DevSectionKind.GlobalCache, CleanupTargets = [new(movedDev, 64)] };
            store.InvalidateAnalysis();
            await Task.Delay(80);
            store.TestAppCachesScan = (_, _) => Task.FromResult(new List<CacheItem> { HomeCache() });
            store.TestDevGlobalScan = (_, _) => Task.FromResult(new List<DevItem> { HomeDev() });
            var endGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var endStreamed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int endLargeCalls = 0;
            store.TestLargeFilesScan = async (emit, _, _) =>
            {
                if (Interlocked.Increment(ref endLargeCalls) == 1)
                {
                    emit(LargeItem(partialA));
                    await Task.Delay(260);
                    emit(LargeItem(partialB));
                    endStreamed.TrySetResult(true);
                    await endGate.Task;
                    return [LargeItem(partialA), LargeItem(partialB)];
                }
                return [];
            };
            int homeMoved = 0;
            FileDeleter.TestMoveDetailed = path =>
            {
                if (string.Equals(path, movedCache, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(path, movedDev, StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref homeMoved);
                    if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path);
                }
                return new(0, false, false);
            };
            var endScanTask = store.TestStartScanBatchAsync(CleanCategory.AppCaches, CleanCategory.DevGlobalCaches, CleanCategory.LargeFiles);
            await endStreamed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 0; i < 100 && !(store.CanAutoCleanSafeItems && store.LargeFileItems.Count == 2); i++) await Task.Delay(10);
            var cleanTask = store.CleanSafeItemsAsync();
            for (int i = 0; i < 100 && store.CanRequestHomeClean; i++) await Task.Delay(10);
            bool cleanBlocked = store.TestHasScanBatch && !cleanTask.IsCompleted && homeMoved == 0;
            endGate.TrySetResult(true);
            var cleanOutcome = await cleanTask;
            for (int i = 0; i < 200 && store.IsScanning; i++) await Task.Delay(10);
            await endScanTask;
            bool cleaned = cleanOutcome is { MovedCount: 2 } && homeMoved == 2
                && !Directory.Exists(movedCache) && !Directory.Exists(movedDev);
            bool afterClean = endLargeCalls == 2 && store.LargePhase == ScanPhase.Done
                && store.LargeFileItems.Count == 0 && store.FilteredLargeFiles.Count == 0;
            var cacheFile = Path.Combine(AppData.Folder, "scan-cache.json");
            var endCacheText = File.Exists(cacheFile) ? File.ReadAllText(cacheFile) : "";
            store.TestSkipScopeScan = true;
            store.SetDrive(drive);
            store.SetDrive(DriveVolumeItem.AllDrivesKey);
            await Task.Delay(120);
            bool switchedClean = store.LargeFileItems.All(i => i.FullPath != partialA && i.FullPath != partialB)
                && store.FilteredLargeFiles.Count == 0;
            store.LargeFileItems.Clear();
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.NotScanned);
            store.LoadScanCache();
            bool restartedClean = store.LargeFileItems.All(i => i.FullPath != partialA && i.FullPath != partialB)
                && store.FilteredLargeFiles.Count == 0
                && !endCacheText.Contains("partial-a.bin") && !endCacheText.Contains("partial-b.bin");
            check(cleanBlocked && cleaned && afterClean && switchedClean && restartedClean,
                "Home one-click cleanup interrupts a partial large-file scan and leaves no partial rows after drive switch or restart");

            // 3. Non-Done large-file rows are rejected by filters, cleanup and snapshot restore.
            store.InvalidateAnalysis();
            await Task.Delay(80);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.NotScanned);
            var staleLarge = LargeItem(partialA);
            staleLarge.IsSelected = true;
            store.LargeFileItems.Add(staleLarge);
            store.RefreshAllFilteredViews();
            bool nonDoneFiltered = store.FilteredLargeFiles.Count == 0;
            bool nonDoneCleanBlocked = await store.CleanSelectedLargeFilesAsync() is null;
            store.TestCaptureCurrentScopeSnapshot();
            store.SetDrive(drive);
            store.SetDrive(DriveVolumeItem.AllDrivesKey);
            await Task.Delay(120);
            check(nonDoneFiltered && nonDoneCleanBlocked && store.LargePhase == ScanPhase.NotScanned
                && store.LargeFileItems.Count == 0 && store.FilteredLargeFiles.Count == 0,
                "Large-file filters, cleanup and snapshot restore reject non-Done slots");

            // 4. A late result ignoring cancellation never publishes Done and the resumed scan rescans the slot.
            int deepCalls = 0;
            var deepGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var deepEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestDevDeepScan = async (_, _) =>
            {
                if (Interlocked.Increment(ref deepCalls) == 1)
                {
                    deepEntered.TrySetResult(true);
                    await deepGate.Task;
                    return [DeepItem()];
                }
                return [DeepItem()];
            };
            var lateScan = store.TestStartScanBatchAsync(CleanCategory.AppCaches, CleanCategory.DevGlobalCaches, CleanCategory.DevDeep);
            await deepEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 0; i < 100 && !(store.CanAutoCleanSafeItems && store.DevDeepPhase == ScanPhase.Scanning); i++) await Task.Delay(10);
            var lateAcquire = store.AcquireHomeCleanAsync();
            for (int i = 0; i < 100 && store.CanRequestHomeClean; i++) await Task.Delay(10);
            bool lateWaiting = store.TestHasScanBatch && !lateAcquire.IsCompleted
                && !store.CurrentScanContext.Token.IsCancellationRequested;
            deepGate.TrySetResult(true);
            var lateLease = await lateAcquire;
            bool lateNotPublished = lateLease is not null && store.DevDeepPhase == ScanPhase.NotScanned
                && store.DevItems.All(i => i.Section != DevSectionKind.ProjectArtifact)
                && !store.CurrentScanContext.Token.IsCancellationRequested;
            await lateScan;
            lateLease?.Dispose();
            for (int i = 0; i < 200 && store.IsScanning; i++) await Task.Delay(10);
            check(lateWaiting && lateNotPublished && deepCalls == 2 && store.DevDeepPhase == ScanPhase.Done
                && store.DevItems.Any(i => i.Section == DevSectionKind.ProjectArtifact),
                "A late result from a cancelled child batch never publishes Done and the resumed scan rescans that slot");

            // 5. Stop followed immediately by a rescan: no concurrent batch, the pending rescan always runs.
            int stopCalls = 0;
            var stopGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stopEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestDevDeepScan = async (_, _) =>
            {
                if (Interlocked.Increment(ref stopCalls) == 1)
                {
                    stopEntered.TrySetResult(true);
                    await stopGate.Task;
                    return [DeepItem()];
                }
                return [DeepItem()];
            };
            var stopScan = store.TestStartScanBatchAsync(CleanCategory.DevDeep);
            await stopEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            store.CancelScan();
            bool stopRetained = store.TestHasScanBatch && store.IsScanning && store.DevDeepPhase == ScanPhase.NotScanned;
            var rescanTask = store.TestStartScanBatchAsync(CleanCategory.DevDeep);
            await Task.Delay(120);
            bool stopSerialized = store.TestHasScanBatch && store.TestHasPendingScan
                && !rescanTask.IsCompleted && stopCalls == 1;
            stopGate.TrySetResult(true);
            await stopScan;
            await rescanTask;
            check(stopRetained && stopSerialized && stopCalls == 2 && store.DevDeepPhase == ScanPhase.Done
                && store.DevItems.Any(i => i.Section == DevSectionKind.ProjectArtifact),
                "Stopping a blocked scan never starts a second batch until it exits, then rescans the requested slot");

            // 6. Switching drives while a blocked batch exits queues and completes the new scope scan.
            store.InvalidateAnalysis();
            await Task.Delay(80);
            store.SetDrive(drive);
            await Task.Delay(80);
            store.TestPublishCleanSlot(CleanCategory.AppCaches);
            store.TestPublishCleanSlot(CleanCategory.DevGlobalCaches);
            store.TestPublishCleanSlot(CleanCategory.LargeFiles);
            store.TestPublishCleanSlot(CleanCategory.OneDrive);
            store.TestPublishCleanSlot(CleanCategory.Uninstaller);
            store.TestPublishCleanSlot(CleanCategory.Optimization);
            store.TestPublishCleanSlot(CleanCategory.EverythingElse);
            store.TestSetSlotPhase(CleanCategory.DevDeep, ScanPhase.NotScanned);
            store.TestCaptureCurrentScopeSnapshot();
            store.SetDrive(DriveVolumeItem.AllDrivesKey);
            await Task.Delay(80);
            store.TestSkipScopeScan = false;
            int driveCalls = 0;
            bool firstReturned = false;
            bool secondAfterFirst = false;
            var driveGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var driveEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestDevDeepScan = async (_, _) =>
            {
                if (Interlocked.Increment(ref driveCalls) == 1)
                {
                    driveEntered.TrySetResult(true);
                    await driveGate.Task;
                    firstReturned = true;
                    return [DeepItem()];
                }
                secondAfterFirst = firstReturned;
                return [DeepItem()];
            };
            var driveOldScan = store.TestStartScanBatchAsync(CleanCategory.DevDeep);
            await driveEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            store.SetDrive(drive);
            for (int i = 0; i < 100 && !store.TestHasPendingScan; i++) await Task.Delay(10);
            bool drivePending = store.TestHasPendingScan && store.TestHasScanBatch && driveCalls == 1
                && store.Settings.SelectedDrive == drive;
            driveGate.TrySetResult(true);
            await driveOldScan;
            check(drivePending && secondAfterFirst && driveCalls == 2
                && store.DevDeepPhase == ScanPhase.Done
                && store.DevItems.Any(i => i.Section == DevSectionKind.ProjectArtifact)
                && store.CurrentScanContext.Key == drive && !store.TestHasPendingScan,
                "Switching drives while a blocked scan exits queues and completes the new scope scan");

            // 7. Refreshing while a blocked batch exits queues one complete rescan for the new context.
            store.TestSkipScopeScan = true;
            store.SetDrive(DriveVolumeItem.AllDrivesKey);
            await Task.Delay(80);
            store.InvalidateAnalysis();
            await Task.Delay(80);
            int appCalls = 0, devGlobalCalls = 0, devDeepCalls = 0, largeCalls = 0, oneDriveCalls = 0,
                uninstallCalls = 0, optimizationCalls = 0, everythingCalls = 0;
            store.TestAppCachesScan = (_, _) => { Interlocked.Increment(ref appCalls); return Task.FromResult(new List<CacheItem>()); };
            store.TestDevGlobalScan = (_, _) => { Interlocked.Increment(ref devGlobalCalls); return Task.FromResult(new List<DevItem>()); };
            store.TestLargeFilesScan = (_, _, _) => { Interlocked.Increment(ref largeCalls); return Task.FromResult(new List<LargeFileItem>()); };
            store.TestOneDriveScan = (_, _) => { Interlocked.Increment(ref oneDriveCalls); return Task.FromResult(new List<OneDriveFileItem>()); };
            store.TestUninstallScan = (_, _) => { Interlocked.Increment(ref uninstallCalls); return Task.FromResult((new List<InstalledAppItem>(), new List<OrphanLeftoverItem>(), new List<CliToolItem>())); };
            store.TestOptimizationScan = (_, _) => { Interlocked.Increment(ref optimizationCalls); return Task.FromResult(new List<StartupAppItem>()); };
            store.TestEverythingElseScan = (_, _) => { Interlocked.Increment(ref everythingCalls); return Task.FromResult(new List<EverythingElseFolder>()); };
            var refreshGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var refreshEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestDevDeepScan = async (_, _) =>
            {
                if (Interlocked.Increment(ref devDeepCalls) == 1)
                {
                    refreshEntered.TrySetResult(true);
                    await refreshGate.Task;
                }
                return [];
            };
            var oldContext = store.CurrentScanContext;
            var oldRescan = store.TestStartScanBatchAsync(CleanCategory.DevDeep);
            await refreshEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var refreshTask = store.RefreshCurrentScopeAsync();
            for (int i = 0; i < 100 && !store.TestHasPendingScan; i++) await Task.Delay(10);
            bool refreshPending = store.TestHasPendingScan && store.TestHasScanBatch && !refreshTask.IsCompleted
                && devDeepCalls == 1;
            refreshGate.TrySetResult(true);
            await oldRescan;
            await refreshTask;
            bool allDone = store.CachePhase == ScanPhase.Done && store.DevGlobalPhase == ScanPhase.Done
                && store.DevDeepPhase == ScanPhase.Done && store.LargePhase == ScanPhase.Done
                && store.OneDrivePhase == ScanPhase.Done && store.UninstallPhase == ScanPhase.Done
                && store.OptimizationPhase == ScanPhase.Done && store.EverythingElsePhase == ScanPhase.Done;
            check(refreshPending && allDone
                && appCalls == 1 && devGlobalCalls == 1 && devDeepCalls == 2 && largeCalls == 1
                && oneDriveCalls == 1 && uninstallCalls == 1 && optimizationCalls == 1 && everythingCalls == 1
                && !ReferenceEquals(store.CurrentScanContext, oldContext)
                && store.CurrentScanContext.Generation > oldContext.Generation,
                "Refreshing while a blocked batch exits queues one complete rescan for the new context");
        }
        catch (Exception ex) { check(false, "Scan batch contract probe threw: " + ex); }
        finally
        {
            store.TestAppCachesScan = originalAppCachesScan;
            store.TestDevGlobalScan = originalDevGlobalScan;
            store.TestDevDeepScan = originalDevDeepScan;
            store.TestLargeFilesScan = originalLargeScan;
            store.TestOneDriveScan = originalOneDriveScan;
            store.TestUninstallScan = originalUninstallScan;
            store.TestOptimizationScan = originalOptimizationScan;
            store.TestEverythingElseScan = originalEverythingScan;
            store.TestSkipScopeScan = originalSkip;
            FileDeleter.TestMoveDetailed = originalMove;
            OneDriveScanner.TestEvictLocalCopy = originalEvict;
            store.Settings.SelectedDrive = originalDrive;
            store.Settings.ExcludedPaths.Clear();
            store.Settings.ExcludedPaths.AddRange(originalExcluded);
            Loc.SetLanguage(originalLanguage);
            store.InvalidateAnalysis();
            await Task.Delay(80);
            store.RefreshDisk();
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.LargeFileItems.Clear();
            foreach (var item in originalLarge) store.LargeFileItems.Add(item);
            store.OneDriveItems.Clear();
            foreach (var item in originalOneDrive) store.OneDriveItems.Add(item);
            store.InstalledApps.Clear();
            foreach (var item in originalApps) store.InstalledApps.Add(item);
            store.OrphanLeftovers.Clear();
            foreach (var item in originalOrphans) store.OrphanLeftovers.Add(item);
            store.CliTools.Clear();
            foreach (var item in originalCli) store.CliTools.Add(item);
            store.StartupItems.Clear();
            foreach (var item in originalStartup) store.StartupItems.Add(item);
            store.EverythingElseFolders.Clear();
            foreach (var item in originalFolders) store.EverythingElseFolders.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevGlobalCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevDeep, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalPhases[0]);
            store.TestSetSlotPhase(CleanCategory.DevGlobalCaches, originalPhases[1]);
            store.TestSetSlotPhase(CleanCategory.DevDeep, originalPhases[2]);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, originalPhases[3]);
            store.TestSetSlotPhase(CleanCategory.OneDrive, originalPhases[4]);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, originalPhases[5]);
            store.TestSetSlotPhase(CleanCategory.Optimization, originalPhases[6]);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, originalPhases[7]);
            store.LastScan = originalLastScan;
            store.DismissCelebration();
            store.LastCleanOutcome = originalOutcome;
            store.ShowCelebration = originalShow;
            store.History.Entries.Clear();
            store.History.Entries.AddRange(originalHistory);
            AppData.Save("history.json", store.History);
            AppData.Save("settings.json", originalSettings);
            if (store.IsCleaning) { store.IsCleaning = false; store.CleaningLabel = ""; }
            if (store.ActiveClean is not null) store.ActiveClean = null;
            if (store.Mode != originalMode && store.CanSwitchMode)
            {
                try { store.TrySwitchMode(originalMode); } catch { }
            }
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            if (root is not null)
                try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
            await Task.Delay(160);
        }
    }

    private async Task VerifyDuplicateConcurrencyAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalCaches = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalLarge = store.LargeFileItems.ToArray();
        var originalPhases = new[] { store.CachePhase, store.DevGlobalPhase, store.DevDeepPhase, store.LargePhase,
            store.OneDrivePhase, store.UninstallPhase, store.OptimizationPhase, store.EverythingElsePhase };
        var originalLastScan = store.LastScan;
        var originalMode = store.Mode;
        var originalOutcome = store.LastCleanOutcome;
        var originalShow = store.ShowCelebration;
        var originalHistory = store.History.Entries.ToList();
        var originalGate = store.TestDuplicateCheckGate;
        var originalDevDeepScan = store.TestDevDeepScan;
        var originalAppCachesScan = store.TestAppCachesScan;
        var originalDevGlobalScan = store.TestDevGlobalScan;
        var originalLargeScan = store.TestLargeFilesScan;
        var originalOneDriveScan = store.TestOneDriveScan;
        var originalUninstallScan = store.TestUninstallScan;
        var originalOptimizationScan = store.TestOptimizationScan;
        var originalEverythingScan = store.TestEverythingElseScan;
        var originalMove = FileDeleter.TestMoveDetailed;
        var originalEvict = OneDriveScanner.TestEvictLocalCopy;
        var originalSettings = AppData.Load<AppSettings>("settings.json");
        var originalDrive = store.Settings.SelectedDrive;
        var originalExcluded = store.Settings.ExcludedPaths.ToArray();
        var originalCategory = store.LargeCategory;
        var originalSearch = store.LargeSearchQuery;
        var originalMinBytes = store.LargeMinBytes;
        var originalSkip = store.TestSkipScopeScan;
        var originalLanguage = Loc.CurrentLanguage;
        ManualResetEventSlim? readRelease = null;
        string? root = null;
        int manualScanNotices = 0;
        void CountManualScan() => manualScanNotices++;
        store.ManualScanCompleted += CountManualScan;
        try
        {
            Loc.SetLanguage("en");
            store.TestSkipScopeScan = true;
            store.Settings.SelectedDrive = DriveVolumeItem.AllDrivesKey;
            store.Settings.ExcludedPaths.Clear();
            store.RefreshDisk();
            if (store.Mode != CleanupMode.Careful && store.CanSwitchMode) store.TrySwitchMode(CleanupMode.Careful);
            store.InvalidateAnalysis();
            await Task.Delay(120);

            root = Directory.CreateTempSubdirectory("Purge-duplicate-concurrency-").FullName;
            string dupA = Path.Combine(root, "dup-a.bin");
            string dupB = Path.Combine(root, "dup-b.bin");
            string unique = Path.Combine(root, "unique.bin");
            byte[] payload = new byte[512 * 1024];
            new Random(41).NextBytes(payload);
            byte[] otherPayload = new byte[payload.Length];
            new Random(42).NextBytes(otherPayload);
            File.WriteAllBytes(dupA, payload);
            File.WriteAllBytes(dupB, payload);
            File.WriteAllBytes(unique, otherPayload);
            File.SetLastWriteTimeUtc(dupA, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(dupB, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(unique, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            LargeFileItem Item(string path) => new()
            {
                FullPath = path, Name = Path.GetFileName(path), FolderDisplay = root, FolderPath = root,
                Bytes = new FileInfo(path).Length, LastModified = File.GetLastWriteTime(path),
                Category = LargeFileCategory.Other
            };
            void RestoreDupFiles()
            {
                if (!File.Exists(dupB)) File.WriteAllBytes(dupB, payload);
                File.SetLastWriteTimeUtc(dupA, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
                File.SetLastWriteTimeUtc(dupB, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
                File.SetLastWriteTimeUtc(unique, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            }
            void ResetLargeFiles()
            {
                DuplicateCheck.TestChunkRead = null;
                store.TestDuplicateCheckGate = null;
                FileDeleter.TestMoveDetailed = null;
                foreach (var item in store.LargeFileItems) item.IsSelected = false;
                store.LargeFileItems.Clear();
                store.LargeFileItems.Add(Item(dupA));
                store.LargeFileItems.Add(Item(dupB));
                store.LargeFileItems.Add(Item(unique));
                store.TestPublishCleanSlot(CleanCategory.LargeFiles);
                store.LargeCategory = LargeFileCategory.All;
                store.LargeSearchQuery = "";
                store.LargeMinBytes = 0;
                store.ApplyLargeFilter();
            }
            void SelectOnly(string path)
            {
                foreach (var item in store.LargeFileItems)
                    item.IsSelected = string.Equals(item.FullPath, path, StringComparison.OrdinalIgnoreCase);
                store.NotifyLargeSelection();
            }
            ResetLargeFiles();

            // 1. Cancelling keeps the exiting thread handle; retry starts only after its thread exits.
            var readEntered = new ManualResetEventSlim(false);
            var readGate = new ManualResetEventSlim(false);
            readRelease = readGate;
            int readGateHits = 0;
            void ArmReadGate()
            {
                readGateHits = 0;
                readEntered.Reset();
                readGate.Reset();
                DuplicateCheck.TestChunkRead = () =>
                {
                    if (Interlocked.Increment(ref readGateHits) == 1)
                    {
                        readEntered.Set();
                        readGate.Wait();
                    }
                };
            }
            ArmReadGate();
            var oldDuplicateTask = store.StartDuplicateCheckAsync();
            if (!readEntered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Duplicate read gate was not reached.");
            store.CancelDuplicateCheck();
            bool cancelKeepsThread = store.DuplicateStatus == DuplicateCheckStatus.Cancelled
                && !store.IsDuplicateCheckRunning && store.IsDuplicateCheckBusy && store.TestHasExitingDuplicateTask;
            var retryDuplicateTask = store.StartDuplicateCheckAsync();
            await Task.Delay(120);
            var retryCleanup = await store.CleanSelectedLargeFilesAsync();
            bool retryWaitsForOldThread = store.DuplicateStatus == DuplicateCheckStatus.Running
                && !retryDuplicateTask.IsCompleted && readGateHits == 1 && store.IsDuplicateCheckBusy
                && retryCleanup is null;
            readGate.Set();
            await oldDuplicateTask;
            await retryDuplicateTask;
            check(cancelKeepsThread && retryWaitsForOldThread
                && store.DuplicateStatus == DuplicateCheckStatus.CompletedWithDuplicates
                && !store.IsDuplicateCheckBusy && !store.TestHasExitingDuplicateTask
                && readGateHits > 1
                && store.LargeFileItems.Single(i => i.FullPath == dupA).DuplicateGroupId is not null,
                "A cancelled duplicate check keeps its exiting thread handle and a retry starts only after it exits");

            // 2. Large-file cleanup awaits the cancelled duplicate thread before moving anything.
            ResetLargeFiles();
            ArmReadGate();
            int moveCalls = 0;
            FileDeleter.TestMoveDetailed = path =>
            {
                if (string.Equals(path, dupB, StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref moveCalls);
                    File.Delete(path);
                }
                return new(0, false, false);
            };
            SelectOnly(dupB);
            var cleanOldTask = store.StartDuplicateCheckAsync();
            if (!readEntered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Duplicate read gate was not reached for cleanup.");
            store.CancelDuplicateCheck();
            var cleanupTask = store.CleanSelectedLargeFilesAsync();
            await Task.Delay(150);
            bool cleanupWaits = !cleanupTask.IsCompleted && moveCalls == 0
                && store.IsDuplicateCheckBusy && store.TestHasExitingDuplicateTask;
            readGate.Set();
            var cleanupOutcome = await cleanupTask;
            await cleanOldTask;
            check(cleanupWaits && cleanupOutcome is { MovedCount: 1 } && moveCalls == 1
                && !File.Exists(dupB) && !store.IsDuplicateCheckBusy
                && store.LargeFileItems.All(i => i.FullPath != dupB),
                "Large-file cleanup waits for the cancelled duplicate thread to exit before deleting anything");

            // 3. Starting a scan waits for an exiting duplicate thread before creating its batch.
            RestoreDupFiles();
            ResetLargeFiles();
            ArmReadGate();
            int deepScanCalls = 0;
            store.TestDevDeepScan = (_, _) => { Interlocked.Increment(ref deepScanCalls); return Task.FromResult(new List<DevItem>()); };
            var scanOldTask = store.StartDuplicateCheckAsync();
            if (!readEntered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Duplicate read gate was not reached for scan.");
            store.CancelDuplicateCheck();
            var waitScanTask = store.TestStartScanBatchAsync(CleanCategory.DevDeep);
            await Task.Delay(120);
            bool scanWaits = !waitScanTask.IsCompleted && deepScanCalls == 0 && !store.TestHasScanBatch
                && store.TestHasExitingDuplicateTask;
            readGate.Set();
            await scanOldTask;
            await waitScanTask;
            check(scanWaits && deepScanCalls == 1 && store.DevDeepPhase == ScanPhase.Done
                && !store.IsDuplicateCheckBusy,
                "Starting a scan waits for an exiting duplicate check thread before creating its batch");

            // 4. Store cloud-release entries reject valid synced targets while running or exiting,
            //    and release normally once the duplicate thread has exited.
            RestoreDupFiles();
            ResetLargeFiles();
            int evictCalls = 0;
            OneDriveScanner.TestEvictLocalCopy = _ => { Interlocked.Increment(ref evictCalls); return true; };
            LargeFileItem SyncedLarge() => new()
            {
                FullPath = dupA, Name = "dup-a.bin", FolderDisplay = root, FolderPath = root,
                Bytes = new FileInfo(dupA).Length, LastModified = File.GetLastWriteTime(dupA),
                Category = LargeFileCategory.Other, IsOneDriveSynced = true
            };
            OneDriveFileItem SyncedCloud() => new()
            {
                FullPath = dupA, Name = "dup-a.bin", FolderDisplay = root,
                Bytes = new FileInfo(dupA).Length, LastModified = File.GetLastWriteTime(dupA),
                Category = LargeFileCategory.Other, SyncState = OneDriveSyncState.Local
            };
            ArmReadGate();
            var evictOldTask = store.StartDuplicateCheckAsync();
            if (!readEntered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Duplicate read gate was not reached for eviction.");
            bool evictRunningBlocked = store.IsDuplicateCheckRunning
                && !store.EvictOneDriveFile(SyncedLarge()) && !store.EvictOneDriveItem(SyncedCloud())
                && evictCalls == 0;
            store.CancelDuplicateCheck();
            bool evictExitingBlocked = !store.IsDuplicateCheckRunning && store.IsDuplicateCheckBusy
                && !store.EvictOneDriveFile(SyncedLarge()) && !store.EvictOneDriveItem(SyncedCloud())
                && evictCalls == 0;
            readGate.Set();
            await evictOldTask;
            bool evictAllowed = store.EvictOneDriveFile(SyncedLarge()) && evictCalls == 1
                && store.EvictOneDriveItem(SyncedCloud()) && evictCalls == 2;
            check(evictRunningBlocked && evictExitingBlocked && evictAllowed,
                "Store cloud-release entries reject valid synced targets while a duplicate check runs or its thread is exiting");

            // 5. A snapshot file that disappears after the snapshot starts makes the check Failed.
            OneDriveScanner.TestEvictLocalCopy = originalEvict;
            RestoreDupFiles();
            ResetLargeFiles();
            var missingGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestDuplicateCheckGate = async _ => { await missingGate.Task; };
            var missingTask = store.StartDuplicateCheckAsync();
            for (int i = 0; i < 100 && store.DuplicateStatus != DuplicateCheckStatus.Running; i++) await Task.Delay(10);
            File.Delete(dupB);
            missingGate.TrySetResult(true);
            await missingTask;
            bool missingFailed = store.DuplicateStatus == DuplicateCheckStatus.Failed
                && !store.IsDuplicateCheckBusy && store.LargeFileItems.All(i => !i.IsDuplicate);
            store.TestDuplicateCheckGate = null;
            RestoreDupFiles();
            check(missingFailed,
                "A snapshot file deleted after the snapshot starts makes the store check Failed instead of No duplicates");

            // 6. A single-category scan and a full scan arriving while the duplicate
            //    thread exits are merged so every requested category is scanned.
            ResetLargeFiles();
            ArmReadGate();
            int appScans = 0, devGlobalScans = 0, devDeepScans = 0, largeScans = 0, oneDriveScans = 0,
                uninstallScans = 0, optimizationScans = 0, everythingScans = 0;
            store.TestAppCachesScan = (_, _) => { Interlocked.Increment(ref appScans); return Task.FromResult(new List<CacheItem>()); };
            store.TestDevGlobalScan = (_, _) => { Interlocked.Increment(ref devGlobalScans); return Task.FromResult(new List<DevItem>()); };
            store.TestDevDeepScan = (_, _) => { Interlocked.Increment(ref devDeepScans); return Task.FromResult(new List<DevItem>()); };
            store.TestLargeFilesScan = (_, _, _) => { Interlocked.Increment(ref largeScans); return Task.FromResult(new List<LargeFileItem>()); };
            store.TestOneDriveScan = (_, _) => { Interlocked.Increment(ref oneDriveScans); return Task.FromResult(new List<OneDriveFileItem>()); };
            store.TestUninstallScan = (_, _) => { Interlocked.Increment(ref uninstallScans); return Task.FromResult((new List<InstalledAppItem>(), new List<OrphanLeftoverItem>(), new List<CliToolItem>())); };
            store.TestOptimizationScan = (_, _) => { Interlocked.Increment(ref optimizationScans); return Task.FromResult(new List<StartupAppItem>()); };
            store.TestEverythingElseScan = (_, _) => { Interlocked.Increment(ref everythingScans); return Task.FromResult(new List<EverythingElseFolder>()); };
            var mergeDup = store.StartDuplicateCheckAsync();
            if (!readEntered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Duplicate read gate was not reached for scan merge.");
            var singleScan = store.ScanUninstallerAsync();
            var fullScan = store.ScanEverythingAsync(announceCompletion: true);
            await Task.Delay(150);
            bool scanRequestsMerged = !singleScan.IsCompleted && !fullScan.IsCompleted
                && store.TestHasPendingScan && !store.TestHasScanBatch;
            readGate.Set();
            await mergeDup;
            await singleScan;
            await fullScan;
            bool allRequestedCategoriesScanned = store.CachePhase == ScanPhase.Done && store.DevGlobalPhase == ScanPhase.Done
                && store.DevDeepPhase == ScanPhase.Done && store.LargePhase == ScanPhase.Done
                && store.OneDrivePhase == ScanPhase.Done && store.UninstallPhase == ScanPhase.Done
                && store.OptimizationPhase == ScanPhase.Done && store.EverythingElsePhase == ScanPhase.Done
                && appScans == 1 && devGlobalScans == 1 && devDeepScans == 1 && largeScans == 1
                && oneDriveScans == 1 && uninstallScans == 1 && optimizationScans == 1 && everythingScans == 1
                && !store.TestHasPendingScan;
            check(scanRequestsMerged && allRequestedCategoriesScanned,
                "A single-category scan and a full scan arriving while the duplicate thread exits merge every requested category"
                + (scanRequestsMerged && allRequestedCategoriesScanned ? "" :
                    $" [merged={scanRequestsMerged};single={singleScan.IsCompleted};full={fullScan.IsCompleted};" +
                    $"phases={store.CachePhase}/{store.DevGlobalPhase}/{store.DevDeepPhase}/{store.LargePhase}/{store.OneDrivePhase}/{store.UninstallPhase}/{store.OptimizationPhase}/{store.EverythingElsePhase};" +
                    $"calls={appScans}/{devGlobalScans}/{devDeepScans}/{largeScans}/{oneDriveScans}/{uninstallScans}/{optimizationScans}/{everythingScans}]"));
            check(manualScanNotices == 1, "A successful explicit full scan announces once even when queued with another scan");

            // A full scan can also arrive after the first batch has claimed its slots.
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestUninstallScan = async (_, token) =>
            {
                Interlocked.Increment(ref uninstallScans);
                entered.TrySetResult(true);
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
                return ([], [], []);
            };
            var running = store.ScanUninstallerAsync();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var lateFull = store.ScanEverythingAsync(force: true);
            bool queued = store.TestHasScanBatch && store.TestHasPendingScan && !lateFull.IsCompleted;
            release.SetResult(true);
            await Task.WhenAll(running, lateFull).WaitAsync(TimeSpan.FromSeconds(15));
            check(queued && appScans == 2 && devGlobalScans == 2 && devDeepScans == 2 && largeScans == 2
                && oneDriveScans == 2 && uninstallScans == 2 && optimizationScans == 2 && everythingScans == 2
                && !store.TestHasPendingScan && !store.IsScanning,
                "A full scan during an active single-category batch completes each remaining category exactly once");
            check(manualScanNotices == 1, "An unannounced full scan does not produce a manual completion notice");
        }
        catch (Exception ex) { check(false, "Duplicate concurrency probe threw: " + ex); }
        finally
        {
            store.ManualScanCompleted -= CountManualScan;
            try { readRelease?.Set(); } catch { }
            try { readRelease?.Dispose(); } catch { }
            DuplicateCheck.TestChunkRead = null;
            store.TestDuplicateCheckGate = originalGate;
            store.TestDevDeepScan = originalDevDeepScan;
            store.TestAppCachesScan = originalAppCachesScan;
            store.TestDevGlobalScan = originalDevGlobalScan;
            store.TestLargeFilesScan = originalLargeScan;
            store.TestOneDriveScan = originalOneDriveScan;
            store.TestUninstallScan = originalUninstallScan;
            store.TestOptimizationScan = originalOptimizationScan;
            store.TestEverythingElseScan = originalEverythingScan;
            FileDeleter.TestMoveDetailed = originalMove;
            OneDriveScanner.TestEvictLocalCopy = originalEvict;
            store.TestSkipScopeScan = originalSkip;
            await store.CancelBackgroundWorkAndWaitAsync();
            store.Settings.SelectedDrive = originalDrive;
            store.Settings.ExcludedPaths.Clear();
            store.Settings.ExcludedPaths.AddRange(originalExcluded);
            Loc.SetLanguage(originalLanguage);
            store.InvalidateAnalysis();
            await Task.Delay(120);
            store.RefreshDisk();
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.LargeFileItems.Clear();
            foreach (var item in originalLarge) store.LargeFileItems.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevGlobalCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevDeep, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalPhases[0]);
            store.TestSetSlotPhase(CleanCategory.DevGlobalCaches, originalPhases[1]);
            store.TestSetSlotPhase(CleanCategory.DevDeep, originalPhases[2]);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, originalPhases[3]);
            store.TestSetSlotPhase(CleanCategory.OneDrive, originalPhases[4]);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, originalPhases[5]);
            store.TestSetSlotPhase(CleanCategory.Optimization, originalPhases[6]);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, originalPhases[7]);
            store.LargeCategory = originalCategory;
            store.LargeSearchQuery = originalSearch;
            store.LargeMinBytes = originalMinBytes;
            store.LargeCleanConfirming = false;
            store.LastScan = originalLastScan;
            store.DismissCelebration();
            store.LastCleanOutcome = originalOutcome;
            store.ShowCelebration = originalShow;
            store.History.Entries.Clear();
            store.History.Entries.AddRange(originalHistory);
            AppData.Save("history.json", store.History);
            AppData.Save("settings.json", originalSettings);
            if (store.IsCleaning) { store.IsCleaning = false; store.CleaningLabel = ""; }
            if (store.ActiveClean is not null) store.ActiveClean = null;
            if (store.Mode != originalMode && store.CanSwitchMode)
            {
                try { store.TrySwitchMode(originalMode); } catch { }
            }
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            if (root is not null)
                try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
            await Task.Delay(160);
        }
    }

    private async Task VerifyScopeStartupSnapshotAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalCaches = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalLarge = store.LargeFileItems.ToArray();
        var originalOneDrive = store.OneDriveItems.ToArray();
        var originalApps = store.InstalledApps.ToArray();
        var originalOrphans = store.OrphanLeftovers.ToArray();
        var originalCli = store.CliTools.ToArray();
        var originalStartup = store.StartupItems.ToArray();
        var originalFolders = store.EverythingElseFolders.ToArray();
        var originalPhases = new[] { store.CachePhase, store.DevGlobalPhase, store.DevDeepPhase, store.LargePhase,
            store.OneDrivePhase, store.UninstallPhase, store.OptimizationPhase, store.EverythingElsePhase };
        var originalLastScan = store.LastScan;
        var originalMode = store.Mode;
        var originalAppCachesScan = store.TestAppCachesScan;
        var originalDevGlobalScan = store.TestDevGlobalScan;
        var originalDevDeepScan = store.TestDevDeepScan;
        var originalLargeScan = store.TestLargeFilesScan;
        var originalOneDriveScan = store.TestOneDriveScan;
        var originalUninstallScan = store.TestUninstallScan;
        var originalOptimizationScan = store.TestOptimizationScan;
        var originalEverythingScan = store.TestEverythingElseScan;
        var originalSkip = store.TestSkipScopeScan;
        var originalSettings = AppData.Load<AppSettings>("settings.json");
        var originalDrive = store.Settings.SelectedDrive;
        var originalExcluded = store.Settings.ExcludedPaths.ToArray();
        var originalLanguage = Loc.CurrentLanguage;
        try
        {
            Loc.SetLanguage("en");
            store.TestSkipScopeScan = true;
            store.Settings.SelectedDrive = DriveVolumeItem.AllDrivesKey;
            store.Settings.ExcludedPaths.Clear();
            store.RefreshDisk();
            store.InvalidateAnalysis();
            await Task.Delay(120);
            var drive = store.Drives.FirstOrDefault(d => !d.IsAllDrives && d.IsAvailable)?.Key;
            if (drive is null) { check(false, "A local drive exists for the scope startup snapshot probe"); return; }

            static StartupAppItem StartupFixture(string id, bool enabled) => new()
            {
                Id = id, ValueName = id, DisplayName = "Startup " + id, Publisher = "Fixture",
                Command = $@"C:\fixture\{id}.exe", SourceKind = StartupSourceKind.CurrentUserRun,
                CanToggle = true, IsEnabled = enabled,
            };
            int optimizationScans = 0;
            store.TestAppCachesScan = (_, _) => Task.FromResult(new List<CacheItem>());
            store.TestDevGlobalScan = (_, _) => Task.FromResult(new List<DevItem>());
            store.TestDevDeepScan = (_, _) => Task.FromResult(new List<DevItem>());
            store.TestLargeFilesScan = (_, _, _) => Task.FromResult(new List<LargeFileItem>());
            store.TestOneDriveScan = (_, _) => Task.FromResult(new List<OneDriveFileItem>());
            store.TestUninstallScan = (_, _) => Task.FromResult((new List<InstalledAppItem>(), new List<OrphanLeftoverItem>(), new List<CliToolItem>()));
            store.TestOptimizationScan = (_, _) =>
            {
                Interlocked.Increment(ref optimizationScans);
                return Task.FromResult(new List<StartupAppItem> { StartupFixture("fixture-a", true), StartupFixture("fixture-b", false) });
            };
            store.TestEverythingElseScan = (_, _) => Task.FromResult(new List<EverythingElseFolder>());

            // Complete drive B with startup items.
            store.SetDrive(drive);
            await store.TestStartScanBatchAsync(CleanCategory.AppCaches, CleanCategory.DevGlobalCaches,
                CleanCategory.DevDeep, CleanCategory.LargeFiles, CleanCategory.OneDrive,
                CleanCategory.Uninstaller, CleanCategory.Optimization, CleanCategory.EverythingElse);
            bool bComplete = store.CachePhase == ScanPhase.Done && store.DevGlobalPhase == ScanPhase.Done
                && store.DevDeepPhase == ScanPhase.Done && store.LargePhase == ScanPhase.Done
                && store.OneDrivePhase == ScanPhase.Done && store.UninstallPhase == ScanPhase.Done
                && store.OptimizationPhase == ScanPhase.Done && store.EverythingElsePhase == ScanPhase.Done
                && store.StartupItems.Select(i => i.Id).SequenceEqual(new[] { "fixture-a", "fixture-b" })
                && store.StartupItems.Select(i => i.IsEnabled).SequenceEqual(new[] { true, false })
                && store.EnabledStartupCount == 1 && store.DisabledStartupCount == 1
                && optimizationScans == 1 && store.IsCacheFresh();
            check(bComplete, "Drive B scan completes with StartupItems populated and fresh");

            // Switch to drive A, start a scan there, then switch back to B mid-scan.
            store.SetDrive(DriveVolumeItem.AllDrivesKey);
            await Task.Delay(80);
            bool clearedOnA = store.StartupItems.Count == 0 && store.FilteredStartupItems.Count == 0
                && store.OptimizationPhase == ScanPhase.NotScanned;
            var aGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.TestAppCachesScan = async (_, token) =>
            {
                using var registration = token.Register(() => aGate.TrySetCanceled());
                await aGate.Task;
                return [];
            };
            var aScan = store.TestStartScanBatchAsync(CleanCategory.AppCaches);
            for (int i = 0; i < 100 && store.CachePhase != ScanPhase.Scanning; i++) await Task.Delay(10);
            bool aMidScan = store.CachePhase == ScanPhase.Scanning && store.TestHasScanBatch;
            store.TestSkipScopeScan = false;
            store.SetDrive(drive);
            aGate.TrySetCanceled();
            await aScan.WaitAsync(TimeSpan.FromSeconds(10));
            bool bRestored = store.StartupItems.Select(i => i.Id).SequenceEqual(new[] { "fixture-a", "fixture-b" })
                && store.StartupItems.Select(i => i.IsEnabled).SequenceEqual(new[] { true, false })
                && store.FilteredStartupItems.Count == 2 && store.FilteredStartupGroups.Count > 0
                && store.EnabledStartupCount == 1 && store.DisabledStartupCount == 1
                && store.OptimizationPhase == ScanPhase.Done && store.CanViewCleanCategory(CleanCategory.Optimization)
                && store.IsCacheFresh() && !store.TestWouldAutoScan && optimizationScans == 1
                && store.CachePhase == ScanPhase.Done && store.DevPhase == ScanPhase.Done && store.LargePhase == ScanPhase.Done
                && store.OneDrivePhase == ScanPhase.Done && store.UninstallPhase == ScanPhase.Done
                && store.EverythingElsePhase == ScanPhase.Done;
            check(clearedOnA && aMidScan && bRestored,
                "Switching back to drive B mid-way through drive A keeps StartupItems and every Done state intact"
                + (clearedOnA && aMidScan && bRestored ? "" :
                    $" [clearedA={clearedOnA};midScan={aMidScan};restored={bRestored};startup={store.StartupItems.Count};" +
                    $"filtered={store.FilteredStartupItems.Count};groups={store.FilteredStartupGroups.Count};opt={store.OptimizationPhase};" +
                    $"fresh={store.IsCacheFresh()};wouldAuto={store.TestWouldAutoScan};scans={optimizationScans}]"));

            // A legacy snapshot without startup data must be rescanned, never marked Done with an empty list.
            store.TestSkipScopeScan = true;
            store.TestCaptureLegacyScopeSnapshotWithoutStartup(DriveVolumeItem.AllDrivesKey);
            store.SetDrive(DriveVolumeItem.AllDrivesKey);
            await Task.Delay(120);
            bool legacyConservative = store.OptimizationPhase == ScanPhase.NotScanned
                && store.StartupItems.Count == 0 && store.FilteredStartupItems.Count == 0
                && store.CachePhase == ScanPhase.Done && store.DevGlobalPhase == ScanPhase.Done
                && store.DevDeepPhase == ScanPhase.Done && store.LargePhase == ScanPhase.Done
                && store.OneDrivePhase == ScanPhase.Done && store.UninstallPhase == ScanPhase.Done
                && store.EverythingElsePhase == ScanPhase.Done
                && !store.IsCacheFresh() && store.TestWouldAutoScan;
            check(legacyConservative,
                "A legacy snapshot without startup items conservatively restores Optimization as NotScanned"
                + (legacyConservative ? "" :
                    $" [opt={store.OptimizationPhase};startup={store.StartupItems.Count};fresh={store.IsCacheFresh()};" +
                    $"wouldAuto={store.TestWouldAutoScan};phases={store.CachePhase}/{store.DevGlobalPhase}/{store.DevDeepPhase}/{store.LargePhase}/{store.OneDrivePhase}/{store.UninstallPhase}/{store.OptimizationPhase}/{store.EverythingElsePhase}]"));
        }
        catch (Exception ex) { check(false, "Scope startup snapshot probe threw: " + ex); }
        finally
        {
            store.TestAppCachesScan = originalAppCachesScan;
            store.TestDevGlobalScan = originalDevGlobalScan;
            store.TestDevDeepScan = originalDevDeepScan;
            store.TestLargeFilesScan = originalLargeScan;
            store.TestOneDriveScan = originalOneDriveScan;
            store.TestUninstallScan = originalUninstallScan;
            store.TestOptimizationScan = originalOptimizationScan;
            store.TestEverythingElseScan = originalEverythingScan;
            store.TestSkipScopeScan = originalSkip;
            store.Settings.SelectedDrive = originalDrive;
            store.Settings.ExcludedPaths.Clear();
            store.Settings.ExcludedPaths.AddRange(originalExcluded);
            Loc.SetLanguage(originalLanguage);
            store.InvalidateAnalysis();
            await Task.Delay(120);
            store.RefreshDisk();
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.LargeFileItems.Clear();
            foreach (var item in originalLarge) store.LargeFileItems.Add(item);
            store.OneDriveItems.Clear();
            foreach (var item in originalOneDrive) store.OneDriveItems.Add(item);
            store.InstalledApps.Clear();
            foreach (var item in originalApps) store.InstalledApps.Add(item);
            store.OrphanLeftovers.Clear();
            foreach (var item in originalOrphans) store.OrphanLeftovers.Add(item);
            store.CliTools.Clear();
            foreach (var item in originalCli) store.CliTools.Add(item);
            store.StartupItems.Clear();
            foreach (var item in originalStartup) store.StartupItems.Add(item);
            store.EverythingElseFolders.Clear();
            foreach (var item in originalFolders) store.EverythingElseFolders.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevGlobalCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevDeep, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalPhases[0]);
            store.TestSetSlotPhase(CleanCategory.DevGlobalCaches, originalPhases[1]);
            store.TestSetSlotPhase(CleanCategory.DevDeep, originalPhases[2]);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, originalPhases[3]);
            store.TestSetSlotPhase(CleanCategory.OneDrive, originalPhases[4]);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, originalPhases[5]);
            store.TestSetSlotPhase(CleanCategory.Optimization, originalPhases[6]);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, originalPhases[7]);
            store.LastScan = originalLastScan;
            AppData.Save("settings.json", originalSettings);
            if (store.Mode != originalMode && store.CanSwitchMode)
            {
                try { store.TrySwitchMode(originalMode); } catch { }
            }
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            await Task.Delay(160);
        }
    }

    private async Task VerifyWriteGateAndExitAsync(PurgeStore store, Action<bool, string> check)
    {
        var originalCaches = store.CacheItems.ToArray();
        var originalDev = store.DevItems.ToArray();
        var originalLarge = store.LargeFileItems.ToArray();
        var originalOneDrive = store.OneDriveItems.ToArray();
        var originalApps = store.InstalledApps.ToArray();
        var originalOrphans = store.OrphanLeftovers.ToArray();
        var originalCli = store.CliTools.ToArray();
        var originalStartup = store.StartupItems.ToArray();
        var originalFolders = store.EverythingElseFolders.ToArray();
        var originalPhases = new[] { store.CachePhase, store.DevGlobalPhase, store.DevDeepPhase, store.LargePhase,
            store.OneDrivePhase, store.UninstallPhase, store.OptimizationPhase, store.EverythingElsePhase };
        var originalLastScan = store.LastScan;
        var originalMode = store.Mode;
        var originalOutcome = store.LastCleanOutcome;
        var originalShow = store.ShowCelebration;
        var originalHistory = store.History.Entries.ToList();
        var originalGate = store.TestDuplicateCheckGate;
        var originalThreadStart = store.TestBeforeDuplicateThreadStart;
        var originalAppCachesScan = store.TestAppCachesScan;
        var originalDevGlobalScan = store.TestDevGlobalScan;
        var originalDevDeepScan = store.TestDevDeepScan;
        var originalLargeScan = store.TestLargeFilesScan;
        var originalOneDriveScan = store.TestOneDriveScan;
        var originalUninstallScan = store.TestUninstallScan;
        var originalOptimizationScan = store.TestOptimizationScan;
        var originalEverythingScan = store.TestEverythingElseScan;
        var originalUninstall = PurgeStore.TestUninstall;
        var originalEntries = CacheCatalog.TestEntries;
        var originalVolumePolicy = CarefulRecycleAdapter.TestVolumePolicyProbe;
        var originalVolumeUsage = CarefulRecycleAdapter.TestRecycleBinUsageProbe;
        var originalVolumeOperation = CarefulRecycleAdapter.TestRecycleOperation;
        var originalMove = FileDeleter.TestMoveDetailed;
        var originalSettings = AppData.Load<AppSettings>("settings.json");
        var originalDrive = store.Settings.SelectedDrive;
        var originalExcluded = store.Settings.ExcludedPaths.ToArray();
        var originalCategory = store.LargeCategory;
        var originalSearch = store.LargeSearchQuery;
        var originalMinBytes = store.LargeMinBytes;
        var originalSkip = store.TestSkipScopeScan;
        var originalLanguage = Loc.CurrentLanguage;
        ManualResetEventSlim? readRelease = null;
        string? root = null;
        string? staleInstaller = null;
        try
        {
            Loc.SetLanguage("en");
            store.TestSkipScopeScan = true;
            store.Settings.SelectedDrive = DriveVolumeItem.AllDrivesKey;
            store.Settings.ExcludedPaths.Clear();
            store.RefreshDisk();
            if (store.Mode != CleanupMode.Careful && store.CanSwitchMode) store.TrySwitchMode(CleanupMode.Careful);
            store.InvalidateAnalysis();
            await Task.Delay(120);

            root = Directory.CreateTempSubdirectory("Purge-write-gate-").FullName;
            string dupA = Path.Combine(root, "dup-a.bin");
            string dupB = Path.Combine(root, "dup-b.bin");
            string unique = Path.Combine(root, "unique.bin");
            byte[] payload = new byte[512 * 1024];
            new Random(61).NextBytes(payload);
            byte[] otherPayload = new byte[payload.Length];
            new Random(62).NextBytes(otherPayload);
            File.WriteAllBytes(dupA, payload);
            File.WriteAllBytes(dupB, payload);
            File.WriteAllBytes(unique, otherPayload);
            var dupStamp = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var newerStamp = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            void RestoreDupFiles()
            {
                if (!File.Exists(dupA)) File.WriteAllBytes(dupA, payload);
                if (!File.Exists(dupB)) File.WriteAllBytes(dupB, payload);
                if (!File.Exists(unique)) File.WriteAllBytes(unique, otherPayload);
                File.SetLastWriteTimeUtc(dupA, dupStamp);
                File.SetLastWriteTimeUtc(dupB, newerStamp);
                File.SetLastWriteTimeUtc(unique, dupStamp);
            }
            void ResetLargeFiles()
            {
                DuplicateCheck.TestChunkRead = null;
                store.TestDuplicateCheckGate = null;
                FileDeleter.TestMoveDetailed = null;
                foreach (var item in store.LargeFileItems) item.IsSelected = false;
                store.LargeFileItems.Clear();
                store.LargeFileItems.Add(new LargeFileItem { FullPath = dupA, Name = Path.GetFileName(dupA), FolderDisplay = root!, FolderPath = root,
                    Bytes = new FileInfo(dupA).Length, LastModified = File.GetLastWriteTime(dupA), Category = LargeFileCategory.Other });
                store.LargeFileItems.Add(new LargeFileItem { FullPath = dupB, Name = Path.GetFileName(dupB), FolderDisplay = root!, FolderPath = root,
                    Bytes = new FileInfo(dupB).Length, LastModified = File.GetLastWriteTime(dupB), Category = LargeFileCategory.Other });
                store.LargeFileItems.Add(new LargeFileItem { FullPath = unique, Name = Path.GetFileName(unique), FolderDisplay = root!, FolderPath = root,
                    Bytes = new FileInfo(unique).Length, LastModified = File.GetLastWriteTime(unique), Category = LargeFileCategory.Other });
                store.TestPublishCleanSlot(CleanCategory.LargeFiles);
                store.LargeCategory = LargeFileCategory.All;
                store.LargeSearchQuery = "";
                store.LargeMinBytes = 0;
                store.ApplyLargeFilter();
            }
            var readEntered = new ManualResetEventSlim(false);
            var readGate = new ManualResetEventSlim(false);
            readRelease = readGate;
            int readGateHits = 0;
            void ArmReadGate()
            {
                readGateHits = 0;
                readEntered.Reset();
                readGate.Reset();
                DuplicateCheck.TestChunkRead = () =>
                {
                    if (Interlocked.Increment(ref readGateHits) == 1)
                    {
                        readEntered.Set();
                        readGate.Wait();
                    }
                };
            }
            void WaitReadEntered(string label)
            {
                if (!readEntered.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Duplicate read gate was not reached for " + label + ".");
            }
            store.TestAppCachesScan = (_, _) => Task.FromResult(new List<CacheItem>());
            store.TestDevGlobalScan = (_, _) => Task.FromResult(new List<DevItem>());
            store.TestDevDeepScan = (_, _) => Task.FromResult(new List<DevItem>());
            store.TestLargeFilesScan = (_, _, _) => Task.FromResult(new List<LargeFileItem>());
            store.TestOneDriveScan = (_, _) => Task.FromResult(new List<OneDriveFileItem>());
            store.TestUninstallScan = (_, _) => Task.FromResult((new List<InstalledAppItem>(), new List<OrphanLeftoverItem>(), new List<CliToolItem>()));
            store.TestOptimizationScan = (_, _) => Task.FromResult(new List<StartupAppItem>());
            store.TestEverythingElseScan = (_, _) => Task.FromResult(new List<EverythingElseFolder>());

            // 1. Two quick cleans and a concurrent scan while a duplicate check is blocked.
            RestoreDupFiles();
            ResetLargeFiles();
            string quickRoot = Directory.CreateDirectory(Path.Combine(root, "quick")).FullName;
            string cacheFolder = Path.Combine(quickRoot, "cache");
            string devFolder = Path.Combine(quickRoot, "dev");
            var quickEntry = new CatalogEntry { Key = "fixture-write-gate", Tag = "safe", Mode = "folder", Paths = [cacheFolder], DisplayNameEn = "Fixture" };
            CacheCatalog.TestEntries = [quickEntry];
            void ResetQuickFixtures()
            {
                Directory.CreateDirectory(cacheFolder);
                Directory.CreateDirectory(devFolder);
                File.WriteAllBytes(Path.Combine(cacheFolder, "cache.bin"), new byte[2048]);
                File.WriteAllBytes(Path.Combine(devFolder, "dev.bin"), new byte[1024]);
                store.CacheItems.Clear();
                store.DevItems.Clear();
                store.CacheItems.Add(new CacheItem { Entry = quickEntry, Paths = [cacheFolder], Bytes = 2048, LastModified = DateTime.Now,
                    CleanupTargets = [new(cacheFolder, 2048)] });
                store.DevItems.Add(new DevItem { Id = "fixture-write-gate-dev", Title = "Fixture dev", Subtitle = "", Explanation = "",
                    Paths = [devFolder], Bytes = 1024, LastModified = DateTime.Now, Level = SafetyLevel.Safe,
                    Section = DevSectionKind.GlobalCache, CleanupTargets = [new(devFolder, 1024)] });
                store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.Done);
                store.TestSetSlotPhase(CleanCategory.DevTools, ScanPhase.Done);
                store.RefreshAutomaticCleanupEstimate();
            }
            int quickOps = 0;
            bool quickAfterExit = true;
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 4096);
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);
            CarefulRecycleAdapter.TestRecycleOperation = path =>
            {
                Interlocked.Increment(ref quickOps);
                if (store.IsDuplicateCheckBusy || store.TestHasExitingDuplicateTask) quickAfterExit = false;
                if (string.Equals(path, cacheFolder, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(path, devFolder, StringComparison.OrdinalIgnoreCase))
                {
                    if (Directory.Exists(path)) Directory.Delete(path, true);
                }
                return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
            };
            ResetQuickFixtures();
            ArmReadGate();
            var quickDup = store.StartDuplicateCheckAsync();
            WaitReadEntered("quick clean");
            var clean1 = store.CleanSafeToRecycleBinAsync(CleanupOrigin.TrayQuickClean);
            await Task.Delay(120);
            bool clean1Waiting = !clean1.IsCompleted && store.IsCleaning && store.ActiveClean is not null
                && quickOps == 0 && !store.TrySwitchMode(CleanupMode.Safe) && store.Mode == CleanupMode.Careful;
            var clean2 = await store.CleanSafeToRecycleBinAsync(CleanupOrigin.TrayQuickClean);
            var concurrentScan = store.ScanEverythingAsync(force: true);
            var directScan = store.TestStartScanBatchAsync(CleanCategory.DevDeep);
            await Task.WhenAll(concurrentScan, directScan);
            bool restRejected = clean2 is null && quickOps == 0 && store.DevDeepPhase != ScanPhase.Scanning
                && store.CachePhase == ScanPhase.Done && store.DevGlobalPhase == ScanPhase.Done
                && !store.TestHasScanBatch && !store.TestHasPendingScan;
            readGate.Set();
            var cleanOutcome = await clean1.WaitAsync(TimeSpan.FromSeconds(20));
            await quickDup.WaitAsync(TimeSpan.FromSeconds(10));
            bool cleanGateOk = clean1Waiting && restRejected
                && cleanOutcome is { MovedCount: 2 } && quickOps == 2 && quickAfterExit
                && !Directory.Exists(cacheFolder) && !Directory.Exists(devFolder)
                && !store.IsCleaning && store.ActiveClean is null
                && !store.IsDuplicateCheckBusy && !store.TestHasExitingDuplicateTask;
            check(cleanGateOk,
                "Two quick cleans and a concurrent scan during a blocked duplicate check: only the first clean executes and the rest are rejected"
                + (cleanGateOk ? "" :
                    $" [waiting={clean1Waiting};rejected={restRejected};ops={quickOps};afterExit={quickAfterExit};" +
                    $"outcome={(cleanOutcome is null ? "null" : $"{cleanOutcome.MovedCount}/{cleanOutcome.Failures.Count}")};" +
                    $"cleaning={store.IsCleaning};active={store.ActiveClean is not null};dupBusy={store.IsDuplicateCheckBusy}]"));

            // 1b. Cancelling the scan context while the clean waits invalidates the clean.
            ResetQuickFixtures();
            quickOps = 0;
            quickAfterExit = true;
            ArmReadGate();
            var contextDup = store.StartDuplicateCheckAsync();
            WaitReadEntered("context-invalidated clean");
            var contextClean = store.CleanSafeToRecycleBinAsync(CleanupOrigin.TrayQuickClean);
            await Task.Delay(100);
            bool contextCleanWaiting = !contextClean.IsCompleted && store.IsCleaning && quickOps == 0;
            store.CancelScan();
            readGate.Set();
            var contextOutcome = await contextClean.WaitAsync(TimeSpan.FromSeconds(20));
            await contextDup.WaitAsync(TimeSpan.FromSeconds(10));
            bool contextInvalidatedOk = contextCleanWaiting && contextOutcome is null && quickOps == 0
                && Directory.Exists(cacheFolder) && Directory.Exists(devFolder)
                && !store.IsCleaning && store.ActiveClean is null
                && !store.IsDuplicateCheckBusy && !store.TestHasExitingDuplicateTask;
            check(contextInvalidatedOk,
                "Cancelling the scan context while a clean waits on the duplicate thread re-verifies the context and aborts the clean"
                + (contextInvalidatedOk ? "" :
                    $" [waiting={contextCleanWaiting};outcome={(contextOutcome is null ? "null" : contextOutcome.MovedCount.ToString())};ops={quickOps};" +
                    $"cleaning={store.IsCleaning};exists={Directory.Exists(cacheFolder) && Directory.Exists(devFolder)}]"));

            // Use two disposable roots and restore B's actual cached quick slots while A is waiting.
            store.TestDriveRoots = [root, quickRoot];
            store.RefreshDisk();
            store.SetDrive(quickRoot);
            ResetQuickFixtures();
            var cachedB = store.CacheItems.Single();
            store.SetDrive(root);
            ResetQuickFixtures();
            ResetLargeFiles();
            ArmReadGate();
            var homeDup = store.StartDuplicateCheckAsync();
            WaitReadEntered("home drive change");
            var homeClean = store.CleanSafeItemsAsync();
            bool homeWaiting = !homeClean.IsCompleted && store.CurrentScanContext.Key == root;
            store.SetDrive(quickRoot);
            bool restoredB = store.CurrentScanContext.Key == quickRoot && store.CacheItems.Contains(cachedB)
                && store.CanAutoCleanSafeItems && store.HasAutomaticCleanupCandidates;
            readGate.Set();
            var homeOutcome = await homeClean.WaitAsync(TimeSpan.FromSeconds(10));
            await homeDup;
            check(homeWaiting && restoredB && homeOutcome is null && quickOps == 0
                && Directory.Exists(cacheFolder) && Directory.Exists(devFolder),
                "A home clean blocked on drive A never cleans a restored drive B snapshot"
                + $" (waiting={homeWaiting}, restored={restoredB}, writes={quickOps})");

            store.SetDrive(DriveVolumeItem.AllDrivesKey);
            ResetLargeFiles();
            ArmReadGate();
            var closeRead = store.StartDuplicateCheckAsync();
            WaitReadEntered("close apps disk refresh");
            int closes = 0;
            store.TestCloseApps = _ => { closes++; return Task.CompletedTask; };
            using var apps = new RunningAppDetector.Snapshot();
            apps.Items.Add(new("Fixture", 1, 1));
            var confirmed = store.CurrentScanContext;
            var closing = store.WaitForCleaningAppsAsync(apps, confirmed, store.ModeRevision);
            bool closeWaiting = !closing.IsCompleted && store.IsCleaning;
            store.TestDriveRoots = [root];
            store.RefreshDisk();
            readGate.Set();
            bool closed = await closing.WaitAsync(TimeSpan.FromSeconds(10));
            await closeRead;
            check(closeWaiting && !ReferenceEquals(confirmed, store.CurrentScanContext)
                && !closed && closes == 0 && !store.IsCleaning,
                "RefreshDisk replacing the confirmed context while waiting prevents every app close");
            store.TestCloseApps = null;
            store.TestDriveRoots = null;
            store.RefreshDisk();

            // 2. Uninstall and maintenance reuse the same write gate and wait for the duplicate thread.
            store.InvalidateAnalysis();
            await Task.Delay(80);
            RestoreDupFiles();
            ResetLargeFiles();
            ResetQuickFixtures();
            int uninstallCalls = 0;
            bool uninstallAfterExit = true;
            PurgeStore.TestUninstall = _ =>
            {
                Interlocked.Increment(ref uninstallCalls);
                if (store.IsDuplicateCheckBusy || store.TestHasExitingDuplicateTask) uninstallAfterExit = false;
                return true;
            };
            var uninstallPlan = UninstallLeftoverRules.PlanCleanup([], [], []).Freeze();
            var uninstallApp = new InstalledAppItem
            {
                Key = "fixture-uninstall-gate", DisplayName = "Fixture gate app", Publisher = "", DisplayVersion = "",
                AppBytes = 1234, Leftovers = [], InstallLocation = null, UninstallString = "fixture-only",
            };
            string updatesDir = Path.Combine(AppData.Folder, "Updates");
            Directory.CreateDirectory(updatesDir);
            staleInstaller = Path.Combine(updatesDir, "Purge-0.0.1-win-x64-Setup.exe");
            File.WriteAllBytes(staleInstaller, new byte[16]);
            var maintenanceTask = store.MaintenanceTasks.First(t => t.Id == MaintenanceRunner.StaleUpdatersId);
            int maintenanceOps = 0;
            bool maintenanceAfterExit = true;
            CarefulRecycleAdapter.TestRecycleOperation = path =>
            {
                if (string.Equals(path, staleInstaller, StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref maintenanceOps);
                    if (store.IsDuplicateCheckBusy || store.TestHasExitingDuplicateTask) maintenanceAfterExit = false;
                    File.Delete(path);
                    return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
                }
                return new CarefulRecycleResult(false, false, CarefulRecycleError.OperationFailed, unchecked((int)0x80004005), "fixture skips unknown path");
            };
            ArmReadGate();
            var uninstallDup = store.StartDuplicateCheckAsync();
            WaitReadEntered("uninstall");
            var uninstallTask = store.UninstallAppsAndCleanAsync([uninstallApp], uninstallPlan, cleanLeftovers: false, preferUnattended: false);
            await Task.Delay(120);
            bool uninstallWaiting = !uninstallTask.IsCompleted && store.IsCleaning && uninstallCalls == 0;
            bool reviewBlocked = !await UninstallReviewDialog.ShowBatchAsync(RootGrid.XamlRoot, [uninstallApp], store);
            var rejectedMaintenance = store.RunSingleMaintenanceAsync(maintenanceTask);
            var rejectedSelectedMaintenance = store.RunSelectedMaintenanceAsync();
            var rejectedUninstall = store.UninstallAppsAndCleanAsync([uninstallApp], uninstallPlan, cleanLeftovers: false, preferUnattended: false);
            bool uninstallOthersRejected = rejectedMaintenance.IsCompleted && rejectedSelectedMaintenance.IsCompleted
                && await rejectedUninstall is null && maintenanceOps == 0 && uninstallCalls == 0;
            readGate.Set();
            var uninstallOutcome = await uninstallTask.WaitAsync(TimeSpan.FromSeconds(20));
            await uninstallDup.WaitAsync(TimeSpan.FromSeconds(10));
            bool uninstallGateOk = uninstallWaiting && reviewBlocked && uninstallOthersRejected
                && uninstallCalls == 1 && uninstallAfterExit
                && uninstallOutcome is { MovedCount: 1, Action: CleanAction.Mixed }
                && !store.IsCleaning && !store.IsDuplicateCheckBusy && !store.TestHasExitingDuplicateTask;
            check(uninstallGateOk,
                "Uninstall waits for the blocked duplicate-check thread, blocks the review dialog and rejects concurrent uninstall/maintenance"
                + (uninstallGateOk ? "" :
                    $" [waiting={uninstallWaiting};review={reviewBlocked};rejected={uninstallOthersRejected};" +
                    $"calls={uninstallCalls};after={uninstallAfterExit};outcome={(uninstallOutcome is null ? "null" : $"{uninstallOutcome.MovedCount}/{uninstallOutcome.Action}")};" +
                    $"cleaning={store.IsCleaning};ops={maintenanceOps}]"));

            ArmReadGate();
            var maintenanceDup = store.StartDuplicateCheckAsync();
            WaitReadEntered("maintenance");
            var singleMaintenance = store.RunSingleMaintenanceAsync(maintenanceTask);
            await Task.Delay(120);
            bool maintenanceWaiting = !singleMaintenance.IsCompleted && store.IsCleaning && maintenanceOps == 0;
            var rejectedSelectedMaintenance2 = store.RunSelectedMaintenanceAsync();
            var rejectedUninstall2 = store.UninstallAppsAndCleanAsync([uninstallApp], uninstallPlan, cleanLeftovers: false, preferUnattended: false);
            bool maintenanceOthersRejected = rejectedSelectedMaintenance2.IsCompleted
                && await rejectedUninstall2 is null && uninstallCalls == 1 && maintenanceOps == 0;
            readGate.Set();
            await singleMaintenance.WaitAsync(TimeSpan.FromSeconds(20));
            await maintenanceDup.WaitAsync(TimeSpan.FromSeconds(10));
            bool maintenanceGateOk = maintenanceWaiting && maintenanceOthersRejected
                && maintenanceOps == 1 && maintenanceAfterExit && !store.IsCleaning && store.CleaningLabel.Length == 0
                && !store.IsDuplicateCheckBusy && !store.TestHasExitingDuplicateTask;
            check(maintenanceGateOk,
                "System maintenance waits for the blocked duplicate-check thread and rejects concurrent maintenance/uninstall"
                + (maintenanceGateOk ? "" :
                    $" [waiting={maintenanceWaiting};rejected={maintenanceOthersRejected};ops={maintenanceOps};after={maintenanceAfterExit};cleaning={store.IsCleaning}]"));

            // 3. Duplicate-check thread creation/start exceptions fail closed and clean up.
            RestoreDupFiles();
            ResetLargeFiles();
            store.TestBeforeDuplicateThreadStart = () => throw new InvalidOperationException("fixture duplicate thread start failure");
            await store.StartDuplicateCheckAsync().WaitAsync(TimeSpan.FromSeconds(5));
            bool startFailed = store.DuplicateStatus == DuplicateCheckStatus.Failed
                && !store.IsDuplicateCheckBusy && !store.TestHasExitingDuplicateTask
                && store.CanStartDuplicateCheck;
            store.TestBeforeDuplicateThreadStart = null;
            await store.StartDuplicateCheckAsync().WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 0; i < 100 && store.DuplicateStatus == DuplicateCheckStatus.Running; i++) await Task.Delay(10);
            bool retrySucceeded = store.DuplicateStatus == DuplicateCheckStatus.CompletedWithDuplicates
                && !store.IsDuplicateCheckBusy && !store.TestHasExitingDuplicateTask;
            check(startFailed && retrySucceeded,
                "A duplicate-check thread creation/start failure sets Failed, releases task references and allows a clean retry"
                + (startFailed && retrySucceeded ? "" :
                    $" [failed={startFailed};status={store.DuplicateStatus};busy={store.IsDuplicateCheckBusy};exiting={store.TestHasExitingDuplicateTask};retry={retrySucceeded}]"));

            // Run the real verification and handoff with a fake installer and exit sink.
            RestoreDupFiles();
            ResetLargeFiles();
            ArmReadGate();
            var updateRead = store.StartDuplicateCheckAsync();
            WaitReadEntered("update handoff");
            var updates = Directory.CreateDirectory(Path.Combine(root, "updates")).FullName;
            var asset = new UpdateAsset("Purge-9.9.9-win-x64-Setup.exe", 1, payload.Length,
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)));
            var installer = Path.Combine(updates, asset.Name);
            File.WriteAllBytes(installer, payload);
            var events = new List<string>();
            using var http = new System.Net.Http.HttpClient();
            var updater = new UpdateCoordinator(new UpdateGitHub(http), updates, "1.0.0", "x64",
                (_, _, _) => events.Add(store.IsDuplicateCheckBusy ? "early" : "start"), () => false);
            updater.TestSetReady(new UpdateInfo("9.9.9", "", "", "", asset), installer);
            AppExitCoordinator.TestExitSink = () => events.Add("exit");
            var restart = UpdatePresentation.RestartAsync(updater);
            await UpdatePresentation.RestartAsync(updater);
            bool updateWaiting = !restart.IsCompleted && updater.State.Stage == UpdateStage.Installing
                && events.Count == 0 && store.TestHasExitingDuplicateTask;
            readGate.Set();
            await Task.WhenAll(updateRead, restart).WaitAsync(TimeSpan.FromSeconds(15));
            check(updateWaiting && events.SequenceEqual(["start", "exit"]),
                "Update starts once after the duplicate worker exits and immediately requests exit");
            AppExitCoordinator.TestReset();

            var cancelled = new UpdateCoordinator(new UpdateGitHub(http), updates, "1.0.0", "x64",
                (_, _, _) => throw new Win32Exception(1223), () => false);
            cancelled.TestSetReady(new UpdateInfo("9.9.9", "", "", "", asset), installer);
            AppExitCoordinator.TestExitSink = () => events.Add("unexpected exit");
            await UpdatePresentation.RestartAsync(cancelled);
            check(cancelled.State is { Stage: UpdateStage.Ready, Error: UpdateError.Install }
                && store.CanStartDuplicateCheck && events.Count == 2 && !AppExitCoordinator.IsShuttingDown,
                "A cancelled installer restores update and duplicate actions without exiting");
            AppExitCoordinator.TestReset();

            // 4. Unified exit waits for the duplicate-thread latch before exiting once.
            RestoreDupFiles();
            ResetLargeFiles();
            ArmReadGate();
            var exitDup = store.StartDuplicateCheckAsync();
            WaitReadEntered("exit");
            int exitCalls = 0;
            AppExitCoordinator.TestExitSink = () => Interlocked.Increment(ref exitCalls);
            var exitTask = AppExitCoordinator.ExitAsync();
            await Task.Delay(200);
            bool exitWaited = !exitTask.IsCompleted && exitCalls == 0
                && store.IsDuplicateCheckBusy && store.DuplicateStatus != DuplicateCheckStatus.Running;
            readGate.Set();
            await exitTask.WaitAsync(TimeSpan.FromSeconds(15));
            for (int i = 0; i < 100 && store.TestHasExitingDuplicateTask; i++) await Task.Delay(10);
            await exitDup.WaitAsync(TimeSpan.FromSeconds(10));
            await AppExitCoordinator.ExitAsync();
            bool exitCompletedOnce = exitCalls == 1 && !store.IsDuplicateCheckBusy && !store.TestHasExitingDuplicateTask;
            check(exitWaited && exitCompletedOnce,
                "The unified exit waits for the duplicate-check latch release before exiting once"
                + (exitWaited && exitCompletedOnce ? "" :
                    $" [taskDone={exitTask.IsCompleted};calls={exitCalls};busy={store.IsDuplicateCheckBusy};exiting={store.TestHasExitingDuplicateTask}]"));

            // 5. Direct window close synchronously waits for a blocked duplicate thread.
            AppExitCoordinator.TestReset();
            RestoreDupFiles();
            ArmReadGate();
            var closeDupTask = store.StartDuplicateCheckAsync();
            WaitReadEntered("window close");
            var releaseLater = Task.Run(async () => { await Task.Delay(250); readGate.Set(); });
            var closeWatch = System.Diagnostics.Stopwatch.StartNew();
            AppExitCoordinator.OnWindowClosed();
            closeWatch.Stop();
            await releaseLater;
            await closeDupTask.WaitAsync(TimeSpan.FromSeconds(10));
            for (int i = 0; i < 100 && store.TestHasExitingDuplicateTask; i++) await Task.Delay(10);
            bool closeWaited = closeWatch.ElapsedMilliseconds >= 200 && !store.IsDuplicateCheckBusy
                && !store.TestHasExitingDuplicateTask;
            check(closeWaited, "Closing the main window waits for the duplicate-check thread to exit before the process can end"
                + (closeWaited ? "" : $" [elapsed={closeWatch.ElapsedMilliseconds};busy={store.IsDuplicateCheckBusy};exiting={store.TestHasExitingDuplicateTask}]"));
            AppExitCoordinator.TestReset();
        }
        catch (Exception ex) { check(false, "Write gate and exit probe threw: " + ex); }
        finally
        {
            try { readRelease?.Set(); } catch { }
            try { readRelease?.Dispose(); } catch { }
            DuplicateCheck.TestChunkRead = null;
            store.TestDuplicateCheckGate = originalGate;
            store.TestBeforeDuplicateThreadStart = originalThreadStart;
            store.TestCloseApps = null;
            store.TestDriveRoots = null;
            store.TestAppCachesScan = originalAppCachesScan;
            store.TestDevGlobalScan = originalDevGlobalScan;
            store.TestDevDeepScan = originalDevDeepScan;
            store.TestLargeFilesScan = originalLargeScan;
            store.TestOneDriveScan = originalOneDriveScan;
            store.TestUninstallScan = originalUninstallScan;
            store.TestOptimizationScan = originalOptimizationScan;
            store.TestEverythingElseScan = originalEverythingScan;
            PurgeStore.TestUninstall = originalUninstall;
            CacheCatalog.TestEntries = originalEntries;
            CarefulRecycleAdapter.TestVolumePolicyProbe = originalVolumePolicy;
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = originalVolumeUsage;
            CarefulRecycleAdapter.TestRecycleOperation = originalVolumeOperation;
            FileDeleter.TestMoveDetailed = originalMove;
            AppExitCoordinator.TestReset();
            store.TestSkipScopeScan = originalSkip;
            await store.CancelBackgroundWorkAndWaitAsync();
            store.Settings.SelectedDrive = originalDrive;
            store.Settings.ExcludedPaths.Clear();
            store.Settings.ExcludedPaths.AddRange(originalExcluded);
            Loc.SetLanguage(originalLanguage);
            store.InvalidateAnalysis();
            await Task.Delay(120);
            store.RefreshDisk();
            store.CacheItems.Clear();
            foreach (var item in originalCaches) store.CacheItems.Add(item);
            store.DevItems.Clear();
            foreach (var item in originalDev) store.DevItems.Add(item);
            store.LargeFileItems.Clear();
            foreach (var item in originalLarge) store.LargeFileItems.Add(item);
            store.OneDriveItems.Clear();
            foreach (var item in originalOneDrive) store.OneDriveItems.Add(item);
            store.InstalledApps.Clear();
            foreach (var item in originalApps) store.InstalledApps.Add(item);
            store.OrphanLeftovers.Clear();
            foreach (var item in originalOrphans) store.OrphanLeftovers.Add(item);
            store.CliTools.Clear();
            foreach (var item in originalCli) store.CliTools.Add(item);
            store.StartupItems.Clear();
            foreach (var item in originalStartup) store.StartupItems.Add(item);
            store.EverythingElseFolders.Clear();
            foreach (var item in originalFolders) store.EverythingElseFolders.Add(item);
            store.TestSetSlotPhase(CleanCategory.AppCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevGlobalCaches, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.DevDeep, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.OneDrive, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.Optimization, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, ScanPhase.NotScanned);
            store.TestSetSlotPhase(CleanCategory.AppCaches, originalPhases[0]);
            store.TestSetSlotPhase(CleanCategory.DevGlobalCaches, originalPhases[1]);
            store.TestSetSlotPhase(CleanCategory.DevDeep, originalPhases[2]);
            store.TestSetSlotPhase(CleanCategory.LargeFiles, originalPhases[3]);
            store.TestSetSlotPhase(CleanCategory.OneDrive, originalPhases[4]);
            store.TestSetSlotPhase(CleanCategory.Uninstaller, originalPhases[5]);
            store.TestSetSlotPhase(CleanCategory.Optimization, originalPhases[6]);
            store.TestSetSlotPhase(CleanCategory.EverythingElse, originalPhases[7]);
            store.LargeCategory = originalCategory;
            store.LargeSearchQuery = originalSearch;
            store.LargeMinBytes = originalMinBytes;
            store.LargeCleanConfirming = false;
            store.LastScan = originalLastScan;
            store.DismissCelebration();
            store.LastCleanOutcome = originalOutcome;
            store.ShowCelebration = originalShow;
            store.History.Entries.Clear();
            store.History.Entries.AddRange(originalHistory);
            AppData.Save("history.json", store.History);
            AppData.Save("settings.json", originalSettings);
            if (store.IsCleaning) { store.IsCleaning = false; store.CleaningLabel = ""; }
            if (store.ActiveClean is not null) store.ActiveClean = null;
            if (store.Mode != originalMode && store.CanSwitchMode)
            {
                try { store.TrySwitchMode(originalMode); } catch { }
            }
            store.RefreshAllFilteredViews();
            store.RefreshAutomaticCleanupEstimate();
            if (staleInstaller is not null)
                try { if (File.Exists(staleInstaller)) File.Delete(staleInstaller); } catch { }
            if (root is not null)
                try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
            await Task.Delay(160);
        }
    }

    private async Task VerifyGpuResultsAsync(Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory("Purge-gpu-fixture-");
        try
        {
            var gpu = Directory.CreateDirectory(Path.Combine(folder.FullName, "gpu"));
            var other = Directory.CreateDirectory(Path.Combine(folder.FullName, "other"));
            string locked = Path.Combine(gpu.FullName, "locked"), good = Path.Combine(gpu.FullName, "good"),
                shellLock = Path.Combine(gpu.FullName, "shell-lock"), code = Path.Combine(gpu.FullName, "code"),
                otherLock = Path.Combine(other.FullName, "locked");
            foreach (var path in new[] { locked, good, shellLock, code, otherLock }) File.WriteAllText(path, "fixture");
            var partial = Directory.CreateDirectory(Path.Combine(gpu.FullName, "partial"));
            File.WriteAllText(Path.Combine(partial.FullName, "child"), "fixture");
            CacheItem Item(string key, string path) => new() { Entry = new() { Key = key, Mode = "contents", Paths = [path] },
                Paths = [path], Bytes = 0, LastModified = DateTime.Now };
            var scope = new PathScope([folder.FullName]);
            var plan = FileDeleter.CreatePlan([Item("gpu-driver-cache", gpu.FullName), Item("chrome", other.FullName)], [], scope);
            var called = new List<string>();
            FileDeleter.TestMoveDetailed = path =>
            {
                called.Add(path);
                if (path == good) { File.Delete(path); return new(0, false, false); }
                if (path == code) return new(0x7C, false, true);
                if (path == partial.FullName) File.Move(Path.Combine(partial.FullName, "child"), Path.Combine(folder.FullName, "partially-moved"));
                return new(0x20, false, true);
            };
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var run = new CleanProgress(0);
                var result = FileDeleter.ExecutePlan(plan, scope, run);
                check(!called.Contains(locked) && File.Exists(locked) && result.MovedCount == 1
                    && result.SkippedCount == 1 && result.FailedCount == 4 && run.Snapshot.Processed == 6,
                    "Confirmed GPU sharing is skipped before move and processing continues");
                check(result.Failures.Single(f => f.Path == locked).Kind.ToString() == "SharingSkipped"
                    && result.Failures.Single(f => f.Path == shellLock).Kind == CleanFailureKind.Sharing
                    && result.Failures.Single(f => f.Path == code).Kind == CleanFailureKind.MoveError
                    && result.Failures.Single(f => f.Path == otherLock).Kind == CleanFailureKind.Sharing
                    && result.Failures.Single(f => f.Path == partial.FullName) is { Kind: CleanFailureKind.Sharing, MayBePartial: true }
                    && File.Exists(Path.Combine(folder.FullName, "partially-moved")),
                    "Only preflight-confirmed GPU files become skips; Shell errors and possible partial directories stay failures");
            }
            File.WriteAllText(Path.Combine(partial.FullName, "child"), "fixture");
            File.Delete(Path.Combine(folder.FullName, "partially-moved"));
            File.WriteAllText(good, "fixture");
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var unattended = await FileDeleter.CleanAsync([Item("gpu-driver-cache", gpu.FullName)], scope: scope);
                check(unattended.Failures.Any(f => f.Path == locked && f.Kind.ToString() == "SharingSkipped")
                    && unattended.MovedCount == 1, "Scheduled cache branch applies the same GPU skip and continues");
            }
            var shader = Directory.CreateDirectory(Path.Combine(folder.FullName, "shader"));
            string replaced = Path.Combine(shader.FullName, "replaced"), aborted = Path.Combine(shader.FullName, "aborted"),
                lockError = Path.Combine(shader.FullName, "lock-error"), access = Path.Combine(shader.FullName, "access"),
                shaderLocked = Path.Combine(shader.FullName, "held");
            foreach (var path in new[] { replaced, aborted, lockError, access, shaderLocked }) File.WriteAllText(path, "fixture");
            var shaderPlan = FileDeleter.CreatePlan([Item("directx-shader-cache", shader.FullName)], [], scope);
            FileDeleter.TestMoveDetailed = path =>
            {
                if (path == replaced)
                {
                    File.Move(path, Path.Combine(folder.FullName, "original"));
                    File.WriteAllText(path, "replacement");
                    return new(0x20, false, true);
                }
                if (path == aborted) return new(0x20, true, true);
                if (path == lockError) return new(0x21, false, true);
                return new(5, false, true);
            };
            CleanOutcome uncertain;
            using (new FileStream(shaderLocked, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                uncertain = FileDeleter.ExecutePlan(shaderPlan, scope, new CleanProgress(0));
            check(uncertain.SkippedCount == 1 && uncertain.FailedCount == 4
                && uncertain.Failures.Single(f => f.Path == shaderLocked).Kind == CleanFailureKind.SharingSkipped
                && uncertain.Failures.Single(f => f.Path == lockError).Kind == CleanFailureKind.Sharing
                && uncertain.Failures.Single(f => f.Path == replaced).Kind == CleanFailureKind.Sharing
                && uncertain.Failures.Single(f => f.Path == aborted) is { Kind: CleanFailureKind.Sharing, MayBePartial: true }
                && uncertain.Failures.Single(f => f.Path == access).Kind == CleanFailureKind.MoveError,
                "Shader Shell errors, replacement, cancellation and access errors stay failures when prior movement is uncertain");
        }
        finally { FileDeleter.TestMoveDetailed = null; folder.Delete(true); }
    }

    private async Task VerifyEmptyingAsync(PurgeStore store, Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory("Purge-empty-probe-");
        var originalSettings = AppData.Load<AppSettings>("settings.json");
        CleanOutcome? priorOutcome = store.LastCleanOutcome;
        try
        {
            FileDeleter.TestMove = path => { File.Delete(path); return null; };
            async Task<CleanOutcome?> CleanFixture(string name)
            {
                string path = Path.Combine(folder.FullName, name);
                File.WriteAllText(path, "fixture");
                return await store.CleanFixtureAsync(path);
            }

            var legacyNode = System.Text.Json.Nodes.JsonNode.Parse(
                System.Text.Json.JsonSerializer.Serialize(originalSettings))!.AsObject();
            legacyNode["EmptyRecycleBinAfterCleaning"] = true;
            File.WriteAllText(Path.Combine(AppData.Folder, "settings.json"), legacyNode.ToJsonString());
            var loadedLegacy = AppData.Load<AppSettings>("settings.json");
            RecycleBin.TestEmptyAsync = _ => throw new InvalidOperationException("Auto-empty is retired");
            check(loadedLegacy is not null && typeof(AppSettings).GetProperty("EmptyRecycleBinAfterCleaning") is null,
                "Legacy settings with auto-empty true load while the retired property stays absent");
            var legacyOutcome = await CleanFixture("legacy-true");
            var disposition = (TextBlock)CelebrationControl.FindName("TxtDisposition");
            check(legacyOutcome is { MovedCount: 1, Action: CleanAction.RecycleBin, RecycleBinEmptyRequested: false,
                    RecycleBinEmptied: false } && legacyOutcome.MovedEstimatedBytes == legacyOutcome.FreedBytes
                && store.ShowCelebration && legacyOutcome.Volumes is not null
                && disposition.Text.Contains("已移入回收站 1 项") && disposition.Text.Contains("估算大小"),
                "Legacy auto-empty config true never empties the Recycle Bin and reports split movement");
            store.DismissCelebration();

            var roots = new[] { Path.GetPathRoot(folder.FullName)! };
            IReadOnlyList<string>? capturedRoots = null;
            var directPending = new TaskCompletionSource<TrashActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            RecycleBin.TestEmptyAsync = requestedRoots => { capturedRoots = requestedRoots; return directPending.Task; };
            var stamps = RecycleBin.CaptureVolumeStamps(roots);
            var rejected = await store.ActOnTrashAsync(false, roots, null);
            var noOp = await store.ActOnTrashAsync(false, [], stamps);
            var extra = await store.ActOnTrashAsync(false, roots, [.. stamps, .. stamps]);
            check(rejected is { Requested: 0, Failures.Count: > 0 } && extra is { Requested: 0, Failures.Count: > 0 }
                && noOp is null && capturedRoots is null && !store.IsCleaning && store.ActiveClean is null,
                "Missing and mismatched confirmations are rejected and explicit empty roots do nothing");
            var first = new RecycleBinVolumeStamp(@"E:\", "one", 1, "");
            var second = new RecycleBinVolumeStamp(@"D:\", "two", 2, "");
            var executed = new List<string>();
            bool secondQueried = false;
            var swap = RecycleBin.EmptyCore([first.RootPath, second.RootPath],
                path => { secondQueried = path == second.RootPath; return executed.Contains(path) ? 0 : 1; },
                path => { executed.Add(path); return 0; }, [first, second],
                path => path == first.RootPath ? first : secondQueried ? second with { SerialNumber = 3 } : second);
            check(swap.Requested == 1 && swap.Failures.Count == 1 && executed.SequenceEqual([first.RootPath]),
                "Drive replacement during the second bin query preserves only the first empty");
            var direct = store.ActOnTrashAsync(false, roots, stamps);
            await Task.Delay(400);
            check(!direct.IsCompleted && CleanupProgress.IsEmptyingVisible(), "Standalone manual empty uses the same visible busy state");
            directPending.SetResult(new TrashActionResult(0, []));
            await direct;
            check(store.TrashActionMessage == "此范围的回收站内没有可清空的项目。" && store.ActiveClean is null
                && capturedRoots is not null && capturedRoots.SequenceEqual(roots),
                "Standalone manual empty preserves the no-items result, explicit roots and clears progress");

            RecycleBin.TestEmptyAsync = requestedRoots =>
            {
                capturedRoots = requestedRoots;
                return Task.FromResult(new TrashActionResult(1, []));
            };
            var directSuccess = await store.ActOnTrashAsync(false, roots, stamps);
            check(directSuccess?.Requested == 1 && store.TrashActionMessage == "此范围的回收站已清空。"
                && capturedRoots is not null && capturedRoots.SequenceEqual(roots),
                "Fast standalone manual success reports the actual result and routes explicit roots");

            RecycleBin.TestEmptyAsync = _ => Task.FromResult(new TrashActionResult(0, ["fixture failure"]));
            var directFailure = await store.ActOnTrashAsync(false, roots, stamps);
            check(directFailure?.Failures.Count == 1 && store.TrashActionMessage.Contains("已清空 0 个卷"), "Standalone manual failure remains visible");
        }
        finally
        {
            FileDeleter.TestMove = null;
            RecycleBin.TestEmptyAsync = null;
            store.DismissCelebration();
            store.LastCleanOutcome = priorOutcome;
            AppData.Save("settings.json", originalSettings);
            foreach (var file in folder.GetFiles()) file.Delete();
            folder.Delete();
        }
    }

    private static int ModeSwitchedHandlerCount(PurgeStore store) =>
        (typeof(PurgeStore).GetField(nameof(PurgeStore.ModeSwitched), BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(store) as Delegate)?.GetInvocationList().Length ?? 0;

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private async Task VerifyTrayTrashConfirmationAsync(PurgeStore store, Action<bool, string> check)
    {
        const uint WM_COMMAND = 0x0111;
        const int CMD_TRASH = 1004;
        var priorEmpty = RecycleBin.TestEmptyAsync;
        var priorProbe = RecycleBin.TestVolumeProbe;
        var priorLanguage = Loc.CurrentLanguage;
        bool emptyCalled = false;
        var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ContentDialog? FindDialog(Func<ContentDialog, bool>? predicate = null) =>
            VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
                .Select(popup => FindProbeDescendant<ContentDialog>(popup.Child))
                .FirstOrDefault(dialog => dialog is not null && (predicate is null || predicate(dialog)));
        int OpenDialogCount() => VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot)
            .Count(popup => FindProbeDescendant<ContentDialog>(popup.Child) is not null);
        async Task<ContentDialog?> WaitDialog(Func<ContentDialog, bool>? predicate = null)
        {
            for (int i = 0; i < 80; i++)
            {
                var found = FindDialog(predicate);
                if (found is not null) return found;
                await Task.Delay(50);
            }
            return null;
        }
        try
        {
            Loc.SetLanguage("zh");
            var jumpTerm = Loc.T("Vider définitivement", "Permanently empty");
            RecycleBin.TestEmptyAsync = _ =>
            {
                emptyCalled = true;
                return Task.FromResult(new TrashActionResult(1, []));
            };
            var probe = new VolumeSpaceProbe(@"\\?\Volume{fixture-first}\", 101, 1000);
            RecycleBin.TestVolumeProbe = _ => probe;

            // A tray click restores a hidden window and shows the shared,
            // cancellation-first confirmation; a duplicate click brings the
            // window forward and reuses the single open dialog.
            AppWindow.Hide();
            await Task.Delay(150);
            PostMessage(hWnd, WM_COMMAND, (IntPtr)CMD_TRASH, IntPtr.Zero);
            var confirmation = await WaitDialog();
            bool restored = AppWindow.IsVisible && confirmation is not null;
            PostMessage(hWnd, WM_COMMAND, (IntPtr)CMD_TRASH, IntPtr.Zero);
            await Task.Delay(250);
            bool sharedConfirmation = confirmation is { DefaultButton: ContentDialogButton.Close }
                && Equals(confirmation.CloseButtonText, Loc.T("Annuler", "Cancel"))
                && Equals(confirmation.PrimaryButtonText, jumpTerm)
                && !emptyCalled && OpenDialogCount() == 1;
            check(restored && sharedConfirmation,
                "Tray Empty Recycle Bin restores the window, shows one confirmation and ignores duplicate clicks without emptying");
            confirmation?.Hide();
            await Task.Delay(250);
            check(!emptyCalled, "Cancelling the tray Recycle Bin confirmation never empties");

            // Same drive letter swapped while the confirmation dialog is open:
            // the snapshot was frozen when the dialog opened, so confirming must
            // re-verify the volume identity and abort.
            emptyCalled = false;
            probe = new VolumeSpaceProbe(@"\\?\Volume{fixture-first}\", 101, 1000);
            PostMessage(hWnd, WM_COMMAND, (IntPtr)CMD_TRASH, IntPtr.Zero);
            confirmation = await WaitDialog();
            probe = new VolumeSpaceProbe(@"\\?\Volume{fixture-second}\", 202, 2000);
            var (swappedInvoked, swappedDetail) = confirmation is not null
                ? await InvokeDialogButtonAsync(confirmation, jumpTerm) : (false, "no confirmation");
            var resultDialog = await WaitDialog(dialog => Equals(dialog.CloseButtonText, "OK"));
            bool swappedAborted = !emptyCalled && swappedInvoked
                && resultDialog?.Content is TextBlock { Text: string swappedText } && swappedText.Contains("确认后发生变化");
            check(swappedAborted,
                "A same-drive-letter volume swap during confirmation aborts the empty and reports it" +
                (swappedAborted ? "" : $" [invoked={swappedInvoked};detail={swappedDetail};empty={emptyCalled};result={(resultDialog?.Content as TextBlock)?.Text ?? "null"}]"));
            resultDialog?.Hide();
            await Task.Delay(250);

            // Volume disappeared while the confirmation dialog is open.
            emptyCalled = false;
            probe = new VolumeSpaceProbe(@"\\?\Volume{fixture-first}\", 101, 1000);
            PostMessage(hWnd, WM_COMMAND, (IntPtr)CMD_TRASH, IntPtr.Zero);
            confirmation = await WaitDialog();
            probe = default;
            var (missingInvoked, missingDetail) = confirmation is not null
                ? await InvokeDialogButtonAsync(confirmation, jumpTerm) : (false, "no confirmation");
            resultDialog = await WaitDialog(dialog => Equals(dialog.CloseButtonText, "OK") && !ReferenceEquals(dialog, resultDialog));
            bool missingAborted = !emptyCalled && missingInvoked
                && resultDialog?.Content is TextBlock { Text: string missingText } && missingText.Contains("确认后发生变化");
            check(missingAborted,
                "A volume that disappears during confirmation aborts the empty and reports it" +
                (missingAborted ? "" : $" [invoked={missingInvoked};detail={missingDetail};empty={emptyCalled};result={(resultDialog?.Content as TextBlock)?.Text ?? "null"}]"));
            resultDialog?.Hide();
            await Task.Delay(250);

            // Another ContentDialog already occupies the XamlRoot: the tray
            // confirmation must neither throw nor bypass confirmation.
            emptyCalled = false;
            var blocker = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot, Title = "Fixture dialog",
                Content = new TextBlock { Text = "Occupied" }, CloseButtonText = "OK",
            };
            var blockerTask = blocker.ShowAsync().AsTask();
            await Task.Delay(250);
            PostMessage(hWnd, WM_COMMAND, (IntPtr)CMD_TRASH, IntPtr.Zero);
            await Task.Delay(400);
            bool conflictHandled = !emptyCalled && !blockerTask.IsCompleted && OpenDialogCount() == 1;
            blocker.Hide();
            await blockerTask;
            await Task.Delay(200);
            check(conflictHandled,
                "A tray confirmation neither throws nor bypasses confirmation while another dialog is open" +
                (conflictHandled ? "" : $" [empty={emptyCalled};blocker={blockerTask.Status};dialogs={OpenDialogCount()}]"));
        }
        finally
        {
            FindDialog()?.Hide();
            RecycleBin.TestEmptyAsync = priorEmpty;
            RecycleBin.TestVolumeProbe = priorProbe;
            Loc.SetLanguage(priorLanguage);
        }
    }

    private static async Task<(bool Invoked, string Detail)> InvokeDialogButtonAsync(ContentDialog dialog, string label)
    {
        for (int i = 0; i < 40; i++)
        {
            var buttons = ButtonsInOpenPopups(dialog.XamlRoot).ToList();
            var button = buttons.FirstOrDefault(candidate => candidate.Name == "PrimaryButton")
                ?? buttons.FirstOrDefault(candidate => Equals(candidate.Content, label)
                    || Equals(candidate.Content?.ToString(), label));
            if (button is not null)
            {
                var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(button);
                if (peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)
                    is Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider invoke)
                {
                    invoke.Invoke();
                    return (true, $"{button.Name}:{button.Content}");
                }
            }
            await Task.Delay(50);
        }
        return (false, string.Join("|", ButtonsInOpenPopups(dialog.XamlRoot).Select(candidate => $"{candidate.Name}:{candidate.Content}")));
    }

    private static IEnumerable<Button> ButtonsInOpenPopups(XamlRoot? root)
    {
        if (root is null) yield break;
        static IEnumerable<Button> Walk(DependencyObject? parent)
        {
            if (parent is null) yield break;
            if (parent is Button button) yield return button;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                foreach (var child in Walk(VisualTreeHelper.GetChild(parent, i))) yield return child;
        }
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
            foreach (var button in Walk(popup.Child)) yield return button;
    }

    private async Task VerifyRefreshDiskLiveSpaceAsync(PurgeStore store, Action<bool, string> check)
    {
        var priorHistory = store.History.Entries.ToList();
        var priorOutcome = store.LastCleanOutcome;
        var priorCelebration = store.ShowCelebration;
        try
        {
            await Task.Delay(50);
            var drive = DriveInfo.GetDrives().FirstOrDefault(candidate => candidate.IsReady
                && candidate.DriveType is DriveType.Fixed or DriveType.Removable);
            if (drive is null)
            {
                check(false, "A ready drive is available for the live disk refresh probe");
                return;
            }
            var root = drive.RootDirectory.FullName;
            const long staleFree = 900_000_000_000_000L;
            var stale = new VolumeSpaceDelta(root, @"\\?\Volume{stale-probe}\", 987_654_321, 1, staleFree);
            store.RecordOutcome(new CleanOutcome(0, 0, [], [], Action: CleanAction.RecycleBin, Volumes: [stale]), "manual");
            var refreshed = store.Drives.FirstOrDefault(item => item.Key.Equals(root, StringComparison.OrdinalIgnoreCase));
            long live = new DriveInfo(root).AvailableFreeSpace;
            check(refreshed is not null && refreshed.FreeBytes != staleFree
                && Math.Abs(refreshed.FreeBytes - live) < 512L * 1024 * 1024,
                "Post-clean disk refresh keeps live free space instead of a stale same-drive sample");
            const long replacedFree = 123_456_789_012L;
            var replaced = new VolumeSpaceDelta(root, @"\\?\Volume{new-volume}\", 123_456_789, 1, replacedFree);
            store.RecordOutcome(new CleanOutcome(0, 0, [], [], Action: CleanAction.RecycleBin, Volumes: [replaced]), "manual");
            refreshed = store.Drives.FirstOrDefault(item => item.Key.Equals(root, StringComparison.OrdinalIgnoreCase));
            live = new DriveInfo(root).AvailableFreeSpace;
            check(refreshed is not null && refreshed.FreeBytes != replacedFree
                && Math.Abs(refreshed.FreeBytes - live) < 512L * 1024 * 1024,
                "A reused drive letter with a new volume identity keeps live free space");
        }
        finally
        {
            store.History.Entries.Clear();
            store.History.Entries.AddRange(priorHistory);
            AppData.Save("history.json", store.History);
            store.LastCleanOutcome = priorOutcome;
            store.ShowCelebration = priorCelebration;
            store.RefreshDisk();
        }
    }

    private async Task VerifyPostCleanReentrancyAsync(PurgeStore store, Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("Purge-reentrancy-");
        var fixture = Path.Combine(root.FullName, "fixture.txt");
        var originalOutcome = store.LastCleanOutcome;
        var originalCelebration = store.ShowCelebration;
        var originalHistory = store.History.Entries.ToList();
        var originalMode = store.Mode;
        var originalRevision = store.ModeRevision;
        int attempts = 0, rejected = 0, phaseAttempts = 0, phaseRejected = 0;
        bool gapAttempted = false;
        CleanProgress? attachedRun = null;
        void AttachRun(CleanProgress run)
        {
            if (ReferenceEquals(run, attachedRun)) return;
            attachedRun = run;
            run.PhaseChanged += () =>
            {
                if (run.Snapshot.Stage != CleanStage.Refreshing) return;
                phaseAttempts++;
                if (!store.TrySwitchMode(CleanupMode.Safe)) phaseRejected++;
            };
        }
        void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (store.ActiveClean is not { } active) return;
            AttachRun(active);
            if (e.PropertyName == nameof(PurgeStore.IsCleaning) && !store.IsCleaning) gapAttempted = true;
            attempts++;
            if (!store.TrySwitchMode(CleanupMode.Safe)) rejected++;
        }
        try
        {
            Loc.SetLanguage("zh");
            File.WriteAllText(fixture, "fixture");
            for (int i = 0; i < 100 && (store.IsScanning || store.IsCleaning || store.ActiveClean is not null); i++)
                await Task.Delay(25);
            FileDeleter.TestMoveDetailed = path =>
            {
                if (string.Equals(path, fixture, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
                return new(0, false, false);
            };
            store.PropertyChanged += OnPropertyChanged;
            var outcome = await store.CleanFixtureAsync(fixture);
            store.PropertyChanged -= OnPropertyChanged;
            bool cleanOk = outcome is { MovedCount: 1 } && !File.Exists(fixture);
            bool callbacksBlocked = attempts > 0 && rejected == attempts && gapAttempted
                && phaseAttempts > 0 && phaseRejected == phaseAttempts
                && store.Mode == originalMode && store.ModeRevision == originalRevision
                && store.ActiveClean is null && !store.IsCleaning;
            check(cleanOk && callbacksBlocked,
                "Synchronous property and progress listeners cannot switch modes during cleaning handoff or refresh"
                + (cleanOk && callbacksBlocked ? "" :
                    $" [outcome={(outcome is null ? "null" : $"{outcome.MovedCount}/{outcome.FreedBytes}")};attempts={attempts};rejected={rejected};gap={gapAttempted};phase={phaseAttempts}/{phaseRejected};mode={store.Mode};rev={store.ModeRevision}/{originalRevision};active={store.ActiveClean is not null};cleaning={store.IsCleaning};scanning={store.IsScanning}]"));
        }
        finally
        {
            store.PropertyChanged -= OnPropertyChanged;
            FileDeleter.TestMoveDetailed = null;
            store.DismissCelebration();
            store.LastCleanOutcome = originalOutcome;
            store.ShowCelebration = originalCelebration;
            store.History.Entries.Clear();
            store.History.Entries.AddRange(originalHistory);
            AppData.Save("history.json", store.History);
            if (store.ActiveClean is not null) store.ActiveClean = null;
            if (store.IsCleaning) { store.IsCleaning = false; store.CleaningLabel = ""; }
            if (store.Mode != originalMode)
            {
                try { store.TrySwitchMode(originalMode); } catch { }
            }
            if (Directory.Exists(root.FullName)) root.Delete(true);
        }
    }
}
}

namespace PurgeWin.ViewModels
{
public sealed partial class PurgeStore
{
    internal Task<CleanOutcome?> CleanFixtureAsync(string path) => RunCleanAsync([], [("Fixture", path)], "manual");
    internal Task<CleanOutcome?> CleanMixedFixtureAsync(CacheItem cache, string moved, string failed) =>
        RunCleanAsync([cache], [("Moved", moved), ("Failed", failed)], "manual");
}
}

namespace PurgeWin.Controls
{
public sealed partial class CleanProgressFlyout
{
    internal bool IsEmptyingVisible() => Visibility == Visibility.Visible && ProgressHint.Text == "正在清空回收站"
        && EmptyIndicator.Visibility == Visibility.Visible && ProgressCount.Visibility == Visibility.Collapsed;

    internal async Task VerifyProgressAsync(PurgeStore store, FrameworkElement page, Action<bool, string> check)
    {
        double pageHeight = page.ActualHeight;
        int entrances = 0, hintFades = 0;
        _entrance.Completed += (_, _) => entrances++;
        _hintFade.Completed += (_, _) => hintFades++;
        int expectedAnimations = _motionSettings.AnimationsEnabled ? 1 : 0;

        var waiting = new CleanProgress(0);
        waiting.SetStage(CleanStage.WaitingForApps);
        store.ActiveClean = waiting;
        check(ProgressBar.IsIndeterminate && ProgressCount.Visibility == Visibility.Collapsed, "Waiting for apps");
        await Task.Delay(450);
        var offset = TransformToVisual(page).TransformPoint(new Windows.Foundation.Point());
        check(page.ActualHeight == pageHeight && ActualHeight > 0
            && Math.Abs(pageHeight - offset.Y - ActualHeight - Margin.Bottom) < 1
            && !IsHitTestVisible, "Floats over the viewport bottom without resizing the page or blocking input");
        check(entrances == expectedAnimations && hintFades == 0, "Panel enters once and respects the system motion setting");

        var preparing = new CleanProgress(0);
        store.ActiveClean = preparing;
        check(ProgressBar.IsIndeterminate && ProgressCount.Visibility == Visibility.Collapsed
            && ProgressHint.Text == "正在盘点清理目标", "Inventory has an explicit busy state");
        await Task.Delay(200);
        hintFades = 0;

        var run = new CleanProgress(2);
        using var items = run.Track(new[] { "浏览器缓存", "浏览器缓存" }, name => name).GetEnumerator();
        items.MoveNext();
        store.ActiveClean = null;
        store.ActiveClean = run;
        check(ProgressHint.Text == "正在清理浏览器缓存" && ProgressCount.Text == "已处理 0/2 项（0%）", "Initial hint and count");
        await Task.Delay(450);
        check(entrances == expectedAnimations && hintFades == expectedAnimations, "Handoff changes the hint without replaying the panel entrance");

        items.MoveNext();
        foreach (var tab in new[] { AppTab.Overview, AppTab.AppCaches, AppTab.DevTools, AppTab.LargeFiles })
        {
            store.SelectedTab = tab;
            RefreshProgress();
            check(Visibility == Visibility.Visible && ProgressBar.Value == 1
                && ProgressCount.Text == "已处理 1/2 项（50%）", "Shared progress on " + tab);
        }
        await Task.Delay(450);
        check(entrances == expectedAnimations && hintFades == expectedAnimations, "Count and navigation do not replay either animation");
        run.SetStage(CleanStage.Measuring);
        await Task.Delay(650);
        check(ProgressHint.Text == "正在统计浏览器缓存的大小" && hintFades == 2 * expectedAnimations,
            "Changed hint fades in exactly once");
        run.SetStage(CleanStage.Recycling);
        RefreshProgress();
        check(ProgressHint.Text == "正在移入回收站：浏览器缓存" && !ProgressBar.IsIndeterminate
            && ProgressBar.Value == 1, "Shell stage keeps the settled count without guessing within the target");
        run.SetStage(CleanStage.Deleting);
        RefreshProgress();
        check(ProgressHint.Text == "正在永久删除：浏览器缓存" && !ProgressBar.IsIndeterminate
            && ProgressBar.Value == 1, "Reserved permanent deletion stage keeps the settled count");
        items.MoveNext();
        RefreshProgress();
        check(ProgressBar.Value == 2, "Last item settled");
        foreach (var phase in new[] { CleanStage.EmptyingBin, CleanStage.Refreshing })
        {
            run.SetStage(phase);
            RefreshProgress();
            check(ProgressBar.IsIndeterminate && ProgressCount.Visibility == Visibility.Collapsed, phase.ToString());
        }
        run.SetStage(CleanStage.EmptyingBin);
        check(IsEmptyingVisible(), "Emptying stage updates immediately without waiting for the sampling timer");
        MotionOverride = true;
        check(IsEmptyingVisible() && EmptySpinner.IsActive && EmptySpinner.Visibility == Visibility.Visible,
            "Motion enabled keeps the emptying indicator active");
        MotionOverride = false;
        check(IsEmptyingVisible() && !EmptySpinner.IsActive && EmptyIcon.Visibility == Visibility.Visible,
            "Motion disabled leaves a visible static emptying status");
        foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
        {
            RequestedTheme = theme;
            MotionOverride = true;
            await Task.Delay(250);
            var background = ((SolidColorBrush)ProgressCard.Background).Color;
            var text = ((SolidColorBrush)ProgressHint.Foreground).Color;
            var icon = ((SolidColorBrush)EmptyIcon.Foreground).Color;
            var ring = ((SolidColorBrush)EmptySpinner.Foreground).Color;
            check(Contrast(text, background) >= 4.5 && Contrast(icon, background) >= 3 && Contrast(ring, background) >= 3,
                $"{theme} emptying text, icon and ring contrast against the card");
            string firstFrame = Path.Combine(AppData.Folder, $"emptying-{theme}.png");
            string secondFrame = Path.Combine(AppData.Folder, $"emptying-{theme}-next.png");
            await CaptureCardAsync(firstFrame);
            await Task.Delay(350);
            await CaptureCardAsync(secondFrame);
            if (_motionSettings.AnimationsEnabled)
                check(!File.ReadAllBytes(firstFrame).SequenceEqual(File.ReadAllBytes(secondFrame)),
                    $"{theme} emptying indicator visibly changes while the operation is pending");
        }
        MotionOverride = false;
        RequestedTheme = ElementTheme.Default;
        Loc.SetLanguage("en"); RefreshProgress();
        check(ProgressHint.Text == "Emptying Recycle Bin", "Emptying hint is localized in English");
        Loc.SetLanguage("fr"); RefreshProgress();
        check(ProgressHint.Text == "Vidage de la Corbeille", "Emptying hint is localized in French");
        Loc.SetLanguage("zh"); RefreshProgress();
        MotionOverride = null;
        store.ActiveClean = null;
        await Task.Delay(100);
        check(Visibility == Visibility.Collapsed && !_refreshTimer.IsEnabled, "Progress cleared");

        store.ActiveClean = new CleanProgress(1);
        await Task.Delay(450);
        check(entrances == 2 * expectedAnimations, "A separate cleanup can enter again");
        store.ActiveClean = null;
    }

    private static double Contrast(Windows.UI.Color a, Windows.UI.Color b)
    {
        static double Luminance(Windows.UI.Color c)
        {
            static double Linear(byte value)
            {
                double channel = value / 255.0;
                return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        }
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private async Task CaptureCardAsync(string path)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(ProgressCard);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var randomAccess = stream.AsRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, randomAccess);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
    }
}
}
#endif
