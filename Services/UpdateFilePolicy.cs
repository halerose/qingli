using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace PurgeWin.Services;

internal readonly record struct UpdateFileIdentity(
    ulong VolumeSerialNumber, ulong FileIdLow, ulong FileIdHigh, long CreationTimeUtcTicks);

/// <summary>
/// Shared ownership and location policy for update installer fragments.
/// Only exact updater temporary names inside a validated local directory
/// with no reparse point in its path may be considered for cleanup.
/// </summary>
internal static class UpdateFilePolicy
{
    private const uint FILE_READ_ATTRIBUTES = 0x00000080;
    private const uint DELETE = 0x00010000;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const uint FILE_SHARE_NONE = 0;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
    private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;

    private const string ArchitecturePattern = "(?:x64|x86|arm64)";
    private const string VersionPattern =
        @"[0-9]+(?:\.[0-9]+){2,3}(?:-beta\.(?:0|[1-9][0-9]*)(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?)?";

    private static readonly Regex PartialNamePattern = new(
        $@"^(?:Purge-{VersionPattern}-win-{ArchitecturePattern}-Setup\.exe|PurgeSetup-beta-win-{ArchitecturePattern}\.exe)\.partial-[0-9a-fA-F]{{32}}\z",
        RegexOptions.CultureInvariant);

    private static readonly Regex SetupNamePattern = new(
        $@"^Purge-(?<version>{VersionPattern})-win-(?<arch>x64|x86|arm64)-Setup\.exe\z",
        RegexOptions.CultureInvariant);

    private static readonly Regex BetaSetupNamePattern = new(
        @"^PurgeSetup-beta-win-(?<arch>x64|x86|arm64)\.exe\z",
        RegexOptions.CultureInvariant);

    internal static bool IsPartialUpdateFile(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return false;
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)) return false;
        return PartialNamePattern.IsMatch(fileName);
    }

    internal static bool TryGetSetupInstallerVersion(string? fileName, out string version)
    {
        version = "";
        if (!TryParseSetupInstallerVersion(fileName, out var parsed, out _)) return false;
        version = parsed.Display;
        return true;
    }

    internal static bool TryParseSetupInstallerVersion(string? fileName, out UpdateVersion version, out string architecture)
    {
        version = default;
        architecture = "";
        if (string.IsNullOrEmpty(fileName)) return false;
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)) return false;
        var match = SetupNamePattern.Match(fileName);
        if (!match.Success || !UpdateVersion.TryParse(match.Groups["version"].Value, out version)) return false;
        architecture = match.Groups["arch"].Value;
        return true;
    }

    internal static bool TryGetSetupArchitecture(string? fileName, out string architecture)
    {
        architecture = "";
        if (string.IsNullOrEmpty(fileName)) return false;
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)) return false;
        var match = SetupNamePattern.Match(fileName);
        if (!match.Success) match = BetaSetupNamePattern.Match(fileName);
        if (!match.Success) return false;
        architecture = match.Groups["arch"].Value;
        return true;
    }

    internal static bool IsBetaSetupInstaller(string? fileName, out string architecture)
    {
        architecture = "";
        if (string.IsNullOrEmpty(fileName)) return false;
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)) return false;
        var match = BetaSetupNamePattern.Match(fileName);
        if (!match.Success) return false;
        architecture = match.Groups["arch"].Value;
        return true;
    }

    internal static bool IsSupportedArchitecture(string? architecture) =>
        architecture is "x64" or "x86" or "arm64";

    internal static bool TryGetReleaseAssetFileName(UpdateChannel channel, UpdateVersion version,
        string architecture, out string name)
    {
        name = "";
        if (!IsSupportedArchitecture(architecture)) return false;
        if (channel == UpdateChannel.Beta)
        {
            if (!version.IsBeta) return false;
            name = $"PurgeSetup-beta-win-{architecture}.exe";
            return true;
        }
        if (version.IsBeta) return false;
        name = $"Purge-{version.CoreText}-win-{architecture}-Setup.exe";
        return true;
    }

    internal static string GetCacheInstallerFileName(UpdateChannel channel, UpdateVersion version, string architecture)
    {
        if (channel == UpdateChannel.Beta)
            return version.IsBeta && IsSupportedArchitecture(architecture)
                ? $"Purge-{version.Display}-win-{architecture}-Setup.exe" : "";
        return TryGetReleaseAssetFileName(UpdateChannel.Stable, version, architecture, out var name) ? name : "";
    }

    internal static bool IsExpectedSetupInstallerName(string? fileName, UpdateChannel channel,
        UpdateVersion version, string architecture)
    {
        if (string.IsNullOrEmpty(fileName)) return false;
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)) return false;
        return TryGetReleaseAssetFileName(channel, version, architecture, out var expected) && fileName == expected;
    }

    internal static bool IsValidStoredInstallerName(string? fileName, UpdateChannel channel,
        UpdateVersion version, string architecture)
    {
        if (IsExpectedSetupInstallerName(fileName, channel, version, architecture)) return true;
        if (channel != UpdateChannel.Beta || !version.IsBeta || !IsSupportedArchitecture(architecture)) return false;
        string cached = GetCacheInstallerFileName(channel, version, architecture);
        return cached.Length > 0 && fileName == cached;
    }

    internal static bool TryNormalizeUpdatesFolder(string? folder, out string root)
    {
        root = "";
        var normalized = PathScope.Normalize(folder);
        if (normalized is null || normalized.Length < 4 || normalized.StartsWith(@"\\", StringComparison.Ordinal) ||
            normalized.IndexOf(':', 2) >= 0) return false;
        var pathRoot = Path.GetPathRoot(normalized);
        if (string.IsNullOrEmpty(pathRoot) || pathRoot.Length != 3 || !char.IsAsciiLetter(pathRoot[0]) ||
            pathRoot[1] != ':' || pathRoot[2] != '\\') return false;
        if (string.Equals(normalized, Path.TrimEndingDirectorySeparator(pathRoot), StringComparison.OrdinalIgnoreCase))
            return false;
        if (DeletionSafetyPolicy.IsProtected(normalized) || DeletionSafetyPolicy.IsSystemPath(normalized)) return false;
        root = normalized;
        return true;
    }

    /// <summary>
    /// Validates the updates folder syntax and verifies that neither the folder
    /// nor any existing ancestor is a reparse point or junction. Unverifiable
    /// chain entries (access denied, dangling links, non-directories) fail closed.
    /// </summary>
    internal static bool TryValidateUpdatesFolder(string? folder, out string root, out bool reparsePoint)
    {
        reparsePoint = false;
        if (!TryNormalizeUpdatesFolder(folder, out root)) return false;
        if (!UpdateDirectory.IsSafeOrMissing(root))
        {
            reparsePoint = true;
            return false;
        }
        return true;
    }

    internal static bool IsDirectChild(string file, string root)
    {
        var normalized = PathScope.Normalize(file);
        if (normalized is null || !PathScope.IsWithin(normalized, root)) return false;
        return string.Equals(Path.GetDirectoryName(normalized), root, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsReparsePointEntry(string file)
    {
        try
        {
            return (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    internal static bool TryCaptureFileIdentity(SafeFileHandle handle, out UpdateFileIdentity identity)
    {
        identity = default;
        if (handle.IsInvalid || handle.IsClosed) return false;
        if (!NtfsTree.TryQueryBasic(handle, out var basic, out _)) return false;
        if ((basic.Attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) return false;
        if ((basic.Attributes & FILE_ATTRIBUTE_DIRECTORY) != 0) return false;
        if (!NtfsTree.TryQueryId(handle, out var id, out _)) return false;
        if (id.FileId.Low == 0 && id.FileId.High == 0) return false;
        identity = new UpdateFileIdentity(
            id.VolumeSerialNumber, id.FileId.Low, id.FileId.High, basic.CreationTimeUtcTicks);
        return true;
    }

    /// <summary>
    /// Removes a partial file only when the path still refers to the exact
    /// non-reparse entry created by this download attempt.
    /// </summary>
    internal static bool TryDeleteOwnedPartial(string path, UpdateFileIdentity expected)
    {
        if (!IsPartialUpdateFile(Path.GetFileName(path))) return false;
        try
        {
            using var handle = CreateFileW(path, DELETE | FILE_READ_ATTRIBUTES, FILE_SHARE_NONE, IntPtr.Zero,
                OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (handle.IsInvalid || handle.IsClosed) return false;
            if (!NtfsTree.TryQueryBasic(handle, out var basic, out _)) return false;
            if ((basic.Attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) return false;
            if ((basic.Attributes & FILE_ATTRIBUTE_DIRECTORY) != 0) return false;
            if (!NtfsTree.TryQueryStandard(handle, out var standard, out _)) return false;
            if (standard.Directory || standard.DeletePending) return false;
            if (!NtfsTree.TryQueryId(handle, out var id, out _)) return false;
            var actual = new UpdateFileIdentity(
                id.VolumeSerialNumber, id.FileId.Low, id.FileId.High, basic.CreationTimeUtcTicks);
            if (actual != expected) return false;
            return NtfsTree.TrySetDeleteDisposition(handle, out _);
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
}
