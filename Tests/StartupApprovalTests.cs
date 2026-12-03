using System.ComponentModel;
using System.Diagnostics;
using PurgeWin.Services;

internal static class StartupApprovalTests
{
    public static async Task RunAsync(Action<string, bool> check)
    {
        ProcessStartInfo? request = null;
        var result = await StartupApproval.ApplyElevatedAsync(StartupApproval.FolderSubKey, "A & B.lnk", true, start =>
        {
            request = start;
            return Task.FromResult(0);
        });
        check("System startup change elevates only the Windows registry tool for one fixed approval value",
            result == StartupChangeResult.Applied && request is { UseShellExecute: true, Verb: "runas" }
            && request.FileName == Path.Combine(Environment.SystemDirectory, "reg.exe")
            && request.ArgumentList.SequenceEqual(["add", $@"HKLM\{StartupApproval.FolderSubKey}", "/v", "A & B.lnk",
                "/t", "REG_BINARY", "/d", "020000000000000000000000", "/f", "/reg:64"]));

        result = await StartupApproval.ApplyElevatedAsync(StartupApproval.RunSubKey, "Tailscale", false,
            _ => throw new Win32Exception(1223));
        check("Declining UAC is reported as cancellation", result == StartupChangeResult.Cancelled);

        result = await StartupApproval.ApplyElevatedAsync(StartupApproval.Run32SubKey, "Tailscale", false, _ => Task.FromResult(1));
        check("Registry command failure is not reported as a successful change", result == StartupChangeResult.Failed);

        var disabled = StartupApproval.CreatePayload(false);
        check("Disabled startup approval retains its Windows file time", disabled.Length == 12 && disabled[0] == 3
            && BitConverter.ToInt64(disabled, 4) > 0);

        result = await StartupApproval.ApplyElevatedAsync(@"Software\Other", "Example.lnk", true,
            _ => throw new Exception("Unexpected elevation"));
        check("Arbitrary registry keys cannot request elevation", result == StartupChangeResult.Failed);

        result = await StartupApproval.ApplyElevatedAsync(StartupApproval.FolderSubKey, "/ve", true,
            start => Task.FromResult(start.ArgumentList[3] == "/ve" && start.ArgumentList[4] == "/t" ? 0 : 1));
        check("Flag-shaped startup names remain a single value-name argument", result == StartupChangeResult.Applied);

        result = await StartupApproval.ApplyElevatedAsync(StartupApproval.FolderSubKey, "App\0Other", true,
            _ => throw new Exception("Unexpected elevation"));
        check("Startup names with an embedded terminator cannot request elevation", result == StartupChangeResult.Failed);
    }
}
