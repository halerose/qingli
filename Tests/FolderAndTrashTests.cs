using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;
using System.Text.Json;

internal static class FolderAndTrashTests
{
    public static async Task Run(Action<string, bool> check, bool headless)
    {
        var catalogJson = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "windows-cache-catalog.json"));
        var catalog = JsonSerializer.Deserialize<List<CatalogEntry>>(catalogJson) ?? [];
        check("Cache catalog ships FR and EN titles and explanations", catalog.Count > 0 &&
            catalog.All(e => !string.IsNullOrWhiteSpace(e.DisplayNameFr)
                && !string.IsNullOrWhiteSpace(e.DisplayNameEn)
                && !string.IsNullOrWhiteSpace(e.ExplanationFr)
                && !string.IsNullOrWhiteSpace(e.ExplanationEn)));
        var updaterEntry = catalog.Single(e => e.Key == "electron-updaters");
        Loc.SetLanguage("en");
        check("English language displays English app updater text", updaterEntry.DisplayName == "Downloaded app updates"
            && updaterEntry.Explanation.Contains("updates", StringComparison.OrdinalIgnoreCase));
        check("English byte units follow UI language", ByteFormatter.Format(1_500_000) == "1.5 MB");
        check("Disk map sizes round up within their selected unit",
            ByteFormatter.FormatRoundedUp(4_200_000_000) == "5 GB"
            && ByteFormatter.FormatRoundedUp(1_000_000_001) == "2 GB"
            && ByteFormatter.FormatRoundedUp(999_999_999) == "1000 MB"
            && ByteFormatter.FormatRoundedUp(0) == "0 KB");
        check("Disk map rounding preserves integer byte precision at large sizes",
            ByteFormatter.FormatRoundedUp(9_000_000_000_000_000_001) == "9000001 TB");
        Loc.SetLanguage("fr");
        check("French language is restored without a rescan", updaterEntry.DisplayName == "Mises à jour d'applications téléchargées");
        check("French byte units follow UI language", ByteFormatter.Format(1_500_000) == "1,5 Mo");
        check("Disk map uses localized units", ByteFormatter.FormatRoundedUp(1_500_000) == "2 Mo"
            && ByteFormatter.FormatRoundedUp(0) == "0 Ko");

        var root = Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Visible"));
        Directory.CreateDirectory(Path.Combine(root, "Keep"));
        Directory.CreateDirectory(Path.Combine(root, "Deep", "a", "b", "c"));
        await File.WriteAllBytesAsync(Path.Combine(root, "Visible", "test.bin"), new byte[100]);
        await File.WriteAllBytesAsync(Path.Combine(root, "Keep", "excluded.bin"), new byte[100]);
        await File.WriteAllBytesAsync(Path.Combine(root, "Deep", "a", "b", "c", "test.bin"), new byte[100]);
        try
        {
            var scope = new PathScope([root], [Path.Combine(root, "Keep")]);
            var folders = await FolderExplorer.ReadAsync(root, scope, default);
            check("Explorer omits excluded folders", folders.All(i => i.Name != "Keep"));
            check("Explorer measures visible files", folders.Single(i => i.Name == "Visible").Bytes == 100);
            check("Ordinary file ancestors remain eligible", !PathExpander.HasReparsePointAncestor(Path.Combine(root, "Visible", "test.bin")));
            check("Deep samples are explicitly estimates", folders.Single(i => i.Name == "Deep").IsEstimate);
            var files = await FolderExplorer.ReadAsync(Path.Combine(root, "Visible"), scope, default);
            check("Folder navigation exposes exact file sizes", files.Single().Bytes == 100 && !files.Single().IsDirectory && !files.Single().IsEstimate);
            check("Explorer cannot leave selected scope", (await FolderExplorer.ReadAsync(Path.GetPathRoot(root)!, scope, default)).Count == 0);
            var link = Path.Combine(root, "redirected");
            var target = Path.Combine(root, "Keep");
            Directory.CreateDirectory(Path.Combine(target, "child"));
            await File.WriteAllBytesAsync(Path.Combine(target, "child", "secret.bin"), [1]);
            var junction = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe", Arguments = $"/c mklink /J \"{link}\" \"{target}\"",
                CreateNoWindow = true, UseShellExecute = false
            })!;
            await junction.WaitForExitAsync();
            if (junction.ExitCode != 0) throw new InvalidOperationException("Could not create junction fixture.");
            try
            {
                check("Explorer refuses a folder beneath a redirected ancestor",
                    (await FolderExplorer.ReadAsync(Path.Combine(link, "child"), scope, default)).Count == 0);
            }
            finally { Directory.Delete(link); }
            var map = await EverythingElseScanner.MeasureAsync(scope);
            check("Map input only includes entries returned by the scoped scan",
                map.Count == 2 && map.All(i => i.IsDirectory && i.FullPath.Length > 0)
                && map.Sum(i => i.Bytes) == 100 && map.All(i => i.Bucket == EverythingElseBucket.YourFiles));
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            try { await FolderExplorer.ReadAsync(root, scope, cancel.Token); check("Explorer honours cancellation", false); }
            catch (OperationCanceledException) { check("Explorer honours cancellation", true); }
        }
        finally { Directory.Delete(root, true); }

        var duplicateFixture = Path.Combine(AppContext.BaseDirectory, "duplicate-fixtures", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(duplicateFixture);
        try
        {
            var keeper = Path.Combine(duplicateFixture, "keeper.bin");
            var candidate = Path.Combine(duplicateFixture, "candidate.bin");
            await File.WriteAllBytesAsync(keeper, [1, 2, 3, 4]);
            await File.WriteAllBytesAsync(candidate, [1, 2, 3, 4]);
            check("Duplicate verifier accepts matching files", DuplicateFileVerifier.AreIdentical(candidate, keeper));
            await File.WriteAllBytesAsync(candidate, [1, 2, 3, 5]);
            check("Duplicate verifier rejects changed content of same size", !DuplicateFileVerifier.AreIdentical(candidate, keeper));
            File.Delete(keeper);
            check("Duplicate verifier rejects missing keeper", !DuplicateFileVerifier.AreIdentical(candidate, keeper));
            check("Unknown Git worktree cannot be considered safe", GitWorktreeInspector.Inspect(duplicateFixture) == GitWorktreeState.Unknown);

            var dupA = Path.Combine(duplicateFixture, "dupA.bin");
            var dupB = Path.Combine(duplicateFixture, "dupB.bin");
            await File.WriteAllBytesAsync(dupA, [9, 8, 7]);
            await File.WriteAllBytesAsync(dupB, [9, 8, 7]);
            var keepOne = DuplicateFileVerifier.ResolveKeepers([(dupA, "dup-1", false), (dupB, "dup-1", true)]);
            check("Selecting one duplicate verifies against the unselected copy",
                keepOne.TryGetValue(dupB, out var k1) && k1 == dupA);
            var keepSecond = DuplicateFileVerifier.ResolveKeepers([(dupA, "dup-1", true), (dupB, "dup-1", false)]);
            check("Selecting the first duplicate verifies against the remaining unselected copy",
                keepSecond.TryGetValue(dupA, out var k2) && k2 == dupB);
            var deleteBoth = DuplicateFileVerifier.ResolveKeepers([(dupA, "dup-1", true), (dupB, "dup-1", true)]);
            check("Explicitly selecting all copies in Large Files does not block deletion",
                deleteBoth.Count == 0);
            File.Delete(dupA);
            var loneSurvivor = DuplicateFileVerifier.ResolveKeepers([(dupA, "dup-1", false), (dupB, "dup-1", true)]);
            check("Singleton survivor after deleting twin is not blocked as a duplicate",
                loneSurvivor.Count == 0);
        }
        finally { Directory.Delete(duplicateFixture, true); }

        check("OneDrive cloud reparse tags are treated as normal files/folders",
            PathExpander.IsBenignReparseTag(0x9000001Au)
            && PathExpander.IsBenignReparseTag(0x9000601Au)
            && PathExpander.IsBenignReparseTag(0x9000701Au));
        check("Junctions, symlinks and AppExecLinks are blocked as reparse links",
            !PathExpander.IsBenignReparseTag(0xA0000003u)
            && !PathExpander.IsBenignReparseTag(0xA000000Cu)
            && !PathExpander.IsBenignReparseTag(0x8000001Bu));

        var policyRoot = Directory.CreateTempSubdirectory("Purge-policy-");
        try
        {
            var parent = Directory.CreateDirectory(Path.Combine(policyRoot.FullName, "cache"));
            var child = Path.Combine(parent.FullName, "child");
            File.WriteAllText(child, "fixture");
            var policy = new CatalogEntry { Mode = "contents", Paths = [parent.FullName] };
            check("Literal cache root allows its child", DeletionSafetyPolicy.Evaluate(child, policy) == DeletionDecision.Allowed);
            policy.Paths = [Path.Combine(policyRoot.FullName, "other")];
            check("Changed allowlist is rechecked for every target", DeletionSafetyPolicy.Evaluate(child, policy) == DeletionDecision.NotInAllowlist);
            policy.Paths = [Path.Combine(policyRoot.FullName, "c*")];
            check("Wildcard cache root is still expanded", DeletionSafetyPolicy.Evaluate(child, policy) == DeletionDecision.Allowed);
            policy.Paths = [parent.FullName]; policy.MinAgeHours = 24;
            check("Fresh cache child remains protected by age", DeletionSafetyPolicy.Evaluate(child, policy) == DeletionDecision.TooYoung);
            policy.Mode = "folder"; policy.MinAgeHours = 0;
            check("Folder mode matches the folder itself only", DeletionSafetyPolicy.Evaluate(parent.FullName, policy) == DeletionDecision.Allowed
                && DeletionSafetyPolicy.Evaluate(child, policy) == DeletionDecision.NotInAllowlist);
        }
        finally { policyRoot.Delete(true); }

        var bulk = new BulkObservableCollection<int>();
        int events = 0;
        bulk.CollectionChanged += (_, _) => events++;
        bulk.ReplaceAll(Enumerable.Range(0, 1000));
        check("Large result sets produce one UI reset", events == 1 && bulk.Count == 1000);
        List<string> emptyRequests = [];
        var stamp = new RecycleBinVolumeStamp(@"E:\", "fixture", 1, "");
        check("Missing, duplicate, extra and unrelated confirmations fail before querying any bin",
            new IReadOnlyList<RecycleBinVolumeStamp>[] { null!, [], [stamp, stamp], [stamp with { RootPath = @"D:\" }] }
                .All(stamps => RecycleBin.EmptyCore([@"E:\"], _ => throw new Exception(), _ => throw new Exception(), stamps).Failures.Count == 1)
            && RecycleBin.EmptyCore([@"E:\", @"D:\"], _ => throw new Exception(), _ => throw new Exception(), [stamp, stamp]).Failures.Count == 1);
        var emptied = RecycleBin.EmptyCore([@"E:\"], _ => emptyRequests.Count == 0 ? 100 : 0, path => { emptyRequests.Add(path); return 0; }, [stamp], _ => stamp);
        check("Emptying targets only requested drive roots", emptied.Requested == 1 && emptyRequests.SequenceEqual([@"E:\"]));
        check("No roots can never empty all disks", RecycleBin.EmptyCore([], _ => 100, _ => throw new Exception(), [stamp], _ => stamp).Requested == 0);
        check("Empty bins are skipped", RecycleBin.EmptyCore([@"E:\"], _ => 0, _ => throw new Exception(), [stamp], _ => stamp).Requested == 0);
        check("An unreadable bin count is reported rather than assumed empty", RecycleBin.EmptyCore([@"E:\"], _ => null, _ => throw new Exception(), [stamp], _ => stamp).Failures.Count == 1);
        check("Native empty failures are reported", RecycleBin.EmptyCore([@"E:\"], _ => 100, _ => unchecked((int)0x80070005), [stamp], _ => stamp).Failures.Count == 1);
        var queryRoots = new List<string>();
        var summary = RecycleBin.Summarize([@"C:\", @"D:\", @"E:\"], root =>
        {
            queryRoots.Add(root);
            return root == @"C:\" ? (123L, 2L) : root == @"D:\" ? (45L, 3L) : null;
        });
        check("Recycle Bin summary queries each requested root once and preserves totals on query failure",
            summary is { KnownBytes: 168, KnownCount: 5, IsComplete: false, IsEmpty: false }
            && summary.UnknownRoots.SequenceEqual([@"E:\"]) && queryRoots.SequenceEqual([@"C:\", @"D:\", @"E:\"]));

        check("Unknown roots cannot turn a partial zero into an empty bin",
            !RecycleBin.Summarize([@"C:\", @"D:\"], r => r == @"C:\" ? (0, 0) : throw new IOException()).IsEmpty &&
            RecycleBin.Summarize([@"C:\"], _ => (0, 0)).IsEmpty);

        var missingPath = Path.Combine(Path.GetTempPath(), $"PurgeMissing_{Guid.NewGuid():N}");
        var sharing = RecycleBin.ClassifyMove(0x20, false, true);
        var other = RecycleBin.ClassifyMove(0x7C, false, true);
        check("Sharing and 0x7C errors stay distinct and preserve native codes",
            sharing.ErrorCode == 0x20 && other.ErrorCode == 0x7C && !sharing.Success && !other.Success);
        check("Only an explicit complete move succeeds",
            RecycleBin.ClassifyMove(0, false, false).Success && !RecycleBin.ClassifyMove(0, false, true).Success
            && !RecycleBin.ClassifyMove(0, true, false).Success && !RecycleBin.ClassifyMove(0x7C, false, false).Success);
        if (headless) Console.WriteLine("SKIP: native move of a nonexistent path (PURGE_TEST_HEADLESS=1)");
        string? MissingPathError() => headless
            ? RecycleBin.DescribeMove(RecycleBin.ClassifyMove(2, false, false))
            : RecycleBin.MoveToRecycleBin(missingPath);
        var frenchError = MissingPathError();
        Loc.SetLanguage("en");
        var englishError = MissingPathError();
        Loc.SetLanguage("zh-CN");
        var chineseError = MissingPathError();
        Loc.SetLanguage("fr");
        check("Move failures use friendly localized messages without native codes",
            frenchError == "Impossible de déplacer vers la Corbeille" &&
            englishError == "Could not move to the Recycle Bin" && chineseError == "无法移入回收站");
    }
}
