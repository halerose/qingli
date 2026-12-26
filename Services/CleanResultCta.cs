using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

/// Pure rules for the completion page Recycle Bin action. The CTA is derived
/// only from the target volume roots recorded on that specific cleanup outcome,
/// never from the active drive scope or "ALL".
public static class CleanResultCta
{
    public static bool ShowsRecoveryHint(CleanOutcome? outcome) => outcome is not null
        && outcome.Action == CleanAction.RecycleBin
        && !outcome.IsMaintenance
        && !outcome.IsMixedUninstall
        && (outcome.MovedCount > 0 || CleanAccounting.HasPartialUncertainty(outcome));

    public static IReadOnlyList<string> ResultRoots(CleanOutcome? outcome)
    {
        if (outcome?.Volumes is not { Count: > 0 } volumes) return [];
        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var volume in volumes)
        {
            var root = VolumeSpaceSampler.NormalizeRoot(volume.RootPath);
            if (root is null || !seen.Add(root)) continue;
            roots.Add(root);
        }
        return roots;
    }

    public static bool ShouldShowEmptyButton(CleanOutcome? outcome) =>
        ShowsRecoveryHint(outcome) && ResultRoots(outcome).Count > 0;

    public static bool IsBoundToOutcome(CleanOutcome? outcome, IReadOnlyList<string>? roots)
    {
        if (outcome is null || roots is null || roots.Count == 0) return false;
        var expected = ResultRoots(outcome);
        if (expected.Count == 0 || roots.Count != expected.Count) return false;
        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            var value = VolumeSpaceSampler.NormalizeRoot(root);
            if (value is null || !normalized.Add(value)) return false;
        }
        return expected.All(normalized.Contains);
    }

    public static string RecoveryHintText() => Loc.T(
        "Vous pouvez essayer de restaurer ces éléments depuis la Corbeille Windows ; après vidage ou suppression par le système, ils risquent de ne plus être récupérables.",
        "You can try restoring these items from the Windows Recycle Bin; after emptying or system removal they may no longer be recoverable.",
        "可尝试在 Windows 回收站恢复，清空或系统移除后可能无法恢复");

    public static string EmptyButtonText() => Loc.T(
        "Vider la Corbeille pour libérer de l’espace",
        "Empty Recycle Bin to free space",
        "清空回收站释放空间");
}
