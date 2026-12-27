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

internal interface ITreeSource
{
    TreeRead<FileSystemInfo> Entries(string directory, EnumerationOptions options, CancellationToken token);
    TreeRead<string> Directories(string directory, string pattern, CancellationToken token);
}
