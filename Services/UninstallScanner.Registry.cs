using Microsoft.Win32;
using PurgeWin.Models;

namespace PurgeWin.Services;

public static partial class UninstallScanner
{
    internal const string UninstallRoot = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private static readonly (RegistryHive Hive, RegistryView View)[] RegistryRoots =
    [
        (RegistryHive.CurrentUser, RegistryView.Default),
        (RegistryHive.LocalMachine, RegistryView.Registry64),
        (RegistryHive.LocalMachine, RegistryView.Registry32),
    ];

    public static bool RegistrySubKeyExists(string registryKey)
    {
        // Unknown identity or access failure must never authorize deletion.
        if (string.IsNullOrWhiteSpace(registryKey)) return true;
        var parts = registryKey.Split(':', 3);
        if (parts.Length != 3 || string.IsNullOrWhiteSpace(parts[2]) || parts[2].Contains('\\')
            || !Enum.TryParse<RegistryHive>(parts[0], out var hive)
            || !Enum.TryParse<RegistryView>(parts[1], out var view)
            || !RegistryRoots.Contains((hive, view))) return true;
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var sub = root.OpenSubKey($@"{UninstallRoot}\{parts[2]}");
            return sub is not null;
        }
        catch { return true; }
    }

    internal static IEnumerable<string> ProtectionRoots(PathScope? scope, Func<string, bool> exists) =>
        new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData }
            .Select(folder => Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify))
            .Where(root => scope is null || scope.Allows(root))
            .Where(exists);

    // Independent of the visible drive, size, display and uninstaller filters.
    // Read again before deletion so newly registered owners can veto a target.
    internal static IReadOnlyList<UninstallPlanApp>? ReadProtectionIndex(CancellationToken token = default, PathScope? scope = null)
    {
        var owners = new List<UninstallPlanApp>();
        try
        {
            var directories = ProtectionRoots(scope, Directory.Exists)
                .SelectMany(path => Directory.EnumerateDirectories(path))
                .Where(path => scope is null || scope.Allows(path))
                .Select(path => (Path: path, Token: UninstallLeftoverRules.NormalizeNameToken(Path.GetFileName(path))))
                .Where(dir => dir.Token.Length >= 3).ToArray();
            foreach (var (hive, view) in RegistryRoots)
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = root.OpenSubKey(UninstallRoot);
                if (uninstall is null) continue;
                foreach (var name in uninstall.GetSubKeyNames())
                {
                    token.ThrowIfCancellationRequested();
                    using var sub = uninstall.OpenSubKey(name);
                    if (sub is null) return null;
                    var key = UninstallLeftoverRules.RegistryAppKey(hive.ToString(), view.ToString(), name);
                    var location = (sub.GetValue("InstallLocation") as string)?.Trim('"', ' ');
                    var display = (sub.GetValue("DisplayName") as string)?.Trim();
                    var owner = new UninstallPlanApp(key, location, false, [], string.IsNullOrEmpty(display) ? name : display,
                        Publisher: sub.GetValue("Publisher") as string ?? "");
                    var claims = owner.NameMatcher();
                    var associated = directories.Where(dir => claims(dir.Token))
                        .Select(dir => new UninstallLeftoverCandidate(dir.Path, false, 0)).ToArray();
                    owners.Add(owner with { Leftovers = associated });
                }
            }
            return owners;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }
}
