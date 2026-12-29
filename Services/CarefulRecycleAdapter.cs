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
    PreDeleteTargetMismatch,
}

public sealed record CarefulRecycleResult(
    bool Recycled,
    bool VerifiedInRecycleBin,
    CarefulRecycleError Error,
    int HResult,
    string Detail,
    CleanVolumeIdentity? VolumeIdentity = null)
{
    public long MeasuredBytes { get; init; }
    public bool Success => Recycled && VerifiedInRecycleBin && Error == CarefulRecycleError.None;

    internal static CarefulRecycleResult Fail(CarefulRecycleError error, int hresult, string detail) =>
        new(false, false, error, hresult, detail);
}

internal sealed record RecycleVolumePolicyProbe(
    uint DriveType, int NukeOnDelete, int MaxCapacityMb, int NoRecycleFiles = 0);

internal readonly record struct RecycleFileIdentity(ulong VolumeSerialNumber, ulong FileIdLow, ulong FileIdHigh);

internal sealed record AuthorizedRecycleTarget(
    string CanonicalPath, RecycleFileIdentity Identity, bool IsDirectory);

#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
internal sealed record RecycleBinUsageProbe(bool Success, long UsedBytes, int HResult);
#endif

/// Careful-mode recycle adapter. It only ever asks the shell to recycle one
/// item through IFileOperation with FOFX_RECYCLEONDELETE and FOF_ALLOWUNDO,
/// verifies the recycle semantics in PreDeleteItem/PostDeleteItem, and fails
/// closed on any missing flag, failed HRESULT, abort or unverified target.
/// It has no fallback to direct deletion and never empties the Recycle Bin.
/// Before COM is touched it verifies the target and every ancestor for
/// reparse points/junctions on handles, resolves the canonical path, applies
/// DeletionSafetyPolicy/PathScope authorization, and refuses non-fixed volumes
/// or a disabled/undersized Recycle Bin. Policy and usage are snapshots.
/// IFileOperation offers no quota reservation or transaction with registry
/// policy. PostDeleteItem can detect missing evidence of recycling after
/// the operation but cannot roll it back. Exercise disabled/full bins in a VM.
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
    private const uint SIGDN_FILESYSPATH = 0x80058000;
    private const int E_ABORT = unchecked((int)0x80004004);
    private const int E_FAIL = unchecked((int)0x80004005);
    private const int E_INVALIDARG = unchecked((int)0x80070057);
    private const int E_ACCESSDENIED = unchecked((int)0x80070005);
    private const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);
    private const int HRESULT_FILE_NOT_FOUND = unchecked((int)0x80070002);

    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_READ_ATTRIBUTES = 0x00000080;
    private const uint FILE_TRAVERSE = 0x00000020;
    private const uint SYNCHRONIZE = 0x00100000;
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
    private const int FileIdInfoClass = 18;
    private const uint DRIVE_FIXED = 3;
    private const int ERROR_FILE_NOT_FOUND = 2;
    private const int ERROR_PATH_NOT_FOUND = 3;

    private const string RecycleUnavailableDetail =
        "Recycle Bin unavailable or capacity insufficient; refused to avoid silent permanent deletion.";

    private const string ExplorerPolicyKeyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

    private static readonly Guid FileOperationClsid = new("3AD05575-8857-4850-9277-11B85BDB8E09");

#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
    internal static Func<string, RecycleVolumePolicyProbe?>? TestVolumePolicyProbe { get; set; }
    internal static Func<string, RecycleBinUsageProbe?>? TestRecycleBinUsageProbe { get; set; }
    internal static Action<string>? TestMeasurementStarted { get; set; }
    internal static Func<string, CarefulRecycleResult>? TestRecycleOperation { get; set; }
    internal static bool HasTestHooks =>
        TestVolumePolicyProbe is not null || TestRecycleBinUsageProbe is not null || TestRecycleOperation is not null;
#endif

    public static bool ValidatePreDeleteFlags(uint dwFlags) =>
        (dwFlags & TSF_DELETE_RECYCLE_IF_POSSIBLE) != 0;

    public static CarefulRecycleResult Recycle(string? path, CatalogEntry? catalogEntry = null, PathScope? scope = null)
    {
        return Recycle(path, catalogEntry, scope, out _);
    }

    public static CarefulRecycleResult Recycle(string? path, CatalogEntry? catalogEntry, PathScope? scope,
        out long measuredBytes)
    {
        measuredBytes = 0;
        var normalized = PathScope.Normalize(path);
        if (normalized is null || normalized.Length < 4 || normalized.StartsWith(@"\\", StringComparison.Ordinal) ||
            normalized.IndexOf(':', 2) >= 0)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.InvalidPath, E_INVALIDARG, "path is not a valid fully qualified drive path");
        if (DeletionSafetyPolicy.IsProtected(normalized) || DeletionSafetyPolicy.IsSystemPath(normalized))
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.ProtectedLocation, E_ACCESSDENIED, "protected location cannot be recycled");

        // Freeze identity without denying delete sharing to an earlier operation.
        // No open handle crosses the queue boundary.
        try
        {
            AuthorizedRecycleTarget expected;
            string expectedVolume;
            using (var snapshot = VerifyTargetPath(normalized, pinAncestors: false))
            {
                if (snapshot.Failure is not null) return snapshot.Failure;
                expected = snapshot.AuthorizedTarget;
                expectedVolume = snapshot.VolumeGuidKey;
            }
            var result = RunOnSta(() => RecycleVerified(normalized, expected, expectedVolume, catalogEntry, scope));
            measuredBytes = result.MeasuredBytes;
            return result;
        }
        catch (Exception e)
        {
            return CarefulRecycleResult.Fail(CarefulRecycleError.ComFailure, e.HResult, e.Message);
        }
    }

    private static CarefulRecycleResult RecycleVerified(string normalized, AuthorizedRecycleTarget expected,
        string expectedVolume, CatalogEntry? catalogEntry, PathScope? scope)
    {
        using var verification = VerifyTargetPath(normalized);
        if (verification.Failure is not null) return verification.Failure;
        if (verification.AuthorizedTarget != expected ||
            !string.Equals(verification.VolumeGuidKey, expectedVolume, StringComparison.OrdinalIgnoreCase))
            return CarefulRecycleResult.Fail(CarefulRecycleError.PreDeleteTargetMismatch, E_ACCESSDENIED,
                "Target or volume changed while waiting for the recycle operation.");
        CarefulRecycleResult Verified(CarefulRecycleResult result) => result with
        {
            MeasuredBytes = 0,
            VolumeIdentity = result.VolumeIdentity ?? verification.VolumeIdentity,
        };
        var canonical = verification.CanonicalPath;
        if (DeletionSafetyPolicy.IsProtected(canonical) || DeletionSafetyPolicy.IsSystemPath(canonical) ||
            DeletionSafetyPolicy.IsTemporaryLocationProtected(canonical) || canonical.Count(c => c == '\\') < 3)
            return Verified(CarefulRecycleResult.Fail(
                CarefulRecycleError.ProtectedLocation, E_ACCESSDENIED,
                "resolved location is protected and cannot be recycled"));
        if (catalogEntry is null || scope is null)
            return Verified(CarefulRecycleResult.Fail(
                CarefulRecycleError.NotInAllowlist, E_ACCESSDENIED,
                "recycling requires a catalog entry and an active path scope"));
        if (!scope.CanDelete(canonical))
            return Verified(CarefulRecycleResult.Fail(
                CarefulRecycleError.NotInAllowlist, E_ACCESSDENIED,
                "resolved path is outside the active scope or excluded"));
        var decision = DeletionSafetyPolicy.Evaluate(canonical, catalogEntry);
        if (decision != DeletionDecision.Allowed)
        {
            return Verified(decision switch
            {
                DeletionDecision.ProtectedLocation => CarefulRecycleResult.Fail(
                    CarefulRecycleError.ProtectedLocation, E_ACCESSDENIED, "resolved location is protected"),
                DeletionDecision.ReparsePoint => CarefulRecycleResult.Fail(
                    CarefulRecycleError.ReparsePoint, E_FAIL, "resolved path or an ancestor is a reparse point"),
                DeletionDecision.Missing => CarefulRecycleResult.Fail(
                    CarefulRecycleError.NotFound, HRESULT_FILE_NOT_FOUND, "path does not exist"),
                _ => CarefulRecycleResult.Fail(
                    CarefulRecycleError.NotInAllowlist, E_ACCESSDENIED, DeletionSafetyPolicy.Describe(decision)),
            });
        }

        // A file must stay the same length until the Shell takes it. Refuse an
        // existing writer, but allow the Shell to rename the verified file.
        using var file = verification.IsDirectory ? null : OpenForMeasurement(canonical);
        if (file is not null && (file.IsInvalid || !TryQueryFileId(file, out var id, out _) || id != expected.Identity))
            return Verified(CarefulRecycleResult.Fail(CarefulRecycleError.PathUnverifiable, E_ACCESSDENIED,
                "Cannot stabilize file size for recycling."));
        if (!TryMeasureTargetBytes(canonical, file, out var targetBytes, out var measureDetail))
            return Verified(CarefulRecycleResult.Fail(
                CarefulRecycleError.PathUnverifiable, E_FAIL,
                $"target size could not be verified: {measureDetail}; {RecycleUnavailableDetail}"));

        CarefulRecycleResult? RecheckBeforeExecution()
        {
            var failure = EvaluateRecycleBinGate(canonical, verification.VolumeGuidKey, targetBytes);
            if (failure is not null || file is not null) return failure;

            // Directory children cannot stay open across the Shell move. Recheck
            // writers and size after the final policy probe, without crediting twice.
            if (!TryMeasureTargetBytes(canonical, null, out var currentBytes, out var detail))
                return CarefulRecycleResult.Fail(CarefulRecycleError.PathUnverifiable, E_FAIL,
                    $"directory size could not be rechecked: {detail}; {RecycleUnavailableDetail}");
            if (currentBytes != targetBytes)
                return CarefulRecycleResult.Fail(CarefulRecycleError.PathUnverifiable, E_FAIL,
                    "Directory size changed before recycling.");
            // The walk may outlive the preceding free-space and policy snapshots.
            return EvaluateRecycleBinGate(canonical, verification.VolumeGuidKey, currentBytes);
        }
        var gateFailure = EvaluateRecycleBinGate(canonical, verification.VolumeGuidKey, targetBytes);
        if (gateFailure is not null) return Verified(gateFailure);

        try
        {
            CarefulRecycleResult result;
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
            if (TestRecycleOperation is { } testOperation)
            {
                if (RecheckBeforeExecution() is { } failure) return Verified(failure);
                if (!ValidatePreDeleteTargetPath(canonical, verification.AuthorizedTarget, out var detail))
                    return Verified(CarefulRecycleResult.Fail(CarefulRecycleError.PreDeleteTargetMismatch, E_ACCESSDENIED, detail));
                result = testOperation(canonical);
            }
            else
#endif
                result = RecycleOnSta(canonical, verification.AuthorizedTarget, RecheckBeforeExecution);
            return Verified(result) with { MeasuredBytes = result.Success ? targetBytes : 0 };
        }
        catch (Exception e)
        {
            return Verified(CarefulRecycleResult.Fail(CarefulRecycleError.ComFailure, e.HResult, e.Message));
        }
    }

    private sealed class PathVerification : IDisposable
    {
        public CarefulRecycleResult? Failure { get; init; }
        public string CanonicalPath => AuthorizedTarget.CanonicalPath;
        public string VolumeGuidKey { get; init; } = "";
        public CleanVolumeIdentity? VolumeIdentity { get; init; }
        public bool IsDirectory => AuthorizedTarget.IsDirectory;
        public AuthorizedRecycleTarget AuthorizedTarget { get; init; } = new("", default, false);
        public List<SafeFileHandle> PinnedAncestors { get; init; } = [];

        public void Dispose()
        {
            foreach (var handle in PinnedAncestors) handle.Dispose();
            PinnedAncestors.Clear();
        }
    }

    private static PathVerification VerifyTargetPath(string normalized, bool pinAncestors = true)
    {
        var pinned = new List<SafeFileHandle>();
        PathVerification Reject(CarefulRecycleResult failure)
        {
            foreach (var handle in pinned) handle.Dispose();
            pinned.Clear();
            return new PathVerification { Failure = failure };
        }

        try
        {
            var ancestorFailure = pinAncestors ? VerifyAndPinAncestors(normalized, pinned) : VerifyNoReparseAncestors(normalized);
            if (ancestorFailure is not null) return Reject(ancestorFailure);

            using var handle = CreateFileW(
                normalized, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                return Reject(error is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND
                    ? CarefulRecycleResult.Fail(
                        CarefulRecycleError.NotFound, HRESULT_FILE_NOT_FOUND, "path does not exist")
                    : CarefulRecycleResult.Fail(
                        CarefulRecycleError.PathUnverifiable, E_FAIL,
                        $"cannot open target for verification (Win32 {error})"));
            }
            if (!TryQueryAttributeTag(handle, out var attributes, out var attributeError))
                return Reject(CarefulRecycleResult.Fail(
                    CarefulRecycleError.PathUnverifiable, E_FAIL,
                    $"cannot read target attributes (Win32 {attributeError})"));
            if ((attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                return Reject(CarefulRecycleResult.Fail(
                    CarefulRecycleError.ReparsePoint, E_FAIL,
                    "reparse points are not recycled by this adapter"));
            if (!TryQueryFileId(handle, out var identity, out var identityError))
                return Reject(CarefulRecycleResult.Fail(
                    CarefulRecycleError.PathUnverifiable, E_FAIL,
                    $"cannot read target file identity (Win32 {identityError})"));

            var isDirectory = (attributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
            var canonical = NormalizeFinalPath(GetFinalPathName(handle, VOLUME_NAME_DOS | FILE_NAME_NORMALIZED));
            if (canonical is null)
                return Reject(CarefulRecycleResult.Fail(
                    CarefulRecycleError.InvalidPath, E_INVALIDARG,
                    "resolved path is not a fully qualified local drive path"));
            var canonicalAncestorFailure = VerifyNoReparseAncestors(canonical);
            if (canonicalAncestorFailure is not null) return Reject(canonicalAncestorFailure);

            var volumeKey = ExtractVolumeKey(GetFinalPathName(handle, VOLUME_NAME_GUID));
            if (volumeKey is null)
                return Reject(CarefulRecycleResult.Fail(
                    CarefulRecycleError.PathUnverifiable, E_FAIL,
                    "volume GUID is unavailable for the verified target handle"));
            var root = Path.GetPathRoot(canonical);
            if (string.IsNullOrEmpty(root) || root.Length != 3 ||
                !TryGetMountVolumeName(root, out var mountVolumeKey) ||
                !string.Equals(mountVolumeKey, volumeKey, StringComparison.OrdinalIgnoreCase))
                return Reject(CarefulRecycleResult.Fail(
                    CarefulRecycleError.PathUnverifiable, E_FAIL,
                    "drive letter no longer maps to the verified volume"));

            return new PathVerification
            {
                VolumeGuidKey = volumeKey,
                VolumeIdentity = BuildVolumeIdentity(root, volumeKey, identity),
                AuthorizedTarget = new AuthorizedRecycleTarget(canonical, identity, isDirectory),
                PinnedAncestors = pinned,
            };
        }
        catch
        {
            foreach (var handle in pinned) handle.Dispose();
            pinned.Clear();
            throw;
        }
    }

    private static CarefulRecycleResult? VerifyAndPinAncestors(string fullPath, List<SafeFileHandle> pinned)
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

        var failure = PinAncestorDirectory(root, pinned);
        if (failure is not null) return failure;
        var current = root;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            current = Path.Combine(current, segments[i]);
            failure = PinAncestorDirectory(current, pinned);
            if (failure is not null) return failure;
        }
        return null;
    }

    private static CarefulRecycleResult? PinAncestorDirectory(string path, List<SafeFileHandle> pinned)
    {
        var handle = CreateFileW(
            path, FILE_READ_ATTRIBUTES | FILE_TRAVERSE | SYNCHRONIZE, FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            return error is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND
                ? CarefulRecycleResult.Fail(
                    CarefulRecycleError.NotFound, HRESULT_FILE_NOT_FOUND,
                    $"ancestor directory '{path}' does not exist")
                : CarefulRecycleResult.Fail(
                    CarefulRecycleError.PathUnverifiable, E_FAIL,
                    $"cannot open ancestor directory '{path}' for verification (Win32 {error})");
        }
        if (!TryQueryAttributeTag(handle, out var attributes, out var attributeError))
        {
            handle.Dispose();
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.PathUnverifiable, E_FAIL,
                $"cannot read ancestor attributes for '{path}' (Win32 {attributeError})");
        }
        if ((attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        {
            handle.Dispose();
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.ReparsePoint, E_FAIL,
                $"ancestor directory '{path}' is a reparse point or junction");
        }
        if ((attributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
        {
            handle.Dispose();
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.InvalidPath, E_INVALIDARG,
                $"ancestor '{path}' is not a directory");
        }
        pinned.Add(handle);
        return null;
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

    private static bool TryQueryFileId(SafeFileHandle handle, out RecycleFileIdentity identity, out int error)
    {
        if (!GetFileInformationByHandleExId(
                handle, FileIdInfoClass, out var info, (uint)Marshal.SizeOf<FileIdInfoRaw>()))
        {
            error = Marshal.GetLastWin32Error();
            identity = default;
            return false;
        }
        error = 0;
        identity = new RecycleFileIdentity(info.VolumeSerialNumber, info.FileIdLow, info.FileIdHigh);
        return true;
    }

    internal static bool ValidatePreDeleteTargetPath(
        string? displayPath, AuthorizedRecycleTarget authorized, out string detail)
    {
        detail = "";
        var normalizedDisplay = NormalizeFinalPath(displayPath);
        if (normalizedDisplay is null)
        {
            detail = "PreDeleteItem target path is unavailable or not a local drive path; recycle aborted.";
            return false;
        }
        if (!string.Equals(normalizedDisplay, authorized.CanonicalPath, StringComparison.OrdinalIgnoreCase))
        {
            detail = "PreDeleteItem display path does not match the authorized target; recycle aborted.";
            return false;
        }

        using var handle = CreateFileW(
            normalizedDisplay, FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            detail = $"PreDeleteItem target could not be opened for verification (Win32 {error}); recycle aborted.";
            return false;
        }
        if (!TryQueryAttributeTag(handle, out var attributes, out var attributeError))
        {
            detail = $"PreDeleteItem target attributes could not be read (Win32 {attributeError}); recycle aborted.";
            return false;
        }
        if ((attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        {
            detail = "PreDeleteItem target is a reparse point; recycle aborted.";
            return false;
        }
        if (((attributes & FILE_ATTRIBUTE_DIRECTORY) != 0) != authorized.IsDirectory)
        {
            detail = "PreDeleteItem target type changed since authorization; recycle aborted.";
            return false;
        }
        var canonical = NormalizeFinalPath(GetFinalPathName(handle, VOLUME_NAME_DOS | FILE_NAME_NORMALIZED));
        if (canonical is null ||
            !string.Equals(canonical, authorized.CanonicalPath, StringComparison.OrdinalIgnoreCase))
        {
            detail = $"PreDeleteItem canonical path '{canonical ?? "<null>"}' does not match the authorized target; recycle aborted.";
            return false;
        }
        if (!TryQueryFileId(handle, out var identity, out var identityError))
        {
            detail = $"PreDeleteItem target identity could not be read (Win32 {identityError}); recycle aborted.";
            return false;
        }
        if (identity != authorized.Identity)
        {
            detail = "PreDeleteItem target file identity does not match the authorized target; recycle aborted.";
            return false;
        }
        return true;
    }

#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
    internal static AuthorizedRecycleTarget? CreateAuthorizedTargetForTest(
        string path, out CarefulRecycleResult? failure)
    {
        var normalized = PathScope.Normalize(path);
        if (normalized is null)
        {
            failure = CarefulRecycleResult.Fail(
                CarefulRecycleError.InvalidPath, E_INVALIDARG, "path is not a valid fully qualified drive path");
            return null;
        }
        using var verification = VerifyTargetPath(normalized);
        failure = verification.Failure;
        return verification.Failure is null ? verification.AuthorizedTarget : null;
    }
#endif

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

    private static CleanVolumeIdentity? BuildVolumeIdentity(string root, string volumeGuidKey, RecycleFileIdentity identity)
    {
        var rootPath = VolumeSpaceSampler.NormalizeRoot(root);
        if (rootPath is null || string.IsNullOrWhiteSpace(volumeGuidKey)) return null;
        // FILE_ID_INFO carries a 64-bit volume serial; the low 32 bits match
        // GetVolumeInformation and the volume probe's SerialNumber.
        var serial = (uint)(identity.VolumeSerialNumber & uint.MaxValue);
        if (serial == 0) return null;
        var key = volumeGuidKey.Trim().TrimEnd('\\');
        if (key.StartsWith(@"\\?\Volume", StringComparison.OrdinalIgnoreCase)) { }
        else if (key.StartsWith('{') && key.EndsWith('}')) key = @"\\?\Volume" + key;
        else return null;
        return new CleanVolumeIdentity(rootPath, key, serial);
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
        string canonicalPath, string volumeGuidKey, long targetBytes)
    {
        RecycleVolumePolicyProbe? probe;
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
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
        if (probe.NoRecycleFiles != 0)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.RecycleBinDisabled, E_FAIL,
                $"Recycle Bin is disabled by group policy (NoRecycleFiles != 0); {RecycleUnavailableDetail}");
        if (probe.MaxCapacityMb <= 0)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.RecycleBinCapacityExceeded, E_FAIL,
                $"Recycle Bin capacity is zero or unset (MaxCapacity == 0); {RecycleUnavailableDetail}");
        var capacityBytes = (long)probe.MaxCapacityMb * 1024L * 1024L;
        var root = Path.GetPathRoot(canonicalPath);
        long usedBytes;
        var usageHResult = E_FAIL;
        if (string.IsNullOrEmpty(root) || root.Length != 3 ||
            !TryQueryRecycleBinUsedBytes(root, out usedBytes, out usageHResult) || usedBytes < 0)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.RecycleBinPolicyUnverifiable, E_FAIL,
                $"Recycle Bin current usage could not be verified (HRESULT 0x{usageHResult:X8}); {RecycleUnavailableDetail}");
        if (targetBytes >= capacityBytes || usedBytes > capacityBytes ||
            targetBytes > capacityBytes - usedBytes)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.RecycleBinCapacityExceeded, E_FAIL,
                $"target size {targetBytes} bytes with Recycle Bin used {usedBytes} bytes exceeds capacity " +
                $"{probe.MaxCapacityMb} MB; {RecycleUnavailableDetail}");
        return null;
    }

    private static bool TryQueryRecycleBinUsedBytes(string volumeRoot, out long usedBytes, out int hresult)
    {
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
        if (TestRecycleBinUsageProbe is { } probe)
        {
            var testResult = probe(volumeRoot);
            if (testResult is null)
            {
                usedBytes = 0;
                hresult = E_FAIL;
                return false;
            }
            usedBytes = testResult.UsedBytes;
            hresult = testResult.HResult;
            return testResult.Success;
        }
#endif
        var usage = RecycleBin.Query(volumeRoot, out hresult);
        usedBytes = usage?.Bytes ?? 0;
        return usage.HasValue && usedBytes >= 0;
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
        if (!TryReadNoRecycleFilesPolicy(out var noRecycleFiles)) return null;
        return new RecycleVolumePolicyProbe(
            driveType, policy.Value.NukeOnDelete, policy.Value.MaxCapacityMb, noRecycleFiles);
    }

    internal delegate bool ReadHivePolicy(RegistryKey hive, out int value);

    internal static bool TryReadNoRecycleFilesPolicy(out int noRecycleFiles, ReadHivePolicy? read = null)
    {
        read ??= TryReadNoRecycleFilesFromHive;
        noRecycleFiles = 0;
        if (!read(Registry.CurrentUser, out var userValue) ||
            !read(Registry.LocalMachine, out var machineValue))
            return false;
        noRecycleFiles = userValue != 0 ? userValue : machineValue;
        return true;
    }

    private static bool TryReadNoRecycleFilesFromHive(RegistryKey hive, out int value)
    {
        value = 0;
        try
        {
            using var key = hive.OpenSubKey(ExplorerPolicyKeyPath, writable: false);
            if (key is null) return true;
            if (key.GetValue("NoRecycleFiles", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is null)
                return true;
            if (!TryReadRegistryDword(key, "NoRecycleFiles", out var raw)) return false;
            value = raw == 0 ? 0 : 1;
            return true;
        }
        catch (Exception e) when (e is SecurityException or IOException or UnauthorizedAccessException
                                     or ObjectDisposedException)
        {
            return false;
        }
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

    private static SafeFileHandle OpenForMeasurement(string path) =>
        CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING,
            FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);

    private static bool TryMeasureTargetBytes(string canonicalPath, SafeFileHandle? file, out long bytes, out string detail)
    {
        bytes = 0;
        detail = "";
        try
        {
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
            TestMeasurementStarted?.Invoke(canonicalPath);
#endif
            if (file is not null)
            {
                bytes = RandomAccess.GetLength(file);
                return true;
            }
            var pending = new Stack<string>();
            pending.Push(canonicalPath);
            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Cannot measure a redirected directory.");
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory, "*", new EnumerationOptions
                {
                    AttributesToSkip = 0,
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = false,
                }))
                {
                    var entryAttributes = File.GetAttributes(entry);
                    if ((entryAttributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Cannot verify a reparse point inside the directory.");
                    if ((entryAttributes & FileAttributes.Directory) != 0)
                    {
                        pending.Push(entry);
                        continue;
                    }
                    using var child = OpenForMeasurement(entry);
                    if (child.IsInvalid || !TryQueryAttributeTag(child, out var attributes, out _) ||
                        (attributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) != 0)
                        throw new IOException("Cannot verify a child file or exclude active writers.");
                    bytes = checked(bytes + RandomAccess.GetLength(child));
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
                        var sink = new RecycleProgressSink("", null);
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

    private static CarefulRecycleResult RecycleOnSta(
        string normalizedPath, AuthorizedRecycleTarget authorizedTarget,
        Func<CarefulRecycleResult?> checkPolicyAndUsage)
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

                var sink = new RecycleProgressSink(normalizedPath, authorizedTarget);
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

                // DeleteItem only queued the request. Recheck after COM setup.
                var gateFailure = checkPolicyAndUsage();
                if (gateFailure is not null) return gateFailure;
                var performHr = operation.PerformOperations();
                var abortedHr = operation.GetAnyOperationsAborted(out var aborted);

                if (sink.PreDeleteError != CarefulRecycleError.None)
                {
                    return CarefulRecycleResult.Fail(
                        sink.PreDeleteError, sink.PreDeleteHResult, sink.Detail);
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
                try { if (advised) operation.Unadvise(cookie); }
                finally
                {
                    try { ReleaseCom(item); }
                    finally { ReleaseCom(operation); }
                }
            }
        }
        finally
        {
            if (initialized) CoUninitialize();
        }
    }

#if PURGE_CONSOLE_TEST
    internal static StaQueue Worker { get; set; } = new();
#else
    private static readonly StaQueue Worker = new();
#endif
    static CarefulRecycleAdapter()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown(TimeSpan.FromSeconds(5));
    }

    /// Stops accepting new operations. A timeout leaves the worker draining,
    /// and callers may wait again without replaying accepted operations.
    public static bool Shutdown(TimeSpan timeout) => Worker.Shutdown(timeout);

    private static T RunOnSta<T>(Func<T> action) => Worker.Enqueue(action).GetAwaiter().GetResult();

    // Idle retirement and enqueue share one lock so an accepted operation always has a worker.
    internal sealed class StaQueue(int idleMilliseconds = 30000) : IDisposable
    {
        private readonly Queue<Action> pending = new();
        private Thread? thread;
        private bool stopping;

#if PURGE_CONSOLE_TEST
        internal int PendingCount { get { lock (pending) return pending.Count; } }
#endif
        internal bool IsRunning { get { lock (pending) return thread != null; } }
        internal bool IsStopping { get { lock (pending) return stopping; } }

        internal Task<T> Enqueue<T>(Func<T> action)
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (pending)
            {
                ObjectDisposedException.ThrowIf(stopping, this);
                if (thread == Thread.CurrentThread) throw new InvalidOperationException("Recursive recycle request.");
                if (thread is null)
                {
                    var worker = new Thread(Drain) { IsBackground = true, Name = "Purge-CarefulRecycle" };
                    worker.SetApartmentState(ApartmentState.STA);
                    worker.Start();
                    thread = worker;
                }
                pending.Enqueue(() =>
                {
                    try { completion.SetResult(action()); }
                    catch (Exception e) { completion.SetException(e); }
                });
                Monitor.Pulse(pending);
            }
            return completion.Task;
        }

        private void Drain()
        {
            while (true)
            {
                Action next;
                lock (pending)
                {
                    while (pending.Count == 0)
                    {
                        if (stopping || (!Monitor.Wait(pending, idleMilliseconds) && pending.Count == 0))
                        {
                            thread = null;
                            return;
                        }
                    }
                    next = pending.Dequeue();
                }
                next();
            }
        }

        public void Dispose() => Shutdown(Timeout.InfiniteTimeSpan);

        internal bool Shutdown(TimeSpan timeout)
        {
            Thread? worker;
            lock (pending)
            {
                stopping = true;
                worker = thread;
                Monitor.Pulse(pending);
            }
            return worker is null || (worker != Thread.CurrentThread && worker.Join(timeout));
        }
    }

    private static void ReleaseCom(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
    }

    private static string? TryGetShellItemPath(IntPtr shellItemPointer, uint sigdnName)
    {
        object? wrapper = null;
        try
        {
            wrapper = Marshal.GetObjectForIUnknown(shellItemPointer);
            if (wrapper is not IShellItem item) return null;
            var hr = item.GetDisplayName(sigdnName, out var namePointer);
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
        private readonly AuthorizedRecycleTarget? _authorizedTarget;

        public RecycleProgressSink(string originalPath, AuthorizedRecycleTarget? authorizedTarget)
        {
            _originalPath = originalPath;
            _authorizedTarget = authorizedTarget;
        }

        public CarefulRecycleError PreDeleteError { get; private set; }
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
                PreDeleteError = CarefulRecycleError.PreDeleteRecycleFlagMissing;
                PreDeleteHResult = E_ABORT;
                Detail = $"PreDeleteItem flags 0x{dwFlags:X8} lack TSF_DELETE_RECYCLE_IF_POSSIBLE; recycle aborted.";
                return E_ABORT;
            }
            var displayPath = psiItem == IntPtr.Zero ? null : TryGetShellItemPath(psiItem, SIGDN_FILESYSPATH);
            var authorizedTarget = _authorizedTarget;
            var detail = "";
            // DeleteItem takes an IShellItem, so the Shell cannot use our verified
            // handle. Denying delete sharing through the move would block the Shell.
            // Keep identity verification last. Ancestors stay pinned, but the
            // target can still be replaced after this callback.
            var verified = authorizedTarget is not null &&
                ValidatePreDeleteTargetPath(displayPath, authorizedTarget, out detail);
            if (!verified)
            {
                PreDeleteError = CarefulRecycleError.PreDeleteTargetMismatch;
                PreDeleteHResult = E_ABORT;
                Detail = detail.Length > 0
                    ? detail
                    : "PreDeleteItem could not verify the target identity; recycle aborted.";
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
            var recycledPath = TryGetShellItemPath(psiNewlyCreated, SIGDN_DESKTOPABSOLUTEPARSING);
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

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfoRaw
    {
        public ulong VolumeSerialNumber;
        public ulong FileIdLow;
        public ulong FileIdHigh;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool GetFileInformationByHandleExAttributeTag(
        SafeFileHandle hFile, int fileInformationClass, out FileAttributeTagInfoRaw lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool GetFileInformationByHandleExId(
        SafeFileHandle hFile, int fileInformationClass, out FileIdInfoRaw lpFileInformation,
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
