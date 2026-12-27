using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PurgeWin.Services;

public enum NtfsPathError
{
    None,
    Empty,
    RelativePath,
    UncOrDevicePath,
    AlternateDataStream,
    InvalidSegment,
    TraversalSegment,
    ReservedDeviceName,
    ProtectedLocation,
    SystemLocation,
    InsideApplication,
    DriveUnavailable,
    NotFixedDrive,
    NotNtfs,
    VolumeGuidUnavailable,
    VolumeChanged,
    NotFound,
    NotDirectory,
    ReparsePoint,
    Offline,
    DeletePending,
    AmbiguousName,
    SharingViolation,
    LockViolation,
    AccessDenied,
    AttributeFailure,
    IdentityMismatch,
    NativeError,
    Cancelled,
}

public sealed record NtfsPathValidation(
    bool Success,
    NtfsPathError Error,
    string Detail,
    string? NormalizedPath = null,
    string? DriveRoot = null,
    string? VolumeGuid = null);

public readonly record struct NtfsFileId(ulong Low, ulong High);

public readonly record struct NtfsFileIdentity(ulong VolumeSerialNumber, NtfsFileId FileId);

public readonly record struct NtfsEntry(
    string Name,
    bool IsDirectory,
    NtfsFileIdentity Identity,
    long CreationTimeUtcTicks,
    long LastWriteTimeUtcTicks,
    long Length,
    uint Attributes,
    uint ReparsePointTag);

internal readonly record struct NtfsBasicInfo(long CreationTimeUtcTicks, long LastWriteTimeUtcTicks, uint Attributes);

internal readonly record struct NtfsStandardInfo(long EndOfFile, uint NumberOfLinks, bool DeletePending, bool Directory);

public sealed class NtfsDirectoryHandle : IDisposable
{
    private readonly SafeFileHandle _handle;

    internal NtfsDirectoryHandle(
        SafeFileHandle handle, string name, NtfsFileIdentity identity, long creationTimeUtcTicks, uint attributes)
    {
        _handle = handle;
        Name = name;
        Identity = identity;
        CreationTimeUtcTicks = creationTimeUtcTicks;
        Attributes = attributes;
    }

    internal SafeFileHandle Handle => _handle;
    public string Name { get; }
    public NtfsFileIdentity Identity { get; }
    public long CreationTimeUtcTicks { get; }
    public uint Attributes { get; }

    public void Dispose() => _handle.Dispose();
}

public sealed class NtfsOpenResult
{
    private NtfsOpenResult(NtfsTree? tree, NtfsPathError error, string detail, int? nativeError, bool nativeErrorIsNtStatus)
    {
        Tree = tree;
        Error = error;
        Detail = detail;
        NativeError = nativeError;
        NativeErrorIsNtStatus = nativeErrorIsNtStatus;
    }

    public bool Success => Tree is not null;
    public NtfsTree? Tree { get; }
    public NtfsPathError Error { get; }
    public string Detail { get; }
    public int? NativeError { get; }
    public bool NativeErrorIsNtStatus { get; }

    internal static NtfsOpenResult Ok(NtfsTree tree) => new(tree, NtfsPathError.None, "", null, false);

    internal static NtfsOpenResult Fail(
        NtfsPathError error, string detail, int? nativeError = null, bool nativeErrorIsNtStatus = false) =>
        new(null, error, detail, nativeError, nativeErrorIsNtStatus);
}

public sealed class NtfsEnumerationResult
{
    private NtfsEnumerationResult(
        bool success, bool cancelled, bool limitExceeded, IReadOnlyList<NtfsEntry> entries, int? win32Error, string detail)
    {
        Success = success;
        Cancelled = cancelled;
        LimitExceeded = limitExceeded;
        Entries = entries;
        Win32Error = win32Error;
        Detail = detail;
    }

    public bool Success { get; }
    public bool Cancelled { get; }
    public bool LimitExceeded { get; }
    public IReadOnlyList<NtfsEntry> Entries { get; }
    public int? Win32Error { get; }
    public string Detail { get; }

    internal static NtfsEnumerationResult Ok(List<NtfsEntry> entries) => new(true, false, false, entries, null, "");

    internal static NtfsEnumerationResult CancelledResult(List<NtfsEntry> entries) =>
        new(false, true, false, entries, null, "cancelled");

    internal static NtfsEnumerationResult Limit(List<NtfsEntry> entries) =>
        new(false, false, true, entries, null, "entry limit exceeded");

    internal static NtfsEnumerationResult Fail(int error, string detail) =>
        new(false, false, false, [], error, detail);
}

internal sealed class NtfsOpenAttempt
{
    public NtfsOpenAttempt(int ntStatus, SafeFileHandle? handle)
    {
        NtStatus = ntStatus;
        Handle = handle;
    }

    public int NtStatus { get; }
    public SafeFileHandle? Handle { get; }
    public bool Success => NtStatus >= 0 && Handle is not null;
}

/// Handle-based NTFS traversal. Every path component is opened relative to
/// its parent directory handle with NtCreateFile and FILE_OPEN_REPARSE_POINT,
/// so a link or mount point is never followed and no absolute path is rebuilt
/// after the volume root is verified by GUID.
public sealed class NtfsTree : IDisposable
{
    private readonly List<NtfsDirectoryHandle> _chain;
    private bool _disposed;

    private NtfsTree(string targetPath, string volumeGuid, ulong volumeSerialNumber, List<NtfsDirectoryHandle> chain)
    {
        TargetPath = targetPath;
        VolumeGuid = volumeGuid;
        VolumeSerialNumber = volumeSerialNumber;
        _chain = chain;
        Target = chain[^1];
    }

    public string TargetPath { get; }
    public string VolumeGuid { get; }
    public ulong VolumeSerialNumber { get; }
    public NtfsDirectoryHandle Target { get; }
    public NtfsFileIdentity TargetIdentity => Target.Identity;
    public long TargetCreationTimeUtcTicks => Target.CreationTimeUtcTicks;
    internal IReadOnlyList<NtfsDirectoryHandle> Chain => _chain;

    public static NtfsPathValidation ValidatePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Fail(NtfsPathError.Empty, "path is empty");
        if (path.Any(char.IsControl))
            return Fail(NtfsPathError.InvalidSegment, "path contains control characters");
        if (path[0] == '\\' || path[0] == '/')
            return Fail(NtfsPathError.UncOrDevicePath, "UNC and device paths are not accepted");
        if (path.Length == 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\')
            return Fail(NtfsPathError.InvalidSegment, "drive root is not a deletable target");
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\')
            return Fail(NtfsPathError.RelativePath, "path must be a fully qualified drive path");
        if (path.IndexOf(':', 2) >= 0)
            return Fail(NtfsPathError.AlternateDataStream, "alternate data streams are not accepted");
        if (path.Contains('/'))
            return Fail(NtfsPathError.InvalidSegment, "forward slashes are not accepted");
        if (path.EndsWith('\\'))
            return Fail(NtfsPathError.InvalidSegment, "path must not end with a directory separator");

        var driveRoot = char.ToUpperInvariant(path[0]) + ":\\";
        var segments = path[3..].Split('\\');
        foreach (var segment in segments)
        {
            if (segment.Length == 0)
                return Fail(NtfsPathError.InvalidSegment, "path contains an empty segment");
            if (segment is "." or "..")
                return Fail(NtfsPathError.TraversalSegment, $"path contains traversal segment '{segment}'");
            if (segment.Length != segment.Trim().Length)
                return Fail(NtfsPathError.InvalidSegment, "path segment contains surrounding whitespace");
            if (segment.EndsWith('.') || segment.EndsWith(' '))
                return Fail(NtfsPathError.InvalidSegment, "path segment ends with a dot or space");
            if (segment.IndexOfAny(['<', '>', '"', '|', '?', '*']) >= 0)
                return Fail(NtfsPathError.InvalidSegment, "path segment contains a wildcard or reserved character");
            if (IsReservedDeviceName(segment))
                return Fail(NtfsPathError.ReservedDeviceName, $"path segment '{segment}' is a reserved device name");
        }

        string normalized;
        try
        {
            normalized = Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Fail(NtfsPathError.InvalidSegment, "path cannot be normalized");
        }
        if (!normalized.Equals(path, StringComparison.OrdinalIgnoreCase))
            return Fail(NtfsPathError.InvalidSegment, "path is not canonical");

        if (DeletionSafetyPolicy.IsProtected(normalized))
            return Fail(NtfsPathError.ProtectedLocation, "path is a protected location");
        if (DeletionSafetyPolicy.IsSystemPath(normalized))
            return Fail(NtfsPathError.SystemLocation, "path is inside an operating system tree");
        if (PathScope.IsWithin(normalized, AppContext.BaseDirectory))
            return Fail(NtfsPathError.InsideApplication, "path is inside the application directory");

        var driveType = NtfsNative.GetDriveTypeW(driveRoot);
        if (driveType == 0)
            return Fail(NtfsPathError.DriveUnavailable, $"drive '{driveRoot}' is unavailable");
        if (driveType != NtfsNative.DRIVE_FIXED)
            return Fail(NtfsPathError.NotFixedDrive, $"drive '{driveRoot}' is not a local fixed drive");

        var fileSystem = new StringBuilder(64);
        if (!NtfsNative.GetVolumeInformationW(
                driveRoot, null, 0, out _, out _, out _, fileSystem, (uint)fileSystem.Capacity))
            return Fail(NtfsPathError.DriveUnavailable,
                $"GetVolumeInformationW failed for '{driveRoot}' (Win32 {Marshal.GetLastWin32Error()})");
        if (!fileSystem.ToString().Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            return Fail(NtfsPathError.NotNtfs, $"drive '{driveRoot}' is not NTFS");

        var volumeGuid = GetVolumeGuid(driveRoot);
        if (volumeGuid is null)
            return Fail(NtfsPathError.VolumeGuidUnavailable, $"volume GUID is unavailable for '{driveRoot}'");

        return new NtfsPathValidation(true, NtfsPathError.None, "", normalized, driveRoot, volumeGuid);
    }

    public static NtfsOpenResult Open(string? targetPath, CancellationToken cancellationToken = default) =>
        OpenCore(targetPath, cancellationToken, deleteTarget: false);

    internal static NtfsOpenResult OpenForDelete(string? targetPath, CancellationToken cancellationToken = default) =>
        OpenCore(targetPath, cancellationToken, deleteTarget: true);

    private static NtfsOpenResult OpenCore(
        string? targetPath, CancellationToken cancellationToken, bool deleteTarget)
    {
        var validation = ValidatePath(targetPath);
        if (!validation.Success)
            return NtfsOpenResult.Fail(validation.Error, validation.Detail);
        if (cancellationToken.IsCancellationRequested)
            return NtfsOpenResult.Fail(NtfsPathError.Cancelled, "cancelled");

        var normalized = validation.NormalizedPath!;
        var driveRoot = validation.DriveRoot!;
        var volumeGuid = validation.VolumeGuid!;

        var currentGuid = GetVolumeGuid(driveRoot);
        if (!string.Equals(currentGuid, volumeGuid, StringComparison.OrdinalIgnoreCase))
            return NtfsOpenResult.Fail(NtfsPathError.VolumeChanged, "drive root volume mapping changed");

        var ntVolumePath = @"\??\" + volumeGuid[4..];
        var status = NtfsNative.CreateFileRelative(
            IntPtr.Zero, ntVolumePath, NtfsNative.DirectoryAccess, NtfsNative.DirectoryShare,
            NtfsNative.FILE_OPEN,
            NtfsNative.FILE_DIRECTORY_FILE | NtfsNative.FILE_OPEN_REPARSE_POINT | NtfsNative.FILE_SYNCHRONOUS_IO_NONALERT,
            caseInsensitive: true, out var rootHandle, out _);
        if (status < 0)
            return NtfsOpenResult.Fail(
                MapOpenStatus(status), $"NtCreateFile(volume root) failed with NTSTATUS 0x{status:X8}", status, true);

        var rootSafe = new SafeFileHandle(rootHandle, ownsHandle: true);
        var chain = new List<NtfsDirectoryHandle>();
        try
        {
            var finalGuid = GetFinalVolumeGuid(rootSafe);
            if (!string.Equals(finalGuid, volumeGuid.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return FailAndDispose(chain, rootSafe, NtfsPathError.VolumeChanged,
                    $"opened volume root '{finalGuid ?? "<null>"}' does not match the drive volume GUID '{volumeGuid}'");

            var fileSystem = new StringBuilder(64);
            if (!NtfsNative.GetVolumeInformationByHandleW(
                    rootSafe, null, 0, out _, out _, out _, fileSystem, (uint)fileSystem.Capacity))
            {
                var error = Marshal.GetLastWin32Error();
                return FailAndDispose(chain, rootSafe, NtfsPathError.AttributeFailure,
                    $"GetVolumeInformationByHandleW failed (Win32 {error})", error);
            }
            if (!fileSystem.ToString().Equals("NTFS", StringComparison.OrdinalIgnoreCase))
                return FailAndDispose(chain, rootSafe, NtfsPathError.NotNtfs, "volume is not NTFS");

            if (!TryQueryBasic(rootSafe, out var rootBasic, out var basicError))
                return FailAndDispose(chain, rootSafe, NtfsPathError.AttributeFailure,
                    $"FileBasicInfo failed on volume root (Win32 {basicError})", basicError);
            if (!TryQueryId(rootSafe, out var rootId, out var idError))
                return FailAndDispose(chain, rootSafe, NtfsPathError.AttributeFailure,
                    $"FileIdInfo failed on volume root (Win32 {idError})", idError);

            var rootDirectory = new NtfsDirectoryHandle(
                rootSafe, driveRoot, rootId, rootBasic.CreationTimeUtcTicks, rootBasic.Attributes);
            chain.Add(rootDirectory);

            var again = GetVolumeGuid(driveRoot);
            if (!string.Equals(again, volumeGuid, StringComparison.OrdinalIgnoreCase))
                return FailAndDispose(chain, null, NtfsPathError.VolumeChanged,
                    "drive root volume mapping changed while opening");

            var current = rootDirectory;
            var segments = normalized[3..].Split('\\');
            for (var segmentIndex = 0; segmentIndex < segments.Length; segmentIndex++)
            {
                var segment = segments[segmentIndex];
                if (cancellationToken.IsCancellationRequested)
                    return FailAndDispose(chain, null, NtfsPathError.Cancelled, "cancelled");

                var enumeration = EnumerateInternal(current.Handle, rootId.VolumeSerialNumber, cancellationToken, int.MaxValue);
                if (!enumeration.Success)
                {
                    if (enumeration.Cancelled)
                        return FailAndDispose(chain, null, NtfsPathError.Cancelled, "cancelled");
                    return FailAndDispose(chain, null, NtfsPathError.NativeError,
                        $"enumerating '{current.Name}' failed (Win32 {enumeration.Win32Error})", enumeration.Win32Error);
                }

                NtfsEntry? match = null;
                var matches = 0;
                foreach (var entry in enumeration.Entries)
                {
                    if (!entry.Name.Equals(segment, StringComparison.OrdinalIgnoreCase)) continue;
                    matches++;
                    match = entry;
                }
                if (matches == 0)
                    return FailAndDispose(chain, null, NtfsPathError.NotFound, $"path segment '{segment}' was not found");
                if (matches > 1)
                    return FailAndDispose(chain, null, NtfsPathError.AmbiguousName,
                        $"path segment '{segment}' is ambiguous under case-insensitive matching");

                var found = match!.Value;
                if ((found.Attributes & NtfsNative.FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                    return FailAndDispose(chain, null, NtfsPathError.ReparsePoint,
                        $"path segment '{segment}' is a reparse point");
                if ((found.Attributes & NtfsNative.OfflineMask) != 0)
                    return FailAndDispose(chain, null, NtfsPathError.Offline,
                        $"path segment '{segment}' is offline or a cloud placeholder");
                if (!found.IsDirectory)
                    return FailAndDispose(chain, null, NtfsPathError.NotDirectory,
                        $"path segment '{segment}' is not a directory");

                var attempt = OpenChildDirectory(
                    current.Handle, found.Name, forDelete: deleteTarget && segmentIndex == segments.Length - 1);
                if (!attempt.Success)
                    return FailAndDispose(chain, null, MapOpenStatus(attempt.NtStatus),
                        $"opening directory '{found.Name}' failed with NTSTATUS 0x{attempt.NtStatus:X8}",
                        attempt.NtStatus, true);

                var childSafe = attempt.Handle!;
                if (!TryQueryBasic(childSafe, out var childBasic, out var childBasicError))
                {
                    childSafe.Dispose();
                    return FailAndDispose(chain, null, NtfsPathError.AttributeFailure,
                        $"FileBasicInfo failed for '{found.Name}' (Win32 {childBasicError})", childBasicError);
                }
                if ((childBasic.Attributes & NtfsNative.FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                {
                    childSafe.Dispose();
                    return FailAndDispose(chain, null, NtfsPathError.ReparsePoint,
                        $"path segment '{found.Name}' is a reparse point");
                }
                if ((childBasic.Attributes & NtfsNative.OfflineMask) != 0)
                {
                    childSafe.Dispose();
                    return FailAndDispose(chain, null, NtfsPathError.Offline,
                        $"path segment '{found.Name}' is offline or a cloud placeholder");
                }
                if (!TryQueryStandard(childSafe, out var childStandard, out var childStandardError))
                {
                    childSafe.Dispose();
                    return FailAndDispose(chain, null, NtfsPathError.AttributeFailure,
                        $"FileStandardInfo failed for '{found.Name}' (Win32 {childStandardError})", childStandardError);
                }
                if (!childStandard.Directory)
                {
                    childSafe.Dispose();
                    return FailAndDispose(chain, null, NtfsPathError.NotDirectory,
                        $"path segment '{found.Name}' is not a directory");
                }
                if (childStandard.DeletePending)
                {
                    childSafe.Dispose();
                    return FailAndDispose(chain, null, NtfsPathError.DeletePending,
                        $"path segment '{found.Name}' is delete pending");
                }
                if (!TryQueryId(childSafe, out var childId, out var childIdError))
                {
                    childSafe.Dispose();
                    return FailAndDispose(chain, null, NtfsPathError.AttributeFailure,
                        $"FileIdInfo failed for '{found.Name}' (Win32 {childIdError})", childIdError);
                }
                if (childId.VolumeSerialNumber != rootId.VolumeSerialNumber)
                {
                    childSafe.Dispose();
                    return FailAndDispose(chain, null, NtfsPathError.VolumeChanged,
                        $"path segment '{found.Name}' crossed to another volume");
                }
                if (childId.FileId != found.Identity.FileId ||
                    childBasic.CreationTimeUtcTicks != found.CreationTimeUtcTicks)
                {
                    childSafe.Dispose();
                    return FailAndDispose(chain, null, NtfsPathError.IdentityMismatch,
                        $"path segment '{found.Name}' changed identity while opening");
                }

                var childDirectory = new NtfsDirectoryHandle(
                    childSafe, found.Name, childId, childBasic.CreationTimeUtcTicks, childBasic.Attributes);
                chain.Add(childDirectory);
                current = childDirectory;
            }

            return NtfsOpenResult.Ok(new NtfsTree(normalized, volumeGuid, rootId.VolumeSerialNumber, chain));
        }
        catch
        {
            if (chain.Count == 0) rootSafe.Dispose();
            foreach (var handle in chain) handle.Dispose();
            throw;
        }
    }

    public NtfsEnumerationResult Enumerate(
        NtfsDirectoryHandle directory, CancellationToken cancellationToken = default, int maxEntries = int.MaxValue) =>
        EnumerateInternal(directory.Handle, VolumeSerialNumber, cancellationToken, maxEntries);

    internal NtfsEnumerationResult Enumerate(
        SafeFileHandle directoryHandle, CancellationToken cancellationToken = default, int maxEntries = int.MaxValue) =>
        EnumerateInternal(directoryHandle, VolumeSerialNumber, cancellationToken, maxEntries);

    internal static NtfsOpenAttempt OpenChildFile(SafeFileHandle parentHandle, string exactName)
    {
        if (!IsSingleSegment(exactName))
            return new NtfsOpenAttempt(NtfsNative.STATUS_OBJECT_NAME_INVALID, null);
        var status = NtfsNative.CreateFileRelative(
            parentHandle.DangerousGetHandle(), exactName, NtfsNative.LeafAccess, NtfsNative.LeafShare,
            NtfsNative.FILE_OPEN,
            NtfsNative.FILE_OPEN_REPARSE_POINT | NtfsNative.FILE_NON_DIRECTORY_FILE,
            caseInsensitive: false, out var handle, out _);
        return status >= 0
            ? new NtfsOpenAttempt(status, new SafeFileHandle(handle, ownsHandle: true))
            : new NtfsOpenAttempt(status, null);
    }

    internal static NtfsOpenAttempt OpenChildDirectory(SafeFileHandle parentHandle, string exactName, bool forDelete)
    {
        if (!IsSingleSegment(exactName))
            return new NtfsOpenAttempt(NtfsNative.STATUS_OBJECT_NAME_INVALID, null);
        var access = NtfsNative.DirectoryAccess | (forDelete ? NtfsNative.DELETE : 0u);
        var status = NtfsNative.CreateFileRelative(
            parentHandle.DangerousGetHandle(), exactName, access, NtfsNative.DirectoryShare,
            NtfsNative.FILE_OPEN,
            NtfsNative.FILE_DIRECTORY_FILE | NtfsNative.FILE_OPEN_REPARSE_POINT |
            NtfsNative.FILE_SYNCHRONOUS_IO_NONALERT,
            caseInsensitive: false, out var handle, out _);
        return status >= 0
            ? new NtfsOpenAttempt(status, new SafeFileHandle(handle, ownsHandle: true))
            : new NtfsOpenAttempt(status, null);
    }

    internal static NtfsOpenAttempt ProbeChild(SafeFileHandle parentHandle, string exactName)
    {
        if (!IsSingleSegment(exactName))
            return new NtfsOpenAttempt(NtfsNative.STATUS_OBJECT_NAME_INVALID, null);
        var status = NtfsNative.CreateFileRelative(
            parentHandle.DangerousGetHandle(), exactName, NtfsNative.FILE_READ_ATTRIBUTES,
            NtfsNative.FILE_SHARE_READ | NtfsNative.FILE_SHARE_WRITE | NtfsNative.FILE_SHARE_DELETE,
            NtfsNative.FILE_OPEN,
            NtfsNative.FILE_OPEN_REPARSE_POINT,
            caseInsensitive: false, out var handle, out _);
        return status >= 0
            ? new NtfsOpenAttempt(status, new SafeFileHandle(handle, ownsHandle: true))
            : new NtfsOpenAttempt(status, null);
    }

    internal static bool TryQueryBasic(SafeFileHandle handle, out NtfsBasicInfo info, out int win32Error)
    {
        if (!NtfsNative.GetFileInformationByHandleExBasic(
                handle, NtfsNative.FileBasicInfoClass, out var raw,
                (uint)Marshal.SizeOf<NtfsNative.FileBasicInfoRaw>()))
        {
            win32Error = Marshal.GetLastWin32Error();
            info = default;
            return false;
        }
        win32Error = 0;
        info = new NtfsBasicInfo(raw.CreationTime, raw.LastWriteTime, raw.FileAttributes);
        return true;
    }

    internal static bool TryQueryStandard(SafeFileHandle handle, out NtfsStandardInfo info, out int win32Error)
    {
        if (!NtfsNative.GetFileInformationByHandleExStandard(
                handle, NtfsNative.FileStandardInfoClass, out var raw,
                (uint)Marshal.SizeOf<NtfsNative.FileStandardInfoRaw>()))
        {
            win32Error = Marshal.GetLastWin32Error();
            info = default;
            return false;
        }
        win32Error = 0;
        info = new NtfsStandardInfo(raw.EndOfFile, raw.NumberOfLinks, raw.DeletePending, raw.Directory);
        return true;
    }

    internal static bool TryQueryId(SafeFileHandle handle, out NtfsFileIdentity identity, out int win32Error)
    {
        if (!NtfsNative.GetFileInformationByHandleExId(
                handle, NtfsNative.FileIdInfoClass, out var raw,
                (uint)Marshal.SizeOf<NtfsNative.FileIdInfoRaw>()))
        {
            win32Error = Marshal.GetLastWin32Error();
            identity = default;
            return false;
        }
        win32Error = 0;
        identity = new NtfsFileIdentity(
            raw.VolumeSerialNumber, new NtfsFileId(raw.FileIdLow, raw.FileIdHigh));
        return true;
    }

    internal static bool TrySetDeleteDisposition(SafeFileHandle handle, out int win32Error)
    {
        byte delete = 1;
        if (!NtfsNative.SetFileInformationByHandle(
                handle, NtfsNative.FileDispositionInfoClass, ref delete, sizeof(byte)))
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }
        win32Error = 0;
        return true;
    }

    /// <summary>
    /// Renames the exact file pinned by <paramref name="handle"/> to the fully
    /// qualified <paramref name="targetPath"/> derived from the pinned
    /// directory handle. The handle must have DELETE access; the source never
    /// resolves the file by path.
    /// </summary>
    internal static bool TryRenameFile(SafeFileHandle handle, string targetPath, bool replaceIfExists,
        out int win32Error)
    {
        win32Error = 0;
        if (string.IsNullOrEmpty(targetPath) || targetPath.IndexOf('\0') >= 0)
        {
            win32Error = NtfsNative.ERROR_INVALID_DATA;
            return false;
        }
        byte[] nameBytes = Encoding.Unicode.GetBytes(targetPath);
        int rootOffset = Marshal.OffsetOf<NtfsNative.FileRenameInfoHeader>(
            nameof(NtfsNative.FileRenameInfoHeader.RootDirectory)).ToInt32();
        int lengthOffset = Marshal.OffsetOf<NtfsNative.FileRenameInfoHeader>(
            nameof(NtfsNative.FileRenameInfoHeader.FileNameLength)).ToInt32();
        int nameOffset = lengthOffset + sizeof(uint);
        byte[] buffer = new byte[nameOffset + nameBytes.Length + sizeof(char)];
        var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            IntPtr address = pin.AddrOfPinnedObject();
            Marshal.WriteInt32(address, 0, replaceIfExists ? 1 : 0);
            Marshal.WriteIntPtr(address, rootOffset, IntPtr.Zero);
            Marshal.WriteInt32(address, lengthOffset, nameBytes.Length);
            Marshal.Copy(nameBytes, 0, address + nameOffset, nameBytes.Length);
            if (!NtfsNative.SetFileInformationByHandleRaw(
                    handle, NtfsNative.FileRenameInfoClass, address, (uint)buffer.Length))
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }
            return true;
        }
        finally
        {
            pin.Free();
        }
    }

    internal static NtfsPathError MapOpenStatus(int status) => status switch
    {
        NtfsNative.STATUS_SHARING_VIOLATION or NtfsNative.STATUS_FILE_LOCK_CONFLICT => NtfsPathError.SharingViolation,
        NtfsNative.STATUS_ACCESS_DENIED or NtfsNative.STATUS_CANNOT_DELETE => NtfsPathError.AccessDenied,
        NtfsNative.STATUS_OBJECT_NAME_NOT_FOUND or NtfsNative.STATUS_NO_SUCH_FILE or
            NtfsNative.STATUS_OBJECT_PATH_NOT_FOUND => NtfsPathError.NotFound,
        NtfsNative.STATUS_FILE_IS_A_DIRECTORY or NtfsNative.STATUS_NOT_A_DIRECTORY => NtfsPathError.NotDirectory,
        NtfsNative.STATUS_DELETE_PENDING => NtfsPathError.DeletePending,
        _ => NtfsPathError.NativeError,
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        for (var i = _chain.Count - 1; i >= 0; i--) _chain[i].Dispose();
        _chain.Clear();
    }

    private const int FileIdExtdDirHeaderSize = 88;

    private static NtfsEnumerationResult EnumerateInternal(
        SafeFileHandle directoryHandle, ulong volumeSerialNumber, CancellationToken cancellationToken, int maxEntries)
    {
        var entries = new List<NtfsEntry>();
        const int bufferSize = 64 * 1024;
        var buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            var restart = true;
            while (true)
            {
                if (cancellationToken.IsCancellationRequested)
                    return NtfsEnumerationResult.CancelledResult(entries);
                var infoClass = restart
                    ? NtfsNative.FileIdExtdDirectoryRestartInfo
                    : NtfsNative.FileIdExtdDirectoryInfo;
                restart = false;
                if (!NtfsNative.GetFileInformationByHandleEx(
                        directoryHandle, infoClass, buffer, bufferSize))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error is NtfsNative.ERROR_NO_MORE_FILES or NtfsNative.ERROR_FILE_NOT_FOUND)
                        return NtfsEnumerationResult.Ok(entries);
                    return NtfsEnumerationResult.Fail(error,
                        $"GetFileInformationByHandleEx(directory) failed (Win32 {error})");
                }

                if (!TryParseFileIdExtdDirectoryBuffer(
                        buffer, bufferSize, volumeSerialNumber, maxEntries, entries,
                        out var parsed, out var failure))
                    return failure!;
                if (parsed == 0) return NtfsEnumerationResult.Ok(entries);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    internal static bool TryParseFileIdExtdDirectoryBuffer(
        IntPtr buffer, int bufferSize, ulong volumeSerialNumber, int maxEntries,
        List<NtfsEntry> entries, out int parsed, out NtfsEnumerationResult? failure)
    {
        parsed = 0;
        failure = null;
        var offset = 0;
        while (true)
        {
            if (offset < 0 || bufferSize - offset < FileIdExtdDirHeaderSize)
            {
                failure = NtfsEnumerationResult.Fail(
                    NtfsNative.ERROR_INVALID_DATA,
                    $"FILE_ID_EXTD_DIR_INFO header at offset {offset} exceeds buffer size {bufferSize}");
                return false;
            }

            var next = Marshal.ReadInt32(buffer, offset);
            var fileAttributes = unchecked((uint)Marshal.ReadInt32(buffer, offset + 56));
            var nameLength = unchecked((uint)Marshal.ReadInt32(buffer, offset + 60));
            if ((nameLength & 1) != 0)
            {
                failure = NtfsEnumerationResult.Fail(
                    NtfsNative.ERROR_INVALID_DATA,
                    $"FILE_ID_EXTD_DIR_INFO FileNameLength {nameLength} is not an even byte count");
                return false;
            }
            var nameEnd = (long)offset + FileIdExtdDirHeaderSize + nameLength;
            if (nameLength > int.MaxValue || nameEnd > bufferSize)
            {
                failure = NtfsEnumerationResult.Fail(
                    NtfsNative.ERROR_INVALID_DATA,
                    $"FILE_ID_EXTD_DIR_INFO FileNameLength {nameLength} exceeds buffer size {bufferSize}");
                return false;
            }

            var creationTime = Marshal.ReadInt64(buffer, offset + 8);
            var lastWriteTime = Marshal.ReadInt64(buffer, offset + 24);
            var endOfFile = Marshal.ReadInt64(buffer, offset + 40);
            var reparseTag = (fileAttributes & NtfsNative.FILE_ATTRIBUTE_REPARSE_POINT) != 0
                ? unchecked((uint)Marshal.ReadInt32(buffer, offset + 68))
                : 0u;
            var idLow = Marshal.ReadInt64(buffer, offset + 72);
            var idHigh = Marshal.ReadInt64(buffer, offset + 80);
            var name = nameLength > 0
                ? Marshal.PtrToStringUni(buffer + offset + FileIdExtdDirHeaderSize, (int)(nameLength / 2)) ?? ""
                : "";
            if (name.Length > 0 && name is not ("." or ".."))
            {
                if (entries.Count >= maxEntries)
                {
                    failure = NtfsEnumerationResult.Limit(entries);
                    return false;
                }
                entries.Add(new NtfsEntry(
                    name,
                    (fileAttributes & NtfsNative.FILE_ATTRIBUTE_DIRECTORY) != 0,
                    new NtfsFileIdentity(
                        volumeSerialNumber,
                        new NtfsFileId(unchecked((ulong)idLow), unchecked((ulong)idHigh))),
                    creationTime,
                    lastWriteTime,
                    endOfFile,
                    fileAttributes,
                    reparseTag));
            }

            parsed++;
            if (next == 0) break;
            var minimumNext = FileIdExtdDirHeaderSize + (long)nameLength;
            if (next < 0 || next < minimumNext)
            {
                failure = NtfsEnumerationResult.Fail(
                    NtfsNative.ERROR_INVALID_DATA,
                    $"FILE_ID_EXTD_DIR_INFO NextEntryOffset {next} does not advance past record size {minimumNext}");
                return false;
            }
            var nextOffset = (long)offset + next;
            if (nextOffset > bufferSize - FileIdExtdDirHeaderSize)
            {
                failure = NtfsEnumerationResult.Fail(
                    NtfsNative.ERROR_INVALID_DATA,
                    $"FILE_ID_EXTD_DIR_INFO NextEntryOffset {next} moves beyond buffer size {bufferSize}");
                return false;
            }
            offset = (int)nextOffset;
        }
        return true;
    }

    private static NtfsOpenResult FailAndDispose(
        List<NtfsDirectoryHandle> chain, SafeFileHandle? unownedRoot, NtfsPathError error, string detail,
        int? nativeError = null, bool nativeErrorIsNtStatus = false)
    {
        for (var i = chain.Count - 1; i >= 0; i--) chain[i].Dispose();
        chain.Clear();
        unownedRoot?.Dispose();
        return NtfsOpenResult.Fail(error, detail, nativeError, nativeErrorIsNtStatus);
    }

    private static NtfsPathValidation Fail(NtfsPathError error, string detail) =>
        new(false, error, detail);

    internal static string? GetVolumeGuid(string driveRoot)
    {
        var buffer = new StringBuilder(128);
        if (!NtfsNative.GetVolumeNameForVolumeMountPointW(driveRoot, buffer, (uint)buffer.Capacity))
            return null;
        var value = buffer.ToString();
        if (!value.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) || !value.EndsWith('\\'))
            return null;
        return value;
    }

    internal static string? GetFinalVolumeGuid(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(512);
        var length = NtfsNative.GetFinalPathNameByHandleW(
            handle, buffer, (uint)buffer.Capacity, NtfsNative.VOLUME_NAME_GUID);
        if (length == 0) return null;
        if (length >= buffer.Capacity)
        {
            buffer = new StringBuilder((int)length + 1);
            length = NtfsNative.GetFinalPathNameByHandleW(
                handle, buffer, (uint)buffer.Capacity, NtfsNative.VOLUME_NAME_GUID);
            if (length == 0) return null;
        }
        return buffer.ToString().TrimEnd('\\');
    }

    internal static bool IsSingleSegment(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 255) return false;
        if (name is "." or "..") return false;
        foreach (var c in name)
        {
            if (c is '\\' or '/' or ':' or '\0' || char.IsControl(c)) return false;
        }
        return true;
    }

    private static bool IsReservedDeviceName(string segment)
    {
        var dot = segment.IndexOf('.');
        var stem = dot >= 0 ? segment[..dot] : segment;
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("NUL", StringComparison.OrdinalIgnoreCase))
            return true;
        if (stem.Length == 4 &&
            (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
             stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
            stem[3] is >= '1' and <= '9')
            return true;
        return false;
    }
}

internal static class NtfsNative
{
    internal const uint FILE_LIST_DIRECTORY = 0x0001;
    internal const uint FILE_READ_DATA = 0x0001;
    internal const uint FILE_TRAVERSE = 0x0020;
    internal const uint FILE_READ_ATTRIBUTES = 0x0080;
    internal const uint DELETE = 0x00010000;
    internal const uint SYNCHRONIZE = 0x00100000;
    internal const uint DirectoryAccess = FILE_LIST_DIRECTORY | FILE_TRAVERSE | FILE_READ_ATTRIBUTES | SYNCHRONIZE;

    // Win32 user-mode boundary: FILE_SHARE_* modes are checked when a handle
    // is opened, but they do not block attribute-only handles
    // (FILE_WRITE_ATTRIBUTES) from changing attributes or timestamps while this
    // handle is held. The deleter pins the verified ancestor chain, uses this
    // access/share pair for leaves, and rechecks non-reparse, identity and
    // minimum-age state on the same pinned handle immediately before
    // SetFileInformationByHandle(FileDispositionInfo) to minimise the race
    // window; closing it completely requires a kernel file-system filter.
    internal const uint LeafAccess = DELETE | FILE_READ_ATTRIBUTES;

    internal const uint FILE_SHARE_READ = 0x1;
    internal const uint FILE_SHARE_WRITE = 0x2;
    internal const uint FILE_SHARE_DELETE = 0x4;
    // DirectoryShare omits FILE_SHARE_DELETE so the pinned ancestor chain
    // cannot be renamed or replaced while held; it does not block
    // attribute-only (FILE_WRITE_ATTRIBUTES) changes, which the immediate
    // same-handle rechecks before commit are designed to observe.
    internal const uint DirectoryShare = FILE_SHARE_READ | FILE_SHARE_WRITE;
    internal const uint LeafShare = FILE_SHARE_READ;

    internal const uint FILE_OPEN = 1;
    internal const uint FILE_DIRECTORY_FILE = 0x00000001;
    internal const uint FILE_SYNCHRONOUS_IO_NONALERT = 0x00000020;
    internal const uint FILE_NON_DIRECTORY_FILE = 0x00000040;
    internal const uint FILE_OPEN_REPARSE_POINT = 0x00200000;
    internal const uint OBJ_CASE_INSENSITIVE = 0x00000040;

    internal const uint FILE_ATTRIBUTE_READONLY = 0x00000001;
    internal const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
    internal const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;
    internal const uint FILE_ATTRIBUTE_OFFLINE = 0x00001000;
    internal const uint FILE_ATTRIBUTE_RECALL_ON_OPEN = 0x00040000;
    internal const uint FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS = 0x00400000;
    internal const uint OfflineMask =
        FILE_ATTRIBUTE_OFFLINE | FILE_ATTRIBUTE_RECALL_ON_OPEN | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS;

    internal const int FileBasicInfoClass = 0;
    internal const int FileStandardInfoClass = 1;
    internal const int FileRenameInfoClass = 3;
    internal const int FileDispositionInfoClass = 4;
    internal const int FileIdInfoClass = 18;
    internal const int FileIdExtdDirectoryInfo = 19;
    internal const int FileIdExtdDirectoryRestartInfo = 20;

    internal const int ERROR_FILE_NOT_FOUND = 2;
    internal const int ERROR_NO_MORE_FILES = 18;
    internal const int ERROR_SHARING_VIOLATION = 32;
    internal const int ERROR_LOCK_VIOLATION = 33;
    internal const int ERROR_ACCESS_DENIED = 5;
    internal const int ERROR_INVALID_DATA = 13;
    internal const int ERROR_DIR_NOT_EMPTY = 145;
    internal const int ERROR_DELETE_PENDING = 303;

    internal const uint DRIVE_FIXED = 3;
    internal const uint VOLUME_NAME_GUID = 0x1;

    internal const int STATUS_NO_SUCH_FILE = unchecked((int)0xC000000F);
    internal const int STATUS_ACCESS_DENIED = unchecked((int)0xC0000022);
    internal const int STATUS_OBJECT_NAME_INVALID = unchecked((int)0xC0000033);
    internal const int STATUS_OBJECT_NAME_NOT_FOUND = unchecked((int)0xC0000034);
    internal const int STATUS_OBJECT_PATH_NOT_FOUND = unchecked((int)0xC000003A);
    internal const int STATUS_SHARING_VIOLATION = unchecked((int)0xC0000043);
    internal const int STATUS_FILE_LOCK_CONFLICT = unchecked((int)0xC0000054);
    internal const int STATUS_DELETE_PENDING = unchecked((int)0xC0000056);
    internal const int STATUS_FILE_IS_A_DIRECTORY = unchecked((int)0xC00000BA);
    internal const int STATUS_DIRECTORY_NOT_EMPTY = unchecked((int)0xC0000101);
    internal const int STATUS_NOT_A_DIRECTORY = unchecked((int)0xC0000103);
    internal const int STATUS_CANNOT_DELETE = unchecked((int)0xC0000121);

    [StructLayout(LayoutKind.Sequential)]
    internal struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ObjectAttributes
    {
        public uint Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct IoStatusBlock
    {
        public int Status;
        public IntPtr Information;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileBasicInfoRaw
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public uint FileAttributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileStandardInfoRaw
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        [MarshalAs(UnmanagedType.U1)] public bool DeletePending;
        [MarshalAs(UnmanagedType.U1)] public bool Directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileIdInfoRaw
    {
        public ulong VolumeSerialNumber;
        public ulong FileIdLow;
        public ulong FileIdHigh;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileRenameInfoHeader
    {
        public uint Flags;
        public IntPtr RootDirectory;
        public uint FileNameLength;
    }

    [DllImport("ntdll.dll")]
    internal static extern int NtCreateFile(
        ref IntPtr fileHandle,
        uint desiredAccess,
        ref ObjectAttributes objectAttributes,
        out IoStatusBlock ioStatusBlock,
        IntPtr allocationSize,
        uint fileAttributes,
        uint shareAccess,
        uint createDisposition,
        uint createOptions,
        IntPtr eaBuffer,
        uint eaLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GetFileInformationByHandleEx(
        SafeFileHandle hFile, int fileInformationClass, IntPtr lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    internal static extern bool GetFileInformationByHandleExBasic(
        SafeFileHandle hFile, int fileInformationClass, out FileBasicInfoRaw lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    internal static extern bool GetFileInformationByHandleExStandard(
        SafeFileHandle hFile, int fileInformationClass, out FileStandardInfoRaw lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    internal static extern bool GetFileInformationByHandleExId(
        SafeFileHandle hFile, int fileInformationClass, out FileIdInfoRaw lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool SetFileInformationByHandle(
        SafeFileHandle hFile, int fileInformationClass, ref byte lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    internal static extern bool SetFileInformationByHandleRaw(
        SafeFileHandle hFile, int fileInformationClass, IntPtr lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool GetVolumeInformationByHandleW(
        SafeFileHandle hFile, StringBuilder? lpVolumeNameBuffer, uint nVolumeNameSize,
        out uint lpVolumeSerialNumber, out uint lpMaximumComponentLength, out uint lpFileSystemFlags,
        StringBuilder? lpFileSystemNameBuffer, uint nFileSystemNameSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool GetVolumeInformationW(
        string lpRootPathName, StringBuilder? lpVolumeNameBuffer, uint nVolumeNameSize,
        out uint lpVolumeSerialNumber, out uint lpMaximumComponentLength, out uint lpFileSystemFlags,
        StringBuilder? lpFileSystemNameBuffer, uint nFileSystemNameSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool GetVolumeNameForVolumeMountPointW(
        string lpszVolumeMountPoint, StringBuilder lpszVolumeName, uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    internal static extern uint GetDriveTypeW(string lpRootPathName);

    internal static int CreateFileRelative(
        IntPtr rootDirectory, string name, uint desiredAccess, uint shareAccess,
        uint createDisposition, uint createOptions, bool caseInsensitive, out IntPtr handle, out IoStatusBlock ioStatus)
    {
        handle = IntPtr.Zero;
        ioStatus = default;
        var nameBuffer = IntPtr.Zero;
        var unicodePointer = IntPtr.Zero;
        try
        {
            nameBuffer = Marshal.StringToHGlobalUni(name);
            unicodePointer = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
            var unicode = new UnicodeString
            {
                Length = checked((ushort)(name.Length * 2)),
                MaximumLength = checked((ushort)(name.Length * 2 + 2)),
                Buffer = nameBuffer,
            };
            Marshal.StructureToPtr(unicode, unicodePointer, false);
            var attributes = new ObjectAttributes
            {
                Length = (uint)Marshal.SizeOf<ObjectAttributes>(),
                RootDirectory = rootDirectory,
                ObjectName = unicodePointer,
                Attributes = caseInsensitive ? OBJ_CASE_INSENSITIVE : 0u,
                SecurityDescriptor = IntPtr.Zero,
                SecurityQualityOfService = IntPtr.Zero,
            };
            var created = IntPtr.Zero;
            var status = NtCreateFile(
                ref created, desiredAccess, ref attributes, out ioStatus, IntPtr.Zero, 0,
                shareAccess, createDisposition, createOptions, IntPtr.Zero, 0);
            if (status >= 0)
            {
                handle = created;
            }
            else if (created != IntPtr.Zero)
            {
                new SafeFileHandle(created, ownsHandle: true).Dispose();
            }
            return status;
        }
        finally
        {
            if (unicodePointer != IntPtr.Zero) Marshal.FreeHGlobal(unicodePointer);
            if (nameBuffer != IntPtr.Zero) Marshal.FreeHGlobal(nameBuffer);
        }
    }
}
