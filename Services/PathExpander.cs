using System.Runtime.InteropServices;

namespace PurgeWin.Services;

internal enum ReparseLinkKind
{
    Normal,
    Link,
    QueryFailed,
}

public static class PathExpander
{
#if SCAN_CORE_TEST
    internal static Func<string, bool>? FailReparseTagQuery { get; set; }
#endif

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

#if PURGE_CONSOLE_TEST
    internal static Action<string>? TestBeforeExpansion { get; set; }
#endif
    // Filter the literal prefix before probing or enumerating a wildcard on another drive.
    public static IEnumerable<string> ExpandInScope(string template, PathScope scope)
    {
        var expanded = Environment.ExpandEnvironmentVariables(template);
        var wildcard = expanded.IndexOfAny(['*', '?']);
        var prefix = wildcard < 0 ? expanded : Path.GetDirectoryName(expanded[..wildcard]);
        if (prefix is null || !scope.Roots.Any(root => PathScope.IsWithin(prefix, root)
            || PathScope.IsWithin(root, prefix))) return [];
#if PURGE_CONSOLE_TEST
        TestBeforeExpansion?.Invoke(prefix);
#endif
        return Expand(template);
    }

    public static IEnumerable<string> Expand(string template) =>
        Expand(template, (root, pattern) => Directory.EnumerateDirectories(root, pattern,
            new EnumerationOptions { IgnoreInaccessible = false }));

    internal static IEnumerable<string> Expand(string template, Func<string, string, IEnumerable<string>> open)
    {
        var expanded = Environment.ExpandEnvironmentVariables(template);
        if (expanded.Contains('%')) yield break; // unknown variable: never guess
        var parts = expanded.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) yield break;
        // A later parent can fail after an earlier one matched. Publish only the whole template.
        var roots = new List<string> { parts[0] + "\\" };
        foreach (var part in parts.Skip(1))
        {
            var next = new List<string>();
            foreach (var root in roots)
            {
                if (part.Contains('*'))
                {
                    bool failed = false;
                    foreach (var dir in Stream(() => open(root, part), onError: _ => failed = true))
                    {
                        var kind = ClassifyReparsePoint(dir);
                        if (kind == ReparseLinkKind.QueryFailed)
                        {
                            failed = true;
                            break;
                        }
                        if (kind == ReparseLinkKind.Normal) next.Add(dir);
                    }
                    if (failed) yield break;
                }
                else
                {
                    var candidate = Path.Combine(root, part);
                    if (!Directory.Exists(candidate)) continue;
                    var kind = ClassifyReparsePoint(candidate);
                    if (kind == ReparseLinkKind.QueryFailed) yield break;
                    if (kind == ReparseLinkKind.Normal) next.Add(candidate);
                }
            }
            if (next.Count == 0) yield break;
            roots = next;
        }
        foreach (var root in roots) yield return Path.GetFullPath(root);
    }

    /// <summary>Returns true if the reparse tag represents an in-place OS filter
    /// (OneDrive / Cloud Files, WOF compression, or Data Deduplication) rather than
    /// a link or mount point (symlink, junction, volume mount, AppExecLink).</summary>
    public static bool IsBenignReparseTag(uint tag) =>
        (tag & IO_REPARSE_TAG_SURROGATE_BIT) == 0 && (
            (tag & IO_REPARSE_TAG_CLOUD_MASK) == IO_REPARSE_TAG_CLOUD ||
            tag == IO_REPARSE_TAG_WOF ||
            tag == IO_REPARSE_TAG_DEDUP);

    internal static ReparseLinkKind ClassifyReparseLink(FileSystemInfo info)
    {
        try
        {
            if ((info.Attributes & FileAttributes.ReparsePoint) == 0) return ReparseLinkKind.Normal;
            return ClassifyReparsePoint(info.FullName);
        }
        catch { return ReparseLinkKind.QueryFailed; }
    }

    internal static ReparseLinkKind ClassifyReparsePoint(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) == 0) return ReparseLinkKind.Normal;
            var trimmed = path.TrimEnd('\\', '/');
            if (string.IsNullOrEmpty(trimmed) || trimmed.EndsWith(':')) return ReparseLinkKind.Normal;
#if SCAN_CORE_TEST
            if (FailReparseTagQuery?.Invoke(trimmed) == true) return ReparseLinkKind.QueryFailed;
#endif
            var handle = FindFirstFileW(trimmed, out var data);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return ReparseLinkKind.QueryFailed;
            try { return IsBenignReparseTag(data.dwReserved0) ? ReparseLinkKind.Normal : ReparseLinkKind.Link; }
            finally { FindClose(handle); }
        }
        catch { return ReparseLinkKind.QueryFailed; }
    }

    public static bool IsReparseLink(FileSystemInfo info) =>
        ClassifyReparseLink(info) != ReparseLinkKind.Normal;

    public static bool IsReparsePoint(string path) =>
        ClassifyReparsePoint(path) != ReparseLinkKind.Normal;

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
