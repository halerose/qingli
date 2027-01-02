using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

/// Three-language copy for the session cleanup-mode switch and its overview
/// wording. French and English strings never contain CJK characters and the
/// Chinese copy never falls back to another language.
public static class CleanupModeText
{
    public static string SegmentLabel(CleanupMode mode) => mode == CleanupMode.Safe
        ? Loc.T("Définitif", "Permanent", "永久删除")
        : Loc.T("Corbeille", "Recycle Bin", "回收站");

    public static string ComboOption(CleanupMode mode) => mode == CleanupMode.Safe
        ? Loc.T("Supprimer définitivement", "Delete Permanently", "永久删除")
        : Loc.T("Corbeille", "Move to Recycle Bin", "移入回收站");

    public static string DeleteMethodLabel() =>
        Loc.T("Mode de suppression", "Delete method", "删除方式");

    public static string Label(CleanupMode mode) => mode == CleanupMode.Safe
        ? Loc.T("Suppression définitive (cette session)", "Permanent deletion (this session)", "永久删除（本次会话生效）")
        : Loc.T("Déplacer vers la Corbeille (par défaut)", "Move to Recycle Bin (default)", "移入回收站（默认）");

    public static string Description(CleanupMode mode) => mode == CleanupMode.Safe
        ? Loc.T(
            "Suppression définitive des seuls caches sûrs sur liste blanche (irréversible après confirmation), sans passer par la Corbeille",
            "Permanently deletes allowlisted safe caches only (irreversible after confirmation); bypasses the Recycle Bin",
            "仅对白名单安全缓存直接永久删除（确认后不可恢复），不进回收站")
        : Loc.T(
            "Déplacement vers la Corbeille (restaurable) ; jamais de suppression définitive silencieuse",
            "Moves to the Recycle Bin (restorable); never silently deletes permanently",
            "移入回收站（可尝试恢复），绝不静默永久删除");

    public static string InlineDescription(CleanupMode mode) => mode == CleanupMode.Safe
        ? Loc.T(
            "Caches autorisés uniquement. Irréversible.",
            "Allowlisted caches only. Irreversible.",
            "仅永久删除白名单缓存，无法恢复")
        : Loc.T("Vers la Corbeille uniquement", "Moves to Recycle Bin only", "仅移入回收站");

    public static string SwitchAutomationName() =>
        Loc.T("Mode de nettoyage", "Cleanup mode", "清理模式");

    public static string SelectionStatus(bool selected) => selected
        ? Loc.T("Sélectionné", "Selected", "已选中")
        : Loc.T("Non sélectionné", "Not selected", "未选中");

    public static string OverviewEstimateLabel() => Loc.T("Prêt à nettoyer", "Will clean", "本次将清理");

    public static string OverviewItemCount(int count) =>
        Loc.T(count == 1 ? "1 élément" : $"{count} éléments",
            count == 1 ? "1 item" : $"{count} items", $"{count} 项");

    public static string OverviewReviewLabel() => Loc.T("Non sélectionné", "Not selected", "未选择");

    public static string OverviewEmptyCleanableLabel() => Loc.T("Aucun", "None", "无可清理项");

    public static string OverviewUninstallerSubtitle(int apps, int leftovers) => leftovers > 0
        ? Loc.T(leftovers == 1 ? "1 reste possible" : $"{leftovers} restes possibles",
            leftovers == 1 ? "1 possible leftover" : $"{leftovers} possible leftovers", $"疑似残留 {leftovers} 项")
        : Loc.T(apps == 1 ? "1 application" : $"{apps} applications",
            apps == 1 ? "1 app" : $"{apps} apps", $"{apps} 个应用");

    public static string OverviewAction(CleanupMode mode) => mode == CleanupMode.Safe
        ? Loc.T("Supprimer définitivement", "Permanently delete", "永久删除")
        : Loc.T("Mettre à la Corbeille", "Move to Recycle Bin", "移入回收站");

    public static string OverviewActionAutomation(CleanupMode mode, string? estimate)
    {
        string action = OverviewAction(mode);
        return estimate is null ? action : Loc.T($"{action} ({estimate})", $"{action} ({estimate})", $"{action}（{estimate}）");
    }

    public static string SafeModeAppCachesHint() => Loc.T(
        "Seuls les caches sûrs de la liste blanche sont supprimés définitivement après confirmation. Pour traiter les éléments « À vérifier », choisissez « Corbeille ».",
        "Only allowlisted safe caches are permanently deleted after confirmation. To handle Check first items, choose Recycle Bin.",
        "仅白名单内的安全缓存经确认后永久删除。如需处理「清理前确认」项，请将清理模式切换至「回收站」。");

    public static string SafeModeDevToolsHint() => Loc.T(
        "Seuls les caches globaux sûrs de la liste blanche peuvent être supprimés définitivement. Choisissez « Corbeille » pour les artefacts de projet, les autres données de développement et pnpm/Playwright.",
        "Only allowlisted safe global caches can be permanently deleted. Choose Recycle Bin for project artifacts, other developer data and pnpm/Playwright.",
        "仅白名单内的全局安全缓存可永久删除。若要清理项目构建产物、其他开发数据及 pnpm/Playwright，请将清理模式切换至「回收站」。");

    public static string RecycleOnlyPageNotice() => Loc.T(
        "Cette page passe toujours par la Corbeille ou le désinstalleur officiel, même si « Définitif » est sélectionné.",
        "This page uses the Recycle Bin or the official uninstaller even when Permanent is selected.",
        "即使选择「永久删除」，此页面也通过回收站或官方卸载程序处理。");
}
