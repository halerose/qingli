using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

public sealed partial class HistoryEntry
{
    [JsonIgnore]
    public Visibility FailureDetailsVisibility => Failures.Count > 0 || Skipped.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    [JsonIgnore]
    public string FailureDetailsLabel => Loc.T("Voir les éléments non nettoyés", "View items not cleaned", "查看未清理项");

    [JsonIgnore]
    public string FailureDetailsText => string.Join("\n", Failures.Count > 0 ? Failures.Select(CleanResultText.Detail) : Skipped);

    [JsonIgnore]
    public string DateText => Date.ToString(Loc.CurrentLanguage switch
    {
        "zh" => "yyyy年M月d日 HH:mm",
        "en" => "MMM d, yyyy HH:mm",
        _ => "dd/MM/yyyy HH:mm"
    }, Loc.FormattingCulture);

    [JsonIgnore]
    public long LogicalBytes => Action == CleanAction.PermanentDelete
        ? DeletedLogicalBytes
        : MovedEstimatedBytes > 0 ? MovedEstimatedBytes : FreedBytes;

    [JsonIgnore]
    public string FreedText => Action == CleanAction.PermanentDelete
        ? ByteFormatter.Format(DeletedLogicalBytes)
        : "≈ " + ByteFormatter.Format(LogicalBytes);

    [JsonIgnore]
    public string VolumeSummaryText => CleanAccounting.VolumeSpaceSummary(Volumes);

    [JsonIgnore]
    public string SummaryText
    {
        get
        {
            var mode = Trigger switch
            {
                "safe" => Loc.T("Nettoyage rapide sécurisé", "Quick safe clean"),
                "scheduled" => Loc.T("Nettoyage planifié", "Scheduled clean"),
                "uninstall" => Loc.T("Désinstallation & nettoyage", "Uninstall & clean"),
                "optimization" => Loc.T("Maintenance système", "System Maintenance"),
                _ => Loc.T("Nettoyage manuel", "Manual clean")
            };
            if (Trigger == "optimization")
                return Loc.T($"{ItemCount} tâche(s) de maintenance · {mode}",
                    $"{ItemCount} maintenance task(s) · {mode}", $"{ItemCount} 项维护任务 · {mode}");
            string movement = CleanAccounting.HistoryDisposition(Action, ItemCount, FreedBytes, MovedEstimatedBytes,
                DeletedCount, DeletedLogicalBytes, UnknownCount, isMixedUninstall: Trigger == "uninstall");
            string status = RecycleBinEmptied ? Loc.T(" · Corbeille vidée", " · Recycle Bin emptied", " · 回收站已清空")
                : RecycleBinEmptyRequested ? Loc.T(" · Corbeille non entièrement vidée", " · Recycle Bin not completely emptied", " · 回收站未能完全清空") : "";
            return $"{movement}{status} · {mode}";
        }
    }
}
