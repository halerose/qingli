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

    [StructLayout(LayoutKind.Sequential)]
    private struct CreateFile2Parameters
    {
        public uint Size, Attributes, Flags, SecurityQos;
        public IntPtr SecurityAttributes, Template;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile2(string name, uint access, uint share, uint creation,
        ref CreateFile2Parameters parameters);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

    // Do not break another program's oplock or recall remote file content.
    // Close immediately, without reading or changing the file. Only explicit
    // sharing/lock errors are evidence; all other errors leave Shell unchanged.
    internal static int? DeleteSharingConflict(string path)
    {
        var parameters = new CreateFile2Parameters
        {
            Size = (uint)Marshal.SizeOf<CreateFile2Parameters>(),
            Flags = 0x00040000 | 0x00100000 | 0x00200000, // requiring oplock, no recall, open reparse point
        };
        using var handle = CreateFile2(path, 0x00010000, 7, 3, ref parameters);
        if (!handle.IsInvalid) return null;
        int error = Marshal.GetLastWin32Error();
        return error is 0x20 or 0x21 ? error : null;
    }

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
