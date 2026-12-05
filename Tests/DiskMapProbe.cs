#if PURGE_UX_TEST
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.UI.Xaml;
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
        var results = new Dictionary<string, bool>();
        try
        {
            await Task.Delay(300);
            var store = PurgeStore.Shared;
            var dataRoot = AppData.Folder;
            var fixture = Directory.CreateDirectory(Path.Combine(dataRoot, "disk-map-" + Guid.NewGuid().ToString("N")));
            await File.WriteAllTextAsync(Path.Combine(fixture.FullName, "sample.txt"), "fixture");
            ThemeBrushes.ApplyAppearance("dark", this);
            AppWindow.Resize(new(1040, 870));
            Loc.SetLanguage("zh");
            store.DiskTotal = total;
            store.DiskFree = total - used;
            store.EverythingElseFolders.Add(Folder("Installed apps", EverythingElseBucket.ManagedInApps, 4_200_000_000, estimate: true));
            store.EverythingElseFolders.Add(Folder("Personal files", EverythingElseBucket.YourFiles, 1_400_000_000));
            store.EverythingElseFolders.Add(Folder("Windows", EverythingElseBucket.ManagedByWindows, 717_000_000, estimate: true));
            InvokeButton(NavOverview);
            await Task.Delay(150);
            var overview = DetailHost.Children.OfType<OverviewView>().Single();
            var mapLabel = (TextBlock)overview.FindName("TxtEverythingTitle");
            DependencyObject mapEntry = mapLabel;
            while (mapEntry is not Button)
                mapEntry = VisualTreeHelper.GetParent(mapEntry) ?? throw new InvalidOperationException("Missing map entry.");
            var mapButton = (Button)mapEntry;
            mapButton.StartBringIntoView();
            await Task.Delay(250);
            InvokeButton(mapButton);
            await Task.Delay(350);

            var view = DetailHost.Children.OfType<EverythingElseView>().Single();
            T Control<T>(string name) where T : FrameworkElement => (T)view.FindName(name);
            string Text(string name) => Control<TextBlock>(name).Text;
            var canvas = Control<Canvas>("TreemapCanvas");
            var coverage = Control<StackPanel>("RootCoverage");
            var categories = Control<ComboBox>("BucketPicker");
            var search = Control<TextBox>("FolderSearch");

            results["入口实测　总览 → 浏览磁盘空间"] = TxtNavOverview.Text == "总览"
                && mapLabel.Text == "浏览磁盘空间" && Text("PageTitle") == "浏览磁盘空间";
            results["Used and available are separate from scan detail"] = store.DiskUsed == used
                && store.DiskUsed + store.DiskFree == store.DiskTotal
                && store.EverythingElseFolders.Sum(e => e.Bytes) == found && used - found == 245_000_000_000
                && Text("VolumeUsage") == "已用 251 GB · 可用 23.6 GB · 总容量 275 GB"
                && Text("ScanCoverage") == "已扫描到 6.3 GB · 约 245 GB 已用空间缺少明细";
            results["Category totals retain partial size indicators"] = Text("Bucket1Size") == "≈ 4.2 GB"
                && Text("Bucket2Size") == "1.4 GB" && Text("Bucket3Size") == "0 KB" && Text("Bucket4Size") == "≈ 717 MB";
            var tiles = canvas.Children.OfType<Border>().ToArray();
            results["Only the three entries occupy the map and each tile fits a label"] = tiles.Length == 3
                && tiles.All(t => t.Tag is EverythingElseFolder && t.Width > 80 && t.Height > 58)
                && tiles.Sum(t => t.Width * t.Height) > canvas.ActualWidth * canvas.ActualHeight * 0.9
                && coverage.Visibility == Visibility.Visible && categories.Items.Count == 5;
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "disk-map-zh.png"));

            Loc.SetLanguage("en");
            results["English coverage wording"] = Text("ScanCoverage") == "Scan found 6.3 GB · ≈ 245 GB of used space without detail";
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "disk-map-en.png"));
            Loc.SetLanguage("fr");
            results["French coverage wording and units"] = Text("ScanCoverage") == "6,3 Go trouvés par l’analyse · ≈ 245 Go utilisés sans détail";
            await SaveDiskMapImageAsync(RootGrid, Path.Combine(dataRoot, "disk-map-fr.png"));
            Loc.SetLanguage("en");

            categories.SelectedIndex = 2;
            results["Category filter leaves the disk coverage summary intact"] = canvas.Children.Count == 1
                && ((Border)canvas.Children[0]).Tag is EverythingElseFolder { Bucket: EverythingElseBucket.YourFiles }
                && Text("ScanCoverage").Contains("245 GB");
            categories.SelectedIndex = 0;

            store.DiskFree = total - 1_000_000_000;
            Loc.SetLanguage("fr");
            results["Logical sizes above used space never show a negative difference"] = Text("ScanCoverage") == "6,3 Go trouvés par l’analyse";
            store.DiskFree = total - used;
            Loc.SetLanguage("en");
            store.EverythingElseFolders[0] = store.EverythingElseFolders[0] with { Id = fixture.FullName, FullPath = fixture.FullName };
            search.Text = "Installed apps";
            await Task.Delay(100);
            InvokeButton(Control<Button>("ExploreBtn"));
            await Task.Delay(300);
            results["Folder drilldown lists the real child and hides the volume summary"] = coverage.Visibility == Visibility.Collapsed
                && canvas.Children.Count == 1
                && ((Border)canvas.Children[0]).Tag is EverythingElseFolder { Name: "sample.txt", IsEstimate: false };
            search.Text = "no matching fixture";
            await Task.Delay(100);
            results["Search can show an empty map without a synthetic tile"] = canvas.Children.Count == 0
                && Control<TextBlock>("MapEmpty").Visibility == Visibility.Visible;

            if (Environment.GetCommandLineArgs().Contains("--disk-map-host-summary"))
            {
                var drive = new DriveInfo("C");
                long diskTotal = drive.TotalSize, available = drive.AvailableFreeSpace, volumeFree = drive.TotalFreeSpace;
                var entries = await EverythingElseScanner.MeasureAsync(new PathScope([drive.RootDirectory.FullName], store.Settings.ExcludedPaths));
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

            EverythingElseFolder Folder(string name, EverythingElseBucket bucket, long bytes, bool estimate = false)
            {
                string path = Path.Combine(@"C:\Disk Map Fixture", name);
                return new(path, name, path, "", "", bucket, bytes) { IsEstimate = estimate };
            }
        }
        catch (Exception ex) { results["Probe failure: " + ex.GetType().Name] = false; }

        await File.WriteAllLinesAsync(Path.Combine(AppData.Folder, "disk-map-probe.txt"),
            results.Select(r => (r.Value ? "PASS " : "FAIL ") + r.Key));
        Environment.ExitCode = results.Values.All(passed => passed) ? 0 : 1;
        Close();
    }

    private static void InvokeButton(Button button)
    {
        if (button.Visibility != Visibility.Visible || !button.IsEnabled
            || FrameworkElementAutomationPeer.CreatePeerForElement(button)?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke)
            throw new InvalidOperationException("Button is unavailable.");
        invoke.Invoke();
    }

    private static async Task SaveDiskMapImageAsync(UIElement view, string path)
    {
        await Task.Delay(100);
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
