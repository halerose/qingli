using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using PurgeWin.Services;

internal static class StartupShortcutTests
{
    public static void Run(Action<string, bool> check)
    {
        var folder = Directory.CreateTempSubdirectory("Purge-startup-shortcut-");
        try
        {
            var targetPath = Path.Combine(folder.FullName, "示例 App.exe");
            File.WriteAllText(targetPath, "fixture");
            var shortcutPath = Path.Combine(folder.FullName, "Startup App.LNK");
            CreateShortcut(shortcutPath, targetPath);

            check("Startup shortcut displays the program path without arguments",
                StringComparer.OrdinalIgnoreCase.Equals(StartupShortcut.GetTargetPath(shortcutPath), targetPath));
            check("Regular startup files need no shortcut lookup", StartupShortcut.GetTargetPath(targetPath) is null);

            File.Delete(targetPath);
            check("Startup shortcut can still show the stored path of a missing program",
                StringComparer.OrdinalIgnoreCase.Equals(StartupShortcut.GetTargetPath(shortcutPath), targetPath));

            File.WriteAllText(shortcutPath, "invalid shortcut");
            check("Unreadable startup shortcuts have no target path", StartupShortcut.GetTargetPath(shortcutPath) is null);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void CreateShortcut(string shortcutPath, string targetPath)
    {
        var link = new ShellLink();
        try
        {
            var writer = (IShellLinkWriter)link;
            writer.SetPath(targetPath);
            writer.SetArguments("--fixture");
            ((IPersistFile)link).Save(shortcutPath, true);
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkWriter
    {
        // Preserve the positions of SetArguments and SetPath in the Windows SDK's IShellLinkW vtable.
        void _VtblGap1_8();
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void _VtblGap2_8();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}
