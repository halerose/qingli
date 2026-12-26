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
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(
        string lpszVolumeMountPoint, StringBuilder lpszVolumeName, uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformation(
        string lpRootPathName, StringBuilder? lpVolumeNameBuffer, uint nVolumeNameSize,
        out uint lpVolumeSerialNumber, out uint lpMaximumComponentLength, out uint lpFileSystemFlags,
        StringBuilder? lpFileSystemNameBuffer, uint nFileSystemNameSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpaceEx(
        string lpDirectoryName, out ulong lpFreeBytesAvailableToCaller,
        out ulong lpTotalNumberOfBytes, out ulong lpTotalNumberOfFreeBytes);

    public static IReadOnlyList<string> ResolveRoots(IEnumerable<string>? targetPaths)
    {
        var roots = new List<string>();
        if (targetPaths is null) return roots;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in targetPaths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            string? root;
            try { root = Path.GetPathRoot(path.Trim()); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            var normalized = NormalizeRoot(root);
            if (normalized is null || !seen.Add(normalized)) continue;
            roots.Add(normalized);
        }
        return roots;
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

    public static VolumeSpaceTarget Freeze(string root, Func<string, VolumeSpaceProbe>? probe = null)
    {
        var sampler = probe ?? DefaultProbe;
        VolumeSpaceProbe result;
        try { result = sampler(root); }
        catch { result = default; }
        var guid = string.IsNullOrWhiteSpace(result.VolumeGuid) ? null : result.VolumeGuid!.Trim();
        return new(root, guid, result.SerialNumber, result.AvailableFreeBytes);
    }

    public static VolumeSpaceSession Begin(
        IEnumerable<string>? targetPaths, Func<string, VolumeSpaceProbe>? probe = null)
    {
        var sampler = probe ?? DefaultProbe;
        var targets = new List<VolumeSpaceTarget>();
        try
        {
            foreach (var root in ResolveRoots(targetPaths))
                targets.Add(Freeze(root, sampler));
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
            && string.Equals(before.VolumeGuid, current.VolumeGuid, StringComparison.OrdinalIgnoreCase)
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
            var volumeName = new StringBuilder(512);
            bool guidOk = GetVolumeNameForVolumeMountPoint(root, volumeName, (uint)volumeName.Capacity);
            bool serialOk = GetVolumeInformation(root, null, 0, out uint serialNumber, out _, out _, null, 0);
            if (guidOk && serialOk)
            {
                guid = volumeName.ToString().TrimEnd('\\');
                serial = serialNumber;
            }
            if (GetDiskFreeSpaceEx(root, out ulong available, out _, out _) && available <= long.MaxValue)
                free = (long)available;
        }
        catch { }
        return new(guid, serial, free);
    }
}
