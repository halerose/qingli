using PurgeWin.Models;
using PurgeWin.Services;

namespace PurgeWin.Models
{
    public sealed class CacheItem
    {
        public required CatalogEntry Entry { get; init; }
        public required IReadOnlyList<string> Paths { get; init; }
        public required long Bytes { get; init; }
        public required DateTime LastModified { get; init; }
        internal IReadOnlyList<CleanupTargetSize>? CleanupTargets { get; init; }
        public string Title => Entry.DisplayName;
    }
}
namespace PurgeWin.Services
{
    public static class RunningAppDetector { public static string? DisplayNameFor(string key) => null; }
    public static class CacheCatalog { public static IReadOnlyList<CatalogEntry> Entries { get; set; } = []; }
}
