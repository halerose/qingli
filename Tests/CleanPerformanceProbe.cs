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
    private async Task RunCleanPerformanceProbeAsync()
    {
        var store = PurgeStore.Shared;
        var output = Environment.GetEnvironmentVariable("PURGE_PERF_OUTPUT") ?? throw new InvalidOperationException("Output required");
        var label = Environment.GetEnvironmentVariable("PURGE_PERF_LABEL") ?? "unknown";
        string fixture = Path.Combine(AppData.Folder, "performance-fixture");
        var rows = new List<string>();
        try
        {
            if (Directory.Exists(fixture)) throw new InvalidOperationException("Fixture directory must be new");
            if (!store.HasActiveDrives) throw new InvalidOperationException("No active guest drive");
            for (int trial = 1; trial <= 3; trial++)
            {
                string data = Directory.CreateDirectory(Path.Combine(fixture, "data")).FullName;
                string archive = Directory.CreateDirectory(Path.Combine(fixture, "archive")).FullName;
                var entries = new List<CatalogEntry>();
                for (int i = 0; i < 40; i++)
                {
                    string dir = Directory.CreateDirectory(Path.Combine(data, $"d{i:D2}")).FullName;
                    for (int f = 0; f < 100; f++) File.WriteAllBytes(Path.Combine(dir, $"f{f:D3}"), new byte[1024]);
                    entries.Add(new CatalogEntry { Key = $"fixture-{i}", DisplayNameEn = "Fixture", Tag = "safe", Mode = "folder", Paths = [dir] });
                }
                CacheCatalog.TestEntries = entries;
                store.CacheItems.Clear();
                store.CacheItems.Add(new CacheItem { Entry = entries[0], Paths = entries[0].Paths, Bytes = 102400,
                    LastModified = DateTime.Now, IsSelected = true });
                store.TestPublishCleanSlot(CleanCategory.AppCaches);
                store.ShowCelebration = false;
                var sw = new Stopwatch();
                long first = -1, measuring = 0, measureStart = 0, shell = 0, empty = 0, refreshing = -1, visible = -1;
                int calls = 0, driveVersion = store.DriveCatalogVersion;
                FileDeleter.TestMoveDetailed = path =>
                {
                    long start = sw.ElapsedTicks; calls++;
                    Directory.Move(path, Path.Combine(archive, "selected"));
                    shell += sw.ElapsedTicks - start;
                    return new RecycleBin.MoveResult(0, false, false);
                };
                RecycleBin.TestEmptyAsync = _ => throw new InvalidOperationException("Auto-empty is retired");
                PropertyChangedEventHandler observer = (_, e) =>
                {
                    if (e.PropertyName == nameof(PurgeStore.ActiveClean) && store.ActiveClean is { } run)
                        run.Observer = s =>
                        {
                            long now = sw.ElapsedTicks;
                            if (first < 0 && s.Stage == CleanStage.Cleaning && s.Title.Length > 0) first = now;
                            if (s.Stage == CleanStage.Measuring) measureStart = now;
                            if (s.Stage == CleanStage.Recycling && measureStart != 0) { measuring += now - measureStart; measureStart = 0; }
                            if (s.Stage == CleanStage.Refreshing && refreshing < 0) refreshing = now;
                        };
                    if (e.PropertyName == nameof(PurgeStore.ShowCelebration) && store.ShowCelebration && CelebrationControl.Visibility == Visibility.Visible)
                        visible = sw.ElapsedTicks;
                };
                store.PropertyChanged += observer;
                sw.Start();
                var outcome = await store.CleanSelectedAsync();
                long done = sw.ElapsedTicks;
                store.PropertyChanged -= observer;
                if (outcome is not { MovedCount: 1, RecycleBinEmptied: false, RecycleBinEmptyRequested: false,
                        Action: CleanAction.RecycleBin } || calls != 1 || visible < 0)
                    throw new InvalidOperationException("Cleanup or result visibility was not confirmed.");
                double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
                string F(double n) => n.ToString("F3", CultureInfo.InvariantCulture);
                rows.Add(string.Join(',', label, trial, calls, store.DriveCatalogVersion - driveVersion, F(Ms(first)),
                    F(Ms(measuring)), F(Ms(shell)), F(Ms(empty)), F(Ms(refreshing)), F(Ms(visible)), F(Ms(done))));
                Directory.Delete(fixture, true);
            }
            File.AppendAllLines(output, rows);
            Environment.Exit(0);
        }
        catch (Exception ex) { File.WriteAllText(output + ".error", ex.ToString()); Environment.Exit(1); }
        finally { CacheCatalog.TestEntries = null; FileDeleter.TestMoveDetailed = null; RecycleBin.TestEmptyAsync = null; }
    }
}
#endif
