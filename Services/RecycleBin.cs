using System.Runtime.InteropServices;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

/// Moves files to the Recycle Bin through the shell, never deleting for good.
/// Supports x64, ARM64 (natural packing) and x86 (1-byte packing per shellapi.h).
public static partial class RecycleBin
{
    public sealed record MoveResult(int ErrorCode, bool Aborted, bool SourceRemains)
    {
        public bool Success => ErrorCode == 0 && !Aborted && !SourceRemains;
    }

    internal static MoveResult ClassifyMove(int errorCode, bool aborted, bool sourceRemains) =>
        new(errorCode, aborted, sourceRemains);
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT64
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    private struct SHFILEOPSTRUCT32
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SHQUERYRBINFO64
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct SHQUERYRBINFO32
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation64(ref SHFILEOPSTRUCT64 op);

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation32(ref SHFILEOPSTRUCT32 op);

    [DllImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin64(string? rootPath, ref SHQUERYRBINFO64 info);

    [DllImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin32(string? rootPath, ref SHQUERYRBINFO32 info);

    /// Returns null on success, or a short reason.
    public static string? MoveToRecycleBin(string path) => DescribeMove(MoveToRecycleBinDetailed(path));

    public static MoveResult MoveToRecycleBinDetailed(string path)
    {
        const ushort flags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOF_NOERRORUI | FOF_SILENT;
        int result;
        bool aborted;
        if (IntPtr.Size == 8)
        {
            var op = new SHFILEOPSTRUCT64 { wFunc = FO_DELETE, pFrom = path + "\0\0", fFlags = flags };
            result = SHFileOperation64(ref op);
            aborted = op.fAnyOperationsAborted;
        }
        else
        {
            var op = new SHFILEOPSTRUCT32 { wFunc = FO_DELETE, pFrom = path + "\0\0", fFlags = flags };
            result = SHFileOperation32(ref op);
            aborted = op.fAnyOperationsAborted;
        }

        return ClassifyMove(result, aborted, File.Exists(path) || Directory.Exists(path));
    }

    public static string? DescribeMove(MoveResult move)
    {
        if (move.Aborted) return Loc.T("Annulé : l'élément ne pouvait pas aller dans la Corbeille",
            "Canceled: the item could not be moved to the Recycle Bin");
        // Do not claim success just because the original path disappeared:
        // Windows may have completed only part of a failing shell operation.
        if (move.ErrorCode != 0) return Loc.T("Impossible de déplacer vers la Corbeille",
            "Could not move to the Recycle Bin", "无法移入回收站");
        if (move.SourceRemains)
        {
            return Loc.T("L'élément reste présent ; déplacement peut-être partiel",
                "The item remains; it may have been partially moved",
                "目标仍然存在，可能只移入了一部分");
        }
        return null;
    }

    /// Bytes already in the Recycle Bin across all drives (sidebar summary).
    public static long Size(string? rootPath = null) => Query(rootPath)?.Bytes ?? 0;

    internal static (long Bytes, long Count)? Query(string? rootPath) => Query(rootPath, out _);

    internal static (long Bytes, long Count)? Query(string? rootPath, out int hresult)
    {
        if (IntPtr.Size == 8)
        {
            var info = new SHQUERYRBINFO64 { cbSize = Marshal.SizeOf<SHQUERYRBINFO64>() };
            hresult = SHQueryRecycleBin64(rootPath, ref info);
            return hresult == 0 ? (info.i64Size, info.i64NumItems) : null;
        }
        var small = new SHQUERYRBINFO32 { cbSize = Marshal.SizeOf<SHQUERYRBINFO32>() };
        hresult = SHQueryRecycleBin32(rootPath, ref small);
        return hresult == 0 ? (small.i64Size, small.i64NumItems) : null;
    }

    public static long Count(string rootPath) => CountKnown(rootPath) ?? 0;

    internal static long? CountKnown(string rootPath) => Query(rootPath)?.Count;

    internal sealed record Summary(long KnownBytes, long KnownCount, IReadOnlyList<string> UnknownRoots)
    {
        public long Bytes => KnownBytes;
        public long Count => KnownCount;
        public bool IsComplete => UnknownRoots.Count == 0;
        public bool IsEmpty => IsComplete && KnownCount == 0 && KnownBytes == 0;
    }

    internal static Summary Summarize(IEnumerable<string> roots, Func<string, (long Bytes, long Count)?> query)
    {
        long bytes = 0, count = 0;
        var unknown = new List<string>();
        foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (query(root) is { Bytes: >= 0, Count: >= 0 } item)
                {
                    (bytes, count) = (checked(bytes + item.Bytes), checked(count + item.Count));
                    continue;
                }
            }
            catch (Exception) { /* Keep known totals and mark this root unknown. */ }
            unknown.Add(root);
        }
        return new(bytes, count, unknown);
    }
}
