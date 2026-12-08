using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PurgeWin.Services;

// A path alone is not an identity: it can name a different file after inventory.
internal readonly record struct CleanTargetIdentity(uint Volume, uint IndexHigh, uint IndexLow, int CreationHigh, int CreationLow)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, AccessTime, WriteTime;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

    internal static CleanTargetIdentity? Read(string path)
    {
        // No content access or cloud hydration; support directories and inspect the link itself.
        using var handle = CreateFileW(path, 0, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)
            || (info.IndexHigh == 0 && info.IndexLow == 0)) return null;
        return new(info.Volume, info.IndexHigh, info.IndexLow,
            info.CreationTime.dwHighDateTime, info.CreationTime.dwLowDateTime);
    }
}
