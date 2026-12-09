using PurgeWin.Models;

namespace PurgeWin.Models
{
    public sealed class CacheItem
    {
        public required CatalogEntry Entry { get; init; }
        public required IReadOnlyList<string> Paths { get; init; }
        public required long Bytes { get; init; }
        public required DateTime LastModified { get; init; }
        public string Title => Entry.DisplayName;
    }
    public sealed record CleanOutcome(long FreedBytes, int MovedCount, IReadOnlyList<string> MovedPaths,
        IReadOnlyList<CleanFailure> Failures, bool RecycleBinEmptied = false, bool RecycleBinEmptyRequested = false,
        int? SkippedCount = null, int? FailedCount = null, IReadOnlyList<CleanMove>? Moves = null);
    public sealed record CleanMove(string Path, string? SourceName = null, string? SourceKey = null, bool IsCache = false);
    public enum CleanFailureKind { Other, Skipped, Inventory, Sharing, MoveError, PartialMove, Emptying, SharingSkipped }
    public sealed record CleanFailure(string Path, string Reason, CleanFailureKind Kind = CleanFailureKind.Other,
        int? WindowsErrorCode = null, string? SourceName = null, string? SourceKey = null, bool IsCache = false, bool MayBePartial = false);
}
namespace PurgeWin.Services
{
    public static class RunningAppDetector { public static string? DisplayNameFor(string key) => null; }
    public static class CacheCatalog { public static IReadOnlyList<CatalogEntry> Entries { get; set; } = []; }
}
