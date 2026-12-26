using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

/// Three-language copy for the session cleanup-mode switch and its overview
/// wording. French and English strings never contain CJK characters and the
/// Chinese copy never falls back to another language.
public static class CleanupModeText
{
    public static string Label(CleanupMode mode) => mode == CleanupMode.Safe
        ? Loc.T("Mode sûr (cette session)", "Safe mode (this session)", "安全模式（本次会话）")
        : Loc.T("Mode prudent (par défaut)", "Careful mode (default)", "谨慎模式（默认）");

    public static string Description(CleanupMode mode) => mode == CleanupMode.Safe
        ? Loc.T(
            "Suppression définitive des seuls caches sûrs sur liste blanche (irréversible après confirmation), sans passer par la Corbeille",
            "Permanently deletes allowlisted safe caches only (irreversible after confirmation); bypasses the Recycle Bin",
            "仅对白名单安全缓存直接永久删除（确认后不可恢复），不进回收站")
        : Loc.T(
            "Déplacement vers la Corbeille (restaurable) ; jamais de suppression définitive silencieuse",
            "Moves to the Recycle Bin (restorable); never silently deletes permanently",
            "移入回收站（可尝试恢复），绝不静默永久删除");

    public static string SwitchAutomationName() =>
        Loc.T("Mode de nettoyage", "Cleanup mode", "清理模式");

    public static string SelectionStatus(bool selected) => selected
        ? Loc.T("Sélectionné", "Selected", "已选中")
        : Loc.T("Non sélectionné", "Not selected", "未选中");

    public static string OverviewEstimateLabel(CleanupMode mode) => mode == CleanupMode.Safe
        ? Loc.T("Éléments sûrs à supprimer définitivement", "Safe items to permanently delete", "可永久删除的可放心项")
        : Loc.T("Nettoyage sûr estimé", "Estimated safe cleanup", "预计可安全清理");

    public static string OverviewSafeAction(CleanupMode mode, bool showEstimate, string size) =>
        mode == CleanupMode.Safe
            ? showEstimate
                ? Loc.T(
                    $"Supprimer définitivement ({size})",
                    $"Permanently delete ({size})",
                    $"永久删除可放心项（{size}）")
                : Loc.T("Supprimer définitivement", "Permanently delete", "永久删除可放心项")
            : Loc.T("Nettoyer les éléments sûrs", "Clean Safe Items");

    public static string OverviewSafeActionAutomation(CleanupMode mode, bool showEstimate, string size, bool cleaning)
    {
        if (cleaning) return Loc.T("Nettoyage en cours", "Cleaning", "正在清理");
        if (mode == CleanupMode.Safe)
            return OverviewSafeAction(mode, showEstimate, size);
        return showEstimate
            ? Loc.T($"Nettoyer les éléments sûrs ({size})", $"Clean Safe Items ({size})", $"清理安全项目（{size}）")
            : Loc.T("Nettoyer les éléments sûrs", "Clean Safe Items");
    }

    public static string OverviewSafeActionBase(CleanupMode mode) => mode == CleanupMode.Safe
        ? Loc.T("Supprimer définitivement", "Permanently delete", "永久删除可放心项")
        : Loc.T("Nettoyer les éléments sûrs", "Clean Safe Items");

    public static string SafeModeAppCachesHint() => Loc.T(
        "Mode sûr : seuls les caches sûrs de la liste blanche sont effacés définitivement après confirmation. Pour traiter les éléments « À vérifier », passez en mode prudent.",
        "Safe mode: only allowlisted safe caches are permanently deleted after confirmation. To handle Check first items, switch to Careful mode.",
        "安全模式：仅白名单内的安全缓存经确认后永久删除；如需处理「清理前确认」项，请切换至谨慎模式。");

    public static string SafeModeDevToolsHint() => Loc.T(
        "Mode sûr : seuls les caches globaux sûrs de la liste blanche peuvent être supprimés définitivement. Les artefacts de projet, les autres données de développement et pnpm/Playwright demandent le mode prudent (Corbeille).",
        "Safe mode: only allowlisted safe global caches can be permanently deleted. Project artifacts, other developer data and pnpm/Playwright require Careful mode (Recycle Bin).",
        "安全模式：仅白名单内的全局安全缓存可永久删除；项目构建产物、其他开发数据以及 pnpm/Playwright 请切换至谨慎模式移入回收站。");

    public static string RecycleOnlyPageNotice() => Loc.T(
        "Cette page passe toujours par la Corbeille ou le désinstalleur officiel ; la suppression définitive du mode sûr ne s’y applique pas.",
        "This page still uses the Recycle Bin or the official uninstaller; Safe mode permanent deletion does not apply here.",
        "此页面仍通过回收站/官方卸载程序处理，不受安全模式永久直删影响");
}
