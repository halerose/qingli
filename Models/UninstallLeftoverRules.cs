using PurgeWin.Utilities;

namespace PurgeWin.Models;

public enum UninstallBlockReason
{
    None,
    NoUninstaller,
    OutsideSelectedScope,
}

public enum UninstallBlockSummary
{
    None,
    NoUninstaller,
    OutsideSelectedScope,
    Mixed,
    Unavailable,
}

public enum UninstallDialogDisabledReason
{
    None,
    CleanupUnchecked,
    NoCandidateFolders,
    NoCleanableTargets,
}

public readonly record struct LeftoverSplitCounts(int ExactMatch, int NeedsConfirmation)
{
    public int Total => ExactMatch + NeedsConfirmation;
}

public readonly record struct LeftoverPartition<T>(IReadOnlyList<T> ExactMatches, IReadOnlyList<T> NeedsConfirmation);

public readonly record struct UninstallLeftoverCandidate(string Path, bool IsExactMatch, long Bytes);

public sealed record UninstallCacheCandidate(
    string Key,
    string Title,
    IReadOnlyList<string> Paths,
    long Bytes,
    IReadOnlyList<string>? CleanupTargets = null)
{
    public IReadOnlyList<string> ProtectionPaths =>
        CleanupTargets is null || CleanupTargets.Count == 0 ? Paths : Paths.Concat(CleanupTargets).ToList();
}

public sealed record UninstallPlanApp(
    string Key,
    string? InstallLocation,
    bool WillUninstall,
    IReadOnlyList<UninstallLeftoverCandidate> Leftovers,
    string DisplayName = "",
    UninstallBlockReason BlockReason = UninstallBlockReason.None);

public sealed record UninstallAppCleanupPlan(
    string AppKey,
    IReadOnlyList<UninstallLeftoverCandidate> CleanableExactLeftovers,
    IReadOnlyList<UninstallLeftoverCandidate> ManualLeftovers,
    string? CleanableInstallLocation,
    IReadOnlyList<UninstallCacheCandidate> CleanableCaches,
    int CandidateLeftoverCount);

public sealed record UninstallCleanupPlan(
    IReadOnlyList<UninstallAppCleanupPlan> Apps,
    IReadOnlyList<string> ProtectedPaths)
{
    public int CleanableExactLeftoverCount => Apps.Sum(app => app.CleanableExactLeftovers.Count);
    public long CleanableExactLeftoverBytes => Apps.Sum(app => app.CleanableExactLeftovers.Sum(leftover => leftover.Bytes));
    public int CleanableCacheCount => Apps.Sum(app => app.CleanableCaches.Count);
    public long CleanableCacheBytes => Apps.Sum(app => app.CleanableCaches.Sum(cache => cache.Bytes));
    public bool HasCleanableTargets => Apps.Any(app => app.CleanableExactLeftovers.Count > 0
        || app.CleanableInstallLocation is not null || app.CleanableCaches.Count > 0);

    public IReadOnlyList<string> CleanablePaths => Apps
        .SelectMany(app => app.CleanableExactLeftovers
            .Select(leftover => leftover.Path)
            .Concat(app.CleanableInstallLocation is { } installLocation ? [installLocation] : []))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    public IReadOnlyList<UninstallCacheCandidate> CleanableCaches => Apps
        .SelectMany(app => app.CleanableCaches)
        .GroupBy(cache => cache.Key, StringComparer.OrdinalIgnoreCase)
        .Select(group => group.First())
        .ToList();
}

public sealed record UninstallDialogPlan(
    UninstallCleanupPlan Cleanup,
    bool CleanLeftovers,
    bool AnyWillUninstall,
    bool PrimaryButtonEnabled,
    UninstallDialogDisabledReason DisabledReason,
    UninstallBlockSummary BlockSummary)
{
    public bool ExactMatchesAutoCleaned => CleanLeftovers;
}

public static class UninstallLeftoverRules
{
    public const int PossibleLeftoverMinAgeDays = 30;
    public const long PossibleLeftoverMinBytes = 512L * 1024;

    public static LeftoverSplitCounts Count(IEnumerable<bool> isExactMatch)
    {
        int exact = 0;
        int needsConfirmation = 0;
        foreach (var value in isExactMatch)
        {
            if (value) exact++;
            else needsConfirmation++;
        }
        return new LeftoverSplitCounts(exact, needsConfirmation);
    }

    public static LeftoverPartition<T> Partition<T>(IEnumerable<T> leftovers, Func<T, bool> isExactMatch)
    {
        var exact = new List<T>();
        var needsConfirmation = new List<T>();
        foreach (var item in leftovers)
        {
            if (isExactMatch(item)) exact.Add(item);
            else needsConfirmation.Add(item);
        }
        return new LeftoverPartition<T>(exact, needsConfirmation);
    }

    public static UninstallBlockReason ClassifyBlockReason(bool hasUninstallCommand, bool installedInScope) =>
        !hasUninstallCommand ? UninstallBlockReason.NoUninstaller
        : !installedInScope ? UninstallBlockReason.OutsideSelectedScope
        : UninstallBlockReason.None;

    public static bool IsUninstallConfirmed(bool registryEntryPresent) => !registryEntryPresent;

    public static string RegistryAppKey(string hive, string registryView, string subKey) =>
        $"{hive}:{registryView}:{subKey}";

    public static string UninstallHintText(UninstallBlockReason reason) => reason switch
    {
        UninstallBlockReason.NoUninstaller => Loc.T(
            "Aucun désinstalleur n’a été trouvé pour cette application",
            "No uninstaller was found for this application"),
        UninstallBlockReason.OutsideSelectedScope => Loc.T(
            "Cette application se trouve en dehors de la plage de disques sélectionnée et ne peut pas être désinstallée depuis cette plage",
            "This application is outside the currently selected drive scope and cannot be uninstalled from it"),
        _ => Loc.T("Ouvrir le désinstalleur de l'application", "Open the application's uninstaller"),
    };

    public static UninstallCleanupPlan PlanCleanup(
        IReadOnlyList<UninstallPlanApp> selectedApps,
        IReadOnlyList<UninstallPlanApp> otherInstalledApps,
        IReadOnlyList<UninstallCacheCandidate>? appCaches = null,
        Func<string, bool>? isInstallLocationCleanable = null)
    {
        var selectedKeys = selectedApps.Select(app => app.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var protectedPaths = new List<string>();
        void AddProtected(string? path)
        {
            var normalized = NormalizePath(path);
            if (normalized.Length > 0) protectedPaths.Add(normalized);
        }

        var otherApps = otherInstalledApps.Where(app => !selectedKeys.Contains(app.Key)).ToList();
        foreach (var app in selectedApps)
        {
            if (!app.WillUninstall)
            {
                AddProtected(app.InstallLocation);
                foreach (var leftover in app.Leftovers) AddProtected(leftover.Path);
                continue;
            }
            foreach (var leftover in app.Leftovers)
                if (!leftover.IsExactMatch) AddProtected(leftover.Path);
        }
        foreach (var app in otherApps)
        {
            AddProtected(app.InstallLocation);
            foreach (var leftover in app.Leftovers) AddProtected(leftover.Path);
        }

        var protections = protectedPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var protectedOwners = selectedApps.Where(app => !app.WillUninstall).Concat(otherApps).ToList();
        var cleanableCachesByApp = new List<UninstallCacheCandidate>[selectedApps.Count];
        for (int i = 0; i < cleanableCachesByApp.Length; i++) cleanableCachesByApp[i] = [];
        var seenCacheKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cache in appCaches ?? [])
        {
            if (!seenCacheKeys.Add(cache.Key)) continue;
            if (cache.ProtectionPaths.Any(path => IsProtectedBy(path, protections))) continue;
            if (protectedOwners.Any(owner => CacheMatchesApp(cache, owner))) continue;
            for (int i = 0; i < selectedApps.Count; i++)
            {
                if (!selectedApps[i].WillUninstall || !CacheMatchesApp(cache, selectedApps[i])) continue;
                cleanableCachesByApp[i].Add(cache);
                break;
            }
        }

        var plans = new List<UninstallAppCleanupPlan>(selectedApps.Count);
        for (int i = 0; i < selectedApps.Count; i++)
        {
            var app = selectedApps[i];
            var cleanable = new List<UninstallLeftoverCandidate>();
            var manual = new List<UninstallLeftoverCandidate>();
            foreach (var leftover in app.Leftovers)
            {
                if (app.WillUninstall && leftover.IsExactMatch && !IsProtectedBy(leftover.Path, protections))
                    cleanable.Add(leftover);
                else
                    manual.Add(leftover);
            }

            string? installLocation = null;
            if (app.WillUninstall && !string.IsNullOrWhiteSpace(app.InstallLocation)
                && !IsProtectedBy(app.InstallLocation, protections)
                && (isInstallLocationCleanable?.Invoke(app.InstallLocation) ?? true))
                installLocation = app.InstallLocation;

            plans.Add(new UninstallAppCleanupPlan(app.Key, cleanable, manual, installLocation,
                cleanableCachesByApp[i], app.Leftovers.Count));
        }

        return new UninstallCleanupPlan(plans, protections);
    }

    public static UninstallDialogPlan PlanDialog(
        IReadOnlyList<UninstallPlanApp> selectedApps,
        IReadOnlyList<UninstallPlanApp> otherInstalledApps,
        bool cleanLeftovers,
        IReadOnlyList<UninstallCacheCandidate>? appCaches = null,
        Func<string, bool>? isInstallLocationCleanable = null) =>
        PlanDialog(PlanCleanup(selectedApps, otherInstalledApps, appCaches, isInstallLocationCleanable),
            selectedApps, cleanLeftovers);

    public static UninstallDialogPlan PlanDialog(
        UninstallCleanupPlan cleanup,
        IReadOnlyList<UninstallPlanApp> selectedApps,
        bool cleanLeftovers)
    {
        bool anyWillUninstall = selectedApps.Any(app => app.WillUninstall);
        bool enabled = anyWillUninstall || (cleanLeftovers && cleanup.HasCleanableTargets);
        bool hasCandidateFolders = cleanup.Apps.Any(app => app.CandidateLeftoverCount > 0);
        var reason = enabled ? UninstallDialogDisabledReason.None
            : !cleanLeftovers ? UninstallDialogDisabledReason.CleanupUnchecked
            : hasCandidateFolders ? UninstallDialogDisabledReason.NoCleanableTargets
            : UninstallDialogDisabledReason.NoCandidateFolders;
        return new UninstallDialogPlan(cleanup, cleanLeftovers, anyWillUninstall, enabled, reason,
            SummarizeBlockReasons(selectedApps));
    }

    public static UninstallBlockSummary SummarizeBlockReasons(IEnumerable<UninstallPlanApp> selectedApps)
    {
        bool noUninstaller = false, outside = false, unavailable = false;
        foreach (var app in selectedApps)
        {
            if (app.WillUninstall) continue;
            switch (app.BlockReason)
            {
                case UninstallBlockReason.NoUninstaller: noUninstaller = true; break;
                case UninstallBlockReason.OutsideSelectedScope: outside = true; break;
                default: unavailable = true; break;
            }
        }
        if (unavailable) return UninstallBlockSummary.Unavailable;
        if (noUninstaller && outside) return UninstallBlockSummary.Mixed;
        if (noUninstaller) return UninstallBlockSummary.NoUninstaller;
        if (outside) return UninstallBlockSummary.OutsideSelectedScope;
        return UninstallBlockSummary.None;
    }

    public static string ExactGroupHeading(bool cleanLeftovers, int folderCount, long bytes) => cleanLeftovers
        ? Loc.Format(
            $"Correspondance exacte · sera nettoyé automatiquement ({folderCount} dossier(s) · {ByteFormatter.Format(bytes)})",
            $"Exact match · will be cleaned automatically ({folderCount} folder(s) · {ByteFormatter.Format(bytes)})")
        : Loc.Format(
            $"Correspondance exacte · ne sera pas nettoyé automatiquement (option décochée) ({folderCount} dossier(s) · {ByteFormatter.Format(bytes)})",
            $"Exact match · will not be cleaned automatically (option unchecked) ({folderCount} folder(s) · {ByteFormatter.Format(bytes)})");

    public static string InstallDirectoryGroupHeading(bool cleanLeftovers) => cleanLeftovers
        ? Loc.T(
            "Dossier d’installation résiduel · sera nettoyé automatiquement",
            "Residual install directory · will be cleaned automatically")
        : Loc.T(
            "Dossier d’installation résiduel · ne sera pas nettoyé automatiquement (option décochée)",
            "Residual install directory · will not be cleaned automatically (option unchecked)");

    public static string CacheGroupHeading(bool cleanLeftovers, int cacheCount, long bytes) => cleanLeftovers
        ? Loc.Format(
            $"Caches correspondants · seront nettoyés automatiquement ({cacheCount} élément(s) · {ByteFormatter.Format(bytes)})",
            $"Matching caches · will be cleaned automatically ({cacheCount} item(s) · {ByteFormatter.Format(bytes)})")
        : Loc.Format(
            $"Caches correspondants · ne seront pas nettoyés automatiquement (option décochée) ({cacheCount} élément(s) · {ByteFormatter.Format(bytes)})",
            $"Matching caches · will not be cleaned automatically (option unchecked) ({cacheCount} item(s) · {ByteFormatter.Format(bytes)})");

    public static string DisabledReasonText(UninstallDialogPlan plan) =>
        DisabledReasonText(plan.DisabledReason, plan.BlockSummary);

    public static string DisabledReasonText(UninstallDialogDisabledReason reason, UninstallBlockSummary blockSummary)
    {
        if (reason == UninstallDialogDisabledReason.None) return "";
        string block = blockSummary switch
        {
            UninstallBlockSummary.NoUninstaller => Loc.T(
                "Aucun désinstalleur n’a été trouvé pour ces applications",
                "No uninstaller was found for these applications"),
            UninstallBlockSummary.OutsideSelectedScope => Loc.T(
                "Ces applications se trouvent en dehors de la plage de disques sélectionnée et ne peuvent pas être désinstallées depuis cette plage",
                "These applications are outside the currently selected drive scope and cannot be uninstalled from it"),
            UninstallBlockSummary.Mixed => Loc.T(
                "Certaines applications n’ont pas de désinstalleur et d’autres se trouvent en dehors de la plage de disques sélectionnée",
                "Some applications have no uninstaller, and others are outside the currently selected drive scope"),
            _ => Loc.T(
                "Ces applications ne peuvent pas être désinstallées",
                "These applications cannot be uninstalled"),
        };
        string cleanup = reason switch
        {
            UninstallDialogDisabledReason.CleanupUnchecked => Loc.T(
                "le nettoyage des dossiers de données est décoché",
                "data-folder cleanup is unchecked"),
            UninstallDialogDisabledReason.NoCandidateFolders => Loc.T(
                "aucun dossier de données candidat n’a été trouvé pour elles",
                "no candidate data folders were found for them"),
            UninstallDialogDisabledReason.NoCleanableTargets => Loc.T(
                "des dossiers de données candidats existent, mais aucun ne peut être nettoyé automatiquement : ils sont encore utilisés par une application installée, partagés avec une autre application installée, protégés ou nécessitent une confirmation",
                "candidate data folders exist, but none can be cleaned automatically: they are still in use by an installed app, shared with another installed app, protected, or need confirmation"),
            _ => "",
        };
        if (cleanup.Length == 0) return block + ".";
        return Loc.Format(
            $"{block} et {cleanup}.",
            $"{block}, and {cleanup}.");
    }

    public static bool OverlapsAny(IEnumerable<string> paths, IEnumerable<string> protectedPaths)
    {
        var protections = protectedPaths.Select(NormalizePath).Where(path => path.Length > 0).ToList();
        return paths.Any(path => IsProtectedBy(path, protections));
    }

    public static bool IsProtectedBy(string? path, IReadOnlyList<string> protectedPaths)
    {
        var normalized = NormalizePath(path);
        if (normalized.Length == 0) return true;
        foreach (var protectedPath in protectedPaths)
        {
            var candidate = NormalizePath(protectedPath);
            if (IsSameOrDescendant(candidate, normalized) || IsSameOrDescendant(normalized, candidate))
                return true;
        }
        return false;
    }

    private static bool CacheMatchesApp(UninstallCacheCandidate cache, UninstallPlanApp app)
    {
        var appToken = NormalizeNameToken(app.DisplayName);
        return appToken.Length >= 4
            && NormalizeNameToken(cache.Title).Contains(appToken, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeNameToken(string? value) => string.IsNullOrEmpty(value)
        ? ""
        : new string(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim())).Replace('/', '\\');
        }
        catch
        {
            return Path.TrimEndingDirectorySeparator(path.Trim()).Replace('/', '\\');
        }
    }

    private static bool IsSameOrDescendant(string parent, string child)
    {
        if (parent.Length == 0 || child.Length == 0) return false;
        if (parent.Equals(child, StringComparison.OrdinalIgnoreCase)) return true;
        char separator = Path.DirectorySeparatorChar;
        var prefix = parent.EndsWith(separator) ? parent : parent + separator;
        return child.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
