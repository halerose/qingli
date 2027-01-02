using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PurgeWin.Services;

internal static class RunningAppTests
{
    private const uint Close = 0x10, Recreate = 0x8001, Modal = 0x8002, Quit = 0x8003, Owned = 0x8004, Auxiliary = 0x8005, HiddenMain = 0x8006;
    private static string _log = "";
    private static IntPtr _main, _modal;
    private static WindowProc? _proc;
    private static bool _ignoreClose;

    internal static void RunFixture(string[] args)
    {
        _log = args[Array.IndexOf(args, "--window-fixture") + 1];
        _ignoreClose = args.Contains("--ignore-close");
        _proc = HandleMessage;
        var wc = new WndClass { className = "PurgeTask58Fixture", wndProc = Marshal.GetFunctionPointerForDelegate(_proc), instance = GetModuleHandle(null) };
        if (RegisterClass(ref wc) == 0) throw new Exception("Could not register fixture window");
        _main = CreateWindow("PurgeTask58Fixture", "Purge fixture", args.Contains("--background") ? 0x00CF0000u : 0x10CF0000u, 50, 50, 300, 200, IntPtr.Zero, IntPtr.Zero, wc.instance, IntPtr.Zero);
        Console.WriteLine("READY " + _main.ToInt64());
        Console.Out.Flush();
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessage(ref msg); }
    }
    private static IntPtr HandleMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        if (msg == Close) { File.AppendAllText(_log, "close " + hwnd.ToInt64() + "\n"); if (_ignoreClose) return IntPtr.Zero; DestroyWindow(hwnd); if (hwnd == _main) PostQuitMessage(0); return IntPtr.Zero; }
        if (msg == Recreate) { DestroyWindow(_main); _main = CreateWindow("PurgeTask58Fixture", "Replacement", 0x10CF0000, 50, 50, 300, 200, IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero); return IntPtr.Zero; }
        if (msg == Modal || msg == Owned || msg == Auxiliary || msg == HiddenMain)
        {
            if (msg == Modal) EnableWindow(_main, false);
            if (msg == HiddenMain) ShowWindow(_main, 0);
            _modal = CreateWindow("PurgeTask58Fixture", "Purge fixture popup", 0x10CF0000, 80, 80, 250, 150,
                msg is Auxiliary or HiddenMain ? IntPtr.Zero : _main, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
            File.WriteAllText(_log + ".ready", _modal.ToInt64().ToString());
            return IntPtr.Zero;
        }
        if (msg == Quit) { DestroyWindow(_main); PostQuitMessage(0); return IntPtr.Zero; }
        return DefWindowProc(hwnd, msg, w, l);
    }
    internal static void Run(Action<string, bool> check, bool headless)
    {
        var exe = Environment.ProcessPath!;
        var signedSystemFile = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"), "dotnet.exe");
        check("Trusted Windows signature and expected publisher are recognized", RunningAppDetector.HasTrustedPublisher(signedSystemFile, [".NET"]));
        check("An unexpected signer is rejected", !RunningAppDetector.HasTrustedPublisher(signedSystemFile, ["Unrelated Publisher"]));
        check("An unsigned fixture is rejected", !RunningAppDetector.HasTrustedPublisher(exe, ["Microsoft Windows"]));
        check("Unknown keys do not produce an exit action", RunningAppDetector.FindRunning(["unknown"]).Apps.Count == 0);
        if (headless)
        {
            Console.WriteLine("SKIP: native window fixtures (PURGE_TEST_HEADLESS=1)");
            return;
        }

        var product = FileVersionInfo.GetVersionInfo(exe).ProductName!;
        var processName = Path.GetFileNameWithoutExtension(exe);
        var dir = Directory.CreateTempSubdirectory("purge58-window-");
        var processes = new List<(Process Process, IntPtr Handle)>();
        (Process process, IntPtr hwnd, string log) Start(string mode = "")
        {
            string log = Path.Combine(dir.FullName, Guid.NewGuid().ToString("N"));
            var start = new ProcessStartInfo(exe) { ArgumentList = { "--window-fixture", log }, RedirectStandardOutput = true, UseShellExecute = false };
            if (mode.Length > 0) start.ArgumentList.Add(mode);
            var p = Process.Start(start)!;
            var ready = p.StandardOutput.ReadLine() ?? throw new Exception("Fixture failed to start");
            var handle = new IntPtr(long.Parse(ready.Split(' ')[1]));
            processes.Add((p, handle));
            return (p, handle, log);
        }
        try
        {
            var background = Start("--background");
            using (var snapshot = RunningAppDetector.FindFixture(processName, product))
                check("Background-only process has no closeable window", snapshot.Apps.Count == 0);
            PostMessage(background.hwnd, Quit, IntPtr.Zero, IntPtr.Zero);
            background.process.WaitForExit(3000);
            var one = Start();
            using (var snapshot = RunningAppDetector.FindFixture(processName, product))
            {
                check("One visible identified fixture is listed with one window", snapshot.Apps.Count == 1 && snapshot.Apps[0] is { InstanceCount: 1, WindowCount: 1 });
                var later = Start();
                RunningAppDetector.CloseGracefullyAsync(snapshot).GetAwaiter().GetResult();
                check("Only snapshotted instance receives a normal close", one.process.WaitForExit(3000) && !later.process.HasExited && File.Exists(one.log) && !File.Exists(later.log));
            }
            var existing = processes.Last().Process;
            using (var snapshot = RunningAppDetector.FindFixture(processName, product))
            {
                PostMessage(existing.MainWindowHandle, Recreate, IntPtr.Zero, IntPtr.Zero);
                Thread.Sleep(250);
                RunningAppDetector.CloseGracefullyAsync(snapshot).GetAwaiter().GetResult();
                check("Recreated window is not closed", !existing.HasExited && snapshot.Apps.Count == 1);
            }
            var second = Start();
            using (var snapshot = RunningAppDetector.FindFixture(processName, product))
                check("Several instances are counted", snapshot.Apps.Count == 1 && snapshot.Apps[0].InstanceCount == 2 && snapshot.Apps[0].WindowCount == 2);
            existing.Refresh();
            PostMessage(existing.MainWindowHandle, Quit, IntPtr.Zero, IntPtr.Zero);
            check("Previous fixture closed normally", existing.WaitForExit(3000));
            void ShowPopup((Process process, IntPtr hwnd, string log) fixture, uint message)
            {
                PostMessage(fixture.hwnd, message, IntPtr.Zero, IntPtr.Zero);
                check("Fixture popup was created", SpinWait.SpinUntil(() => File.Exists(fixture.log + ".ready"), 3000));
            }
            ShowPopup(second, Modal);
            using (var snapshot = RunningAppDetector.FindFixture(processName, product))
            {
                check("Existing modal and blocked owner are omitted from the candidate list", snapshot.Apps.Count == 0 && snapshot.Windows.Count == 0);
                RunningAppDetector.CloseGracefullyAsync(snapshot).GetAwaiter().GetResult();
                check("Existing modal and blocked owner receive no close request", !second.process.HasExited && !File.Exists(second.log));
            }
            PostMessage(second.hwnd, Quit, IntPtr.Zero, IntPtr.Zero);
            check("Modal fixture closed through its own test command", second.process.WaitForExit(3000));
            var after = Start();
            using (var snapshot = RunningAppDetector.FindFixture(processName, product))
            {
                check("Unblocked main window is captured before confirmation", snapshot.Apps.Count == 1 && snapshot.Windows.Count == 1 && snapshot.Windows[0].Handle == after.hwnd);
                ShowPopup(after, Modal);
                RunningAppDetector.CloseGracefullyAsync(snapshot).GetAwaiter().GetResult();
                check("Modal appearing after confirmation prevents requests to both main and popup", !after.process.HasExited && !File.Exists(after.log));
            }
            PostMessage(after.hwnd, Quit, IntPtr.Zero, IntPtr.Zero);
            check("Late-modal fixture closed through its own test command", after.process.WaitForExit(3000));
            var owned = Start();
            ShowPopup(owned, Owned);
            using (var snapshot = RunningAppDetector.FindFixture(processName, product))
            {
                check("Visible owned popup is excluded even when the owner stays enabled", snapshot.Apps.Count == 0 && snapshot.Windows.Count == 0);
                RunningAppDetector.CloseGracefullyAsync(snapshot).GetAwaiter().GetResult();
                check("Neither enabled owner nor its popup receives a close request", !owned.process.HasExited && !File.Exists(owned.log));
            }
            PostMessage(owned.hwnd, Quit, IntPtr.Zero, IntPtr.Zero);
            check("Owned-popup fixture closed through its own test command", owned.process.WaitForExit(3000));
            var lateOwned = Start();
            using (var snapshot = RunningAppDetector.FindFixture(processName, product))
            {
                check("Main window is captured before an owned popup appears", snapshot.Apps.Count == 1 && snapshot.Windows.Count == 1);
                ShowPopup(lateOwned, Owned);
                RunningAppDetector.CloseGracefullyAsync(snapshot).GetAwaiter().GetResult();
                check("Owned popup appearing after confirmation blocks the main window even when enabled", !lateOwned.process.HasExited && !File.Exists(lateOwned.log));
            }
            PostMessage(lateOwned.hwnd, Quit, IntPtr.Zero, IntPtr.Zero);
            check("Late-owned fixture closed through its own test command", lateOwned.process.WaitForExit(3000));
            var auxiliary = Start();
            ShowPopup(auxiliary, Auxiliary);
            using (var snapshot = RunningAppDetector.FindFixture(processName, product))
            {
                check("Ambiguous unowned auxiliary window is never mistaken for the main window", snapshot.Apps.Count == 0 && snapshot.Windows.Count == 0);
                RunningAppDetector.CloseGracefullyAsync(snapshot).GetAwaiter().GetResult();
                check("Ambiguous main and auxiliary windows receive no close request", !auxiliary.process.HasExited && !File.Exists(auxiliary.log));
            }
            PostMessage(auxiliary.hwnd, Quit, IntPtr.Zero, IntPtr.Zero);
            check("Auxiliary fixture closed through its own test command", auxiliary.process.WaitForExit(3000));
            var lateAuxiliary = Start();
            using (var snapshot = RunningAppDetector.FindFixture(processName, product))
            {
                check("Main window is captured before an auxiliary window appears", snapshot.Apps.Count == 1 && snapshot.Windows.Count == 1);
                ShowPopup(lateAuxiliary, Auxiliary);
                RunningAppDetector.CloseGracefullyAsync(snapshot).GetAwaiter().GetResult();
                check("Unowned auxiliary appearing after confirmation blocks the original main window", !lateAuxiliary.process.HasExited && !File.Exists(lateAuxiliary.log));
            }
            PostMessage(lateAuxiliary.hwnd, Quit, IntPtr.Zero, IntPtr.Zero);
            check("Late-auxiliary fixture closed through its own test command", lateAuxiliary.process.WaitForExit(3000));
            var hiddenMain = Start();
            ShowPopup(hiddenMain, HiddenMain);
            using (var snapshot = RunningAppDetector.FindFixture(processName, product))
            {
                check("Visible auxiliary is not selected when a named main window is hidden", snapshot.Apps.Count == 0 && snapshot.Windows.Count == 0);
                RunningAppDetector.CloseGracefullyAsync(snapshot).GetAwaiter().GetResult();
                check("A hidden main and its unowned auxiliary receive no close request", !hiddenMain.process.HasExited && !File.Exists(hiddenMain.log));
            }
            PostMessage(hiddenMain.hwnd, Quit, IntPtr.Zero, IntPtr.Zero);
            check("Hidden-main fixture closed through its own test command", hiddenMain.process.WaitForExit(3000));
            var waiting = Start("--ignore-close");
            using (var snapshot = RunningAppDetector.FindFixture(processName, product))
            {
                snapshot.Windows.RemoveAll(w => w.ProcessId != waiting.process.Id);
                var watch = Stopwatch.StartNew();
                RunningAppDetector.CloseGracefullyAsync(snapshot).GetAwaiter().GetResult();
                check("A window that refuses to close has a bounded wait and is not killed", watch.ElapsedMilliseconds < 5000 && !waiting.process.HasExited && File.Exists(waiting.log));
            }
            using (var snapshot = RunningAppDetector.FindFixture(processName, product))
            {
                snapshot.Windows.RemoveAll(w => w.ProcessId != waiting.process.Id);
                if (snapshot.Windows.Count == 1) snapshot.Windows[0] = snapshot.Windows[0] with { StartTicks = snapshot.Windows[0].StartTicks + 1 };
                File.Delete(waiting.log);
                RunningAppDetector.CloseGracefullyAsync(snapshot).GetAwaiter().GetResult();
                check("Changed process identity is skipped", !File.Exists(waiting.log) && !waiting.process.HasExited);
            }
            using (var badProduct = RunningAppDetector.FindFixture(processName, "unknown product"))
                check("Unidentified process product is excluded", badProduct.Apps.Count == 0);
        }
        finally
        {
            foreach (var (p, handle) in processes)
            {
                if (!p.HasExited) { PostMessage(handle, Quit, IntPtr.Zero, IntPtr.Zero); if (!p.WaitForExit(2000)) throw new TimeoutException("Fixture did not exit normally"); }
                p.Dispose();
            }
            dir.Delete(true);
        }
    }
    private delegate IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WndClass { public uint style; public IntPtr wndProc; public int clsExtra, wndExtra; public IntPtr instance, icon, cursor, background; public string? menuName; public string className; }
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; public uint privateData; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClassW")] private static extern ushort RegisterClass(ref WndClass wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW")] private static extern IntPtr CreateWindow(int exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    private static IntPtr CreateWindow(string c, string t, uint s, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr p) => CreateWindow(0, c, t, s, x, y, width, height, parent, menu, instance, p);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg msg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DispatchMessage(ref Msg msg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr hwnd, bool enable);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
}
