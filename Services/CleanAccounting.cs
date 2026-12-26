using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

public readonly record struct MeasuredSpaceSummary(
    long? Delta,
    int MeasuredVolumes,
    int UnknownVolumes,
    int UnmeasuredRecords)
{
    public bool HasMeasurement => Delta is not null;
    public bool IsComplete => Delta is not null && UnknownVolumes == 0 && UnmeasuredRecords == 0;
}

public static class CleanAccounting
{
    public static long EstimatedLogicalBytes(CleanOutcome outcome) =>
        outcome.Action == CleanAction.PermanentDelete
            ? outcome.DeletedLogicalBytes
            : outcome.MovedEstimatedBytes > 0 ? outcome.MovedEstimatedBytes : outcome.FreedBytes;

    public static long HistoryLogicalBytes(HistoryEntry entry) =>
        entry.Action == CleanAction.PermanentDelete
            ? entry.DeletedLogicalBytes
            : entry.MovedEstimatedBytes > 0 ? entry.MovedEstimatedBytes : entry.FreedBytes;

    public static bool HasMovement(CleanOutcome outcome) =>
        outcome.Action == CleanAction.PermanentDelete ? outcome.DeletedCount > 0 : outcome.MovedCount > 0;

    internal static bool HasPartialUncertainty(CleanOutcome outcome) =>
        outcome.MayBePartial || outcome.Failures.Any(failure => failure.MayBePartial);

    public static string DispositionSummary(CleanOutcome outcome) => MovementSummary(
        outcome.Action, outcome.MovedCount, EstimatedLogicalBytes(outcome),
        outcome.DeletedCount, outcome.DeletedLogicalBytes, outcome.UnknownCount,
        outcome.IsMaintenance, outcome.IsMixedUninstall, HasPartialUncertainty(outcome));

    public static string HistoryDisposition(
        CleanAction action, int itemCount, long freedBytes, long movedEstimatedBytes,
        int deletedCount, long deletedLogicalBytes, int unknownCount, bool isMixedUninstall,
        bool hasPartialUncertainty = false)
    {
        long movedBytes = movedEstimatedBytes > 0 ? movedEstimatedBytes : freedBytes;
        return MovementSummary(action, itemCount, movedBytes, deletedCount, deletedLogicalBytes,
            unknownCount, isMaintenance: false, isMixedUninstall, hasPartialUncertainty);
    }

    public static string HistorySummaryText(HistoryEntry entry)
    {
        var mode = entry.Trigger switch
        {
            "safe" => Loc.T("Nettoyage rapide sécurisé", "Quick safe clean"),
            "scheduled" => Loc.T("Nettoyage planifié", "Scheduled clean"),
            "uninstall" => Loc.T("Désinstallation & nettoyage", "Uninstall & clean"),
            "optimization" => Loc.T("Maintenance système", "System Maintenance"),
            _ => Loc.T("Nettoyage manuel", "Manual clean")
        };
        if (entry.Trigger == "optimization")
            return Loc.T($"{entry.ItemCount} tâche(s) de maintenance · {mode}",
                $"{entry.ItemCount} maintenance task(s) · {mode}", $"{entry.ItemCount} 项维护任务 · {mode}");
        string movement = HistoryDisposition(entry.Action, entry.ItemCount, entry.FreedBytes, entry.MovedEstimatedBytes,
            entry.DeletedCount, entry.DeletedLogicalBytes, entry.UnknownCount, isMixedUninstall: entry.Trigger == "uninstall",
            hasPartialUncertainty: entry.HasPartialUncertainty);
        string status = entry.RecycleBinEmptied ? Loc.T(" · Corbeille vidée", " · Recycle Bin emptied", " · 回收站已清空")
            : entry.RecycleBinEmptyRequested ? Loc.T(" · Corbeille non entièrement vidée", " · Recycle Bin not completely emptied", " · 回收站未能完全清空") : "";
        return $"{movement}{status} · {mode}";
    }

    public static string MovementSummary(
        CleanAction action, int movedCount, long movedBytes, int deletedCount, long deletedBytes,
        int unknownCount = 0, bool isMaintenance = false, bool isMixedUninstall = false,
        bool hasPartialUncertainty = false)
    {
        if (hasPartialUncertainty)
        {
            if (action == CleanAction.RecycleBin && !isMaintenance && !isMixedUninstall && movedCount == 0)
                return WithUnknownCount(PartialMovementSummary(0), unknownCount);
            if (action == CleanAction.PermanentDelete && !isMaintenance && !isMixedUninstall
                && deletedCount <= 0 && deletedBytes <= 0)
                return WithUnknownCount(PartialPermanentSummary(0), unknownCount);
            return MovementSummary(action, movedCount, movedBytes, deletedCount, deletedBytes, unknownCount,
                isMaintenance, isMixedUninstall) + (action == CleanAction.PermanentDelete
                ? Loc.T(" ; une partie du contenu a peut-être été supprimée définitivement",
                    "; some contents may have been permanently deleted", "；部分内容可能已被永久删除")
                : Loc.T(
                    " ; une partie du contenu a peut-être été déplacée vers la Corbeille",
                    "; some contents may have been moved to the Recycle Bin", "；部分内容可能已移入回收站"));
        }
        if (isMaintenance)
        {
            string size = ByteFormatter.Format(movedBytes);
            return WithUnknownCount(Loc.T(
                $"{movedCount} tâche(s) de maintenance traitée(s), taille estimée {size}",
                $"{movedCount} maintenance task(s) processed, estimated size {size}",
                $"已处理 {movedCount} 项维护任务，估算大小 {size}"), unknownCount);
        }
        if (isMixedUninstall || action == CleanAction.Mixed || action == CleanAction.Unknown)
        {
            string size = ByteFormatter.Format(movedBytes);
            return WithUnknownCount(Loc.T(
                $"{movedCount} élément(s) traité(s), taille estimée {size}",
                $"{movedCount} item(s) processed, estimated size {size}",
                $"已处理 {movedCount} 项，估算大小 {size}"), unknownCount);
        }
        if (action == CleanAction.PermanentDelete)
        {
            if (deletedCount <= 0 && deletedBytes <= 0)
                return Loc.T("Aucun élément supprimé définitivement", "No items permanently deleted", "没有永久删除的项目");
            string size = ByteFormatter.Format(deletedBytes);
            return WithUnknownCount(Loc.T(
                $"{deletedCount} élément(s) supprimé(s) définitivement, taille logique {size}",
                $"Permanently deleted {deletedCount} item(s), logical size {size}",
                $"已永久删除 {deletedCount} 项，逻辑大小 {size}"), unknownCount);
        }
        if (movedCount <= 0 && movedBytes <= 0)
        {
            return Loc.T("Aucun élément déplacé vers la Corbeille", "No items moved to Recycle Bin", "没有项目移入回收站");
        }
        {
            string size = ByteFormatter.Format(movedBytes);
            return WithUnknownCount(Loc.T(
                $"{movedCount} élément(s) déplacé(s) vers la Corbeille, taille estimée {size}",
                $"Moved {movedCount} item(s) to Recycle Bin, estimated size {size}",
                $"已移入回收站 {movedCount} 项，估算大小 {size}"), unknownCount);
        }
    }

    private static string PartialMovementSummary(int confirmedCount) => Loc.T(
        $"{confirmedCount} élément(s) confirmé(s) déplacé(s) vers la Corbeille ; une partie du contenu a peut-être été déplacée vers la Corbeille",
        $"Confirmed {confirmedCount} item(s) moved to the Recycle Bin; some contents may have been moved to the Recycle Bin",
        $"已确认移入回收站 {confirmedCount} 项；部分内容可能已移入回收站");

    private static string PartialPermanentSummary(int confirmedCount) => Loc.T(
        $"{confirmedCount} élément(s) confirmé(s) supprimé(s) définitivement ; une partie du contenu a peut-être été supprimée définitivement",
        $"Confirmed {confirmedCount} item(s) permanently deleted; some contents may have been permanently deleted",
        $"已确认永久删除 {confirmedCount} 项；部分内容可能已被永久删除");

    private static string WithUnknownCount(string text, int unknownCount) => unknownCount <= 0 ? text
        : text + Loc.T(
            $" ({unknownCount} élément(s) de taille inconnue)",
            $" ({unknownCount} with unknown size)",
            $"（{unknownCount} 项大小未知）");

    public static string OutcomeSubtitle(CleanOutcome outcome)
    {
        if (outcome.IsMaintenance || outcome.IsMixedUninstall)
            return Loc.T("Taille traitée (estimation)", "Size processed (estimate)", "已处理项目大小（估算）");
        if (outcome.Action == CleanAction.PermanentDelete)
            return Loc.T("Suppression définitive (taille logique)", "Permanently deleted (logical size)", "已永久删除（逻辑大小）");
        if (!HasMovement(outcome))
            return HasPartialUncertainty(outcome)
                ? PartialMovementSummary(0)
                : Loc.T("Aucun élément déplacé vers la Corbeille", "No items moved to the Recycle Bin", "没有项目移入回收站");
        return Loc.T("Déplacés vers la Corbeille (taille estimée, espace non encore libéré)",
            "Moved to Recycle Bin (estimated size; space not yet freed)", "已移入回收站（大小为估算，空间尚未释放）");
    }

    public static string SignedBytes(long? delta)
    {
        if (delta is not long value) return Loc.T("non mesurée", "not measured", "未能测量");
        if (value == 0) return "0";
        return (value > 0 ? "+" : "-") + ByteFormatter.Format(Math.Abs(value));
    }

    public static string VolumeSpaceSummary(IReadOnlyList<VolumeSpaceDelta>? volumes)
    {
        string details;
        if (volumes is null || volumes.Count == 0)
            details = Loc.T("non mesurée", "not measured", "未能测量");
        else
            details = string.Join(Loc.T(" ; ", "; ", "；"),
                volumes.Select(volume => $"{volume.RootPath.TrimEnd('\\', '/')} {SignedBytes(volume.Delta)}"));
        return Loc.T(
            $"Variation mesurée de l'espace libre sur le disque cible : {details} (influencée par les écritures concurrentes, la compression et la libération différée)",
            $"Measured free-space change on target drive(s): {details} (affected by concurrent writes, compression and delayed release)",
            $"目标盘可用空间实测变化：{details}（受并发写入、压缩和延迟释放影响）");
    }

    public static MeasuredSpaceSummary SummarizeMeasuredSpace(IEnumerable<HistoryEntry>? entries)
    {
        if (entries is null) return default;
        long total = 0;
        int measured = 0, unknown = 0, records = 0;
        bool overflow = false;
        foreach (var entry in entries)
        {
            var volumes = entry.Volumes;
            if (volumes is null || volumes.Count == 0)
            {
                records++;
                continue;
            }
            foreach (var volume in volumes)
            {
                if (volume.Delta is long delta)
                {
                    measured++;
                    if (!overflow)
                    {
                        try { total = checked(total + delta); }
                        catch (OverflowException) { overflow = true; }
                    }
                }
                else unknown++;
            }
        }
        return new(overflow || measured == 0 ? null : total, measured, unknown, records);
    }

    public static string MeasuredSpaceText(MeasuredSpaceSummary summary)
    {
        if (summary.Delta is not long delta)
            return Loc.T(
                "Variation mesurée de l'espace libre : non mesurée",
                "Measured free-space change: not measured",
                "目标盘可用空间实测变化：未能测量");
        string amount = SignedBytes(delta);
        if (summary.IsComplete)
            return Loc.T(
                $"Variation mesurée de l'espace libre : {amount}",
                $"Measured free-space change: {amount}",
                $"目标盘可用空间实测变化：{amount}");
        var details = new List<string>();
        if (summary.UnknownVolumes > 0)
            details.Add(Loc.T(
                $"{summary.UnknownVolumes} cible(s) non mesurée(s)",
                $"{summary.UnknownVolumes} unmeasured target(s)",
                $"{summary.UnknownVolumes} 个未测目标"));
        if (summary.UnmeasuredRecords > 0)
            details.Add(Loc.T(
                $"{summary.UnmeasuredRecords} enregistrement(s) sans mesure",
                $"{summary.UnmeasuredRecords} record(s) without measurement",
                $"{summary.UnmeasuredRecords} 条无实测记录"));
        string included = string.Join(Loc.T(", ", ", ", "，"), details);
        return Loc.T(
            $"Total partiel mesuré : {amount} (inclut {included})",
            $"Partial measured total: {amount} (includes {included})",
            $"部分实测合计：{amount}（含 {included}）");
    }

    public static string LifetimeSummary(IEnumerable<HistoryEntry>? entries)
    {
        var list = entries?.ToList() ?? [];
        long logical = 0;
        foreach (var entry in list) logical = checked(logical + HistoryLogicalBytes(entry));
        string estimated = ByteFormatter.Format(logical);
        string measured = MeasuredSpaceText(SummarizeMeasuredSpace(list));
        return Loc.T(
            $"Taille estimée traitée (non mesurée) : {estimated} · {measured}",
            $"Estimated processed size (not measured): {estimated} · {measured}",
            $"估算处理大小（非实测释放）：{estimated} · {measured}");
    }
}
