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
            using (var file = File.Create(Path.Combine(projectsPath, "样例.txt"))) file.SetLength(4_200_000);
            string groupingPath = Directory.CreateDirectory(Path.Combine(projectsPath, "归组样本")).FullName;
            using (var file = File.Create(Path.Combine(groupingPath, "小甲.bin"))) file.SetLength(400_000);
            using (var file = File.Create(Path.Combine(groupingPath, "小乙.bin"))) file.SetLength(600_000);
            using (var file = File.Create(Path.Combine(groupingPath, "恰好.bin"))) file.SetLength(1_000_000);
            string childPath = Directory.CreateDirectory(Path.Combine(groupingPath, "子目录")).FullName;
            using (var file = File.Create(Path.Combine(childPath, "空文件.bin"))) file.SetLength(0);
            using (var file = File.Create(Path.Combine(childPath, "大文件.bin"))) file.SetLength(2_000_000);
            string[] deepNames = ["Controlled_long_folder_alpha_123", "Controlled_long_folder_bravo_456",
                "Controlled_long_folder_charlie_789", "Controlled_long_folder_delta_012"];
            string deepPath = projectsPath;
            foreach (string name in deepNames)
            {
                deepPath = Directory.CreateDirectory(Path.Combine(deepPath, name)).FullName;
                using var marker = File.Create(Path.Combine(deepPath, "fixture-data.bin"));
                marker.SetLength(1_000_000);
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

            stage = "overview entry";
            await Task.Delay(200);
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
            var mapLabel = (TextBlock)overview.FindName("TxtEverythingTitle");
            DependencyObject mapEntry = mapLabel;
            while (mapEntry is not Button)
                mapEntry = VisualTreeHelper.GetParent(mapEntry) ?? throw new InvalidOperationException("Missing map entry.");
            var mapButton = (Button)mapEntry;
            mapButton.StartBringIntoView();
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-00-overview.png"));
            Click(mapButton, mapLabel.Text);
            await WaitForAsync(() => DetailHost.Children.OfType<EverythingElseView>().Any());

            var view = DetailHost.Children.OfType<EverythingElseView>().Single();
            T Control<T>(string name) where T : FrameworkElement => (T)view.FindName(name);
            string Text(string name) => Control<TextBlock>(name).Text;
            var canvas = Control<Canvas>("TreemapCanvas");
            var coverage = Control<StackPanel>("RootCoverage");
            var categories = Control<ComboBox>("BucketPicker");
            var search = Control<TextBox>("FolderSearch");
            var back = Control<Button>("BackBtn");
            var crumbs = Control<StackPanel>("Breadcrumbs");
            var outside = Control<Expander>("UnmappedEntries");
            var list = Control<ListView>("UnmappedList");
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
            search.StartBringIntoView(); await Task.Delay(150);
            var searchBorder = SearchBorder(search) ?? throw new InvalidOperationException("Search border not found.");
            results["Dark search normal border uses the page token"] = searchBorder.BorderBrush is SolidColorBrush normalBrush
                && normalBrush.Color == ThemeBrushes.Get(view, "BorderStrong").Color;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "search-dark-normal-zh.png"));
            results["Search pointer-over state exists"] = VisualStateManager.GoToState(search, "PointerOver", false);
            await Task.Delay(100);
            results["Dark search hover has no bright edge"] = searchBorder.BorderBrush is SolidColorBrush hoverBrush
                && hoverBrush.Color == ThemeBrushes.Get(view, "BorderStrong").Color;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "search-dark-hover-zh.png"));
            results["Search can receive keyboard focus"] = search.Focus(FocusState.Keyboard);
            await Task.Delay(100);
            results["Focused search has a visible focus border"] = searchBorder.BorderThickness.Bottom >= 2;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "search-dark-focus-zh.png"));
            back.Focus(FocusState.Programmatic);
            var big = FindTile(documents)!;
            var tiny = FindTile(small)!;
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
            results["Light focused search has a visible focus border"] = searchBorder.BorderThickness.Bottom >= 2;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "search-light-focus-zh.png"));
            back.Focus(FocusState.Programmatic);
            big = FindTile(documents)!;
            results["Light map uses one Purge fill and readable foreground"] =
                canvas.Children.OfType<Button>().Select(t => ((SolidColorBrush)t.Background).Color).Distinct().Count() == 1
                && ((SolidColorBrush)big.Background).Color == ThemeBrushes.Get("FillSecondary", false).Color
                && Contrast((SolidColorBrush)big.Background, (SolidColorBrush)big.Foreground) >= 4.5;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-root-light-zh.png"));
            ThemeBrushes.ApplyAppearance("dark", this);
            await Task.Delay(100);
            big = FindTile(documents)!;
            tiny = FindTile(small)!;
            photos = FindTile("照片与视频")!;
            results["Initial display and theme changes do not play an entrance"] = view.MapEntranceCount == 0;
            double BackStartX = BackX();
            results["入口标签和唯一返回控件"] = TxtNavOverview.Text == "总览" && mapLabel.Text == "浏览磁盘空间"
                && Text("PageTitle") == "浏览磁盘空间" && BackLabel() == "返回总览"
                && back.IsEnabled && back.Visibility == Visibility.Visible && view.FindName("ParentBtn") == null
                && crumbs.Children.Count == 1;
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
            string tinyLabel = small + " · 100 MB";
            results["Small tile suppresses labels and keeps the full name and size accessible"] =
                (tiny.Content == null || tiny.Content is StackPanel { Children.Count: 1 })
                && AutomationProperties.GetName(tiny) == tinyLabel
                && ToolTipService.GetToolTip(tiny) is ToolTip { Content: TextBlock tip } && tip.Text == tinyLabel;
            results["Subpixel and zero folders keep their names and sizes in the expandable list"] =
                outside.Visibility == Visibility.Visible && Equals(outside.Header, "地图外的项目")
                && list.ItemsSource is EverythingElseFolder[] other
                && other.Select(e => (e.Name, e.SizeText)).SequenceEqual(new[] { (hiddenTile, "1 B"), (empty, "0 KB") });
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-01-root-zh.png"));
            results["Native pointer-over state is available"] = VisualStateManager.GoToState(big, "PointerOver", false);
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-hover-zh.png"), 30);
            VisualStateManager.GoToState(big, "Normal", false);

            Loc.SetLanguage("en");
            results["English coverage and navigation labels"] = BackLabel() == "Back to overview"
                && Text("ScanCoverage") == "Scan found 7 GB · about 245 GB of used space without detail"
                && Equals(outside.Header, "Items outside the map");
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-root-en.png"));
            Loc.SetLanguage("fr");
            results["French coverage and navigation labels"] = BackLabel() == "Retour à la vue d’ensemble"
                && Text("ScanCoverage") == "7 Go trouvés par l’analyse · environ 245 Go utilisés sans détail"
                && Equals(outside.Header, "Éléments hors carte");
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-root-fr.png"));
            Loc.SetLanguage("zh");

            categories.SelectedIndex = 2;
            results["Category filter keeps the volume summary"] = canvas.Children.Count == 1
                && FindTile("照片与视频") != null && Text("ScanCoverage").Contains("245 GB");
            categories.SelectedIndex = 0;
            search.Text = "no matching fixture";
            await WaitForAsync(() => Control<TextBlock>("MapEmpty").Visibility == Visibility.Visible);
            results["Search can show an empty map"] = canvas.Children.Count == 0 && outside.Visibility == Visibility.Collapsed;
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
            results["一击打开示例资料，返回在同一位置"] = CurrentCrumb() == documents && BackLabel() == "返回上一级"
                && BackX() == BackStartX && back.IsEnabled && coverage.Visibility == Visibility.Collapsed;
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
            results["第二次返回上一级回到地图根页"] = CurrentCrumb() == store.ScopeTitle && BackLabel() == "返回总览"
                && back.IsEnabled && BackX() == BackStartX && coverage.Visibility == Visibility.Visible;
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

            stage = "overview return";
            Click(back, BackLabel());
            await WaitForAsync(() => DetailHost.Children.OfType<OverviewView>().Any());
            results["返回总览回到带浏览入口的总览"] = TxtNavOverview.Text == "总览" && mapLabel.Text == "浏览磁盘空间";
            mapButton.StartBringIntoView();
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-06-back-overview-zh.png"));

            stage = "small tile and list";
            Click(mapButton, mapLabel.Text);
            await WaitForAsync(() => FindTile(small) != null);
            outside.IsExpanded = true;
            outside.StartBringIntoView();
            await WaitForAsync(() => list.ContainerFromIndex(1) is ListViewItem);
            results["Fallback rows expose full names and sizes to accessibility"] =
                list.ContainerFromIndex(0) is ListViewItem first && list.ContainerFromIndex(1) is ListViewItem second
                && AutomationProperties.GetName(first) == hiddenTile + " · 1 B"
                && AutomationProperties.GetName(second) == empty + " · 0 KB";
            var scroll = Control<ScrollViewer>("ExplorerScroll");
            scroll.UpdateLayout();
            scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "layout-07-small-list-zh.png"));
            scroll.ChangeView(null, 0, null, true);
            var smallTile = FindTile(small)!;
            Click(smallTile, AutomationProperties.GetName(smallTile));
            await WaitForAsync(() => CurrentCrumb() == small && Control<TextBlock>("MapEmpty").Visibility == Visibility.Visible);
            results["A single activation also opens the small tile"] = BackLabel() == "返回上一级" && back.IsEnabled;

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
            results["An earlier breadcrumb navigates back to the root"] = BackLabel() == "返回总览";

            stage = "small file grouping";
            AppWindow.Resize(new(1040, 1000));
            await Task.Delay(200);
            async Task OpenTile(string name)
            {
                var button = FindTile(name) ?? throw new InvalidOperationException("Missing tile: " + name);
                button.StartBringIntoView();
                await Task.Delay(150);
                Click(button, AutomationProperties.GetName(button));
            }
            await OpenTile(documents);
            await WaitForAsync(() => FindTile(projects) != null);
            await OpenTile(projects);
            await WaitForAsync(() => FindTile("归组样本") != null);
            await OpenTile("归组样本");
            await WaitForAsync(() => canvas.Children.OfType<Button>().Any(b => b.Tag is EverythingElseFolder { IsSmallFileGroup: true }));
            var group = canvas.Children.OfType<Button>().Single(b => b.Tag is EverythingElseFolder { IsSmallFileGroup: true });
            var groupEntry = (EverythingElseFolder)group.Tag;
            var groupCheck = Control<CheckBox>("GroupSmallFilesCheck");
            var threshold = Control<TextBox>("SmallFileThreshold");
            var apply = Control<Button>("ApplyThresholdBtn");
            var members = Control<ListView>("GroupMembersList");
            var details = Control<Border>("GroupDetails");
            results["默认 1 MB：两项原始字节合计为 1 MB，恰好阈值单列"] =
                groupCheck.IsChecked == true && threshold.Text == "1" && groupEntry.NameAndSize == "其他文件（2） · 1 MB"
                && groupEntry.Bytes == 1_000_000 && FindTile("恰好.bin") != null && FindTile("子目录") != null;
            results["Legacy settings load the default grouping threshold"] =
                AppData.Load<AppSettings>("settings.json").SmallFileThresholdBytes == 1_000_000;
            group.StartBringIntoView();
            await Task.Delay(150);
            results["Group tile accepts keyboard focus"] = group.Focus(FocusState.Keyboard) && group.FocusState == FocusState.Keyboard;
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
            await WaitForAsync(() => details.Visibility == Visibility.Collapsed);
            results["Search clears stale members and file actions"] = !Control<Button>("RevealBtn").IsEnabled
                && canvas.Children.OfType<Button>().Select(b => b.Tag).OfType<EverythingElseFolder>()
                    .Single(i => i.IsSmallFileGroup).SmallFileMembers!.Count == 1;
            search.Text = "";
            categories.SelectedIndex = 1;
            results["Category filter removes the group and stale actions"] = canvas.Children.Count == 0
                && !Control<Button>("RevealBtn").IsEnabled && details.Visibility == Visibility.Collapsed;
            categories.SelectedIndex = 2;
            results["Matching category rebuilds the current group"] = canvas.Children.OfType<Button>()
                .Select(b => b.Tag).OfType<EverythingElseFolder>().Single(i => i.IsSmallFileGroup).SmallFileMembers!.Count == 2;
            categories.SelectedIndex = 0;
            threshold.Text = "0.5";
            apply.StartBringIntoView(); await Task.Delay(150); Click(apply, apply.Content.ToString()!);
            results["Adjusted threshold persists and reuses the current scan"] =
                store.Settings.SmallFileThresholdBytes == 500_000 && AppData.Load<AppSettings>("settings.json").SmallFileThresholdBytes == 500_000
                && FindTile("小乙.bin") != null;
            threshold.Text = "bad"; Click(apply, apply.Content.ToString()!);
            results["Invalid input keeps the previous threshold"] = Control<TextBlock>("ThresholdError").Visibility == Visibility.Visible
                && store.Settings.SmallFileThresholdBytes == 500_000;
            groupCheck.IsChecked = false;
            results["Disabling persists and restores individual files"] = !AppData.Load<AppSettings>("settings.json").GroupSmallFiles
                && FindTile("小甲.bin") != null && FindTile("小乙.bin") != null;
            groupCheck.IsChecked = true;
            threshold.Text = "1"; Click(apply, apply.Content.ToString()!);
            await OpenTile("子目录");
            await WaitForAsync(() => CurrentCrumb() == "子目录" && list.ItemsSource is EverythingElseFolder[] entries
                && entries.Any(i => i.SmallFileMembers?.Any(m => m.Name == "空文件.bin") == true));
            results["Child scope keeps zero-byte members in the outside list"] =
                list.ItemsSource is EverythingElseFolder[] zeroEntries && zeroEntries.Length == 1
                && zeroEntries[0].SmallFileMembers?.Single().Name == "空文件.bin";
            AppWindow.Resize(new(860, 560));
            await Task.Delay(200);
            outside.IsExpanded = true; outside.StartBringIntoView();
            await WaitForAsync(() => list.ContainerFromIndex(0) is ListViewItem);
            results["Zero-byte group is accessible outside the map at narrow width"] = outside.Visibility == Visibility.Visible
                && AutomationProperties.GetName((ListViewItem)list.ContainerFromIndex(0)) == "其他文件（1） · 0 KB";
            var zeroRow = (ListViewItem)list.ContainerFromIndex(0);
            results["Outside group can receive keyboard focus"] = zeroRow.Focus(FocusState.Keyboard);
            var zeroPeer = FrameworkElementAutomationPeer.CreatePeerForElement(zeroRow);
            if (zeroPeer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider zeroInvoke) zeroInvoke.Invoke();
            else throw new InvalidOperationException("Outside group has no invoke pattern.");
            results["Outside group opens its zero-byte member"] = details.Visibility == Visibility.Visible
                && members.Items.Count == 1 && ((EverythingElseFolder)members.Items[0]).Name == "空文件.bin";
            await view.OpenMapEntryForKeyboardProbeAsync((EverythingElseFolder)zeroRow.Content);
            await Task.Delay(200);
            results["Keyboard group opening moves focus into its details"] =
                Control<Button>("CloseGroupBtn").FocusState == FocusState.Keyboard
                || (members.ContainerFromIndex(0) is ListViewItem focusedMember && focusedMember.FocusState == FocusState.Keyboard);
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "group-narrow-zh.png"));

            if (Environment.GetCommandLineArgs().Contains("--disk-map-host-summary"))
                await SaveHostSummaryAsync(dataRoot, store.Settings.ExcludedPaths);

            EverythingElseFolder Folder(string name, EverythingElseBucket bucket, long bytes, bool partial = false)
            {
                string path = Path.Combine(root, name);
                return new(path, name, path, "", "", bucket, bytes) { IsEstimate = partial };
            }
        }
        catch (Exception ex) { results[$"Probe failure during {stage} ({ex.GetType().Name})"] = false; }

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
