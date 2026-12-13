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
    bool IsMixedUninstall = false);

public sealed record CleanMove(string Path, string? SourceName = null, string? SourceKey = null, bool IsCache = false);

// Optional fields retain compatibility with older history and other cleanup callers.
public enum CleanFailureKind { Other, Skipped, Inventory, Sharing, MoveError, PartialMove, Emptying, SharingSkipped, AppInUseSkipped, UnverifiedSkipped }

public enum CleanRetentionReason
{
    Other, RecentlyModified, InUse, ProtectedLocation, InspectionLimit, InspectionTimeout, Unverified,
    ChangedAfterPreview, MoveFailed, RecycleBin
}

public sealed record CleanFailure(string Path, string Reason,
    CleanFailureKind Kind = CleanFailureKind.Other, int? WindowsErrorCode = null,
    string? SourceName = null, string? SourceKey = null, bool IsCache = false,
    bool MayBePartial = false, long? Bytes = null, CleanRetentionReason? RetentionReason = null);

public sealed record CleanRetentionSummary(CleanRetentionReason Reason, int Count, long KnownBytes, int UnknownSizes);
