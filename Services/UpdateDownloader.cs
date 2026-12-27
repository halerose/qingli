using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace PurgeWin.Services;

internal sealed class UpdateDownloader(UpdateGitHub github, string folder)
{
    public async Task<bool> IsVerifiedAsync(string path, UpdateAsset asset, CancellationToken token)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != asset.Size) return false;
        if (!UpdateFilePolicy.TryValidateUpdatesFolder(folder, out var root, out _)) return false;
        if (!UpdateFilePolicy.IsDirectChild(path, root) || UpdateFilePolicy.IsReparsePointEntry(path)) return false;
        await using var file = File.OpenRead(path);
        var digest = await SHA256.HashDataAsync(file, token);
        return Convert.ToHexString(digest).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    public string GetPath(UpdateAsset asset) => Path.Combine(folder, Path.GetFileName(asset.Name));

    public async Task<string> DownloadAsync(UpdateAsset asset, Action<long> progress,
        Action verifying, CancellationToken token)
    {
        if (asset.Id <= 0 || Path.GetFileName(asset.Name) != asset.Name)
            throw new UpdateException(UpdateError.Integrity);
        if (!UpdateFilePolicy.TryValidateUpdatesFolder(folder, out var updatesRoot, out _))
            throw new UpdateException(UpdateError.Integrity);
        Directory.CreateDirectory(updatesRoot);
        if (UpdateFilePolicy.PathContainsReparsePoint(updatesRoot))
            throw new UpdateException(UpdateError.Integrity);
        var path = GetPath(asset);
        if (await IsVerifiedAsync(path, asset, token)) return path;
        var partial = path + ".partial-" + Guid.NewGuid().ToString("N");
        using var activeDownload = ActiveUpdateDownload.Track(partial);
        try
        {
            using var response = await github.OpenAssetAsync(asset.Id, token);
            if (response.Content.Headers.ContentLength is { } length && length != asset.Size)
                throw new UpdateException(UpdateError.Integrity);
            await using (var input = await response.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 81920, FileOptions.Asynchronous))
            {
                byte[] buffer = new byte[81920];
                long total = 0;
                var timer = Stopwatch.StartNew();
                int read;
                while ((read = await input.ReadAsync(buffer, token)) != 0)
                {
                    total += read;
                    if (total > asset.Size) throw new UpdateException(UpdateError.Integrity);
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    if (timer.ElapsedMilliseconds >= 100) { progress(total); timer.Restart(); }
                }
                progress(total);
            }
            verifying();
            if (!await IsVerifiedAsync(partial, asset, token)) throw new UpdateException(UpdateError.Integrity);
            File.Move(partial, path, overwrite: true);
            return path;
        }
        finally
        {
            // Only the unique temporary path created by this download attempt is removed.
            if (UpdateFilePolicy.IsPartialUpdateFile(Path.GetFileName(partial)) && File.Exists(partial))
                try { File.Delete(partial); } catch { }
        }
    }
}

/// <summary>
/// Cross-process lease for update .partial- files across the whole
/// write -> verify -> rename window. Cleanup probes the same named event
/// and skips files while any process still holds the lease.
/// </summary>
internal static class ActiveUpdateDownload
{
    private const string LeasePrefix = @"Local\PurgeWin.UpdatePartialLease.";

    internal static IDisposable Track(string path)
    {
        var normalized = Path.GetFullPath(path);
        var lease = new EventWaitHandle(true, EventResetMode.ManualReset, LeaseName(normalized), out var createdNew);
        if (!createdNew)
        {
            lease.Dispose();
            throw new IOException("An update partial lease is already active for this path.");
        }
        return new Lease(lease);
    }

    internal static bool IsActive(string path)
    {
        try
        {
            var normalized = Path.GetFullPath(path);
            if (!EventWaitHandle.TryOpenExisting(LeaseName(normalized), out var lease)) return false;
            using (lease) return lease.WaitOne(0);
        }
        catch
        {
            // Unreadable or denied lease state is treated as active (fail closed).
            return true;
        }
    }

    private static string LeaseName(string normalizedPath)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath.ToUpperInvariant()));
        return LeasePrefix + Convert.ToHexString(hash);
    }

    private sealed class Lease(EventWaitHandle handle) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { handle.Reset(); } catch { }
            handle.Dispose();
        }
    }
}
