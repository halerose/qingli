using System.ComponentModel;
using System.Diagnostics;

namespace PurgeWin.Services;

internal enum StartupChangeResult { Applied, Cancelled, Failed }

internal static class StartupApproval
{
    private const string BaseSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";
    internal const string RunSubKey = BaseSubKey + @"\Run";
    internal const string Run32SubKey = BaseSubKey + @"\Run32";
    internal const string FolderSubKey = BaseSubKey + @"\StartupFolder";
    private const int ErrorCancelled = 1223;

    internal static byte[] CreatePayload(bool enabled)
    {
        var payload = new byte[12];
        payload[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled)
            BitConverter.TryWriteBytes(payload.AsSpan(4), DateTime.UtcNow.ToFileTimeUtc());
        return payload;
    }

    internal static async Task<StartupChangeResult> ApplyElevatedAsync(string subKey, string valueName, bool enabled,
        Func<ProcessStartInfo, Task<int>>? run = null)
    {
        if (subKey is not (RunSubKey or Run32SubKey or FolderSubKey)
            || string.IsNullOrWhiteSpace(valueName) || valueName.Contains('\0'))
            return StartupChangeResult.Failed;

        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"))
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Environment.SystemDirectory,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (var argument in new[] { "add", $@"HKLM\{subKey}", "/v", valueName, "/t", "REG_BINARY", "/d",
                     Convert.ToHexString(CreatePayload(enabled)), "/f", "/reg:64" })
            start.ArgumentList.Add(argument);

        try
        {
            var exitCode = await (run ?? RunAsync)(start).ConfigureAwait(false);
            return exitCode == 0 ? StartupChangeResult.Applied : StartupChangeResult.Failed;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return StartupChangeResult.Cancelled;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Could not update system startup approval: {ex.Message}");
            return StartupChangeResult.Failed;
        }
    }

    // ShellExecute can wait for the consent dialog, so launch it off the UI thread.
    private static Task<int> RunAsync(ProcessStartInfo start) => Task.Run(async () =>
    {
        using var process = Process.Start(start);
        if (process is null) return 1;
        await process.WaitForExitAsync().ConfigureAwait(false);
        return process.ExitCode;
    });
}
