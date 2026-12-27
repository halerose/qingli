using System.Runtime.InteropServices;

namespace PurgeWin.Services;

internal static class ScanThreadPolicy
{
    private const int ThreadPowerThrottling = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerState
    {
        internal uint Version, ControlMask, StateMask;
    }

    internal static void SetEco(bool enabled)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        try
        {
            // THREAD_POWER_THROTTLING_EXECUTION_SPEED. Zero control returns policy to Windows.
            uint mask = enabled ? 1u : 0u;
            var state = new PowerState { Version = 1, ControlMask = mask, StateMask = mask };
            _ = SetThreadInformation(GetCurrentThread(), ThreadPowerThrottling, in state, (uint)Marshal.SizeOf<PowerState>());
        }
        catch (EntryPointNotFoundException) { }
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll")]
    private static extern bool SetThreadInformation(nint thread, int infoClass, in PowerState state, uint size);
}
