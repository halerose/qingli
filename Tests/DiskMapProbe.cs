#if PURGE_UX_TEST
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;
using Windows.Graphics.Imaging;

namespace PurgeWin.Views;

public sealed partial class MainWindow
{
    private async Task RunDiskMapProbeAsync()
    {
        const long total = 274_878_951_424;
        const long used = 251_317_000_000;
        const long found = 6_317_000_000;
        const string documents = "示例资料";
        const string projects = "项目文档";
        const string small = "小块示例的完整文件夹名";
        const string hiddenTile = "极小文件夹的完整名称";
        const string empty = "空文件夹示例";
        var results = new Dictionary<string, bool>();
        var clicks = new List<string>();
        string dataRoot = AppData.Folder;
        string stage = "fixture";
        try
        {
            var store = PurgeStore.Shared;
            string root = store.ActiveDriveRoots.Single();
            if (!File.Exists(Path.Combine(root, ".purge-disk-map-fixture")))
                throw new InvalidOperationException("A dedicated test drive is required.");

            string projectsPath = Directory.CreateDirectory(Path.Combine(root, documents, projects)).FullName;
            using (var file = File.Create(Path.Combine(projectsPath, "样例.txt"))) file.SetLength(75_000_000);
            string groupingPath = Directory.CreateDirectory(Path.Combine(projectsPath, "归组样本")).FullName;
            using (var file = File.Create(Path.Combine(groupingPath, "小甲.bin"))) file.SetLength(40_000);
            using (var file = File.Create(Path.Combine(groupingPath, "小乙.bin"))) file.SetLength(60_000);
            using (var file = File.Create(Path.Combine(groupingPath, "可单独显示.bin"))) file.SetLength(100_000_000);
            string childPath = Directory.CreateDirectory(Path.Combine(groupingPath, "子目录")).FullName;
            using (var file = File.Create(Path.Combine(childPath, "空文件.bin"))) file.SetLength(0);
            using (var file = File.Create(Path.Combine(childPath, "大文件.bin"))) file.SetLength(200_000_000);
            string[] deepNames = ["Controlled_long_folder_alpha_123", "Controlled_long_folder_bravo_456",
                "Controlled_long_folder_charlie_789", "Controlled_long_folder_delta_012"];
            string deepPath = projectsPath;
            foreach (string name in deepNames)
            {
                deepPath = Directory.CreateDirectory(Path.Combine(deepPath, name)).FullName;
                using var marker = File.Create(Path.Combine(deepPath, "fixture-data.bin"));
                marker.SetLength(40_000_000);
            }
            using (var file = File.Create(Path.Combine(deepPath, "last-item.txt"))) file.SetLength(10_000_000);
            foreach (var name in new[] { "照片与视频", "系统示例", small, hiddenTile, empty })
                Directory.CreateDirectory(Path.Combine(root, name));

            ThemeBrushes.ApplyAppearance("dark", this);
            AppWindow.Resize(new(1040, 910));
            Loc.SetLanguage("zh");
            store.DiskTotal = total;
            store.DiskFree = total - used;
            store.EverythingElseFolders.Add(Folder(documents, EverythingElseBucket.ManagedInApps, 4_200_000_000, partial: true));
            store.EverythingElseFolders.Add(Folder("照片与视频", EverythingElseBucket.YourFiles, 1_400_000_000));
            store.EverythingElseFolders.Add(Folder("系统示例", EverythingElseBucket.ManagedByWindows, 616_999_999, partial: true));
            store.EverythingElseFolders.Add(Folder(small, EverythingElseBucket.ManagedByWindows, 100_000_000));
            store.EverythingElseFolders.Add(Folder(hiddenTile, EverythingElseBucket.ManagedByWindows, 1));
            store.EverythingElseFolders.Add(Folder(empty, EverythingElseBucket.YourFiles, 0));

            stage = "settings without the old size cap";
            await Task.Delay(200);
            Click(NavSettings, TxtNavSettings.Text);
            await WaitForAsync(() => DetailHost.Children.OfType<SettingsView>().Any());
            var settings = DetailHost.Children.OfType<SettingsView>().Single();
            results["Settings no longer exposes a map grouping size cap"] = settings.FindName("SmallFileThreshold") is null;

            stage = "overview entry";
            Click(NavOverview, TxtNavOverview.Text);
            await Task.Delay(150);
            var overview = DetailHost.Children.OfType<OverviewView>().Single();
            var growthButton = (Button)overview.FindName("BtnDiskGrowth");
            var cancelGrowth = (Button)overview.FindName("BtnCancelDiskGrowth");
            var growthRows = (StackPanel)overview.FindName("DiskGrowthRows");
            var growthStatus = (TextBlock)overview.FindName("DiskGrowthStatusText");
            growthButton.StartBringIntoView();
            await Task.Delay(150);
            var sampleGrowth = new DiskGrowthResult(DiskGrowthStatus.Compared, DateTimeOffset.Now,
                DateTimeOffset.Now.AddDays(-1), 1, 0, [new FolderGrowth("示例资料", 1234)]);
            overview.GrowthScanOverride = _ => Task.FromResult(sampleGrowth);
            Click(growthButton, "扫描目录");
            await WaitForAsync(() => growthRows.Visibility == Visibility.Visible && growthRows.Children.Count == 1);
            overview.GrowthScanOverride = _ => Task.FromResult(sampleGrowth with { PreviousAt = null });
            Click(growthButton, "扫描目录");
            results["Mixed reference times are explained in Simplified Chinese"] =
                growthStatus.Text.Contains("各目录的基线时间可能不同");
            overview.GrowthScanOverride = async token => { await Task.Delay(10000, token); return sampleGrowth; };
            Click(growthButton, "扫描目录");
            cancelGrowth.StartBringIntoView();
            await Task.Delay(150);
            Click(cancelGrowth, "取消");
            await WaitForAsync(() => growthStatus.Text.Contains("扫描已取消"));
            results["Cancellation after growth hides the previous growth rows"] =
                growthRows.Visibility == Visibility.Collapsed && growthRows.Children.Count == 0;
            overview.GrowthScanOverride = _ => Task.FromResult(sampleGrowth);
            Click(growthButton, "扫描目录");
            await WaitForAsync(() => growthRows.Visibility == Visibility.Visible && growthRows.Children.Count == 1);
            overview.GrowthScanOverride = _ => Task.FromException<DiskGrowthResult>(new IOException("Fixture failure"));
            Click(growthButton, "扫描目录");
            await WaitForAsync(() => growthStatus.Text.Contains("扫描或保存失败"));
            results["Failure after growth hides the previous growth rows"] =
                growthRows.Visibility == Visibility.Collapsed && growthRows.Children.Count == 0;
            overview.GrowthScanOverride = null;
            results["Overview does not provide a duplicate disk-map entry"] =
                overview.FindName("TxtEverythingTitle") is null;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-00-overview.png"));
            Click(NavDiskMap, TxtNavDiskMap.Text);
            await WaitForAsync(() => DetailHost.Children.OfType<EverythingElseView>().Any());

            var view = DetailHost.Children.OfType<EverythingElseView>().Single();
            T Control<T>(string name) where T : FrameworkElement => (T)view.FindName(name);
            string Text(string name) => Control<TextBlock>(name).Text;
            var canvas = Control<Canvas>("TreemapCanvas");
            var coverage = Control<StackPanel>("RootCoverage");
            var categories = Control<ComboBox>("BucketPicker");
            var search = Control<TextBox>("FolderSearch");
            bool SearchAndCategoryShareRow()
            {
                var searchPosition = search.TransformToVisual(view).TransformPoint(new(0, 0));
                var categoryPosition = categories.TransformToVisual(view).TransformPoint(new(0, 0));
                return Math.Abs(searchPosition.Y - categoryPosition.Y) <= 1
                    && searchPosition.X + search.ActualWidth <= categoryPosition.X
                    && search.ActualWidth >= 160;
            }
            var back = Control<Button>("BackBtn");
            var crumbs = Control<StackPanel>("Breadcrumbs");
            var members = Control<ListView>("GroupMembersList");
            var details = Control<Border>("GroupDetails");
            IEnumerable<EverythingElseFolder> MapEntries() =>
                canvas.Children.OfType<Button>().Select(button => button.Tag).OfType<EverythingElseFolder>();
            Button OtherItemsTile() => canvas.Children.OfType<Button>()
                .Single(button => button.Tag is EverythingElseFolder { GroupMembers: not null });
            Button? FindTile(string name) => canvas.Children.OfType<Button>()
                .FirstOrDefault(t => t.Tag is EverythingElseFolder entry && entry.Name == name);
            string CurrentCrumb() => ((TextBlock)crumbs.Children.Last()).Text;
            string BackLabel() => Text("BackLabel");
            double BackX() => back.TransformToVisual(view).TransformPoint(new Windows.Foundation.Point()).X;

            stage = "root tiles";
            await WaitForAsync(() => FindTile(documents) != null);
            Border? SearchBorder(DependencyObject parent)
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                {
                    var child = VisualTreeHelper.GetChild(parent, i);
                    if (child is Border { Name: "BorderElement" } border) return border;
                    if (SearchBorder(child) is { } descendant) return descendant;
                }
                return null;
            }
            bool SearchHasNeutralOutline(FocusState focus)
            {
                return search.FocusState == focus
                    && SearchBorder(search) is { Background: SolidColorBrush background, BorderBrush: SolidColorBrush outline } border
                    && border.BorderThickness.Equals(new Thickness(1))
                    && outline.Color == ThemeBrushes.Get(view, "TextSecondary").Color
                    && Contrast(outline, background) >= 3;
            }

            search.StartBringIntoView(); await Task.Delay(150);
            var searchBorder = SearchBorder(search) ?? throw new InvalidOperationException("Search border not found.");
            results["Dark search normal border uses the shared token"] = searchBorder.BorderBrush is SolidColorBrush normalBrush
                && normalBrush.Color == ThemeBrushes.Get(view, "BorderStrong").Color;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "search-dark-normal-zh.png"));
            results["Search pointer-over state exists"] = VisualStateManager.GoToState(search, "PointerOver", false);
            await Task.Delay(100);
            results["Dark search hover has no bright edge"] = searchBorder.BorderBrush is SolidColorBrush hoverBrush
                && hoverBrush.Color == ThemeBrushes.Get(view, "BorderStrong").Color;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "search-dark-hover-zh.png"));
            search.Focus(FocusState.Pointer);
            await Task.Delay(100);
            results["Pointer focus uses a neutral outline on all sides"] = SearchHasNeutralOutline(FocusState.Pointer);
            NavDiskMap.Focus(FocusState.Programmatic);
            results["Search can receive keyboard focus"] = search.Focus(FocusState.Keyboard);
            await Task.Delay(100);
            results["Dark keyboard focus uses a visible neutral outline on all sides"] = SearchHasNeutralOutline(FocusState.Keyboard);
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "search-dark-focus-zh.png"));
            NavDiskMap.Focus(FocusState.Programmatic);
            var big = FindTile(documents)!;
            var photos = FindTile("照片与视频")!;
            results["All categories use the same map tile background"] =
                canvas.Children.OfType<Button>().Select(t => ((SolidColorBrush)t.Background).Color).Distinct().Count() == 1;
            results["Dark map uses the Purge fill and readable foreground"] =
                ((SolidColorBrush)big.Background).Color == ThemeBrushes.Get(view, "FillSecondary").Color
                && Contrast((SolidColorBrush)big.Background, (SolidColorBrush)big.Foreground) >= 4.5;
            var contrastResources = (ResourceDictionary)view.Resources.ThemeDictionaries["HighContrast"];
            results["Contrast theme leaves tile colors and states to native buttons"] =
                ((Style)contrastResources["MapTileStyle"]).Setters.Count == 0 && big.UseSystemFocusVisuals;
            ThemeBrushes.ApplyAppearance("light", this);
            await Task.Delay(100);
            results["Light search normal border uses the page token"] = searchBorder.BorderBrush is SolidColorBrush lightSearchBrush
                && lightSearchBrush.Color == ThemeBrushes.Get("BorderStrong", false).Color;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "search-light-normal-zh.png"));
            VisualStateManager.GoToState(search, "PointerOver", false);
            await Task.Delay(100);
            results["Light search hover has no bright edge"] = searchBorder.BorderBrush is SolidColorBrush lightHoverBrush
                && lightHoverBrush.Color == ThemeBrushes.Get("BorderStrong", false).Color;
            results["Light search can show keyboard focus"] = search.Focus(FocusState.Keyboard);
            await Task.Delay(100);
            results["Light keyboard focus uses a visible neutral outline on all sides"] = SearchHasNeutralOutline(FocusState.Keyboard);
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "search-light-focus-zh.png"));
            NavDiskMap.Focus(FocusState.Programmatic);
            big = FindTile(documents)!;
            results["Light map uses one Purge fill and readable foreground"] =
                canvas.Children.OfType<Button>().Select(t => ((SolidColorBrush)t.Background).Color).Distinct().Count() == 1
                && ((SolidColorBrush)big.Background).Color == ThemeBrushes.Get("FillSecondary", false).Color
                && Contrast((SolidColorBrush)big.Background, (SolidColorBrush)big.Foreground) >= 4.5;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-root-light-zh.png"));
            ThemeBrushes.ApplyAppearance("dark", this);
            await Task.Delay(100);
            big = FindTile(documents)!;
            photos = FindTile("照片与视频")!;
            results["Initial display and theme changes do not play an entrance"] = view.MapEntranceCount == 0;
            results["Disk Map sits in Review above Large Files"] =
                TxtSecReview.Text == "审阅" && TxtNavLarge.Text == "大文件"
                && NavDiskMap.Parent is StackPanel sidebar
                && sidebar.Children.IndexOf(NavDiskMap) == sidebar.Children.IndexOf(TxtSecReview) + 1
                && sidebar.Children.IndexOf(NavLargeFiles) == sidebar.Children.IndexOf(NavDiskMap) + 1;
            results["The sidebar opens and highlights a standalone disk-map page"] =
                TxtNavOverview.Text == "总览" && TxtNavDiskMap.Text == "磁盘地图"
                && AutomationProperties.GetName(NavDiskMap) == TxtNavDiskMap.Text
                && store.SelectedTab == AppTab.DiskMap && Text("PageTitle") == TxtNavDiskMap.Text
                && NavDiskMap.Background is SolidColorBrush diskMapBrush
                && diskMapBrush.Color == ThemeBrushes.Get(RootGrid, "FillSecondary").Color
                && NavOverview.Background is SolidColorBrush overviewBrush && overviewBrush.Color.A == 0
                && back.Visibility == Visibility.Collapsed && crumbs.Children.Count == 1;
            results["Summary and categories round up without changing the raw difference"] = store.DiskUsed == used
                && store.EverythingElseFolders.Sum(e => e.Bytes) == found && used - found == 245_000_000_000
                && Text("VolumeUsage") == "已用 252 GB · 可用 24 GB · 总容量 275 GB"
                && Text("ScanCoverage") == "已扫描到 7 GB · 约 245 GB 已用空间缺少明细"
                && Text("Bucket1Size") == "5 GB" && Text("Bucket2Size") == "2 GB" && Text("Bucket3Size") == "0 KB"
                && Text("Bucket4Size") == "717 MB" && !Text("FolderStatus").Contains('≈');
            results["Large tile shows one Windows folder icon, its name and rounded size"] =
                big.Content is StackPanel { Children.Count: 3 } content
                && content.Children[0] is FontIcon { Glyph: "\uE8B7" }
                && content.Children[1] is TextBlock { Text: documents }
                && content.Children[2] is TextBlock { Text: "5 GB" };
            results["Tile areas use raw byte proportions"] = Math.Abs(
                (big.Width + 3) * (big.Height + 3) / ((photos.Width + 3) * (photos.Height + 3)) - 3) < 0.001;
            var integratedGroup = OtherItemsTile();
            var rootOther = (EverythingElseFolder)integratedGroup.Tag;
            var rootMembers = rootOther.GroupMembers!;
            results["Unreadable and zero-byte folders share one group without losing any entries"] =
                view.FindName("UnmappedEntries") is null && view.FindName("UnmappedList") is null
                && rootMembers.Any(entry => entry.Name == hiddenTile && entry.Bytes == 1)
                && rootMembers.Any(entry => entry.Name == empty && entry.Bytes == 0)
                && MapEntries().SelectMany(entry => entry.GroupMembers ?? [entry]).Select(entry => entry.Id).Order()
                    .SequenceEqual(store.EverythingElseFolders.Select(entry => entry.Id).Order());
            double groupLeft = Canvas.GetLeft(integratedGroup);
            double groupTop = Canvas.GetTop(integratedGroup);
            results["A drawable Other items tile keeps its true proportion and stays inside the map"] =
                canvas.Height == 380 && groupLeft >= 0 && groupTop >= 0
                && groupLeft + integratedGroup.Width <= canvas.ActualWidth
                && groupTop + integratedGroup.Height <= canvas.Height
                && Math.Abs((integratedGroup.Width + 3) * (integratedGroup.Height + 3) /
                    ((big.Width + 3) * (big.Height + 3)) - (double)rootOther.Bytes / 4_200_000_000) < 0.001
                && AutomationProperties.GetName(integratedGroup) == rootOther.NameAndSize;
            results["Hovering Other items previews their names and sizes"] =
                ToolTipService.GetToolTip(integratedGroup) is ToolTip { Content: StackPanel otherPreview }
                && otherPreview.Children.Skip(1).OfType<TextBlock>().Any(item => item.Text == hiddenTile + " · 1 B")
                && otherPreview.Children.Skip(1).OfType<TextBlock>().Any(item => item.Text == empty + " · 0 KB");
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-01-root-zh.png"));
            results["Native pointer-over state is available"] = VisualStateManager.GoToState(big, "PointerOver", false);
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-hover-zh.png"), 30);
            VisualStateManager.GoToState(big, "Normal", false);

            Loc.SetLanguage("en");
            results["English coverage and navigation labels"] = TxtNavDiskMap.Text == "Disk Map"
                && Text("PageTitle") == TxtNavDiskMap.Text
                && Text("ScanCoverage") == "Scan found 7 GB · about 245 GB of used space without detail"
                && AutomationProperties.GetName(OtherItemsTile()).StartsWith("Other items (", StringComparison.Ordinal);
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-root-en.png"));
            Loc.SetLanguage("fr");
            results["French coverage and navigation labels"] = TxtNavDiskMap.Text == "Carte du disque"
                && Text("PageTitle") == TxtNavDiskMap.Text
                && Text("ScanCoverage") == "7 Go trouvés par l’analyse · environ 245 Go utilisés sans détail"
                && AutomationProperties.GetName(OtherItemsTile()).StartsWith("Autres éléments (", StringComparison.Ordinal);
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-root-fr.png"));
            Loc.SetLanguage("zh");

            categories.SelectedIndex = 2;
            results["Category filter keeps the volume summary"] =
                FindTile("照片与视频") != null && Text("ScanCoverage").Contains("245 GB")
                && MapEntries().All(entry => entry.Bucket == EverythingElseBucket.YourFiles);
            categories.SelectedIndex = 0;
            search.Text = "no matching fixture";
            await WaitForAsync(() => Control<TextBlock>("MapEmpty").Visibility == Visibility.Visible);
            results["Search can show an empty map"] = canvas.Children.Count == 0;
            search.Text = "";
            await WaitForAsync(() => FindTile(documents) != null);
            results["Filtering and search do not play an entrance"] = view.MapEntranceCount == 0;
            AppWindow.Resize(new(980, 880));
            await Task.Delay(150);
            AppWindow.Resize(new(1040, 910));
            await Task.Delay(150);
            results["Window resizing does not play an entrance"] = view.MapEntranceCount == 0;

            stage = "first folder";
            view.MapAnimationsOverride = true;
            Click(FindTile(documents)!, AutomationProperties.GetName(FindTile(documents)!));
            await WaitForAsync(() => FindTile(projects) != null);
            results["Entering a folder starts one short entrance when animations are enabled"] =
                view.MapEntranceCount == 1 && view.MapEntranceIsPlaying;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-entrance-zh.png"), 0);
            double BackStartX = BackX();
            results["一击打开示例资料，显示返回上一级"] = CurrentCrumb() == documents && BackLabel() == "返回上一级"
                && back.Visibility == Visibility.Visible && back.IsEnabled && coverage.Visibility == Visibility.Collapsed;
            Loc.SetLanguage("en");
            results["English parent label"] = BackLabel() == "Up one level";
            Loc.SetLanguage("fr");
            results["French parent label"] = BackLabel() == "Dossier parent";
            Loc.SetLanguage("zh");
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-02-folder-zh.png"));
            int beforeRefresh = view.MapEntranceCount;
            await view.RefreshCurrentFolderAsync();
            results["Refreshing a folder does not play an entrance"] = view.MapEntranceCount == beforeRefresh
                && FindTile(projects) != null;

            stage = "nested folder";
            var projectTile = FindTile(projects)!;
            results["Native folder button can receive keyboard focus"] = projectTile.IsTabStop
                && projectTile.Focus(FocusState.Keyboard) && projectTile.FocusState == FocusState.Keyboard;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-keyboard-focus-zh.png"));
            view.MapAnimationsOverride = false;
            int beforeDisabled = view.MapEntranceCount;
            Click(projectTile, AutomationProperties.GetName(projectTile));
            await WaitForAsync(() => FindTile("样例.txt") != null);
            results["Disabled animations show the final map immediately"] = view.MapEntranceCount == beforeDisabled
                && !view.MapEntranceIsPlaying && canvas.Opacity == 1
                && ((ScaleTransform)canvas.RenderTransform).ScaleX == 1
                && ((ScaleTransform)canvas.RenderTransform).ScaleY == 1;
            results["Focused button activation opens the nested folder"] = CurrentCrumb() == projects
                && FindTile("样例.txt")!.Tag is EverythingElseFolder { IsDirectory: false }
                && BackLabel() == "返回上一级" && BackX() == BackStartX;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-03-nested-zh.png"));

            stage = "back from nested to parent";
            Click(back, BackLabel());
            await WaitForAsync(() => FindTile(projects) != null);
            results["第一次返回上一级只回到示例资料"] = CurrentCrumb() == documents && BackLabel() == "返回上一级"
                && back.IsEnabled && BackX() == BackStartX;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-04-back-one-zh.png"));

            stage = "back to map root";
            Click(back, BackLabel());
            await WaitForAsync(() => FindTile(documents) != null);
            results["第二次返回上一级回到地图根页"] = CurrentCrumb() == store.ScopeTitle
                && back.Visibility == Visibility.Collapsed && coverage.Visibility == Visibility.Visible
                && store.SelectedTab == AppTab.DiskMap;
            results["Returning to parent folders does not play the entrance"] = view.MapEntranceCount == beforeDisabled;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-05-back-root-zh.png"));

            stage = "rapid navigation";
            view.MapAnimationsOverride = true;
            int beforeRapid = view.MapEntranceCount;
            Click(FindTile(documents)!, AutomationProperties.GetName(FindTile(documents)!));
            await WaitForAsync(() => FindTile(projects) != null);
            bool firstPlaying = view.MapEntranceIsPlaying;
            Click(FindTile(projects)!, AutomationProperties.GetName(FindTile(projects)!));
            await WaitForAsync(() => FindTile("样例.txt") != null);
            results["Rapid folder clicks remain interactive and replace the previous entrance"] = firstPlaying
                && view.MapEntranceCount == beforeRapid + 2 && view.MapEntranceIsPlaying;
            Click(back, BackLabel());
            await WaitForAsync(() => FindTile(projects) != null);
            Click(back, BackLabel());
            await WaitForAsync(() => FindTile(documents) != null);
            results["Back cancels an in-flight entrance"] = !view.MapEntranceIsPlaying
                && view.MapEntranceCount == beforeRapid + 2;

            view.MapAnimationsOverride = null;
            bool systemAnimations = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
            int beforeSystem = view.MapEntranceCount;
            Click(FindTile(documents)!, AutomationProperties.GetName(FindTile(documents)!));
            await WaitForAsync(() => FindTile(projects) != null);
            results["Folder entrance follows the current Windows animation setting"] =
                view.MapEntranceCount == beforeSystem + (systemAnimations ? 1 : 0);
            await File.WriteAllTextAsync(Path.Combine(dataRoot, "motion-setting.txt"), $"Windows AnimationsEnabled={systemAnimations}");
            Click(back, BackLabel());
            await WaitForAsync(() => FindTile(documents) != null);

            stage = "sidebar navigation between pages";
            Click(NavOverview, TxtNavOverview.Text);
            await WaitForAsync(() => DetailHost.Children.OfType<OverviewView>().Any());
            results["Sidebar navigation returns to Overview independently"] = store.SelectedTab == AppTab.Overview
                && NavOverview.Background is SolidColorBrush selectedOverview
                && selectedOverview.Color == ThemeBrushes.Get(RootGrid, "FillSecondary").Color;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-06-back-overview-zh.png"));

            stage = "other items tile and details";
            Click(NavDiskMap, TxtNavDiskMap.Text);
            await WaitForAsync(() => view.IsLoaded && CurrentCrumb() == store.ScopeTitle && FindTile(documents) != null);
            await Task.Delay(200);
            var otherItemsTile = OtherItemsTile();
            otherItemsTile.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            await WaitForAsync(() => FrameworkElementAutomationPeer.CreatePeerForElement(otherItemsTile)?.IsOffscreen() == false);
            var rootGroupMembers = ((EverythingElseFolder)otherItemsTile.Tag).GroupMembers!.ToList();
            int hiddenIndex = rootGroupMembers.FindIndex(entry => entry.Name == hiddenTile);
            int emptyIndex = rootGroupMembers.FindIndex(entry => entry.Name == empty);
            Click(otherItemsTile, AutomationProperties.GetName(otherItemsTile));
            await WaitForAsync(() => details.Visibility == Visibility.Visible && members.Items.Count == rootGroupMembers.Count);
            var detailsHeading = FrameworkElementAutomationPeer.CreatePeerForElement(Control<TextBlock>("GroupDetailsTitle"));
            await WaitForAsync(() => detailsHeading?.IsOffscreen() == false && members.ContainerFromIndex(emptyIndex) is ListViewItem);
            results["Other items details expose the full names and sizes"] =
                members.ContainerFromIndex(hiddenIndex) is ListViewItem first && members.ContainerFromIndex(emptyIndex) is ListViewItem second
                && AutomationProperties.GetName(first) == hiddenTile + " · 1 B"
                && AutomationProperties.GetName(second) == empty + " · 0 KB";
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-07-other-items-zh.png"));
            await WaitForAsync(() => members.ContainerFromIndex(hiddenIndex) is ListViewItem);
            var folderRow = (ListViewItem)members.ContainerFromIndex(hiddenIndex);
            var folderPeer = FrameworkElementAutomationPeer.CreatePeerForElement(folderRow);
            if (folderPeer?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider folderInvoke)
                throw new InvalidOperationException("The folder row has no invoke pattern.");
            folderInvoke.Invoke();
            await WaitForAsync(() => CurrentCrumb() == hiddenTile && Control<TextBlock>("MapEmpty").Visibility == Visibility.Visible);
            results["A folder in Other items opens directly from its details"] = BackLabel() == "返回上一级" && back.IsEnabled;
            var scroll = Control<ScrollViewer>("ExplorerScroll");

            stage = "long breadcrumb at narrow window";
            Click(back, BackLabel());
            await WaitForAsync(() => FindTile(documents) != null);
            AppWindow.Resize(new(860, 560));
            await Task.Delay(250);
            Click(FindTile(documents)!, AutomationProperties.GetName(FindTile(documents)!));
            await WaitForAsync(() => FindTile(projects) != null);
            Click(FindTile(projects)!, AutomationProperties.GetName(FindTile(projects)!));
            await WaitForAsync(() => FindTile(deepNames[0]) != null);
            foreach (string name in deepNames)
            {
                FindTile(name)!.StartBringIntoView();
                await Task.Delay(150);
                Click(FindTile(name)!, AutomationProperties.GetName(FindTile(name)!));
                await WaitForAsync(() => CurrentCrumb() == name && (name == deepNames[^1]
                    ? FindTile("last-item.txt") != null : FindTile(deepNames[Array.IndexOf(deepNames, name) + 1]) != null));
            }
            await Task.Delay(600);
            DependencyObject crumbParent = crumbs;
            while (crumbParent is not ScrollViewer)
                crumbParent = VisualTreeHelper.GetParent(crumbParent) ?? throw new InvalidOperationException("Missing breadcrumb scroller.");
            var crumbScroll = (ScrollViewer)crumbParent;
            var lastCrumb = (FrameworkElement)crumbs.Children.Last();
            var lastPosition = lastCrumb.TransformToVisual(crumbScroll).TransformPoint(new Windows.Foundation.Point());
            results["Overflowing deep path automatically reveals its final segment"] = crumbScroll.ScrollableWidth > 0
                && lastPosition.X >= -1 && lastPosition.X + lastCrumb.ActualWidth <= crumbScroll.ViewportWidth + 1;
            results["Horizontal scrollbar is hidden while horizontal scrolling stays enabled"] =
                crumbScroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Hidden
                && crumbScroll.HorizontalScrollMode == ScrollMode.Enabled
                && crumbScroll.ComputedHorizontalScrollBarVisibility == Visibility.Collapsed;
            if (Environment.GetEnvironmentVariable("PURGE_TEST_INTERACTIVE") == "1")
            {
                // Keep only the disposable fixture open for a person to exercise real input.
                await File.WriteAllTextAsync(Path.Combine(dataRoot, "manual-ready.txt"), root);
                string continueMarker = Path.Combine(root, ".purge-manual-continue");
                var deadline = DateTime.UtcNow.AddMinutes(3);
                while (!File.Exists(continueMarker) && DateTime.UtcNow < deadline) await Task.Delay(100);
                if (!File.Exists(continueMarker)) throw new TimeoutException("Interactive probe was not resumed.");
                crumbScroll.ChangeView(crumbScroll.ScrollableWidth, null, null, true);
                await Task.Delay(100);
            }
            double beforeWheel = crumbScroll.HorizontalOffset;
            double pageBeforeWheel = scroll.VerticalOffset;
            view.ScrollBreadcrumbWheel(120);
            await Task.Delay(100);
            double afterWheelLeft = crumbScroll.HorizontalOffset;
            view.ScrollBreadcrumbWheel(-120);
            await Task.Delay(100);
            results["Shift-wheel scroll logic moves in both directions without moving the page"] =
                afterWheelLeft < beforeWheel - 1 && crumbScroll.HorizontalOffset > afterWheelLeft + 1
                && scroll.VerticalOffset == pageBeforeWheel;
            crumbScroll.ChangeView(crumbScroll.ScrollableWidth, null, null, true);
            await Task.Delay(100);
            var rootCrumb = crumbs.Children.OfType<Button>().First();
            bool focusedRoot = rootCrumb.Focus(FocusState.Keyboard);
            await Task.Delay(200);
            var rootPeer = FrameworkElementAutomationPeer.CreatePeerForElement(rootCrumb);
            results["Keyboard focus brings an earlier breadcrumb into view"] = focusedRoot
                && rootCrumb.FocusState == FocusState.Keyboard && rootPeer?.IsOffscreen() == false
                && crumbScroll.HorizontalOffset < beforeWheel - 1;
            crumbScroll.ChangeView(crumbScroll.ScrollableWidth, null, null, true);
            await Task.Delay(100);
            results["Narrow page scrolls to the bottom"] = scroll.ScrollableHeight > 0;
            scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
            await Task.Delay(200);
            var inspector = Control<Border>("Inspector");
            var inspectorPosition = inspector.TransformToVisual(scroll).TransformPoint(new Windows.Foundation.Point());
            results["Bottom inspector is reachable in a narrow window"] =
                Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1
                && inspectorPosition.Y + inspector.ActualHeight <= scroll.ViewportHeight + 1;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-deep-bottom-zh.png"));
            scroll.ChangeView(null, 0, null, true);
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-deep-narrow-zh.png"));

            stage = "breadcrumb navigation and motion";
            Click(back, BackLabel());
            await WaitForAsync(() => CurrentCrumb() == deepNames[2] && FindTile(deepNames[3]) != null);
            await Task.Delay(500);
            crumbScroll.ChangeView(0, null, null, true);
            await Task.Delay(100);
            double manualOffset = crumbScroll.HorizontalOffset;
            await view.RefreshCurrentFolderAsync();
            await Task.Delay(150);
            results["Refresh does not pull a manually browsed breadcrumb back to the end"] =
                manualOffset < 1 && crumbScroll.HorizontalOffset < 1;
            var firstCrumb = crumbs.Children.OfType<Button>().First();
            results["An earlier breadcrumb is keyboard focusable"] = firstCrumb.IsTabStop
                && firstCrumb.Focus(FocusState.Keyboard) && firstCrumb.FocusState == FocusState.Keyboard;

            var motionOffsets = new List<(long milliseconds, double offset, bool intermediate)>();
            var motionClock = System.Diagnostics.Stopwatch.StartNew();
            void RecordMotion(object? sender, ScrollViewerViewChangedEventArgs args) =>
                motionOffsets.Add((motionClock.ElapsedMilliseconds, crumbScroll.HorizontalOffset, args.IsIntermediate));
            crumbScroll.ViewChanged += RecordMotion;
            view.BreadcrumbAnimationsOverride = true;
            motionClock.Restart();
            Click(FindTile(deepNames[3])!, AutomationProperties.GetName(FindTile(deepNames[3])!));
            await WaitForAsync(() => CurrentCrumb() == deepNames[3] && FindTile("last-item.txt") != null);
            await Task.Delay(650);
            results["Animated breadcrumb navigation moves horizontally to the end"] =
                motionOffsets.Any(e => e.intermediate && e.offset > 0 && e.offset < crumbScroll.ScrollableWidth - 1)
                && Math.Abs(crumbScroll.HorizontalOffset - crumbScroll.ScrollableWidth) < 1;
            var motionLog = motionOffsets.Select(e => $"enabled ms={e.milliseconds} offset={e.offset:F1} intermediate={e.intermediate}").ToList();
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-deep-animated-zh.png"));

            Click(back, BackLabel());
            await WaitForAsync(() => CurrentCrumb() == deepNames[2] && FindTile(deepNames[3]) != null);
            await Task.Delay(500);
            crumbScroll.ChangeView(0, null, null, true);
            await Task.Delay(100);
            motionOffsets.Clear();
            view.BreadcrumbAnimationsOverride = false;
            motionClock.Restart();
            Click(FindTile(deepNames[3])!, AutomationProperties.GetName(FindTile(deepNames[3])!));
            await WaitForAsync(() => CurrentCrumb() == deepNames[3] && FindTile("last-item.txt") != null);
            await Task.Delay(150);
            results["Reduced motion positions the breadcrumb without intermediate animation"] =
                Math.Abs(crumbScroll.HorizontalOffset - crumbScroll.ScrollableWidth) < 1
                && !motionOffsets.Any(e => e.intermediate);
            motionLog.AddRange(motionOffsets.Select(e => $"disabled ms={e.milliseconds} offset={e.offset:F1} intermediate={e.intermediate}"));
            await File.WriteAllLinesAsync(Path.Combine(dataRoot, "breadcrumb-motion.txt"), motionLog);
            crumbScroll.ViewChanged -= RecordMotion;
            view.BreadcrumbAnimationsOverride = null;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-deep-reduced-motion-zh.png"));

            AppWindow.Resize(new(1040, 720));
            await Task.Delay(200);
            AppWindow.Resize(new(860, 560));
            await Task.Delay(200);
            crumbScroll.ChangeView(crumbScroll.ScrollableWidth, null, null, true);
            await Task.Delay(100);
            lastCrumb = (FrameworkElement)crumbs.Children.Last();
            lastPosition = lastCrumb.TransformToVisual(crumbScroll).TransformPoint(new Windows.Foundation.Point());
            results["The final segment remains accessible after resizing"] = lastPosition.X >= -1
                && lastPosition.X + lastCrumb.ActualWidth <= crumbScroll.ViewportWidth + 1;

            Click(back, BackLabel());
            Click(back, BackLabel());
            await WaitForAsync(() => CurrentCrumb() == deepNames[1] && FindTile(deepNames[2]) != null);
            await Task.Delay(600);
            lastCrumb = (FrameworkElement)crumbs.Children.Last();
            lastPosition = lastCrumb.TransformToVisual(crumbScroll).TransformPoint(new Windows.Foundation.Point());
            results["Rapid returns reveal the final current breadcrumb"] = lastPosition.X >= -1
                && lastPosition.X + lastCrumb.ActualWidth <= crumbScroll.ViewportWidth + 1;

            crumbScroll.ChangeView(0, null, null, true);
            await Task.Delay(100);
            firstCrumb = crumbs.Children.OfType<Button>().First();
            scroll.ChangeView(null, 0, null, true);
            await Task.Delay(200);
            crumbScroll.ChangeView(0, null, null, true);
            await Task.Delay(200);
            Click(firstCrumb, firstCrumb.Content.ToString()!);
            await WaitForAsync(() => CurrentCrumb() == store.ScopeTitle && FindTile(documents) != null);
            results["An earlier breadcrumb navigates back to the root"] = back.Visibility == Visibility.Collapsed;

            stage = "display-based grouping";
            AppWindow.Resize(new(1040, 1000));
            await Task.Delay(200);
            async Task OpenTile(string name)
            {
                Button? button = null;
                await WaitForAsync(() =>
                {
                    var current = FindTile(name);
                    if (current is null) return false;
                    if (!ReferenceEquals(button, current))
                    {
                        button = current;
                        button.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.3 });
                    }
                    return FrameworkElementAutomationPeer.CreatePeerForElement(current)?.IsOffscreen() == false;
                });
                Click(button!, AutomationProperties.GetName(button!));
            }
            scroll.ChangeView(null, 0, null, true);
            await OpenTile(documents);
            await WaitForAsync(() => FindTile(projects) != null);
            await OpenTile(projects);
            await WaitForAsync(() => FindTile("归组样本") != null);
            await OpenTile("归组样本");
            await WaitForAsync(() => CurrentCrumb() == "归组样本" && FindTile("子目录") != null);
            results["Search and category share a row at standard width"] = SearchAndCategoryShareRow();
            results["Idle layout hides the status row and the generic subtitle"] =
                Control<Grid>("FolderStatusRow").Visibility == Visibility.Collapsed && view.FindName("PageSubtitle") is null;
            var group = OtherItemsTile();
            var groupEntry = (EverythingElseFolder)group.Tag;
            results["The map groups entries that cannot fit a readable tile"] =
                groupEntry.NameAndSize == "其他项目（2） · 100 KB"
                && groupEntry.Bytes == 100_000 && FindTile("可单独显示.bin") != null && FindTile("子目录") != null;
            results["A tiny group uses a default tile smaller than every ordinary tile"] =
                group.Width * group.Height <= 43 * 43 + 1
                && Math.Min(group.Width, group.Height) >= 20
                && canvas.Children.OfType<Button>().Where(tile => tile != group)
                    .All(tile => group.Width * group.Height < tile.Width * tile.Height);
            group.StartBringIntoView();
            await Task.Delay(150);
            results["Group tile accepts keyboard focus"] = group.Focus(FocusState.Keyboard) && group.FocusState == FocusState.Keyboard;
            results["Hovering the group previews its files and sizes"] =
                ToolTipService.GetToolTip(group) is ToolTip { Content: StackPanel { Children.Count: 3 } filePreview }
                && filePreview.Children.Skip(1).OfType<TextBlock>().Select(item => item.Text).Order()
                    .SequenceEqual(new[] { "小甲.bin · 40 KB", "小乙.bin · 60 KB" }.Order());
            Click(group, AutomationProperties.GetName(group));
            await WaitForAsync(() => details.Visibility == Visibility.Visible && members.ContainerFromIndex(0) is ListViewItem);
            results["Group opens its two direct file members"] = members.Items.Count == 2
                && members.Items.Cast<EverythingElseFolder>().Select(i => i.Name).Order().SequenceEqual(new[] { "小乙.bin", "小甲.bin" }.Order());
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "group-details-zh.png"));
            var firstMember = (ListViewItem)members.ContainerFromIndex(0);
            var memberPeer = FrameworkElementAutomationPeer.CreatePeerForElement(firstMember);
            if (memberPeer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider memberInvoke) memberInvoke.Invoke();
            else throw new InvalidOperationException("Group member has no invoke pattern.");
            results["Member activation shows the existing file inspector"] = Text("SelectedDescText").StartsWith(groupingPath, StringComparison.OrdinalIgnoreCase)
                && Control<Button>("RevealBtn").IsEnabled;
            search.Text = "小甲";
            await WaitForAsync(() => details.Visibility == Visibility.Collapsed && FindTile("小甲.bin") != null);
            results["A previously grouped file gets its own tile when search gives it space"] =
                !Control<Button>("RevealBtn").IsEnabled && MapEntries().All(entry => entry.GroupMembers is null);
            search.Text = "";
            categories.SelectedIndex = 1;
            results["Category filter removes the group and stale actions"] = canvas.Children.Count == 0
                && !Control<Button>("RevealBtn").IsEnabled && details.Visibility == Visibility.Collapsed;
            categories.SelectedIndex = 2;
            results["Matching category rebuilds the current group"] =
                ((EverythingElseFolder)OtherItemsTile().Tag).GroupMembers!.Count == 2;
            categories.SelectedIndex = 0;
            scroll.ChangeView(null, 0, null, true);
            await Task.Delay(200);
            await OpenTile("子目录");
            await WaitForAsync(() => CurrentCrumb() == "子目录"
                && MapEntries().Any(i => i.GroupMembers?.Single().Name == "空文件.bin"));
            AppWindow.Resize(new(860, 560));
            await Task.Delay(200);
            results["Search and category share a row at minimum width"] = SearchAndCategoryShareRow();
            var zeroTile = OtherItemsTile();
            zeroTile.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            await WaitForAsync(() => FrameworkElementAutomationPeer.CreatePeerForElement(zeroTile)?.IsOffscreen() == false);
            results["Zero-byte group is an accessible tile at narrow width"] =
                AutomationProperties.GetName(zeroTile) == "其他项目（1） · 0 KB" && zeroTile.Focus(FocusState.Keyboard);
            Click(zeroTile, AutomationProperties.GetName(zeroTile));
            results["The tile opens its zero-byte member"] = details.Visibility == Visibility.Visible
                && members.Items.Count == 1 && ((EverythingElseFolder)members.Items[0]).Name == "空文件.bin";
            await view.OpenMapEntryForKeyboardProbeAsync((EverythingElseFolder)zeroTile.Tag);
            await Task.Delay(200);
            results["Keyboard group opening moves focus into its details"] =
                Control<Button>("CloseGroupBtn").FocusState == FocusState.Keyboard
                || (members.ContainerFromIndex(0) is ListViewItem focusedMember && focusedMember.FocusState == FocusState.Keyboard);
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "group-narrow-zh.png"));
            search.Text = "空文件.bin";
            await WaitForAsync(() => canvas.Children.Count == 1 && OtherItemsTile().Width == 40 && OtherItemsTile().Height == 40);
            results["Zero-byte-only results use a 40-by-40 tile"] =
                AutomationProperties.GetName(OtherItemsTile()) == "其他项目（1） · 0 KB";

            stage = "all-drives grouping";
            // Use only synthetic map results. Keep the real scan context on the disposable drive.
            Click(NavOverview, TxtNavOverview.Text);
            store.Settings.SelectedDrive = DriveVolumeItem.AllDrivesKey;
            string secondRoot = root.Equals(@"Y:\", StringComparison.OrdinalIgnoreCase) ? @"X:\" : @"Y:\";
            string firstFile = Path.Combine(root, "盘一.bin");
            string secondFile = Path.Combine(secondRoot, "盘二.bin");
            store.EverythingElseFolders.Add(Folder("较大目录", EverythingElseBucket.YourFiles, 25_000_000_000));
            store.EverythingElseFolders.Add(new(firstFile, "盘一.bin", firstFile, "", "", EverythingElseBucket.YourFiles, 140_000_000)
                { IsDirectory = false });
            store.EverythingElseFolders.Add(new(secondFile, "盘二.bin", secondFile, "", "", EverythingElseBucket.YourFiles, 130_000_000)
                { IsDirectory = false });
            try
            {
                Click(NavDiskMap, TxtNavDiskMap.Text);
                await WaitForAsync(() => view.IsLoaded && CurrentCrumb() == store.ScopeTitle);
                var combined = MapEntries().Single(entry => entry.GroupMembers != null);
                results["The all-drives map has one group with no 100 MB file or total cap"] =
                    combined.Bytes == combined.GroupMembers!.Sum(entry => entry.Bytes)
                    && combined.GroupMembers!.Any(entry => entry.FullPath == firstFile)
                    && combined.GroupMembers!.Any(entry => entry.FullPath == secondFile)
                    && FindTile("较大目录") != null;
                search.Text = "盘一.bin";
                await WaitForAsync(() => FindTile("盘一.bin") != null);
                results["Group members keep their original paths and become individual tiles when filtered"] =
                    MapEntries().Single().FullPath == firstFile && MapEntries().Single().GroupMembers is null;
                search.Text = "没有这个文件";
                await WaitForAsync(() => Control<TextBlock>("MapEmpty").Visibility == Visibility.Visible);
                results["Empty search results have no group tiles"] = !MapEntries().Any();
            }
            finally { store.Settings.SelectedDrive = root; }

            if (Environment.GetCommandLineArgs().Contains("--disk-map-host-summary"))
                await SaveHostSummaryAsync(dataRoot, store.Settings.ExcludedPaths);

            EverythingElseFolder Folder(string name, EverythingElseBucket bucket, long bytes, bool partial = false)
            {
                string path = Path.Combine(root, name);
                return new(path, name, path, "", "", bucket, bytes) { IsEstimate = partial };
            }
        }
        catch (Exception ex)
        {
            results[$"Probe failure during {stage} ({ex.GetType().Name})"] = false;
            clicks.Add(ex.ToString());
        }

        await File.WriteAllLinesAsync(Path.Combine(dataRoot, "disk-map-probe.txt"),
            results.Select(r => (r.Value ? "PASS " : "FAIL ") + r.Key));
        await File.WriteAllLinesAsync(Path.Combine(dataRoot, "disk-map-clicks.txt"), clicks);
        Environment.ExitCode = results.Values.All(passed => passed) ? 0 : 1;
        Close();

        void Click(Button button, string label)
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button);
            clicks.Add($"{label} · visible={button.Visibility == Visibility.Visible} · offscreen={peer?.IsOffscreen()} · enabled={button.IsEnabled} · focus={button.FocusState}");
            if (button.Visibility != Visibility.Visible || peer?.IsOffscreen() != false || !button.IsEnabled
                || peer?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke)
                throw new InvalidOperationException("Button is unavailable.");
            invoke.Invoke();
        }

    }

    private static async Task WaitForAsync(Func<bool> ready)
    {
        for (int i = 0; i < 80; i++)
        {
            if (ready()) return;
            await Task.Delay(50);
        }
        throw new TimeoutException();
    }

    private static async Task SaveHostSummaryAsync(string dataRoot, IReadOnlyList<string> excluded)
    {
        var drive = new DriveInfo("C");
        long diskTotal = drive.TotalSize, available = drive.AvailableFreeSpace, volumeFree = drive.TotalFreeSpace;
        var entries = await EverythingElseScanner.MeasureAsync(new PathScope([drive.RootDirectory.FullName], excluded));
        long detailed = entries.Sum(e => e.Bytes);
        var summary = new
        {
            diskTotal, available, volumeFree, Used = Math.Max(0, diskTotal - available),
            Detailed = detailed, Difference = Math.Max(0, diskTotal - available - detailed),
            Entries = entries.Count, PartialEntries = entries.Count(e => e.IsEstimate),
            PartialBytes = entries.Where(e => e.IsEstimate).Sum(e => e.Bytes),
            Categories = entries.GroupBy(e => e.Bucket).ToDictionary(g => g.Key.ToString(), g => g.Sum(e => e.Bytes))
        };
        await File.WriteAllTextAsync(Path.Combine(dataRoot, "disk-map-host-summary.json"), JsonSerializer.Serialize(summary));
    }

    private static double Contrast(SolidColorBrush background, SolidColorBrush foreground)
    {
        static double Luminance(Windows.UI.Color color)
        {
            static double Channel(byte value)
            {
                double channel = value / 255.0;
                return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
        }
        double a = Luminance(background.Color), b = Luminance(foreground.Color);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static async Task SaveDiskMapImageAsync(UIElement view, string path, int delay = 160)
    {
        if (delay > 0) await Task.Delay(delay);
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(view);
        var pixels = await bitmap.GetPixelsAsync();
        using var file = File.Create(path);
        using var stream = file.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels.ToArray());
        await encoder.FlushAsync();
    }
}
#endif
