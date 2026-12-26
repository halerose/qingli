using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

/// Formats structured results in the current language, including older history.
internal static class CleanResultText
{
    internal static CleanRetentionReason GroupReason(CleanFailure failure) =>
        failure.RetentionReason ?? (failure.Kind switch
        {
            CleanFailureKind.Sharing or CleanFailureKind.SharingSkipped or CleanFailureKind.AppInUseSkipped => CleanRetentionReason.InUse,
            CleanFailureKind.Inventory or CleanFailureKind.UnverifiedSkipped => CleanRetentionReason.Unverified,
            CleanFailureKind.MoveError or CleanFailureKind.PartialMove => CleanRetentionReason.MoveFailed,
            CleanFailureKind.PermanentDeleteFailed => CleanRetentionReason.PermanentDeleteFailed,
            CleanFailureKind.PermanentDeletePartial => CleanRetentionReason.PermanentDeleteUncertain,
            CleanFailureKind.Emptying => CleanRetentionReason.RecycleBin,
            _ => CleanRetentionReason.Other,
        });

    internal static IEnumerable<CleanRetentionSummary> SummarizeRetained(IEnumerable<CleanFailure> failures) =>
        failures.Where(failure => failure.Kind != CleanFailureKind.Emptying).GroupBy(GroupReason)
            .Select(group => new CleanRetentionSummary(group.Key, group.Count(), group.Sum(failure => failure.Bytes ?? 0),
                group.Count(failure => failure.Bytes is null)));

    internal static string ReasonLabel(CleanRetentionReason reason) => reason switch
    {
        CleanRetentionReason.RecentlyModified => Loc.T("Modifications récentes", "Recently modified", "近期修改"),
        CleanRetentionReason.InUse => Loc.T("Éléments utilisés", "In use", "正在使用"),
        CleanRetentionReason.ProtectedLocation => Loc.T("Emplacements exclus ou protégés", "Excluded or protected", "已排除或受保护"),
        CleanRetentionReason.InspectionLimit => Loc.T("Limite du nombre d’éléments atteinte", "Inspection item limit reached", "超过检查项数上限"),
        CleanRetentionReason.InspectionTimeout => Loc.T("Temps de vérification dépassé", "Inspection timed out", "检查超时"),
        CleanRetentionReason.Unverified => Loc.T("Vérification incomplète", "Inspection incomplete", "检查未完成"),
        CleanRetentionReason.ChangedAfterPreview => Loc.T("Modifié après la vérification", "Changed after review", "检查后发生变化"),
        CleanRetentionReason.MoveFailed => Loc.T("Déplacement impossible", "Could not move", "未能移入回收站"),
        CleanRetentionReason.PermanentDeleteFailed => Loc.T(
            "Suppression définitive impossible", "Could not permanently delete", "未能永久删除"),
        CleanRetentionReason.PermanentDeleteUncertain => Loc.T(
            "Suppression définitive non confirmée", "Permanent deletion unconfirmed", "永久删除结果未确认"),
        CleanRetentionReason.RecycleBin => Loc.T("Corbeille", "Recycle Bin", "回收站"),
        _ => Loc.T("Autres éléments non nettoyés", "Other items not cleaned", "其他未清理项"),
    };

    internal static string RetainedAmount(IEnumerable<CleanRetentionSummary> retained)
    {
        var groups = retained.ToList();
        int count = groups.Sum(group => group.Count);
        int unknown = groups.Sum(group => group.UnknownSizes);
        string amount = count == 0 || count != unknown
            ? ByteFormatter.Format(groups.Sum(group => group.KnownBytes)) : "";
        if (unknown > 0)
        {
            string unknownText = Loc.T($"{unknown} sans taille confirmée", $"{unknown} with unconfirmed size", $"{unknown} 项大小未确认");
            amount = amount.Length == 0 ? unknownText : $"{amount} + {unknownText}";
        }
        return Loc.T($"{count} élément(s) · {amount}", $"{count} item(s) · {amount}", $"{count} 项 · {amount}");
    }

    private static string? Source(CleanFailure failure)
    {
        if (failure.IsCache && !string.IsNullOrWhiteSpace(failure.SourceKey))
        {
            var key = failure.SourceKey;
            return RunningAppDetector.DisplayNameFor(key)
                ?? CacheCatalog.Entries.FirstOrDefault(e => e.Key == key)?.DisplayName
                ?? failure.SourceName;
        }
        return failure.SourceName;
    }

    internal static string Summary(IReadOnlyList<CleanFailure> failures, int skipped, int failed,
        CleanAction action = CleanAction.RecycleBin)
    {
        bool permanent = action == CleanAction.PermanentDelete;
        var phrases = new List<string>();
        if (failures.Any(f => f.Kind is CleanFailureKind.Sharing or CleanFailureKind.SharingSkipped))
            phrases.Add(Loc.T("certains fichiers sont utilisés", "some files are in use", "有些文件正在使用"));
        if (failures.Any(f => f.Kind == CleanFailureKind.AppInUseSkipped))
            phrases.Add(Loc.T("le cache de Microsoft Edge est conservé car le navigateur est ouvert",
                "the Microsoft Edge cache was kept because the browser is running", "Microsoft Edge 正在运行，已保留它的缓存"));
        if (failures.Any(f => f.Kind == CleanFailureKind.UnverifiedSkipped))
            phrases.Add(Loc.T("certains éléments ont été conservés car la vérification était incomplète",
                "some items were kept because the safety check was incomplete", "有些项目未能核实，已保留"));
        if (skipped > failures.Count(f => IsSkipped(f.Kind)) || failures.Any(f => f.Kind == CleanFailureKind.Skipped))
            phrases.Add(Loc.T("certains éléments ont été écartés lors des vérifications",
                "some items were skipped during safety checks", "有些项目未通过清理检查"));
        if (failures.Any(f => f.Kind == CleanFailureKind.Inventory))
            phrases.Add(Loc.T("certains dossiers n’ont pas pu être lus", "some folders could not be read", "有些文件夹无法读取"));
        if (failures.Any(f => f.Kind is CleanFailureKind.MoveError or CleanFailureKind.PartialMove
                or CleanFailureKind.PermanentDeleteFailed))
            phrases.Add(permanent
                ? Loc.T("certains éléments n’ont pas pu être supprimés définitivement",
                    "some items could not be permanently deleted", "部分项目未能永久删除")
                : Loc.T("certains éléments n’ont pas pu être entièrement déplacés vers la Corbeille",
                    "some items could not be fully moved to the Recycle Bin", "有些项目未能完整移入回收站"));
        if (failures.Any(f => f.Kind == CleanFailureKind.Other)
            || failed > 0 && !failures.Any(f => f.Kind is CleanFailureKind.Sharing or CleanFailureKind.MoveError
                or CleanFailureKind.PartialMove or CleanFailureKind.PermanentDeleteFailed
                or CleanFailureKind.PermanentDeletePartial))
            phrases.Add(Loc.T("certains éléments n’ont pas pu être traités pour une raison inconnue",
                "some items could not be processed for an unknown reason", "有些项目处理失败，原因不明"));
        if (failures.Any(f => f.MayBePartial || f.Kind == CleanFailureKind.PermanentDeletePartial))
        {
            if (permanent)
                phrases.Add(Loc.T("une partie du contenu a peut-être été supprimée définitivement",
                    "some contents may have been permanently deleted", "部分内容可能已被永久删除"));
            else if (failures.Any(f => f.Kind != CleanFailureKind.PermanentDeletePartial))
                phrases.Add(Loc.T("une partie du contenu a peut-être été déplacée vers la Corbeille",
                    "some contents may have been moved to the Recycle Bin", "部分内容可能已移入回收站"));
        }

        if (phrases.Count == 0) return "";
        string sentence = phrases.Count == 1 ? phrases[0]
            : string.Join(Loc.T(", ", ", ", "，"), phrases.Take(phrases.Count - 1))
                + Loc.T(" et ", " and ", "，") + phrases[^1];
        return char.ToUpper(sentence[0], Loc.FormattingCulture) + sentence[1..] + Loc.T(".", ".", "。");
    }

    private static bool IsSkipped(CleanFailureKind kind) => kind is
        CleanFailureKind.Skipped or CleanFailureKind.SharingSkipped
        or CleanFailureKind.AppInUseSkipped or CleanFailureKind.UnverifiedSkipped;

    internal static string Detail(CleanFailure failure)
    {
        string reason = failure.RecycleError is { } recycleError && recycleError != CarefulRecycleError.None
            ? RecycleErrorText.Describe(recycleError)
            : failure.SkipReason is { } skipReason && skipReason != PermanentSkipReason.None
                ? PermanentCleanPlanner.Describe(skipReason)
            : failure.Kind switch
            {
                CleanFailureKind.SharingSkipped => Loc.T($"Ignoré : fichier occupé (0x{failure.WindowsErrorCode:X})",
                    $"Skipped: file in use (0x{failure.WindowsErrorCode:X})", $"因文件占用跳过（0x{failure.WindowsErrorCode:X}）"),
                CleanFailureKind.UnverifiedSkipped when failure.WindowsErrorCode is int probeCode => Loc.T(
                    $"Élément conservé, vérification incomplète (0x{probeCode:X})",
                    $"Kept because the check was incomplete (0x{probeCode:X})", $"无法完成检查，已保留此项（0x{probeCode:X}）"),
                CleanFailureKind.Sharing => Loc.T($"Fichier ou sous-élément occupé ; programme non identifié (0x{failure.WindowsErrorCode:X})",
                    $"File or child in use; occupying program unidentified (0x{failure.WindowsErrorCode:X})",
                    $"文件或子项被占用；未能确认占用程序（0x{failure.WindowsErrorCode:X}）"),
                CleanFailureKind.MoveError when failure.WindowsErrorCode is int code => Loc.T(
                    $"Échec de déplacement Windows (0x{code:X})", $"Windows move failed (0x{code:X})", $"Windows 移入失败（0x{code:X}）"),
                CleanFailureKind.PartialMove => Loc.T("Déplacement incomplet ou annulé", "Move incomplete or canceled", "移入未完成或已取消"),
                CleanFailureKind.PermanentDeleteFailed when failure.WindowsErrorCode is int code => Loc.T(
                    $"Échec de suppression définitive (0x{code:X})",
                    $"Permanent delete failed (0x{code:X})", $"永久删除失败（0x{code:X}）"),
                CleanFailureKind.PermanentDeletePartial => Loc.T(
                    "Suppression définitive incomplète ou non confirmée",
                    "Permanent deletion incomplete or unconfirmed", "永久删除未完成或结果未确认"),
                _ => failure.FailureReason is { } permanentReason && permanentReason != PermanentFailureReason.None
                    ? PermanentCleanPlanner.Describe(permanentReason) : failure.Reason
            };
        string? sourceName = Source(failure);
        var source = string.IsNullOrWhiteSpace(sourceName) ? "" : sourceName + " — ";
        var partial = failure.MayBePartial
            ? failure.Kind == CleanFailureKind.PermanentDeletePartial
                ? " " + Loc.T("Le contenu a peut-être été supprimé définitivement.",
                    "Some contents may have been permanently deleted.", "其中内容可能已被永久删除。")
                : " " + Loc.T("Le contenu a peut-être été déplacé en partie.",
                    "Some contents may have moved.", "其中内容可能已部分移入。")
            : "";
        return $"{source}{failure.Path} — {reason}{partial}";
    }
}
