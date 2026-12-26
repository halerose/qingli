using PurgeWin.Models;

namespace PurgeWin.Services;

public static class CleanupEntryPointPolicy
{
    public static bool IsInteractiveOrigin(CleanupOrigin origin) => origin is
        CleanupOrigin.InteractiveCleanHome or CleanupOrigin.InteractiveAppCaches or CleanupOrigin.InteractiveDevTools;

    public static bool IsRecycleOnly(CleanupOrigin origin) => !IsInteractiveOrigin(origin);

    public static bool AllowsPermanentDeletion(CleanupOrigin origin, CleanupMode mode) =>
        mode == CleanupMode.Safe && IsInteractiveOrigin(origin);

    public static CleanupDisposition ResolveDisposition(CleanupOrigin origin, CleanupMode mode) =>
        AllowsPermanentDeletion(origin, mode) ? CleanupDisposition.PermanentDelete : CleanupDisposition.RecycleBin;

    public static bool ShouldAutoEmptyRecycleBinAfterClean(CleanupOrigin origin, CleanupMode mode) => false;
}
