using System.Diagnostics;
using Microsoft.Win32;
using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

/// Purge for Windows:
/// 1) Windows Startup registration (HKCU\...\Run\Purge)
/// 2) Windows Scheduled Task registration (schtasks.exe /Create /TN "PurgeSafeCleanup")
/// 3) Headless "--scheduled-clean" runner
/// 4) Self-uninstaller (removes startup, scheduled task, and optionally %LOCALAPPDATA%\Purge)
public static class SystemIntegration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "Purge";
    private const string ScheduledTaskName = "PurgeSafeCleanup";

    public static bool IsLaunchAtStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return !string.IsNullOrEmpty(key?.GetValue(RunValueName) as string);
        }
        catch { return false; }
    }

    public static bool SetLaunchAtStartup(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return false;
            if (enabled)
            {
                var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Purge.exe");
                key.SetValue(RunValueName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch { return false; }
    }

    public static bool ApplyScheduledCleaning(string frequency)
    {
        try
        {
            if (string.IsNullOrEmpty(frequency) || frequency == "off")
            {
                return RunSchtasks(["/Delete", "/TN", ScheduledTaskName, "/F"], allowMissing: true);
            }

            var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Purge.exe");
            string[] scheduleArgs = frequency switch
            {
                "weekly" => ["/SC", "WEEKLY", "/D", "MON", "/ST", "12:00"],
                "quarterly" => ["/SC", "MONTHLY", "/MO", "3", "/D", "1", "/ST", "12:00"],
                _ => ["/SC", "MONTHLY", "/D", "1", "/ST", "12:00"],
            };
            string[] args = ["/Create", "/TN", ScheduledTaskName, "/TR", $"\"{exe}\" --scheduled-clean", ..scheduleArgs, "/F"];
            return RunSchtasks(args);
        }
        catch { return false; }
    }

    public static async Task RunHeadlessScheduledCleanAsync()
    {
        var settings = AppData.Load<AppSettings>("settings.json");
        Loc.SetLanguage(settings.Language);
        var history = AppData.Load<HistoryLog>("history.json");
        var excluded = settings.ExcludedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roots = PathScope.AvailableRoots().Where(root => settings.SelectedDrive == "ALL"
            || root.Equals(settings.SelectedDrive, StringComparison.OrdinalIgnoreCase)).ToArray();
        var scope = new PathScope(roots, excluded);

        var items = await CacheScanner.ScanAsync(null, excluded, CancellationToken.None, roots);
        var safeItems = items.Where(i => i.IsSafe).ToList();
        var devItems = await DevScanner.ScanAsync(null, excluded, settings.StaleProjectDays,
            settings.CustomProjectRoots, roots, CancellationToken.None, globalCachesOnly: true);
        var devPaths = devItems.Where(i => i.IsSafe && i.Section == DevSectionKind.GlobalCache)
            .SelectMany(i => i.Paths.Select(path => (i.Title, path))).ToList();
        if (safeItems.Count == 0 && devPaths.Count == 0) return;

        var caches = await FileDeleter.CleanAsync(safeItems, scope: scope);
        var dev = await FileDeleter.CleanPathsAsync(devPaths, scope: scope);
        var outcome = new CleanOutcome(caches.FreedBytes + dev.FreedBytes, caches.MovedCount + dev.MovedCount,
            caches.MovedPaths.Concat(dev.MovedPaths).ToList(), caches.Failures.Concat(dev.Failures).ToList(),
            SkippedCount: (caches.SkippedCount ?? 0) + (dev.SkippedCount ?? 0),
            FailedCount: (caches.FailedCount ?? 0) + (dev.FailedCount ?? 0),
            Moves: (caches.Moves ?? []).Concat(dev.Moves ?? []).ToList());
        if (settings.EmptyRecycleBinAfterCleaning && outcome.MovedCount > 0)
        {
            var empty = await RecycleBin.EmptyAsync(roots);
            outcome = outcome with
            {
                RecycleBinEmptied = empty.Failures.Count == 0,
                RecycleBinEmptyRequested = true,
                Failures = outcome.Failures.Concat(empty.Failures.Select(f => new CleanFailure(Loc.T("Corbeille", "Recycle Bin"), f, CleanFailureKind.Emptying))).ToList(),
            };
        }
        if (outcome.MovedCount > 0 || outcome.Failures.Count > 0 || outcome.SkippedCount > 0)
        {
            history.Entries.Insert(0, new HistoryEntry
            {
                Date = DateTime.Now,
                Trigger = "scheduled",
                FreedBytes = outcome.FreedBytes,
                ItemCount = outcome.MovedCount,
                SkippedCount = outcome.SkippedCount,
                FailedCount = outcome.FailedCount,
                RecycleBinEmptied = outcome.RecycleBinEmptied,
                RecycleBinEmptyRequested = outcome.RecycleBinEmptyRequested,
                Moved = outcome.MovedPaths.ToList(),
                Skipped = outcome.Failures.Select(CleanResultText.Detail).ToList(),
                Failures = outcome.Failures.ToList(),
                Moves = outcome.Moves?.ToList() ?? [],
            });
            AppData.Save("history.json", history);
        }
    }

    public static void UninstallPurge(bool removeAppData)
    {
        try
        {
            SetLaunchAtStartup(false);
            RunSchtasks(["/Delete", "/TN", ScheduledTaskName, "/F"], allowMissing: true);
            if (removeAppData && Directory.Exists(AppData.Folder))
            {
                RecycleBin.MoveToRecycleBin(AppData.Folder);
            }
        }
        catch { }
    }

    private static bool RunSchtasks(IReadOnlyList<string> arguments, bool allowMissing = false)
    {
        try
        {
            var schtasksExe = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            var psi = new ProcessStartInfo(schtasksExe)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            };
            foreach (var arg in arguments) psi.ArgumentList.Add(arg);
            using var p = Process.Start(psi);
            if (p is null || !p.WaitForExit(4000)) return false;
            return p.ExitCode == 0 || (allowMissing && p.ExitCode == 1);
        }
        catch { return false; }
    }
}
