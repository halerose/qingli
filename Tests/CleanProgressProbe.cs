#if PURGE_UX_TEST
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
    private async Task RunCleanProgressProbeAsync()
    {
        var store = PurgeStore.Shared;
        var results = new List<string>();
        void Check(bool passed, string label) => results.Add((passed ? "PASS " : "FAIL ") + label);
        try
        {
            await Task.Delay(300);
            Loc.SetLanguage("zh");
            for (int i = 0; i < 50 && VisualTreeHelper.GetParent(BtnOpenRecycleBin) is null; i++) await Task.Delay(100);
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
            await VerifyEmptyingAsync(store, Check);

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
                    var subtitle = (TextBlock)resultView.FindName("TxtSubtitle");
                    Check(subtitle.Text.Contains("跳过 1 项") && subtitle.Text.Contains("失败 1 项"),
                        "Chinese result distinguishes skipped and failed targets");
                    Loc.SetLanguage("en");
                    Check(subtitle.Text.Contains("1 skipped") && subtitle.Text.Contains("1 failed"), "English result distinguishes outcomes");
                    Loc.SetLanguage("fr");
                    Check(subtitle.Text.Contains("1 ignoré") && subtitle.Text.Contains("1 échec"), "French result distinguishes outcomes");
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
                    Check(outsidePlan.Targets.Count == 1 && outsideResult.Failures.Count == 2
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

    private async Task VerifyEmptyingAsync(PurgeStore store, Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory("Purge-empty-probe-");
        bool autoEmpty = store.AutoEmptyRecycleBin;
        try
        {
            store.SetAutoEmptyRecycleBin(true);
            FileDeleter.TestMove = path => { File.Delete(path); return null; };
            async Task<CleanOutcome?> CleanFixture(string name)
            {
                string path = Path.Combine(folder.FullName, name);
                File.WriteAllText(path, "fixture");
                return await store.CleanFixtureAsync(path);
            }

            RecycleBin.TestEmptyAsync = _ => Task.FromResult(new TrashActionResult(1, []));
            var quick = await CleanFixture("quick");
            var subtitle = (TextBlock)CelebrationControl.FindName("TxtSubtitle");
            check(quick is { RecycleBinEmptyRequested: true, RecycleBinEmptied: true }
                && store.ShowCelebration && subtitle.Text.Contains("回收站已彻底清空"), "Fast automatic empty leaves the actual success in the result");
            store.DismissCelebration();

            var pending = new TaskCompletionSource<TrashActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            RecycleBin.TestEmptyAsync = _ => pending.Task;
            var slow = CleanFixture("slow");
            for (int i = 0; i < 100 && store.ActiveClean?.Snapshot.Stage != CleanStage.EmptyingBin; i++) await Task.Delay(20);
            await Task.Delay(400);
            check(!slow.IsCompleted && CleanupProgress.IsEmptyingVisible(), "Long automatic empty stays visible without invented progress");
            pending.SetResult(new TrashActionResult(1, []));
            var slowResult = await slow;
            check(slowResult?.RecycleBinEmptied == true, "Long automatic empty returns the real success");
            store.DismissCelebration();

            RecycleBin.TestEmptyAsync = _ => Task.FromResult(new TrashActionResult(0, ["fixture failure"]));
            var failed = await CleanFixture("failure");
            check(failed is { RecycleBinEmptyRequested: true, RecycleBinEmptied: false }
                && failed.Failures.Any(f => f.Reason == "fixture failure")
                && subtitle.Text.Contains("请查看回收站结果"), "Automatic empty failure remains a failure in the result");
            store.DismissCelebration();

            FileDeleter.TestMove = _ => "fixture refusal";
            RecycleBin.TestEmptyAsync = _ => throw new InvalidOperationException("Empty must not run without a move");
            var noMove = await CleanFixture("no-move");
            check(noMove is { MovedCount: 0, RecycleBinEmptyRequested: false, RecycleBinEmptied: false }
                && noMove.Failures.Count > 0 && !subtitle.Text.Contains("回收站已彻底清空"),
                "Failed cleanup does not pretend the Recycle Bin was emptied");
            store.DismissCelebration();
            FileDeleter.TestMove = path => { File.Delete(path); return null; };

            var directPending = new TaskCompletionSource<TrashActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            RecycleBin.TestEmptyAsync = _ => directPending.Task;
            var direct = store.ActOnTrashAsync(false);
            await Task.Delay(400);
            check(!direct.IsCompleted && CleanupProgress.IsEmptyingVisible(), "Standalone empty uses the same visible busy state");
            directPending.SetResult(new TrashActionResult(0, []));
            await direct;
            check(store.TrashActionMessage == "此范围的回收站内没有可清空的项目。" && store.ActiveClean is null,
                "Standalone empty preserves the no-items result and clears progress");

            RecycleBin.TestEmptyAsync = _ => Task.FromResult(new TrashActionResult(1, []));
            var directSuccess = await store.ActOnTrashAsync(false);
            check(directSuccess?.Requested == 1 && store.TrashActionMessage == "此范围的回收站已清空。",
                "Fast standalone success reports the actual result");

            RecycleBin.TestEmptyAsync = _ => Task.FromResult(new TrashActionResult(0, ["fixture failure"]));
            var directFailure = await store.ActOnTrashAsync(false);
            check(directFailure?.Failures.Count == 1 && store.TrashActionMessage.Contains("部分完成"), "Standalone failure remains visible");
        }
        finally
        {
            FileDeleter.TestMove = null;
            RecycleBin.TestEmptyAsync = null;
            store.SetAutoEmptyRecycleBin(autoEmpty);
            store.DismissCelebration();
            foreach (var file in folder.GetFiles()) file.Delete();
            folder.Delete();
        }
    }
}
}

namespace PurgeWin.ViewModels
{
public sealed partial class PurgeStore
{
    internal Task<CleanOutcome?> CleanFixtureAsync(string path) => RunCleanAsync([], [("Fixture", path)], "manual");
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
        run.SetEmptyingResult(true);
        check(ProgressHint.Text == "回收站已清空 · 正在刷新结果", "Fast success is retained during refresh");
        run.SetStage(CleanStage.EmptyingBin);
        run.SetEmptyingResult(false);
        check(ProgressHint.Text == "回收站未能完全清空 · 正在刷新结果", "Emptying failure is retained during refresh");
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
