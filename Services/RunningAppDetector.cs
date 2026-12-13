using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace PurgeWin.Services;

/// <summary>Finds visible, identifiable associated applications, not proven file locks.</summary>
public static class RunningAppDetector
{
    private sealed record AppSpec(string Name, string[] Processes, string[] Products);
    private static readonly Dictionary<string, AppSpec> AppMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = new("Google Chrome", ["chrome"], ["Google Chrome"]),
        ["edge"] = new("Microsoft Edge", ["msedge"], ["Microsoft Edge"]),
        ["brave"] = new("Brave", ["brave"], ["Brave", "Brave Browser"]),
        ["opera"] = new("Opera", ["opera"], ["Opera", "Opera Internet Browser"]),
        ["vivaldi"] = new("Vivaldi", ["vivaldi"], ["Vivaldi"]),
        ["arc"] = new("Arc", ["Arc"], ["Arc"]),
        ["zen"] = new("Zen Browser", ["zen"], ["Zen Browser", "Zen"]),
        ["firefox"] = new("Firefox", ["firefox"], ["Firefox"]),
        ["discord"] = new("Discord", ["Discord"], ["Discord"]),
        ["slack"] = new("Slack", ["slack"], ["Slack"]),
        ["teams"] = new("Microsoft Teams", ["ms-teams", "Teams"], ["Microsoft Teams", "Teams"]),
        ["notion"] = new("Notion", ["Notion"], ["Notion"]),
        ["figma"] = new("Figma", ["Figma"], ["Figma"]),
        ["spotify"] = new("Spotify", ["Spotify"], ["Spotify"]),
        ["steam-htmlcache"] = new("Steam", ["steam"], ["Steam", "Steam Client Bootstrapper"]),
        ["zoom"] = new("Zoom", ["Zoom"], ["Zoom", "Zoom Meetings"]),
        ["capcut"] = new("CapCut", ["CapCut"], ["CapCut"]),
        ["davinci-resolve"] = new("DaVinci Resolve", ["Resolve"], ["DaVinci Resolve"]),
        ["canva"] = new("Canva", ["Canva"], ["Canva"]),
        ["epic-games"] = new("Epic Games Launcher", ["EpicGamesLauncher"], ["Epic Games Launcher"]),
        ["battlenet"] = new("Battle.net", ["Battle.net"], ["Battle.net"]),
        ["ubisoft"] = new("Ubisoft Connect", ["upc"], ["Ubisoft Connect"]),
        ["telegram-temp"] = new("Telegram", ["Telegram"], ["Telegram Desktop"]),
        ["postman"] = new("Postman", ["Postman"], ["Postman"]),
        ["insomnia"] = new("Insomnia", ["Insomnia"], ["Insomnia"]),
        ["dev-vscode"] = new("Visual Studio Code", ["Code"], ["Visual Studio Code"]),
        ["dev-cursor"] = new("Cursor", ["Cursor"], ["Cursor"]),
    };

    // Only accept a trusted signature from a known publisher for the named product.
    // An unknown publisher is omitted rather than guessed from an executable alias.
    private static readonly Dictionary<string, string[]> Publishers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Google Chrome"] = ["Google LLC", "Google Inc"], ["Microsoft Edge"] = ["Microsoft Corporation"],
        ["Brave"] = ["Brave Software, Inc.", "Brave Software Inc"], ["Opera"] = ["Opera Norway AS", "Opera Software AS"],
        ["Vivaldi"] = ["Vivaldi Technologies AS"], ["Arc"] = ["The Browser Company of New York Inc."],
        ["Zen Browser"] = ["Zen Browser"], ["Firefox"] = ["Mozilla Corporation"],
        ["Discord"] = ["Discord Inc.", "Discord Inc"], ["Slack"] = ["Slack Technologies, LLC", "Slack Technologies, Inc."],
        ["Microsoft Teams"] = ["Microsoft Corporation"], ["Notion"] = ["Notion Labs, Inc."],
        ["Figma"] = ["Figma, Inc."], ["Spotify"] = ["Spotify AB"], ["Steam"] = ["Valve Corp.", "Valve Corporation"],
        ["Zoom"] = ["Zoom Video Communications, Inc.", "Zoom Communications, Inc."],
        ["CapCut"] = ["Bytedance Pte. Ltd.", "Bytedance Ltd."], ["DaVinci Resolve"] = ["Blackmagic Design Pty. Ltd."],
        ["Canva"] = ["Canva Pty Ltd"], ["Epic Games Launcher"] = ["Epic Games, Inc."],
        ["Battle.net"] = ["Blizzard Entertainment, Inc."], ["Ubisoft Connect"] = ["Ubisoft Entertainment"],
        ["Telegram"] = ["Telegram Messenger LLP"], ["Postman"] = ["Postman, Inc."],
        ["Insomnia"] = ["Kong Inc."], ["Visual Studio Code"] = ["Microsoft Corporation"],
        ["Cursor"] = ["Anysphere, Inc."]
    };

    internal sealed record WindowIdentity(int ProcessId, int SessionId, long StartTicks, string Executable,
        IntPtr Handle, uint ThreadId, string PropertyName);
    public sealed record RunningAppInfo(string AppName, int InstanceCount, int WindowCount);

    /// <summary>The marker belongs to the original window, and disappears when it is destroyed.</summary>
    public sealed class Snapshot : IDisposable
    {
        internal readonly List<WindowIdentity> Windows = [];
        internal readonly List<RunningAppInfo> Items = [];
        public IReadOnlyList<RunningAppInfo> Apps => Items;
        public void Dispose()
        {
            foreach (var w in Windows)
                if (GetProp(w.Handle, w.PropertyName) == Marker) RemoveProp(w.Handle, w.PropertyName);
            Windows.Clear();
        }
    }

    private static readonly IntPtr Marker = new(1);
    public static string? DisplayNameFor(string key) => AppMap.TryGetValue(key, out var app) ? app.Name : null;

    public static Snapshot FindRunning(IEnumerable<string> keys)
    {
        var specs = keys.Distinct(StringComparer.OrdinalIgnoreCase).Where(AppMap.ContainsKey)
            .Select(key => AppMap[key]).DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        return Capture(specs);
    }

#if PURGE_CONSOLE_TEST
    internal static Snapshot FindFixture(string processName, string productName) =>
        Capture([new AppSpec("Fixture App", [processName], [productName])]);
#endif

    private static Snapshot Capture(AppSpec[] specs)
    {
        var snapshot = new Snapshot();
        if (specs.Length == 0) return snapshot;
        int session;
        try { using var current = Process.GetCurrentProcess(); session = current.SessionId; }
        catch { return snapshot; }
        var byApp = new Dictionary<string, List<WindowIdentity>>(StringComparer.OrdinalIgnoreCase);
        var candidates = new Dictionary<int, (AppSpec Spec, long Start, string Path)>();
        var verified = new Dictionary<(string Path, string Name), bool>();
        try
        {
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        if (process.SessionId != session) continue;
                        var spec = specs.FirstOrDefault(s => s.Processes.Contains(process.ProcessName, StringComparer.OrdinalIgnoreCase));
                        if (spec is null) continue;
                        var path = process.MainModule?.FileName;
                        if (string.IsNullOrWhiteSpace(path)) continue;
                        var version = FileVersionInfo.GetVersionInfo(path);
                        // An alias alone is not enough: require an identifiable product and publisher.
                        if (string.IsNullOrWhiteSpace(version.CompanyName) ||
                            !spec.Products.Contains(version.ProductName?.Trim(), StringComparer.OrdinalIgnoreCase)) continue;
                        var verificationKey = (path, spec.Name);
                        if (!verified.TryGetValue(verificationKey, out bool trusted))
                        {
#if PURGE_CONSOLE_TEST
                            trusted = spec.Name == "Fixture App" || IsKnownPublisher(path, spec.Name);
#else
                            trusted = IsKnownPublisher(path, spec.Name);
#endif
                            verified[verificationKey] = trusted;
                        }
                        if (!trusted) continue;
                        candidates[process.Id] = (spec, process.StartTime.ToUniversalTime().Ticks, path);
                    }
                    catch { /* Exited, protected, or unidentifiable processes are ineligible. */ }
                }
            }
            foreach (var (pid, candidate) in candidates)
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    if (process.SessionId != session || process.StartTime.ToUniversalTime().Ticks != candidate.Start ||
                        !string.Equals(process.MainModule?.FileName, candidate.Path, StringComparison.OrdinalIgnoreCase)) continue;
                    process.Refresh();
                    var hwnd = process.MainWindowHandle;
                    if (!IsUnblockedMainWindow(process, hwnd)) continue;
                    uint thread = GetWindowThreadProcessId(hwnd, out uint owner);
                    if (thread == 0 || owner != pid) continue;
                    string property = "Purge.CloseSnapshot." + Guid.NewGuid().ToString("N");
                    if (!SetProp(hwnd, property, Marker)) continue;
                    var window = new WindowIdentity(pid, session, candidate.Start, candidate.Path, hwnd, thread, property);
                    snapshot.Windows.Add(window);
                    if (!byApp.TryGetValue(candidate.Spec.Name, out var list)) byApp[candidate.Spec.Name] = list = [];
                    list.Add(window);
                }
                catch { /* Exited or inaccessible processes are ineligible. */ }
            }
            foreach (var (name, windows) in byApp.OrderBy(p => p.Key, StringComparer.CurrentCultureIgnoreCase))
                snapshot.Items.Add(new(name, windows.Select(w => w.ProcessId).Distinct().Count(), windows.Count));
        }
        catch { snapshot.Dispose(); snapshot.Items.Clear(); }
        return snapshot;
    }

    public static async Task CloseGracefullyAsync(Snapshot snapshot)
    {
        await Task.Run(async () =>
        {
            var sent = new List<WindowIdentity>();
            foreach (var window in snapshot.Windows)
            {
                try
                {
                    using var current = Process.GetCurrentProcess();
                    using var process = Process.GetProcessById(window.ProcessId);
                    if (current.SessionId != window.SessionId || process.SessionId != window.SessionId ||
                        process.StartTime.ToUniversalTime().Ticks != window.StartTicks ||
                        !string.Equals(process.MainModule?.FileName, window.Executable, StringComparison.OrdinalIgnoreCase) ||
                        !IsUnblockedMainWindow(process, window.Handle) ||
                        GetWindowThreadProcessId(window.Handle, out uint owner) != window.ThreadId || owner != window.ProcessId ||
                        GetProp(window.Handle, window.PropertyName) != Marker) continue;
                    if (PostMessage(window.Handle, 0x0010, IntPtr.Zero, IntPtr.Zero)) sent.Add(window);
                }
                catch { /* Fail closed if identity or window ownership cannot be verified. */ }
            }
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 3500 && sent.Any(w => IsWindow(w.Handle) && GetProp(w.Handle, w.PropertyName) == Marker))
                await Task.Delay(100);
        });
    }

    // Process.MainWindowHandle is a heuristic. Refuse ambiguity from other unowned
    // windows, including hidden non-tool windows, and any visible owned popup.
    private static bool IsUnblockedMainWindow(Process process, IntPtr main)
    {
        process.Refresh();
        if (main == IntPtr.Zero || process.MainWindowHandle != main || !IsWindow(main) ||
            !IsWindowVisible(main) || !IsWindowEnabled(main) || !TryGetOwner(main, out var mainOwner) || mainOwner != IntPtr.Zero ||
            GetWindowTextLength(main) == 0 || (GetWindowStyle(main).ToInt64() & 0x80) != 0) return false;

        int unowned = 0;
        bool safe = true;
        bool complete = EnumWindows((other, _) =>
        {
            try
            {
                bool visible = IsWindowVisible(other);
                if (GetWindowThreadProcessId(other, out uint pid) == 0) { safe = false; return false; }
                if (!visible && pid != process.Id) return true;
                if (!TryGetOwner(other, out var owner)) { safe = false; return false; }
                if (pid == process.Id && owner == IntPtr.Zero &&
                    (visible || (GetWindowStyle(other).ToInt64() & 0x80) == 0)) unowned++;
                if (!visible) return true;
                // GetAncestor(GA_ROOTOWNER) can miss an owner on overlapped windows.
                // Follow the owner chain itself, rejecting cycles or vanished owners.
                var visited = new HashSet<IntPtr>();
                while (owner != IntPtr.Zero)
                {
                    if (owner == main || !visited.Add(owner) || !IsWindow(owner))
                    { safe = false; return false; }
                    if (!TryGetOwner(owner, out owner)) { safe = false; return false; }
                }
                return true;
            }
            catch { safe = false; return false; }
        }, IntPtr.Zero);
        return complete && safe && unowned == 1;
    }

    private static bool TryGetOwner(IntPtr window, out IntPtr owner)
    {
        owner = GetWindow(window, 4); // GW_OWNER; null also means a legitimate unowned window.
        return owner != IntPtr.Zero || Marshal.GetLastPInvokeError() == 0;
    }

    private static bool IsKnownPublisher(string path, string product) =>
        Publishers.TryGetValue(product, out var names) && HasTrustedPublisher(path, names);

    internal static bool HasTrustedPublisher(string path, IReadOnlyCollection<string> publishers)
    {
        IntPtr pathPtr = IntPtr.Zero, filePtr = IntPtr.Zero;
        try
        {
            pathPtr = Marshal.StringToCoTaskMemUni(path);
            var file = new WinTrustFile { Size = (uint)Marshal.SizeOf<WinTrustFile>(), Path = pathPtr };
            filePtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFile>());
            Marshal.StructureToPtr(file, filePtr, false);
            var data = new WinTrustData { Size = (uint)Marshal.SizeOf<WinTrustData>(), UiChoice = 2,
                UnionChoice = 1, File = filePtr, ProviderFlags = 0x1000 };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            if (WinVerifyTrust(new IntPtr(-1), ref action, ref data) != 0) return false;
#pragma warning disable SYSLIB0057
            using var raw = X509Certificate.CreateFromSignedFile(path);
            using var certificate = new X509Certificate2(raw);
#pragma warning restore SYSLIB0057
            string name = certificate.GetNameInfo(X509NameType.SimpleName, false);
            return publishers.Contains(name, StringComparer.OrdinalIgnoreCase);
        }
        catch { return false; }
        finally { if (filePtr != IntPtr.Zero) Marshal.FreeCoTaskMem(filePtr); if (pathPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(pathPtr); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFile { public uint Size; public IntPtr Path, File, KnownSubject; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint Size; public IntPtr PolicyCallbackData, SipClientData;
        public uint UiChoice, RevocationChecks, UnionChoice; public IntPtr File;
        public uint StateAction; public IntPtr StateData, UrlReference;
        public uint ProviderFlags, UiContext; public IntPtr SignatureSettings;
    }
    [DllImport("wintrust.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WinTrustData data);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr hwnd, string name, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr hwnd, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr hwnd, string name);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    private static IntPtr GetWindowStyle(IntPtr hwnd) => IntPtr.Size == 8 ? GetWindowLongPtr(hwnd, -20) : new IntPtr(GetWindowLong(hwnd, -20));
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
}
