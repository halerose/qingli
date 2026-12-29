using Microsoft.Win32;
using PurgeWin.Models;

namespace PurgeWin.Services;

/// Port of AppUninstallScanner + OrphanLeftoverScanner + CommandLineToolScanner:
/// 1) Reads HKLM/HKCU Uninstall registry keys and pairs each app with its AppData leftovers.
/// 2) Finds orphaned AppData folders whose owning app is no longer installed.
/// 3) Scans CLI tools in Scoop, Cargo, npm global, pipx, uv, and ~/.local/bin.
public static partial class UninstallScanner
{
    private static readonly HashSet<string> ProtectedAppDataFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "Packages", "Programs", "Temp", "ConnectedDevicesPlatform",
        "D3DSCache", "PlaceholderTileLogoFolder", "Publishers", "VirtualStore", "Purge",
        "Comms", "PeerDistRepub", "SquirrelTemp", "CrashDumps", "NuGet", "pip", "uv",
        "npm-cache", "pnpm", "Yarn", "Google", "Mozilla", "BraveSoftware",
        "Steam", "1Password", "Bitwarden", "KeePass",
    };

    public static async Task<(List<InstalledAppItem> Apps, List<OrphanLeftoverItem> Orphans, List<CliToolItem> CliTools)> ScanAllAsync(
        ISet<string> excluded, CancellationToken token, IReadOnlyList<string>? activeDrives = null, bool allDrives = true)
    {
        return await Task.Run(() =>
        {
            var scope = new PathScope(activeDrives ?? PathScope.AvailableRoots(), excluded);
            using var reads = VolumeIoGate.Shared.AcquireReads(scope.Roots, token);
            var readToken = reads.Token;
            var apps = ScanInstalledApps(excluded, readToken, scope, allDrives, reads);
            var owners = ReadProtectionIndex(readToken, scope);
            var orphans = owners is null ? [] : ScanOrphanLeftovers(owners, excluded, readToken, scope);
            var cli = ScanCliTools(excluded, readToken, scope);
            return (apps, orphans.Where(o => scope.CanDelete(o.FullPath)).ToList(), cli.Where(c => scope.CanDelete(c.Path)).ToList());
        }, token);
    }

    private static List<InstalledAppItem> ScanInstalledApps(ISet<string> excluded, CancellationToken token, PathScope scope, bool allDrives, VolumeReadSet reads)
    {
        var raw = new Dictionary<string, InstalledAppItem>(StringComparer.OrdinalIgnoreCase);
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        var roamingApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);

        var localDirs = scope.Allows(localApp)
            ? SafeTopDirs(localApp).Where(d => scope.CanDelete(d.FullName)).ToList()
            : [];
        var roamingDirs = scope.Allows(roamingApp)
            ? SafeTopDirs(roamingApp).Where(d => scope.CanDelete(d.FullName)).ToList()
            : [];

        foreach (var (hive, view) in RegistryRoots)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var uninstallKey = baseKey.OpenSubKey(UninstallRoot);
                if (uninstallKey is null) continue;

                foreach (var subName in uninstallKey.GetSubKeyNames())
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        using var sub = uninstallKey.OpenSubKey(subName);
                        if (sub is null) continue;

                        var name = (sub.GetValue("DisplayName") as string)?.Trim();
                        if (string.IsNullOrEmpty(name)) continue;
                        if (sub.GetValue("SystemComponent") is int sys && sys == 1) continue;
                        if (!string.IsNullOrEmpty(sub.GetValue("ParentKeyName") as string)) continue;
                        if (name.StartsWith("KB", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("Windows SDK", StringComparison.OrdinalIgnoreCase)) continue;

                        var publisher = (sub.GetValue("Publisher") as string)?.Trim() ?? "";
                        var version = (sub.GetValue("DisplayVersion") as string)?.Trim() ?? "";
                        var installLoc = (sub.GetValue("InstallLocation") as string)?.Trim('"', ' ');
                        var uninstallStr = (sub.GetValue("UninstallString") as string)?.Trim();
                        var quietUninstallStr = (sub.GetValue("QuietUninstallString") as string)?.Trim();
                        var isMsi = sub.GetValue("WindowsInstaller") is int wi && wi == 1;
                        var displayIcon = (sub.GetValue("DisplayIcon") as string)?.Trim();
                        bool installedHere = string.IsNullOrEmpty(installLoc) ? allDrives
                            : PathScope.LexicalLocalPath(installLoc) is { } local && scope.Contains(local);
                        bool hasUninstallCommand = !string.IsNullOrWhiteSpace(uninstallStr) || !string.IsNullOrWhiteSpace(quietUninstallStr);
                        var blockReason = UninstallLeftoverRules.ClassifyBlockReason(hasUninstallCommand, installedHere);

                        long appBytes = 0;
                        if (installedHere && sub.GetValue("EstimatedSize") is int estKb && estKb > 0)
                            appBytes = estKb * 1024L;
                        else if (installedHere && !string.IsNullOrEmpty(installLoc) && Directory.Exists(installLoc) && !DeletionSafetyPolicy.IsProtected(installLoc))
                            appBytes = FolderSizing.Measure(installLoc, token).Bytes;

                        var leftovers = MatchLeftovers(name, publisher, localDirs, roamingDirs, excluded, token);
                        // Many legitimate uninstall entries have no EstimatedSize.
                        // Hiding them would also make their AppData look orphaned.
                        if (!installedHere && leftovers.Count == 0) continue;

                        var icon = AppIconService.ReadAppIcon(name, displayIcon, installLoc, scope, reads);
                        var appKey = UninstallLeftoverRules.RegistryAppKey(hive.ToString(), view.ToString(), subName);

                        // Display names are not unique: parallel versions, per-user
                        // installs and editions can legitimately share the same name.
                        raw[appKey] = new InstalledAppItem
                        {
                            Key = appKey, DisplayName = name, Publisher = publisher, DisplayVersion = version,
                            InstallLocation = installLoc, UninstallString = uninstallStr,
                            QuietUninstallString = quietUninstallStr, IsWindowsInstaller = isMsi,
                            DisplayIcon = displayIcon,
                            IconBytes = icon,
                            AppBytes = appBytes, Leftovers = leftovers,
                            CanUninstall = blockReason == UninstallBlockReason.None,
                            BlockReason = blockReason,
                        };
                    }
                    catch { }
                }
            }
            catch { }
        }

        return raw.Values.OrderByDescending(a => a.TotalBytes).ToList();
    }

    private static List<AppLeftoverItem> MatchLeftovers(
        string appName, string publisher, List<DirectoryInfo> localDirs, List<DirectoryInfo> roamingDirs,
        ISet<string> excluded, CancellationToken token)
    {
        var items = new List<AppLeftoverItem>();
        var cleanToken = UninstallLeftoverRules.NormalizeNameToken(appName);
        if (cleanToken.Length < 4) return items;

        void CheckDirs(List<DirectoryInfo> dirs, string scopeLabel)
        {
            foreach (var dir in dirs)
            {
                if (ProtectedAppDataFolders.Contains(dir.Name) || excluded.Contains(dir.FullName)) continue;
                var dirToken = UninstallLeftoverRules.NormalizeNameToken(dir.Name);
                var exact = dirToken.Equals(cleanToken, StringComparison.OrdinalIgnoreCase);
                var partial = !exact && dirToken.Length >= 5 && cleanToken.Contains(dirToken, StringComparison.OrdinalIgnoreCase);
                if (!exact && !partial) continue;

                var (bytes, _) = FolderSizing.Measure(dir.FullName, token);
                if (bytes < 32 * 1024) continue;
                items.Add(new AppLeftoverItem
                {
                    Path = dir.FullName, ScopeLabel = scopeLabel, Bytes = bytes,
                    IsExactMatch = exact, IsSelected = exact,
                });
            }
        }

        CheckDirs(localDirs, "AppData\\Local");
        CheckDirs(roamingDirs, "AppData\\Roaming");
        return items;
    }

    private static List<OrphanLeftoverItem> ScanOrphanLeftovers(
        IReadOnlyList<UninstallPlanApp> installedApps, ISet<string> excluded, CancellationToken token, PathScope scope)
    {
        var orphans = new List<OrphanLeftoverItem>();
        var claimedPaths = installedApps.SelectMany(a => a.Leftovers.Select(l => l.Path).Append(a.InstallLocation ?? ""))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        var roamingApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);

        foreach (var (root, kind) in new[] { (localApp, "AppData\\Local"), (roamingApp, "AppData\\Roaming") })
        {
            if (!scope.Allows(root)) continue;
            foreach (var dir in SafeTopDirs(root))
            {
                token.ThrowIfCancellationRequested();
                if (ProtectedAppDataFolders.Contains(dir.Name) || claimedPaths.Contains(dir.FullName) || excluded.Contains(dir.FullName))
                    continue;
                var tok = UninstallLeftoverRules.NormalizeNameToken(dir.Name);
                if (tok.Length < 4 || UninstallLeftoverRules.OverlapsAny([dir.FullName], claimedPaths))
                    continue;
                // The age gate checks only the top-level folder timestamp; files inside may be
                // newer and the newest internal modification stays visible as LastModified.
                if (dir.LastWriteTime > DateTime.Now.AddDays(-UninstallLeftoverRules.PossibleLeftoverMinAgeDays)) continue;

                var (bytes, mod) = FolderSizing.Measure(dir.FullName, token);
                if (bytes < UninstallLeftoverRules.PossibleLeftoverMinBytes) continue;
                orphans.Add(new OrphanLeftoverItem
                {
                    FolderName = dir.Name, FullPath = dir.FullName, LocationKind = kind,
                    Bytes = bytes, LastModified = mod,
                });
            }
        }
        return orphans.OrderByDescending(o => o.Bytes).ToList();
    }

    private static List<CliToolItem> ScanCliTools(ISet<string> excluded, CancellationToken token, PathScope scope)
    {
        var tools = new List<CliToolItem>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);

        (string Dir, string Manager, string? CmdPrefix)[] roots =
        [
            (Path.Combine(home, "scoop", "apps"), "Scoop", "scoop uninstall"),
            (Path.Combine(appData, "npm", "node_modules"), "npm global", "npm uninstall -g"),
            (Path.Combine(home, ".local", "pipx", "venvs"), "pipx", "pipx uninstall"),
            (Path.Combine(appData, "uv", "tools"), "uv tool", "uv tool uninstall"),
        ];

        foreach (var (root, manager, cmdPrefix) in roots)
        {
            if (!scope.Allows(root) || !Directory.Exists(root)) continue;
            foreach (var dir in SafeTopDirs(root))
            {
                token.ThrowIfCancellationRequested();
                if (dir.Name.StartsWith('.') || dir.Name.Equals("scoop", StringComparison.OrdinalIgnoreCase) || excluded.Contains(dir.FullName))
                    continue;
                var (bytes, _) = FolderSizing.Measure(dir.FullName, token);
                if (bytes < 64 * 1024) continue;
                tools.Add(new CliToolItem
                {
                    Name = dir.Name, Manager = manager, Path = dir.FullName, Bytes = bytes,
                    UninstallCommand = cmdPrefix is null ? null : $"{cmdPrefix} {dir.Name}",
                });
            }
        }
        return tools.OrderByDescending(t => t.Bytes).ToList();
    }

    private static List<DirectoryInfo> SafeTopDirs(string root)
    {
        try
        {
            return new DirectoryInfo(root).EnumerateDirectories("*", new EnumerationOptions
            {
                IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
            }).ToList();
        }
        catch { return []; }
    }

}
