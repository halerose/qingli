using System.Security.Cryptography;
using System.Text.Json;

namespace PurgeWin.Services;

internal sealed class ScanCacheStore(string directory)
{
    private static readonly SemaphoreSlim[] Writers = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1)).ToArray();
    private readonly string root = Path.GetFullPath(directory);

    private string Partition(ScanCacheKey key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key.VolumeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(key.RootsFingerprint);
        ArgumentException.ThrowIfNullOrWhiteSpace(key.ExclusionsFingerprint);
        ArgumentException.ThrowIfNullOrWhiteSpace(key.Category);
        return Path.Combine(root, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(key))));
    }

    private static bool Valid(ScanSnapshot snapshot) =>
        snapshot.Complete && snapshot.CapturedUtc.Kind == DateTimeKind.Utc && snapshot.Items is not null &&
        snapshot.Items.All(i => i is not null && i.Bytes >= 0 && !string.IsNullOrWhiteSpace(i.Path)
            && i.ModifiedUtc.Kind == DateTimeKind.Utc);

    public async Task SaveAsync(ScanSnapshot snapshot, IReadOnlyCollection<ITreeRead> reads,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (reads.Count == 0 || reads.Any(read => !read.Complete))
            throw new ArgumentException("Every source must have completed.", nameof(reads));
        ArgumentNullException.ThrowIfNull(snapshot.Items);
        snapshot = snapshot with { Items = (ScanPreviewItem[])snapshot.Items.Clone() };
        if (!Valid(snapshot)) throw new ArgumentException("Expected a complete UTC snapshot.", nameof(snapshot));
        var partition = Partition(snapshot.Key);
        var path = Path.Combine(partition, $"{snapshot.CapturedUtc.Ticks:D19}.json");
        var writer = Writers[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(path) % Writers.Length];
        await writer.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(partition);
            await ReplaceAsync(path, (stream, ct) => JsonSerializer.SerializeAsync(stream, snapshot,
                cancellationToken: ct), token).ConfigureAwait(false);
        }
        finally { writer.Release(); }
    }

    internal static async Task ReplaceAsync(string path, Func<FileStream, CancellationToken, Task> write,
        CancellationToken token)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            65536, FileOptions.Asynchronous);
        try
        {
            await using (stream)
            {
                await write(stream, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    public async Task<ScanPreview?> ReadLatestAsync(ScanCacheKey key, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string partition = Partition(key);
        var files = PathExpander.Stream(() => Directory.EnumerateFiles(partition, "*.json"), token);
        foreach (string file in files.OrderDescending(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var data = await JsonSerializer.DeserializeAsync<ScanSnapshot>(stream, cancellationToken: token)
                    .ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (data is not null && data.Key == key && Valid(data) &&
                    Path.GetFileName(file) == $"{data.CapturedUtc.Ticks:D19}.json")
                    return new(key, data.CapturedUtc, Array.AsReadOnly(data.Items));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // A damaged or locked shard does not hide an earlier complete preview.
            }
        }
        return null;
    }
}
