using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PurgeWin.Services;

internal static class ScanThreadPolicy
{
    private const int ThreadPowerThrottling = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerState
    {
        internal uint Version, ControlMask, StateMask;
    }

    internal static void SetEco(uint threadId, bool enabled)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        try
        {
            const uint ThreadSetInformation = 0x0020;
            using var thread = OpenThread(ThreadSetInformation, false, threadId);
            if (thread.IsInvalid) return;
            // THREAD_POWER_THROTTLING_EXECUTION_SPEED. Zero control returns policy to Windows.
            uint mask = enabled ? 1u : 0u;
            var state = new PowerState { Version = 1, ControlMask = mask, StateMask = mask };
            _ = SetThreadInformation(thread, ThreadPowerThrottling, in state, (uint)Marshal.SizeOf<PowerState>());
        }
        catch (EntryPointNotFoundException) { }
    }

    [DllImport("kernel32.dll")]
    internal static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll")]
    private static extern SafeWaitHandle OpenThread(uint access, bool inherit, uint id);

    [DllImport("kernel32.dll")]
    private static extern bool SetThreadInformation(SafeWaitHandle thread, int infoClass, in PowerState state, uint size);
}
