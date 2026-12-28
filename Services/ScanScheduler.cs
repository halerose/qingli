namespace PurgeWin.Services;

internal sealed class ScanScheduler : IScanBackend, IAsyncDisposable
{
    private sealed record Work(long Sequence, DriveMedia Drive, long Generation, Action<DirectoryStart> Scan,
        CancellationToken Token)
    {
        public bool Started { get; set; }
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly object gate = new();
    private readonly List<Work> pending = [];
    private readonly List<Work> running = [];
    private readonly Thread[] workers;
    private CancellationTokenSource lifetime = new();
    private readonly HashSet<uint> threadIds = [];
    private readonly Action<uint, bool> applyEco;
    private readonly Action? beforeStart;
    private string? current, requested;
    private TaskCompletionSource? switching;
    private long generation, sequence;
    private bool paused, eco, closed;
    private Task retirement = Task.CompletedTask;
    private Task? shutdown;

    public ScanScheduler(Action? beforeStart = null, Action<uint, bool>? applyEco = null)
    {
        this.beforeStart = beforeStart;
        this.applyEco = applyEco ?? ScanThreadPolicy.SetEco;
        workers = Enumerable.Range(0, 3).Select(i => new Thread(Run)
        {
            IsBackground = true,
            Name = $"Directory scan {i}",
            Priority = ThreadPriority.BelowNormal,
        }).ToArray();
        foreach (var worker in workers) worker.Start();
    }

    internal int PendingCount { get { lock (gate) return pending.Count; } }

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

    // Freeze dispatch while excess old foreground work drains. Publish the new
    // foreground only when at most one running directory would become background.
    public Task SetCurrentVolume(string? volumeId)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            switching?.TrySetCanceled();
            requested = volumeId;
            var change = switching = new(TaskCreationOptions.RunContinuationsAsynchronously);
            FinishSwitch();
            return change.Task;
        }
    }

    private void FinishSwitch()
    {
        // Reservations must all return to the original FIFO before the new priority takes effect.
        if (switching is null || running.Exists(w => !w.Started)
            || running.Count(w => !OnVolume(w, requested)) > 1) return;
        current = requested;
        switching.TrySetResult();
        switching = null;
        Monitor.PulseAll(gate);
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
        lock (gate)
        {
            eco = value;
            foreach (uint id in threadIds) ApplyPolicy(id);
        }
    }

    private void ApplyPolicy(uint id)
    {
        try { applyEco(id, eco); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or PlatformNotSupportedException
            or EntryPointNotFoundException or UnauthorizedAccessException) { }
    }

    public async Task ScanDirectoryAsync(DriveMedia drive, long generation, Action<DirectoryStart> scan,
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
            work = new(++sequence, drive, generation, scan, linked.Token);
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

    private static bool OnVolume(Work work, string? volume) =>
        !string.IsNullOrEmpty(volume) && StringComparer.OrdinalIgnoreCase.Equals(volume, work.Drive.VolumeId);

    private bool Foreground(Work work) => OnVolume(work, current);

    private bool HasCapacity(Work work)
    {
        int count = 0, limit = work.Drive.Limit;
        foreach (var other in running)
        {
            // An unidentified device can alias any known disk.
            if (work.Drive.PhysicalId == "unknown" || other.Drive.PhysicalId == "unknown") return false;
            if (!StringComparer.OrdinalIgnoreCase.Equals(work.Drive.PhysicalId, other.Drive.PhysicalId)) continue;
            count++;
            limit = Math.Min(limit, other.Drive.Limit);
        }
        return count < limit;
    }

    private Work? Take()
    {
        if (paused || switching is not null) return null;
        var next = pending.Find(w => Foreground(w) && HasCapacity(w));
        if (next is null && running.TrueForAll(w => w.Started && Foreground(w)))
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
        uint id = ScanThreadPolicy.GetCurrentThreadId();
        lock (gate)
        {
            threadIds.Add(id);
            if (eco) ApplyPolicy(id);
        }
        try
        {
            while (true)
            {
                Work? work;
                lock (gate)
                {
                    while ((work = Take()) is null)
                    {
                        if (closed) return;
                        Monitor.Wait(gate);
                    }
                }

                beforeStart?.Invoke();
                lock (gate)
                {
                    if (closed || work.Generation != generation || work.Token.IsCancellationRequested)
                    {
                        Complete(work, null);
                        continue;
                    }
                    if (paused || switching is not null)
                    {
                        running.Remove(work);
                        int index = pending.FindIndex(w => w.Sequence > work.Sequence);
                        pending.Insert(index < 0 ? pending.Count : index, work);
                        FinishSwitch();
                        Monitor.PulseAll(gate);
                        continue;
                    }

                    work.Started = true;
                    Monitor.PulseAll(gate);
                    var start = new DirectoryStart(gate, work.Token);
                    Exception? failure = null;
                    try { work.Scan(start); }
                    catch (Exception ex) { failure = ex; }
                    finally
                    {
                        // Enter releases the monitor inside the callback. Restore it for lock's exit.
                        if (start.Entered) Monitor.Enter(gate);
                    }
                    Complete(work, failure);
                }
            }
        }
        finally { lock (gate) threadIds.Remove(id); }
    }

    private void Complete(Work work, Exception? failure)
    {
        running.Remove(work);
        if (closed || generation != work.Generation || work.Token.IsCancellationRequested
            || failure is OperationCanceledException)
            work.Completion.TrySetCanceled();
        else if (failure != null) work.Completion.TrySetException(failure);
        else work.Completion.TrySetResult();
        FinishSwitch();
        Monitor.PulseAll(gate);
    }

    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (shutdown is null)
            {
                closed = true;
                switching?.TrySetCanceled();
                switching = null;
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
