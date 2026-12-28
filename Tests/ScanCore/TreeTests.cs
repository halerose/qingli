#if SCAN_CORE_TEST
using PurgeWin.Services;
using PurgeWin.Models;
internal static partial class Program
{
    private sealed class InjectedSource(Func<IEnumerable<FileSystemInfo>> open,
        Func<IEnumerable<string>>? directories = null) : ITreeSource
    {
        public TreeRead<FileSystemInfo> Entries(string directory, EnumerationOptions options, CancellationToken token) =>
            new(open, token);

        public TreeRead<string> Directories(string directory, string pattern, CancellationToken token) =>
            new(directories ?? throw new NotSupportedException(), token);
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
        foreach (var error in new Exception[] { new IOException(), new UnauthorizedAccessException() })
        {
            var read = new TreeRead<FileSystemInfo>(() => [file, file], default);
            int lengths = 0;
            var committed = read.Committed(1, new HashSet<string>(), new HashSet<string>(), default,
                candidate => ++lengths == 1 ? candidate.Length : throw error);
            Check(!committed.Any() && lengths == 2 && !read.Complete);
        }

        int failures = 0;
        Check(FolderSizing.Measure(dir.FullName, default, () => failures++, _ => Fault()) == (0L, DateTime.MinValue));
        Check(failures == 1);
        var visible = Path.Combine(dir.FullName, "visible");
        File.WriteAllBytes(visible, [1, 2, 3]);
        file.Attributes |= FileAttributes.Hidden | FileAttributes.System;
        try
        {
            Check(FolderSizing.Measure(dir.FullName).Bytes == 3);
            Check(FolderSizing.Measure(dir.FullName, default, () => failures++).Bytes == file.Length + 3);
            Check(failures == 1);
        }
        finally
        {
            file.Attributes = FileAttributes.Normal;
            File.Delete(visible);
        }

        CheckDirectoryReads(dir);
        var match = dir.CreateSubdirectory("match");
        IEnumerable<string> BrokenWildcard(string root, string pattern)
        {
            yield return match.FullName;
            throw new IOException();
        }
        string template = Path.Combine(dir.FullName, "mat*");
        Check(!PathExpander.Expand(template, BrokenWildcard).Any());
        Check(PathExpander.Expand(template).Single() == match.FullName);
        var other = dir.CreateSubdirectory("match2");
        var first = match.CreateSubdirectory("child");
        var second = other.CreateSubdirectory("child");
        IEnumerable<string> TwoLevels(string root, string pattern)
        {
            if (pattern == "mat*")
            {
                yield return match.FullName;
                yield return other.FullName;
                yield break;
            }
            if (root == match.FullName) yield return first.FullName;
            else
            {
                yield return second.FullName;
                throw new IOException();
            }
        }
        var twoLevels = Path.Combine(template, "chi*");
        Check(!PathExpander.Expand(twoLevels, TwoLevels).Any());
        Check(PathExpander.Expand(twoLevels).Count() == 2);
        try
        {
            _ = PathExpander.Expand(template, (_, _) => throw new OperationCanceledException()).Any();
            throw new InvalidOperationException();
        }
        catch (OperationCanceledException) { }
        match.Delete(true);
        other.Delete(true);
    }

    private static void CheckDirectoryReads(DirectoryInfo dir)
    {
        var model = dir.CreateSubdirectory("models--sample");
        using (var output = File.Create(Path.Combine(model.FullName, "weights")))
            output.SetLength(LargeFileScanner.MinimumBytes);
        IEnumerable<string> Fault()
        {
            yield return model.FullName;
            throw new IOException();
        }

        var previous = Environment.GetEnvironmentVariable("HF_HUB_CACHE");
        try
        {
            Environment.SetEnvironmentVariable("HF_HUB_CACHE", dir.FullName);
            var scope = new PathScope([dir.FullName]);
            var bad = new InjectedSource(() => [], Fault);
            Check(!DuplicateAndAiScanner.ScanAiModels(new HashSet<string>(), default, scope, bad).Any());
            Check(DuplicateAndAiScanner.ScanAiModels(new HashSet<string>(), default, scope).Single().FullPath == model.FullName);
            Check(!LargeFileScanner.GetScanRoots([dir.FullName], default, bad).Any(r => r.Path == model.FullName));
            Check(LargeFileScanner.GetScanRoots([dir.FullName], default).Any(r => r.Path == model.FullName));
        }
        finally
        {
            Environment.SetEnvironmentVariable("HF_HUB_CACHE", previous);
            model.Delete(true);
        }
    }

    private static void CreateJunction(string link, string target)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{link}\" \"{target}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
        })!;
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException("Could not create junction fixture.");
    }

    private static void CheckReparseQueryFailures()
    {
        var root = Directory.CreateTempSubdirectory();
        string junction = "", contentsJunction = "", modelJunction = "";
        try
        {
            var visible = Path.Combine(root.FullName, "visible.bin");
            File.WriteAllBytes(visible, [1, 2, 3]);
            var target = root.CreateSubdirectory("target");
            junction = Path.Combine(root.FullName, "junction");
            CreateJunction(junction, target.FullName);
            var cached = new DirectoryInfo(root.FullName).EnumerateFileSystemInfos().Single(e => e.Name == "junction");
            var visibleInfo = new FileInfo(visible);
            Check((cached.Attributes & FileAttributes.ReparsePoint) != 0);
            Check(PathExpander.ClassifyReparseLink(cached) == ReparseLinkKind.Link);
            Check(PathExpander.IsReparseLink(cached));
            Check(PathExpander.ClassifyReparseLink(visibleInfo) == ReparseLinkKind.Normal);
            Check(!PathExpander.IsReparseLink(visibleInfo));

            FileInfo big;
            try
            {
                PathExpander.FailReparseTagQuery = path => string.Equals(path, junction, StringComparison.OrdinalIgnoreCase);
                Check(PathExpander.ClassifyReparseLink(cached) == ReparseLinkKind.QueryFailed);
                Check(PathExpander.IsReparseLink(cached));

                int failures = 0;
                Check(FolderSizing.Measure(root.FullName, default, () => failures++) == (0L, DateTime.MinValue));
                Check(failures == 1);
                Check(FolderSizing.Measure(root.FullName).Bytes == 3);

                big = new FileInfo(Path.Combine(root.FullName, "big.bin"));
                using (var output = File.Create(big.FullName)) output.SetLength(LargeFileScanner.MinimumBytes);
                big.Refresh();
                var read = new TreeRead<FileSystemInfo>(() => [cached, big], default);
                var committed = read.Committed(LargeFileScanner.MinimumBytes, new HashSet<string>(), new HashSet<string>(), default);
                Check(!committed.Any() && !read.Complete);

                using (var cancelRead = new CancellationTokenSource())
                {
                    var token = cancelRead.Token;
                    PathExpander.FailReparseTagQuery = path =>
                    {
                        if (!string.Equals(path, junction, StringComparison.OrdinalIgnoreCase)) return false;
                        cancelRead.Cancel();
                        return true;
                    };
                    var canceledRead = new TreeRead<FileSystemInfo>(() => [cached, big], token);
                    try
                    {
                        _ = canceledRead.Committed(LargeFileScanner.MinimumBytes, new HashSet<string>(),
                            new HashSet<string>(), token);
                        throw new InvalidOperationException();
                    }
                    catch (OperationCanceledException ex) { Check(ex.CancellationToken == token); }
                }

                using (var cancelLarge = new CancellationTokenSource())
                {
                    var token = cancelLarge.Token;
                    PathExpander.FailReparseTagQuery = path =>
                    {
                        if (!string.Equals(path, junction, StringComparison.OrdinalIgnoreCase)) return false;
                        cancelLarge.Cancel();
                        return true;
                    };
                    var largeItems = new List<LargeFileItem>();
                    var largeSeen = new HashSet<string>();
                    try
                    {
                        LargeFileScanner.WalkFolder(root.FullName, "x", "x", null, new HashSet<string>(), 0, 1,
                            largeSeen, largeItems.Add, token, new InjectedSource(() => [cached, big]));
                        throw new InvalidOperationException();
                    }
                    catch (OperationCanceledException ex) { Check(ex.CancellationToken == token); }
                    Check(largeItems.Count == 0 && largeSeen.Count == 0);
                }

                using (var cancelCloud = new CancellationTokenSource())
                {
                    var token = cancelCloud.Token;
                    PathExpander.FailReparseTagQuery = path =>
                    {
                        if (!string.Equals(path, junction, StringComparison.OrdinalIgnoreCase)) return false;
                        cancelCloud.Cancel();
                        return true;
                    };
                    var cloudItems = new List<OneDriveFileItem>();
                    var cloudSeen = new HashSet<string>();
                    try
                    {
                        OneDriveScanner.WalkRoot(root.FullName, root.FullName, new HashSet<string>(),
                            new PathScope([root.FullName]), 0, 1, cloudSeen, cloudItems, token,
                            new InjectedSource(() => [cached, big]));
                        throw new InvalidOperationException();
                    }
                    catch (OperationCanceledException ex) { Check(ex.CancellationToken == token); }
                    Check(cloudItems.Count == 0 && cloudSeen.Count == 0);
                }

                using (var cancelStrict = new CancellationTokenSource())
                {
                    var token = cancelStrict.Token;
                    PathExpander.FailReparseTagQuery = path =>
                    {
                        if (!string.Equals(path, junction, StringComparison.OrdinalIgnoreCase)) return false;
                        cancelStrict.Cancel();
                        return true;
                    };
                    try
                    {
                        _ = FolderSizing.Measure(root.FullName, token, () => failures++);
                        throw new InvalidOperationException();
                    }
                    catch (OperationCanceledException ex) { Check(ex.CancellationToken == token); }
                }

                PathExpander.FailReparseTagQuery = path => string.Equals(path, junction, StringComparison.OrdinalIgnoreCase);
                Check(!PathExpander.Expand(Path.Combine(root.FullName, "*")).Any());

                var contentsRoot = root.CreateSubdirectory("contents");
                var keep = new FileInfo(Path.Combine(contentsRoot.FullName, "keep.bin"));
                File.WriteAllBytes(keep.FullName, [4, 5, 6]);
                keep.Refresh();
                contentsJunction = Path.Combine(contentsRoot.FullName, "link");
                CreateJunction(contentsJunction, target.FullName);
                var cachedContentsLink = new DirectoryInfo(contentsRoot.FullName).EnumerateFileSystemInfos()
                    .Single(e => e.Name == "link");
                var contentsEntry = new PurgeWin.Models.CatalogEntry { Mode = "contents" };
                var scope = new PathScope([root.FullName]);
                PathExpander.FailReparseTagQuery = path =>
                    string.Equals(path, contentsJunction, StringComparison.OrdinalIgnoreCase);
                var invalid = CleanupEstimate.MeasureCacheTargets(contentsEntry, [contentsRoot.FullName], scope,
                    default, _ => [keep, cachedContentsLink]);
                Check(invalid.Bytes == 0 && invalid.Targets.Count == 0 && invalid.LastModified == DateTime.MinValue);
                int agedErrors = 0;
                Check(!FolderSizing.PlanChildren(contentsRoot.FullName, 0, (_, _) => agedErrors++,
                    () => [keep, cachedContentsLink]).Any());
                Check(agedErrors == 1);
                PathExpander.FailReparseTagQuery = null;
                var recoveredContents = CleanupEstimate.MeasureCacheTargets(contentsEntry, [contentsRoot.FullName], scope,
                    default, _ => [keep, cachedContentsLink]);
                Check(recoveredContents.Bytes == 3 && recoveredContents.Targets.Count == 1);
            }
            finally { PathExpander.FailReparseTagQuery = null; }

            var clean = new TreeRead<FileSystemInfo>(() => [cached, big], default);
            var cleanCommitted = clean.Committed(LargeFileScanner.MinimumBytes, new HashSet<string>(), new HashSet<string>(), default);
            Check(clean.Complete && ReferenceEquals(cleanCommitted.Single(), big));

            Directory.Delete(junction);
            Check(PathExpander.ClassifyReparseLink(cached) == ReparseLinkKind.QueryFailed);
            Check(PathExpander.IsReparseLink(cached));
            Check(PathExpander.IsReparsePoint(junction));

            var staleRead = new TreeRead<FileSystemInfo>(() => [cached], default);
            var staleCommitted = staleRead.Committed(0, new HashSet<string>(), new HashSet<string>(), default);
            Check(!staleCommitted.Any() && !staleRead.Complete);

            int staleFailures = 0;
            Check(FolderSizing.Measure(root.FullName, default, () => staleFailures++, _ => [cached]) == (0L, DateTime.MinValue));
            Check(staleFailures == 1);

            var large = new List<LargeFileItem>();
            var seen = new HashSet<string>();
            LargeFileScanner.WalkFolder(root.FullName, "x", "x", null, new HashSet<string>(), 0, 1, seen, large.Add,
                default, new InjectedSource(() => [cached, big]));
            Check(large.Count == 0 && seen.Count == 0);

            var hfRoot = root.CreateSubdirectory("hf");
            var model = hfRoot.CreateSubdirectory("models--sample");
            using (var output = File.Create(Path.Combine(model.FullName, "weights")))
                output.SetLength(LargeFileScanner.MinimumBytes);
            var modelTarget = hfRoot.CreateSubdirectory("model-target");
            modelJunction = Path.Combine(model.FullName, "junction");
            CreateJunction(modelJunction, modelTarget.FullName);
            var previous = Environment.GetEnvironmentVariable("HF_HUB_CACHE");
            try
            {
                Environment.SetEnvironmentVariable("HF_HUB_CACHE", hfRoot.FullName);
                var scope = new PathScope([root.FullName]);
                PathExpander.FailReparseTagQuery = path => string.Equals(path, modelJunction, StringComparison.OrdinalIgnoreCase);
                Check(!DuplicateAndAiScanner.ScanAiModels(new HashSet<string>(), default, scope)
                    .Any(item => item.FullPath == model.FullName));
                PathExpander.FailReparseTagQuery = null;
                Check(DuplicateAndAiScanner.ScanAiModels(new HashSet<string>(), default, scope)
                    .Any(item => item.FullPath == model.FullName));
            }
            finally
            {
                PathExpander.FailReparseTagQuery = null;
                Environment.SetEnvironmentVariable("HF_HUB_CACHE", previous);
            }
        }
        finally
        {
            PathExpander.FailReparseTagQuery = null;
            if (junction.Length > 0 && Directory.Exists(junction)) Directory.Delete(junction);
            if (contentsJunction.Length > 0 && Directory.Exists(contentsJunction)) Directory.Delete(contentsJunction);
            if (modelJunction.Length > 0 && Directory.Exists(modelJunction)) Directory.Delete(modelJunction);
            root.Delete(true);
        }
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
            CheckReparseQueryFailures();
            for (int i = 0; i < 100; i++) File.WriteAllText(Path.Combine(dir.FullName, i.ToString()), "x");
            Check(FileSystemTreeSource.Instance.Entries(dir.FullName, new(), default).Count() == 101);
            foreach (var item in FolderSizing.AgedChildren(dir.FullName, 0)) item.Delete();
            Check(!dir.EnumerateFileSystemInfos().Any());
        }
        finally { dir.Delete(true); }
    }
}

namespace PurgeWin.Models
{
    public enum OneDriveSyncState { Local, Pinned, CloudOnly }

    public class LargeFileItem
    {
        public string FullPath { get; init; } = "";
        public string Name { get; init; } = "";
        public string? NameEn { get; init; }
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
        public string? DuplicateGroupId { get; set; }
        public bool IsDuplicateKeeper { get; set; }
        public int DuplicateGroupCount { get; set; }
        public bool IsDuplicate => !string.IsNullOrEmpty(DuplicateGroupId);
        public bool IsOneDriveSynced { get; init; }
    }

    public sealed class OneDriveFileItem : LargeFileItem
    {
        public OneDriveSyncState SyncState { get; init; }
    }
}
#endif
