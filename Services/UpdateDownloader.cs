using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PurgeWin.Services;

internal sealed class UpdateDownloader(UpdateGitHub github, string folder)
{
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
    internal static Func<string, string>? TestPartialPathFactory { get; set; }
#endif

    public string GetPath(UpdateInfo info)
    {
        var asset = info.Asset ?? throw new UpdateException(UpdateError.Integrity);
        var version = UpdateVersion.Parse(info.LatestVersion);
        if (!UpdateFilePolicy.TryGetSetupArchitecture(asset.Name, out var architecture)
            || !UpdateFilePolicy.IsExpectedSetupInstallerName(asset.Name, info.Channel, version, architecture))
            throw new UpdateException(UpdateError.Integrity);
        string name = UpdateFilePolicy.GetCacheInstallerFileName(info.Channel, version, architecture);
        if (name.Length == 0 || !string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal))
            throw new UpdateException(UpdateError.Integrity);
        return Path.Combine(folder, name);
    }

    public async Task<bool> IsVerifiedAsync(string path, UpdateInfo info, CancellationToken token)
    {
        var asset = info.Asset;
        if (asset is null || !TryGetExpectedCacheFile(path, info, out var fileName)) return false;
        return await VerifyExistingFileAsync(fileName, asset.Size, asset.Sha256, token);
    }

    /// <summary>
    /// Fast existence gate for a cached installer: true only for the expected
    /// regular, non-reparse cache file. It avoids a manifest request on a cache
    /// miss and is never sufficient on its own to enter Ready.
    /// </summary>
    private bool HasCachedInstaller(string path, UpdateInfo info)
    {
        if (!TryGetExpectedCacheFile(path, info, out var fileName)) return false;
        try
        {
            if (!UpdateFilePolicy.TryValidateUpdatesFolder(folder, out var root, out _)) return false;
            using var directory = UpdateDirectory.OpenIfExists(root);
            if (directory is null) return false;
            using var handle = directory.OpenExistingFile(fileName);
            return UpdateFilePolicy.TryCaptureFileIdentity(handle, out _);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException)
        {
            return false;
        }
    }

    private bool TryGetExpectedCacheFile(string path, UpdateInfo info, out string fileName)
    {
        fileName = "";
        if (info.Asset is null) return false;
        string expected;
        try { expected = GetPath(info); }
        catch (UpdateException) { return false; }
        if (!Path.IsPathFullyQualified(path)
            || !string.Equals(Path.GetFullPath(path), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase))
            return false;
        fileName = Path.GetFileName(expected);
        return true;
    }

    /// <summary>
    /// Verifies a cached installer before entering the Ready stage. A cache
    /// miss skips the manifest request; for a present cache entry the bounded
    /// SHA256SUMS.txt fetched by the asset ID from the same API response is
    /// confirmed and cross-checked with the asset digest first, and only after
    /// that network wait finishes is the local cache file verified again under
    /// a pinned directory handle (reparse point, length and SHA-256), so no
    /// asynchronous request sits between that final check and Ready.
    /// </summary>
    public async Task<bool> IsVerifiedForReadyAsync(string path, UpdateInfo info, CancellationToken token)
    {
        var asset = info.Asset ?? throw new UpdateException(UpdateError.Integrity);
        if (!HasCachedInstaller(path, info)) return false;
        await VerifyChecksumManifestAsync(asset, info.Channel, token);
        return await IsVerifiedAsync(path, info, token);
    }

    private async Task<bool> VerifyExistingFileAsync(string fileName, long expectedSize,
        string expectedSha256, CancellationToken token)
    {
        try
        {
            if (!UpdateFilePolicy.TryValidateUpdatesFolder(folder, out var root, out _)) return false;
            using var directory = UpdateDirectory.OpenIfExists(root);
            if (directory is null) return false;
            using var handle = directory.OpenExistingFile(fileName);
            return await VerifyOpenedFileAsync(handle, directory, renameTo: null, requiredIdentity: null,
                expectedSize, expectedSha256, token);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException)
        {
            return false;
        }
    }

    public async Task<string> DownloadAsync(UpdateInfo info, Action<long> progress,
        Action verifying, CancellationToken token)
    {
        var asset = info.Asset ?? throw new UpdateException(UpdateError.Integrity);
        if (asset.Id <= 0 || Path.GetFileName(asset.Name) != asset.Name
            || asset.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || asset.Size <= 0 || asset.Size > UpdateRelease.MaxAssetSize
            || asset.Sha256 is not { Length: 64 } || !asset.Sha256.All(Uri.IsHexDigit))
            throw new UpdateException(UpdateError.Integrity);
        if (!UpdateFilePolicy.TryValidateUpdatesFolder(folder, out var updatesRoot, out _))
            throw new UpdateException(UpdateError.Integrity);
        var path = GetPath(info);
        string expectedSha256 = await VerifyChecksumManifestAsync(asset, info.Channel, token);
        if (await IsVerifiedAsync(path, info, token)) return path;
        var partial = CreatePartialPath(path);
        using var directory = UpdateDirectory.OpenOrCreate(updatesRoot);
        bool ownedByThisDownload = false;
        UpdateFileIdentity ownedIdentity = default;
        using var activeDownload = ActiveUpdateDownload.Track(directory, partial);
        try
        {
            using var response = await github.OpenAssetAsync(asset.Id, token);
            if (response.Content.Headers.ContentLength is { } length && length != asset.Size)
                throw new UpdateException(UpdateError.Integrity);
            await using (var input = await response.Content.ReadAsStreamAsync(token))
            {
                using var handle = directory.CreateFile(Path.GetFileName(partial), lease: false);
                await using var output = new FileStream(handle, FileAccess.Write, 81920, isAsync: true);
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
                if (total != asset.Size) throw new UpdateException(UpdateError.Integrity);
                progress(total);
            }
            verifying();
            using var verified = directory.OpenExistingFile(Path.GetFileName(partial), forRename: true);
            if (!await VerifyOpenedFileAsync(verified, directory, Path.GetFileName(path), ownedIdentity,
                    asset.Size, expectedSha256, token))
                throw new UpdateException(UpdateError.Integrity);
            return path;
        }
        finally
        {
            // Only the unique temporary file created by this download attempt is removed.
            if (ownedByThisDownload)
                UpdateFilePolicy.TryDeleteOwnedPartial(partial, ownedIdentity);
        }
    }

    private async Task<string> VerifyChecksumManifestAsync(UpdateAsset asset, UpdateChannel channel, CancellationToken token)
    {
        if (asset.ChecksumAssetId <= 0)
        {
            if (channel == UpdateChannel.Beta) throw new UpdateException(UpdateError.Integrity);
            return asset.Sha256;
        }
        if (asset.ChecksumAssetId == asset.Id || asset.ChecksumSize <= 0
            || asset.ChecksumSize > UpdateRelease.MaxChecksumManifestSize)
            throw new UpdateException(UpdateError.Integrity);
        using var response = await github.OpenAssetAsync(asset.ChecksumAssetId, token);
        if (response.Content.Headers.ContentLength is { } declared && declared != asset.ChecksumSize)
            throw new UpdateException(UpdateError.Integrity);
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        int limit = checked((int)asset.ChecksumSize);
        byte[] bytes = new byte[limit];
        int total = 0;
        while (total < limit)
        {
            int read = await stream.ReadAsync(bytes.AsMemory(total, limit - total), token);
            if (read == 0) break;
            total += read;
        }
        if (total != limit) throw new UpdateException(UpdateError.Integrity);
        byte[] extra = new byte[1];
        if (await stream.ReadAsync(extra, token) != 0) throw new UpdateException(UpdateError.Integrity);
        if (!string.IsNullOrEmpty(asset.ChecksumSha256))
        {
            var digest = Convert.ToHexString(SHA256.HashData(bytes));
            if (!digest.Equals(asset.ChecksumSha256, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException(UpdateError.Integrity);
        }
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { throw new UpdateException(UpdateError.Integrity); }
        return ParseChecksumManifest(text, asset.Name, asset.Sha256);
    }

    private static string ParseChecksumManifest(string text, string assetName, string digestSha256)
    {
        int matches = 0;
        string matched = "";
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.EndsWith('\r') ? rawLine[..^1] : rawLine;
            if (line.Length < 65 || line[64] != ' ') continue;
            int nameStart = (line.Length > 65 && line[65] is ' ' or '*') ? 66 : 65;
            if (!string.Equals(line[nameStart..], assetName, StringComparison.Ordinal)) continue;
            matches++;
            if (matches > 1) break;
            bool validHex = true;
            for (int i = 0; i < 64; i++)
                if (!Uri.IsHexDigit(line[i])) { validHex = false; break; }
            matched = validHex ? line[..64].ToLowerInvariant() : "";
        }
        if (matches != 1 || matched.Length != 64
            || !matched.Equals(digestSha256, StringComparison.OrdinalIgnoreCase))
            throw new UpdateException(UpdateError.Integrity);
        return matched;
    }

    private static async Task<bool> VerifyOpenedFileAsync(SafeFileHandle handle, UpdateDirectory directory,
        string? renameTo, UpdateFileIdentity? requiredIdentity, long expectedSize, string expectedSha256,
        CancellationToken token)
    {
        try
        {
            if (handle.IsInvalid || handle.IsClosed) return false;
            if (!UpdateFilePolicy.TryCaptureFileIdentity(handle, out var identity)) return false;
            if (requiredIdentity is { } required && identity != required) return false;
            if (!NtfsTree.TryQueryStandard(handle, out var standard, out _)) return false;
            if (standard.Directory || standard.DeletePending || standard.NumberOfLinks != 1
                || standard.EndOfFile != expectedSize) return false;
            using var stream = new FileStream(handle, FileAccess.Read, 81920, isAsync: false);
            var digest = await SHA256.HashDataAsync(stream, token);
            if (!Convert.ToHexString(digest).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase)) return false;
            if (renameTo is not null) directory.RenameFile(handle, renameTo);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or UpdateException)
        {
            return false;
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
/// while its lease exists or cannot be opened exclusively. FILE_DELETE_ON_CLOSE
/// lets the OS release the lease automatically if the process crashes.
/// </summary>
internal static class ActiveUpdateDownload
{
    internal const string LeaseSuffix = ".lease";

    internal static IDisposable Track(UpdateDirectory directory, string path) =>
        directory.CreateFile(Path.GetFileName(path) + LeaseSuffix, lease: true);

#if PURGE_CONSOLE_TEST
    internal static IDisposable Track(string path)
    {
        using var directory = UpdateDirectory.OpenOrCreate(Path.GetDirectoryName(path)!);
        return Track(directory, path);
    }
#endif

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
}
