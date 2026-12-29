using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;
using PurgeWin.Models;

namespace PurgeWin.Services;

/// <summary>Enumerates Windows startup applications and routes writes to their registered source.</summary>
public static class StartupManagerService
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsElevated
    {
        get
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }
    }

    // A registry command or a shortcut can point at any local executable.
    // Reserve every local drive type accepted by StartupScanPath before resolving it.
    internal static string[] ScanRoots() => DriveInfo.GetDrives()
        .Where(drive => drive.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram)
        .Select(drive => drive.Name)
        .Append(Environment.SystemDirectory)
        .Append(Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.DoNotVerify))
        .Append(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup, Environment.SpecialFolderOption.DoNotVerify))
        .Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();

    internal static VolumeReadSet AcquireScanReads(CancellationToken token) =>
        VolumeIoGate.Shared.AcquireReads(ScanRoots(), token);

    public static Task<List<StartupAppItem>> ScanAsync(CancellationToken token = default) =>
        Task.Run(async () =>
        {
            var roots = ScanRoots();
            using var reads = VolumeIoGate.Shared.AcquireReads(roots, token);
            token = reads.Token;
            var scope = new PathScope(roots);
            var items = new List<StartupAppItem>();
            bool admin = IsElevated;

            ReadRegistryRun(items, RegistryHive.CurrentUser, RegistryView.Default,
                StartupApproval.RunSubKey, StartupSourceKind.CurrentUserRun, requiresElevation: false, scope, reads, token);
            ReadRegistryRun(items, RegistryHive.LocalMachine, RegistryView.Registry64,
                StartupApproval.RunSubKey, StartupSourceKind.LocalMachineRun, requiresElevation: !admin, scope, reads, token);
            ReadRegistryRun(items, RegistryHive.LocalMachine, RegistryView.Registry32,
                StartupApproval.Run32SubKey, StartupSourceKind.LocalMachineRun32, requiresElevation: !admin, scope, reads, token);

            ReadStartupFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                RegistryHive.CurrentUser, StartupSourceKind.UserStartupFolder, requiresElevation: false, scope, reads, token);
            ReadStartupFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
                RegistryHive.LocalMachine, StartupSourceKind.CommonStartupFolder, requiresElevation: !admin, scope, reads, token);
            await PackagedStartupTaskService.ScanAsync(items, token);

            return items
                .OrderByDescending(i => i.IsEnabled)
                .ThenByDescending(i => i.HasKnownState)
                .ThenBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }, token);

    internal static async Task<StartupChangeResult> SetStartupEnabledAsync(StartupAppItem item, bool enabled)
    {
        if (!item.CanToggle) return StartupChangeResult.Failed;
        if (item.IsPackagedTask)
            return PackagedStartupTaskService.SetEnabled(item, enabled) ? StartupChangeResult.Applied : StartupChangeResult.Failed;

        var (hive, view, subKey) = item.SourceKind switch
        {
            StartupSourceKind.CurrentUserRun => (RegistryHive.CurrentUser, RegistryView.Default, StartupApproval.RunSubKey),
            StartupSourceKind.UserStartupFolder => (RegistryHive.CurrentUser, RegistryView.Default, StartupApproval.FolderSubKey),
            StartupSourceKind.LocalMachineRun => (RegistryHive.LocalMachine, RegistryView.Registry64, StartupApproval.RunSubKey),
            StartupSourceKind.LocalMachineRun32 => (RegistryHive.LocalMachine, RegistryView.Registry64, StartupApproval.Run32SubKey),
            StartupSourceKind.CommonStartupFolder => (RegistryHive.LocalMachine, RegistryView.Registry64, StartupApproval.FolderSubKey),
            _ => (RegistryHive.CurrentUser, RegistryView.Default, (string?)null),
        };
        if (subKey is null) return StartupChangeResult.Failed;
        if (hive == RegistryHive.LocalMachine && !IsElevated)
        {
            if (!HasCurrentSystemRegistration(item)) return StartupChangeResult.Failed;
            return await StartupApproval.ApplyElevatedAsync(subKey, item.ValueName, enabled);
        }

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var approvedKey = baseKey.CreateSubKey(subKey, writable: true);
            if (approvedKey is null) return StartupChangeResult.Failed;
            approvedKey.SetValue(item.ValueName, StartupApproval.CreatePayload(enabled), RegistryValueKind.Binary);
            return StartupChangeResult.Applied;
        }
        catch { return StartupChangeResult.Failed; }
    }

    private static bool HasCurrentSystemRegistration(StartupAppItem item)
    {
        if (item.SourceKind == StartupSourceKind.CommonStartupFolder)
            return StartupScanPath.GetLocalPath(item.Command) is { } localPath && File.Exists(localPath);

        try
        {
            var view = item.SourceKind == StartupSourceKind.LocalMachineRun32 ? RegistryView.Registry32 : RegistryView.Registry64;
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var run = machine.OpenSubKey(RunSubKey);
            var command = (run?.GetValue(item.ValueName) as string)?.Trim();
            return string.Equals(command, item.Command, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    private static void ReadRegistryRun(
        List<StartupAppItem> list, RegistryHive hive, RegistryView view,
        string approvedSubKey, StartupSourceKind kind, bool requiresElevation, PathScope scope, VolumeReadSet reads, CancellationToken token)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var runKey = baseKey.OpenSubKey(RunSubKey);
            if (runKey is null) return;
            using var approvedBase = RegistryKey.OpenBaseKey(hive, view == RegistryView.Registry32 ? RegistryView.Registry64 : view);
            using var approvedKey = approvedBase.OpenSubKey(approvedSubKey);

            foreach (var valueName in runKey.GetValueNames())
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(valueName)) continue;
                var cmd = (runKey.GetValue(valueName) as string)?.Trim();
                if (string.IsNullOrWhiteSpace(cmd)) continue;
                if (valueName.Equals("SecurityHealth", StringComparison.OrdinalIgnoreCase)) continue;

                var exePath = ExtractExecutablePath(cmd);
                var (friendlyName, publisher) = ReadFileMetadata(exePath, valueName);
                var icon = exePath is null ? null : AppIconService.ReadStartupIcon(exePath, scope, reads, out _);
                bool isEnabled = IsStartupApproved(approvedKey, valueName);

                list.Add(new StartupAppItem
                {
                    Id = $"{kind}:{valueName}",
                    ValueName = valueName,
                    DisplayName = friendlyName,
                    Publisher = publisher,
                    Command = cmd,
                    ExecutablePath = exePath,
                    PackagedIcon = icon,
                    SourceKind = kind,
                    CanToggle = true,
                    RequiresElevation = requiresElevation,
                    IsEnabled = isEnabled,
                });
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
    }

    private static void ReadStartupFolder(
        List<StartupAppItem> list, string folder, RegistryHive approvedHive,
        StartupSourceKind kind, bool requiresElevation, PathScope scope, VolumeReadSet reads, CancellationToken token)
    {
        if (StartupScanPath.GetLocalPath(folder) is not { } localFolder || !Directory.Exists(localFolder)) return;
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(approvedHive, RegistryView.Registry64);
            using var approvedKey = baseKey.OpenSubKey(StartupApproval.FolderSubKey);

            foreach (var file in Directory.EnumerateFiles(localFolder))
            {
                token.ThrowIfCancellationRequested();
                var fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

                var displayName = Path.GetFileNameWithoutExtension(file);
                var (_, publisher) = ReadFileMetadata(file, displayName);
                var icon = AppIconService.ReadStartupIcon(file, scope, reads, out var targetPath);
                bool isEnabled = IsStartupApproved(approvedKey, fileName);

                list.Add(new StartupAppItem
                {
                    Id = $"{kind}:{fileName}",
                    ValueName = fileName,
                    DisplayName = displayName,
                    Publisher = publisher,
                    Command = file,
                    ExecutablePath = targetPath,
                    PackagedIcon = icon,
                    SourceKind = kind,
                    CanToggle = true,
                    RequiresElevation = requiresElevation,
                    IsEnabled = isEnabled,
                });
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
    }

    public static bool IsStartupApproved(RegistryKey? approvedKey, string valueName)
    {
        try
        {
            if (approvedKey?.GetValue(valueName) is byte[] data && data.Length > 0)
                return (data[0] & 1) == 0;
        }
        catch { }
        return true;
    }

    public static string? ExtractExecutablePath(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var expanded = Environment.ExpandEnvironmentVariables(command.Trim());
        if (expanded.StartsWith('"'))
        {
            int end = expanded.IndexOf('"', 1);
            return end > 1 ? expanded[1..end] : null;
        }
        int exeIdx = expanded.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0) return expanded[..(exeIdx + 4)];
        int space = expanded.IndexOf(' ');
        return space > 0 ? expanded[..space] : expanded;
    }

    private static (string Name, string Publisher) ReadFileMetadata(string? exePath, string fallbackName)
    {
        if (StartupScanPath.GetLocalPath(exePath) is not { } localPath || !File.Exists(localPath))
            return (fallbackName, "");
        try
        {
            var info = FileVersionInfo.GetVersionInfo(localPath);
            var desc = !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription.Trim()
                : !string.IsNullOrWhiteSpace(info.ProductName) ? info.ProductName.Trim()
                : fallbackName;
            var company = info.CompanyName?.Trim() ?? "";
            return (desc, company);
        }
        catch { return (fallbackName, ""); }
    }
}
