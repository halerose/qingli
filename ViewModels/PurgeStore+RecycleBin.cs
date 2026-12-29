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

#if PURGE_UX_TEST
    internal string[]? TestRestorePaths { get; set; }
    internal Func<IReadOnlyList<string>, Task<TrashActionResult>>? TestRestoreTrash { get; set; }
#endif
    private Task<TrashActionResult> RestoreTrashAsync(IReadOnlyList<string> roots, string[] targets)
    {
#if PURGE_UX_TEST
        if (TestRestoreTrash is { } test) return test(roots);
#endif
        return RecycleBin.RestoreAsync(roots, targets);
    }

    private TrashActionResult UnsafeRestore()
    {
        SetTrashActionMessage("Destination de restauration non vérifiée. Restauration annulée.",
            "Could not verify the restore destination. Nothing was restored.",
            "无法确认恢复目标，已取消恢复。");
        return new(0, [TrashActionMessage]);
    }

    public async Task<TrashActionResult?> ActOnTrashAsync(bool restore, IReadOnlyList<string>? roots,
        IReadOnlyList<RecycleBinVolumeStamp>? frozenStamps)
    {
        if (!HasActiveDrives) return null;
        var scopedRoots = (roots ?? ActiveDriveRoots).ToArray();
        if (scopedRoots.Length == 0) return null;
        var stamps = frozenStamps?.ToArray();
        IReadOnlyList<VolumeIdentity>? frozenVolumes = null;
        if (stamps is not null)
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
            frozenVolumes = NormalizeAdmissionVolumes(stamps.Select(stamp =>
                VolumeIdentity.FromPhysical(stamp.VolumeGuid, stamp.SerialNumber, stamp.RootPath)));
        }
        else if (!restore)
        {
            return new TrashActionResult(0, [Loc.T("Confirmation des volumes incorrecte",
                "Invalid volume confirmation", "卷确认信息无效")]);
        }
        string[] targets = [], parents = [];
        if (restore)
        {
            var restoreContext = CurrentScanContext;
            try
            {
                targets =
#if PURGE_UX_TEST
                    TestRestorePaths ??
#endif
                    await RecycleBin.CaptureRestoreTargetsAsync(scopedRoots, restoreContext.Token);
                if (!_scopeSession.IsCurrent(restoreContext)) return null;
                parents = targets.Select(path => Path.GetDirectoryName(path) ?? "")
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (!RecycleBin.SafeRestoreParents(parents)) return UnsafeRestore();
            }
            catch (Exception) { return UnsafeRestore(); }
        }
        var targetValues = stamps is not null
            ? stamps.Select(stamp => $"{stamp.RootPath}|{stamp.VolumeGuid}|{stamp.SerialNumber}").ToList()
            : scopedRoots.ToList();
        var request = new AdmissionWriteRequest
        {
            TargetPaths = restore ? scopedRoots.Concat(parents).ToArray() : [],
            TargetValues = targetValues,
            ExplicitVolumes = frozenVolumes,
            RequiredCategories = [],
            RescanCategories = restore ? [CleanCategory.LargeFiles, CleanCategory.OneDrive,
                CleanCategory.AppCaches, CleanCategory.DevGlobalCaches, CleanCategory.DevDeep,
                CleanCategory.Uninstaller, CleanCategory.EverythingElse] : [],
            TrackSelection = false,
            WaitDuplicateCheck = restore,
            RescanInterrupted = true,
            VolumesStillMatch = () => (stamps is null || RecycleBin.VerifyVolumeStamps(stamps).Count == 0)
                && (!restore || RecycleBin.SafeRestoreParents(parents)),
        };
        if (!TryBeginWriteAdmission(request, out var admission) || admission is null) return null;
        var run = restore ? null : new CleanProgress(0);
        IDisposable? ownership = null;
        bool released = false;
        try
        {
            run?.SetStage(CleanStage.EmptyingBin);
            if (run is not null) ActiveClean = run;
            IsCleaning = true;
            CleaningLabel = restore ? Loc.T("Restauration demandée à Windows…", "Requesting restore from Windows…")
                : Loc.T("Vidage de la Corbeille…", "Emptying Recycle Bin…");
            NotifyScope();
            ownership = admission.EnterOwnership();
            var context = _scopeSession.Current;
            if (!await PrepareWriteAdmissionAsync(admission, context.Token)) return null;
            if (!ValidateWriteAdmissionNow(admission)) return null;
            RecycleBin.RestoreParentPins? restorePins = null;
            if (restore)
            {
                restorePins = RecycleBin.PinRestoreParents(parents, admission.Volumes);
                if (restorePins is null) return UnsafeRestore();
            }
            TrashActionResult result;
            try
            {
                admission.BeginWrite();
                result = restore ? await RestoreTrashAsync(scopedRoots, targets) : await RecycleBin.EmptyAsync(scopedRoots, stamps!);
            }
            finally
            {
                restorePins?.Dispose();
            }
            if (restore && DuplicateOverlaps(admission.VolumeKeys, includeCompleted: true))
                InvalidateDuplicateCheck(clearMarkers: true);
            ownership?.Dispose();
            ownership = null;
            admission.Dispose();
            released = true;
            try { await admission.LocalRescanTask; } catch { }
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
        finally
        {
            ownership?.Dispose();
            admission.Dispose();
            if (ReferenceEquals(ActiveClean, run) && run is not null) ActiveClean = null;
            IsCleaning = false; CleaningLabel = ""; RefreshDisk(); NotifyScope();
            _ = released;
        }
    }
}
