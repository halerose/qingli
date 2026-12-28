using System.Security.Cryptography;
using PurgeWin.Models;

namespace PurgeWin.Services;

public enum DuplicateCheckStatus
{
    NotChecked,
    Running,
    CompletedWithDuplicates,
    CompletedNoDuplicates,
    Cancelled,
    Failed,
}

public sealed record DuplicateCheckFile(string Path, long Bytes, DateTime LastModified, LargeFileCategory Category);

public sealed record DuplicateGroup(string GroupId, IReadOnlyList<string> Paths, string KeeperPath);

public sealed class DuplicateCheckException : Exception
{
    public DuplicateCheckException(string message, Exception? inner = null) : base(message, inner) { }
}

/// Pure duplicate detection over an immutable file snapshot. Groups by size,
/// compares a first/last sample hash, then verifies the full SHA-256. Any IO
/// failure or mid-read size/timestamp change fails the check instead of
/// reporting "no duplicates"; cancellation is never swallowed.
public static class DuplicateCheck
{
    private const int SampleBytes = 8192;
    private const int BufferBytes = 65536;
#if PURGE_UX_TEST
    internal static long TestBytesRead;
#endif
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
    internal static Action? TestChunkRead;
#endif

    public static IReadOnlyList<DuplicateGroup> FindDuplicates(
        IReadOnlyList<DuplicateCheckFile> files, CancellationToken token)
    {
#if PURGE_UX_TEST
        TestBytesRead = 0;
#endif
        token.ThrowIfCancellationRequested();
        var tracked = new List<DuplicateCheckFile>();
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (file.Category == LargeFileCategory.AiModel) continue;
            VerifyMetadata(file, token);
            tracked.Add(file);
        }
        var sizeGroups = tracked
            .GroupBy(file => file.Bytes)
            .Where(group => group.Count() > 1)
            .OrderBy(group => group.Key)
            .ToList();
        var groups = new List<DuplicateGroup>();
        var groupIndex = 1;
        foreach (var sizeGroup in sizeGroups)
        {
            token.ThrowIfCancellationRequested();
            var byQuick = new Dictionary<string, List<DuplicateCheckFile>>(StringComparer.Ordinal);
            foreach (var file in sizeGroup.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                var quick = QuickHash(file, token);
                if (quick.Length == 0) continue;
                if (!byQuick.TryGetValue(quick, out var list)) byQuick[quick] = list = [];
                list.Add(file);
            }
            foreach (var quickGroup in byQuick.Values
                         .Where(list => list.Count > 1)
                         .OrderBy(list => list[0].Path, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                var byFull = new Dictionary<string, List<DuplicateCheckFile>>(StringComparer.Ordinal);
                foreach (var file in quickGroup)
                {
                    token.ThrowIfCancellationRequested();
                    var full = FullHash(file, token);
                    if (full.Length == 0) continue;
                    if (!byFull.TryGetValue(full, out var list)) byFull[full] = list = [];
                    list.Add(file);
                }
                foreach (var dupSet in byFull.Values
                             .Where(list => list.Count > 1)
                             .OrderBy(list => list[0].Path, StringComparer.OrdinalIgnoreCase))
                {
                    token.ThrowIfCancellationRequested();
                    // Keep the oldest copy outside Downloads when possible.
                    var ordered = dupSet
                        .OrderBy(file => file.Path.Contains("\\Downloads\\", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                        .ThenBy(file => file.LastModified)
                        .ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    groups.Add(new DuplicateGroup(
                        $"dup-{groupIndex++}",
                        ordered.Select(file => file.Path).ToArray(),
                        ordered[0].Path));
                }
            }
        }
        foreach (var file in tracked)
        {
            token.ThrowIfCancellationRequested();
            VerifyMetadata(file, token);
        }
        token.ThrowIfCancellationRequested();
        return groups;
    }

    private static string QuickHash(DuplicateCheckFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
#if SCAN_CORE_TEST
            var readToken = token;
#else
            using var readLease = VolumeIoGate.Shared.AcquireRead(VolumeIoGate.Shared.Resolve(file.Path), token);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, readLease.Token);
            var readToken = linked.Token;
#endif
            using var stream = OpenVerified(file);
            var buffer = new byte[SampleBytes * 2];
            int read = ReadFully(stream, buffer, 0, SampleBytes, readToken);
            if (stream.Length > SampleBytes)
            {
                stream.Seek(-Math.Min(SampleBytes, stream.Length), SeekOrigin.End);
                read += ReadFully(stream, buffer, SampleBytes, SampleBytes, readToken);
            }
            VerifyUnchanged(file, stream);
            return Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, read)));
        }
        catch (OperationCanceledException) { throw; }
        catch (DuplicateCheckException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new DuplicateCheckException($"Could not read '{file.Path}'.", ex);
        }
    }

    private static string FullHash(DuplicateCheckFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
#if SCAN_CORE_TEST
            var readToken = token;
#else
            using var readLease = VolumeIoGate.Shared.AcquireRead(VolumeIoGate.Shared.Resolve(file.Path), token);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, readLease.Token);
            var readToken = linked.Token;
#endif
            using var stream = OpenVerified(file);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[BufferBytes];
            long total = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                readToken.ThrowIfCancellationRequested();
                sha.AppendData(buffer, 0, read);
                total += read;
#if PURGE_UX_TEST
                TestBytesRead += read;
#endif
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
                TestChunkRead?.Invoke();
#endif
            }
            if (total != file.Bytes)
                throw new DuplicateCheckException($"File changed while reading: '{file.Path}'.");
            VerifyUnchanged(file, stream);
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (OperationCanceledException) { throw; }
        catch (DuplicateCheckException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new DuplicateCheckException($"Could not read '{file.Path}'.", ex);
        }
    }

    private static FileStream OpenVerified(DuplicateCheckFile file)
    {
        VerifySnapshot(file);
        var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length != file.Bytes)
        {
            stream.Dispose();
            throw new DuplicateCheckException($"File changed since the scan: '{file.Path}'.");
        }
        return stream;
    }

    private static void VerifyUnchanged(DuplicateCheckFile file, FileStream stream)
    {
        if (stream.Length != file.Bytes)
            throw new DuplicateCheckException($"File changed while reading: '{file.Path}'.");
        VerifySnapshot(file);
    }

#if PURGE_CONSOLE_TEST
    internal static Action<string>? TestMetadataRead;
#endif
    private static void VerifyMetadata(DuplicateCheckFile file, CancellationToken token)
    {
#if SCAN_CORE_TEST
        token.ThrowIfCancellationRequested();
        VerifySnapshot(file);
        token.ThrowIfCancellationRequested();
#else
        using var read = VolumeIoGate.Shared.AcquireRead(VolumeIoGate.Shared.Resolve(file.Path), token);
#if PURGE_CONSOLE_TEST
        TestMetadataRead?.Invoke(file.Path);
#endif
        read.Token.ThrowIfCancellationRequested();
        VerifySnapshot(file);
        read.Token.ThrowIfCancellationRequested();
#endif
    }

    private static void VerifySnapshot(DuplicateCheckFile file)
    {
        try
        {
            var info = new FileInfo(file.Path);
            if (!info.Exists) throw new DuplicateCheckException($"File disappeared or is inaccessible: '{file.Path}'.");
            if (info.Length != file.Bytes || info.LastWriteTimeUtc != file.LastModified.ToUniversalTime())
                throw new DuplicateCheckException($"File changed since the scan: '{file.Path}'.");
        }
        catch (DuplicateCheckException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or System.Security.SecurityException)
        {
            throw new DuplicateCheckException($"Could not inspect '{file.Path}'.", ex);
        }
    }

    private static int ReadFully(Stream stream, byte[] buffer, int offset, int count, CancellationToken token)
    {
        int total = 0;
        while (total < count)
        {
            token.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, offset + total, count - total);
            if (read <= 0) break;
            total += read;
#if PURGE_UX_TEST
            TestBytesRead += read;
#endif
        }
        return total;
    }
}
