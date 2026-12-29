using PurgeWin.Models;

namespace PurgeWin.Services;

public sealed class CleanupModeState
{
    private CleanupMode _mode = CleanupMode.Careful;
    private long _modeRevision;

    public CleanupMode Mode => _mode;
    public long ModeRevision => _modeRevision;

    public static bool IsDefined(CleanupMode mode) => mode is CleanupMode.Careful or CleanupMode.Safe;

    public bool TrySwitch(CleanupMode target, bool blocked, out bool changed)
    {
        changed = false;
        if (blocked || !IsDefined(target)) return false;
        if (target == _mode) return true;
        _mode = target;
        _modeRevision++;
        changed = true;
        return true;
    }
}

public readonly record struct ConfirmationSnapshot(
    long ScopeRevision,
    ScanContext Context,
    long ModeRevision,
    CleanupMode Mode,
    int CategoryVersion,
    bool TrackSelection = false,
    long SelectionRevision = 0,
    string TargetFingerprint = "",
    string SelectionFingerprint = "",
    ScanVersionVector? ScanVersions = null)
{
    public static ConfirmationSnapshot Capture(
        long scopeRevision,
        ScanContext context,
        long modeRevision,
        CleanupMode mode,
        int categoryVersion) => new(scopeRevision, context, modeRevision, mode, categoryVersion);

    public static ConfirmationSnapshot CaptureWithVector(
        long scopeRevision,
        ScanContext context,
        long modeRevision,
        CleanupMode mode,
        int categoryVersion,
        bool trackSelection,
        long selectionRevision,
        string targetFingerprint,
        string selectionFingerprint,
        ScanVersionVector scanVersions) =>
        new(scopeRevision, context, modeRevision, mode, categoryVersion, trackSelection,
            selectionRevision, targetFingerprint, selectionFingerprint, scanVersions);

    public bool Matches(ConfirmationSnapshot current)
    {
        if (ScopeRevision != current.ScopeRevision
            || !ReferenceEquals(Context, current.Context)
            || ModeRevision != current.ModeRevision
            || Mode != current.Mode
            || CategoryVersion != current.CategoryVersion
            || TrackSelection != current.TrackSelection
            || !string.Equals(TargetFingerprint, current.TargetFingerprint, StringComparison.Ordinal))
            return false;
        if (TrackSelection && (SelectionRevision != current.SelectionRevision
            || !string.Equals(SelectionFingerprint, current.SelectionFingerprint, StringComparison.Ordinal)))
            return false;
        if (ScanVersions is null) return current.ScanVersions is null;
        return current.ScanVersions is not null && ScanVersions.SameAs(current.ScanVersions);
    }

    public bool HasCompletedScanVector =>
        ScanVersions is { Complete: true } && (ScanVersions.Entries.Count > 0 || ScanVersions.Categories.Count == 0);
}
