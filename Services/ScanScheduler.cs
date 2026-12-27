namespace PurgeWin.Services;

internal sealed class ScanScheduler : IScanBackend, IAsyncDisposable
{
    private sealed record Work(DriveMedia Drive, long Generation, Action<CancellationToken> Scan,
        CancellationToken Token)
    {
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly object gate = new();
    private readonly List<Work> pending = [];
    private readonly List<Work> running = [];
    private readonly Thread[] workers;
    private CancellationTokenSource lifetime = new();
    private string? current;
    private long generation;
    private bool paused, eco, closed;
    private Task retirement = Task.CompletedTask;
    private Task? shutdown;

    public ScanScheduler()
    {
        workers = Enumerable.Range(0, 3).Select(i => new Thread(Run)
        {
            IsBackground = true,
            Name = $"Directory scan {i}",
            Priority = ThreadPriority.BelowNormal,
        }).ToArray();
        foreach (var worker in workers) worker.Start();
    }

    public long BeginGeneration()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            generation++;
            Retire();
            lifetime = new();
            return generation;
        }
    }

    private void Retire()
    {
        foreach (var work in pending) work.Completion.TrySetCanceled();
        pending.Clear();
        var cancellation = CancelAndDisposeAsync(lifetime);
        retirement = retirement.IsCompletedSuccessfully ? cancellation : Task.WhenAll(retirement, cancellation);
    }

    private static async Task CancelAndDisposeAsync(CancellationTokenSource source)
    {
        try { await source.CancelAsync().ConfigureAwait(false); }
        finally { source.Dispose(); }
    }

    public void SetCurrentVolume(string? volumeId)
    {
        lock (gate)
        {
            current = volumeId;
            Monitor.PulseAll(gate);
        }
    }

    public void SetPaused(bool value)
    {
        lock (gate)
        {
            paused = value;
            Monitor.PulseAll(gate);
        }
    }

    public void SetHiddenOrIdle(bool value)
    {
        lock (gate) eco = value;
    }

    public async Task ScanDirectoryAsync(DriveMedia drive, long generation, Action<CancellationToken> scan,
        CancellationToken token = default)
    {
        Work work;
        CancellationTokenSource linked;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            token.ThrowIfCancellationRequested();
            if (generation != this.generation) throw new OperationCanceledException();
            linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            work = new(drive, generation, scan, linked.Token);
            pending.Add(work);
            Monitor.PulseAll(gate);
        }
        using (linked)
        using (work.Token.Register(() => CancelPending(work)))
            await work.Completion.Task.ConfigureAwait(false);
    }

    private void CancelPending(Work work)
    {
        lock (gate)
        {
            if (pending.Remove(work))
            {
                work.Completion.TrySetCanceled(work.Token);
                Monitor.PulseAll(gate);
            }
        }
    }

    private bool Foreground(Work work) =>
        !string.IsNullOrEmpty(current) && StringComparer.OrdinalIgnoreCase.Equals(current, work.Drive.VolumeId);

    private bool HasCapacity(Work work)
    {
        int count = 0, limit = work.Drive.Limit;
        foreach (var other in running)
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(work.Drive.PhysicalId, other.Drive.PhysicalId)) continue;
            count++;
            limit = Math.Min(limit, other.Drive.Limit);
        }
        return count < limit;
    }

    // Reclassify even in-flight work on a volume change. Never preempt a directory mid-read.
    private Work? Take()
    {
        if (paused) return null;
        var next = pending.Find(w => Foreground(w) && HasCapacity(w));
        if (next is null && running.TrueForAll(Foreground))
        {
            var first = pending.Find(w => !Foreground(w));
            if (first is not null && HasCapacity(first)) next = first;
        }
        if (next is null) return null;
        pending.Remove(next);
        running.Add(next);
        return next;
    }

    private void Run()
    {
        bool appliedEco = false;
        while (true)
        {
            Work? work;
            lock (gate)
            {
                while (true)
                {
                    if (closed) return;
                    work = Take();
                    if (work is null)
                    {
                        Monitor.Wait(gate);
                        continue;
                    }
                    if (work.Generation == generation && !work.Token.IsCancellationRequested) break;
                    running.Remove(work);
                    work.Completion.TrySetCanceled();
                }
                if (appliedEco != eco)
                {
                    ScanThreadPolicy.SetEco(eco);
                    appliedEco = eco;
                }
            }

            Exception? failure = null;
            try
            {
                work.Token.ThrowIfCancellationRequested();
                work.Scan(work.Token);
            }
            catch (Exception ex) { failure = ex; }
            lock (gate)
            {
                running.Remove(work);
                if (closed || generation != work.Generation || work.Token.IsCancellationRequested
                    || failure is OperationCanceledException)
                    work.Completion.TrySetCanceled();
                else if (failure != null) work.Completion.TrySetException(failure);
                else work.Completion.TrySetResult();
                Monitor.PulseAll(gate);
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (shutdown is null)
            {
                closed = true;
                Retire();
                Monitor.PulseAll(gate);
                shutdown = Task.Run(async () =>
                {
                    foreach (var worker in workers) worker.Join();
                    await retirement.ConfigureAwait(false);
                });
            }
            return new(shutdown);
        }
    }
}
