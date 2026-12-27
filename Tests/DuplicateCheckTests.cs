using System.Text.Json;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

internal static class DuplicateCheckTests
{
    public static void Run(Action<string, bool> check)
    {
        var root = Directory.CreateTempSubdirectory("Purge-duplicate-check-");
        try
        {
            RunAlgorithmChecks(check, root.FullName);
            RunCopyChecks(check);
        }
        finally
        {
            try { root.Delete(true); } catch { }
        }
    }

    private static void RunAlgorithmChecks(Action<string, bool> check, string root)
    {
        string downloads = Directory.CreateDirectory(Path.Combine(root, "Downloads")).FullName;
        string documents = Directory.CreateDirectory(Path.Combine(root, "Documents")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(root, "Other")).FullName;

        // Same size, same first/last sample, different middle -> not duplicates.
        string sameHeadTailA = Path.Combine(documents, "head-tail-a.bin");
        string sameHeadTailB = Path.Combine(documents, "head-tail-b.bin");
        byte[] headTail = new byte[64 * 1024];
        new Random(7).NextBytes(headTail);
        byte[] middleA = new byte[64 * 1024];
        byte[] middleB = new byte[64 * 1024];
        new Random(8).NextBytes(middleA);
        new Random(9).NextBytes(middleB);
        Write(sameHeadTailA, headTail, middleA, headTail);
        Write(sameHeadTailB, headTail, middleB, headTail);
        var sameHeadTailFiles = new[]
        {
            Snapshot(sameHeadTailA, LargeFileCategory.Other),
            Snapshot(sameHeadTailB, LargeFileCategory.Other),
        };
        var sameHeadTailGroups = DuplicateCheck.FindDuplicates(sameHeadTailFiles, CancellationToken.None);
        check("Same size and same first/last sample with a different middle are not duplicates",
            sameHeadTailGroups.Count == 0);

        // Identical files: keeper prefers the older copy outside Downloads.
        string older = Path.Combine(documents, "older.bin");
        string newer = Path.Combine(downloads, "newer.bin");
        byte[] payload = new byte[128 * 1024];
        new Random(11).NextBytes(payload);
        Write(older, payload);
        Write(newer, payload);
        File.SetLastWriteTimeUtc(older, new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newer, new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var duplicateGroups = DuplicateCheck.FindDuplicates(
            [Snapshot(older, LargeFileCategory.Other), Snapshot(newer, LargeFileCategory.Other)],
            CancellationToken.None);
        check("Identical files form one duplicate group with the oldest non-Downloads copy as keeper",
            duplicateGroups.Count == 1
            && duplicateGroups[0].GroupId == "dup-1"
            && duplicateGroups[0].Paths.Count == 2
            && duplicateGroups[0].KeeperPath == older
            && duplicateGroups[0].Paths.Contains(older) && duplicateGroups[0].Paths.Contains(newer));

        string olderOutside = Path.Combine(other, "older-outside.bin");
        string newerOutside = Path.Combine(other, "newer-outside.bin");
        Write(olderOutside, payload);
        Write(newerOutside, payload);
        File.SetLastWriteTimeUtc(olderOutside, new DateTime(2024, 2, 2, 3, 4, 5, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newerOutside, new DateTime(2025, 2, 2, 3, 4, 5, DateTimeKind.Utc));
        var olderGroups = DuplicateCheck.FindDuplicates(
            [Snapshot(newerOutside, LargeFileCategory.Other), Snapshot(olderOutside, LargeFileCategory.Other)],
            CancellationToken.None);
        check("Two identical non-Downloads files keep the older copy",
            olderGroups.Count == 1 && olderGroups[0].KeeperPath == olderOutside);

        // AI model files are excluded.
        string aiA = Path.Combine(other, "model-a.gguf");
        string aiB = Path.Combine(other, "model-b.gguf");
        Write(aiA, payload);
        Write(aiB, payload);
        var aiGroups = DuplicateCheck.FindDuplicates(
            [Snapshot(aiA, LargeFileCategory.AiModel), Snapshot(aiB, LargeFileCategory.AiModel)],
            CancellationToken.None);
        check("AI model files are excluded from duplicate detection", aiGroups.Count == 0);

        // Zero duplicate groups.
        string uniqueA = Path.Combine(other, "unique-a.bin");
        string uniqueB = Path.Combine(other, "unique-b.bin");
        byte[] differentPayload = new byte[payload.Length];
        new Random(12).NextBytes(differentPayload);
        Write(uniqueA, payload);
        Write(uniqueB, differentPayload);
        var uniqueGroups = DuplicateCheck.FindDuplicates(
            [Snapshot(uniqueA, LargeFileCategory.Other), Snapshot(uniqueB, LargeFileCategory.Other)],
            CancellationToken.None);
        check("A snapshot without duplicates returns zero groups", uniqueGroups.Count == 0);

        // Snapshot mismatch (size or timestamp changed) fails instead of reporting no duplicates.
        var wrongSize = new DuplicateCheckFile(older, new FileInfo(older).Length + 1, File.GetLastWriteTime(older), LargeFileCategory.Other);
        var wrongTime = new DuplicateCheckFile(older, new FileInfo(older).Length, File.GetLastWriteTime(older).AddMinutes(-5), LargeFileCategory.Other);
        check("A size change since the snapshot fails the check instead of reporting no duplicates",
            Throws<DuplicateCheckException>(() => DuplicateCheck.FindDuplicates([wrongSize, Snapshot(newer, LargeFileCategory.Other)], CancellationToken.None)));
        check("A timestamp change since the snapshot fails the check instead of reporting no duplicates",
            Throws<DuplicateCheckException>(() => DuplicateCheck.FindDuplicates([wrongTime, Snapshot(newer, LargeFileCategory.Other)], CancellationToken.None)));

        // IO read failure fails the check instead of reporting no duplicates.
        string locked = Path.Combine(other, "locked.bin");
        Write(locked, payload);
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            check("An unreadable file fails the check instead of reporting no duplicates",
                Throws<DuplicateCheckException>(() => DuplicateCheck.FindDuplicates(
                    [Snapshot(locked, LargeFileCategory.Other), Snapshot(older, LargeFileCategory.Other)],
                    CancellationToken.None)));
        }

        // Snapshot files that disappeared, moved or cannot be inspected must fail
        // instead of being silently skipped and reported as "no duplicates".
        string movedA = Path.Combine(other, "moved-a.bin");
        string movedB = Path.Combine(other, "moved-b.bin");
        Write(movedA, payload);
        Write(movedB, payload);
        var movedSnapshotA = Snapshot(movedA, LargeFileCategory.Other);
        var movedSnapshotB = Snapshot(movedB, LargeFileCategory.Other);
        File.Move(movedA, movedA + ".renamed");
        check("A snapshot file moved after the snapshot fails the check instead of reporting no duplicates",
            Throws<DuplicateCheckException>(() => DuplicateCheck.FindDuplicates(
                [movedSnapshotA, movedSnapshotB], CancellationToken.None)));

        string deleted = Path.Combine(other, "deleted.bin");
        Write(deleted, payload);
        var deletedSnapshot = Snapshot(deleted, LargeFileCategory.Other);
        File.Delete(deleted);
        check("A snapshot file deleted after the snapshot fails the check instead of reporting no duplicates",
            Throws<DuplicateCheckException>(() => DuplicateCheck.FindDuplicates(
                [deletedSnapshot], CancellationToken.None)));

        string replaced = Path.Combine(other, "replaced-by-directory.bin");
        Write(replaced, payload);
        var replacedSnapshot = Snapshot(replaced, LargeFileCategory.Other);
        File.Delete(replaced);
        Directory.CreateDirectory(replaced);
        try
        {
            check("A snapshot path that no longer resolves to a file fails the check",
                Throws<DuplicateCheckException>(() => DuplicateCheck.FindDuplicates(
                    [replacedSnapshot], CancellationToken.None)));
        }
        finally { Directory.Delete(replaced); }

        var invalidSnapshot = new DuplicateCheckFile(Path.Combine(other, "invalid\0name.bin"),
            payload.Length, DateTime.Now, LargeFileCategory.Other);
        check("A snapshot entry whose attributes cannot be queried fails the check instead of reporting no duplicates",
            Throws<DuplicateCheckException>(() => DuplicateCheck.FindDuplicates(
                [invalidSnapshot], CancellationToken.None)));

        string missingAi = Path.Combine(other, "missing-model.gguf");
        string existingUnique = Path.Combine(other, "unique-beside-missing-ai.bin");
        Write(existingUnique, differentPayload);
        var missingAiSnapshot = new DuplicateCheckFile(missingAi, 4096, DateTime.Now, LargeFileCategory.AiModel);
        check("Missing AI model snapshot entries remain excluded instead of failing ordinary checks",
            DuplicateCheck.FindDuplicates(
                [missingAiSnapshot, Snapshot(existingUnique, LargeFileCategory.Other)], CancellationToken.None).Count == 0);

        // Pre-cancelled token throws OperationCanceledException.
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        check("A pre-cancelled duplicate check throws OperationCanceledException",
            Throws<OperationCanceledException>(() => DuplicateCheck.FindDuplicates(
                [Snapshot(older, LargeFileCategory.Other), Snapshot(newer, LargeFileCategory.Other)], cancelled.Token)));

        // Cancellation during the full hash is never swallowed.
        string largeA = Path.Combine(other, "large-a.bin");
        string largeB = Path.Combine(other, "large-b.bin");
        byte[] large = new byte[8 * 1024 * 1024];
        new Random(13).NextBytes(large);
        Write(largeA, large);
        Write(largeB, large);
        using var midCancel = new CancellationTokenSource();
        Exception? observed = null;
        DuplicateCheck.TestChunkRead = () => midCancel.Cancel();
        try
        {
            DuplicateCheck.FindDuplicates(
                [Snapshot(largeA, LargeFileCategory.Other), Snapshot(largeB, LargeFileCategory.Other)],
                midCancel.Token);
        }
        catch (Exception ex) { observed = ex; }
        finally { DuplicateCheck.TestChunkRead = null; }
        check("Cancellation during the full hash throws OperationCanceledException instead of being swallowed",
            observed is OperationCanceledException);

        // Cancellation can be retried and succeeds.
        var retryGroups = DuplicateCheck.FindDuplicates(
            [Snapshot(largeA, LargeFileCategory.Other), Snapshot(largeB, LargeFileCategory.Other)],
            CancellationToken.None);
        check("A cancelled duplicate check can be retried and completes",
            retryGroups.Count == 1 && retryGroups[0].Paths.Count == 2);
    }

    private static void RunCopyChecks(Action<string, bool> check)
    {
        var originalLanguage = Loc.CurrentLanguage;
        try
        {
            Loc.SetLanguage("zh");
            check("Duplicate status copy is localized in Chinese",
                Loc.T("Non vérifié", "Not checked", "未查重") == "未查重"
                && Loc.T("Rechercher les doublons", "Find duplicates", "开始查重") == "开始查重"
                && Loc.T("Analyse en cours", "Scanning", "扫描中") == "扫描中"
                && Loc.T("Recherche de doublons", "Checking for duplicates", "查重中") == "查重中"
                && Loc.T("Aucun doublon trouvé", "No duplicates found", "查无重复") == "查无重复"
                && Loc.T("Annulé", "Cancelled", "已取消") == "已取消"
                && Loc.T("Échec de la recherche", "Duplicate check failed", "查重失败") == "查重失败");
            Loc.SetLanguage("en");
            check("Duplicate status copy is localized in English",
                Loc.T("Non vérifié", "Not checked", "未查重") == "Not checked"
                && Loc.T("Rechercher les doublons", "Find duplicates", "开始查重") == "Find duplicates"
                && Loc.T("Recherche de doublons", "Checking for duplicates", "查重中") == "Checking for duplicates"
                && Loc.T("Aucun doublon trouvé", "No duplicates found", "查无重复") == "No duplicates found"
                && Loc.T("Annulé", "Cancelled", "已取消") == "Cancelled"
                && Loc.T("Échec de la recherche", "Duplicate check failed", "查重失败") == "Duplicate check failed");
            Loc.SetLanguage("fr");
            check("Duplicate status copy is localized in French",
                Loc.T("Non vérifié", "Not checked", "未查重") == "Non vérifié"
                && Loc.T("Rechercher les doublons", "Find duplicates", "开始查重") == "Rechercher les doublons"
                && Loc.T("Recherche de doublons", "Checking for duplicates", "查重中") == "Recherche de doublons"
                && Loc.T("Aucun doublon trouvé", "No duplicates found", "查无重复") == "Aucun doublon trouvé"
                && Loc.T("Annulé", "Cancelled", "已取消") == "Annulé"
                && Loc.T("Échec de la recherche", "Duplicate check failed", "查重失败") == "Échec de la recherche");

            string repo = FindRepositoryRoot();
            string catalogPath = Path.Combine(repo, "Utilities", "Strings.zh-Hans.json");
            using var document = JsonDocument.Parse(File.ReadAllText(catalogPath));
            var catalog = document.RootElement.EnumerateObject()
                .ToDictionary(property => property.Name, property => property.Value.GetString() ?? "", StringComparer.Ordinal);
            check("Chinese catalog contains the duplicate status keys",
                catalog.TryGetValue("Not checked", out var notChecked) && notChecked == "未查重"
                && catalog.TryGetValue("Find duplicates", out var findDuplicates) && findDuplicates == "开始查重"
                && catalog.TryGetValue("Scanning", out var scanning) && scanning == "扫描中"
                && catalog.TryGetValue("Checking for duplicates", out var checking) && checking == "查重中"
                && catalog.TryGetValue("No duplicates found", out var noDuplicates) && noDuplicates == "查无重复"
                && catalog.TryGetValue("Cancelled", out var cancelled) && cancelled == "已取消"
                && catalog.TryGetValue("Duplicate check failed", out var failed) && failed == "查重失败");

            string view = File.ReadAllText(Path.Combine(repo, "Views", "LargeFilesView.xaml.cs"));
            string xaml = File.ReadAllText(Path.Combine(repo, "Views", "LargeFilesView.xaml"));
            check("Large files view keeps the three mutually exclusive duplicate actions and status copy",
                view.Contains("Loc.T(\"Rechercher les doublons\", \"Find duplicates\", \"开始查重\")")
                && view.Contains("Loc.T(\"Annuler\", \"Cancel\", \"取消\")")
                && view.Contains("Loc.T(\"Garder un exemplaire de chaque\", \"Keep One of Each\", \"每组保留一份\")")
                && view.Contains("Loc.T(\"Non vérifié\", \"Not checked\", \"未查重\")")
                && view.Contains("Loc.T(\"Analyse en cours\", \"Scanning\", \"扫描中\")")
                && view.Contains("Loc.T(\"Recherche de doublons\", \"Checking for duplicates\", \"查重中\")")
                && view.Contains("Loc.T(\"Aucun doublon trouvé\", \"No duplicates found\", \"查无重复\")")
                && view.Contains("Loc.T(\"Annulé\", \"Cancelled\", \"已取消\")")
                && view.Contains("Loc.T(\"Échec de la recherche\", \"Duplicate check failed\", \"查重失败\")"));
            check("Large files empty state no longer implies that scanning checks duplicates automatically",
                !view.Contains("and duplicates across your drives")
                && view.Contains("and AI model files across your drives")
                && !xaml.Contains("duplicates across your drives"));
            check("Large file scanning no longer marks duplicates automatically",
                !File.ReadAllText(Path.Combine(repo, "Services", "LargeFileScanner.cs")).Contains("MarkDuplicates"));
        }
        finally
        {
            Loc.SetLanguage(originalLanguage);
        }
    }

    private static DuplicateCheckFile Snapshot(string path, LargeFileCategory category)
    {
        var info = new FileInfo(path);
        return new DuplicateCheckFile(path, info.Length, info.LastWriteTime, category);
    }

    private static void Write(string path, params byte[][] parts)
    {
        using var stream = File.Create(path);
        foreach (var part in parts) stream.Write(part, 0, part.Length);
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
        catch { return false; }
    }

    private static string FindRepositoryRoot()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "PurgeWin.csproj"))
                    && File.Exists(Path.Combine(directory.FullName, "Utilities", "Strings.zh-Hans.json")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }
        throw new DirectoryNotFoundException("Could not locate the repository root for duplicate checks.");
    }
}
