using PurgeWin.Utilities;

namespace PurgeWin.Services;

/// Localized display text for structured CarefulRecycleAdapter failures.
/// English and French output never contains CJK characters.
public static class RecycleErrorText
{
    public static string Describe(CarefulRecycleError error) =>
        Loc.T(DescribeFr(error), DescribeEn(error), DescribeZh(error));

    public static string DescribeFr(CarefulRecycleError error) => error switch
    {
        CarefulRecycleError.InvalidPath => "Chemin invalide",
        CarefulRecycleError.ProtectedLocation => "Emplacement protégé : opération refusée",
        CarefulRecycleError.NotFound => "Élément introuvable",
        CarefulRecycleError.ReparsePoint => "Lien ou jonction : recyclage refusé",
        CarefulRecycleError.PathUnverifiable => "Chemin impossible à vérifier",
        CarefulRecycleError.NotInAllowlist => "Chemin hors de la liste autorisée ou du périmètre",
        CarefulRecycleError.UnsupportedVolume => "Type de volume non pris en charge pour la Corbeille",
        CarefulRecycleError.RecycleBinDisabled => "Corbeille désactivée sur ce volume : élément conservé",
        CarefulRecycleError.RecycleBinCapacityExceeded => "Corbeille pleine ou capacité insuffisante : élément conservé",
        CarefulRecycleError.RecycleBinPolicyUnverifiable => "Politique de Corbeille non vérifiable : élément conservé",
        CarefulRecycleError.PreDeleteRecycleFlagMissing => "Indicateur de recyclage absent : opération annulée",
        CarefulRecycleError.PostDeleteFailed => "Échec signalé par Windows lors du recyclage",
        CarefulRecycleError.RecycleTargetMissing => "Élément recyclé non confirmé par Windows",
        CarefulRecycleError.RecycleTargetNotInRecycleBin => "Élément non placé dans la Corbeille",
        CarefulRecycleError.OperationFailed => "Échec de l’opération de recyclage Windows",
        CarefulRecycleError.OperationAborted => "Opération de recyclage annulée",
        CarefulRecycleError.NoDeleteObserved => "Résultat du recyclage non confirmé",
        CarefulRecycleError.ComFailure => "Erreur du composant de recyclage Windows",
        CarefulRecycleError.PreDeleteTargetMismatch => "Cible modifiée avant le recyclage : opération annulée",
        _ => "Échec du recyclage sécurisé",
    };

    public static string DescribeEn(CarefulRecycleError error) => error switch
    {
        CarefulRecycleError.InvalidPath => "Invalid path",
        CarefulRecycleError.ProtectedLocation => "Protected location: operation refused",
        CarefulRecycleError.NotFound => "Item not found",
        CarefulRecycleError.ReparsePoint => "Symlink or junction: recycle refused",
        CarefulRecycleError.PathUnverifiable => "Path could not be verified",
        CarefulRecycleError.NotInAllowlist => "Path outside the allowlist or active scope",
        CarefulRecycleError.UnsupportedVolume => "Unsupported volume type for the Recycle Bin",
        CarefulRecycleError.RecycleBinDisabled => "Recycle Bin is disabled on this volume: item kept",
        CarefulRecycleError.RecycleBinCapacityExceeded => "Recycle Bin full or capacity insufficient: item kept",
        CarefulRecycleError.RecycleBinPolicyUnverifiable => "Recycle Bin policy could not be verified: item kept",
        CarefulRecycleError.PreDeleteRecycleFlagMissing => "Recycle flag missing: operation aborted",
        CarefulRecycleError.PostDeleteFailed => "Windows reported a recycle failure",
        CarefulRecycleError.RecycleTargetMissing => "Recycled item not confirmed by Windows",
        CarefulRecycleError.RecycleTargetNotInRecycleBin => "Item was not placed in the Recycle Bin",
        CarefulRecycleError.OperationFailed => "Windows recycle operation failed",
        CarefulRecycleError.OperationAborted => "Recycle operation aborted",
        CarefulRecycleError.NoDeleteObserved => "Recycle result could not be confirmed",
        CarefulRecycleError.ComFailure => "Windows recycle component error",
        CarefulRecycleError.PreDeleteTargetMismatch => "Target changed before recycling: operation aborted",
        _ => "Careful recycle failed",
    };

    public static string DescribeZh(CarefulRecycleError error) => error switch
    {
        CarefulRecycleError.InvalidPath => "路径无效",
        CarefulRecycleError.ProtectedLocation => "受保护位置，已拒绝操作",
        CarefulRecycleError.NotFound => "找不到项目",
        CarefulRecycleError.ReparsePoint => "链接或联接点，已拒绝回收",
        CarefulRecycleError.PathUnverifiable => "无法验证路径",
        CarefulRecycleError.NotInAllowlist => "路径不在白名单或当前范围内",
        CarefulRecycleError.UnsupportedVolume => "回收站不支持此卷类型",
        CarefulRecycleError.RecycleBinDisabled => "此卷回收站已禁用，已保留该项目",
        CarefulRecycleError.RecycleBinCapacityExceeded => "回收站已满或容量不足，已保留该项目",
        CarefulRecycleError.RecycleBinPolicyUnverifiable => "无法验证回收站策略，已保留该项目",
        CarefulRecycleError.PreDeleteRecycleFlagMissing => "缺少回收标志，操作已中止",
        CarefulRecycleError.PostDeleteFailed => "Windows 报告回收失败",
        CarefulRecycleError.RecycleTargetMissing => "未能确认 Windows 已将项目移入回收站",
        CarefulRecycleError.RecycleTargetNotInRecycleBin => "项目未进入回收站",
        CarefulRecycleError.OperationFailed => "Windows 回收操作失败",
        CarefulRecycleError.OperationAborted => "回收操作已中止",
        CarefulRecycleError.NoDeleteObserved => "未能确认回收结果",
        CarefulRecycleError.ComFailure => "Windows 回收组件错误",
        CarefulRecycleError.PreDeleteTargetMismatch => "回收前目标已变化，操作已中止",
        _ => "安全回收失败",
    };
}
