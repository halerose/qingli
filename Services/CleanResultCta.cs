using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

/// Pure rules for the completion page Recycle Bin action. The CTA is derived
/// only from the verified volume identities that actually received a confirmed
/// moved item (or a possibly partial move) in that specific cleanup outcome,
/// never from the active drive scope, "ALL", pure failures or unverified roots.
public static class CleanResultCta
{
    public static bool ShowsRecoveryHint(CleanOutcome? outcome, CleanupMode mode) => mode == CleanupMode.Careful
        && outcome is not null
        && outcome.Action == CleanAction.RecycleBin
        && !outcome.IsMaintenance
        && !outcome.IsMixedUninstall
        && (outcome.MovedCount > 0 || CleanAccounting.HasPartialUncertainty(outcome));

    public static IReadOnlyList<string> ResultRoots(CleanOutcome? outcome) =>
        DriveVolumes(outcome).Select(volume => volume.RootPath).ToArray();

    public static IReadOnlyList<RecycleBinVolumeStamp> ResultStamps(CleanOutcome? outcome) =>
        DriveVolumes(outcome)
            .Select(volume => new RecycleBinVolumeStamp(volume.RootPath, volume.VolumeGuid, volume.SerialNumber, ""))
            .ToArray();

    public static bool ShouldShowEmptyButton(CleanOutcome? outcome, CleanupMode mode) =>
        ShowsRecoveryHint(outcome, mode) && ResultRoots(outcome).Count > 0;

    /// Re-verifies every frozen cleanup-result volume identity against the
    /// current disk before the user confirms emptying the Recycle Bin. A
    /// missing volume, swapped drive letter, changed GUID or changed serial
    /// rejects the empty instead of replacing the old identity with the new disk.
    public static IReadOnlyList<string> VerifyResultVolumes(
        CleanOutcome? outcome, Func<string, RecycleBinVolumeStamp?>? capture = null)
    {
        var stamps = ResultStamps(outcome);
        if (stamps.Count == 0) return [];
        return RecycleBin.VerifyVolumeStamps(stamps, capture ?? (root => RecycleBin.CaptureVolumeStamp(root)), sinceCleanup: true);
    }

    public static bool IsBoundToOutcome(CleanOutcome? outcome, IReadOnlyList<string>? roots)
    {
        if (outcome is null || roots is null || roots.Count == 0) return false;
        var expected = ResultRoots(outcome);
        if (expected.Count == 0 || roots.Count != expected.Count) return false;
        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            var value = VolumeSpaceSampler.NormalizeRoot(root);
            if (value is null || !normalized.Add(value)) return false;
        }
        return expected.All(normalized.Contains);
    }

    /// <summary>
    /// Matches the actual moved or possibly partial paths of one cleanup to the
    /// verified volume snapshots captured when that cleanup started. Unresolved
    /// snapshots without a valid GUID and serial number never qualify.
    /// </summary>
    public static IReadOnlyList<CleanVolumeIdentity> MatchResultVolumes(
        IReadOnlyList<VolumeSpaceTarget>? snapshots, IEnumerable<string>? verifiedPaths)
    {
        var result = new List<CleanVolumeIdentity>();
        if (snapshots is null || verifiedPaths is null) return result;
        var verified = snapshots
            .Where(snapshot => !string.IsNullOrWhiteSpace(snapshot.RootPath)
                && !string.IsNullOrWhiteSpace(snapshot.VolumeGuid) && snapshot.SerialNumber != 0)
            .ToArray();
        if (verified.Length == 0) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in verifiedPaths)
        {
            var path = PathScope.Normalize(raw) ?? raw;
            if (string.IsNullOrWhiteSpace(path)) continue;
            VolumeSpaceTarget? match = null;
            foreach (var snapshot in verified)
            {
                if (!PathScope.IsWithin(path, snapshot.RootPath)) continue;
                if (match is null || snapshot.RootPath.Length > match.RootPath.Length) match = snapshot;
            }
            if (match is null) continue;
            var key = $"{match.RootPath}|{match.VolumeGuid}|{match.SerialNumber}";
            if (!seen.Add(key)) continue;
            result.Add(new CleanVolumeIdentity(match.RootPath, match.VolumeGuid!.Trim(), match.SerialNumber));
        }
        return result;
    }

    /// <summary>
    /// Binds adapter-verified execution-time volume identities to the completed
    /// volume sampling results. Each execution identity is accepted only when
    /// the completed probe verified the same root, GUID and serial number.
    /// Empty identities, execution/sampling mismatches and conflicting samples
    /// are rejected so an unrelated volume can never enter the CTA.
    /// </summary>
    public static IReadOnlyList<CleanVolumeIdentity> BindResultVolumes(
        IReadOnlyList<VolumeSpaceDelta>? sampledVolumes,
        IReadOnlyList<CleanVolumeIdentity>? executionVolumes)
    {
        var result = new List<CleanVolumeIdentity>();
        if (sampledVolumes is null || sampledVolumes.Count == 0
            || executionVolumes is null || executionVolumes.Count == 0)
            return result;

        var deltasByRoot = new Dictionary<string, List<VolumeSpaceDelta>>(StringComparer.OrdinalIgnoreCase);
        foreach (var delta in sampledVolumes)
        {
            if (delta is null) continue;
            var root = VolumeSpaceSampler.NormalizeRoot(delta.RootPath);
            if (root is null) continue;
            if (!deltasByRoot.TryGetValue(root, out var list)) deltasByRoot[root] = list = [];
            list.Add(delta);
        }

        var accepted = new Dictionary<string, CleanVolumeIdentity>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var volume in executionVolumes)
        {
            if (volume is null) continue;
            var root = VolumeSpaceSampler.NormalizeRoot(volume.RootPath);
            if (root is null || conflicts.Contains(root)) continue;
            var guid = VolumeSpaceSampler.NormalizeVolumeGuid(volume.VolumeGuid);
            if (guid.Length == 0 || volume.SerialNumber == 0)
            {
                conflicts.Add(root);
                accepted.Remove(root);
                continue;
            }
            if (!deltasByRoot.TryGetValue(root, out var deltas)) continue;
            bool matched = false, mismatch = false;
            foreach (var delta in deltas)
            {
                if (delta.IsIdentityVerified)
                {
                    if (string.Equals(VolumeSpaceSampler.NormalizeVolumeGuid(delta.VolumeGuid), guid, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(VolumeSpaceSampler.NormalizeVolumeGuid(delta.AfterVolumeGuid), guid, StringComparison.OrdinalIgnoreCase)
                        && delta.SerialNumber == volume.SerialNumber && delta.AfterSerialNumber == volume.SerialNumber)
                        matched = true;
                    else
                        mismatch = true;
                }
                else if (delta.HasIdentity
                    && string.Equals(VolumeSpaceSampler.NormalizeVolumeGuid(delta.VolumeGuid), guid, StringComparison.OrdinalIgnoreCase)
                    && delta.SerialNumber == volume.SerialNumber)
                    mismatch = true;
            }
            if (!matched || mismatch)
            {
                conflicts.Add(root);
                accepted.Remove(root);
                continue;
            }
            if (accepted.TryGetValue(root, out var existing))
            {
                if (!string.Equals(VolumeSpaceSampler.NormalizeVolumeGuid(existing.VolumeGuid), guid, StringComparison.OrdinalIgnoreCase)
                    || existing.SerialNumber != volume.SerialNumber)
                {
                    conflicts.Add(root);
                    accepted.Remove(root);
                }
                continue;
            }
            accepted[root] = new CleanVolumeIdentity(root, guid, volume.SerialNumber);
        }
        foreach (var volume in accepted.Values) result.Add(volume);
        return result;
    }

    private static IEnumerable<CleanVolumeIdentity> VerifiedResultVolumes(CleanOutcome? outcome) =>
        outcome?.CleanedVolumes is { Count: > 0 } volumes
            ? volumes.Where(volume => volume is not null && volume.HasIdentity && !string.IsNullOrWhiteSpace(volume.RootPath))
            : [];

    private static IReadOnlyList<CleanVolumeIdentity> DriveVolumes(CleanOutcome? outcome)
    {
        var byRoot = new Dictionary<string, CleanVolumeIdentity>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var volume in VerifiedResultVolumes(outcome))
        {
            var root = VolumeSpaceSampler.NormalizeRoot(volume.RootPath);
            if (root is null || conflicts.Contains(root)) continue;
            if (byRoot.TryGetValue(root, out var existing))
            {
                if (!string.Equals(existing.VolumeGuid, volume.VolumeGuid, StringComparison.OrdinalIgnoreCase)
                    || existing.SerialNumber != volume.SerialNumber)
                {
                    conflicts.Add(root);
                    byRoot.Remove(root);
                }
                continue;
            }
            byRoot[root] = volume with { RootPath = root };
        }
        return [.. byRoot.Values];
    }

    public static string RecoveryHintText() => Loc.T(
        "Vous pouvez essayer de restaurer ces éléments depuis la Corbeille Windows ; après vidage ou suppression par le système, ils risquent de ne plus être récupérables.",
        "You can try restoring these items from the Windows Recycle Bin; after emptying or system removal they may no longer be recoverable.",
        "可尝试在 Windows 回收站恢复，清空或系统移除后可能无法恢复");

    public static string EmptyButtonText() => Loc.T(
        "Vider la Corbeille pour libérer de l’espace",
        "Empty Recycle Bin to free space",
        "清空回收站释放空间");
}
