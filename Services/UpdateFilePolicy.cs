using System.Text.RegularExpressions;

namespace PurgeWin.Services;

/// <summary>
/// Shared ownership and location policy for update installer fragments.
/// Only exact updater temporary names inside a validated local directory
/// with no reparse point in its path may be considered for cleanup.
/// </summary>
internal static class UpdateFilePolicy
{
    private static readonly Regex PartialNamePattern = new(
        @"^Purge-[0-9]+(?:\.[0-9]+){2,3}-win-(?:x64|x86|arm64)-Setup\.exe\.partial-[0-9a-fA-F]{32}\z",
        RegexOptions.CultureInvariant);

    internal static bool IsPartialUpdateFile(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return false;
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal)) return false;
        return PartialNamePattern.IsMatch(fileName);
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
    /// nor any existing ancestor is a reparse point or junction.
    /// </summary>
    internal static bool TryValidateUpdatesFolder(string? folder, out string root, out bool reparsePoint)
    {
        reparsePoint = false;
        if (!TryNormalizeUpdatesFolder(folder, out root)) return false;
        if (PathContainsReparsePoint(root))
        {
            reparsePoint = true;
            return false;
        }
        return true;
    }

    internal static bool PathContainsReparsePoint(string normalizedRoot)
    {
        var chain = new List<string>();
        for (var current = normalizedRoot; !string.IsNullOrEmpty(current);)
        {
            var pathRoot = Path.GetPathRoot(current);
            if (string.Equals(current, pathRoot?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(current, pathRoot, StringComparison.OrdinalIgnoreCase)) break;
            chain.Add(current);
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase)) break;
            current = parent;
        }
        chain.Reverse();
        foreach (var part in chain)
        {
            if (!Directory.Exists(part)) break;
            try
            {
                var attributes = File.GetAttributes(part);
                if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                    (attributes & FileAttributes.Directory) == 0) return true;
            }
            catch
            {
                return true;
            }
        }
        return false;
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
}
