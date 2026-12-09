using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

/// Formats structured results in the current language, including older history.
internal static class CleanResultText
{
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

    internal static string Summary(IEnumerable<CleanFailure> failures)
    {
        var items = failures.Where(f => f.Kind != CleanFailureKind.Emptying).ToList();
        var lines = new List<string>();
        foreach (var group in items.GroupBy(Source))
        {
            string subject = string.IsNullOrWhiteSpace(group.Key)
                ? Loc.T("Autres éléments", "Other items", "其他项目") : group.Key!;
            int occupied = group.Count(f => f.Kind == CleanFailureKind.SharingSkipped);
            int skipped = group.Count(f => f.Kind == CleanFailureKind.Skipped);
            int inventory = group.Count(f => f.Kind == CleanFailureKind.Inventory);
            int failed = group.Count() - occupied - skipped - inventory;
            var parts = new List<string>();
            if (occupied > 0) parts.Add(Loc.T($"{occupied} ignoré(s), car occupé(s)", $"{occupied} skipped because in use", $"{occupied} 项因占用跳过"));
            if (skipped > 0) parts.Add(Loc.T($"{skipped} ignoré(s)", $"{skipped} skipped", $"跳过 {skipped} 项"));
            if (failed > 0) parts.Add(Loc.T($"{failed} non nettoyé(s)", $"{failed} not cleaned", $"{failed} 项未清理"));
            if (inventory > 0) parts.Add(Loc.T($"{inventory} problème(s) d’inventaire", $"{inventory} inventory issue(s)", $"盘点有 {inventory} 项异常"));
            lines.Add(subject + Loc.T(" : ", ": ", "：") + string.Join(Loc.T(" · ", " · ", "，"), parts));
        }
        if (items.Any(f => f.MayBePartial))
            lines.Add(Loc.T("Certains contenus ont peut-être été déplacés en partie.",
                "Some contents may have been moved partially.", "部分文件可能已移入回收站。"));
        return string.Join("\n", lines);
    }

    internal static string Detail(CleanFailure failure)
    {
        string reason = failure.Kind switch
        {
            CleanFailureKind.SharingSkipped => Loc.T($"Ignoré : fichier occupé (0x{failure.WindowsErrorCode:X})",
                $"Skipped: file in use (0x{failure.WindowsErrorCode:X})", $"因文件占用跳过（0x{failure.WindowsErrorCode:X}）"),
            CleanFailureKind.Sharing => Loc.T($"Fichier ou sous-élément occupé ; programme non identifié (0x{failure.WindowsErrorCode:X})",
                $"File or child in use; occupying program unidentified (0x{failure.WindowsErrorCode:X})",
                $"文件或子项被占用；未能确认占用程序（0x{failure.WindowsErrorCode:X}）"),
            CleanFailureKind.MoveError when failure.WindowsErrorCode is int code => Loc.T(
                $"Échec de déplacement Windows (0x{code:X})", $"Windows move failed (0x{code:X})", $"Windows 移入失败（0x{code:X}）"),
            CleanFailureKind.PartialMove => Loc.T("Déplacement incomplet ou annulé", "Move incomplete or canceled", "移入未完成或已取消"),
            _ => failure.Reason
        };
        string? sourceName = Source(failure);
        var source = string.IsNullOrWhiteSpace(sourceName) ? "" : sourceName + " — ";
        var partial = failure.MayBePartial ? " " + Loc.T("Le contenu a peut-être été déplacé en partie.",
            "Some contents may have moved.", "其中内容可能已部分移入。") : "";
        return $"{source}{failure.Path} — {reason}{partial}";
    }
}
