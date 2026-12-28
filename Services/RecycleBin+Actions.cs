using System.Runtime.InteropServices;
using PurgeWin.Utilities;
using PurgeWin.Models;

namespace PurgeWin.Services;

public sealed record TrashActionResult(int Requested, IReadOnlyList<string> Failures)
{
    public IReadOnlyList<TrashVolumeResult> Volumes { get; init; } = [];
    public bool Cancelled { get; init; }
}

public enum TrashVolumeStatus
{
    AlreadyEmpty, Emptied, CurrentlyEmpty, Remaining, Unverified, VolumeChanged, AccessDenied, Busy, Failed
}

public sealed record TrashVolumeResult(RecycleBinVolumeStamp Stamp, (long Bytes, long Count)? Before,
    (long Bytes, long Count)? After, bool Called, int? HResult, TrashVolumeStatus Status,
    VolumeSpaceDelta SpaceDelta, int? BeforeHResult, int? AfterHResult)
{
    public string Message => Status switch
    {
        TrashVolumeStatus.AlreadyEmpty => Loc.T("Déjà vide", "Already empty", "原本已空"),
        TrashVolumeStatus.Emptied => Loc.T("Corbeille vidée", "Emptied", "已清空"),
        TrashVolumeStatus.CurrentlyEmpty => Loc.T("Vide actuellement", "Currently empty", "目前已空"),
        TrashVolumeStatus.Remaining => Loc.T($"Éléments restants : {After?.Count}", $"{After?.Count} items remaining", $"仍有 {After?.Count} 项"),
        TrashVolumeStatus.VolumeChanged => Loc.T("Volume modifié ou absent. Opération arrêtée.",
            "Volume changed or missing. Stopped.", "卷已更换或消失，已停止。"),
        TrashVolumeStatus.AccessDenied => Loc.T("Accès refusé", "Access denied", "访问被拒绝"),
        TrashVolumeStatus.Busy => Loc.T("Volume occupé", "Volume busy", "卷正忙"),
        TrashVolumeStatus.Failed => Loc.T("Échec du vidage", "Could not empty the Recycle Bin", "未能清空回收站"),
        _ => Loc.T("Vérification impossible", "Could not verify", "未能核实"),
    };
}

/// Frozen identity of a drive root shown in an empty confirmation: drive
/// letter, volume GUID, serial number and volume label.
public sealed record RecycleBinVolumeStamp(string RootPath, string VolumeGuid, uint SerialNumber, string VolumeLabel)
{
    public bool HasIdentity => !string.IsNullOrWhiteSpace(VolumeGuid);
}

public static partial class RecycleBin
{
    [DllImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr owner, string rootPath, uint flags);

 #if PURGE_UX_TEST
    internal static Func<IReadOnlyList<string>, Task<TrashActionResult>>? TestEmptyAsync { get; set; }
 #endif
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
    internal static Func<string, VolumeSpaceProbe>? TestVolumeProbe { get; set; }
#endif

    private static VolumeSpaceProbe ProbeVolume(string root) =>
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
        TestVolumeProbe is { } test ? test(root) :
#endif
        VolumeSpaceSampler.DefaultProbe(root);

    private static string VolumeLabel(string root)
    {
        try { return new DriveInfo(root).VolumeLabel ?? ""; }
        catch { return ""; }
    }

    public static RecycleBinVolumeStamp CaptureVolumeStamp(string root, Func<string, VolumeSpaceProbe>? probe = null)
    {
        var frozen = VolumeSpaceSampler.Freeze(root, probe ?? ProbeVolume);
        return new(root, frozen.VolumeGuid ?? "",
            frozen.VolumeGuid is null ? 0u : frozen.SerialNumber, VolumeLabel(root));
    }

    public static IReadOnlyList<RecycleBinVolumeStamp> CaptureVolumeStamps(IEnumerable<string> roots)
    {
        var stamps = new List<RecycleBinVolumeStamp>();
        foreach (var root in ValidRoots(roots))
            stamps.Add(CaptureVolumeStamp(root));
        return stamps;
    }

    private static bool MatchesStamp(RecycleBinVolumeStamp expected, RecycleBinVolumeStamp? now) =>
        expected.HasIdentity && now is { HasIdentity: true } &&
        now.SerialNumber == expected.SerialNumber &&
        string.Equals(now.VolumeGuid, expected.VolumeGuid, StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<string> VerifyVolumeStamps(IReadOnlyList<RecycleBinVolumeStamp>? stamps,
        Func<string, RecycleBinVolumeStamp?>? capture = null, bool sinceCleanup = false,
        CancellationToken cancellationToken = default)
    {
        var failures = new List<string>();
        if (stamps is null) return failures;
        var captureCurrent = capture ?? (root => CaptureVolumeStamp(root));
        foreach (var stamp in stamps)
        {
            if (cancellationToken.IsCancellationRequested) break;
            if (!stamp.HasIdentity)
            {
                failures.Add($"{stamp.RootPath} — {Loc.T("identité du volume indisponible ; confirmez à nouveau",
                    "volume identity unavailable; confirm again", "无法确认卷身份，请重新确认")}");
                continue;
            }
            var current = captureCurrent(stamp.RootPath);
            if (!MatchesStamp(stamp, current))
                failures.Add($"{stamp.RootPath} — " + (sinceCleanup
                    ? Loc.T("volume changé depuis le nettoyage ; rien n’a été vidé",
                        "volume changed since cleanup; nothing was emptied", "卷已在清理后发生变化，未清空任何内容")
                    : Loc.T("volume changé depuis la confirmation ; rien n’a été vidé",
                        "volume changed since confirmation; nothing was emptied", "卷已在确认后发生变化，未清空任何内容")));
            if (cancellationToken.IsCancellationRequested) break;
        }
        return failures;
    }

    internal static bool HasExactConfirmation(IReadOnlyList<string> roots, IReadOnlyList<RecycleBinVolumeStamp>? stamps)
    {
        if (roots.Count == 0 || stamps is null || stamps.Count != roots.Count) return false;
        var remaining = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
            if (VolumeSpaceSampler.NormalizeRoot(root) is not { } normalized ||
                !normalized.Equals(root, StringComparison.OrdinalIgnoreCase) || !remaining.Add(root)) return false;
        return stamps.All(stamp => stamp is { HasIdentity: true } && remaining.Remove(stamp.RootPath));
    }

    private static TrashActionResult InvalidConfirmation() => new(0, [Loc.T(
        "Confirmation des volumes manquante ou incorrecte. Aucun vidage effectué.",
        "Missing or mismatched volume confirmation. Nothing was emptied.", "卷确认信息缺失或不匹配，未清空任何内容。")]);

    private static readonly HashSet<string> Emptying = new(StringComparer.OrdinalIgnoreCase);
    private static string VolumeKey(RecycleBinVolumeStamp stamp) =>
        $"{VolumeSpaceSampler.NormalizeVolumeGuid(stamp.VolumeGuid)}|{stamp.SerialNumber}";

    public static async Task<TrashActionResult> EmptyAsync(IReadOnlyList<string> roots,
        IReadOnlyList<RecycleBinVolumeStamp> frozenStamps, IProgress<TrashVolumeResult>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var requested = roots.ToArray();
        var stamps = frozenStamps?.ToArray();
        if (requested.Length == 0) return new(0, []);
        if (!HasExactConfirmation(requested, stamps)) return InvalidConfirmation();
        TrashActionResult RunEmpty() => EmptyVolumes(requested, root =>
        {
            var data = Query(root, out var hr);
            return new(data, hr);
        }, root => SHEmptyRecycleBin(IntPtr.Zero, root, 1 | 2 | 4), stamps!, ProbeVolume, progress, cancellationToken);
        if (cancellationToken.IsCancellationRequested) return RunEmpty();

        var keys = stamps!.Select(VolumeKey).ToArray();
        lock (Emptying)
        {
            if (Emptying.Overlaps(keys))
                return new(0, [Loc.T("Vidage déjà en cours", "Emptying already in progress", "正在清空回收站")]);
            Emptying.UnionWith(keys);
        }
        try
        {
#if PURGE_UX_TEST
            if (TestEmptyAsync is { } test) return await test(requested).ConfigureAwait(false);
#endif
            return await Task.Run(RunEmpty).ConfigureAwait(false);
        }
        finally
        {
            lock (Emptying) Emptying.ExceptWith(keys);
        }
    }

    internal readonly record struct BinRead((long Bytes, long Count)? Data, int HResult);

    internal static TrashActionResult EmptyCore(IEnumerable<string> roots, Func<string, long?> size, Func<string, int> empty,
        IReadOnlyList<RecycleBinVolumeStamp> frozenStamps, Func<string, RecycleBinVolumeStamp?>? captureStamp = null)
    {
        VolumeSpaceProbe Capture(string root)
        {
            if (captureStamp is null) return ProbeVolume(root);
            var s = captureStamp(root);
            return s is null ? default : new(s.VolumeGuid, s.SerialNumber, null);
        }
        return EmptyVolumes(roots.ToArray(), root => new(size(root) is long count ? (0, count) : null, 0),
            empty, frozenStamps, Capture);
    }

    private static bool Busy(int hr) => hr is unchecked((int)0x80070020) or unchecked((int)0x800700AA);

    private static BinRead ReadBin(string root, Func<string, BinRead> query)
    {
        for (int attempt = 0; ; attempt++)
        {
            BinRead read;
            try { read = query(root); }
            catch (Exception ex) { read = new(null, ex.HResult); }
            if (attempt < 2 && Busy(read.HResult)) continue;
            return read.HResult == 0 && read.Data is { Bytes: >= 0, Count: >= 0 }
                ? read : new(null, read.HResult);
        }
    }

    internal static TrashActionResult EmptyVolumes(IReadOnlyList<string> roots, Func<string, BinRead> query,
        Func<string, int> empty, IReadOnlyList<RecycleBinVolumeStamp> stamps, Func<string, VolumeSpaceProbe> probe,
        IProgress<TrashVolumeResult>? progress = null, CancellationToken cancellationToken = default)
    {
        if (roots.Count == 0) return new(0, []);
        if (!HasExactConfirmation(roots, stamps)) return InvalidConfirmation();
        var byRoot = stamps.ToDictionary(s => s.RootPath, StringComparer.OrdinalIgnoreCase);
        var volumes = new List<TrashVolumeResult>();
        var failures = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var aliases = new List<RecycleBinVolumeStamp>();
        var primary = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            var stamp = byRoot[root];
            if (!primary.Add(VolumeKey(stamp))) aliases.Add(stamp);
        }
        int completed = 0;
        var reportedChanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Report(TrashVolumeResult result)
        {
            volumes.Add(result);
            try { progress?.Report(result); }
            catch (Exception) { /* Observer failure must not invalidate a completed Shell operation. */ }
        }
        bool RecheckAliases()
        {
            var allMatched = true;
            foreach (var alias in aliases)
            {
                if (reportedChanged.Contains(alias.RootPath)) continue;
                var t = VolumeSpaceSampler.Freeze(alias.RootPath, probe);
                var current = new RecycleBinVolumeStamp(alias.RootPath, t.VolumeGuid ?? "", t.SerialNumber, "");
                if (MatchesStamp(alias, current)) continue;
                var target = new VolumeSpaceTarget(alias.RootPath, alias.VolumeGuid, alias.SerialNumber, null);
                var result = new TrashVolumeResult(alias, null, null, false, null, TrashVolumeStatus.VolumeChanged,
                    VolumeSpaceSampler.ToDelta(target, new(t.VolumeGuid, t.SerialNumber, t.BeforeFreeBytes)), null, null);
                Report(result);
                failures.Add($"{alias.RootPath} — {result.Message}");
                reportedChanged.Add(alias.RootPath);
                allMatched = false;
            }
            return allMatched;
        }
        TrashActionResult Finish()
        {
            RecheckAliases();
            return new(completed, failures) { Volumes = volumes, Cancelled = cancellationToken.IsCancellationRequested };
        }
        if (cancellationToken.IsCancellationRequested) return Finish();

        var preflight = VerifyVolumeStamps(stamps, root =>
        {
            var t = VolumeSpaceSampler.Freeze(root, probe);
            var current = new RecycleBinVolumeStamp(root, t.VolumeGuid ?? "", t.SerialNumber, "");
            var expected = byRoot[root];
            if (!MatchesStamp(expected, current))
            {
                var target = new VolumeSpaceTarget(root, expected.VolumeGuid, expected.SerialNumber, null);
                Report(new(expected, null, null, false, null, TrashVolumeStatus.VolumeChanged,
                    VolumeSpaceSampler.ToDelta(target, new(t.VolumeGuid, t.SerialNumber, t.BeforeFreeBytes)), null, null));
                reportedChanged.Add(root);
            }
            return current;
        }, cancellationToken: cancellationToken);
        failures.AddRange(preflight);
        if (failures.Count != 0 || cancellationToken.IsCancellationRequested) return Finish();

        foreach (var root in roots)
        {
            if (cancellationToken.IsCancellationRequested) break;
            var stamp = byRoot[root];
            if (!seen.Add(VolumeKey(stamp))) continue;
            if (!RecheckAliases()) break;
            if (cancellationToken.IsCancellationRequested) break;
            var result = EmptyVolume(stamp, query, empty, probe, cancellationToken);
            if (result is null) break;
            Report(result);
            if (result.Status == TrashVolumeStatus.Emptied) completed++;
            else if (result.Status is not (TrashVolumeStatus.AlreadyEmpty or TrashVolumeStatus.CurrentlyEmpty))
                failures.Add($"{root} — {result.Message}");
            if (result.Status == TrashVolumeStatus.VolumeChanged) break;
        }
        return Finish();
    }

    private static TrashVolumeResult? EmptyVolume(RecycleBinVolumeStamp stamp, Func<string, BinRead> query,
        Func<string, int> empty, Func<string, VolumeSpaceProbe> probe, CancellationToken cancellationToken)
    {
        string root = stamp.RootPath;
        bool Matches(VolumeSpaceTarget t) => t.SerialNumber == stamp.SerialNumber &&
            string.Equals(t.VolumeGuid, stamp.VolumeGuid, StringComparison.OrdinalIgnoreCase);
        var before = ReadBin(root, query);
        var start = VolumeSpaceSampler.Freeze(root, probe);
        BinRead? after = null;
        int? hr = null;
        VolumeSpaceProbe? end = null;
        TrashVolumeResult Result(TrashVolumeStatus status) => new(stamp, before.Data, after?.Data, hr.HasValue,
            hr, status, VolumeSpaceSampler.ToDelta(start, end), before.HResult, after?.HResult);

        if (!Matches(start))
        {
            var expected = new VolumeSpaceTarget(root, stamp.VolumeGuid, stamp.SerialNumber, null);
            return new(stamp, null, null, false, null, TrashVolumeStatus.VolumeChanged,
                VolumeSpaceSampler.ToDelta(expected, new(start.VolumeGuid, start.SerialNumber, start.BeforeFreeBytes)),
                before.HResult, null);
        }
        if (before.Data is null) return Result(TrashVolumeStatus.Unverified);
        if (before.Data.Value.Count == 0) return Result(before.Data.Value.Bytes == 0
            ? TrashVolumeStatus.AlreadyEmpty : TrashVolumeStatus.Unverified);
        if (cancellationToken.IsCancellationRequested) return null;

        // The Shell accepts a path only. Keep the final identity probe adjacent to the single call.
        try { hr = empty(root); }
        catch (Exception ex) { hr = ex.HResult; }
        if (!Matches(VolumeSpaceSampler.Freeze(root, probe))) return Result(TrashVolumeStatus.VolumeChanged);
        var read = ReadBin(root, query);
        var finish = VolumeSpaceSampler.Freeze(root, probe);
        end = new(finish.VolumeGuid, finish.SerialNumber, finish.BeforeFreeBytes);
        if (!Matches(finish)) return Result(TrashVolumeStatus.VolumeChanged) with { AfterHResult = read.HResult };
        after = read;
        if (read.Data is not { } data) return Result(TrashVolumeStatus.Unverified);
        if (data.Count > 0) return Result(TrashVolumeStatus.Remaining);
        if (data.Bytes != 0) return Result(TrashVolumeStatus.Unverified);
        return Result(hr switch
        {
            0 => TrashVolumeStatus.Emptied,
            unchecked((int)0x8000FFFF) or unchecked((int)0x80070002) => TrashVolumeStatus.CurrentlyEmpty,
            unchecked((int)0x80070005) => TrashVolumeStatus.AccessDenied,
            int error when Busy(error) => TrashVolumeStatus.Busy,
            _ => TrashVolumeStatus.Failed,
        });
    }

    public static Task<TrashActionResult> RestoreAsync(IReadOnlyList<string> roots, IReadOnlyList<string>? originalPaths = null)
    {
        var completion = new TaskCompletionSource<TrashActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var scope = new PathScope(ValidRoots(roots));
        var thread = new Thread(() =>
        {
            object? shell = null, bin = null, items = null;
            var failures = new List<string>();
            int requested = 0;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!);
                bin = ((dynamic)shell!).NameSpace(10);
                items = ((dynamic)bin!).Items();
                // Iterate backwards: restoration removes items from the Shell collection.
                for (int i = (int)((dynamic)items).Count - 1; i >= 0; i--)
                {
                    object? entry = null;
                    try
                    {
                        entry = ((dynamic)items).Item(i);
                        string path = ((dynamic)entry!).Path;
                        if (!scope.Contains(path)) continue;
                        if (originalPaths != null)
                        {
                            string parent = ((dynamic)entry).ExtendedProperty("System.Recycle.DeletedFrom") as string ?? "";
                            string name = ((dynamic)entry).Name;
                            string original = Path.Combine(parent, name);
                            if (!originalPaths.Any(p => PathScope.Normalize(p)?.Equals(PathScope.Normalize(original), StringComparison.OrdinalIgnoreCase) == true)) continue;
                        }
                        ((dynamic)entry).InvokeVerbEx("undelete", "");
                        requested++;
                    }
                    catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                    { failures.Add(ex.Message); }
                    finally { Release(entry); }
                }
                completion.TrySetResult(new(requested, failures));
            }
            catch (Exception ex) { completion.TrySetResult(new(requested, [ex.Message])); }
            finally { Release(items); Release(bin); Release(shell); }
        }) { IsBackground = true, Name = "Purge-RecycleBin-Restore" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    // Only drive roots are valid. Never pass null (which would target all drives).
    public static IReadOnlyList<string> ValidRoots(IEnumerable<string> roots) => roots
        .Select(PathScope.Normalize).Where(p => p != null && p.Equals(Path.GetPathRoot(p), StringComparison.OrdinalIgnoreCase))
        .Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static void Release(object? value)
    {
        if (value != null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
    }
}
