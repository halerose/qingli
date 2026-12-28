namespace PurgeWin.Services;

/// Port of FolderSizing: logical bytes and newest change under a folder,
/// skipping reparse points so a junction can never inflate or redirect a size.
public static class FolderSizing
{
    // Legacy callers (DevScanner, UninstallScanner) expect a best-effort visible-file estimate.
    private static readonly EnumerationOptions VisibleOptions = new() { IgnoreInaccessible = true };
    private static readonly EnumerationOptions StrictOptions = new()
    {
        IgnoreInaccessible = false,
        AttributesToSkip = FileAttributes.None,
    };

    public static (long Bytes, DateTime LastModified) Measure(string path, CancellationToken token = default) =>
        MeasureCore(path, token, VisibleOptions, null, null);

    // Cleanup and AI model callers must discard the entire estimate on any read failure.
    internal static (long Bytes, DateTime LastModified) Measure(string path, CancellationToken token, Action incomplete,
        Func<DirectoryInfo, IEnumerable<FileSystemInfo>>? open = null) =>
        MeasureCore(path, token, StrictOptions, incomplete, open);

    private static (long Bytes, DateTime LastModified) MeasureCore(string path, CancellationToken token,
        EnumerationOptions options, Action? incomplete,
        Func<DirectoryInfo, IEnumerable<FileSystemInfo>>? open)
    {
        token.ThrowIfCancellationRequested();
        bool failed = false;
        long total = 0;
        var newest = DateTime.MinValue;
        try
        {
            var root = new DirectoryInfo(path);
            if (!root.Exists) throw new DirectoryNotFoundException(path);
            newest = root.LastWriteTime;
            var stack = new Stack<DirectoryInfo>();
            stack.Push(root);
            while (!failed && stack.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var current = stack.Pop();
                foreach (var entry in PathExpander.Stream(() => open is null
                             ? current.EnumerateFileSystemInfos("*", options) : open(current),
                             token, _ => failed = incomplete is not null))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var reparse = PathExpander.ClassifyReparseLink(entry);
                        if (reparse == ReparseLinkKind.QueryFailed)
                        {
                            token.ThrowIfCancellationRequested();
                            if (incomplete is null) continue;
                            failed = true;
                            break;
                        }
                        if (reparse == ReparseLinkKind.Link) continue;
                        if (entry is FileInfo file)
                        {
                            total += file.Length;
                            if (file.LastWriteTime > newest) newest = file.LastWriteTime;
                        }
                        else if (entry is DirectoryInfo sub) stack.Push(sub);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch
                    {
                        if (incomplete is null) continue;
                        failed = true;
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { failed = true; }
        token.ThrowIfCancellationRequested();
        if (!failed || incomplete is null) return (total, newest);
        incomplete();
        return (0, DateTime.MinValue);
    }

    public static long MeasureEntry(FileSystemInfo info, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (info is FileInfo f) return f.Length;
        return Measure(info.FullName, token).Bytes;
    }

    /// Children of a "contents" location older than the entry's minimum age.
    public static IEnumerable<FileSystemInfo> AgedChildren(string root, int minAgeHours, Action<string, Exception>? onError = null) =>
        AgedChildren(root, minAgeHours, onError, default);

    public static IEnumerable<FileSystemInfo> AgedChildren(string root, int minAgeHours,
        Action<string, Exception>? onError, CancellationToken token) =>
        PlanChildren(root, minAgeHours, onError, () => Enumerate(root, onError is null), token);

    private static IEnumerable<FileSystemInfo> Enumerate(string root, bool ignoreInaccessible) =>
        new DirectoryInfo(root).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = ignoreInaccessible });

    internal static IEnumerable<FileSystemInfo> PlanChildren(string root, int minAgeHours,
        Action<string, Exception>? onError, Func<IEnumerable<FileSystemInfo>> open, CancellationToken token = default)
    {
        // Deletion can mutate the very directory being enumerated. Expose no prefix on read failure.
        var plan = new List<FileSystemInfo>();
        bool failed = false;
        foreach (var child in StreamAgedChildren(root, minAgeHours, token, onError, () => failed = true, open))
            plan.Add(child);
        token.ThrowIfCancellationRequested();
        if (failed) yield break;
        foreach (var child in plan)
        {
            token.ThrowIfCancellationRequested();
            yield return child;
        }
    }

    internal static IEnumerable<FileSystemInfo> StreamAgedChildren(string root, int minAgeHours,
        CancellationToken token, Action<string, Exception>? onError = null, Action? incomplete = null,
        Func<IEnumerable<FileSystemInfo>>? open = null)
    {
        var cutoff = DateTime.Now.AddHours(-minAgeHours);
        var children = PathExpander.Stream(open ?? (() => Enumerate(root, false)), token, ex =>
        {
            incomplete?.Invoke();
            if (ex is not DirectoryNotFoundException) onError?.Invoke(root, ex);
        });
        foreach (var child in children)
        {
            token.ThrowIfCancellationRequested();
            var reparse = PathExpander.ClassifyReparseLink(child);
            if (reparse == ReparseLinkKind.QueryFailed)
            {
                token.ThrowIfCancellationRequested();
                incomplete?.Invoke();
                onError?.Invoke(child.FullName, new IOException("Could not query reparse point metadata."));
                yield break;
            }
            if (reparse == ReparseLinkKind.Link) continue;
            DateTime modified;
            try
            {
                modified = child.LastWriteTime;
            }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                incomplete?.Invoke();
                onError?.Invoke(child.FullName, ex);
                continue;
            }
            if (minAgeHours <= 0 || modified < cutoff) yield return child;
        }
    }
}
