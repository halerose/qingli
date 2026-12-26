using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.ViewModels;

public sealed record ResultRecycleBinEmpty(
    TrashActionResult Result, IReadOnlyList<VolumeSpaceDelta> Volumes, string Message);

public sealed partial class PurgeStore
{
    /// <summary>
    /// Empties only the Recycle Bin roots backed by verified volume identities
    /// recorded on this cleanup outcome, after re-verifying the frozen original
    /// volume GUID and serial number against the current disk. It performs an
    /// independent volume-space measurement and never rewrites the previous
    /// cleanup outcome or its history entry.
    /// </summary>
    public async Task<ResultRecycleBinEmpty?> EmptyResultRecycleBinAsync(
        CleanOutcome? outcome, IReadOnlyList<string>? roots)
    {
        if (outcome is null || Mode != CleanupMode.Careful || !CleanResultCta.ShouldShowEmptyButton(outcome, Mode)) return null;
        if (IsCleaning || IsScanning || ActiveClean is not null || !HasActiveDrives) return null;
        var scopedRoots = CleanResultCta.ResultRoots(outcome);
        if (scopedRoots.Count == 0 || !CleanResultCta.IsBoundToOutcome(outcome, roots)) return null;
        var frozen = CleanResultCta.ResultStamps(outcome);
        if (!RecycleBin.HasExactConfirmation(scopedRoots, frozen))
            return new ResultRecycleBinEmpty(
                new TrashActionResult(0, [Loc.T("Confirmation des volumes incorrecte",
                    "Invalid volume confirmation", "卷确认信息无效")]),
                [],
                Loc.T("Confirmation des volumes manquante ou incorrecte. Aucun vidage effectué.",
                    "Missing or mismatched volume confirmation. Nothing was emptied.",
                    "卷确认信息缺失或不匹配，未清空任何内容。"));
        var identityFailures = RecycleBin.VerifyVolumeStamps(frozen, sinceCleanup: true);
        if (identityFailures.Count > 0)
            return new ResultRecycleBinEmpty(
                new TrashActionResult(0, identityFailures), [],
                Loc.T("Les volumes ont changé depuis le nettoyage. Aucun vidage n'a été effectué ; confirmez à nouveau.",
                    "Volumes changed since cleanup. Nothing was emptied; confirm again.",
                    "卷已在清理后发生变化，未清空任何内容；请重新确认。"));
        VolumeSpaceSession? sampler = null;
        try { sampler = VolumeSpaceSampler.Begin(scopedRoots); }
        catch { }
        var action = await ActOnTrashAsync(false, scopedRoots, frozen);
        IReadOnlyList<VolumeSpaceDelta> volumes;
        try { volumes = sampler?.Complete() ?? []; }
        catch { volumes = []; }
        if (action is null) return null;
        var message = TrashActionMessage + Environment.NewLine + CleanAccounting.VolumeSpaceSummary(volumes);
        return new ResultRecycleBinEmpty(action, volumes, message);
    }
}
