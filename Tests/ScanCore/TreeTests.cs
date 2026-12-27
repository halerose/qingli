#if SCAN_CORE_TEST
using PurgeWin.Services;
internal static partial class Program
{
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
            for (int i = 0; i < 100; i++) File.WriteAllText(Path.Combine(dir.FullName, i.ToString()), "x");
            Check(FileSystemTreeSource.Instance.Entries(dir.FullName, new(), default).Count() == 101);
            foreach (var item in FolderSizing.AgedChildren(dir.FullName, 0)) item.Delete();
            Check(!dir.EnumerateFileSystemInfos().Any());
        }
        finally { dir.Delete(true); }
    }
}
#endif
