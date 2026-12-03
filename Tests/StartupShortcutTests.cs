using System.Runtime.InteropServices;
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
            var fixturePath = Path.Combine(folder.FullName, "fixture.lnk");
            CreateShortcut(fixturePath, targetPath);

            // Exercise an uppercase extension independently of the shortcut writer.
            var shortcutPath = Path.Combine(folder.FullName, "Startup App.LNK");
            File.Move(fixturePath, shortcutPath);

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
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        try
        {
            var shortcut = ((dynamic)shell).CreateShortcut(shortcutPath);
            try
            {
                shortcut.TargetPath = targetPath;
                shortcut.Arguments = "--fixture";
                shortcut.Save();
            }
            finally { Marshal.FinalReleaseComObject(shortcut); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }
}
