using System.Runtime.InteropServices;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

public sealed record TrashActionResult(int Requested, IReadOnlyList<string> Failures);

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
        Func<string, RecycleBinVolumeStamp?>? capture = null, bool sinceCleanup = false)
    {
        var failures = new List<string>();
        if (stamps is null) return failures;
        var captureCurrent = capture ?? (root => CaptureVolumeStamp(root));
        foreach (var stamp in stamps)
        {
            if (!stamp.HasIdentity)
            {
                failures.Add($"{stamp.RootPath} — {Loc.T("identité du volume indisponible ; confirmez à nouveau",
                    "volume identity unavailable; confirm again", "无法确认卷身份，请重新确认")}");
                continue;
            }
            if (!MatchesStamp(stamp, captureCurrent(stamp.RootPath)))
                failures.Add($"{stamp.RootPath} — " + (sinceCleanup
                    ? Loc.T("volume changé depuis le nettoyage ; rien n’a été vidé",
                        "volume changed since cleanup; nothing was emptied", "卷已在清理后发生变化，未清空任何内容")
                    : Loc.T("volume changé depuis la confirmation ; rien n’a été vidé",
                        "volume changed since confirmation; nothing was emptied", "卷已在确认后发生变化，未清空任何内容")));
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

    public static Task<TrashActionResult> EmptyAsync(IReadOnlyList<string> roots, IReadOnlyList<RecycleBinVolumeStamp> frozenStamps)
    {
        var requested = roots.ToArray();
        var stamps = frozenStamps?.ToArray();
        if (requested.Length == 0) return Task.FromResult(new TrashActionResult(0, []));
        if (!HasExactConfirmation(requested, stamps)) return Task.FromResult(InvalidConfirmation());
#if PURGE_UX_TEST
        if (TestEmptyAsync is { } test) return test(requested);
#endif
        return Task.Run(() => EmptyCore(requested, CountKnown,
            root => SHEmptyRecycleBin(IntPtr.Zero, root, 1 | 2 | 4), stamps!));
    }

    internal static TrashActionResult EmptyCore(IEnumerable<string> roots, Func<string, long?> size, Func<string, int> empty,
        IReadOnlyList<RecycleBinVolumeStamp> frozenStamps,
        Func<string, RecycleBinVolumeStamp?>? captureStamp = null)
    {
        var validRoots = roots.ToArray();
        if (validRoots.Length == 0) return new(0, []);
        if (!HasExactConfirmation(validRoots, frozenStamps)) return InvalidConfirmation();
        var stampByRoot = frozenStamps.ToDictionary(stamp => stamp.RootPath, StringComparer.OrdinalIgnoreCase);
        var captureCurrent = captureStamp ?? (root => CaptureVolumeStamp(root));
        var preflight = VerifyVolumeStamps(frozenStamps, captureCurrent);
        if (preflight.Count > 0) return new(0, preflight);

        var failures = new List<string>();
        int requested = 0;
        foreach (var root in validRoots)
        {
            long? count = size(root);
            if (count is null)
            {
                failures.Add($"{root} — {Loc.T("Impossible de vérifier la Corbeille", "Could not check Recycle Bin", "无法检查回收站")}");
                continue;
            }
            if (count == 0) continue;
            // The query or an earlier empty can outlive a drive-letter assignment.
            // SHEmptyRecycleBin takes a path, so user mode cannot atomically pin
            // the verified volume across this last check and the Shell call.
            if (!MatchesStamp(stampByRoot[root], captureCurrent(root)))
            {
                failures.Add($"{root} — " + Loc.T(
                    $"Volume modifié ou absent. Arrêt après {requested} volume(s) vidé(s).",
                    $"Volume changed or missing. Stopped after emptying {requested} volume(s).",
                    $"卷已更换或消失，已停止。此前已清空 {requested} 个卷。"));
                break;
            }
            int result = empty(root);
            if (result < 0) failures.Add($"{root} (0x{result:X8})");
            else requested++;
        }
        return new TrashActionResult(requested, failures);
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
