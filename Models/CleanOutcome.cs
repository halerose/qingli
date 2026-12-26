using System.Text.Json.Serialization;
using PurgeWin.Services;

namespace PurgeWin.Models;

/// What one clean did, for the completion dialog and Cleaning History.
public sealed record CleanOutcome(
    long FreedBytes,
    int MovedCount,
    IReadOnlyList<string> MovedPaths,
    IReadOnlyList<CleanFailure> Failures,
    bool RecycleBinEmptied = false,
    bool RecycleBinEmptyRequested = false,
    int? SkippedCount = null,
    int? FailedCount = null,
    IReadOnlyList<CleanMove>? Moves = null,
    bool IsMaintenance = false,
    bool IsMixedUninstall = false,
    CleanAction Action = CleanAction.RecycleBin,
    int DeletedCount = 0,
    long DeletedLogicalBytes = 0,
    long MovedEstimatedBytes = 0,
    IReadOnlyList<VolumeSpaceDelta>? Volumes = null,
    bool Cancelled = false,
    int UnknownCount = 0,
    bool MayBePartial = false,
    IReadOnlyList<CleanVolumeIdentity>? CleanedVolumes = null);

/// Frozen identity of a volume that actually received a confirmed moved item
/// or a possibly partial move during one cleanup. Only verified identities
/// (volume GUID and serial number) are eligible for the result Recycle Bin CTA.
public sealed record CleanVolumeIdentity(string RootPath, string VolumeGuid, uint SerialNumber)
{
    [JsonIgnore]
    public bool HasIdentity => !string.IsNullOrWhiteSpace(VolumeGuid) && SerialNumber != 0;
}

public sealed record CleanMove(string Path, string? SourceName = null, string? SourceKey = null, bool IsCache = false);

public enum CleanAction { RecycleBin, PermanentDelete, Maintenance, Mixed, Unknown }

public sealed record VolumeSpaceDelta(
    string RootPath,
    string VolumeGuid,
    uint SerialNumber,
    long? BeforeFreeBytes,
    long? AfterFreeBytes)
{
    [JsonIgnore]
    public long? Delta => !string.IsNullOrEmpty(VolumeGuid)
        && BeforeFreeBytes is long before && AfterFreeBytes is long after
            ? after - before
            : null;

    [JsonIgnore]
    public bool IsMeasured => Delta is not null;
}

// Optional fields retain compatibility with older history and other cleanup callers.
public enum CleanFailureKind { Other, Skipped, Inventory, Sharing, MoveError, PartialMove, Emptying, SharingSkipped, AppInUseSkipped, UnverifiedSkipped, PermanentDeleteFailed, PermanentDeletePartial }

public enum CleanRetentionReason
{
    Other, RecentlyModified, InUse, ProtectedLocation, InspectionLimit, InspectionTimeout, Unverified,
    ChangedAfterPreview, MoveFailed, RecycleBin, PermanentDeleteFailed, PermanentDeleteUncertain
}

public sealed record CleanFailure(string Path, string Reason,
    CleanFailureKind Kind = CleanFailureKind.Other, int? WindowsErrorCode = null,
    string? SourceName = null, string? SourceKey = null, bool IsCache = false,
    bool MayBePartial = false, long? Bytes = null, CleanRetentionReason? RetentionReason = null,
    CarefulRecycleError? RecycleError = null);

public sealed record CleanRetentionSummary(CleanRetentionReason Reason, int Count, long KnownBytes, int UnknownSizes);
