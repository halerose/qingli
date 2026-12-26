using PurgeWin.Utilities;

namespace PurgeWin.Models;

public readonly record struct LeftoverSplitCounts(int ExactMatch, int NeedsConfirmation)
{
    public int Total => ExactMatch + NeedsConfirmation;
}

public readonly record struct LeftoverPartition<T>(IReadOnlyList<T> ExactMatches, IReadOnlyList<T> NeedsConfirmation);

public readonly record struct UninstallLeftoverCandidate(string Path, bool IsExactMatch, long Bytes);

public sealed record UninstallPlanApp(
    string Key,
    string? InstallLocation,
    bool WillUninstall,
    IReadOnlyList<UninstallLeftoverCandidate> Leftovers);

public sealed record UninstallAppCleanupPlan(
    string AppKey,
    IReadOnlyList<UninstallLeftoverCandidate> CleanableExactLeftovers,
    IReadOnlyList<UninstallLeftoverCandidate> ManualLeftovers,
    string? CleanableInstallLocation);

public sealed record UninstallCleanupPlan(
    IReadOnlyList<UninstallAppCleanupPlan> Apps,
    IReadOnlyList<string> ProtectedPaths)
{
    public int CleanableExactLeftoverCount => Apps.Sum(app => app.CleanableExactLeftovers.Count);
    public long CleanableExactLeftoverBytes => Apps.Sum(app => app.CleanableExactLeftovers.Sum(leftover => leftover.Bytes));
    public bool HasCleanableTargets => Apps.Any(app => app.CleanableExactLeftovers.Count > 0 || app.CleanableInstallLocation is not null);
}

public enum UninstallDialogDisabledReason
{
    None,
    CleanupUnchecked,
    NoCleanableTargets,
}

public sealed record UninstallDialogPlan(
    UninstallCleanupPlan Cleanup,
    bool CleanLeftovers,
    bool AnyWillUninstall,
    bool PrimaryButtonEnabled,
    UninstallDialogDisabledReason DisabledReason)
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

    public static UninstallCleanupPlan PlanCleanup(
        IReadOnlyList<UninstallPlanApp> selectedApps,
        IReadOnlyList<UninstallPlanApp> otherInstalledApps)
    {
        var selectedKeys = selectedApps.Select(app => app.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var protectedPaths = new List<string>();
        void AddProtected(string? path)
        {
            var normalized = NormalizePath(path);
            if (normalized.Length > 0) protectedPaths.Add(normalized);
        }

        foreach (var app in selectedApps)
        {
            foreach (var leftover in app.Leftovers)
                if (!leftover.IsExactMatch) AddProtected(leftover.Path);
            if (!app.WillUninstall) AddProtected(app.InstallLocation);
        }
        foreach (var app in otherInstalledApps)
        {
            if (selectedKeys.Contains(app.Key)) continue;
            AddProtected(app.InstallLocation);
            foreach (var leftover in app.Leftovers) AddProtected(leftover.Path);
        }

        var protections = protectedPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var plans = new List<UninstallAppCleanupPlan>(selectedApps.Count);
        foreach (var app in selectedApps)
        {
            var cleanable = new List<UninstallLeftoverCandidate>();
            var manual = new List<UninstallLeftoverCandidate>();
            foreach (var leftover in app.Leftovers)
            {
                if (leftover.IsExactMatch && !IsProtectedBy(leftover.Path, protections))
                    cleanable.Add(leftover);
                else
                    manual.Add(leftover);
            }

            string? installLocation = null;
            if (app.WillUninstall && !string.IsNullOrWhiteSpace(app.InstallLocation)
                && !IsProtectedBy(app.InstallLocation, protections))
                installLocation = app.InstallLocation;

            plans.Add(new UninstallAppCleanupPlan(app.Key, cleanable, manual, installLocation));
        }

        return new UninstallCleanupPlan(plans, protections);
    }

    public static UninstallDialogPlan PlanDialog(
        IReadOnlyList<UninstallPlanApp> selectedApps,
        IReadOnlyList<UninstallPlanApp> otherInstalledApps,
        bool cleanLeftovers)
    {
        var cleanup = PlanCleanup(selectedApps, otherInstalledApps);
        bool anyWillUninstall = selectedApps.Any(app => app.WillUninstall);
        bool enabled = anyWillUninstall || (cleanLeftovers && cleanup.HasCleanableTargets);
        var reason = enabled ? UninstallDialogDisabledReason.None
            : !cleanLeftovers ? UninstallDialogDisabledReason.CleanupUnchecked
            : UninstallDialogDisabledReason.NoCleanableTargets;
        return new UninstallDialogPlan(cleanup, cleanLeftovers, anyWillUninstall, enabled, reason);
    }

    public static string ExactGroupHeading(bool cleanLeftovers, int folderCount, long bytes) => cleanLeftovers
        ? Loc.Format(
            $"Correspondance exacte · sera nettoyé automatiquement ({folderCount} dossier(s) · {ByteFormatter.Format(bytes)})",
            $"Exact match · will be cleaned automatically ({folderCount} folder(s) · {ByteFormatter.Format(bytes)})")
        : Loc.Format(
            $"Correspondance exacte · ne sera pas nettoyé automatiquement (option décochée) ({folderCount} dossier(s) · {ByteFormatter.Format(bytes)})",
            $"Exact match · will not be cleaned automatically (option unchecked) ({folderCount} folder(s) · {ByteFormatter.Format(bytes)})");

    public static string DisabledReasonText(UninstallDialogDisabledReason reason) => reason switch
    {
        UninstallDialogDisabledReason.CleanupUnchecked => Loc.T(
            "Ces applications ne peuvent pas être désinstallées depuis le disque actuel et le nettoyage des dossiers de données est décoché.",
            "These applications cannot be uninstalled from the current drive, and data-folder cleanup is unchecked."),
        UninstallDialogDisabledReason.NoCleanableTargets => Loc.T(
            "Ces applications ne peuvent pas être désinstallées depuis le disque actuel et aucun dossier ne peut être nettoyé automatiquement : les dossiers candidats sont encore utilisés, partagés avec une autre application installée ou chevauchent un dossier à confirmer.",
            "These applications cannot be uninstalled from the current drive, and no folder can be cleaned automatically: candidate folders are still in use, shared with another installed app, or overlap a confirmation folder."),
        _ => "",
    };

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
