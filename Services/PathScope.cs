namespace PurgeWin.Services;

/// Immutable disk/exclusion boundaries captured by each scan and cleanup.
public sealed class PathScope
{
    public IReadOnlyList<string> Roots { get; }
    public IReadOnlyList<string> Excluded { get; }

    public PathScope(IEnumerable<string> roots, IEnumerable<string>? excluded = null)
    {
        Roots = roots.Select(Normalize).Where(p => p != null).Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Excluded = (excluded ?? []).Select(Normalize).Where(p => p != null).Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // Windows GetFullPath can expand short names by querying the filesystem.
    // Untrusted scan inputs must pass this purely lexical check before any probe.
    internal static string? LexicalLocalPath(string? path, string? relativeTo = null)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOfAny(['~', '\0', '\r', '\n']) >= 0) return null;
        var value = path.Replace('/', '\\');
        if (!value.StartsWith('\\') && !value.Contains(':') && relativeTo is not null)
            value = relativeTo.TrimEnd('\\') + "\\" + value;
        if (value.Length < 3 || !char.IsAsciiLetter(value[0]) || value[1] != ':' || value[2] != '\\'
            || value.AsSpan(3).Contains(':')) return null;
        var parts = new List<string>();
        foreach (var part in value[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count - 1);
                continue;
            }
            if (part.EndsWith(' ') || part.EndsWith('.') || part.IndexOfAny(['*', '?', '"', '<', '>', '|']) >= 0)
                return null;
            parts.Add(part);
        }
        return value[..3] + string.Join('\\', parts);
    }

    internal bool AllowsLexical(string full)
    {
        bool Under(string root) => full.Equals(root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(root.EndsWith('\\') ? root : root + "\\", StringComparison.OrdinalIgnoreCase);
        return Roots.Any(Under) && !Excluded.Any(Under);
    }

#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
    internal static Action<string>? TestBeforeFullPath { get; set; }
#endif
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
        TestBeforeFullPath?.Invoke(path);
#endif
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    public static bool IsWithin(string? path, string? parent)
    {
        string? full = Normalize(path), root = Normalize(parent);
        return full != null && root != null && (full.Equals(root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase));
    }

    public bool Contains(string? path) => Roots.Any(root => IsWithin(path, root));
    public bool Allows(string? path) => Contains(path) && !Excluded.Any(root => IsWithin(path, root));
    public bool CanDelete(string? path) => Allows(path) && !Excluded.Any(child => IsWithin(child, path));

    public static IReadOnlyList<string> AvailableRoots()
    {
        var roots = new List<string>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try { if (drive.IsReady && drive.DriveType is DriveType.Fixed or DriveType.Removable) roots.Add(drive.RootDirectory.FullName); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return roots;
    }
}
