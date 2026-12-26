using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    private string _trashActionMessageFr = "", _trashActionMessageEn = "", _trashActionMessageZh = "";
    public string TrashActionMessage => Loc.T(_trashActionMessageFr, _trashActionMessageEn, _trashActionMessageZh);

    private void SetTrashActionMessage(string fr, string en, string zh)
    {
        _trashActionMessageFr = fr;
        _trashActionMessageEn = en;
        _trashActionMessageZh = zh;
        OnPropertyChanged(nameof(TrashActionMessage));
    }

    public async Task<TrashActionResult?> ActOnTrashAsync(bool restore, IReadOnlyList<string>? roots,
        IReadOnlyList<RecycleBinVolumeStamp>? frozenStamps)
    {
        if (IsCleaning || IsScanning || ActiveClean is not null || !HasActiveDrives) return null;
        var scopedRoots = (roots ?? ActiveDriveRoots).ToArray();
        if (scopedRoots.Length == 0) return null;
        var stamps = frozenStamps?.ToArray();
        if (!restore)
        {
            var identityFailures = RecycleBin.HasExactConfirmation(scopedRoots, stamps)
                ? RecycleBin.VerifyVolumeStamps(stamps)
                : [Loc.T("Confirmation des volumes incorrecte", "Invalid volume confirmation", "卷确认信息无效")];
            if (identityFailures.Count > 0)
            {
                SetTrashActionMessage(
                    "Les volumes ont changé depuis la confirmation. Aucun vidage n'a été effectué ; confirmez à nouveau.",
                    "Volumes changed since confirmation. Nothing was emptied; confirm again.",
                    "卷已在确认后发生变化，未清空任何内容；请重新确认。");
                return new TrashActionResult(0, identityFailures);
            }
        }
        var run = restore ? null : new CleanProgress(0);
        run?.SetStage(CleanStage.EmptyingBin);
        if (run is not null) ActiveClean = run;
        IsCleaning = true;
        CleaningLabel = restore ? Loc.T("Restauration demandée à Windows…", "Requesting restore from Windows…")
            : Loc.T("Vidage de la Corbeille…", "Emptying Recycle Bin…");
        NotifyScope();
        try
        {
            var result = restore ? await RecycleBin.RestoreAsync(scopedRoots) : await RecycleBin.EmptyAsync(scopedRoots, stamps!);
            if (!restore && result.Failures.Count > 0)
            {
                string details = string.Join(Environment.NewLine, result.Failures);
                SetTrashActionMessage($"Volumes vidés : {result.Requested}. {details}",
                    $"Volumes emptied: {result.Requested}. {details}", $"已清空 {result.Requested} 个卷。{details}");
            }
            else if (result.Failures.Count > 0)
                SetTrashActionMessage("Opération partielle. Certains éléments nécessitent une action dans Windows.",
                    "Partial operation. Some items need attention in Windows.",
                    "操作部分完成。请在 Windows 中检查其余项目。");
            else if (restore)
                SetTrashActionMessage($"Restauration de {result.Requested} éléments demandée à Windows.",
                    $"Restore requested for {result.Requested} items in Windows.",
                    $"已请求 Windows 恢复 {result.Requested} 项。");
            else if (result.Requested == 0)
                SetTrashActionMessage("Aucun élément à vider dans ce périmètre.", "No items to empty in this scope.", "此范围的回收站内没有可清空的项目。");
            else SetTrashActionMessage("La Corbeille du périmètre a été vidée.",
                    "The Recycle Bin for this scope has been emptied.", "此范围的回收站已清空。");
            return result;
        }
        finally { if (ReferenceEquals(ActiveClean, run) && run is not null) ActiveClean = null;
            IsCleaning = false; CleaningLabel = ""; RefreshDisk(); NotifyScope(); }
    }
}
