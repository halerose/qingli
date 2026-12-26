#if PURGE_UX_TEST
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class MainWindow
{
    private async Task RunRefreshPerformanceProbeAsync()
    {
        var root = Environment.GetEnvironmentVariable("PURGE_TEST_DATA_ROOT");
        var output = Environment.GetEnvironmentVariable("PURGE_PERF_OUTPUT");
        var label = Environment.GetEnvironmentVariable("PURGE_PERF_LABEL") ?? "unknown";
        int largeCount = int.Parse(Environment.GetEnvironmentVariable("PURGE_PERF_LARGE_COUNT") ?? "0", CultureInfo.InvariantCulture);
        int selectedCount = int.Parse(Environment.GetEnvironmentVariable("PURGE_PERF_SELECTED") ?? "1", CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || string.IsNullOrWhiteSpace(output)
            || selectedCount is < 1 or > 3 || largeCount is < 0 or > 50000)
            throw new InvalidOperationException("An isolated test root and valid probe parameters are required.");

        string fixture = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, "shared-fixture");
        string marker = Environment.GetEnvironmentVariable("PURGE_PERF_FIXTURE_MARKER") ?? "";
        var rows = new List<string>();
        try
        {
            if (marker.Length < 20 || !File.Exists(Path.Combine(fixture, ".marker"))
                || File.ReadAllText(Path.Combine(fixture, ".marker")) != marker)
                throw new InvalidOperationException("Fixture ownership marker is missing or invalid.");
            string data = Path.Combine(fixture, "data");
            string archive = Directory.CreateDirectory(Path.Combine(fixture, "archive")).FullName;
            string readyMarker = Path.Combine(fixture, ".ready");
            bool create = !File.Exists(readyMarker);
            if (create && Directory.Exists(data)) throw new InvalidOperationException("Incomplete fixture; choose a new output directory.");
            if (create) Directory.CreateDirectory(data);
            if (Directory.EnumerateFileSystemEntries(archive).Any()) throw new InvalidOperationException("Fixture archive is not empty.");
            var entries = new List<CatalogEntry>();
            byte[] bytes = new byte[2048];
            for (int i = 0; i < 120; i++)
            {
                string dir = Path.Combine(data, $"d{i:D3}");
                if (create)
                {
                    Directory.CreateDirectory(dir);
                    for (int f = 0; f < 50; f++) File.WriteAllBytes(Path.Combine(dir, $"f{f:D3}"), bytes);
                }
                else if (!Directory.Exists(dir) || Directory.EnumerateFiles(dir).Count() != 50)
                    throw new InvalidOperationException("Shared fixture was not restored after the preceding trial.");
                entries.Add(new CatalogEntry { Key = $"fixture-{i}", DisplayNameEn = $"Fixture {i}", Tag = "safe", Mode = "folder", Paths = [dir] });
            }
            if (create) File.WriteAllText(readyMarker, marker);
            else if (File.ReadAllText(readyMarker) != marker) throw new InvalidOperationException("Invalid ready marker.");
            CacheCatalog.TestEntries = entries;
            var store = PurgeStore.Shared;
            for (int i = 0; i < largeCount; i++)
                store.LargeFileItems.Add(new LargeFileItem { FullPath = Path.Combine(fixture, $"large-{i:D5}.dat"),
                    Name = $"large-{i:D5}.dat", FolderDisplay = fixture, Bytes = 1,
                    LastModified = DateTime.UnixEpoch, Category = LargeFileCategory.Other });

            for (int trial = 1; trial <= 4; trial++)
            {
                await store.ScanAppCachesAsync(); // Identical warm scan before each trial.
                if (store.CacheItems.Count != 120) throw new InvalidOperationException("Warm scan missed fixture entries.");
                foreach (var item in store.CacheItems.Where(i => entries.Take(selectedCount).Contains(i.Entry))) item.IsSelected = true;
                store.DismissCelebration();
                // A changed unselected cache must still be discovered by the post-clean scan.
                File.WriteAllBytes(Path.Combine(entries[119].Paths[0], "changed"), new byte[4096]);
                var sw = new Stopwatch();
                long refreshing = -1, ready = -1, visible = -1, scanSaveTicks = 0;
                int calls = 0, scanSaves = 0, driveVersion = store.DriveCatalogVersion;
                FileDeleter.TestMoveDetailed = path =>
                {
                    calls++;
                    Directory.Move(path, Path.Combine(archive, Path.GetFileName(path)));
                    return new RecycleBin.MoveResult(0, false, false);
                };
                RecycleBin.TestEmptyAsync = _ => throw new InvalidOperationException("Auto-empty is retired");
                AppData.TestSaveObserver = (name, ticks) => { if (name == "scan-cache.json") { scanSaves++; scanSaveTicks += ticks; } };
                PropertyChangedEventHandler observer = (_, e) =>
                {
                    if (e.PropertyName == nameof(PurgeStore.ActiveClean) && store.ActiveClean is { } run)
                        run.Observer = s => { if (s.Stage == CleanStage.Refreshing && refreshing < 0) refreshing = sw.ElapsedTicks; };
                    if (e.PropertyName == nameof(PurgeStore.LastCleanOutcome)) ready = sw.ElapsedTicks;
                    if (e.PropertyName == nameof(PurgeStore.ShowCelebration) && store.ShowCelebration && CelebrationControl.Visibility == Visibility.Visible)
                        visible = sw.ElapsedTicks;
                };
                store.PropertyChanged += observer;
                sw.Start();
                var outcome = await store.CleanSelectedAsync();
                long done = sw.ElapsedTicks;
                store.PropertyChanged -= observer;
                AppData.TestSaveObserver = null;
                if (outcome is null || outcome.MovedCount != selectedCount || outcome.Failures.Count != 0
                    || outcome.Action != CleanAction.RecycleBin || outcome.RecycleBinEmptyRequested || outcome.RecycleBinEmptied
                    || calls != selectedCount
                    || visible < ready || ready < refreshing || refreshing < 0 || store.CachePhase != ScanPhase.Done
                    || store.CacheItems.Count != 120 - selectedCount
                    || store.CacheItems.Single(i => i.Entry == entries[119]).Bytes != 50 * 2048 + 4096
                    || entries.Take(selectedCount).Any(e => Directory.Exists(e.Paths[0]))
                    || store.LargeFileItems.Count != largeCount)
                    throw new InvalidOperationException("Cleanup, full rescan, list or visible result was incorrect.");
                double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
                string F(double n) => n.ToString("F3", CultureInfo.InvariantCulture);
                rows.Add(string.Join(',', label, largeCount, selectedCount, trial, calls, scanSaves,
                    store.DriveCatalogVersion - driveVersion, F(Ms(scanSaveTicks)), F(Ms(refreshing)), F(Ms(ready)),
                    F(Ms(visible)), F(Ms(visible - refreshing)), F(Ms(visible - ready)), F(Ms(done))));
                foreach (var entry in entries.Take(selectedCount))
                    Directory.Move(Path.Combine(archive, Path.GetFileName(entry.Paths[0])), entry.Paths[0]);
                File.Delete(Path.Combine(entries[119].Paths[0], "changed"));
            }
            File.AppendAllLines(output, rows);
        }
        catch (Exception ex) { File.WriteAllText(output + ".error", ex.ToString()); Environment.ExitCode = 1; }
        finally
        {
            CacheCatalog.TestEntries = null;
            FileDeleter.TestMoveDetailed = null;
            RecycleBin.TestEmptyAsync = null;
            AppData.TestSaveObserver = null;
        }
        Environment.Exit(Environment.ExitCode);
    }
}
#endif
