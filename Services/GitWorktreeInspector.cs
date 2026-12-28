using System.Diagnostics;

namespace PurgeWin.Services;

public enum GitWorktreeState { Clean, Dirty, Registered, Unknown }

/// <summary>A missing Git executable, timeout or failed status check is never
/// interpreted as a clean worktree.</summary>
public static class GitWorktreeInspector
{
#if PURGE_CONSOLE_TEST
    internal static Action<CancellationToken>? TestInspectMetadata;
    internal static Func<ProcessStartInfo, string?>? TestRunGit;
#endif
    public static GitWorktreeState Inspect(string directory, CancellationToken token = default)
    {
        using var local = VolumeIoGate.Shared.AcquireRead(VolumeIoGate.Shared.Resolve(directory), token);
        using var localStop = CancellationTokenSource.CreateLinkedTokenSource(token, local.Token);
        try
        {
            var marker = Path.Combine(directory, ".git");
            if (!Directory.Exists(directory) || PathExpander.IsReparsePoint(marker)) return GitWorktreeState.Unknown;
            string metadata = marker;
            if (File.Exists(marker))
            {
                var line = File.ReadLines(marker).FirstOrDefault();
                if (line is null || !line.StartsWith("gitdir: ", StringComparison.Ordinal)) return GitWorktreeState.Unknown;
                metadata = Path.GetFullPath(line[8..].Trim(), directory);
            }
            else if (!Directory.Exists(marker)) return GitWorktreeState.Unknown;
            if (Path.GetPathRoot(metadata) is not { Length: 3 }) return GitWorktreeState.Unknown;
            var volume = VolumeIoGate.Shared.ResolveFresh(metadata);
            if (!volume.HasPhysicalIdentity) return GitWorktreeState.Unknown;
            using var gitRead = VolumeIoGate.Shared.AcquireRead(volume, localStop.Token);
            VolumeReadLease? commonRead = null;
            CancellationTokenSource? stop = null;
            try
            {
                stop = CancellationTokenSource.CreateLinkedTokenSource(localStop.Token, gitRead.Token);
                if (PathExpander.HasReparsePointAncestor(metadata) || PathExpander.IsReparsePoint(metadata)
                    || !Directory.Exists(metadata)) return GitWorktreeState.Unknown;
                var commonDir = metadata;
                var common = Path.Combine(metadata, "commondir");
                if (EntryExists(common))
                {
                    if (PathExpander.IsReparsePoint(common) || PathExpander.HasReparsePointAncestor(common)
                        || !File.Exists(common)) return GitWorktreeState.Unknown;
                    var commonPath = Path.GetFullPath(File.ReadAllText(common).Trim(), metadata);
                    if (Path.GetPathRoot(commonPath) is not { Length: 3 }
                        || PathExpander.HasReparsePointAncestor(commonPath) || PathExpander.IsReparsePoint(commonPath)
                        || !Directory.Exists(commonPath)) return GitWorktreeState.Unknown;
                    var commonVolume = VolumeIoGate.Shared.ResolveFresh(commonPath);
                    if (!commonVolume.HasPhysicalIdentity) return GitWorktreeState.Unknown;
                    if (!string.Equals(commonVolume.Key, volume.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        commonRead = VolumeIoGate.Shared.AcquireRead(commonVolume, stop.Token);
                        var linked = CancellationTokenSource.CreateLinkedTokenSource(
                            localStop.Token, gitRead.Token, commonRead.Token);
                        stop.Dispose();
                        stop = linked;
                        if (PathExpander.HasReparsePointAncestor(commonPath) || PathExpander.IsReparsePoint(commonPath)
                            || !Directory.Exists(commonPath)) return GitWorktreeState.Unknown;
                    }
                    commonDir = commonPath;
                }
#if PURGE_CONSOLE_TEST
                TestInspectMetadata?.Invoke(stop.Token);
#endif
                stop.Token.ThrowIfCancellationRequested();
                if (!MetadataIsLocalOnly(metadata, commonDir)) return GitWorktreeState.Unknown;
                var status = RunGit(directory, stop.Token, "status", "--porcelain=v1", "--untracked-files=all");
                if (status is null) return GitWorktreeState.Unknown;
                if (!string.IsNullOrWhiteSpace(status)) return GitWorktreeState.Dirty;

                // A clean worktree can still be registered and actively used by
                // an editor. Moving it straight to the Recycle Bin would leave
                // Git's linked-worktree metadata broken. Only unregistered
                // leftovers may be considered for direct cleanup.
                var registered = RunGit(directory, stop.Token, "worktree", "list", "--porcelain");
                if (registered is null) return GitWorktreeState.Unknown;
                var paths = registered.Split('\n')
                    .Where(line => line.StartsWith("worktree ", StringComparison.Ordinal))
                    .Select(line => line[9..].TrimEnd('\r').Replace('/', '\\'))
                    .ToList();
                if (paths.Count == 0) return GitWorktreeState.Unknown;
                var current = Path.GetFullPath(directory).TrimEnd('\\');
                return paths.Any(p => string.Equals(p.TrimEnd('\\'), current, StringComparison.OrdinalIgnoreCase))
                    ? GitWorktreeState.Registered : GitWorktreeState.Clean;
            }
            finally
            {
                stop?.Dispose();
                commonRead?.Dispose();
            }
        }
        catch (OperationCanceledException) when (!localStop.IsCancellationRequested)
        {
            // A separate metadata drive was preempted. Never classify this worktree as clean.
            return GitWorktreeState.Unknown;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or ArgumentException)
        {
            return GitWorktreeState.Unknown;
        }
    }

    private static bool MetadataIsLocalOnly(string gitDir, string commonDir)
    {
        var configs = new[]
        {
            Path.Combine(gitDir, "config"),
            Path.Combine(commonDir, "config"),
            Path.Combine(gitDir, "config.worktree"),
        };
        foreach (var config in configs.Distinct(StringComparer.OrdinalIgnoreCase))
            if (!ConfigIsLocalOnly(config)) return false;
        return AlternatesIsLocalOnly(Path.Combine(commonDir, "objects", "info", "alternates"));
    }

    private static bool EntryExists(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (Exception) { return true; }
    }

    private static bool ConfigIsLocalOnly(string path)
    {
        if (!EntryExists(path)) return true;
        if (PathExpander.HasReparsePointAncestor(path) || PathExpander.IsReparsePoint(path)) return false;
        if (!File.Exists(path)) return false;
        string content;
        try { content = File.ReadAllText(path); }
        catch (Exception) { return false; }
        return ConfigContentIsLocalOnly(content);
    }

    internal static bool ConfigContentIsLocalOnly(string content)
    {
        var section = "";
        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line[0] == '[')
            {
                int close = line.IndexOf(']');
                if (close < 0) return false;
                var header = line[1..close].Trim();
                int separator = header.IndexOfAny([' ', '\t', '"']);
                var name = separator < 0 ? header : header[..separator];
                if (name.Equals("include", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("includeIf", StringComparison.OrdinalIgnoreCase))
                    return false;
                section = name.ToLowerInvariant();
                continue;
            }
            int equals = line.IndexOf('=');
            if (equals < 0) continue;
            var key = line[..equals].Trim().ToLowerInvariant();
            var value = line[(equals + 1)..].Trim();
            if (section == "core"
                && key is "worktree" or "excludesfile" or "attributesfile" or "hookspath"
                && value.Length > 0 && value[0] is not ('#' or ';'))
                return false;
        }
        return true;
    }

    private static bool AlternatesIsLocalOnly(string path)
    {
        if (!EntryExists(path)) return true;
        if (PathExpander.HasReparsePointAncestor(path) || PathExpander.IsReparsePoint(path)) return false;
        if (!File.Exists(path)) return false;
        string[] lines;
        try { lines = File.ReadAllLines(path); }
        catch (Exception) { return false; }
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            // Any effective object directory can point outside the leased volume.
            return false;
        }
        return true;
    }

    private static string? RunGit(string directory, CancellationToken token, params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo("git")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = "NUL";
            foreach (var key in start.Environment.Keys.Where(key =>
                         key is "GIT_DIR" or "GIT_WORK_TREE" or "GIT_COMMON_DIR" or "GIT_OBJECT_DIRECTORY"
                             or "GIT_ALTERNATE_OBJECT_DIRECTORIES" or "GIT_INDEX_FILE"
                             or "GIT_CONFIG_COUNT" or "GIT_CONFIG_PARAMETERS"
                             or "GIT_CONFIG_SYSTEM" || key.StartsWith("GIT_CONFIG_KEY_", StringComparison.OrdinalIgnoreCase)
                             || key.StartsWith("GIT_CONFIG_VALUE_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.ArgumentList.Add("-C");
            start.ArgumentList.Add(directory);
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("core.fsmonitor=false");
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("core.excludesFile=");
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("core.attributesFile=");
            foreach (var arg in args) start.ArgumentList.Add(arg);
#if PURGE_CONSOLE_TEST
            if (TestRunGit is { } testRun) return testRun(start);
#endif

            using var process = Process.Start(start);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try { process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                try { process.WaitForExit(5000); } catch { }
                token.ThrowIfCancellationRequested();
                return null;
            }
            if (process.ExitCode != 0) return null;
            _ = errors.GetAwaiter().GetResult();
            return output.GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
