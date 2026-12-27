using System.Diagnostics;
using System.Security.Cryptography;

namespace PurgeWin.Services;

internal sealed class UpdateDownloader(UpdateGitHub github, string folder)
{
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
    internal static Func<string, string>? TestPartialPathFactory { get; set; }
#endif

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
        var partial = CreatePartialPath(path);
        bool ownedByThisDownload = false;
        UpdateFileIdentity ownedIdentity = default;
        using var activeDownload = ActiveUpdateDownload.Track(partial);
        try
        {
            using var response = await github.OpenAssetAsync(asset.Id, token);
            if (response.Content.Headers.ContentLength is { } length && length != asset.Size)
                throw new UpdateException(UpdateError.Integrity);
            await using (var input = await response.Content.ReadAsStreamAsync(token))
            {
                await using var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 81920, FileOptions.Asynchronous);
                ownedByThisDownload = true;
                if (!UpdateFilePolicy.TryCaptureFileIdentity(output.SafeFileHandle, out ownedIdentity))
                    throw new UpdateException(UpdateError.Integrity);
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
            // Only the unique temporary file created by this download attempt is removed.
            if (ownedByThisDownload)
                UpdateFilePolicy.TryDeleteOwnedPartial(partial, ownedIdentity);
        }
    }

    private static string CreatePartialPath(string path)
    {
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
        if (TestPartialPathFactory is { } factory) return factory(path);
#endif
        return path + ".partial-" + Guid.NewGuid().ToString("N");
    }
}

/// <summary>
/// Cross-process, cross-session lease for update .partial- files across the
/// whole create -> write -> verify -> rename window. The lease is an
/// exclusive filesystem handle next to the fragment; cleanup skips a fragment
/// while its lease exists or cannot be opened exclusively. FileOptions.DeleteOnClose
/// lets the OS release the lease automatically if the process crashes.
/// </summary>
internal static class ActiveUpdateDownload
{
    internal const string LeaseSuffix = ".lease";

    internal static IDisposable Track(string path)
    {
        var leasePath = LeasePath(path);
        var stream = new FileStream(leasePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None,
            1, FileOptions.DeleteOnClose);
        return new Lease(stream);
    }

    internal static bool IsActive(string path)
    {
        try
        {
            var leasePath = LeasePath(path);
            if (File.Exists(leasePath)) return true;
            try
            {
                using var probe = new FileStream(leasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None,
                    1, FileOptions.None);
                return false;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                return false;
            }
            catch
            {
                // Sharing violation, delete pending, access denied or unreadable state: fail closed.
                return true;
            }
        }
        catch
        {
            return true;
        }
    }

    internal static bool IsLeaseFile(string? fileName) =>
        !string.IsNullOrEmpty(fileName) && fileName.EndsWith(LeaseSuffix, StringComparison.OrdinalIgnoreCase);

    private static string LeasePath(string path) => Path.GetFullPath(path) + LeaseSuffix;

    private sealed class Lease(FileStream stream) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { stream.Dispose(); } catch { }
        }
    }
}
