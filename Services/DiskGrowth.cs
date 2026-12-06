using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PurgeWin.Services;

internal enum DiskGrowthStatus { BaselineSaved, ScopeChanged, Compared, NoComparableFolders, NoMeasuredFolders, RootLimitReached }

internal sealed record FolderGrowth(string Name, long DeltaBytes);

internal sealed record DiskGrowthResult(DiskGrowthStatus Status, DateTimeOffset ScannedAt,
    DateTimeOffset? PreviousAt, int ComparedCount, int SkippedCount, IReadOnlyList<FolderGrowth> Growth);

internal sealed class DiskGrowth(Func<string> dataFolder, Func<string, string>? volumeId = null, int folderEntryLimit = 100_000)
{
    private const int RootEntryLimit = 2_000;
    private const int ScanEntryLimit = 500_000;
    private const int DepthLimit = 64;
    private const int ResultLimit = 10;

    // Inaccessible directories must throw so a partial total cannot look complete.
    private static readonly EnumerationOptions Options = new() { AttributesToSkip = 0, IgnoreInaccessible = false };
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
    private readonly Func<string, string> _volumeId = volumeId ?? GetVolumeId;

    // Null means the directory existed but could not be measured completely.
    private sealed record Snapshot(DateTimeOffset ScannedAt, string[] Excluded, Dictionary<string, long?> Folders,
        string? Root = null, Dictionary<string, DateTimeOffset>? FolderTimes = null);

    public Task<DiskGrowthResult> ScanAsync(string root, PathScope scope, CancellationToken token) =>
        Task.Run(() => Scan(root, scope, token), token);

    private DiskGrowthResult Scan(string root, PathScope scope, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (scope.Roots.Count != 1 || !PathComparer.Equals(root, scope.Roots[0]))
            throw new ArgumentException("Disk growth requires one matching root.", nameof(root));
        if (!scope.Allows(root))
            return new(DiskGrowthStatus.NoMeasuredFolders, DateTimeOffset.Now, null, 0, 0, []);
        if (PathExpander.HasReparsePointAncestor(root) || IsReparsePoint(File.GetAttributes(root)))
            throw new IOException("The scan root is redirected.");

        var volume = _volumeId(root);
        var folder = dataFolder();
        var exclusions = scope.Excluded.Append(folder)
            .Where(path => PathScope.IsWithin(path, root)).Distinct(PathComparer).Order(PathComparer).ToArray();
        var scanScope = new PathScope([root], exclusions);
        // Volume GUID prevents a swapped removable disk from inheriting the same drive letter's baseline.
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(volume.ToUpperInvariant())));
        string path = Path.Combine(folder, $"disk-growth-v1-{key}.json");
        var previous = Load(path);
        bool scopeChanged = previous is not null && !SameScope(previous, root, exclusions);
        if (scopeChanged)
        {
            // Keep the original baseline and give each other root and exclusion set its own file.
            string scopeKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(exclusions.Prepend(root).Select(value => value.ToUpperInvariant())))));
            path = Path.Combine(folder, $"disk-growth-v1-{key}-{scopeKey}.json");
            previous = Load(path);
        }
        var scannedAt = DateTimeOffset.Now;
        var measured = Measure(root, scanScope, token);
        if (!PathComparer.Equals(_volumeId(root), volume))
            throw new IOException("The volume changed during the scan.");
        token.ThrowIfCancellationRequested();
        if (measured is null)
            return new(DiskGrowthStatus.RootLimitReached, scannedAt, null, 0, 0, []);

        var current = new Snapshot(scannedAt, exclusions, measured, root);
        int skipped = current.Folders.Values.Count(bytes => bytes is null);
        if (current.Folders.Count == skipped)
            return new(DiskGrowthStatus.NoMeasuredFolders, current.ScannedAt, null, 0, skipped, []);

        var result = Compare(previous, current, skipped);
        if (scopeChanged && previous is null) result = result with { Status = DiskGrowthStatus.ScopeChanged };
        if (result.Status != DiskGrowthStatus.NoComparableFolders)
        {
            if (previous is not null && SameScope(previous, root, exclusions))
                current = PreserveUnmeasured(previous, current);
            Save(path, current, token);
        }
        return result;
    }

    private Dictionary<string, long?>? Measure(string root, PathScope scope, CancellationToken token)
    {
        var directories = new List<DirectoryInfo>();
        int rootEntries = 0;
        foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos("*", Options))
        {
            token.ThrowIfCancellationRequested();
            if (++rootEntries > RootEntryLimit) return null;
            if (entry is DirectoryInfo directory && scope.Allows(directory.FullName)
                && !DeletionSafetyPolicy.IsSystemPath(directory.FullName))
                directories.Add(directory);
        }

        var totals = new Dictionary<string, long?>(PathComparer);
        int remaining = ScanEntryLimit;
        foreach (var directory in directories.OrderBy(directory => directory.Name, PathComparer))
        {
            token.ThrowIfCancellationRequested();
            if (totals.ContainsKey(directory.Name))
            {
                // A case-sensitive Windows directory may contain two names differing only by case.
                totals[directory.Name] = null;
                continue;
            }
            totals.Add(directory.Name, remaining == 0 ? null : MeasureFolder(directory, scope, ref remaining, token));
        }
        return totals;
    }

    private long? MeasureFolder(DirectoryInfo directory, PathScope scope, ref int remaining, CancellationToken token)
    {
        int folderRemaining = folderEntryLimit;
        try { return Walk(directory, scope, 0, ref folderRemaining, ref remaining, token); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException) { return null; }
    }

    private static long? Walk(DirectoryInfo directory, PathScope scope, int depth,
        ref int folderRemaining, ref int remaining, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (depth > DepthLimit || IsReparsePoint(File.GetAttributes(directory.FullName))) return null;
        long bytes = 0;
        foreach (var entry in directory.EnumerateFileSystemInfos("*", Options))
        {
            token.ThrowIfCancellationRequested();
            if (folderRemaining == 0 || remaining == 0) return null;
            folderRemaining--;
            remaining--;
            if (!scope.Allows(entry.FullName) || IsReparsePoint(entry.Attributes)) continue;
            long? size = entry is FileInfo file ? file.Length
                : Walk((DirectoryInfo)entry, scope, depth + 1, ref folderRemaining, ref remaining, token);
            if (size is null) return null;
            bytes = checked(bytes + size.Value);
        }
        return bytes;
    }

    private static bool IsReparsePoint(FileAttributes attributes) => (attributes & FileAttributes.ReparsePoint) != 0;

    private static DiskGrowthResult Compare(Snapshot? previous, Snapshot current, int skipped)
    {
        if (previous is null)
            return new(DiskGrowthStatus.BaselineSaved, current.ScannedAt, null, 0, skipped, []);
        if (!SameScope(previous, current.Root!, current.Excluded))
            return new(DiskGrowthStatus.ScopeChanged, current.ScannedAt, null, 0, skipped, []);

        var before = new Dictionary<string, long?>(previous.Folders, PathComparer);
        var previousTimes = previous.FolderTimes is null ? new Dictionary<string, DateTimeOffset>(PathComparer)
            : new Dictionary<string, DateTimeOffset>(previous.FolderTimes, PathComparer);
        var growth = new List<FolderGrowth>();
        DateTimeOffset? commonTime = null;
        bool mixedTimes = false;
        int compared = 0;
        foreach (var (name, bytes) in current.Folders)
        {
            if (bytes is null) continue;
            // Root enumeration completed, so a directory absent from the previous listing starts at zero.
            long? oldBytes = before.GetValueOrDefault(name, 0);
            if (oldBytes is null) { skipped++; continue; }
            var measuredAt = previousTimes.GetValueOrDefault(name, previous.ScannedAt);
            if (commonTime is null) commonTime = measuredAt;
            else if (commonTime != measuredAt) mixedTimes = true;
            compared++;
            if (bytes.Value > oldBytes.Value) growth.Add(new(name, bytes.Value - oldBytes.Value));
        }
        var top = growth.OrderByDescending(item => item.DeltaBytes).ThenBy(item => item.Name, PathComparer)
            .Take(ResultLimit).ToArray();
        var status = compared > 0 ? DiskGrowthStatus.Compared : DiskGrowthStatus.NoComparableFolders;
        return new(status, current.ScannedAt, mixedTimes ? null : commonTime ?? previous.ScannedAt, compared, skipped, top);
    }

    private static Snapshot PreserveUnmeasured(Snapshot previous, Snapshot current)
    {
        var before = new Dictionary<string, long?>(previous.Folders, PathComparer);
        var previousTimes = previous.FolderTimes is null ? new Dictionary<string, DateTimeOffset>(PathComparer)
            : new Dictionary<string, DateTimeOffset>(previous.FolderTimes, PathComparer);
        var folders = new Dictionary<string, long?>(current.Folders, PathComparer);
        var carriedTimes = new Dictionary<string, DateTimeOffset>(PathComparer);
        foreach (var (name, bytes) in current.Folders)
        {
            if (bytes is not null || !before.TryGetValue(name, out var oldBytes) || oldBytes is null) continue;
            folders[name] = oldBytes;
            carriedTimes[name] = previousTimes.GetValueOrDefault(name, previous.ScannedAt);
        }
        return current with { Folders = folders, FolderTimes = carriedTimes.Count == 0 ? null : carriedTimes };
    }

    private static bool SameScope(Snapshot snapshot, string root, string[] exclusions) =>
        PathComparer.Equals(snapshot.Root, root) && snapshot.Excluded.SequenceEqual(exclusions, PathComparer);

    private static Snapshot? Load(string path)
    {
        try
        {
            var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path));
            return snapshot is { Excluded: not null, Folders: not null }
                && snapshot.Folders.Values.All(bytes => bytes is null or >= 0) ? snapshot : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException) { return null; }
    }

    private static void Save(string path, Snapshot snapshot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(snapshot));
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string GetVolumeId(string root)
    {
        var volume = new StringBuilder(50);
        if (GetVolumeNameForVolumeMountPoint(root, volume, volume.Capacity)) return volume.ToString();
        throw new IOException("The local volume could not be identified.", new Win32Exception(Marshal.GetLastWin32Error()));
    }

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string root, StringBuilder volume, int length);
}
