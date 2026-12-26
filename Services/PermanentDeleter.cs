using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PurgeWin.Models;

namespace PurgeWin.Services;

public enum PermanentLeafStatus
{
    Deleted,
    Missing,
    SkippedReparsePoint,
    SkippedOffline,
    SkippedAttributeFailure,
    SkippedReadOnly,
    SkippedHardLink,
    SkippedDeletePending,
    SkippedTooYoung,
    SkippedChanged,
    SkippedParentChanged,
    SharingSkipped,
    AccessDenied,
    EnumerationError,
    LimitExceeded,
    TimedOut,
    Cancelled,
    DeletePending,
    ReplacedAfterDelete,
    UnknownState,
    Failed,
}

public enum PermanentDirectoryStatus
{
    Removed,
    Missing,
    SkippedReparsePoint,
    SkippedOffline,
    SkippedAttributeFailure,
    SkippedReadOnly,
    SkippedDeletePending,
    SkippedChanged,
    SkippedParentChanged,
    SkippedNotEmpty,
    SharingSkipped,
    AccessDenied,
    EnumerationError,
    DeletePending,
    ReplacedAfterDelete,
    UnknownState,
    Failed,
}

public enum PermanentIssueKind
{
    InvalidTarget,
    AuthorizationRejected,
    TargetChanged,
    VolumeChanged,
    PreflightSkipped,
    UnexpectedEntry,
    EnumerationError,
    LimitExceeded,
    TimedOut,
    Cancelled,
    NativeError,
}

public sealed record PermanentLeafOutcome(
    ImmutableArray<string> RelativeSegments,
    PermanentLeafStatus Status,
    long Length = 0,
    int? NativeError = null,
    bool NativeErrorIsNtStatus = false,
    string? Detail = null)
{
    public string RelativePath => string.Join("\\", RelativeSegments);
}

public sealed record PermanentDirectoryOutcome(
    ImmutableArray<string> RelativeSegments,
    PermanentDirectoryStatus Status,
    int? NativeError = null,
    bool NativeErrorIsNtStatus = false,
    string? Detail = null)
{
    public string RelativePath => string.Join("\\", RelativeSegments);
}

public sealed record PermanentIssue(
    PermanentIssueKind Kind,
    ImmutableArray<string> RelativeSegments,
    PermanentLeafStatus? Status = null,
    int? NativeError = null,
    bool NativeErrorIsNtStatus = false,
    string? Detail = null)
{
    public string RelativePath => string.Join("\\", RelativeSegments);
}

public sealed record PermanentInventoryLeaf(
    ImmutableArray<string> RelativeSegments,
    NtfsFileIdentity Identity,
    long CreationTimeUtcTicks,
    long LastWriteTimeUtcTicks,
    long Length,
    uint Attributes)
{
    public string RelativePath => string.Join("\\", RelativeSegments);
}

public sealed record PermanentInventoryDirectory(
    ImmutableArray<string> RelativeSegments,
    NtfsFileIdentity Identity,
    long CreationTimeUtcTicks)
{
    public string RelativePath => string.Join("\\", RelativeSegments);
}

public sealed record PermanentInventorySkip(
    ImmutableArray<string> RelativeSegments,
    bool IsDirectory,
    PermanentLeafStatus Status,
    int? NativeError = null,
    bool NativeErrorIsNtStatus = false,
    string? Detail = null)
{
    public string RelativePath => string.Join("\\", RelativeSegments);
}

public sealed class PermanentInventory
{
    internal PermanentInventory(
        string targetPath,
        string volumeGuid,
        ulong volumeSerialNumber,
        NtfsFileIdentity targetIdentity,
        long targetCreationTimeUtcTicks,
        long referenceTimeUtcTicks,
        long minimumAgeTicks,
        ImmutableArray<PermanentInventoryLeaf> leaves,
        ImmutableArray<PermanentInventoryDirectory> directories,
        ImmutableArray<PermanentInventorySkip> skipped,
        string fingerprint)
    {
        TargetPath = targetPath;
        VolumeGuid = volumeGuid;
        VolumeSerialNumber = volumeSerialNumber;
        TargetIdentity = targetIdentity;
        TargetCreationTimeUtcTicks = targetCreationTimeUtcTicks;
        ReferenceTimeUtcTicks = referenceTimeUtcTicks;
        MinimumAgeTicks = minimumAgeTicks;
        Leaves = leaves;
        Directories = directories;
        Skipped = skipped;
        Fingerprint = fingerprint;
    }

    public string TargetPath { get; }
    public string VolumeGuid { get; }
    public ulong VolumeSerialNumber { get; }
    public NtfsFileIdentity TargetIdentity { get; }
    public long TargetCreationTimeUtcTicks { get; }
    public long ReferenceTimeUtcTicks { get; }
    public long MinimumAgeTicks { get; }
    public TimeSpan MinimumAge => TimeSpan.FromTicks(MinimumAgeTicks);
    public ImmutableArray<PermanentInventoryLeaf> Leaves { get; }
    public ImmutableArray<PermanentInventoryDirectory> Directories { get; }
    public ImmutableArray<PermanentInventorySkip> Skipped { get; }
    public string Fingerprint { get; }
}

public sealed record PermanentInspectOptions
{
    public TimeSpan MinimumAge { get; init; }
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
    public int EntryLimit { get; init; } = 100_000;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);
    public int MaxDepth { get; init; } = 128;
}

public sealed class PermanentInspectResult
{
    private PermanentInspectResult(PermanentInventory? inventory, PermanentIssue? failure)
    {
        Inventory = inventory;
        Failure = failure;
    }

    public bool Success => Inventory is not null;
    public PermanentInventory? Inventory { get; }
    public PermanentIssue? Failure { get; }

    internal static PermanentInspectResult Ok(PermanentInventory inventory) => new(inventory, null);

    internal static PermanentInspectResult Fail(PermanentIssue failure) => new(null, failure);
}

public sealed record PermanentExecutionState(
    CleanupOrigin Origin,
    CleanupMode Mode,
    long ModeRevision,
    PathScope? Scope,
    int CategoryVersion,
    EdgeIdleState EdgeIdleState,
    string? SelectionFingerprint,
    string? ExclusionFingerprint = null);

public sealed record PermanentDeleteOptions
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);
    public Action<PermanentDeleteEvent>? Progress { get; init; }
}

public enum PermanentDeleteEventKind
{
    Leaf,
    Directory,
}

public sealed record PermanentDeleteEvent(
    PermanentDeleteEventKind Kind,
    PermanentLeafOutcome? Leaf = null,
    PermanentDirectoryOutcome? Directory = null);

public sealed class PermanentDeleteOutcome
{
    internal PermanentDeleteOutcome(
        bool authorizationRejected,
        bool cancelled,
        bool timedOut,
        bool mayBePartial,
        ImmutableArray<PermanentLeafOutcome> leaves,
        ImmutableArray<PermanentDirectoryOutcome> directories,
        ImmutableArray<PermanentIssue> issues)
    {
        AuthorizationRejected = authorizationRejected;
        Cancelled = cancelled;
        TimedOut = timedOut;
        MayBePartial = mayBePartial;
        Leaves = leaves;
        Directories = directories;
        Issues = issues;
        DeletedCount = leaves.Count(leaf => leaf.Status == PermanentLeafStatus.Deleted);
        CommittedCount = leaves.Count(leaf => leaf.Status is
            PermanentLeafStatus.Deleted or PermanentLeafStatus.DeletePending or
            PermanentLeafStatus.ReplacedAfterDelete or PermanentLeafStatus.UnknownState);
        DeletedBytes = leaves.Where(leaf => leaf.Status == PermanentLeafStatus.Deleted).Sum(leaf => leaf.Length);
        SkippedCount = leaves.Count(leaf => IsSkipped(leaf.Status));
        FailedCount = leaves.Count(leaf => IsFailed(leaf.Status));
    }

    public bool AuthorizationRejected { get; }
    public bool Cancelled { get; }
    public bool TimedOut { get; }
    public bool MayBePartial { get; }
    public int DeletedCount { get; }
    public int CommittedCount { get; }
    public long DeletedBytes { get; }
    public int SkippedCount { get; }
    public int FailedCount { get; }
    public ImmutableArray<PermanentLeafOutcome> Leaves { get; }
    public ImmutableArray<PermanentDirectoryOutcome> Directories { get; }
    public ImmutableArray<PermanentIssue> Issues { get; }

    internal static PermanentDeleteOutcome Rejected(string detail) => new(
        authorizationRejected: true,
        cancelled: false,
        timedOut: false,
        mayBePartial: false,
        leaves: [],
        directories: [],
        issues: [new PermanentIssue(PermanentIssueKind.AuthorizationRejected, [], Detail: detail)]);

    private static bool IsSkipped(PermanentLeafStatus status) => status is
        PermanentLeafStatus.Missing or PermanentLeafStatus.SkippedReparsePoint or
        PermanentLeafStatus.SkippedOffline or PermanentLeafStatus.SkippedAttributeFailure or
        PermanentLeafStatus.SkippedReadOnly or PermanentLeafStatus.SkippedHardLink or
        PermanentLeafStatus.SkippedDeletePending or PermanentLeafStatus.SkippedTooYoung or
        PermanentLeafStatus.SkippedChanged or PermanentLeafStatus.SkippedParentChanged or
        PermanentLeafStatus.SharingSkipped or PermanentLeafStatus.Cancelled;

    private static bool IsFailed(PermanentLeafStatus status) => status is
        PermanentLeafStatus.AccessDenied or PermanentLeafStatus.EnumerationError or
        PermanentLeafStatus.LimitExceeded or PermanentLeafStatus.TimedOut or PermanentLeafStatus.Failed;
}

/// Handle-based permanent deletion engine. Execution only accepts a
/// single-use PermanentPolicy.ApprovedPermanentPlan and the leaf inventory
/// captured before approval; there is no bare-path entry point. Every leaf is
/// opened relative to its verified parent directory handle, checked against
/// the inventory identity, and deleted on that same handle.
public static class PermanentDeleter
{
    public static PermanentInspectResult Inspect(
        string? targetPath, PermanentInspectOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new PermanentInspectOptions();
        if (options.EntryLimit <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "EntryLimit must be positive.");
        if (options.MaxDepth <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxDepth must be positive.");
        if (options.Timeout < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "Timeout cannot be negative.");
        if (options.MinimumAge < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "MinimumAge cannot be negative.");
        if (cancellationToken.IsCancellationRequested)
            return PermanentInspectResult.Fail(new PermanentIssue(PermanentIssueKind.Cancelled, [], Detail: "inspection cancelled"));

        using var timeoutCts = options.Timeout > TimeSpan.Zero ? new CancellationTokenSource(options.Timeout) : null;
        using var linkedCts = timeoutCts is null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        var token = linkedCts.Token;

        PermanentIssue CancelledIssue() => new(
            cancellationToken.IsCancellationRequested ? PermanentIssueKind.Cancelled : PermanentIssueKind.TimedOut,
            [],
            Detail: cancellationToken.IsCancellationRequested ? "inspection cancelled" : "inspection timed out");

        var open = NtfsTree.Open(targetPath, token);
        if (!open.Success)
        {
            if (open.Error == NtfsPathError.Cancelled)
                return PermanentInspectResult.Fail(CancelledIssue());
            return PermanentInspectResult.Fail(new PermanentIssue(
                MapOpenIssueKind(open.Error), [], NativeError: open.NativeError,
                NativeErrorIsNtStatus: open.NativeErrorIsNtStatus, Detail: open.Detail));
        }

        using var tree = open.Tree!;
        long referenceTicks;
        try
        {
            referenceTicks = options.TimeProvider.GetUtcNow().UtcDateTime.ToFileTimeUtc();
        }
        catch (ArgumentOutOfRangeException)
        {
            return PermanentInspectResult.Fail(new PermanentIssue(
                PermanentIssueKind.InvalidTarget, [], Detail: "time provider returned an invalid UTC time"));
        }

        var leaves = new List<PermanentInventoryLeaf>();
        var directories = new List<PermanentInventoryDirectory>();
        var skipped = new List<PermanentInventorySkip>();
        var entryCount = 0;
        PermanentIssue? abort = null;

        void Walk(SafeFileHandle directoryHandle, ImmutableArray<string> relative, int depth)
        {
            if (abort is not null) return;
            if (token.IsCancellationRequested)
            {
                abort = CancelledIssue();
                return;
            }
            var remaining = options.EntryLimit - entryCount;
            if (remaining <= 0)
            {
                abort = new PermanentIssue(
                    PermanentIssueKind.LimitExceeded, relative,
                    Detail: $"entry limit {options.EntryLimit} exceeded");
                return;
            }
            var enumeration = tree.Enumerate(directoryHandle, token, remaining);
            if (!enumeration.Success)
            {
                if (enumeration.Cancelled)
                {
                    abort = CancelledIssue();
                    return;
                }
                if (enumeration.LimitExceeded)
                {
                    abort = new PermanentIssue(
                        PermanentIssueKind.LimitExceeded, relative,
                        Detail: $"entry limit {options.EntryLimit} exceeded");
                    return;
                }
                var issue = new PermanentIssue(
                    PermanentIssueKind.EnumerationError, relative,
                    NativeError: enumeration.Win32Error, Detail: enumeration.Detail);
                if (depth == 0)
                {
                    abort = issue;
                    return;
                }
                skipped.Add(new PermanentInventorySkip(
                    relative, true, PermanentLeafStatus.EnumerationError,
                    enumeration.Win32Error, false, enumeration.Detail));
                return;
            }

            foreach (var entry in enumeration.Entries)
            {
                if (abort is not null) return;
                if (token.IsCancellationRequested)
                {
                    abort = CancelledIssue();
                    return;
                }
                entryCount++;
                if (entryCount > options.EntryLimit)
                {
                    abort = new PermanentIssue(
                        PermanentIssueKind.LimitExceeded, relative,
                        Detail: $"entry limit {options.EntryLimit} exceeded");
                    return;
                }
                var childRelative = relative.Add(entry.Name);
                if ((entry.Attributes & NtfsNative.FILE_ATTRIBUTE_REPARSE_POINT) != 0 || entry.ReparsePointTag != 0)
                {
                    skipped.Add(new PermanentInventorySkip(
                        childRelative, entry.IsDirectory, PermanentLeafStatus.SkippedReparsePoint,
                        Detail: "reparse point"));
                    continue;
                }
                if ((entry.Attributes & NtfsNative.OfflineMask) != 0)
                {
                    skipped.Add(new PermanentInventorySkip(
                        childRelative, entry.IsDirectory, PermanentLeafStatus.SkippedOffline,
                        Detail: "offline or cloud placeholder"));
                    continue;
                }
                if (!entry.IsDirectory)
                {
                    leaves.Add(new PermanentInventoryLeaf(
                        childRelative, entry.Identity, entry.CreationTimeUtcTicks,
                        entry.LastWriteTimeUtcTicks, entry.Length, entry.Attributes));
                    continue;
                }
                if (depth + 1 > options.MaxDepth)
                {
                    skipped.Add(new PermanentInventorySkip(
                        childRelative, true, PermanentLeafStatus.LimitExceeded,
                        Detail: $"maximum depth {options.MaxDepth} exceeded"));
                    continue;
                }

                var attempt = NtfsTree.OpenChildDirectory(directoryHandle, entry.Name, forDelete: false);
                if (!attempt.Success)
                {
                    skipped.Add(new PermanentInventorySkip(
                        childRelative, true, MapOpenAttemptToLeafStatus(attempt.NtStatus),
                        attempt.NtStatus, true,
                        $"opening directory failed with NTSTATUS 0x{attempt.NtStatus:X8}"));
                    continue;
                }
                var childHandle = attempt.Handle!;
                try
                {
                    if (!NtfsTree.TryQueryBasic(childHandle, out var basic, out var basicError))
                    {
                        skipped.Add(new PermanentInventorySkip(
                            childRelative, true, PermanentLeafStatus.SkippedAttributeFailure,
                            basicError, false, $"FileBasicInfo failed (Win32 {basicError})"));
                        continue;
                    }
                    if ((basic.Attributes & NtfsNative.FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                    {
                        skipped.Add(new PermanentInventorySkip(
                            childRelative, true, PermanentLeafStatus.SkippedReparsePoint,
                            Detail: "reparse point"));
                        continue;
                    }
                    if ((basic.Attributes & NtfsNative.OfflineMask) != 0)
                    {
                        skipped.Add(new PermanentInventorySkip(
                            childRelative, true, PermanentLeafStatus.SkippedOffline,
                            Detail: "offline or cloud placeholder"));
                        continue;
                    }
                    if (!NtfsTree.TryQueryStandard(childHandle, out var standard, out var standardError))
                    {
                        skipped.Add(new PermanentInventorySkip(
                            childRelative, true, PermanentLeafStatus.SkippedAttributeFailure,
                            standardError, false, $"FileStandardInfo failed (Win32 {standardError})"));
                        continue;
                    }
                    if (!standard.Directory)
                    {
                        skipped.Add(new PermanentInventorySkip(
                            childRelative, true, PermanentLeafStatus.SkippedChanged,
                            Detail: "entry is no longer a directory"));
                        continue;
                    }
                    if (standard.DeletePending)
                    {
                        skipped.Add(new PermanentInventorySkip(
                            childRelative, true, PermanentLeafStatus.SkippedDeletePending,
                            Detail: "directory is delete pending"));
                        continue;
                    }
                    if (!NtfsTree.TryQueryId(childHandle, out var id, out var idError))
                    {
                        skipped.Add(new PermanentInventorySkip(
                            childRelative, true, PermanentLeafStatus.SkippedAttributeFailure,
                            idError, false, $"FileIdInfo failed (Win32 {idError})"));
                        continue;
                    }
                    if (id.VolumeSerialNumber != tree.VolumeSerialNumber)
                    {
                        skipped.Add(new PermanentInventorySkip(
                            childRelative, true, PermanentLeafStatus.SkippedChanged,
                            Detail: "directory volume changed"));
                        continue;
                    }
                    if (id.FileId != entry.Identity.FileId ||
                        basic.CreationTimeUtcTicks != entry.CreationTimeUtcTicks)
                    {
                        skipped.Add(new PermanentInventorySkip(
                            childRelative, true, PermanentLeafStatus.SkippedChanged,
                            Detail: "directory identity changed during inspection"));
                        continue;
                    }
                    directories.Add(new PermanentInventoryDirectory(
                        childRelative, id, basic.CreationTimeUtcTicks));
                    Walk(childHandle, childRelative, depth + 1);
                }
                finally
                {
                    childHandle.Dispose();
                }
            }
        }

        Walk(tree.Target.Handle, ImmutableArray<string>.Empty, 0);
        if (abort is not null) return PermanentInspectResult.Fail(abort);

        var sortedLeaves = SortByRelativePath(leaves, leaf => leaf.RelativeSegments);
        var sortedDirectories = SortByRelativePath(directories, directory => directory.RelativeSegments);
        var sortedSkipped = SortByRelativePath(skipped, skip => skip.RelativeSegments);
        var fingerprint = ComputeInventoryFingerprint(
            tree.TargetPath, tree.VolumeGuid, tree.VolumeSerialNumber, tree.TargetIdentity,
            tree.TargetCreationTimeUtcTicks, referenceTicks, options.MinimumAge.Ticks,
            sortedLeaves, sortedDirectories, sortedSkipped);
        var inventory = new PermanentInventory(
            tree.TargetPath, tree.VolumeGuid, tree.VolumeSerialNumber, tree.TargetIdentity,
            tree.TargetCreationTimeUtcTicks, referenceTicks, options.MinimumAge.Ticks,
            sortedLeaves, sortedDirectories, sortedSkipped, fingerprint);
        return PermanentInspectResult.Ok(inventory);
    }

    public static PermanentDeleteOutcome Execute(
        PermanentPolicy.ApprovedPermanentPlan plan,
        PermanentInventory precheckedLeaves,
        PermanentExecutionState state,
        PermanentDeleteOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(precheckedLeaves);
        ArgumentNullException.ThrowIfNull(state);
        options ??= new PermanentDeleteOptions();
        if (options.Timeout < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "Timeout cannot be negative.");
        if (state.Mode != CleanupMode.Safe || !IsInteractiveOrigin(state.Origin))
            return PermanentDeleteOutcome.Rejected("cleanup mode or origin cannot authorize permanent deletion");

        var normalizedTarget = PathScope.Normalize(plan.TargetPath);
        var normalizedInventoryTarget = PathScope.Normalize(precheckedLeaves.TargetPath);
        if (normalizedTarget is null || normalizedInventoryTarget is null ||
            !normalizedTarget.Equals(normalizedInventoryTarget, StringComparison.OrdinalIgnoreCase))
            return PermanentDeleteOutcome.Rejected("inventory target does not match the approved plan");

        var exclusionFingerprint = state.ExclusionFingerprint ??
            PermanentPolicy.ComputeExclusionFingerprint(state.Scope?.Excluded);
        if (!plan.TryConsume(
                state.ModeRevision, state.Scope, state.CategoryVersion, state.EdgeIdleState,
                state.SelectionFingerprint, exclusionFingerprint, precheckedLeaves.Fingerprint))
            return PermanentDeleteOutcome.Rejected("plan is expired, switched, mismatched or already consumed");

        using var run = new ExecutionRun(plan, precheckedLeaves, options, cancellationToken);
        return run.Run();
    }

    private static bool IsInteractiveOrigin(CleanupOrigin origin) => origin is
        CleanupOrigin.InteractiveCleanHome or CleanupOrigin.InteractiveAppCaches or
        CleanupOrigin.InteractiveDevTools;

    private static PermanentIssueKind MapOpenIssueKind(NtfsPathError error) => error switch
    {
        NtfsPathError.Cancelled => PermanentIssueKind.Cancelled,
        NtfsPathError.VolumeChanged => PermanentIssueKind.VolumeChanged,
        NtfsPathError.IdentityMismatch or NtfsPathError.ReparsePoint or NtfsPathError.Offline or
            NtfsPathError.NotFound or NtfsPathError.NotDirectory or NtfsPathError.DeletePending or
            NtfsPathError.AmbiguousName => PermanentIssueKind.TargetChanged,
        NtfsPathError.Empty or NtfsPathError.RelativePath or NtfsPathError.UncOrDevicePath or
            NtfsPathError.AlternateDataStream or NtfsPathError.InvalidSegment or
            NtfsPathError.TraversalSegment or NtfsPathError.ReservedDeviceName or
            NtfsPathError.ProtectedLocation or NtfsPathError.SystemLocation or
            NtfsPathError.InsideApplication or NtfsPathError.DriveUnavailable or
            NtfsPathError.NotFixedDrive or NtfsPathError.NotNtfs or
            NtfsPathError.VolumeGuidUnavailable => PermanentIssueKind.InvalidTarget,
        _ => PermanentIssueKind.NativeError,
    };

    private static PermanentLeafStatus MapOpenAttemptToLeafStatus(int status) => status switch
    {
        NtfsNative.STATUS_SHARING_VIOLATION or NtfsNative.STATUS_FILE_LOCK_CONFLICT =>
            PermanentLeafStatus.SharingSkipped,
        NtfsNative.STATUS_ACCESS_DENIED or NtfsNative.STATUS_CANNOT_DELETE =>
            PermanentLeafStatus.AccessDenied,
        NtfsNative.STATUS_OBJECT_NAME_NOT_FOUND or NtfsNative.STATUS_NO_SUCH_FILE or
            NtfsNative.STATUS_OBJECT_PATH_NOT_FOUND => PermanentLeafStatus.Missing,
        NtfsNative.STATUS_DELETE_PENDING => PermanentLeafStatus.SkippedDeletePending,
        NtfsNative.STATUS_FILE_IS_A_DIRECTORY or NtfsNative.STATUS_NOT_A_DIRECTORY =>
            PermanentLeafStatus.SkippedChanged,
        _ => PermanentLeafStatus.Failed,
    };

    private static PermanentDirectoryStatus MapOpenAttemptToDirectoryStatus(int status) => status switch
    {
        NtfsNative.STATUS_SHARING_VIOLATION or NtfsNative.STATUS_FILE_LOCK_CONFLICT =>
            PermanentDirectoryStatus.SharingSkipped,
        NtfsNative.STATUS_ACCESS_DENIED or NtfsNative.STATUS_CANNOT_DELETE =>
            PermanentDirectoryStatus.AccessDenied,
        NtfsNative.STATUS_OBJECT_NAME_NOT_FOUND or NtfsNative.STATUS_NO_SUCH_FILE or
            NtfsNative.STATUS_OBJECT_PATH_NOT_FOUND => PermanentDirectoryStatus.Missing,
        NtfsNative.STATUS_DELETE_PENDING => PermanentDirectoryStatus.SkippedDeletePending,
        NtfsNative.STATUS_FILE_IS_A_DIRECTORY or NtfsNative.STATUS_NOT_A_DIRECTORY =>
            PermanentDirectoryStatus.SkippedChanged,
        _ => PermanentDirectoryStatus.Failed,
    };

    private static PermanentLeafStatus MapSetDispositionError(int win32Error) => win32Error switch
    {
        NtfsNative.ERROR_SHARING_VIOLATION or NtfsNative.ERROR_LOCK_VIOLATION =>
            PermanentLeafStatus.SharingSkipped,
        NtfsNative.ERROR_ACCESS_DENIED => PermanentLeafStatus.AccessDenied,
        NtfsNative.ERROR_DELETE_PENDING => PermanentLeafStatus.DeletePending,
        _ => PermanentLeafStatus.Failed,
    };

    private static PermanentDirectoryStatus MapSetDispositionErrorToDirectory(int win32Error) => win32Error switch
    {
        NtfsNative.ERROR_SHARING_VIOLATION or NtfsNative.ERROR_LOCK_VIOLATION =>
            PermanentDirectoryStatus.SharingSkipped,
        NtfsNative.ERROR_ACCESS_DENIED => PermanentDirectoryStatus.AccessDenied,
        NtfsNative.ERROR_DIR_NOT_EMPTY => PermanentDirectoryStatus.SkippedNotEmpty,
        NtfsNative.ERROR_DELETE_PENDING => PermanentDirectoryStatus.DeletePending,
        _ => PermanentDirectoryStatus.Failed,
    };

    private static ImmutableArray<T> SortByRelativePath<T>(
        IEnumerable<T> items, Func<T, ImmutableArray<string>> pathSelector)
    {
        var list = items.ToList();
        list.Sort((left, right) =>
        {
            var leftPath = RelativeKey(pathSelector(left));
            var rightPath = RelativeKey(pathSelector(right));
            var comparison = string.Compare(leftPath, rightPath, StringComparison.OrdinalIgnoreCase);
            return comparison != 0 ? comparison : string.CompareOrdinal(leftPath, rightPath);
        });
        return ImmutableArray.CreateRange(list);
    }

    private static string ComputeInventoryFingerprint(
        string targetPath,
        string volumeGuid,
        ulong volumeSerialNumber,
        NtfsFileIdentity targetIdentity,
        long targetCreationTimeUtcTicks,
        long referenceTimeUtcTicks,
        long minimumAgeTicks,
        ImmutableArray<PermanentInventoryLeaf> leaves,
        ImmutableArray<PermanentInventoryDirectory> directories,
        ImmutableArray<PermanentInventorySkip> skipped)
    {
        var payload = new StringBuilder();
        payload.Append("purge-permanent-inventory-v1\n");
        payload.Append("target=").Append(targetPath.ToUpperInvariant()).Append('\n');
        payload.Append("volume=").Append(volumeGuid.ToUpperInvariant()).Append('\n');
        payload.Append("serial=").Append(volumeSerialNumber.ToString(CultureInfo.InvariantCulture)).Append('\n');
        payload.Append("targetid=").Append(FormatIdentity(targetIdentity)).Append('\n');
        payload.Append("targetctime=").Append(targetCreationTimeUtcTicks.ToString(CultureInfo.InvariantCulture)).Append('\n');
        payload.Append("reference=").Append(referenceTimeUtcTicks.ToString(CultureInfo.InvariantCulture)).Append('\n');
        payload.Append("minage=").Append(minimumAgeTicks.ToString(CultureInfo.InvariantCulture)).Append('\n');
        foreach (var leaf in leaves)
        {
            payload.Append("leaf=").Append(FormatSegments(leaf.RelativeSegments)).Append('|')
                .Append(FormatIdentity(leaf.Identity)).Append('|')
                .Append(leaf.CreationTimeUtcTicks.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(leaf.LastWriteTimeUtcTicks.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(leaf.Length.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(leaf.Attributes.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        foreach (var directory in directories)
        {
            payload.Append("dir=").Append(FormatSegments(directory.RelativeSegments)).Append('|')
                .Append(FormatIdentity(directory.Identity)).Append('|')
                .Append(directory.CreationTimeUtcTicks.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        foreach (var skip in skipped)
        {
            payload.Append("skip=").Append(FormatSegments(skip.RelativeSegments)).Append('|')
                .Append(skip.IsDirectory ? 'd' : 'f').Append('|')
                .Append((int)skip.Status).Append('|')
                .Append(skip.NativeError?.ToString(CultureInfo.InvariantCulture) ?? "").Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload.ToString())));
    }

    private static string FormatIdentity(NtfsFileIdentity identity) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{identity.VolumeSerialNumber:X16}:{identity.FileId.Low:X16}:{identity.FileId.High:X16}");

    private static string FormatSegments(ImmutableArray<string> segments) =>
        string.Join("\\", segments).ToUpperInvariant();

    private static string RelativeKey(ImmutableArray<string> segments) => string.Join("\\", segments);

    private static string ParentKey(ImmutableArray<string> segments) =>
        segments.Length <= 1 ? "" : string.Join("\\", segments.Take(segments.Length - 1));

    private static string LastName(ImmutableArray<string> segments) => segments[^1];

    private sealed class ExecutionRun : IDisposable
    {
        private readonly PermanentPolicy.ApprovedPermanentPlan _plan;
        private readonly PermanentInventory _inventory;
        private readonly PermanentDeleteOptions _options;
        private readonly CancellationToken _userToken;
        private readonly CancellationTokenSource _linkedCts;
        private readonly CancellationTokenSource? _timeoutCts;
        private readonly CancellationToken _token;
        private readonly List<PermanentLeafOutcome> _leaves = [];
        private readonly List<PermanentDirectoryOutcome> _directories = [];
        private readonly List<PermanentIssue> _issues = [];
        private readonly HashSet<string> _processedLeaves = new(StringComparer.Ordinal);
        private readonly HashSet<string> _processedDirectories = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<PermanentInventoryLeaf>> _leavesByParent = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<PermanentInventoryDirectory>> _directoriesByParent = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _skippedNamesByParent = new(StringComparer.Ordinal);
        private NtfsTree? _tree;
        private bool _cancelled;
        private bool _timedOut;
        private bool _mayBePartial;
        private bool _stop;

        public ExecutionRun(
            PermanentPolicy.ApprovedPermanentPlan plan,
            PermanentInventory inventory,
            PermanentDeleteOptions options,
            CancellationToken userToken)
        {
            _plan = plan;
            _inventory = inventory;
            _options = options;
            _userToken = userToken;
            _timeoutCts = options.Timeout > TimeSpan.Zero ? new CancellationTokenSource(options.Timeout) : null;
            _linkedCts = _timeoutCts is null
                ? CancellationTokenSource.CreateLinkedTokenSource(userToken)
                : CancellationTokenSource.CreateLinkedTokenSource(userToken, _timeoutCts.Token);
            _token = _linkedCts.Token;
        }

        public PermanentDeleteOutcome Run()
        {
            foreach (var skip in _inventory.Skipped)
            {
                _issues.Add(new PermanentIssue(
                    PermanentIssueKind.PreflightSkipped, skip.RelativeSegments, skip.Status,
                    skip.NativeError, skip.NativeErrorIsNtStatus, skip.Detail));
            }
            if (_userToken.IsCancellationRequested)
            {
                _cancelled = true;
                _issues.Add(new PermanentIssue(PermanentIssueKind.Cancelled, [], Detail: "cancelled before start"));
                return Build();
            }

            var open = NtfsTree.Open(_plan.TargetPath, _token);
            if (!open.Success)
            {
                if (open.Error == NtfsPathError.Cancelled)
                {
                    MarkCancelled();
                    return Build();
                }
                _issues.Add(new PermanentIssue(
                    MapOpenIssueKind(open.Error), [], NativeError: open.NativeError,
                    NativeErrorIsNtStatus: open.NativeErrorIsNtStatus, Detail: open.Detail));
                return Build();
            }

            using var tree = open.Tree!;
            _tree = tree;
            if (!string.Equals(tree.VolumeGuid, _inventory.VolumeGuid, StringComparison.OrdinalIgnoreCase) ||
                tree.VolumeSerialNumber != _inventory.VolumeSerialNumber)
            {
                _issues.Add(new PermanentIssue(
                    PermanentIssueKind.VolumeChanged, [], Detail: "volume identity changed since inspection"));
                return Build();
            }
            if (tree.TargetIdentity != _inventory.TargetIdentity ||
                tree.TargetCreationTimeUtcTicks != _inventory.TargetCreationTimeUtcTicks)
            {
                _issues.Add(new PermanentIssue(
                    PermanentIssueKind.TargetChanged, [], Detail: "target directory identity changed since inspection"));
                return Build();
            }

            BuildPlanMaps();
            ProcessDirectory(tree.Target.Handle, ImmutableArray<string>.Empty);
            if (_cancelled || _timedOut)
            {
                _issues.Add(new PermanentIssue(
                    _cancelled ? PermanentIssueKind.Cancelled : PermanentIssueKind.TimedOut, [],
                    Detail: _cancelled ? "cancelled" : "timed out"));
            }
            return Build();
        }

        public void Dispose()
        {
            _linkedCts.Dispose();
            _timeoutCts?.Dispose();
        }

        private void BuildPlanMaps()
        {
            foreach (var leaf in _inventory.Leaves)
            {
                var parent = ParentKey(leaf.RelativeSegments);
                if (!_leavesByParent.TryGetValue(parent, out var list))
                {
                    list = [];
                    _leavesByParent[parent] = list;
                }
                list.Add(leaf);
            }
            foreach (var directory in _inventory.Directories)
            {
                var parent = ParentKey(directory.RelativeSegments);
                if (!_directoriesByParent.TryGetValue(parent, out var list))
                {
                    list = [];
                    _directoriesByParent[parent] = list;
                }
                list.Add(directory);
            }
            foreach (var skip in _inventory.Skipped)
            {
                var parent = ParentKey(skip.RelativeSegments);
                if (!_skippedNamesByParent.TryGetValue(parent, out var names))
                {
                    names = new HashSet<string>(StringComparer.Ordinal);
                    _skippedNamesByParent[parent] = names;
                }
                names.Add(LastName(skip.RelativeSegments));
            }
            foreach (var list in _leavesByParent.Values)
                list.Sort((left, right) => string.CompareOrdinal(LastName(left.RelativeSegments), LastName(right.RelativeSegments)));
            foreach (var list in _directoriesByParent.Values)
                list.Sort((left, right) => string.CompareOrdinal(LastName(left.RelativeSegments), LastName(right.RelativeSegments)));
        }

        private void ProcessDirectory(SafeFileHandle directoryHandle, ImmutableArray<string> relative)
        {
            if (_stop) return;
            if (CheckCancelled()) return;
            var directoryKey = RelativeKey(relative);
            var enumeration = _tree!.Enumerate(directoryHandle, _token);
            if (!enumeration.Success)
            {
                if (enumeration.Cancelled)
                {
                    MarkCancelled();
                    return;
                }
                _issues.Add(new PermanentIssue(
                    PermanentIssueKind.EnumerationError, relative,
                    NativeError: enumeration.Win32Error, Detail: enumeration.Detail));
                MarkSubtreeSkipped(
                    relative, PermanentLeafStatus.SkippedParentChanged, PermanentDirectoryStatus.SkippedParentChanged);
                return;
            }

            var actual = new Dictionary<string, NtfsEntry>(StringComparer.Ordinal);
            foreach (var entry in enumeration.Entries) actual[entry.Name] = entry;

            _leavesByParent.TryGetValue(directoryKey, out var plannedLeaves);
            _directoriesByParent.TryGetValue(directoryKey, out var plannedDirectories);
            var plannedNames = new HashSet<string>(StringComparer.Ordinal);
            if (plannedLeaves is not null)
            {
                foreach (var leaf in plannedLeaves) plannedNames.Add(LastName(leaf.RelativeSegments));
            }
            if (plannedDirectories is not null)
            {
                foreach (var directory in plannedDirectories) plannedNames.Add(LastName(directory.RelativeSegments));
            }
            if (_skippedNamesByParent.TryGetValue(directoryKey, out var skippedNames))
            {
                foreach (var name in skippedNames) plannedNames.Add(name);
            }
            foreach (var entry in enumeration.Entries)
            {
                if (!plannedNames.Contains(entry.Name))
                {
                    _issues.Add(new PermanentIssue(
                        PermanentIssueKind.UnexpectedEntry, relative.Add(entry.Name),
                        Detail: "object was not present in the approved inventory"));
                }
            }

            if (plannedLeaves is not null)
            {
                foreach (var leaf in plannedLeaves)
                {
                    if (_stop) return;
                    if (CheckCancelled()) return;
                    ProcessLeaf(directoryHandle, leaf, actual);
                }
            }
            if (plannedDirectories is not null)
            {
                foreach (var directory in plannedDirectories)
                {
                    if (_stop) return;
                    if (CheckCancelled()) return;
                    ProcessChildDirectory(directoryHandle, directory, actual);
                }
            }
        }

        private void ProcessLeaf(
            SafeFileHandle parentHandle, PermanentInventoryLeaf leaf, Dictionary<string, NtfsEntry> actual)
        {
            var leafKey = RelativeKey(leaf.RelativeSegments);
            if (!_processedLeaves.Add(leafKey)) return;
            var name = LastName(leaf.RelativeSegments);
            if (!actual.TryGetValue(name, out var entry))
            {
                RecordLeaf(MakeLeaf(leaf, PermanentLeafStatus.Missing, detail: "object is no longer present"));
                return;
            }
            if ((entry.Attributes & NtfsNative.FILE_ATTRIBUTE_REPARSE_POINT) != 0 || entry.ReparsePointTag != 0)
            {
                RecordLeaf(MakeLeaf(leaf, PermanentLeafStatus.SkippedReparsePoint,
                    detail: "object was replaced by a reparse point"));
                return;
            }
            if ((entry.Attributes & NtfsNative.OfflineMask) != 0)
            {
                RecordLeaf(MakeLeaf(leaf, PermanentLeafStatus.SkippedOffline,
                    detail: "object is offline or a cloud placeholder"));
                return;
            }
            if (entry.IsDirectory)
            {
                RecordLeaf(MakeLeaf(leaf, PermanentLeafStatus.SkippedChanged,
                    detail: "object was replaced by a directory"));
                return;
            }
            if (entry.Identity != leaf.Identity)
            {
                RecordLeaf(MakeLeaf(leaf, PermanentLeafStatus.SkippedChanged,
                    detail: "file identity changed since inspection"));
                return;
            }

            var attempt = NtfsTree.OpenChildFile(parentHandle, entry.Name);
            if (!attempt.Success)
            {
                RecordLeaf(MakeLeaf(
                    leaf, MapOpenAttemptToLeafStatus(attempt.NtStatus), attempt.NtStatus, true,
                    $"opening file failed with NTSTATUS 0x{attempt.NtStatus:X8}"));
                return;
            }

            var handle = attempt.Handle!;
            PermanentLeafOutcome? outcome = null;
            var committed = false;
            try
            {
                outcome = VerifyLeafForCommit(handle, leaf);
                if (outcome is null)
                {
                    if (CheckCancelled()) return;
                    if (!NtfsTree.TrySetDeleteDisposition(handle, out var setError))
                    {
                        outcome = MakeLeaf(
                            leaf, MapSetDispositionError(setError), setError, false,
                            $"SetFileInformationByHandle(FileDispositionInfo) failed (Win32 {setError})");
                    }
                    else
                    {
                        committed = true;
                        _mayBePartial = true;
                    }
                }
            }
            finally
            {
                handle.Dispose();
            }

            if (outcome is not null)
            {
                RecordLeaf(outcome);
                return;
            }
            if (committed)
            {
                RecordLeaf(VerifyLeafGone(parentHandle, entry.Name, leaf));
            }
        }

        private PermanentLeafOutcome? VerifyLeafForCommit(SafeFileHandle handle, PermanentInventoryLeaf leaf)
        {
            if (!NtfsTree.TryQueryBasic(handle, out var basic, out var basicError))
            {
                return MakeLeaf(leaf, PermanentLeafStatus.SkippedAttributeFailure, basicError, false,
                    $"FileBasicInfo failed (Win32 {basicError})");
            }
            if ((basic.Attributes & NtfsNative.FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                return MakeLeaf(leaf, PermanentLeafStatus.SkippedReparsePoint, detail: "object is a reparse point");
            if ((basic.Attributes & NtfsNative.OfflineMask) != 0)
                return MakeLeaf(leaf, PermanentLeafStatus.SkippedOffline, detail: "object is offline or a cloud placeholder");
            if ((basic.Attributes & NtfsNative.FILE_ATTRIBUTE_READONLY) != 0)
                return MakeLeaf(leaf, PermanentLeafStatus.SkippedReadOnly, detail: "read-only attribute is preserved");

            if (!NtfsTree.TryQueryStandard(handle, out var standard, out var standardError))
            {
                return MakeLeaf(leaf, PermanentLeafStatus.SkippedAttributeFailure, standardError, false,
                    $"FileStandardInfo failed (Win32 {standardError})");
            }
            if (standard.DeletePending)
                return MakeLeaf(leaf, PermanentLeafStatus.SkippedDeletePending, detail: "file is already delete pending");
            if (standard.Directory)
                return MakeLeaf(leaf, PermanentLeafStatus.SkippedChanged, detail: "object is a directory");
            if (standard.NumberOfLinks != 1 || (_plan.Rule.SkipHardLinks && standard.NumberOfLinks > 1))
            {
                return MakeLeaf(leaf, PermanentLeafStatus.SkippedHardLink,
                    detail: $"hard link count is {standard.NumberOfLinks}");
            }

            if (!NtfsTree.TryQueryId(handle, out var id, out var idError))
            {
                return MakeLeaf(leaf, PermanentLeafStatus.SkippedAttributeFailure, idError, false,
                    $"FileIdInfo failed (Win32 {idError})");
            }
            if (id.VolumeSerialNumber != _tree!.VolumeSerialNumber || id.FileId != leaf.Identity.FileId)
                return MakeLeaf(leaf, PermanentLeafStatus.SkippedChanged, detail: "file identity changed since inspection");
            if (basic.CreationTimeUtcTicks != leaf.CreationTimeUtcTicks)
                return MakeLeaf(leaf, PermanentLeafStatus.SkippedChanged, detail: "creation time changed since inspection");
            if (basic.LastWriteTimeUtcTicks != leaf.LastWriteTimeUtcTicks)
                return MakeLeaf(leaf, PermanentLeafStatus.SkippedChanged, detail: "write time changed since inspection");
            if (standard.EndOfFile != leaf.Length)
                return MakeLeaf(leaf, PermanentLeafStatus.SkippedChanged, detail: "file length changed since inspection");
            if (_inventory.MinimumAgeTicks > 0 &&
                _inventory.ReferenceTimeUtcTicks - leaf.LastWriteTimeUtcTicks <= _inventory.MinimumAgeTicks)
            {
                return MakeLeaf(leaf, PermanentLeafStatus.SkippedTooYoung,
                    detail: "file is at or below the minimum age threshold");
            }
            return null;
        }

        private PermanentLeafOutcome VerifyLeafGone(
            SafeFileHandle parentHandle, string name, PermanentInventoryLeaf leaf)
        {
            var probe = NtfsTree.ProbeChild(parentHandle, name);
            if (probe.Success)
            {
                using var probeHandle = probe.Handle!;
                if (!NtfsTree.TryQueryId(probeHandle, out var id, out var idError))
                {
                    return MakeLeaf(leaf, PermanentLeafStatus.UnknownState, idError, false,
                        $"verification FileIdInfo failed (Win32 {idError})");
                }
                if (id.FileId == leaf.Identity.FileId)
                {
                    return MakeLeaf(leaf, PermanentLeafStatus.UnknownState,
                        detail: "object is still present after delete disposition");
                }
                return MakeLeaf(leaf, PermanentLeafStatus.ReplacedAfterDelete,
                    detail: "a different object appeared with the same name; it was not deleted");
            }
            return probe.NtStatus switch
            {
                NtfsNative.STATUS_OBJECT_NAME_NOT_FOUND or NtfsNative.STATUS_NO_SUCH_FILE or
                    NtfsNative.STATUS_OBJECT_PATH_NOT_FOUND =>
                    MakeLeaf(leaf, PermanentLeafStatus.Deleted),
                NtfsNative.STATUS_DELETE_PENDING =>
                    MakeLeaf(leaf, PermanentLeafStatus.DeletePending, probe.NtStatus, true,
                        "object is delete pending"),
                _ => MakeLeaf(leaf, PermanentLeafStatus.UnknownState, probe.NtStatus, true,
                    $"verification open failed with NTSTATUS 0x{probe.NtStatus:X8}"),
            };
        }

        private void ProcessChildDirectory(
            SafeFileHandle parentHandle, PermanentInventoryDirectory directory, Dictionary<string, NtfsEntry> actual)
        {
            var directoryKey = RelativeKey(directory.RelativeSegments);
            if (!_processedDirectories.Add(directoryKey)) return;
            var name = LastName(directory.RelativeSegments);
            if (!actual.TryGetValue(name, out var entry))
            {
                RecordDirectory(MakeDirectory(directory, PermanentDirectoryStatus.Missing,
                    detail: "directory is no longer present"));
                MarkSubtreeSkipped(
                    directory.RelativeSegments, PermanentLeafStatus.Missing, PermanentDirectoryStatus.Missing);
                return;
            }
            if ((entry.Attributes & NtfsNative.FILE_ATTRIBUTE_REPARSE_POINT) != 0 || entry.ReparsePointTag != 0)
            {
                RecordDirectory(MakeDirectory(directory, PermanentDirectoryStatus.SkippedReparsePoint,
                    detail: "directory was replaced by a reparse point"));
                MarkSubtreeSkipped(
                    directory.RelativeSegments, PermanentLeafStatus.SkippedParentChanged,
                    PermanentDirectoryStatus.SkippedParentChanged);
                return;
            }
            if ((entry.Attributes & NtfsNative.OfflineMask) != 0)
            {
                RecordDirectory(MakeDirectory(directory, PermanentDirectoryStatus.SkippedOffline,
                    detail: "directory is offline or a cloud placeholder"));
                MarkSubtreeSkipped(
                    directory.RelativeSegments, PermanentLeafStatus.SkippedParentChanged,
                    PermanentDirectoryStatus.SkippedParentChanged);
                return;
            }
            if (!entry.IsDirectory)
            {
                RecordDirectory(MakeDirectory(directory, PermanentDirectoryStatus.SkippedChanged,
                    detail: "directory was replaced by a file"));
                MarkSubtreeSkipped(
                    directory.RelativeSegments, PermanentLeafStatus.SkippedParentChanged,
                    PermanentDirectoryStatus.SkippedParentChanged);
                return;
            }
            if (entry.Identity != directory.Identity)
            {
                RecordDirectory(MakeDirectory(directory, PermanentDirectoryStatus.SkippedChanged,
                    detail: "directory identity changed since inspection"));
                MarkSubtreeSkipped(
                    directory.RelativeSegments, PermanentLeafStatus.SkippedParentChanged,
                    PermanentDirectoryStatus.SkippedParentChanged);
                return;
            }

            var attempt = NtfsTree.OpenChildDirectory(parentHandle, entry.Name, forDelete: true);
            if (!attempt.Success)
            {
                RecordDirectory(MakeDirectory(
                    directory, MapOpenAttemptToDirectoryStatus(attempt.NtStatus), attempt.NtStatus, true,
                    $"opening directory failed with NTSTATUS 0x{attempt.NtStatus:X8}"));
                MarkSubtreeSkipped(
                    directory.RelativeSegments, PermanentLeafStatus.SkippedParentChanged,
                    PermanentDirectoryStatus.SkippedParentChanged);
                return;
            }

            var childHandle = attempt.Handle!;
            PermanentDirectoryOutcome? outcome = null;
            var removed = false;
            var recursed = false;
            try
            {
                outcome = VerifyDirectoryForCommit(childHandle, directory);
                if (outcome is null)
                {
                    recursed = true;
                    ProcessDirectory(childHandle, directory.RelativeSegments);
                    if (_stop) return;
                    if (CheckCancelled()) return;
                    var enumeration = _tree!.Enumerate(childHandle, _token);
                    if (!enumeration.Success)
                    {
                        if (enumeration.Cancelled)
                        {
                            MarkCancelled();
                            return;
                        }
                        outcome = MakeDirectory(
                            directory, PermanentDirectoryStatus.EnumerationError,
                            enumeration.Win32Error, false, enumeration.Detail);
                    }
                    else if (enumeration.Entries.Count > 0)
                    {
                        outcome = MakeDirectory(
                            directory, PermanentDirectoryStatus.SkippedNotEmpty,
                            detail: $"{enumeration.Entries.Count} object(s) remain");
                    }
                    else if (CheckCancelled())
                    {
                        return;
                    }
                    else if (!NtfsTree.TrySetDeleteDisposition(childHandle, out var setError))
                    {
                        outcome = MakeDirectory(
                            directory, MapSetDispositionErrorToDirectory(setError), setError, false,
                            $"SetFileInformationByHandle(FileDispositionInfo) failed (Win32 {setError})");
                    }
                    else
                    {
                        removed = true;
                        _mayBePartial = true;
                    }
                }
            }
            finally
            {
                childHandle.Dispose();
            }

            if (outcome is not null)
            {
                RecordDirectory(outcome);
                if (!recursed)
                {
                    MarkSubtreeSkipped(
                        directory.RelativeSegments, PermanentLeafStatus.SkippedParentChanged,
                        PermanentDirectoryStatus.SkippedParentChanged);
                }
                return;
            }
            if (removed)
            {
                RecordDirectory(VerifyDirectoryGone(parentHandle, entry.Name, directory));
            }
        }

        private PermanentDirectoryOutcome? VerifyDirectoryForCommit(
            SafeFileHandle handle, PermanentInventoryDirectory directory)
        {
            if (!NtfsTree.TryQueryBasic(handle, out var basic, out var basicError))
            {
                return MakeDirectory(directory, PermanentDirectoryStatus.SkippedAttributeFailure, basicError, false,
                    $"FileBasicInfo failed (Win32 {basicError})");
            }
            if ((basic.Attributes & NtfsNative.FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                return MakeDirectory(directory, PermanentDirectoryStatus.SkippedReparsePoint, detail: "directory is a reparse point");
            if ((basic.Attributes & NtfsNative.OfflineMask) != 0)
                return MakeDirectory(directory, PermanentDirectoryStatus.SkippedOffline, detail: "directory is offline or a cloud placeholder");
            if ((basic.Attributes & NtfsNative.FILE_ATTRIBUTE_READONLY) != 0)
                return MakeDirectory(directory, PermanentDirectoryStatus.SkippedReadOnly, detail: "read-only attribute is preserved");

            if (!NtfsTree.TryQueryStandard(handle, out var standard, out var standardError))
            {
                return MakeDirectory(directory, PermanentDirectoryStatus.SkippedAttributeFailure, standardError, false,
                    $"FileStandardInfo failed (Win32 {standardError})");
            }
            if (!standard.Directory)
                return MakeDirectory(directory, PermanentDirectoryStatus.SkippedChanged, detail: "object is not a directory");
            if (standard.DeletePending)
                return MakeDirectory(directory, PermanentDirectoryStatus.SkippedDeletePending, detail: "directory is already delete pending");

            if (!NtfsTree.TryQueryId(handle, out var id, out var idError))
            {
                return MakeDirectory(directory, PermanentDirectoryStatus.SkippedAttributeFailure, idError, false,
                    $"FileIdInfo failed (Win32 {idError})");
            }
            if (id.VolumeSerialNumber != _tree!.VolumeSerialNumber || id.FileId != directory.Identity.FileId ||
                basic.CreationTimeUtcTicks != directory.CreationTimeUtcTicks)
            {
                return MakeDirectory(directory, PermanentDirectoryStatus.SkippedChanged,
                    detail: "directory identity changed since inspection");
            }
            return null;
        }

        private PermanentDirectoryOutcome VerifyDirectoryGone(
            SafeFileHandle parentHandle, string name, PermanentInventoryDirectory directory)
        {
            var probe = NtfsTree.ProbeChild(parentHandle, name);
            if (probe.Success)
            {
                using var probeHandle = probe.Handle!;
                if (!NtfsTree.TryQueryId(probeHandle, out var id, out var idError))
                {
                    return MakeDirectory(directory, PermanentDirectoryStatus.UnknownState, idError, false,
                        $"verification FileIdInfo failed (Win32 {idError})");
                }
                if (id.FileId == directory.Identity.FileId)
                {
                    return MakeDirectory(directory, PermanentDirectoryStatus.UnknownState,
                        detail: "directory is still present after delete disposition");
                }
                return MakeDirectory(directory, PermanentDirectoryStatus.ReplacedAfterDelete,
                    detail: "a different object appeared with the same name; it was not deleted");
            }
            return probe.NtStatus switch
            {
                NtfsNative.STATUS_OBJECT_NAME_NOT_FOUND or NtfsNative.STATUS_NO_SUCH_FILE or
                    NtfsNative.STATUS_OBJECT_PATH_NOT_FOUND =>
                    MakeDirectory(directory, PermanentDirectoryStatus.Removed),
                NtfsNative.STATUS_DELETE_PENDING =>
                    MakeDirectory(directory, PermanentDirectoryStatus.DeletePending, probe.NtStatus, true,
                        "directory is delete pending"),
                _ => MakeDirectory(directory, PermanentDirectoryStatus.UnknownState, probe.NtStatus, true,
                    $"verification open failed with NTSTATUS 0x{probe.NtStatus:X8}"),
            };
        }

        private void MarkSubtreeSkipped(
            ImmutableArray<string> directoryRelative, PermanentLeafStatus leafStatus,
            PermanentDirectoryStatus directoryStatus)
        {
            var prefix = RelativeKey(directoryRelative) + "\\";
            foreach (var leaf in _inventory.Leaves)
            {
                var key = RelativeKey(leaf.RelativeSegments);
                if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (!_processedLeaves.Add(key)) continue;
                RecordLeaf(MakeLeaf(leaf, leafStatus, detail: "parent directory was skipped"));
            }
            foreach (var directory in _inventory.Directories)
            {
                var key = RelativeKey(directory.RelativeSegments);
                if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (!_processedDirectories.Add(key)) continue;
                RecordDirectory(MakeDirectory(directory, directoryStatus, detail: "parent directory was skipped"));
            }
        }

        private void RecordLeaf(PermanentLeafOutcome outcome)
        {
            _leaves.Add(outcome);
            if (outcome.Status is PermanentLeafStatus.DeletePending or
                PermanentLeafStatus.ReplacedAfterDelete or PermanentLeafStatus.UnknownState)
                _mayBePartial = true;
            _options.Progress?.Invoke(new PermanentDeleteEvent(PermanentDeleteEventKind.Leaf, Leaf: outcome));
        }

        private void RecordDirectory(PermanentDirectoryOutcome outcome)
        {
            _directories.Add(outcome);
            if (outcome.Status is PermanentDirectoryStatus.DeletePending or
                PermanentDirectoryStatus.ReplacedAfterDelete or PermanentDirectoryStatus.UnknownState)
                _mayBePartial = true;
            _options.Progress?.Invoke(new PermanentDeleteEvent(PermanentDeleteEventKind.Directory, Directory: outcome));
        }

        private static PermanentLeafOutcome MakeLeaf(
            PermanentInventoryLeaf leaf, PermanentLeafStatus status, int? nativeError = null,
            bool nativeErrorIsNtStatus = false, string? detail = null) =>
            new(leaf.RelativeSegments, status, leaf.Length, nativeError, nativeErrorIsNtStatus, detail);

        private static PermanentDirectoryOutcome MakeDirectory(
            PermanentInventoryDirectory directory, PermanentDirectoryStatus status, int? nativeError = null,
            bool nativeErrorIsNtStatus = false, string? detail = null) =>
            new(directory.RelativeSegments, status, nativeError, nativeErrorIsNtStatus, detail);

        private bool CheckCancelled()
        {
            if (!_token.IsCancellationRequested) return false;
            MarkCancelled();
            return true;
        }

        private void MarkCancelled()
        {
            if (_userToken.IsCancellationRequested) _cancelled = true;
            else if (_timeoutCts?.IsCancellationRequested == true) _timedOut = true;
            else _cancelled = true;
            _stop = true;
        }

        private PermanentDeleteOutcome Build() => new(
            authorizationRejected: false,
            cancelled: _cancelled,
            timedOut: _timedOut,
            mayBePartial: _mayBePartial,
            leaves: ImmutableArray.CreateRange(_leaves),
            directories: ImmutableArray.CreateRange(_directories),
            issues: ImmutableArray.CreateRange(_issues));
    }
}
