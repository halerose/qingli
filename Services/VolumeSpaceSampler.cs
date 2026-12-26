using System.Runtime.InteropServices;
using System.Text;
using PurgeWin.Models;

namespace PurgeWin.Services;

public readonly record struct VolumeSpaceProbe(string? VolumeGuid, uint SerialNumber, long? AvailableFreeBytes);

public sealed record VolumeSpaceTarget(string RootPath, string? VolumeGuid, uint SerialNumber, long? BeforeFreeBytes);

public sealed class VolumeSpaceSession
{
    private readonly Func<string, VolumeSpaceProbe> _probe;

    internal VolumeSpaceSession(IReadOnlyList<VolumeSpaceTarget> targets, Func<string, VolumeSpaceProbe> probe)
    {
        Targets = targets;
        _probe = probe;
    }

    public IReadOnlyList<VolumeSpaceTarget> Targets { get; }

    public IReadOnlyList<VolumeSpaceDelta> Complete()
    {
        var deltas = new List<VolumeSpaceDelta>(Targets.Count);
        foreach (var target in Targets)
        {
            VolumeSpaceProbe? after = null;
            try { after = _probe(target.RootPath); }
            catch { }
            deltas.Add(VolumeSpaceSampler.ToDelta(target, after));
        }
        return deltas;
    }
}

public static class VolumeSpaceSampler
{
    private readonly record struct ResolvedVolumeRoot(string Root, bool Resolved);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool GetVolumePathName(
        string lpszFileName, StringBuilder lpszVolumePathName, uint cchBufferLength);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(
        string lpszVolumeMountPoint, StringBuilder lpszVolumeName, uint cchBufferLength);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool GetVolumeInformation(
        string lpRootPathName, StringBuilder? lpVolumeNameBuffer, uint nVolumeNameSize,
        out uint lpVolumeSerialNumber, out uint lpMaximumComponentLength, out uint lpFileSystemFlags,
        StringBuilder? lpFileSystemNameBuffer, uint nFileSystemNameSize);

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool GetDiskFreeSpaceEx(
        string lpDirectoryName, out ulong lpFreeBytesAvailableToCaller,
        out ulong lpTotalNumberOfBytes, out ulong lpTotalNumberOfFreeBytes);

    public static IReadOnlyList<string> ResolveRoots(IEnumerable<string>? targetPaths,
        Func<string, string?>? resolveMountPoint = null) =>
        ResolveVolumeRoots(targetPaths, resolveMountPoint).Select(item => item.Root).ToList();

    private static IReadOnlyList<ResolvedVolumeRoot> ResolveVolumeRoots(IEnumerable<string>? targetPaths,
        Func<string, string?>? resolveMountPoint)
    {
        var roots = new List<ResolvedVolumeRoot>();
        if (targetPaths is null) return roots;
        var resolver = resolveMountPoint ?? ResolveMountPointPath;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in targetPaths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            var normalized = NormalizeTargetPath(path);
            if (normalized is null) continue;
            string? resolved = null;
            try { resolved = resolver(normalized); }
            catch { }
            var mount = NormalizeMountPoint(resolved);
            bool resolvedOk = mount is not null;
            mount ??= NormalizeRoot(Path.GetPathRoot(normalized));
            if (mount is null || !seen.Add(mount)) continue;
            roots.Add(new ResolvedVolumeRoot(mount, resolvedOk));
        }
        return roots;
    }

    private static string? NormalizeTargetPath(string path)
    {
        try
        {
            var value = path.Trim();
            if (value.Length < 3 || !char.IsAsciiLetter(value[0]) || value[1] != ':' || value[2] is not ('\\' or '/'))
                return null;
            return Path.GetFullPath(value);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    public static string? NormalizeRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        var value = root.Trim();
        if (value.Length == 2 && char.IsAsciiLetter(value[0]) && value[1] == ':') value += "\\";
        if (value.Length != 3 || !char.IsAsciiLetter(value[0]) || value[1] != ':' || value[2] is not ('\\' or '/'))
            return null;
        return $"{char.ToUpperInvariant(value[0])}:\\";
    }

    public static string? NormalizeMountPoint(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        var value = root.Trim();
        if (value.Length == 2 && char.IsAsciiLetter(value[0]) && value[1] == ':') value += "\\";
        if (value.Length < 3 || !char.IsAsciiLetter(value[0]) || value[1] != ':' || value[2] is not ('\\' or '/'))
            return null;
        string full;
        try { full = Path.GetFullPath(value); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
        if (full.Length < 3 || !char.IsAsciiLetter(full[0]) || full[1] != ':' || full[2] != '\\') return null;
        if (!full.EndsWith('\\')) full += "\\";
        return full.Length == 3 ? $"{char.ToUpperInvariant(full[0])}:\\" : full;
    }

    public static string? ResolveMountPointPath(string path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            return GetVolumePathName(path, buffer, (uint)buffer.Capacity) ? buffer.ToString() : null;
        }
        catch { return null; }
    }

    public static VolumeSpaceTarget Freeze(string root, Func<string, VolumeSpaceProbe>? probe = null)
    {
        var sampler = probe ?? DefaultProbe;
        VolumeSpaceProbe result;
        try { result = sampler(root); }
        catch { result = default; }
        var guid = string.IsNullOrWhiteSpace(result.VolumeGuid) ? null : result.VolumeGuid!.Trim();
        return new(root, guid, guid is null ? 0u : result.SerialNumber, result.AvailableFreeBytes);
    }

    private static VolumeSpaceTarget FreezeUnresolved(string root, Func<string, VolumeSpaceProbe> probe)
    {
        VolumeSpaceProbe result;
        try { result = probe(root); }
        catch { result = default; }
        return new(root, null, 0, result.AvailableFreeBytes);
    }

    private static string IdentityKey(VolumeSpaceTarget target) =>
        string.IsNullOrEmpty(target.VolumeGuid)
            ? $"root:{target.RootPath}"
            : $"volume:{target.VolumeGuid.TrimEnd('\\')}|{target.SerialNumber}";

    public static VolumeSpaceSession Begin(
        IEnumerable<string>? targetPaths, Func<string, VolumeSpaceProbe>? probe = null,
        Func<string, string?>? resolveMountPoint = null)
    {
        var sampler = probe ?? DefaultProbe;
        var targets = new List<VolumeSpaceTarget>();
        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var resolved in ResolveVolumeRoots(targetPaths, resolveMountPoint))
            {
                var target = resolved.Resolved ? Freeze(resolved.Root, sampler) : FreezeUnresolved(resolved.Root, sampler);
                if (!seen.Add(IdentityKey(target))) continue;
                targets.Add(target);
            }
        }
        catch { }
        return new VolumeSpaceSession(targets, sampler);
    }

    public static long? ComputeDelta(VolumeSpaceTarget before, VolumeSpaceProbe after)
    {
        if (string.IsNullOrEmpty(before.VolumeGuid) || string.IsNullOrWhiteSpace(after.VolumeGuid)) return null;
        if (!string.Equals(before.VolumeGuid, after.VolumeGuid, StringComparison.OrdinalIgnoreCase)) return null;
        if (before.SerialNumber != after.SerialNumber) return null;
        if (before.BeforeFreeBytes is not long beforeBytes || after.AvailableFreeBytes is not long afterBytes) return null;
        try { return checked(afterBytes - beforeBytes); }
        catch (OverflowException) { return null; }
    }

    public static VolumeSpaceDelta ToDelta(VolumeSpaceTarget before, VolumeSpaceProbe? after)
    {
        var guid = before.VolumeGuid ?? "";
        if (after is not { } current)
            return new VolumeSpaceDelta(before.RootPath, guid, before.SerialNumber, before.BeforeFreeBytes, null);
        var sameVolume = !string.IsNullOrEmpty(before.VolumeGuid)
            && !string.IsNullOrWhiteSpace(current.VolumeGuid)
            && string.Equals(before.VolumeGuid.Trim().TrimEnd('\\'), current.VolumeGuid.Trim().TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase)
            && before.SerialNumber == current.SerialNumber;
        long? afterBytes = sameVolume ? current.AvailableFreeBytes : null;
        return new VolumeSpaceDelta(before.RootPath, guid, before.SerialNumber, before.BeforeFreeBytes, afterBytes);
    }

    public static VolumeSpaceProbe DefaultProbe(string root)
    {
        if (!OperatingSystem.IsWindows()) return default;
        string? guid = null;
        uint serial = 0;
        long? free = null;
        try
        {
            var mount = NormalizeMountPoint(root) ?? NormalizeRoot(root) ?? root;
            var volumeName = new StringBuilder(512);
            bool guidOk = GetVolumeNameForVolumeMountPoint(mount, volumeName, (uint)volumeName.Capacity);
            bool serialOk = GetVolumeInformation(mount, null, 0, out uint serialNumber, out _, out _, null, 0);
            if (guidOk && serialOk)
            {
                guid = volumeName.ToString().TrimEnd('\\');
                serial = serialNumber;
            }
            if (GetDiskFreeSpaceEx(mount, out ulong available, out _, out _) && available <= long.MaxValue)
                free = (long)available;
        }
        catch { }
        return new(guid, serial, free);
    }
}
