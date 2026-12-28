#if SCAN_CORE_TEST
using PurgeWin.Services;
internal static partial class Program
{
    private static async Task CacheTests()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new ScanCacheStore(dir.FullName);
            var key = new ScanCacheKey("volume", "root", "exclude", "large", 1);
            var now = DateTime.UtcNow;
            var snapshot = new ScanSnapshot(key, now, true, [new("sample", 123, now)]);
            var read = FileSystemTreeSource.Instance.Entries(dir.FullName, new(), default);
            ITreeRead[] reads = [read];
            await Expect<ArgumentException>(store.SaveAsync(snapshot, reads));
            Check(read.Count() == 0 && read.Complete);
            IEnumerable<int> Fault()
            {
                yield return 1;
                throw new IOException();
            }
            var broken = new TreeRead<int>(Fault, default);
            Check(broken.Single() == 1 && !broken.Complete);
            await Expect<ArgumentException>(store.SaveAsync(snapshot, [read, broken]));
            Check(await store.ReadLatestAsync(key) is null);
            await store.SaveAsync(snapshot, reads);
            var file = dir.GetFiles("*.json", SearchOption.AllDirectories).Single();
            var partition = file.Directory ?? throw new InvalidOperationException("Missing partition");
            await Expect<IOException>(ScanCacheStore.ReplaceAsync(file.FullName, async (stream, ct) =>
            {
                Check(Path.GetDirectoryName(stream.Name) == file.DirectoryName);
                await stream.WriteAsync(new byte[] { 1 }, ct);
                throw new IOException();
            }, default));
            Check(partition.GetFiles("*.tmp").Length == 0);
            await Expect<ArgumentException>(store.SaveAsync(snapshot with { Complete = false }, reads));
            await Expect<ArgumentException>(store.SaveAsync(snapshot with { Items = null! }, reads));
            await Expect<OperationCanceledException>(store.SaveAsync(snapshot, reads, new(true)));
            foreach (var miss in new[] { key with { VolumeId = "2" }, key with { RootsFingerprint = "2" },
                         key with { ExclusionsFingerprint = "2" }, key with { Category = "2" }, key with { Version = 2 } })
                Check(await store.ReadLatestAsync(miss) is null);
            await store.SaveAsync(snapshot with { CapturedUtc = now.AddSeconds(1), Items = [] }, reads);
            Check((await store.ReadLatestAsync(key))!.Items.Count == 0);
            var latest = partition.GetFiles("*.json").MaxBy(f => f.Name)!;
            await File.WriteAllTextAsync(latest.FullName, "{");
            var preview = await store.ReadLatestAsync(key);
            Check(preview is { IsReadOnly: true, IsCurrentDuplicateResult: false } &&
                preview.Items.Single() == snapshot.Items[0] && preview.Items is IList<ScanPreviewItem> { IsReadOnly: true });
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.SaveAsync(snapshot, reads)));
            Check((await store.ReadLatestAsync(key))!.Items.Single().Bytes == 123);
            var unc = await DriveMediaDetector.DetectAsync(@"\\server\Share\", default);
            var alias = await DriveMediaDetector.DetectAsync(@"\\?\UNC\SERVER\share\folder", default);
            Check(unc.VolumeId.Length > 0 && unc.VolumeId == alias.VolumeId && unc.Limit == 1);
            var networkKey = key with { VolumeId = unc.VolumeId };
            await store.SaveAsync(snapshot with { Key = networkKey }, reads);
            Check((await store.ReadLatestAsync(networkKey))!.Items.Single().Bytes == 123);
        }
        finally { dir.Delete(true); }
    }
}
#endif
