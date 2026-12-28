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
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(localStop.Token, gitRead.Token);
            if (PathExpander.HasReparsePointAncestor(metadata) || PathExpander.IsReparsePoint(metadata)
                || !Directory.Exists(metadata)) return GitWorktreeState.Unknown;
            var common = Path.Combine(metadata, "commondir");
            if (File.Exists(common))
            {
                if (PathExpander.IsReparsePoint(common)) return GitWorktreeState.Unknown;
                var commonPath = Path.GetFullPath(File.ReadAllText(common).Trim(), metadata);
                if (Path.GetPathRoot(commonPath) is not { Length: 3 }
                    || !StringComparer.OrdinalIgnoreCase.Equals(VolumeIoGate.Shared.ResolveFresh(commonPath).Key, volume.Key)
                    || PathExpander.HasReparsePointAncestor(commonPath) || PathExpander.IsReparsePoint(commonPath))
                    return GitWorktreeState.Unknown;
            }
#if PURGE_CONSOLE_TEST
            TestInspectMetadata?.Invoke(stop.Token);
#endif
            stop.Token.ThrowIfCancellationRequested();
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
            start.ArgumentList.Add("-C");
            start.ArgumentList.Add(directory);
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("core.fsmonitor=false");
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
