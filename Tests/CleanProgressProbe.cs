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
            await VerifyRefreshAfterMixedCleanAsync(store, Check);
            await VerifyRunningConfirmationAsync(Check);
            await VerifyEntryPointsAsync(store, Check);
            await VerifyMixedResultsAsync(store, Check);
            await VerifyGpuResultsAsync(Check);
            await VerifyResultLayoutAsync(store, Check);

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
            store.RefreshAllFilteredViews();
            store.DismissCelebration();
            folder.Delete(true);
        }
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
        bool hasExitOption = false, overviewDefault = false;
        try
        {
            store.CacheItems.Add(cache); store.DevItems.Add(dev);
            store.LargeFileItems.Add(large); store.OneDriveItems.Add(cloud);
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
                overviewDefault = dlg.DefaultButton == ContentDialogButton.Secondary && dlg.PrimaryButtonText == "请求退出并清理"
                    && dlg.SecondaryButtonText == "不关闭，继续清理" && dlg.CloseButtonText == "取消";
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
            await Invoke(AppTab.Overview, "BtnCleanSafe");
            check(dialogs == 3 && seenKeys.Contains("chrome") && seenKeys.Contains("dev-vscode") && hasExitOption && overviewDefault,
                "Overview action shows the same list with continue as default");
            await Invoke(AppTab.LargeFiles, "CleanSelectedBtn");
            check(dialogs == 4 && seenKeys.Length == 0 && !hasExitOption, "Large Files has no exit action without associations");
            await Invoke(AppTab.OneDrive, "CleanSelectedBtn");
            check(dialogs == 5 && seenKeys.Length == 0 && !hasExitOption && closes == 0,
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
            var summary = (TextBlock)CelebrationControl.FindName("TxtSkippedSummary");
            var detail = (TextBlock)CelebrationControl.FindName("TxtFailureDetails");
            var details = (Expander)CelebrationControl.FindName("FailureDetails");
            check(summary.Text.Contains("Google Chrome") && summary.Text.Contains("31 项未清理")
                && !summary.Text.Contains("0x7C") && !summary.Text.Contains("fixture-") && !details.IsExpanded,
                "Chinese summary groups failures by source without codes or paths and starts collapsed");
            check(detail.Text.Contains(files[0]) && detail.Text.Contains("0x7C"), "Expandable details preserve paths and codes");
            Loc.SetLanguage("en");
            check(summary.Text.Contains("31 not cleaned") && !summary.Text.Contains("0x7C"), "English summary is concise");
            Loc.SetLanguage("fr");
            check(summary.Text.Contains("31 non nettoyé") && !summary.Text.Contains("0x7C"), "French summary is concise");
            var oldHistory = System.Text.Json.JsonSerializer.Deserialize<HistoryLog>("{\"Entries\":[{\"Skipped\":[\"old detail\"]}]}");
            var newHistory = System.Text.Json.JsonSerializer.Deserialize<HistoryLog>(System.Text.Json.JsonSerializer.Serialize(new HistoryLog
                { Entries = [new HistoryEntry { Failures = result.Failures.ToList(), SkippedCount = 22, FailedCount = 5 }] }));
            check(oldHistory?.Entries[0].Skipped.Single() == "old detail" && oldHistory.Entries[0].Failures.Count == 0
                && newHistory?.Entries[0].Failures.Count(f => f.WindowsErrorCode == 0x7C) == 8
                && newHistory.Entries[0].SkippedCount == 22 && newHistory.Entries[0].FailedCount == 5,
                "Old history loads and new history retains structured error codes");
            var partial = new CleanFailure("folder", "", CleanFailureKind.MoveError, 0x7C,
                "Google Chrome", "chrome", true, true);
            check(CleanResultText.Summary([partial]).Contains("partie"), "A failed folder move can be reported as possibly partial");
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
        issues.Add(new CleanFailure(@"C:\fixture\gpu-folder", "", CleanFailureKind.MoveError, 0x7C, "显卡驱动缓存", "gpu-driver-cache", true, true));
        issues.Add(new CleanFailure(@"C:\fixture\temp", "", CleanFailureKind.MoveError, 0x7C, "临时文件", "user-temp", true));
        var result = new CleanOutcome(287_000_000, 99, [], issues, true, true, 22, 5);
        try
        {
            Loc.SetLanguage("zh");
            store.LastCleanOutcome = result;
            store.ShowCelebration = true;
            var summary = (TextBlock)CelebrationControl.FindName("TxtSkippedSummary");
            var counts = (TextBlock)CelebrationControl.FindName("TxtItemCount");
            var status = (TextBlock)CelebrationControl.FindName("TxtStatus");
            var details = (Expander)CelebrationControl.FindName("FailureDetails");
            var subtitle = (TextBlock)CelebrationControl.FindName("TxtSubtitle");
            check(counts.Text.Contains("已清理 99 项") && counts.Text.Contains("跳过 22 项") && counts.Text.Contains("未清理 5 项")
                && status.Text == "回收站已清空。" && subtitle.Text.Contains("估算") && summary.Text.Contains("22 项因占用跳过")
                && summary.Text.Contains("部分文件可能已移入") && !summary.Text.Contains("0x7C") && !details.IsExpanded,
                "Mixed result separates estimated size, nonzero counts, partial outcomes and successful bin emptying");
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
            await Capture("task59-mixed-collapsed.png");
            details.IsExpanded = true;
            await Capture("task59-mixed-expanded.png");
            check(((TextBlock)CelebrationControl.FindName("TxtFailureDetails")).Text.Contains(@"C:\fixture\gpu-folder")
                && ((TextBlock)CelebrationControl.FindName("TxtFailureDetails")).Text.Contains("0x7C"), "Expanded details contain paths and error codes");
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                CelebrationControl.RequestedTheme = theme;
                CelebrationControl.Width = 360;
                details.IsExpanded = false;
                await Capture($"task59-{theme}-narrow.png");
                check(CelebrationControl.ActualWidth <= 360 && summary.ActualWidth > 0 && counts.ActualWidth > 0,
                    $"{theme} narrow result remains laid out");
            }
            foreach (var lang in new[] { "en", "fr", "zh" })
            {
                Loc.SetLanguage(lang);
                await Capture($"task59-{lang}-narrow.png");
                string expectedSource = lang switch { "en" => "Graphics driver cache", "fr" => "Cache du pilote graphique", _ => "显卡驱动缓存" };
                string expectedCount = lang switch { "en" => "99 items cleaned", "fr" => "99 éléments nettoyés", _ => "已清理 99 项" };
                check(!details.IsExpanded && summary.Text.Contains(expectedSource) && counts.Text.Contains(expectedCount)
                    && !summary.Text.Contains("0x7C") && status.Text.Length > 0,
                    $"{lang} uses the collapsed localized summary");
            }
            store.ShowCelebration = false;
            store.LastCleanOutcome = new CleanOutcome(0, 0, [], [new("locked", "", CleanFailureKind.SharingSkipped, 0x20)], SkippedCount: 1, FailedCount: 0);
            store.ShowCelebration = true;
            check(counts.Text == "跳过 1 项" && subtitle.Text.Contains("没有项目") && ((TextBlock)CelebrationControl.FindName("TxtFreedBytes")).Visibility == Visibility.Collapsed,
                "All skipped shows no success icon or misleading size");
            store.ShowCelebration = false;
            store.LastCleanOutcome = new CleanOutcome(0, 0, [], [new("failed", "error")], SkippedCount: 0, FailedCount: 1);
            store.ShowCelebration = true;
            check(counts.Text == "未清理 1 项" && subtitle.Text.Contains("没有项目"), "All failed is not presented as success");
            store.ShowCelebration = false;
            store.LastCleanOutcome = new CleanOutcome(100, 1, [], []);
            store.ShowCelebration = true;
            check(subtitle.Text.Contains("尚未释放") && status.Visibility == Visibility.Collapsed, "Recycle Bin-only result does not claim released space");
        }
        finally { CelebrationControl.Width = double.NaN; CelebrationControl.RequestedTheme = ElementTheme.Default; store.ShowCelebration = false; store.LastCleanOutcome = null; Loc.SetLanguage("zh"); }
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
            var subtitle = (TextBlock)CelebrationControl.FindName("TxtStatus");
            check(quick is { RecycleBinEmptyRequested: true, RecycleBinEmptied: true }
                && store.ShowCelebration && subtitle.Text.Contains("回收站已清空"), "Fast automatic empty leaves the actual success in the result");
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
                && subtitle.Text.Contains("回收站未能完全清空"), "Automatic empty failure remains a failure in the result");
            store.DismissCelebration();

            FileDeleter.TestMove = _ => "fixture refusal";
            RecycleBin.TestEmptyAsync = _ => throw new InvalidOperationException("Empty must not run without a move");
            var noMove = await CleanFixture("no-move");
            check(noMove is { MovedCount: 0, RecycleBinEmptyRequested: false, RecycleBinEmptied: false }
                && noMove.Failures.Count > 0 && subtitle.Visibility == Visibility.Collapsed,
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
