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
            await store.SaveAsync(snapshot);
            var file = dir.GetFiles("*.json", SearchOption.AllDirectories).Single();
            await Expect<IOException>(ScanCacheStore.ReplaceAsync(file.FullName, async (stream, ct) =>
            {
                Check(Path.GetDirectoryName(stream.Name) == file.DirectoryName);
                await stream.WriteAsync(new byte[] { 1 }, ct);
                throw new IOException();
            }, default));
            Check(file.Directory!.GetFiles("*.tmp").Length == 0);
            await Expect<ArgumentException>(store.SaveAsync(snapshot with { Complete = false }));
            await Expect<OperationCanceledException>(store.SaveAsync(snapshot, new(true)));
            foreach (var miss in new[] { key with { VolumeId = "2" }, key with { RootsFingerprint = "2" },
                         key with { ExclusionsFingerprint = "2" }, key with { Category = "2" }, key with { Version = 2 } })
                Check(await store.ReadLatestAsync(miss) is null);
            await store.SaveAsync(snapshot with { CapturedUtc = now.AddSeconds(1), Items = [] });
            Check((await store.ReadLatestAsync(key))!.Items.Count == 0);
            var latest = file.Directory.GetFiles("*.json").MaxBy(f => f.Name)!;
            await File.WriteAllTextAsync(latest.FullName, "{");
            var preview = await store.ReadLatestAsync(key);
            Check(preview is { IsReadOnly: true, IsCurrentDuplicateResult: false } &&
                preview.Items.Single() == snapshot.Items[0] && preview.Items is IList<ScanPreviewItem> { IsReadOnly: true });
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.SaveAsync(snapshot)));
            Check((await store.ReadLatestAsync(key))!.Items.Single().Bytes == 123);
        }
        finally { dir.Delete(true); }
    }
}
#endif
