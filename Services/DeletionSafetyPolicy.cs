using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

public enum DeletionDecision { Allowed, NotInAllowlist, ProtectedLocation, ReparsePoint, Missing, TooYoung }

/// Port of DeletionSafetyPolicy.evaluate. Every App Caches removal goes
/// through Evaluate, which re-reads the allowlist from disk at delete time:
/// a path is allowed only when the catalog still expands to it (Folder mode)
/// or to its parent (Contents mode), and it is never a protected location.
public static class DeletionSafetyPolicy
{
    private static readonly Lazy<HashSet<string>> Protected = new(BuildProtected);
    private static readonly Lazy<string[]> ProtectedVaultPrefixes = new(BuildProtectedVaultPrefixes);
    private static readonly HashSet<string> SystemRootNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData",
        "$Recycle.Bin", "System Volume Information", "Recovery", "PerfLogs",
    };

    public static DeletionDecision Evaluate(string path, CatalogEntry entry)
    {
        string full;
        try { full = Path.GetFullPath(path).TrimEnd('\\'); }
        catch { return DeletionDecision.NotInAllowlist; }

        if (!File.Exists(full) && !Directory.Exists(full)) return DeletionDecision.Missing;
        if (IsProtected(full)) return DeletionDecision.ProtectedLocation;
        if (PathExpander.IsReparsePoint(full) || PathExpander.HasReparsePointAncestor(full))
            return DeletionDecision.ReparsePoint;
        if (full.Count(c => c == '\\') < 3) return DeletionDecision.ProtectedLocation;

        switch (entry.CleanMode)
        {
            case CleanMode.Folder:
                return MatchesRoot(full, entry.Paths) ? DeletionDecision.Allowed : DeletionDecision.NotInAllowlist;
            case CleanMode.Contents:
                var parent = Path.GetDirectoryName(full)?.TrimEnd('\\');
                if (parent is null || !MatchesRoot(parent, entry.Paths)) return DeletionDecision.NotInAllowlist;
                if (entry.MinAgeHours > 0)
                {
                    var changed = Directory.Exists(full) ? Directory.GetLastWriteTime(full) : File.GetLastWriteTime(full);
                    if (changed > DateTime.Now.AddHours(-entry.MinAgeHours)) return DeletionDecision.TooYoung;
                }
                return DeletionDecision.Allowed;
        }
        return DeletionDecision.NotInAllowlist;
    }

    private static bool MatchesRoot(string candidate, IEnumerable<string> templates)
    {
        foreach (var template in templates)
        {
            // For a canonical literal local path, avoid expanding each path
            // component twice. Recheck the directory and its ancestors here;
            // an earlier target must never authorize a later one.
            var expanded = Environment.ExpandEnvironmentVariables(template);
            if (!expanded.Contains('%') && !expanded.Contains('*') && !expanded.Contains('?')
                && PathScope.Normalize(expanded) is { } normalized
                && Path.GetPathRoot(normalized) is { Length: 3 } root && char.IsAsciiLetter(root[0]) && root[1] == ':'
                && expanded.TrimEnd('\\').Equals(normalized.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                && candidate.Equals(normalized.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(normalized) && !PathExpander.IsReparsePoint(normalized)
                && !PathExpander.HasReparsePointAncestor(normalized)) return true;

            if (PathExpander.Expand(template).Any(path =>
                path.TrimEnd('\\').Equals(candidate, StringComparison.OrdinalIgnoreCase))) return true;
        }
        return false;
    }

    // The manual user-temp review inventories files below an approved contents root.
    // Other catalog entries retain the immediate-child policy in Evaluate.
    internal static DeletionDecision EvaluateTemporaryFile(string path, string root, CatalogEntry entry)
    {
        if (!PathScope.IsWithin(path, root) || string.Equals(path, root, StringComparison.OrdinalIgnoreCase) ||
            !IsApprovedTemporaryRoot(root, entry))
            return DeletionDecision.NotInAllowlist;
        if (IsTemporaryLocationProtected(path)) return DeletionDecision.ProtectedLocation;
        if (PathExpander.IsReparsePoint(path) || PathExpander.HasReparsePointAncestor(path))
            return DeletionDecision.ReparsePoint;
        if (!File.Exists(path)) return DeletionDecision.Missing;
        return entry.MinAgeHours > 0 && File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddHours(-entry.MinAgeHours)
            ? DeletionDecision.TooYoung : DeletionDecision.Allowed;
    }

    internal static bool IsApprovedTemporaryRoot(string root, CatalogEntry entry) =>
        entry.Key == "user-temp" && entry.CleanMode == CleanMode.Contents && MatchesRoot(root, entry.Paths);

    internal static bool IsTemporaryLocationProtected(string path) =>
        IsProtected(path) || IsSystemPath(path) || PathScope.IsWithin(path, AppContext.BaseDirectory);

    public static bool IsProtected(string fullPath)
    {
        var normalized = PathScope.Normalize(fullPath);
        if (normalized is null) return true;
        if (Protected.Value.Contains(normalized)) return true;
        if (ProtectedVaultPrefixes.Value.Any(v => PathScope.IsWithin(normalized, v))) return true;
        // A removable drive can appear after the lazy protected-root snapshot.
        var root = Path.GetPathRoot(normalized);
        if (string.IsNullOrEmpty(root)) return true;
        return normalized.Equals(Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase)
            || SystemRootNames.Contains(Path.GetRelativePath(root, normalized));
    }

    /// <summary>Direct user-selected cleanup must never delete an operating
    /// system directory or its children. Catalog-approved cache locations
    /// have a separate exact-match policy in Evaluate.</summary>
    public static bool IsSystemPath(string fullPath)
    {
        var normalized = PathScope.Normalize(fullPath);
        if (normalized is null) return true;
        var root = Path.GetPathRoot(normalized);
        if (string.IsNullOrEmpty(root)) return true;
        var relative = Path.GetRelativePath(root, normalized);
        var first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return SystemRootNames.Contains(first);
    }

    /// Never-delete roots across ALL drives: drive roots, Windows/Program Files/
    /// Recycle.Bin/System Volume Information on every drive, and user profile roots.
    private static HashSet<string> BuildProtected()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] perDriveProtected =
        [
            "Windows", "Program Files", "Program Files (x86)", "ProgramData",
            "$Recycle.Bin", "System Volume Information", "Recovery", "PerfLogs",
            "DEVS", "dev", "Projects", "Repos", "Source", "Users",
        ];
        foreach (var d in DriveInfo.GetDrives())
        {
            var root = d.RootDirectory.FullName.TrimEnd('\\');
            set.Add(root);
            foreach (var sub in perDriveProtected)
                set.Add(root + "\\" + sub);
        }
        Environment.SpecialFolder[] folders =
        [
            Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.Windows, Environment.SpecialFolder.System, Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos,
        ];
        foreach (var f in folders)
        {
            var p = Environment.GetFolderPath(f);
            if (!string.IsNullOrEmpty(p)) set.Add(p.TrimEnd('\\'));
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        set.Add(Path.Combine(home, "Downloads"));
        set.Add(Path.Combine(home, "AppData"));
        set.Add(Path.GetTempPath().TrimEnd('\\'));
        foreach (var envVar in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            var val = Environment.GetEnvironmentVariable(envVar);
            if (!string.IsNullOrWhiteSpace(val)) set.Add(val.TrimEnd('\\'));
        }
        return set;
    }

    /// Sensitive credential, cryptographic key, and password-vault trees: neither
    /// the folder nor any descendant inside it may ever be deleted by Purge.
    private static string[] BuildProtectedVaultPrefixes()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] raw =
        [
            Path.Combine(home, ".ssh"),
            Path.Combine(home, ".gnupg"),
            Path.Combine(home, ".aws"),
            Path.Combine(home, ".kube"),
            Path.Combine(home, ".azure"),
            Path.Combine(roaming, "Microsoft", "Crypto"),
            Path.Combine(roaming, "Microsoft", "Protect"),
            Path.Combine(roaming, "Microsoft", "Credentials"),
            Path.Combine(local, "Microsoft", "Credentials"),
            Path.Combine(local, "Microsoft", "Vault"),
            Path.Combine(local, "1Password"),
            Path.Combine(roaming, "1Password"),
            Path.Combine(roaming, "Bitwarden"),
            Path.Combine(roaming, "KeePass"),
            Path.Combine(local, "Proton", "Proton Pass"),
        ];
        return raw.Select(PathScope.Normalize).Where(p => p is not null).Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string Describe(DeletionDecision decision) => decision switch
    {
        DeletionDecision.Allowed => Loc.T("Autorisé", "Allowed"),
        DeletionDecision.NotInAllowlist => Loc.T("Ignoré par sécurité : hors de la liste autorisée", "Skipped for safety: not in allowlist"),
        DeletionDecision.ProtectedLocation => Loc.T("Ignoré par sécurité : emplacement protégé", "Skipped for safety: protected location"),
        DeletionDecision.ReparsePoint => Loc.T("Ignoré par sécurité : lien ou jonction", "Skipped for safety: symlink or junction"),
        DeletionDecision.Missing => Loc.T("Déjà supprimé", "Already removed"),
        DeletionDecision.TooYoung => Loc.T("Modifié récemment, conservé", "Recently modified, kept"),
        _ => Loc.T("Refusé par sécurité", "Refused for safety"),
    };
}
