using Microsoft.Win32.SafeHandles;

namespace PurgeWin.Services;

/// <summary>Keep every directory open without delete sharing until publication and cleanup finish.</summary>
internal sealed class UpdateDirectory : IDisposable
{
    private const uint FileCreate = 2;
    private const uint FileOpenIf = 3;
    private const uint FileDeleteOnClose = 0x1000;
    private const uint GenericWrite = 0x40000000;
    private readonly List<SafeFileHandle> _chain = [];

    private UpdateDirectory() { }

    internal static UpdateDirectory OpenOrCreate(string root) => Walk(root, create: true)!;

    internal static UpdateDirectory? OpenIfExists(string root) => Walk(root, create: false);

    internal static bool IsSafeOrMissing(string root)
    {
        try
        {
            using var existing = Walk(root, create: false);
            return true;
        }
        catch { return false; }
    }

    private static UpdateDirectory? Walk(string root, bool create)
    {
        var directory = new UpdateDirectory();
        try
        {
            string drive = root[..3];
            string volume = NtfsTree.GetVolumeGuid(drive) ?? throw new UpdateException(UpdateError.Integrity);
            directory.OpenDirectory(@"\??\" + volume[4..], NtfsNative.FILE_OPEN);
            foreach (string segment in root[3..].Split('\\'))
            {
                if (!NtfsTree.IsSingleSegment(segment)) throw new UpdateException(UpdateError.Integrity);
                if (!directory.OpenDirectory(segment, create ? FileOpenIf : NtfsNative.FILE_OPEN))
                {
                    // Only an absent single child of a verified directory counts as missing.
                    directory.Dispose();
                    return null;
                }
            }
            if (!volume.Equals(NtfsTree.GetVolumeGuid(drive), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(volume + root[3..], NtfsTree.GetFinalVolumeGuid(directory._chain[^1]),
                    StringComparison.OrdinalIgnoreCase))
                throw new UpdateException(UpdateError.Integrity);
            return directory;
        }
        catch
        {
            directory.Dispose();
            throw;
        }
    }

    private bool OpenDirectory(string name, uint disposition)
    {
        bool root = _chain.Count == 0;
        int status = NtfsNative.CreateFileRelative(root ? IntPtr.Zero : _chain[^1].DangerousGetHandle(),
            name, NtfsNative.FILE_TRAVERSE | NtfsNative.FILE_READ_ATTRIBUTES | NtfsNative.SYNCHRONIZE,
            NtfsNative.DirectoryShare, disposition, NtfsNative.FILE_DIRECTORY_FILE |
            NtfsNative.FILE_OPEN_REPARSE_POINT | NtfsNative.FILE_SYNCHRONOUS_IO_NONALERT,
            caseInsensitive: true, out var raw, out _);
        if (!root && disposition == NtfsNative.FILE_OPEN && status == NtfsNative.STATUS_OBJECT_NAME_NOT_FOUND)
            return false;
        if (status < 0) throw new UpdateException(UpdateError.Integrity);
        var handle = new SafeFileHandle(raw, ownsHandle: true);
        _chain.Add(handle);
        if (!NtfsTree.TryQueryBasic(handle, out var basic, out _) ||
            (basic.Attributes & NtfsNative.FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            throw new UpdateException(UpdateError.Integrity);
        return true;
    }

    internal SafeFileHandle CreateFile(string name, bool lease)
    {
        if (!NtfsTree.IsSingleSegment(name)) throw new UpdateException(UpdateError.Integrity);
        uint access = GenericWrite | NtfsNative.FILE_READ_ATTRIBUTES;
        uint options = NtfsNative.FILE_OPEN_REPARSE_POINT | NtfsNative.FILE_NON_DIRECTORY_FILE;
        if (lease)
        {
            access |= NtfsNative.DELETE;
            options |= FileDeleteOnClose;
        }
        // FILE_CREATE never follows, opens or truncates a pre-existing leaf.
        int status = NtfsNative.CreateFileRelative(_chain[^1].DangerousGetHandle(), name, access,
            shareAccess: 0, FileCreate, options, caseInsensitive: true, out var raw, out _);
        if (status < 0) throw new IOException($"Creating update file failed (NTSTATUS 0x{status:X8}).");
        return new SafeFileHandle(raw, ownsHandle: true);
    }

    /// <summary>
    /// Opens an existing leaf relative to the pinned directory without ever
    /// following a reparse point. The exclusive handle blocks replacement
    /// until the caller finishes verification and any handle-based rename.
    /// </summary>
    internal SafeFileHandle OpenExistingFile(string name, bool forRename = false)
    {
        if (!NtfsTree.IsSingleSegment(name)) throw new UpdateException(UpdateError.Integrity);
        uint access = NtfsNative.FILE_READ_DATA | NtfsNative.FILE_READ_ATTRIBUTES | NtfsNative.SYNCHRONIZE |
            (forRename ? NtfsNative.DELETE : 0u);
        const uint options = NtfsNative.FILE_OPEN_REPARSE_POINT | NtfsNative.FILE_NON_DIRECTORY_FILE |
            NtfsNative.FILE_SYNCHRONOUS_IO_NONALERT;
        int status = NtfsNative.CreateFileRelative(_chain[^1].DangerousGetHandle(), name, access,
            shareAccess: 0, NtfsNative.FILE_OPEN, options, caseInsensitive: true, out var raw, out _);
        if (status < 0) throw new UpdateException(UpdateError.Integrity);
        return new SafeFileHandle(raw, ownsHandle: true);
    }

    /// <summary>
    /// Renames the exact verified file handle into this pinned directory.
    /// The target path comes from the pinned directory handle itself, so no
    /// drive-letter or ancestor path race can redirect the rename.
    /// </summary>
    internal void RenameFile(SafeFileHandle handle, string newName)
    {
        if (!NtfsTree.IsSingleSegment(newName)) throw new UpdateException(UpdateError.Integrity);
        string directory = NtfsTree.GetFinalVolumeGuid(_chain[^1]) ?? throw new UpdateException(UpdateError.Integrity);
        string target = directory.TrimEnd('\\') + "\\" + newName;
        if (!NtfsTree.TryRenameFile(handle, target, replaceIfExists: true, out _))
            throw new UpdateException(UpdateError.Integrity);
    }

    public void Dispose()
    {
        for (int i = _chain.Count - 1; i >= 0; i--) _chain[i].Dispose();
        _chain.Clear();
    }
}
