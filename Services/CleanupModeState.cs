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
    int CategoryVersion)
{
    public static ConfirmationSnapshot Capture(
        long scopeRevision,
        ScanContext context,
        long modeRevision,
        CleanupMode mode,
        int categoryVersion) => new(scopeRevision, context, modeRevision, mode, categoryVersion);

    public bool Matches(ConfirmationSnapshot current) =>
        ScopeRevision == current.ScopeRevision
        && ReferenceEquals(Context, current.Context)
        && ModeRevision == current.ModeRevision
        && Mode == current.Mode
        && CategoryVersion == current.CategoryVersion;
}
