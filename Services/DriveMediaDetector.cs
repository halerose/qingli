using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PurgeWin.Services;

internal enum DriveMedium { Hdd, Ssd }

internal sealed record DriveMedia(string PhysicalId, string VolumeId, DriveMedium Medium)
{
    public int Limit => Medium == DriveMedium.Ssd ? 2 : 1;
}

internal static class DriveMediaDetector
{
    private const uint IoctlStorageGetDeviceNumber = 0x002D1080;
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    internal const uint StorageDeviceProperty = 0;
    private const uint StorageDeviceSeekPenaltyProperty = 7;
    private const uint PropertyStandardQuery = 0;

    [StructLayout(LayoutKind.Sequential)]
    internal struct StoragePropertyQuery
    {
        internal uint PropertyId;
        internal uint QueryType;
        internal byte AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SeekPenaltyDescriptor
    {
        internal uint Version;
        internal uint Size;
        internal byte IncursSeekPenalty;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct StorageDeviceDescriptor
    {
        internal uint Version, Size;
        internal byte DeviceType, DeviceTypeModifier, RemovableMedia, CommandQueueing;
        internal uint VendorIdOffset, ProductIdOffset, ProductRevisionOffset, SerialNumberOffset;
        internal uint BusType, RawPropertiesLength;
        internal byte RawDeviceProperties;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceNumber
    {
        internal uint Type, Number, Partition;
    }

    public static Task<DriveMedia> DetectAsync(string volumeRoot, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            var media = Detect(volumeRoot);
            cancellationToken.ThrowIfCancellationRequested();
            return media;
        }, cancellationToken);

    private static DriveMedia Detect(string root)
    {
        // Unknown devices share a serial lane. An empty ID cannot key a persisted preview.
        var fallback = new DriveMedia("unknown", "", DriveMedium.Hdd);
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(root)) return fallback;
        string normalized = root.Replace('/', '\\');
        if (normalized.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            normalized = @"\\" + normalized[8..];
        if (normalized.StartsWith(@"\\"))
        {
            var parts = normalized[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts.Take(2).Any(p => p is "." or ".." or "?" || string.IsNullOrWhiteSpace(p)))
                return fallback;
            return fallback with { VolumeId = $@"unc:\\{parts[0]}\{parts[1]}".ToUpperInvariant() };
        }
        var mount = root.TrimEnd('\\', '/') + "\\";
        if (GetDriveTypeW(mount) is not (2 or 3)) return fallback;
        var name = new StringBuilder(64);
        if (!GetVolumeNameForVolumeMountPointW(mount, name, (uint)name.Capacity)) return fallback;
        string volume = name.ToString().TrimEnd('\\');
        fallback = fallback with { VolumeId = volume };
        using var handle = CreateFileW(volume, 0, FileShare.ReadWrite, 0, FileMode.Open, 0, 0);
        if (handle.IsInvalid || !GetDeviceNumber(handle, IoctlStorageGetDeviceNumber, 0, 0, out var device, 12, out var size, 0)
            || size != 12 || device.Type != 7 || device.Number == uint.MaxValue) return fallback;

        // The descriptor has a variable-length tail. Never trust a partial descriptor.
        var buffer = new byte[4096];
        var query = new StoragePropertyQuery { PropertyId = StorageDeviceProperty, QueryType = PropertyStandardQuery };
        if (!QueryDevice(handle, IoctlStorageQueryProperty, in query, 12, buffer, (uint)buffer.Length,
                out uint descriptorBytes, 0) || descriptorBytes > buffer.Length) return fallback;
        var descriptor = MemoryMarshal.Read<StorageDeviceDescriptor>(buffer);
        query.PropertyId = StorageDeviceSeekPenaltyProperty;
        if (!QueryStorage(handle, IoctlStorageQueryProperty, in query, 12, out var result, 12, out var returned, 0))
            return fallback;
        return Resolve(volume, device.Number, descriptor, descriptorBytes, result, returned);
    }

    internal static DriveMedia Resolve(string volume, uint number, StorageDeviceDescriptor device, uint deviceBytes,
        SeekPenaltyDescriptor seek, uint seekBytes)
    {
        // Only recognized physical transports get independent lanes. Virtual (14),
        // file-backed (15), Spaces (16), unknown and future buses may alias a host.
        if (device.Version < 40 || device.Size < device.Version || device.Size > deviceBytes
            || device.BusType is not (>= 1 and <= 13 or >= 17 and <= 19)
            || seekBytes != 12 || seek.Version != 12 || seek.Size != 12 || seek.IncursSeekPenalty > 1)
            return new("unknown", volume, DriveMedium.Hdd);
        return new($"disk:{number}", volume, Classify(seek, seekBytes));
    }

    internal static DriveMedium Classify(SeekPenaltyDescriptor descriptor, uint returned) =>
        returned == 12 && descriptor.Version == 12 && descriptor.Size == 12 && descriptor.IncursSeekPenalty == 0
            ? DriveMedium.Ssd : DriveMedium.Hdd;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetDriveTypeW(string root);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder name, uint capacity);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        FileMode disposition, uint flags, nint template);

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl")]
    private static extern bool GetDeviceNumber(SafeFileHandle handle, uint code, nint input, uint inputSize,
        out DeviceNumber output, uint outputSize, out uint returned, nint overlapped);

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl")]
    private static extern bool QueryDevice(SafeFileHandle handle, uint code, in StoragePropertyQuery input,
        uint inputSize, [Out] byte[] output, uint outputSize, out uint returned, nint overlapped);

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl")]
    private static extern bool QueryStorage(SafeFileHandle handle, uint code, in StoragePropertyQuery input,
        uint inputSize, out SeekPenaltyDescriptor output, uint outputSize, out uint returned, nint overlapped);
}
