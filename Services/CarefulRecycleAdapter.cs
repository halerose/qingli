using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using PurgeWin.Models;

namespace PurgeWin.Services;

public enum CarefulRecycleError
{
    None,
    InvalidPath,
    ProtectedLocation,
    NotFound,
    ReparsePoint,
    PathUnverifiable,
    NotInAllowlist,
    UnsupportedVolume,
    RecycleBinDisabled,
    RecycleBinCapacityExceeded,
    RecycleBinPolicyUnverifiable,
    PreDeleteRecycleFlagMissing,
    PostDeleteFailed,
    RecycleTargetMissing,
    RecycleTargetNotInRecycleBin,
    OperationFailed,
    OperationAborted,
    NoDeleteObserved,
    ComFailure,
}

public sealed record CarefulRecycleResult(
    bool Recycled,
    bool VerifiedInRecycleBin,
    CarefulRecycleError Error,
    int HResult,
    string Detail)
{
    public bool Success => Recycled && VerifiedInRecycleBin && Error == CarefulRecycleError.None;

    internal static CarefulRecycleResult Fail(CarefulRecycleError error, int hresult, string detail) =>
        new(false, false, error, hresult, detail);
}

internal sealed record RecycleVolumePolicyProbe(uint DriveType, int NukeOnDelete, int MaxCapacityMb);

/// Careful-mode recycle adapter. It only ever asks the shell to recycle one
/// item through IFileOperation with FOFX_RECYCLEONDELETE and FOF_ALLOWUNDO,
/// verifies the recycle semantics in PreDeleteItem/PostDeleteItem, and fails
/// closed on any missing flag, failed HRESULT, abort or unverified target.
/// It has no fallback to direct deletion and never empties the Recycle Bin.
/// Before COM is touched it verifies the target and every ancestor for
/// reparse points/junctions on handles, resolves the canonical path, applies
/// DeletionSafetyPolicy/PathScope authorization, and refuses non-fixed volumes
/// or a disabled/undersized Recycle Bin so a shell fallback can never silently
/// turn into an unrecoverable deletion. These user-mode pre-checks plus the
/// PreDeleteItem and PostDeleteItem verification form layered defense against
/// silent downgrade; real disabled/full Recycle Bin behavior still has to be
/// exercised in a disposable VM, and every unverifiable step fails closed.
public static class CarefulRecycleAdapter
{
    internal const uint TSF_DELETE_RECYCLE_IF_POSSIBLE = 0x00000080;
    internal const uint FOF_SILENT = 0x0004;
    internal const uint FOF_NOCONFIRMATION = 0x0010;
    internal const uint FOF_ALLOWUNDO = 0x0040;
    internal const uint FOF_NOCONFIRMMKDIR = 0x0200;
    internal const uint FOF_NOERRORUI = 0x0400;
    internal const uint FOFX_RECYCLEONDELETE = 0x00080000;
    internal const uint SafeOperationFlags =
        FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_NOCONFIRMMKDIR | FOFX_RECYCLEONDELETE;

    private const uint COINIT_APARTMENTTHREADED = 0x2;
    private const uint CLSCTX_INPROC_SERVER = 0x1;
    private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;
    private const int E_ABORT = unchecked((int)0x80004004);
    private const int E_FAIL = unchecked((int)0x80004005);
    private const int E_INVALIDARG = unchecked((int)0x80070057);
    private const int E_ACCESSDENIED = unchecked((int)0x80070005);
    private const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);
    private const int HRESULT_FILE_NOT_FOUND = unchecked((int)0x80070002);

    private const uint FILE_READ_ATTRIBUTES = 0x00000080;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint FILE_SHARE_DELETE = 0x00000004;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
    private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;
    private const uint VOLUME_NAME_DOS = 0x0;
    private const uint VOLUME_NAME_GUID = 0x1;
    private const uint FILE_NAME_NORMALIZED = 0x0;
    private const int FileAttributeTagInfoClass = 9;
    private const uint DRIVE_FIXED = 3;
    private const int ERROR_FILE_NOT_FOUND = 2;
    private const int ERROR_PATH_NOT_FOUND = 3;

    private const string RecycleUnavailableDetail =
        "回收站不可用/容量不足，已拒绝以免静默永久删除 " +
        "(Recycle Bin unavailable or capacity insufficient; refused to avoid silent permanent deletion).";

    private static readonly Guid FileOperationClsid = new("3AD05575-8857-4850-9277-11B85BDB8E09");

#if PURGE_CONSOLE_TEST
    internal static Func<string, RecycleVolumePolicyProbe?>? TestVolumePolicyProbe { get; set; }
    internal static Func<string, CarefulRecycleResult>? TestRecycleOperation { get; set; }
#endif

    public static bool ValidatePreDeleteFlags(uint dwFlags) =>
        (dwFlags & TSF_DELETE_RECYCLE_IF_POSSIBLE) != 0;

    public static CarefulRecycleResult Recycle(string? path, CatalogEntry? catalogEntry = null, PathScope? scope = null)
    {
        var normalized = PathScope.Normalize(path);
        if (normalized is null || normalized.Length < 4 || normalized.StartsWith(@"\\", StringComparison.Ordinal) ||
            normalized.IndexOf(':', 2) >= 0)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.InvalidPath, E_INVALIDARG, "path is not a valid fully qualified drive path");
        if (DeletionSafetyPolicy.IsProtected(normalized) || DeletionSafetyPolicy.IsSystemPath(normalized))
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.ProtectedLocation, E_ACCESSDENIED, "protected location cannot be recycled");

        var verification = VerifyTargetPath(normalized);
        if (verification.Failure is not null) return verification.Failure;
        var canonical = verification.CanonicalPath;
        if (DeletionSafetyPolicy.IsProtected(canonical) || DeletionSafetyPolicy.IsSystemPath(canonical) ||
            DeletionSafetyPolicy.IsTemporaryLocationProtected(canonical) || canonical.Count(c => c == '\\') < 3)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.ProtectedLocation, E_ACCESSDENIED,
                "resolved location is protected and cannot be recycled");
        if (catalogEntry is null || scope is null)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.NotInAllowlist, E_ACCESSDENIED,
                "recycling requires a catalog entry and an active path scope");
        if (!scope.CanDelete(canonical))
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.NotInAllowlist, E_ACCESSDENIED,
                "resolved path is outside the active scope or excluded");
        var decision = DeletionSafetyPolicy.Evaluate(canonical, catalogEntry);
        if (decision != DeletionDecision.Allowed)
        {
            return decision switch
            {
                DeletionDecision.ProtectedLocation => CarefulRecycleResult.Fail(
                    CarefulRecycleError.ProtectedLocation, E_ACCESSDENIED, "resolved location is protected"),
                DeletionDecision.ReparsePoint => CarefulRecycleResult.Fail(
                    CarefulRecycleError.ReparsePoint, E_FAIL, "resolved path or an ancestor is a reparse point"),
                DeletionDecision.Missing => CarefulRecycleResult.Fail(
                    CarefulRecycleError.NotFound, HRESULT_FILE_NOT_FOUND, "path does not exist"),
                _ => CarefulRecycleResult.Fail(
                    CarefulRecycleError.NotInAllowlist, E_ACCESSDENIED, DeletionSafetyPolicy.Describe(decision)),
            };
        }

        var gateFailure = EvaluateRecycleBinGate(canonical, verification.VolumeGuidKey, verification.IsDirectory);
        if (gateFailure is not null) return gateFailure;

        try
        {
#if PURGE_CONSOLE_TEST
            if (TestRecycleOperation is { } testOperation) return testOperation(canonical);
#endif
            return RunOnSta(() => RecycleOnSta(canonical));
        }
        catch (Exception e)
        {
            return CarefulRecycleResult.Fail(CarefulRecycleError.ComFailure, e.HResult, e.Message);
        }
    }

    private sealed class PathVerification
    {
        public CarefulRecycleResult? Failure { get; init; }
        public string CanonicalPath { get; init; } = "";
        public string VolumeGuidKey { get; init; } = "";
        public bool IsDirectory { get; init; }
    }

    private static PathVerification VerifyTargetPath(string normalized)
    {
        var ancestorFailure = VerifyNoReparseAncestors(normalized);
        if (ancestorFailure is not null) return new PathVerification { Failure = ancestorFailure };

        using var handle = CreateFileW(
            normalized, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            return new PathVerification
            {
                Failure = error is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND
                    ? CarefulRecycleResult.Fail(
                        CarefulRecycleError.NotFound, HRESULT_FILE_NOT_FOUND, "path does not exist")
                    : CarefulRecycleResult.Fail(
                        CarefulRecycleError.PathUnverifiable, E_FAIL,
                        $"cannot open target for verification (Win32 {error})"),
            };
        }
        if (!TryQueryAttributeTag(handle, out var attributes, out var attributeError))
            return new PathVerification
            {
                Failure = CarefulRecycleResult.Fail(
                    CarefulRecycleError.PathUnverifiable, E_FAIL,
                    $"cannot read target attributes (Win32 {attributeError})"),
            };
        if ((attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            return new PathVerification
            {
                Failure = CarefulRecycleResult.Fail(
                    CarefulRecycleError.ReparsePoint, E_FAIL,
                    "reparse points are not recycled by this adapter"),
            };

        var isDirectory = (attributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
        var canonical = NormalizeFinalPath(GetFinalPathName(handle, VOLUME_NAME_DOS | FILE_NAME_NORMALIZED));
        if (canonical is null)
            return new PathVerification
            {
                Failure = CarefulRecycleResult.Fail(
                    CarefulRecycleError.InvalidPath, E_INVALIDARG,
                    "resolved path is not a fully qualified local drive path"),
            };
        var canonicalAncestorFailure = VerifyNoReparseAncestors(canonical);
        if (canonicalAncestorFailure is not null)
            return new PathVerification { Failure = canonicalAncestorFailure };

        var volumeKey = ExtractVolumeKey(GetFinalPathName(handle, VOLUME_NAME_GUID));
        if (volumeKey is null)
            return new PathVerification
            {
                Failure = CarefulRecycleResult.Fail(
                    CarefulRecycleError.PathUnverifiable, E_FAIL,
                    "volume GUID is unavailable for the verified target handle"),
            };
        var root = Path.GetPathRoot(canonical);
        if (string.IsNullOrEmpty(root) || root.Length != 3 ||
            !TryGetMountVolumeName(root, out var mountVolumeKey) ||
            !string.Equals(mountVolumeKey, volumeKey, StringComparison.OrdinalIgnoreCase))
            return new PathVerification
            {
                Failure = CarefulRecycleResult.Fail(
                    CarefulRecycleError.PathUnverifiable, E_FAIL,
                    "drive letter no longer maps to the verified volume"),
            };

        return new PathVerification
        {
            CanonicalPath = canonical,
            VolumeGuidKey = volumeKey,
            IsDirectory = isDirectory,
        };
    }

    private static CarefulRecycleResult? VerifyNoReparseAncestors(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root) || root.Length != 3 || !char.IsAsciiLetter(root[0]) ||
            root[1] != ':' || root[2] != '\\')
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.InvalidPath, E_INVALIDARG,
                "path is not a fully qualified local drive path");
        var segments = fullPath[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.InvalidPath, E_INVALIDARG, "drive root cannot be recycled");

        var current = root;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            current = Path.Combine(current, segments[i]);
            using var handle = CreateFileW(
                current, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                return error is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND
                    ? CarefulRecycleResult.Fail(
                        CarefulRecycleError.NotFound, HRESULT_FILE_NOT_FOUND,
                        $"ancestor directory '{current}' does not exist")
                    : CarefulRecycleResult.Fail(
                        CarefulRecycleError.PathUnverifiable, E_FAIL,
                        $"cannot open ancestor directory '{current}' for verification (Win32 {error})");
            }
            if (!TryQueryAttributeTag(handle, out var attributes, out var attributeError))
                return CarefulRecycleResult.Fail(
                    CarefulRecycleError.PathUnverifiable, E_FAIL,
                    $"cannot read ancestor attributes for '{current}' (Win32 {attributeError})");
            if ((attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                return CarefulRecycleResult.Fail(
                    CarefulRecycleError.ReparsePoint, E_FAIL,
                    $"ancestor directory '{current}' is a reparse point or junction");
            if ((attributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
                return CarefulRecycleResult.Fail(
                    CarefulRecycleError.InvalidPath, E_INVALIDARG,
                    $"ancestor '{current}' is not a directory");
        }
        return null;
    }

    private static bool TryQueryAttributeTag(SafeFileHandle handle, out uint attributes, out int error)
    {
        if (!GetFileInformationByHandleExAttributeTag(
                handle, FileAttributeTagInfoClass, out var info,
                (uint)Marshal.SizeOf<FileAttributeTagInfoRaw>()))
        {
            error = Marshal.GetLastWin32Error();
            attributes = 0;
            return false;
        }
        error = 0;
        attributes = info.FileAttributes;
        return true;
    }

    private static string? GetFinalPathName(SafeFileHandle handle, uint flags)
    {
        var capacity = 512;
        while (capacity <= 32768)
        {
            var buffer = new StringBuilder(capacity);
            var length = GetFinalPathNameByHandleW(handle, buffer, (uint)capacity, flags);
            if (length == 0) return null;
            if (length < capacity) return buffer.ToString();
            capacity = checked((int)length + 1);
        }
        return null;
    }

    private static string? NormalizeFinalPath(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        if (raw.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return null;
        if (raw.StartsWith(@"\\?\", StringComparison.Ordinal)) raw = raw[4..];
        else if (raw.StartsWith(@"\??\", StringComparison.Ordinal)) raw = raw[4..];
        var normalized = PathScope.Normalize(raw);
        if (normalized is null || normalized.Length < 4 || normalized.StartsWith(@"\\", StringComparison.Ordinal) ||
            normalized.IndexOf(':', 2) >= 0)
            return null;
        if (!char.IsAsciiLetter(normalized[0]) || normalized[1] != ':' || normalized[2] != '\\')
            return null;
        return normalized;
    }

    private static string? ExtractVolumeKey(string? volumePath)
    {
        if (string.IsNullOrEmpty(volumePath)) return null;
        const string volumePrefix = @"\\?\Volume";
        if (!volumePath.StartsWith(volumePrefix, StringComparison.OrdinalIgnoreCase)) return null;
        var start = volumePrefix.Length;
        var end = volumePath.IndexOf('}', start);
        if (end < start) return null;
        return volumePath[start..(end + 1)];
    }

    private static bool TryGetMountVolumeName(string root, out string volumeGuidKey)
    {
        volumeGuidKey = "";
        var buffer = new StringBuilder(512);
        if (!GetVolumeNameForVolumeMountPointW(root, buffer, (uint)buffer.Capacity)) return false;
        var key = ExtractVolumeKey(buffer.ToString());
        if (key is null) return false;
        volumeGuidKey = key;
        return true;
    }

    private static CarefulRecycleResult? EvaluateRecycleBinGate(
        string canonicalPath, string volumeGuidKey, bool isDirectory)
    {
        if (!TryMeasureTargetBytes(canonicalPath, isDirectory, out var targetBytes, out var measureDetail))
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.PathUnverifiable, E_FAIL,
                $"target size could not be verified: {measureDetail}; {RecycleUnavailableDetail}");

        RecycleVolumePolicyProbe? probe;
#if PURGE_CONSOLE_TEST
        if (TestVolumePolicyProbe is { } testProbe) probe = testProbe(canonicalPath);
        else
#endif
        probe = ReadVolumePolicyProbe(canonicalPath, volumeGuidKey);
        if (probe is null)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.RecycleBinPolicyUnverifiable, E_FAIL,
                $"Recycle Bin BitBucket volume policy could not be verified; {RecycleUnavailableDetail}");
        if (probe.DriveType != DRIVE_FIXED)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.UnsupportedVolume, E_FAIL,
                $"volume type {probe.DriveType} is not a local fixed volume; {RecycleUnavailableDetail}");
        if (probe.NukeOnDelete != 0)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.RecycleBinDisabled, E_FAIL,
                $"Recycle Bin is disabled on this volume (NukeOnDelete != 0); {RecycleUnavailableDetail}");
        if (probe.MaxCapacityMb <= 0)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.RecycleBinCapacityExceeded, E_FAIL,
                $"Recycle Bin capacity is zero or unset (MaxCapacity == 0); {RecycleUnavailableDetail}");
        var capacityBytes = (long)probe.MaxCapacityMb * 1024L * 1024L;
        if (targetBytes >= capacityBytes)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.RecycleBinCapacityExceeded, E_FAIL,
                $"target size {targetBytes} bytes >= Recycle Bin capacity {probe.MaxCapacityMb} MB; " +
                RecycleUnavailableDetail);
        return null;
    }

    private static RecycleVolumePolicyProbe? ReadVolumePolicyProbe(string canonicalPath, string volumeGuidKey)
    {
        var root = Path.GetPathRoot(canonicalPath);
        if (string.IsNullOrEmpty(root)) return null;
        if (!TryGetMountVolumeName(root, out var mountVolumeKey) ||
            !string.Equals(mountVolumeKey, volumeGuidKey, StringComparison.OrdinalIgnoreCase))
            return null;
        var driveType = GetDriveTypeW(root);
        var policy = ReadBitBucketPolicy(volumeGuidKey);
        if (policy is null) return null;
        return new RecycleVolumePolicyProbe(driveType, policy.Value.NukeOnDelete, policy.Value.MaxCapacityMb);
    }

    private static (int NukeOnDelete, int MaxCapacityMb)? ReadBitBucketPolicy(string volumeGuidKey)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + volumeGuidKey,
                writable: false);
            if (key is null) return null;
            if (!TryReadRegistryDword(key, "NukeOnDelete", out var nuke) ||
                !TryReadRegistryDword(key, "MaxCapacity", out var maxCapacity))
                return null;
            return (unchecked((int)nuke), unchecked((int)maxCapacity));
        }
        catch (Exception e) when (e is SecurityException or IOException or UnauthorizedAccessException
                                     or ObjectDisposedException)
        {
            return null;
        }
    }

    private static bool TryReadRegistryDword(RegistryKey key, string name, out uint value)
    {
        value = 0;
        var raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        switch (raw)
        {
            case int i:
                value = unchecked((uint)i);
                return true;
            case uint u:
                value = u;
                return true;
            case long l when l is >= int.MinValue and <= uint.MaxValue:
                value = unchecked((uint)l);
                return true;
            case byte[] { Length: 4 } bytes:
                value = BitConverter.ToUInt32(bytes, 0);
                return true;
            default:
                return false;
        }
    }

    private static bool TryMeasureTargetBytes(string canonicalPath, bool isDirectory, out long bytes, out string detail)
    {
        bytes = 0;
        detail = "";
        try
        {
            if (!isDirectory)
            {
                bytes = new FileInfo(canonicalPath).Length;
                return true;
            }
            var pending = new Stack<string>();
            pending.Push(canonicalPath);
            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory, "*", new EnumerationOptions
                {
                    AttributesToSkip = 0,
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = false,
                }))
                {
                    var entryAttributes = File.GetAttributes(entry);
                    if ((entryAttributes & FileAttributes.ReparsePoint) != 0) continue;
                    if ((entryAttributes & FileAttributes.Directory) != 0)
                    {
                        pending.Push(entry);
                        continue;
                    }
                    bytes = checked(bytes + new FileInfo(entry).Length);
                }
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OverflowException)
        {
            bytes = 0;
            detail = e.Message;
            return false;
        }
    }

    internal static bool ProbeCom(out int hresult)
    {
        var result = E_FAIL;
        try
        {
            result = RunOnSta(() =>
            {
                var initHr = CoInitializeEx(IntPtr.Zero, COINIT_APARTMENTTHREADED);
                var initialized = initHr >= 0;
                try
                {
                    if (initHr < 0 && initHr != RPC_E_CHANGED_MODE) return initHr;
                    var clsid = FileOperationClsid;
                    var iid = typeof(IFileOperation).GUID;
                    var hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out var operation);
                    if (hr < 0 || operation is null) return hr;
                    try
                    {
                        hr = operation.SetOperationFlags(SafeOperationFlags);
                        if (hr < 0) return hr;
                        var sink = new RecycleProgressSink("");
                        hr = operation.Advise(sink, out var cookie);
                        if (hr < 0) return hr;
                        return operation.Unadvise(cookie);
                    }
                    finally
                    {
                        ReleaseCom(operation);
                    }
                }
                finally
                {
                    if (initialized) CoUninitialize();
                }
            });
        }
        catch (Exception e)
        {
            result = e.HResult;
        }
        hresult = result;
        return result >= 0;
    }

    private static CarefulRecycleResult RecycleOnSta(string normalizedPath)
    {
        var initHr = CoInitializeEx(IntPtr.Zero, COINIT_APARTMENTTHREADED);
        var initialized = initHr >= 0;
        try
        {
            if (initHr < 0 && initHr != RPC_E_CHANGED_MODE)
                return CarefulRecycleResult.Fail(CarefulRecycleError.ComFailure, initHr, "CoInitializeEx failed");

            var clsid = FileOperationClsid;
            var iid = typeof(IFileOperation).GUID;
            var hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out var operation);
            if (hr < 0 || operation is null)
                return CarefulRecycleResult.Fail(
                    CarefulRecycleError.ComFailure, hr, "CoCreateInstance(FileOperation) failed");

            IShellItem? item = null;
            uint cookie = 0;
            var advised = false;
            try
            {
                hr = operation.SetOperationFlags(SafeOperationFlags);
                if (hr < 0)
                    return CarefulRecycleResult.Fail(CarefulRecycleError.ComFailure, hr, "SetOperationFlags failed");

                var sink = new RecycleProgressSink(normalizedPath);
                hr = operation.Advise(sink, out cookie);
                if (hr < 0)
                    return CarefulRecycleResult.Fail(CarefulRecycleError.ComFailure, hr, "Advise failed");
                advised = true;

                var itemIid = typeof(IShellItem).GUID;
                hr = SHCreateItemFromParsingName(normalizedPath, IntPtr.Zero, ref itemIid, out item);
                if (hr < 0 || item is null)
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.ComFailure, hr, "SHCreateItemFromParsingName failed");

                hr = operation.DeleteItem(item, null);
                if (hr < 0)
                    return CarefulRecycleResult.Fail(CarefulRecycleError.OperationFailed, hr, "DeleteItem failed");

                var performHr = operation.PerformOperations();
                var abortedHr = operation.GetAnyOperationsAborted(out var aborted);

                if (sink.PreDeleteRejected)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.PreDeleteRecycleFlagMissing, sink.PreDeleteHResult, sink.Detail);
                }
                if (sink.PostDeleteError != CarefulRecycleError.None)
                {
                    return CarefulRecycleResult.Fail(
                        sink.PostDeleteError, sink.PostDeleteHResult, sink.Detail);
                }
                if (performHr < 0)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.OperationFailed, performHr,
                        $"PerformOperations failed (HRESULT 0x{performHr:X8})");
                }
                if (sink.FinishHResult < 0)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.OperationFailed, sink.FinishHResult,
                        $"FinishOperations reported failure (HRESULT 0x{sink.FinishHResult:X8})");
                }
                if (abortedHr < 0)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.ComFailure, abortedHr, "GetAnyOperationsAborted failed");
                }
                if (aborted != 0)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.OperationAborted, E_ABORT, "The shell operation was aborted");
                }
                if (!sink.PostDeleteObserved)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.NoDeleteObserved, E_FAIL, "PostDeleteItem was not observed");
                }
                if (sink.PostDeleteHResult < 0)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.PostDeleteFailed, sink.PostDeleteHResult,
                        $"PostDeleteItem reported failure (HRESULT 0x{sink.PostDeleteHResult:X8})");
                }
                if (!sink.RecycleTargetVerified)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.RecycleTargetNotInRecycleBin, E_FAIL,
                        sink.Detail.Length > 0
                            ? sink.Detail
                            : "The recycled item could not be verified in the Recycle Bin");
                }
                return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
            }
            finally
            {
                if (advised) operation.Unadvise(cookie);
                ReleaseCom(item);
                ReleaseCom(operation);
            }
        }
        finally
        {
            if (initialized) CoUninitialize();
        }
    }

    private static T RunOnSta<T>(Func<T> action)
    {
        T result = default!;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception e)
            {
                failure = e;
            }
        })
        {
            IsBackground = true,
            Name = "Purge-CarefulRecycle",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException("Careful recycle thread failed.", failure);
        return result;
    }

    private static void ReleaseCom(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
    }

    private static string? TryGetShellItemPath(IntPtr shellItemPointer)
    {
        object? wrapper = null;
        try
        {
            wrapper = Marshal.GetObjectForIUnknown(shellItemPointer);
            if (wrapper is not IShellItem item) return null;
            var hr = item.GetDisplayName(SIGDN_DESKTOPABSOLUTEPARSING, out var namePointer);
            if (hr < 0 || namePointer == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUni(namePointer);
            }
            finally
            {
                Marshal.FreeCoTaskMem(namePointer);
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (wrapper is not null && Marshal.IsComObject(wrapper)) Marshal.ReleaseComObject(wrapper);
        }
    }

    private static bool IsRecycleBinPath(string path)
    {
        var normalized = PathScope.Normalize(path);
        if (normalized is null) return false;
        var parts = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class RecycleProgressSink : IFileOperationProgressSink
    {
        private readonly string _originalPath;

        public RecycleProgressSink(string originalPath)
        {
            _originalPath = originalPath;
        }

        public bool PreDeleteRejected { get; private set; }
        public int PreDeleteHResult { get; private set; }
        public bool PostDeleteObserved { get; private set; }
        public int PostDeleteHResult { get; private set; }
        public bool RecycleTargetVerified { get; private set; }
        public CarefulRecycleError PostDeleteError { get; private set; }
        public int FinishHResult { get; private set; }
        public string Detail { get; private set; } = "";

        public int StartOperations() => 0;

        public int FinishOperations(int hrResult)
        {
            FinishHResult = hrResult;
            return 0;
        }

        public int PreRenameItem(uint dwFlags, IntPtr psiItem, IntPtr pszNewName) => 0;

        public int PostRenameItem(
            uint dwFlags, IntPtr psiItem, IntPtr pszNewName, int hrRename, IntPtr psiNewlyCreated) => 0;

        public int PreMoveItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName) => 0;

        public int PostMoveItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName,
            int hrMove, IntPtr psiNewlyCreated) => 0;

        public int PreCopyItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName) => 0;

        public int PostCopyItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName,
            int hrCopy, IntPtr psiNewlyCreated) => 0;

        public int PreDeleteItem(uint dwFlags, IntPtr psiItem)
        {
            if (!ValidatePreDeleteFlags(dwFlags))
            {
                PreDeleteRejected = true;
                PreDeleteHResult = E_ABORT;
                Detail = $"PreDeleteItem flags 0x{dwFlags:X8} lack TSF_DELETE_RECYCLE_IF_POSSIBLE; recycle aborted.";
                return E_ABORT;
            }
            return 0;
        }

        public int PostDeleteItem(uint dwFlags, IntPtr psiItem, int hrDelete, IntPtr psiNewlyCreated)
        {
            PostDeleteObserved = true;
            PostDeleteHResult = hrDelete;
            if (hrDelete < 0)
            {
                PostDeleteError = CarefulRecycleError.PostDeleteFailed;
                Detail = $"PostDeleteItem reported HRESULT 0x{hrDelete:X8}.";
                return 0;
            }
            if (psiNewlyCreated == IntPtr.Zero)
            {
                PostDeleteError = CarefulRecycleError.RecycleTargetMissing;
                Detail = "PostDeleteItem did not provide a recycled target item.";
                return 0;
            }
            var recycledPath = TryGetShellItemPath(psiNewlyCreated);
            if (string.IsNullOrEmpty(recycledPath) || !IsRecycleBinPath(recycledPath) ||
                string.Equals(recycledPath, _originalPath, StringComparison.OrdinalIgnoreCase))
            {
                PostDeleteError = CarefulRecycleError.RecycleTargetNotInRecycleBin;
                Detail = $"Recycled target '{recycledPath}' is not inside the Recycle Bin.";
                return 0;
            }
            RecycleTargetVerified = true;
            return 0;
        }

        public int PreNewItem(uint dwFlags, IntPtr psiDestinationFolder, IntPtr pszNewName) => 0;

        public int PostNewItem(
            uint dwFlags, IntPtr psiDestinationFolder, IntPtr pszNewName, IntPtr pszTemplateName,
            uint dwFileAttributes, int hrNew, IntPtr psiNewItem) => 0;

        public int UpdateProgress(uint iWorkTotal, uint iWorkSoFar) => 0;

        public int ResetTimer() => 0;

        public int PauseTimer() => 0;

        public int ResumeTimer() => 0;
    }

    [ComImport]
    [Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperation
    {
        [PreserveSig] int Advise(
            [MarshalAs(UnmanagedType.Interface)] IFileOperationProgressSink pfops, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOperationFlags(uint dwOperationFlags);
        [PreserveSig] int SetProgressMessage(IntPtr pszMessage);
        [PreserveSig] int SetProgressDialog(IntPtr popd);
        [PreserveSig] int SetProperties(IntPtr pproparray);
        [PreserveSig] int SetOwnerWindow(IntPtr hwndOwner);
        [PreserveSig] int ApplyPropertiesToItem(IntPtr psiItem);
        [PreserveSig] int ApplyPropertiesToItems(IntPtr punkItems);
        [PreserveSig] int RenameItem(IntPtr psiItem, IntPtr pszNewName, IntPtr pfopsItem);
        [PreserveSig] int RenameItems(IntPtr pUnkItems, IntPtr pszNewName);
        [PreserveSig] int MoveItem(
            IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName, IntPtr pfopsItem);
        [PreserveSig] int MoveItems(IntPtr punkItems, IntPtr psiDestinationFolder);
        [PreserveSig] int CopyItem(
            IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszCopyName, IntPtr pfopsItem);
        [PreserveSig] int CopyItems(IntPtr punkItems, IntPtr psiDestinationFolder);
        [PreserveSig] int DeleteItem(
            [MarshalAs(UnmanagedType.Interface)] IShellItem psiItem,
            [MarshalAs(UnmanagedType.Interface)] IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int DeleteItems(IntPtr punkItems);
        [PreserveSig] int NewItem(
            IntPtr psiDestinationFolder, uint dwFileAttributes, IntPtr pszName,
            IntPtr pszTemplateName, IntPtr pfopsItem);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted(out int pfAnyOperationsAborted);
    }

    [ComImport]
    [Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hrResult);
        [PreserveSig] int PreRenameItem(uint dwFlags, IntPtr psiItem, IntPtr pszNewName);
        [PreserveSig] int PostRenameItem(
            uint dwFlags, IntPtr psiItem, IntPtr pszNewName, int hrRename, IntPtr psiNewlyCreated);
        [PreserveSig] int PreMoveItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName);
        [PreserveSig] int PostMoveItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName,
            int hrMove, IntPtr psiNewlyCreated);
        [PreserveSig] int PreCopyItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName);
        [PreserveSig] int PostCopyItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName,
            int hrCopy, IntPtr psiNewlyCreated);
        [PreserveSig] int PreDeleteItem(uint dwFlags, IntPtr psiItem);
        [PreserveSig] int PostDeleteItem(uint dwFlags, IntPtr psiItem, int hrDelete, IntPtr psiNewlyCreated);
        [PreserveSig] int PreNewItem(uint dwFlags, IntPtr psiDestinationFolder, IntPtr pszNewName);
        [PreserveSig] int PostNewItem(
            uint dwFlags, IntPtr psiDestinationFolder, IntPtr pszNewName, IntPtr pszTemplateName,
            uint dwFileAttributes, int hrNew, IntPtr psiNewItem);
        [PreserveSig] int UpdateProgress(uint iWorkTotal, uint iWorkSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComImport]
    [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [DllImport("ole32.dll", PreserveSig = true)]
    private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", PreserveSig = true)]
    private static extern int CoCreateInstance(
        ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IFileOperation? ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInfoRaw
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool GetFileInformationByHandleExAttributeTag(
        SafeFileHandle hFile, int fileInformationClass, out FileAttributeTagInfoRaw lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(
        string lpszVolumeMountPoint, StringBuilder lpszVolumeName, uint cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetDriveTypeW(string lpRootPathName);
}
