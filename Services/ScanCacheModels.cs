namespace PurgeWin.Services;

internal sealed record ScanCacheKey(string VolumeId, string RootsFingerprint, string ExclusionsFingerprint,
    string Category, int Version);

internal sealed record ScanPreviewItem(string Path, long Bytes, DateTime ModifiedUtc);

// Preview data has no selection, duplicate group, keeper, or deletion identity fields.
internal sealed record ScanPreview(ScanCacheKey Key, DateTime CapturedUtc, IReadOnlyList<ScanPreviewItem> Items)
{
    public bool IsReadOnly => true;
    public bool IsCurrentDuplicateResult => false;
}

internal sealed record ScanSnapshot(ScanCacheKey Key, DateTime CapturedUtc, bool Complete, ScanPreviewItem[] Items);
