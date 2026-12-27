using System.Runtime.InteropServices;

namespace PurgeWin.Services;

public static class PathExpander
{
    private const uint IO_REPARSE_TAG_SURROGATE_BIT = 0x20000000u;
    private const uint IO_REPARSE_TAG_CLOUD_MASK = 0xFFFF0FFFu;
    private const uint IO_REPARSE_TAG_CLOUD = 0x9000001Au;
    private const uint IO_REPARSE_TAG_WOF = 0x80000017u;
    private const uint IO_REPARSE_TAG_DEDUP = 0x80000013u;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WIN32_FIND_DATAW
    {
        public FileAttributes dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string cAlternateFileName;
    }

    [DllImport("kernel32.dll", EntryPoint = "FindFirstFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileW(string lpFileName, out WIN32_FIND_DATAW lpFindFileData);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FindClose(IntPtr hFindFile);

    public static IEnumerable<string> Expand(string template) =>
        Expand(template, (root, pattern) => Directory.EnumerateDirectories(root, pattern,
            new EnumerationOptions { IgnoreInaccessible = false }));

    internal static IEnumerable<string> Expand(string template, Func<string, string, IEnumerable<string>> open)
    {
        var expanded = Environment.ExpandEnvironmentVariables(template);
        if (expanded.Contains('%')) yield break; // unknown variable: never guess
        var parts = expanded.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) yield break;
        IEnumerable<string> roots = [parts[0] + "\\"];
        foreach (var part in parts.Skip(1))
            roots = roots.SelectMany(root => ExpandPart(root, part, open));
        foreach (var root in roots) yield return Path.GetFullPath(root);
    }

    private static IEnumerable<string> ExpandPart(string root, string part, Func<string, string, IEnumerable<string>> open)
    {
        if (part.Contains('*'))
        {
            // A wildcard match becomes a cleanup root. Commit a sibling set only after EOF.
            var matches = new List<string>();
            bool failed = false;
            foreach (var dir in Stream(() => open(root, part), onError: _ => failed = true))
                if (!IsReparsePoint(dir)) matches.Add(dir);
            if (!failed)
                foreach (var match in matches) yield return match;
        }
        else
        {
            var candidate = Path.Combine(root, part);
            if (Directory.Exists(candidate) && !IsReparsePoint(candidate)) yield return candidate;
        }
    }

    /// <summary>Returns true if the reparse tag represents an in-place OS filter
    /// (OneDrive / Cloud Files, WOF compression, or Data Deduplication) rather than
    /// a link or mount point (symlink, junction, volume mount, AppExecLink).</summary>
    public static bool IsBenignReparseTag(uint tag) =>
        (tag & IO_REPARSE_TAG_SURROGATE_BIT) == 0 && (
            (tag & IO_REPARSE_TAG_CLOUD_MASK) == IO_REPARSE_TAG_CLOUD ||
            tag == IO_REPARSE_TAG_WOF ||
            tag == IO_REPARSE_TAG_DEDUP);

    public static bool IsReparseLink(FileSystemInfo info) =>
        (info.Attributes & FileAttributes.ReparsePoint) != 0 && IsReparsePoint(info.FullName);

    public static bool IsReparsePoint(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) == 0) return false;
            var trimmed = path.TrimEnd('\\', '/');
            if (string.IsNullOrEmpty(trimmed) || trimmed.EndsWith(':')) return false;
            var handle = FindFirstFileW(trimmed, out var data);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return true;
            try { return !IsBenignReparseTag(data.dwReserved0); }
            finally { FindClose(handle); }
        }
        catch { return true; } // unreadable counts as unsafe
    }

    /// <summary>Reject paths whose ancestor passes through a junction or
    /// symlink, even if the final file itself is not a reparse point.</summary>
    public static bool HasReparsePointAncestor(string path)
    {
        var normalized = PathScope.Normalize(path);
        if (normalized is null) return true;
        for (var ancestor = Path.GetDirectoryName(normalized); !string.IsNullOrEmpty(ancestor);
             ancestor = Path.GetDirectoryName(ancestor))
        {
            if (ancestor.Equals(Path.GetPathRoot(ancestor), StringComparison.OrdinalIgnoreCase)) break;
            if (IsReparsePoint(ancestor)) return true;
        }
        return false;
    }

    // Also linked by the standalone cleanup and performance test projects.
    internal static IEnumerable<T> Stream<T>(Func<IEnumerable<T>> open, CancellationToken token = default,
        Action<Exception>? onError = null)
    {
        token.ThrowIfCancellationRequested();
        IEnumerator<T> iterator;
        try { iterator = open().GetEnumerator(); }
        catch (Exception ex) when (IsEnumerationError(ex))
        {
            token.ThrowIfCancellationRequested();
            onError?.Invoke(ex);
            yield break;
        }

        using (iterator)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                T item;
                try
                {
                    bool more = iterator.MoveNext();
                    token.ThrowIfCancellationRequested();
                    if (!more) yield break;
                    item = iterator.Current;
                }
                catch (Exception ex) when (IsEnumerationError(ex))
                {
                    token.ThrowIfCancellationRequested();
                    onError?.Invoke(ex);
                    yield break;
                }
                yield return item;
            }
        }
    }

    private static bool IsEnumerationError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or System.Security.SecurityException;
}
