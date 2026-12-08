using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

/// Formats structured results at display time, independently of the language used to clean.
internal static class CleanResultText
{
    internal static string Summary(IEnumerable<CleanFailure> failures)
    {
        return string.Join("\n", failures.Where(f => f.Kind != CleanFailureKind.Emptying)
            .GroupBy(f => (f.SourceName, f.IsCache, f.Kind, f.WindowsErrorCode, f.MayBePartial))
            .Select(g => Describe(g.Key.SourceName, g.Key.IsCache, g.Key.Kind, g.Key.WindowsErrorCode, g.Key.MayBePartial, g.Count())));
    }

    private static string Describe(string? source, bool cache, CleanFailureKind kind, int? code, bool partial, int count)
    {
        string subject = string.IsNullOrWhiteSpace(source)
            ? Loc.T("Éléments", "Items", "相关项目")
            : cache ? Loc.T($"Cache de {source}", $"{source} cache", $"{source} 的缓存") : source;
        string line = kind switch
        {
            CleanFailureKind.Sharing => Loc.T(
                $"{subject} : {count} élément(s) ou sous-élément(s) occupé(s). Programme non identifié.",
                $"{subject}: {count} item(s) have a file or child in use. The occupying program could not be identified.",
                $"{subject}：{count} 项的文件或子项被占用；未能确认占用程序。"),
            CleanFailureKind.MoveError => Loc.T(
                $"{subject} : {count} échec(s) de déplacement Windows (code 0x{code:X}).",
                $"{subject}: {count} Windows move failure(s) (code 0x{code:X}).",
                $"{subject}：{count} 项移入失败（Windows 代码 0x{code:X}）。"),
            CleanFailureKind.PartialMove => Loc.T(
                $"{subject} : {count} déplacement(s) incomplet(s) ou annulé(s).",
                $"{subject}: {count} move(s) incomplete or canceled.",
                $"{subject}：{count} 项移入未完成或已取消。"),
            CleanFailureKind.Inventory => Loc.T(
                $"{subject} : {count} problème(s) pendant l'inventaire.",
                $"{subject}: {count} inventory issue(s).",
                $"{subject}：盘点时有 {count} 项异常。"),
            CleanFailureKind.Skipped => Loc.T(
                $"{subject} : {count} élément(s) ignoré(s).",
                $"{subject}: {count} item(s) skipped.",
                $"{subject}：跳过 {count} 项。"),
            _ => Loc.T($"{subject} : {count} problème(s).", $"{subject}: {count} issue(s).", $"{subject}：{count} 项异常。")
        };
        return partial ? line + " " + Loc.T("Un déplacement partiel est possible.",
            "Some contents may have moved.", "其中内容可能已部分移入。") : line;
    }

    internal static string Detail(CleanFailure failure)
    {
        string reason = failure.Kind switch
        {
            CleanFailureKind.Sharing => Loc.T($"Fichier ou sous-élément occupé ; programme non identifié (0x{failure.WindowsErrorCode:X})",
                $"File or child in use; occupying program unidentified (0x{failure.WindowsErrorCode:X})",
                $"文件或子项被占用；未能确认占用程序（0x{failure.WindowsErrorCode:X}）"),
            CleanFailureKind.MoveError when failure.WindowsErrorCode is int code => Loc.T(
                $"Échec de déplacement Windows (0x{code:X})", $"Windows move failed (0x{code:X})", $"Windows 移入失败（0x{code:X}）"),
            CleanFailureKind.PartialMove => Loc.T("Déplacement incomplet ou annulé", "Move incomplete or canceled", "移入未完成或已取消"),
            _ => failure.Reason
        };
        return $"{failure.Path} — {reason}";
    }
}
