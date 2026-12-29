using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

/// Purge for Windows:
/// with multi-drive support (scans C:\, D:\, E:\, etc. when selected).
public static class DevScanner
{
    public static async Task<List<DevItem>> ScanAsync(
        Action<DevItem>? onItem, ISet<string> excluded, int staleDays,
        IReadOnlyList<string> customRoots, IReadOnlyList<string> activeDrives, CancellationToken token,
        bool globalCachesOnly = false)
    {
        var list = new List<DevItem>();
        var scope = new PathScope(activeDrives, excluded);
        bool OnActiveDrive(string p) => scope.CanDelete(p);
        void Emit(DevItem item)
        {
            if (!item.Paths.All(OnActiveDrive)) return;
            lock (list) list.Add(item);
            onItem?.Invoke(item);
        }
        await Task.Run(() =>
        {
            using var reads = VolumeIoGate.Shared.AcquireReads(scope.Roots, token);
            ScanGlobalCaches(Emit, excluded, reads.Token, scope);
        }, token);
        if (!globalCachesOnly)
            await ScanDeepCoreAsync(Emit, excluded, staleDays, customRoots, activeDrives, token, scope);
        return list.OrderByDescending(i => i.Bytes).ToList();
    }

    public static async Task<List<DevItem>> ScanDeepAsync(
        Action<DevItem>? onItem, ISet<string> excluded, int staleDays,
        IReadOnlyList<string> customRoots, IReadOnlyList<string> activeDrives, CancellationToken token)
    {
        var list = new List<DevItem>();
        var scope = new PathScope(activeDrives, excluded);
        bool OnActiveDrive(string p) => scope.CanDelete(p);
        void Emit(DevItem item)
        {
            if (!item.Paths.All(OnActiveDrive)) return;
            lock (list) list.Add(item);
            onItem?.Invoke(item);
        }
        await ScanDeepCoreAsync(Emit, excluded, staleDays, customRoots, activeDrives, token, scope);
        return list.OrderByDescending(i => i.Bytes).ToList();
    }

    private static async Task ScanDeepCoreAsync(
        Action<DevItem> emit, ISet<string> excluded, int staleDays,
        IReadOnlyList<string> customRoots, IReadOnlyList<string> activeDrives, CancellationToken token, PathScope scope)
    {
        var tasks = new[]
        {
            Task.Run(() =>
            {
                using var reads = VolumeIoGate.Shared.AcquireReads(scope.Roots, token);
                ScanAndroidAvds(emit, excluded, reads.Token, scope);
            }, token),
            Task.Run(() =>
            {
                using var reads = VolumeIoGate.Shared.AcquireReads(scope.Roots, token);
                ScanProjects(emit, excluded, staleDays, customRoots, activeDrives, reads.Token, scope);
            }, token),
            Task.Run(() =>
            {
                using var reads = VolumeIoGate.Shared.AcquireReads(scope.Roots, token);
                ScanOrphanWorktrees(emit, excluded, reads.Token, scope);
            }, token),
        };
        await Task.WhenAll(tasks);
    }

    private static void ScanGlobalCaches(Action<DevItem> emit, ISet<string> excluded, CancellationToken token, PathScope scope)
    {
        foreach (var spec in DevCatalogRules.GlobalCaches)
        {
            token.ThrowIfCancellationRequested();
            var paths = spec.Paths.SelectMany(template => PathExpander.ExpandInScope(template, scope))
                .Where(p => scope.CanDelete(p) && !excluded.Contains(p) && !DeletionSafetyPolicy.IsProtected(p))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (paths.Count == 0) continue;
            long bytes = 0;
            var cleanupTargets = new List<CleanupTargetSize>();
            var newest = DateTime.MinValue;
            foreach (var p in paths)
            {
                var (b, m) = FolderSizing.Measure(p, token);
                bytes += b;
                cleanupTargets.Add(new(p, b));
                if (m > newest) newest = m;
            }
            if (bytes < 64 * 1024) continue;
            emit(new DevItem
            {
                Id = spec.Id, Title = spec.TitleFr, TitleEn = spec.TitleEn, Subtitle = paths[0],
                Explanation = spec.ExplainFr, ExplanationEn = spec.ExplainEn,
                Paths = paths, Bytes = bytes, LastModified = newest, CleanupTargets = cleanupTargets, Level = spec.Level,
                Section = DevSectionKind.GlobalCache, Group = DevGroupInfo.ForGlobal(spec.Id), Icon = spec.Icon,
            });
        }
    }

    private static void ScanAndroidAvds(Action<DevItem> emit, ISet<string> excluded, CancellationToken token, PathScope scope)
    {
        var avdRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify), ".android", "avd");
        if (!scope.Allows(avdRoot) || PathExpander.HasReparsePointAncestor(avdRoot) || !Directory.Exists(avdRoot) || PathExpander.IsReparsePoint(avdRoot)) return;
        foreach (var dir in Directory.EnumerateDirectories(avdRoot, "*.avd"))
        {
            token.ThrowIfCancellationRequested();
            if (!scope.CanDelete(dir) || PathExpander.IsReparsePoint(dir) || File.Exists(Path.Combine(dir, "hardware-qemu.ini.lock"))) continue;
            var (bytes, mod) = FolderSizing.Measure(dir, token);
            if (bytes < 1024 * 1024) continue;
            var name = Path.GetFileNameWithoutExtension(dir).Replace('_', ' ');
            var ini = Path.Combine(avdRoot, Path.GetFileNameWithoutExtension(dir) + ".ini");
            var paths = File.Exists(ini) ? new List<string> { dir, ini } : new List<string> { dir };
            emit(new DevItem
            {
                Id = $"avd:{name}", Title = $"AVD : {name}", Subtitle = dir,
                Explanation = "Image système et données de l'émulateur Android. À vérifier avant suppression.",
                ExplanationEn = "Android Emulator system image and userdata. Check before removing.",
                Paths = paths, Bytes = bytes, LastModified = mod, Level = SafetyLevel.Medium,
                Section = DevSectionKind.AndroidAvd, Group = DevGroup.AndroidEmulator, Icon = "android",
            });
        }
    }

    private static void ScanProjects(
        Action<DevItem> emit, ISet<string> excluded, int staleDays,
        IReadOnlyList<string> extraRoots, IReadOnlyList<string> activeDrives, CancellationToken token, PathScope scope)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(home, "source"), Path.Combine(home, "repos"), Path.Combine(home, "projects"),
            Path.Combine(home, "Documents", "GitHub"),
        };
        string[] devRootNames = ["DEVS", "dev", "devs", "Projects", "Repos", "Source", "GitHub", "Workspace", "Code"];
        foreach (var drive in activeDrives)
        {
            foreach (var name in devRootNames)
            {
                var candidate = Path.Combine(drive, name);
                roots.Add(candidate);
            }
        }
        foreach (var r in extraRoots) roots.Add(r);

        var cutoff = staleDays <= 0 ? DateTime.MaxValue : DateTime.Now.AddDays(-staleDays);
        var currentDir = AppContext.BaseDirectory.TrimEnd('\\');

        foreach (var root in roots.Where(r => scope.Allows(r) && !PathExpander.HasReparsePointAncestor(r) && Directory.Exists(r) && !PathExpander.IsReparsePoint(r)))
        {
            WalkProjectDirs(root, 0, 3, projectDir =>
            {
                token.ThrowIfCancellationRequested();
                if (!scope.Allows(projectDir) || PathScope.IsWithin(currentDir, projectDir)) return;
                foreach (var rule in DevCatalogRules.ProjectArtifacts)
                {
                    var artifactPath = Path.Combine(projectDir, rule.Folder);
                    if (!Directory.Exists(artifactPath) || !scope.CanDelete(artifactPath) || PathExpander.IsReparsePoint(artifactPath))
                        continue;
                    if (!rule.RootMarkers.Any(m => File.Exists(Path.Combine(projectDir, m))))
                        continue;
                    var (bytes, mod) = FolderSizing.Measure(artifactPath, token);
                    if (bytes < 512 * 1024 || (staleDays > 0 && mod > cutoff)) continue;
                    var projName = Path.GetFileName(projectDir);
                    emit(new DevItem
                    {
                        Id = $"proj:{artifactPath}",
                        Title = $"{projName} — {rule.Folder}",
                        Subtitle = $"{rule.ProjectType} · {projectDir}",
                        Explanation = $"Artefact de build ({rule.Folder}). Reconstructible via : {rule.Reinstall}",
                        ExplanationEn = $"Build artifact ({rule.Folder}). Rebuild with: {rule.Reinstall}",
                        Paths = [artifactPath], Bytes = bytes, LastModified = mod, Level = rule.Level,
                        Section = DevSectionKind.ProjectArtifact, Group = DevGroupInfo.ForProject(rule.Folder), Icon = rule.Icon,
                        ProjectRoot = projectDir, ReinstallHint = rule.Reinstall,
                    });
                }
            });
        }
    }

    private static void WalkProjectDirs(string dir, int depth, int maxDepth, Action<string> visit)
    {
        if (depth > maxDepth) return;
        visit(dir);
        if (depth == maxDepth) return;
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith('.') || name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("target", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("bin", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("obj", StringComparison.OrdinalIgnoreCase)
                    || PathExpander.IsReparsePoint(sub)) continue;
                WalkProjectDirs(sub, depth + 1, maxDepth, visit);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
    }

    private static void ScanOrphanWorktrees(Action<DevItem> emit, ISet<string> excluded, CancellationToken token, PathScope scope)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
        string[] roots = [Path.Combine(home, ".cursor", "worktrees"), Path.Combine(home, ".codex", "worktrees"),
            Path.Combine(home, ".claude", "worktrees")];
        foreach (var root in roots.Where(r => scope.Allows(r) && !PathExpander.HasReparsePointAncestor(r) && Directory.Exists(r) && !PathExpander.IsReparsePoint(r)))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    token.ThrowIfCancellationRequested();
                    if (!scope.CanDelete(dir) || PathExpander.IsReparsePoint(dir)) continue;
                    var gitState = GitWorktreeInspector.Inspect(dir, token);
                    var (bytes, mod) = FolderSizing.Measure(dir, token);
                    if (bytes < 512 * 1024) continue;
                    emit(new DevItem
                    {
                        Id = $"wt:{dir}", Title = $"Worktree : {Path.GetFileName(dir)}", Subtitle = dir,
                        Explanation = "Worktree Git potentiellement actif. Les modifications non enregistrées ou non vérifiables sont protégées.",
                        ExplanationEn = "Potentially active Git worktree. Uncommitted or unverifiable changes are protected.",
                        Paths = [dir], Bytes = bytes, LastModified = mod, Level = SafetyLevel.Medium,
                        Section = DevSectionKind.OrphanWorktree, Group = DevGroup.AiWorkspace, Icon = "git",
                        GitState = gitState,
                    });
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
    }
}
