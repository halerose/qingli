namespace PurgeWin.Services;

internal static class StartupScanPath
{
    internal static string? GetLocalPath(string? path, Func<string, DriveType>? getDriveType = null,
        Func<string, bool>? isReparsePoint = null)
    {
        if (PathScope.LexicalLocalPath(path) is not { } fullPath
            || Path.GetPathRoot(fullPath) is not { Length: 3 } root
            || !char.IsAsciiLetter(root[0]) || root[1] != ':' || root[2] != Path.DirectorySeparatorChar)
            return null;

        var driveType = (getDriveType ?? ReadDriveType)(root);
        if (driveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram))
            return null;

        // Check parents before probing any child that a link could redirect.
        var isRedirected = isReparsePoint ?? PathExpander.IsReparsePoint;
        var current = root;
        foreach (var component in fullPath[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            if (isRedirected(current)) return null;
        }
        return fullPath;
    }

    private static DriveType ReadDriveType(string root) => new DriveInfo(root).DriveType;
}
