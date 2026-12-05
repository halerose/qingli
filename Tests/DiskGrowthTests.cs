using PurgeWin.Services;

internal static class DiskGrowthTests
{
    public static async Task Run(Action<string, bool> check)
    {
        var temp = Path.Combine(Path.GetTempPath(), "PurgeGrowth_" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(temp, "Disk");
        var data = Path.Combine(root, "PurgeData");
        var scope = new PathScope([root], [Path.Combine(root, "Keep")]);
        var service = new DiskGrowth(() => data, _ => "fixture-volume", folderEntryLimit: 20);
        var visible = Directory.CreateDirectory(Path.Combine(root, "Visible", "a", "b", "c")).FullName;
        var keep = Directory.CreateDirectory(Path.Combine(root, "Keep")).FullName;
        var large = Directory.CreateDirectory(Path.Combine(root, "TooMany")).FullName;
        for (int i = 0; i < 21; i++) File.WriteAllBytes(Path.Combine(large, i.ToString()), [0]);
        File.WriteAllBytes(Path.Combine(visible, "original.bin"), new byte[100]);
        File.WriteAllBytes(Path.Combine(keep, "excluded.bin"), new byte[400]);
        try
        {
            var first = await service.ScanAsync(root, scope, default);
            check("First disk growth scan saves a baseline without showing growth",
                first.Status == DiskGrowthStatus.BaselineSaved && first.Growth.Count == 0 && first.SkippedCount == 1);

            var reloaded = new DiskGrowth(() => data, _ => "fixture-volume", folderEntryLimit: 20);
            var unchanged = await reloaded.ScanAsync(root, scope, default);
            check("Unchanged deep folders report zero growth even after reloading the baseline",
                unchanged.Status == DiskGrowthStatus.Compared && unchanged.ComparedCount == 1 && unchanged.Growth.Count == 0);

            File.WriteAllBytes(Path.Combine(visible, "added.bin"), new byte[4271]);
            File.WriteAllBytes(Path.Combine(keep, "excluded.bin"), new byte[9000]);
            File.WriteAllBytes(Path.Combine(large, "added.bin"), new byte[9000]);
            var grown = await service.ScanAsync(root, scope, default);
            check("Only fully measured folders participate and added file bytes are measured exactly",
                grown.Growth.SequenceEqual([new FolderGrowth("Visible", 4271)]) && grown.SkippedCount == 1);

            var baseline = Directory.GetFiles(data, "*.json").Single();
            var saved = File.ReadAllText(baseline);
            var emptyScope = new PathScope([root], [root]);
            var empty = await service.ScanAsync(root, emptyScope, default);
            check("A scan with no measurable folders preserves the last valid baseline",
                empty.Status == DiskGrowthStatus.NoMeasuredFolders && File.ReadAllText(baseline) == saved);

            File.WriteAllBytes(Path.Combine(visible, "next.bin"), new byte[211]);
            using var cancel = new CancellationTokenSource();
            int volumeReads = 0;
            var cancelling = new DiskGrowth(() => data, _ =>
            {
                if (++volumeReads == 2) cancel.Cancel();
                return "fixture-volume";
            }, folderEntryLimit: 20);
            try
            {
                await cancelling.ScanAsync(root, scope, cancel.Token);
                check("Cancellation after measuring preserves the last valid baseline", false);
            }
            catch (OperationCanceledException)
            {
                check("Cancellation after measuring preserves the last valid baseline", File.ReadAllText(baseline) == saved);
            }

            using (var locked = File.Open(baseline, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try
                {
                    await service.ScanAsync(root, scope, default);
                    check("Failed snapshot replacement preserves the last valid baseline and cleans up", false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    check("Failed snapshot replacement preserves the last valid baseline and cleans up",
                        File.ReadAllText(baseline) == saved && Directory.GetFiles(data).Length == 1);
                }
            }
            var recovered = await service.ScanAsync(root, scope, default);
            check("Retry compares against the last successful scan", recovered.Growth.SequenceEqual([new FolderGrowth("Visible", 211)]));

            for (int i = 1; i <= 12; i++)
            {
                var added = Directory.CreateDirectory(Path.Combine(root, $"New{i:00}")).FullName;
                File.WriteAllBytes(Path.Combine(added, "data.bin"), new byte[i]);
            }
            var ranked = await service.ScanAsync(root, scope, default);
            check("New folders are ranked by growth and capped at ten",
                ranked.Growth.Select(folder => folder.DeltaBytes).SequenceEqual(Enumerable.Range(3, 10).Reverse().Select(i => (long)i)));

            var changed = await service.ScanAsync(root, new PathScope([root]), default);
            check("Changed exclusions establish a new baseline instead of reporting false growth",
                changed.Status == DiskGrowthStatus.ScopeChanged && changed.Growth.Count == 0);
            var otherDisk = new DiskGrowth(() => data, _ => "replacement-volume", folderEntryLimit: 20);
            var replaced = await otherDisk.ScanAsync(root, scope, default);
            check("A replacement volume using the same letter starts its own baseline", replaced.Status == DiskGrowthStatus.BaselineSaved);

            var unpaired = Directory.CreateDirectory(Path.Combine(temp, "Unpaired")).FullName;
            var unpairedScope = new PathScope([unpaired]);
            var unpairedService = new DiskGrowth(() => data, _ => "unpaired-volume", folderEntryLimit: 1);
            var oldFolder = Directory.CreateDirectory(Path.Combine(unpaired, "Old"));
            var partial = Directory.CreateDirectory(Path.Combine(unpaired, "Partial")).FullName;
            File.WriteAllBytes(Path.Combine(partial, "one.bin"), [1]);
            File.WriteAllBytes(Path.Combine(partial, "two.bin"), [2]);
            await unpairedService.ScanAsync(unpaired, unpairedScope, default);
            oldFolder.Delete();
            File.Delete(Path.Combine(partial, "two.bin"));
            var noPair = await unpairedService.ScanAsync(unpaired, unpairedScope, default);
            check("A newly measurable folder previously skipped cannot be mistaken for growth",
                noPair.Status == DiskGrowthStatus.NoComparableFolders && noPair.Growth.Count == 0 && noPair.SkippedCount == 1);
            var next = await unpairedService.ScanAsync(unpaired, unpairedScope, default);
            check("A complete scan with no comparable folders can serve as the next baseline",
                next.Status == DiskGrowthStatus.Compared && next.ComparedCount == 1 && next.Growth.Count == 0);

            var crowded = Directory.CreateDirectory(Path.Combine(temp, "Crowded")).FullName;
            var crowdedData = Path.Combine(temp, "CrowdedData");
            var crowdedScope = new PathScope([crowded]);
            var crowdedService = new DiskGrowth(() => crowdedData, _ => "crowded-volume");
            Directory.CreateDirectory(Path.Combine(crowded, "Measured"));
            await crowdedService.ScanAsync(crowded, crowdedScope, default);
            var crowdedBaseline = Directory.GetFiles(crowdedData, "*.json").Single();
            var crowdedSaved = File.ReadAllText(crowdedBaseline);
            for (int i = 0; i < 2000; i++) File.WriteAllBytes(Path.Combine(crowded, $"{i}.bin"), []);
            var rootLimit = await crowdedService.ScanAsync(crowded, crowdedScope, default);
            check("An incomplete root listing cannot replace the baseline",
                rootLimit.Status == DiskGrowthStatus.RootLimitReached && File.ReadAllText(crowdedBaseline) == crowdedSaved);
        }
        finally { Directory.Delete(temp, recursive: true); }
    }
}
