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
    private readonly record struct ResolvedVolumeRoot(string Root, bool Resolved, string UnknownKey = "");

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
        ResolveVolumeRoots(targetPaths, resolveMountPoint).Where(item => item.Resolved)
            .Select(item => item.Root).ToList();

    private static IReadOnlyList<ResolvedVolumeRoot> ResolveVolumeRoots(IEnumerable<string>? targetPaths,
        Func<string, string?>? resolveMountPoint)
    {
        var roots = new List<ResolvedVolumeRoot>();
        if (targetPaths is null) return roots;
        var resolver = resolveMountPoint ?? ResolveMountPointPath;
        var resolvedSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknownSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in targetPaths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var trimmed = raw.Trim();
            var normalized = NormalizeTargetPath(trimmed);
            if (normalized is null)
            {
                // UNC, device and unparseable paths stay visible as explicit
                // unknown volumes instead of disappearing from the measurement.
                if (trimmed.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith(@"\??\UNC\", StringComparison.OrdinalIgnoreCase))
                    trimmed = @"\\" + trimmed[8..];
                var unsupportedKey = "unsupported:" + trimmed;
                if (unknownSeen.Add(unsupportedKey))
                    roots.Add(new ResolvedVolumeRoot(trimmed, false, unsupportedKey));
                continue;
            }
            string? resolved = null;
            try { resolved = resolver(normalized); }
            catch { }
            var mount = NormalizeMountPoint(resolved);
            if (mount is not null)
            {
                if (resolvedSeen.Add(mount))
                    roots.Add(new ResolvedVolumeRoot(mount, true, ""));
                continue;
            }
            var fallback = NormalizeRoot(Path.GetPathRoot(normalized));
            if (fallback is null)
            {
                var unsupportedKey = "unsupported:" + normalized;
                if (unknownSeen.Add(unsupportedKey))
                    roots.Add(new ResolvedVolumeRoot(normalized, false, unsupportedKey));
                continue;
            }
            // A failed mount-point lookup falls back to the guessed drive root
            // for probing, but keeps its own unknown key so it can never be
            // swallowed by a successfully resolved root of the same letter.
            var unresolvedKey = "unresolved:" + normalized;
            if (unknownSeen.Add(unresolvedKey))
                roots.Add(new ResolvedVolumeRoot(fallback, false, unresolvedKey));
        }
        return roots;
    }

    private static string? NormalizeTargetPath(string path)
    {
        try
        {
            var value = path.Trim();
            if (value.StartsWith(@"\\?\", StringComparison.Ordinal) || value.StartsWith(@"\??\", StringComparison.Ordinal))
            {
                value = value[4..];
                if (value.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) return null;
            }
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
        if (value.StartsWith(@"\\?\", StringComparison.Ordinal) || value.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            value = value[4..];
            if (value.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) return null;
        }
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
            // Long paths need the extended prefix for the Win32 call, and the
            // mount-point buffer grows on demand instead of a fixed 1024 cap.
            var isExtended = path.StartsWith(@"\\?\", StringComparison.Ordinal);
            var callPath = isExtended || path.Length < 240 ? path : @"\\?\" + path;
            var capacity = Math.Clamp(path.Length + 2, 1024, 32768);
            while (capacity <= 32768)
            {
                var buffer = new StringBuilder(capacity);
                if (GetVolumePathName(callPath, buffer, (uint)capacity)) return buffer.ToString();
                if (capacity == 32768) break;
                capacity = Math.Min(capacity * 2, 32768);
            }
            return null;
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
                if (resolved.Resolved)
                {
                    var target = Freeze(resolved.Root, sampler);
                    if (!seen.Add(IdentityKey(target))) continue;
                    targets.Add(target);
                }
                else
                {
                    var target = FreezeUnresolved(resolved.Root, sampler);
                    // Unknown records live in their own key space so a guessed
                    // drive root can never collide with a measured volume.
                    if (!seen.Add("unknown:" + resolved.UnknownKey)) continue;
                    targets.Add(target);
                }
            }
        }
        catch { }
        return new VolumeSpaceSession(targets, sampler);
    }

    public static VolumeSpaceDelta UnlocatedVolume(string? label) =>
        new(string.IsNullOrWhiteSpace(label) ? "?" : label.Trim(), "", 0, null, null);

    public static bool CanLocateTargetVolume(string? path, Func<string, string?>? resolveMountPoint = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var normalized = NormalizeTargetPath(path);
        if (normalized is null) return false;
        try
        {
            var mount = NormalizeMountPoint((resolveMountPoint ?? ResolveMountPointPath)(normalized));
            return mount is not null;
        }
        catch { return false; }
    }

    public static IReadOnlyList<VolumeSpaceDelta> IncludeUnlocatedVolumes(
        IReadOnlyList<VolumeSpaceDelta>? volumes, IEnumerable<string?>? labels)
    {
        var result = volumes is null ? new List<VolumeSpaceDelta>() : new List<VolumeSpaceDelta>(volumes);
        if (labels is not null)
            foreach (var label in labels)
                result.Add(UnlocatedVolume(label));
        return result;
    }

    public static VolumeSpaceDelta ToDelta(VolumeSpaceTarget before, VolumeSpaceProbe? after)
    {
        var guid = before.VolumeGuid ?? "";
        if (after is not { } current)
            return new VolumeSpaceDelta(before.RootPath, guid, before.SerialNumber, before.BeforeFreeBytes, null);
        var afterGuid = string.IsNullOrWhiteSpace(current.VolumeGuid) ? "" : current.VolumeGuid.Trim();
        var afterSerial = afterGuid.Length == 0 ? 0u : current.SerialNumber;
        var sameVolume = !string.IsNullOrEmpty(before.VolumeGuid) && afterGuid.Length > 0
            && string.Equals(NormalizeVolumeGuid(before.VolumeGuid), NormalizeVolumeGuid(afterGuid),
                StringComparison.OrdinalIgnoreCase)
            && before.SerialNumber == afterSerial;
        long? afterBytes = sameVolume ? current.AvailableFreeBytes : null;
        return new VolumeSpaceDelta(before.RootPath, guid, before.SerialNumber, before.BeforeFreeBytes, afterBytes,
            afterGuid, afterSerial);
    }

    public static string NormalizeVolumeGuid(string? guid) => (guid ?? "").Trim().TrimEnd('\\');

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
