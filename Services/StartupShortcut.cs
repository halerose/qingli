using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace PurgeWin.Services;

internal static class StartupShortcut
{
    private const int MaxShellPath = 260;
    private const int ReadOnly = 0; // STGM_READ
    private const uint RawPath = 4; // SLGP_RAWPATH

    public static string? GetTargetPath(string path)
    {
        if (!Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase)
            || StartupScanPath.GetLocalPath(path) is not { } localPath)
            return null;

        ShellLink? link = null;
        try
        {
            link = new ShellLink();
            ((IPersistFile)link).Load(localPath, ReadOnly);
            var buffer = new StringBuilder(MaxShellPath);

            // Read the stored path without asking the shell to locate a moved target.
            if (((IShellLink)link).GetPath(buffer, buffer.Capacity, IntPtr.Zero, RawPath) != 0)
                return null;

            var target = Environment.ExpandEnvironmentVariables(buffer.ToString());
            return Path.IsPathFullyQualified(target) ? target : null;
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException
                                   or ArgumentException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (link is not null) Marshal.ReleaseComObject(link);
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        [PreserveSig]
        int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int capacity,
            IntPtr findData, uint flags);
    }
}
