namespace PurgeWin.Services;

internal interface ITreeRead
{
    bool Complete { get; }
}

// A read is complete only after natural exhaustion, never on error, cancellation or early disposal.
internal sealed class TreeRead<T>(Func<IEnumerable<T>> open, CancellationToken token) : IEnumerable<T>, ITreeRead
{
    private int started;
    private volatile bool complete;
    public bool Complete => complete;

    internal IReadOnlyList<T> Committed()
    {
        var items = this.ToList();
        token.ThrowIfCancellationRequested();
        return Complete ? items : [];
    }

    public IEnumerator<T> GetEnumerator()
    {
        if (Interlocked.Exchange(ref started, 1) != 0)
            throw new InvalidOperationException("A tree read can only be consumed once.");
        bool failed = false;
        foreach (var item in PathExpander.Stream(open, token, _ => failed = true))
            yield return item;
        complete = !failed;
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

internal static class TreeCandidates
{
    // Keep only candidates, never publish descendants or mutate deduplication state before EOF.
    internal static IEnumerable<FileSystemInfo> Committed(this TreeRead<FileSystemInfo> read,
        long minimumBytes, ISet<string> excluded, ISet<string> skippedDirs, CancellationToken token,
        Func<FileInfo, long>? readLength = null)
    {
        var candidates = new List<FileSystemInfo>();
        foreach (var entry in read)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (excluded.Contains(entry.FullName)) continue;
                var reparse = PathExpander.ClassifyReparseLink(entry);
                if (reparse == ReparseLinkKind.QueryFailed)
                {
                    token.ThrowIfCancellationRequested();
                    return [];
                }
                if (reparse == ReparseLinkKind.Link) continue;
                if (entry is DirectoryInfo dir && !dir.Name.StartsWith('.') && !skippedDirs.Contains(dir.Name)
                    || entry is FileInfo file && (readLength?.Invoke(file) ?? file.Length) >= minimumBytes)
                    candidates.Add(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Early disposal leaves Complete false, including when the last candidate failed.
                token.ThrowIfCancellationRequested();
                return [];
            }
        }
        token.ThrowIfCancellationRequested();
        return read.Complete ? candidates : [];
    }
}

internal interface ITreeSource
{
    TreeRead<FileSystemInfo> Entries(string directory, EnumerationOptions options, CancellationToken token);
    TreeRead<string> Directories(string directory, string pattern, CancellationToken token);
}
