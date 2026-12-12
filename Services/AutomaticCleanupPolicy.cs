using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using PurgeWin.Models;

namespace PurgeWin.Services;

internal enum EdgeActivity { Idle, Running, Unknown }

internal static class AutomaticCleanupPolicy
{
    internal static bool Includes(CatalogEntry entry) => entry.Level == SafetyLevel.Safe && !entry.ManualOnly;
    internal static bool IsEdge(CatalogEntry entry) => entry.Key == "edge";

#if PURGE_UX_TEST
    internal static Func<EdgeActivity>? TestEdgeActivity { get; set; }
#endif

    internal static EdgeActivity CheckEdgeActivity()
    {
#if PURGE_UX_TEST
        if (TestEdgeActivity is { } test) return test();
#endif
        try
        {
            // A scheduled task may run in a different session from its user's browser.
            using var currentUser = WindowsIdentity.GetCurrent();
            if (currentUser.User is not { } user) return EdgeActivity.Unknown;
            var processes = Process.GetProcessesByName("msedge");
            try
            {
                bool ownerUnknown = false;
                foreach (var process in processes)
                {
                    using var handle = OpenProcess(0x1000, false, process.Id); // PROCESS_QUERY_LIMITED_INFORMATION
                    if (handle.IsInvalid || !OpenProcessToken(handle, 0x0008, out var token)) // TOKEN_QUERY
                    {
                        ownerUnknown = true;
                        continue;
                    }
                    using (token)
                    using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
                    {
                        if (owner.User is not { } sid) ownerUnknown = true;
                        else if (user.Equals(sid)) return EdgeActivity.Running;
                    }
                }
                return ownerUnknown ? EdgeActivity.Unknown : EdgeActivity.Idle;
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
        }
        catch (SystemException) { return EdgeActivity.Unknown; }
    }

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
}
