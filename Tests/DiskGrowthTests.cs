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
            File.WriteAllBytes(Path.Combine(visible, "after-scope-change.bin"), new byte[37]);
            var changedAgain = await service.ScanAsync(root, new PathScope([root]), default);
            check("The new scope can compare against its own baseline",
                changedAgain.Status == DiskGrowthStatus.Compared
                && changedAgain.Growth.SequenceEqual([new FolderGrowth("Visible", 37)]));
            var originalScopeAgain = await service.ScanAsync(root, scope, default);
            check("Returning to the original scope compares against its preserved baseline",
                originalScopeAgain.Status == DiskGrowthStatus.Compared
                && originalScopeAgain.Growth.SequenceEqual([new FolderGrowth("Visible", 37)]));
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
            var unpairedBaseline = Directory.GetFiles(data, "*.json")
                .Single(file => File.ReadAllText(file).Contains("Partial"));
            var unpairedSaved = File.ReadAllText(unpairedBaseline);
            oldFolder.Delete();
            File.Delete(Path.Combine(partial, "two.bin"));
            var noPair = await unpairedService.ScanAsync(unpaired, unpairedScope, default);
            check("A newly measurable folder previously skipped cannot be mistaken for growth",
                noPair.Status == DiskGrowthStatus.NoComparableFolders && noPair.Growth.Count == 0 && noPair.SkippedCount == 1
                && File.ReadAllText(unpairedBaseline) == unpairedSaved);
            Directory.CreateDirectory(oldFolder.FullName);
            File.WriteAllBytes(Path.Combine(oldFolder.FullName, "new.bin"), [1, 2, 3]);
            var next = await unpairedService.ScanAsync(unpaired, unpairedScope, default);
            check("A later comparable scan uses the baseline from before the uncomparable scan",
                next.Status == DiskGrowthStatus.Compared && next.Growth.SequenceEqual([new FolderGrowth("Old", 3)]));

            var intermittentRoot = Directory.CreateDirectory(Path.Combine(temp, "Intermittent")).FullName;
            var intermittentData = Path.Combine(temp, "IntermittentData");
            var intermittentScope = new PathScope([intermittentRoot]);
            var intermittent = new DiskGrowth(() => intermittentData, _ => "intermittent-volume", folderEntryLimit: 2);
            var folderA = Directory.CreateDirectory(Path.Combine(intermittentRoot, "A")).FullName;
            var folderB = Directory.CreateDirectory(Path.Combine(intermittentRoot, "B")).FullName;
            File.WriteAllBytes(Path.Combine(folderA, "data.bin"), new byte[10]);
            File.WriteAllBytes(Path.Combine(folderB, "data.bin"), new byte[10]);
            var initialIntermittent = await intermittent.ScanAsync(intermittentRoot, intermittentScope, default);
            var intermittentFile = Directory.GetFiles(intermittentData, "*.json").Single();
            var oldFormat = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(intermittentFile))!.AsObject();
            oldFormat.Remove("FolderTimes");
            File.WriteAllText(intermittentFile, oldFormat.ToJsonString());
            await Task.Delay(30);
            File.WriteAllBytes(Path.Combine(folderA, "extra1.bin"), [1]);
            File.WriteAllBytes(Path.Combine(folderA, "extra2.bin"), [1]);
            File.WriteAllBytes(Path.Combine(folderB, "data.bin"), new byte[13]);
            var partialIntermittent = await intermittent.ScanAsync(intermittentRoot, intermittentScope, default);
            check("A skipped folder does not prevent another folder from being compared",
                partialIntermittent.Status == DiskGrowthStatus.Compared && partialIntermittent.SkippedCount == 1
                && partialIntermittent.Growth.SequenceEqual([new FolderGrowth("B", 3)]));
            File.WriteAllBytes(Path.Combine(folderB, "data.bin"), new byte[14]);
            var skippedAgain = await intermittent.ScanAsync(intermittentRoot, intermittentScope, default);
            check("Repeatedly skipped folders retain their original valid baseline",
                skippedAgain.Status == DiskGrowthStatus.Compared && skippedAgain.SkippedCount == 1
                && skippedAgain.Growth.SequenceEqual([new FolderGrowth("B", 1)]));
            File.Delete(Path.Combine(folderA, "extra1.bin"));
            File.Delete(Path.Combine(folderA, "extra2.bin"));
            File.WriteAllBytes(Path.Combine(folderA, "data.bin"), new byte[17]);
            File.WriteAllBytes(Path.Combine(folderB, "data.bin"), new byte[15]);
            var resumed = await new DiskGrowth(() => intermittentData, _ => "intermittent-volume", folderEntryLimit: 2)
                .ScanAsync(intermittentRoot, intermittentScope, default);
            check("A recovered folder uses its last valid bytes while B uses its newer baseline",
                resumed.Status == DiskGrowthStatus.Compared
                && resumed.Growth.SequenceEqual([new FolderGrowth("A", 7), new FolderGrowth("B", 1)]));
            check("Mixed reference times are not presented as one common comparison period",
                resumed.PreviousAt is null && initialIntermittent.ScannedAt != partialIntermittent.ScannedAt);
            Directory.Delete(folderA, true);
            await intermittent.ScanAsync(intermittentRoot, intermittentScope, default);
            Directory.CreateDirectory(folderA);
            File.WriteAllBytes(Path.Combine(folderA, "data.bin"), new byte[20]);
            var recreated = await intermittent.ScanAsync(intermittentRoot, intermittentScope, default);
            check("A directory confirmed removed starts from zero if recreated",
                recreated.Growth.SequenceEqual([new FolderGrowth("A", 20)]));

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

            var scopeData = Path.Combine(temp, "ScopeData");
            var rootA = Directory.CreateDirectory(Path.Combine(temp, "RootA")).FullName;
            var rootB = Directory.CreateDirectory(Path.Combine(temp, "RootB")).FullName;
            Directory.CreateDirectory(Path.Combine(rootA, "SameName"));
            Directory.CreateDirectory(Path.Combine(rootB, "SameName"));
            File.WriteAllBytes(Path.Combine(rootA, "SameName", "data.bin"), new byte[10]);
            File.WriteAllBytes(Path.Combine(rootB, "SameName", "data.bin"), new byte[100]);
            var scopedService = new DiskGrowth(() => scopeData, _ => "same-volume");
            await scopedService.ScanAsync(rootA, new PathScope([rootA]), default);
            var differentRoot = await scopedService.ScanAsync(rootB, new PathScope([rootB]), default);
            check("Different roots on the same volume are not compared",
                differentRoot.Status == DiskGrowthStatus.ScopeChanged && differentRoot.Growth.Count == 0);
            File.WriteAllBytes(Path.Combine(rootA, "SameName", "more.bin"), new byte[3]);
            var originalRoot = await scopedService.ScanAsync(rootA, new PathScope([rootA]), default);
            check("Changing root preserves the original root baseline",
                originalRoot.Status == DiskGrowthStatus.Compared && originalRoot.Growth.SequenceEqual([new FolderGrowth("SameName", 3)]));

            var legacyData = Directory.CreateDirectory(Path.Combine(temp, "LegacyData")).FullName;
            var sourceBaseline = Directory.GetFiles(scopeData, "*.json")
                .Single(file => Path.GetFileNameWithoutExtension(file).Length == "disk-growth-v1-".Length + 64);
            var legacyJson = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(sourceBaseline))!.AsObject();
            legacyJson.Remove("Root");
            var legacyPath = Path.Combine(legacyData, Path.GetFileName(sourceBaseline));
            File.WriteAllText(legacyPath, legacyJson.ToJsonString());
            var legacySaved = File.ReadAllText(legacyPath);
            var legacyService = new DiskGrowth(() => legacyData, _ => "same-volume");
            var legacyScan = await legacyService.ScanAsync(rootA, new PathScope([rootA]), default);
            check("A legacy baseline with no root is preserved and cannot cause a false comparison",
                legacyScan.Status == DiskGrowthStatus.ScopeChanged && legacyScan.Growth.Count == 0
                && File.ReadAllText(legacyPath) == legacySaved);
            var legacyNext = await legacyService.ScanAsync(rootA, new PathScope([rootA]), default);
            check("A newly recorded scope can be compared after a legacy baseline",
                legacyNext.Status == DiskGrowthStatus.Compared && legacyNext.Growth.Count == 0);
        }
        finally { Directory.Delete(temp, recursive: true); }
    }
}
