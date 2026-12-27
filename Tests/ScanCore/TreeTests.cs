#if SCAN_CORE_TEST
using PurgeWin.Services;
using PurgeWin.Models;
internal static partial class Program
{
    private sealed class InjectedSource(Func<IEnumerable<FileSystemInfo>> open) : ITreeSource
    {
        public TreeRead<FileSystemInfo> Entries(string directory, EnumerationOptions options, CancellationToken token) =>
            new(open, token);

        public TreeRead<string> Directories(string directory, string pattern, CancellationToken token) =>
            throw new NotSupportedException();
    }

    private static void CheckIncompleteScans(DirectoryInfo dir, FileInfo file)
    {
        using (var output = file.OpenWrite()) output.SetLength(LargeFileScanner.MinimumBytes);
        file.Refresh();
        IEnumerable<FileSystemInfo> Fault()
        {
            yield return file;
            throw new IOException();
        }
        var bad = new InjectedSource(Fault);
        var good = new InjectedSource(() => [file]);
        var large = new List<LargeFileItem>();
        var cloud = new List<OneDriveFileItem>();
        var seenLarge = new HashSet<string>();
        var seenCloud = new HashSet<string>();
        foreach (var source in new[] { bad, good })
        {
            LargeFileScanner.WalkFolder(dir.FullName, "x", "x", null, new HashSet<string>(), 0, 1,
                seenLarge, large.Add, default, source);
            OneDriveScanner.WalkRoot(dir.FullName, dir.FullName, new HashSet<string>(), new PathScope([dir.FullName]),
                0, 1, seenCloud, cloud, default, source);
            int expected = source == bad ? 0 : 1;
            Check(large.Count == expected && cloud.Count == expected);
            Check(seenLarge.Count == expected && seenCloud.Count == expected);
        }
        Check(FolderSizing.Measure(dir.FullName, default, null, _ => Fault()) == (0L, DateTime.MinValue));
        bool incomplete = false;
        Check(FolderSizing.Measure(dir.FullName, default, () => incomplete = true, _ => Fault()).Bytes == 0 && incomplete);
        file.Attributes |= FileAttributes.Hidden | FileAttributes.System;
        try
        {
            Check(FolderSizing.Measure(dir.FullName).Bytes == file.Length);
            Check(FolderSizing.Measure(dir.FullName, default, () => throw new InvalidOperationException()).Bytes == file.Length);
        }
        finally { file.Attributes = FileAttributes.Normal; }

        var match = dir.CreateSubdirectory("match");
        IEnumerable<string> BrokenWildcard(string root, string pattern)
        {
            yield return match.FullName;
            throw new IOException();
        }
        string template = Path.Combine(dir.FullName, "mat*");
        Check(!PathExpander.Expand(template, BrokenWildcard).Any());
        Check(PathExpander.Expand(template).Single() == match.FullName);
        match.Delete();
    }

    private static void TreeTests()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var file = new FileInfo(Path.Combine(dir.FullName, "first"));
            File.WriteAllText(file.FullName, "first");
            int moves = 0, errors = 0, disposed = 0;
            IEnumerable<FileSystemInfo> Fault()
            {
                try
                {
                    moves++;
                    yield return file;
                    moves++;
                    throw new IOException();
                }
                finally { disposed++; }
            }

            using var stream = PathExpander.Stream(Fault, default, _ => errors++).GetEnumerator();
            Check(stream.MoveNext() && stream.Current == file && moves == 1);
            Check(!stream.MoveNext() && errors == 1 && disposed == 1);
            Check(!FolderSizing.PlanChildren(dir.FullName, 0, (_, _) => errors++, Fault).Any());
            Check(errors == 2 && disposed == 2);
            using var cancel = new CancellationTokenSource();
            using var iterator = PathExpander.Stream(Fault, cancel.Token).GetEnumerator();
            Check(iterator.MoveNext());
            cancel.Cancel();
            try { iterator.MoveNext(); throw new InvalidOperationException(); }
            catch (OperationCanceledException) { }
            Check(disposed == 3 && moves == 5);
            Check(!PathExpander.Stream<int>(() => throw new UnauthorizedAccessException(), default, _ => errors++).Any());
            Check(errors == 3);
            using var race = new CancellationTokenSource();
            IEnumerable<FileSystemInfo> CancelDuringMove()
            {
                yield return file;
                race.Cancel();
                throw new IOException();
            }
            try
            {
                _ = PathExpander.Stream(CancelDuringMove, race.Token, _ => errors++).Count();
                throw new InvalidOperationException();
            }
            catch (OperationCanceledException ex) { Check(ex.CancellationToken == race.Token && errors == 3); }

            using var filtering = new CancellationTokenSource();
            IEnumerable<FileSystemInfo> CancelDuringFilter()
            {
                yield return file;
                filtering.Cancel();
                yield return file;
                throw new InvalidOperationException();
            }
            try
            {
                _ = FolderSizing.PlanChildren(dir.FullName, 0, null, CancelDuringFilter, filtering.Token).First();
                throw new InvalidOperationException();
            }
            catch (OperationCanceledException ex) { Check(ex.CancellationToken == filtering.Token); }

            File.WriteAllBytes(file.FullName, new byte[70000]);
            file.Refresh();
            var entry = new PurgeWin.Models.CatalogEntry { Mode = "contents" };
            var scope = new PathScope([dir.FullName]);
            var partial = CleanupEstimate.MeasureCacheTargets(entry, [dir.FullName], scope, default, _ => Fault());
            Check(partial.Bytes == 0 && partial.Targets.Count == 0 && partial.LastModified == DateTime.MinValue);
            int roots = 0;
            var mixed = CleanupEstimate.MeasureCacheTargets(entry, [dir.FullName, dir.FullName], scope,
                default, _ => ++roots == 1 ? [file] : Fault());
            Check(roots == 2 && mixed.Bytes == 0 && mixed.Targets.Count == 0);
            var recovered = CleanupEstimate.MeasureCacheTargets(entry, [dir.FullName], scope, default);
            Check(recovered.Bytes == 70000 && recovered.Targets.Count == 1);
            CheckIncompleteScans(dir, file);
            for (int i = 0; i < 100; i++) File.WriteAllText(Path.Combine(dir.FullName, i.ToString()), "x");
            Check(FileSystemTreeSource.Instance.Entries(dir.FullName, new(), default).Count() == 101);
            foreach (var item in FolderSizing.AgedChildren(dir.FullName, 0)) item.Delete();
            Check(!dir.EnumerateFileSystemInfos().Any());
        }
        finally { dir.Delete(true); }
    }
}

// The console target exercises the real directory walkers without WinUI or an AI catalog scan.
namespace PurgeWin.Services
{
    internal static class DuplicateAndAiScanner
    {
        internal static IEnumerable<LargeFileItem> ScanAiModels(ISet<string> excluded, CancellationToken token, PathScope scope)
            => throw new NotSupportedException();
    }
}

namespace PurgeWin.Models
{
    public enum OneDriveSyncState { Local, Pinned, CloudOnly }

    public class LargeFileItem
    {
        public string FullPath { get; init; } = "";
        public string Name { get; init; } = "";
        public string FolderDisplay { get; init; } = "";
        public string? FolderDisplayEn { get; init; }
        public string? FolderPath { get; init; }
        public long Bytes { get; init; }
        public DateTime LastModified { get; init; }
        public LargeFileCategory Category { get; init; }
        public string? SpecialLabel { get; init; }
        public string? SpecialLabelEn { get; init; }
        public string? SpecialExplanation { get; init; }
        public string? SpecialExplanationEn { get; init; }
        public bool IsOneDriveSynced { get; init; }
    }

    public sealed class OneDriveFileItem : LargeFileItem
    {
        public OneDriveSyncState SyncState { get; init; }
    }
}
#endif
