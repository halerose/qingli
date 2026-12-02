#if PURGE_UX_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views
{
public sealed partial class MainWindow
{
    private async Task RunCleanProgressProbeAsync()
    {
        var store = PurgeStore.Shared;
        var results = new List<string>();
        void Check(bool passed, string label) => results.Add((passed ? "PASS " : "FAIL ") + label);
        try
        {
            await Task.Delay(300);
            Loc.SetLanguage("zh");
            var sidebar = (Grid)VisualTreeHelper.GetParent(BtnOpenRecycleBin);
            var navigation = sidebar.Children.OfType<ScrollViewer>().Single();
            var origin = new Windows.Foundation.Point();
            double navigationBottom = navigation.TransformToVisual(sidebar).TransformPoint(origin).Y + navigation.ActualHeight;
            double recycleBinTop = BtnOpenRecycleBin.TransformToVisual(sidebar).TransformPoint(origin).Y;
            Check(navigationBottom <= recycleBinTop, "Recycle Bin stays below the sidebar navigation");

            var content = (Grid)VisualTreeHelper.GetParent(DetailHost);
            int pageRow = Grid.GetRow(DetailHost);
            Check(content.RowDefinitions[pageRow].Height.IsStar && pageRow == Grid.GetRow(CleanupProgress),
                "Page and cleanup card share the fill-height viewport");
            Check(CleanupProgress.Visibility == Visibility.Collapsed, "Cleanup card stays hidden while idle");
            VerifySafeCleanEstimate(store, Check);
            await CleanupProgress.VerifyProgressAsync(store, DetailHost, Check);

            // A scope with no allowed roots makes every fixture ineligible for moving.
            var scope = new PathScope([]);
            var folder = Directory.CreateTempSubdirectory("Purge-clean-progress-");
            var paths = Enumerable.Range(0, 300).Select(i => Path.Combine(folder.FullName, i + ".txt")).ToArray();
            try
            {
                foreach (var path in paths) File.WriteAllText(path, "fixture");
                var cache = new CacheItem { Entry = new() { DisplayNameEn = "Fixture", Mode = "contents" },
                    Paths = [folder.FullName], Bytes = 0, LastModified = DateTime.Now };
                var batch = new CleanProgress(3);
                var cached = await FileDeleter.CleanAsync([cache], scope: scope, run: batch);
                Check(batch.Snapshot is { Processed: 1, CacheTarget: 300 } && cached.MovedCount == 0
                    && cached.Failures.Count == 300, "Single cache rule containing 300 excluded targets");
                var direct = await FileDeleter.CleanPathsAsync([("Missing", Path.Combine(folder.FullName, "missing")),
                    ("Invalid", "\0")], scope: scope, run: batch);
                Check(batch.Snapshot is { Total: 3, Processed: 3 } && direct.MovedCount == 0 && direct.Failures.Count == 1,
                    "Mixed batches count missing and failed paths once");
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

    private void VerifySafeCleanEstimate(PurgeStore store, Action<bool, string> check)
    {
        var overview = DetailHost.Children.OfType<OverviewView>().Single();
        var button = (Button)overview.FindName("BtnCleanSafe");
        var safeCache = new CacheItem
        {
            Entry = new() { Tag = "safe" }, Paths = [], Bytes = 3_500_000_000, LastModified = DateTime.Now
        };
        bool wasAutoEmpty = store.AutoEmptyRecycleBin;
        var cachePhase = store.CachePhase;
        var devPhase = store.DevPhase;
        try
        {
            store.CacheItems.Add(safeCache);
            store.SetAutoEmptyRecycleBin(false);
            check(Equals(button.Content, "清理安全项目（3.5 GB）"), "Safe cleanup button shows its estimate");
            store.SetAutoEmptyRecycleBin(true);
            check(Equals(button.Content, "清理并清空回收站（3.5 GB）"), "Auto-empty button keeps the estimate in Chinese");
            Loc.SetLanguage("en");
            check(Equals(button.Content, "Clean + empty Recycle Bin (3.5 GB)"), "Auto-empty estimate in English");
            Loc.SetLanguage("fr");
            check(Equals(button.Content, "Nettoyer + vider la Corbeille (3,5 Go)"), "Auto-empty estimate in French");
            store.CacheItems.Remove(safeCache);
            Loc.SetLanguage("zh");
            check(Equals(button.Content, "清理并清空回收站") && !button.IsEnabled, "Estimate is unavailable before scanning");
            store.CachePhase = ScanPhase.Done;
            store.DevPhase = ScanPhase.Done;
            check(Equals(button.Content, "清理并清空回收站（0 KB）") && !button.IsEnabled,
                "Completed scan shows a zero estimate without enabling cleanup");
        }
        finally
        {
            store.CacheItems.Remove(safeCache);
            store.CachePhase = cachePhase;
            store.DevPhase = devPhase;
            store.SetAutoEmptyRecycleBin(wasAutoEmpty);
            Loc.SetLanguage("zh");
        }
    }
}
}

namespace PurgeWin.Controls
{
public sealed partial class CleanProgressFlyout
{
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
        items.MoveNext();
        RefreshProgress();
        check(ProgressBar.Value == 2, "Last item settled");
        foreach (var phase in new[] { CleanStage.EmptyingBin, CleanStage.Refreshing })
        {
            run.SetStage(phase);
            RefreshProgress();
            check(ProgressBar.IsIndeterminate && ProgressCount.Visibility == Visibility.Collapsed, phase.ToString());
        }
        store.ActiveClean = null;
        await Task.Delay(100);
        check(Visibility == Visibility.Collapsed && !_refreshTimer.IsEnabled, "Progress cleared");

        store.ActiveClean = new CleanProgress(1);
        await Task.Delay(450);
        check(entrances == 2 * expectedAnimations, "A separate cleanup can enter again");
        store.ActiveClean = null;
    }
}
}
#endif
