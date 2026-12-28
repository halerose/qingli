using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PurgeWin.Services;

internal static class UninstallJob
{
    // Start suspended so even a short-lived bootstrapper cannot spawn an
    // untracked child before assignment. Closing our job never kills an installer.
    internal static async Task<bool> RunAsync(ProcessStartInfo command, TimeSpan timeout)
    {
        using var job = CreateJobObject(0, null);
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        var line = new StringBuilder($"\"{command.FileName}\" {command.Arguments}");
        const uint createSuspended = 4;
        if (job.IsInvalid || !CreateProcess(null, line, 0, 0, false, createSuspended, 0, null, ref startup, out var child))
        {
            // Shell activation (including elevation) provides no tree guarantee.
            using var shell = Process.Start(command);
            if (shell is not null)
            {
                using var deadline = new CancellationTokenSource(timeout);
                try { await shell.WaitForExitAsync(deadline.Token); }
                catch (Exception) { }
            }
            return false;
        }

        using var process = new SafeFileHandle(child.Process, true);
        using var thread = new SafeFileHandle(child.Thread, true);
        bool tracked = AssignProcessToJobObject(job, process);
        if (ResumeThread(thread) == uint.MaxValue)
        {
            TerminateProcess(process, 1); // Never leave a suspended process behind.
            return false;
        }
        if (!tracked)
        {
            WaitForSingleObject(process, (uint)timeout.TotalMilliseconds);
            return false;
        }
        var elapsed = Stopwatch.StartNew();
        const int basicAccounting = 1;
        do
        {
            if (!QueryInformationJobObject(job, basicAccounting, out var counts, Marshal.SizeOf<Accounting>(), 0))
                return false;
            if (counts.ActiveProcesses == 0) return true;
            await Task.Delay(100).ConfigureAwait(false);
        } while (elapsed.Elapsed < timeout);
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, ReservedSize;
        public nint ReservedBytes, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public nint Process, Thread;
        public uint ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Accounting
    {
        public long User, Kernel, PeriodUser, PeriodKernel;
        public uint PageFaults, TotalProcesses, ActiveProcesses, Terminated;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateJobObject(nint attributes, string? name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool CreateProcess(string? application, StringBuilder command, nint processAttributes,
        nint threadAttributes, bool inherit, uint flags, nint environment, string? directory,
        ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeFileHandle process);
    [DllImport("kernel32.dll")]
    private static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(SafeFileHandle process, uint code);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeFileHandle process, uint milliseconds);
    [DllImport("kernel32.dll")]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int infoClass,
        out Accounting info, int length, nint returnedLength);
}
