namespace PurgeWin.Services;

public enum CleanStage { Preparing, WaitingForApps, Cleaning, Measuring, Recycling, EmptyingBin, Refreshing, CheckingTemporary, Deleting }

public readonly record struct CleanProgressSnapshot(CleanStage Stage, string Title, int Processed, int Total, int CacheTarget = 0);

// One writer (the sequential cleanup) and one reader (the window's display timer).
public sealed class CleanProgress(int total)
{
    private readonly object _gate = new();
    private CleanProgressSnapshot _current = new(CleanStage.Preparing, "", 0, total);
    internal event Action? PhaseChanged;

#if PURGE_UX_TEST
    internal Action<CleanProgressSnapshot>? Observer { get; set; }
    private void Observe() => Observer?.Invoke(Snapshot);
#else
    private void Observe() { }
#endif

    public CleanProgressSnapshot Snapshot
    {
        get { lock (_gate) return _current; }
    }

    public void SetStage(CleanStage stage)
    {
        lock (_gate) _current = _current with { Stage = stage };
        Observe();
        // These short transitions need not wait for the sampled target counter.
        if (stage is CleanStage.EmptyingBin or CleanStage.Refreshing or CleanStage.Deleting) PhaseChanged?.Invoke();
    }

    internal void SetTotal(int total)
    {
        lock (_gate) _current = _current with { Total = total, Stage = CleanStage.Cleaning };
        Observe();
    }

    internal void BeginDeleting(int total, string title)
    {
        lock (_gate) _current = _current with
        {
            Stage = CleanStage.Deleting,
            Total = total,
            Processed = 0,
            CacheTarget = 0,
            Title = title,
        };
        Observe();
        PhaseChanged?.Invoke();
    }

    internal void SetDeletingTitle(string title)
    {
        lock (_gate) _current = _current with { Stage = CleanStage.Deleting, Title = title };
        Observe();
    }

    internal void AdvanceDeleting(int count = 1)
    {
        if (count <= 0) return;
        lock (_gate) _current = _current with { Processed = _current.Processed + count };
        Observe();
    }

    internal void BeginCacheTarget()
    {
        lock (_gate) _current = _current with { Stage = CleanStage.Cleaning, CacheTarget = _current.CacheTarget + 1 };
    }

    // Resuming the iterator settles even an item skipped by 'continue'. An
    // exception exits the iterator without claiming the interrupted item.
    internal IEnumerable<T> Track<T>(IEnumerable<T> items, Func<T, string> title)
    {
        foreach (var item in items)
        {
            lock (_gate) _current = _current with { Stage = CleanStage.Cleaning, Title = title(item), CacheTarget = 0 };
            Observe();
            yield return item;
            lock (_gate) _current = _current with { Processed = _current.Processed + 1 };
            Observe();
        }
    }
}
