namespace PurgeWin.Models;

/// Cleanup mode for the permanent-deletion policy. CleanMode in Safety.cs only
/// describes folder vs contents scanning; this enum is independent of it.
public enum CleanupMode { Careful, Safe }

/// Entry point that started a cleanup. Only interactive origins may authorize
/// permanent deletion.
public enum CleanupOrigin
{
    InteractiveCleanHome,
    InteractiveAppCaches,
    InteractiveDevTools,
    TrayQuickClean,
    OnboardingQuickClean,
    ScheduledClean,
    Unknown,
}

/// Disposition chosen for a cleanup target. RecycleBin is the default outside
/// the approved permanent-deletion path; Deny refuses permanent deletion.
public enum CleanupDisposition { RecycleBin, PermanentDelete, Deny }

/// Idle state of Microsoft Edge before permanently deleting its cache.
public enum EdgeIdleState { Idle, Running, Unknown }

/// Rule source a permanent-deletion candidate claims to belong to.
public enum PermanentSource { CacheCatalog, DevCatalog, Unknown }

/// Section a permanent-deletion candidate claims to belong to.
public enum PermanentSection { AppCaches, DevGlobalCache, DevProjectArtifact, DevAndroidAvd, DevOrphanWorktree, Unknown }
