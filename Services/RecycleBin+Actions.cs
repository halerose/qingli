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
        Func<string, RecycleBinVolumeStamp?>? capture = null)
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
                failures.Add($"{stamp.RootPath} — {Loc.T("volume changé depuis la confirmation ; rien n’a été vidé",
                    "volume changed since confirmation; nothing was emptied", "卷已在确认后发生变化，未清空任何内容")}");
        }
        return failures;
    }

    public static Task<TrashActionResult> EmptyAsync(IReadOnlyList<string> roots, IReadOnlyList<RecycleBinVolumeStamp>? frozenStamps = null) =>
#if PURGE_UX_TEST
        TestEmptyAsync is { } test ? test(roots) :
#endif
        Task.Run(() =>
        EmptyCore(roots, CountKnown, root => SHEmptyRecycleBin(IntPtr.Zero, root, 1 | 2 | 4), frozenStamps));

    internal static TrashActionResult EmptyCore(IEnumerable<string> roots, Func<string, long?> size, Func<string, int> empty,
        IReadOnlyList<RecycleBinVolumeStamp>? frozenStamps = null,
        Func<string, RecycleBinVolumeStamp?>? captureStamp = null)
    {
        var failures = new List<string>();
        int requested = 0;
        var validRoots = ValidRoots(roots);
        var stampByRoot = frozenStamps?.ToDictionary(stamp => stamp.RootPath, StringComparer.OrdinalIgnoreCase);
        var captureCurrent = captureStamp ?? (root => CaptureVolumeStamp(root));
        if (frozenStamps is not null)
        {
            foreach (var root in validRoots)
            {
                if (stampByRoot is null || !stampByRoot.TryGetValue(root, out var frozen))
                {
                    failures.Add($"{root} — {Loc.T("aucune confirmation pour ce volume ; rien n’a été vidé",
                        "no confirmation for this volume; nothing was emptied", "此卷未经确认，未清空任何内容")}");
                    continue;
                }
                // Re-verify the frozen volume GUID and serial number before any
                // root is emptied: a reused drive letter or a replaced or removed
                // volume must never inherit the old confirmation.
                if (!MatchesStamp(frozen, captureCurrent(root)))
                    failures.Add($"{root} — {Loc.T("volume changé depuis la confirmation ; rien n’a été vidé",
                        "volume changed since confirmation; nothing was emptied", "卷已在确认后发生变化，未清空任何内容")}");
            }
            if (failures.Count > 0) return new TrashActionResult(0, failures);
        }
        foreach (var root in validRoots)
        {
            long? count = size(root);
            if (count is null)
            {
                failures.Add($"{root} — {Loc.T("Impossible de vérifier la Corbeille", "Could not check Recycle Bin", "无法检查回收站")}");
                continue;
            }
            if (count == 0) continue;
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
