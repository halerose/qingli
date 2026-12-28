using System.Globalization;

namespace PurgeWin.Services;

public readonly record struct VolumeIdentity(string Key, string VolumeGuid, uint SerialNumber, string RootPath)
{
    public bool HasPhysicalIdentity => SerialNumber != 0 && !string.IsNullOrWhiteSpace(VolumeGuid);

    public static VolumeIdentity FromPhysical(string volumeGuid, uint serialNumber, string rootPath)
    {
        var normalizedGuid = VolumeSpaceSampler.NormalizeVolumeGuid(volumeGuid);
        if (string.IsNullOrWhiteSpace(normalizedGuid)) normalizedGuid = (volumeGuid ?? "").Trim();
        normalizedGuid = normalizedGuid.ToUpperInvariant();
        var root = VolumeSpaceSampler.NormalizeMountPoint(rootPath) ?? VolumeSpaceSampler.NormalizeRoot(rootPath) ?? (rootPath ?? "").Trim();
        var key = $"vol|{normalizedGuid}|{serialNumber.ToString(CultureInfo.InvariantCulture)}";
        return new(key, (volumeGuid ?? "").Trim(), serialNumber, root);
    }

    public static VolumeIdentity FromRoot(string rootPath)
    {
        var root = (rootPath ?? "").Trim();
        var normalized = VolumeSpaceSampler.NormalizeMountPoint(root) ?? VolumeSpaceSampler.NormalizeRoot(root) ?? root;
        if (normalized.Length == 0) normalized = "?";
        return new($"root|{normalized.ToUpperInvariant()}", "", 0, normalized);
    }
}

public sealed class VolumeReadLease : IDisposable
{
    private readonly VolumeIoGate.VolumeState? _state;
    private int _disposed;

    internal VolumeReadLease(VolumeIoGate gate, VolumeIdentity volume, CancellationToken token, VolumeIoGate.VolumeState? state)
    {
        Gate = gate;
        Volume = volume;
        Token = token;
        _state = state;
    }

    internal VolumeIoGate Gate { get; }
    public VolumeIdentity Volume { get; }
    public CancellationToken Token { get; }
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_state is not null) Gate.ReleaseRead(Volume.Key, _state);
    }
}

public sealed class VolumeWriteLease : IDisposable
{
    private readonly VolumeIoGate _gate;
    private int _disposed;

    internal VolumeWriteLease(VolumeIoGate gate, IReadOnlyList<VolumeIdentity> volumes)
    {
        _gate = gate;
        Volumes = volumes;
        VolumeKeys = volumes.Select(volume => volume.Key).ToArray();
    }

    public IReadOnlyList<VolumeIdentity> Volumes { get; }
    public IReadOnlyList<string> VolumeKeys { get; }
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public Task WaitForReadsDrainedAsync(CancellationToken token = default) =>
        IsDisposed ? Task.CompletedTask : _gate.WaitForReadsDrainedAsync(this, token);

    public IDisposable EnterOwnership() => _gate.EnterOwnership(this);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _gate.ReleaseWrite(this);
    }
}

public sealed class VolumeReadSet : IDisposable
{
    private readonly IReadOnlyList<VolumeReadLease> _leases;
    private readonly CancellationTokenSource? _linked;
    private int _disposed;

    internal VolumeReadSet(IReadOnlyList<VolumeReadLease> leases, CancellationTokenSource? linked, CancellationToken token)
    {
        _leases = leases;
        _linked = linked;
        Token = token;
    }

    public CancellationToken Token { get; }
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _linked?.Dispose(); } catch { }
        foreach (var lease in _leases) lease.Dispose();
    }
}

/// <summary>
/// Serializes same-volume file reads and writes. Reads take a per-volume lease
/// whose token is cancelled when a containing write reserves the volume; a
/// write reserves every target volume at once in canonical key order, blocks
/// new reads only on those volumes and waits asynchronously for their active
/// reads to drain. Unrelated volumes continue reading and writing normally.
/// </summary>
public sealed class VolumeIoGate
{
    public static VolumeIoGate Shared { get; } = new();

    private readonly AsyncLocal<VolumeWriteLease[]?> _writeOwnership = new();

    private readonly object _sync = new();
    private readonly Dictionary<string, VolumeState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, VolumeIdentity> _rootCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _shutdown;
    private long _preemptions;
    private long _reservations;
    private TaskCompletionSource<bool> _changeSignal = CreateSignal();

    internal sealed class VolumeState
    {
        public VolumeState()
        {
            ReadersGate.SetResult(true);
        }

        public int ActiveReads;
        public VolumeWriteLease? Writer;
        public bool WriteReserved;
        public CancellationTokenSource PreemptSource = new();
        public readonly List<CancellationTokenSource> RetiredPreempt = [];
        public readonly ManualResetEventSlim ReadersAllowed = new(true);
        public TaskCompletionSource<bool> ReadersGate = CreateSignal();
        public TaskCompletionSource<bool>? DrainSignal;
    }

    private static TaskCompletionSource<bool> CreateSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public VolumeIdentity Resolve(string path) => ResolveCore(path, fresh: false);

    public VolumeIdentity ResolveFresh(string path) => ResolveCore(path, fresh: true);

    public void InvalidateVolumeCache()
    {
        lock (_sync) _rootCache.Clear();
    }

    public IReadOnlyList<VolumeIdentity> ResolveMany(IEnumerable<string> paths) =>
        paths.Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Resolve)
            .GroupBy(volume => volume.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(volume => volume.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private VolumeIdentity ResolveCore(string path, bool fresh)
    {
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
        if (TestVolumeResolver is { } resolver)
        {
            var mapped = resolver(path);
            if (mapped is VolumeIdentity mappedIdentity && !string.IsNullOrWhiteSpace(mappedIdentity.Key)) return mappedIdentity;
        }
#endif
        var normalizedPath = NormalizePathForVolume(path);
        string? mount = null;
        if (normalizedPath is not null)
        {
            var pathRoot = Path.GetPathRoot(normalizedPath);
            // A directory mounted under C:\ may actually belong to a different volume.
            mount = VolumeSpaceSampler.NormalizeMountPoint(VolumeSpaceSampler.ResolveMountPointPath(normalizedPath))
                ?? VolumeSpaceSampler.NormalizeRoot(pathRoot ?? "");
        }
        if (string.IsNullOrWhiteSpace(mount))
            return VolumeIdentity.FromRoot("unsupported:" + (path ?? "").Trim());
        if (!fresh)
        {
            lock (_sync)
                if (_rootCache.TryGetValue(mount, out var cached)) return cached;
        }
        VolumeIdentity identity;
        try
        {
            var probe = VolumeSpaceSampler.DefaultProbe(mount);
            identity = probe.SerialNumber != 0 && !string.IsNullOrWhiteSpace(probe.VolumeGuid)
                ? VolumeIdentity.FromPhysical(probe.VolumeGuid, probe.SerialNumber, mount)
                : VolumeIdentity.FromRoot(mount);
        }
        catch
        {
            identity = VolumeIdentity.FromRoot(mount);
        }
        lock (_sync) _rootCache[mount] = identity;
        return identity;
    }

    private static string? NormalizePathForVolume(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var value = path.Trim();
            if (value.StartsWith(@"\\?\", StringComparison.Ordinal) || value.StartsWith(@"\??\", StringComparison.Ordinal))
            {
                value = value[4..];
                if (value.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) return null;
            }
            if (value.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            return Path.GetFullPath(value);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    // Register in the caller's execution context before the first asynchronous
    // wait. Child contexts share lease references, never a mutable collection.
    private sealed class ReadOwner
    {
        internal volatile VolumeReadLease? Lease;
        internal volatile bool Finished;
    }

    private readonly AsyncLocal<ReadOwner[]?> _readOwners = new();

    private ReadOwner RegisterRead()
    {
        var owner = new ReadOwner();
        _readOwners.Value = [.. (_readOwners.Value ?? []).Where(o => !o.Finished && o.Lease is not { IsDisposed: true }), owner];
        return owner;
    }

    public VolumeReadLease AcquireRead(VolumeIdentity volume, CancellationToken token = default)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            ManualResetEventSlim? waitEvent = null;
            lock (_sync)
            {
                if (OwnsWriteVolume(volume.Key))
                    return new VolumeReadLease(this, volume, CancellationToken.None, null);
                if (_shutdown)
                    throw new OperationCanceledException("Volume I/O gate is shutting down.", token);
                var state = GetOrCreateStateLocked(volume.Key);
                if (!state.WriteReserved)
                {
                    state.ActiveReads++;
                    return RegisterRead().Lease = new VolumeReadLease(this, volume, state.PreemptSource.Token, state);
                }
                waitEvent = state.ReadersAllowed;
            }
            if (token.CanBeCanceled)
            {
                var handle = WaitHandle.WaitAny([waitEvent.WaitHandle, token.WaitHandle]);
                if (handle == 1) throw new OperationCanceledException(token);
            }
            else
            {
                waitEvent.Wait();
            }
        }
    }

    public ValueTask<VolumeReadLease> AcquireReadAsync(VolumeIdentity volume, CancellationToken token = default) =>
        AcquireReadCoreAsync(volume, RegisterRead(), token);

    private async ValueTask<VolumeReadLease> AcquireReadCoreAsync(VolumeIdentity volume, ReadOwner owner, CancellationToken token)
    {
        try { return await WaitForReadAsync(volume, owner, token).ConfigureAwait(false); }
        finally { owner.Finished = owner.Lease is null; }
    }

    private async ValueTask<VolumeReadLease> WaitForReadAsync(VolumeIdentity volume, ReadOwner owner, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task gateTask;
            lock (_sync)
            {
                if (OwnsWriteVolume(volume.Key))
                {
                    var owned = new VolumeReadLease(this, volume, CancellationToken.None, null);
                    owner.Lease = owned;
                    return owned;
                }
                if (_shutdown)
                    throw new OperationCanceledException("Volume I/O gate is shutting down.", token);
                var state = GetOrCreateStateLocked(volume.Key);
                if (!state.WriteReserved)
                {
                    state.ActiveReads++;
                    var lease = new VolumeReadLease(this, volume, state.PreemptSource.Token, state);
                    owner.Lease = lease;
                    return lease;
                }
                gateTask = state.ReadersGate.Task;
            }
            await gateTask.WaitAsync(token).ConfigureAwait(false);
        }
    }

    public VolumeReadSet AcquireReads(IEnumerable<string> paths, CancellationToken token = default)
    {
        var volumes = ResolveMany(paths);
        var leases = new List<VolumeReadLease>(volumes.Count);
        try
        {
            // Never hold a partial set while waiting for another volume. A writer
            // can reserve both volumes between two independent read acquisitions.
            while (true)
            {
                Task wait;
                lock (_sync)
                {
                    token.ThrowIfCancellationRequested();
                    if (_shutdown) throw new OperationCanceledException(token);
                    var blocked = volumes.Select(volume => GetOrCreateStateLocked(volume.Key))
                        .FirstOrDefault(state => state.Writer is { } writer && !OwnsWriter(writer));
                    if (blocked is null)
                    {
                        foreach (var volume in volumes) leases.Add(AcquireRead(volume, token));
                        break;
                    }
                    wait = blocked.ReadersGate.Task;
                }
                wait.Wait(token);
            }
            CancellationTokenSource? linked = null;
            if (leases.Count > 0 || token.CanBeCanceled)
            {
                var tokens = new List<CancellationToken>(leases.Count + 1);
                if (token.CanBeCanceled) tokens.Add(token);
                foreach (var lease in leases)
                    if (lease.Token.CanBeCanceled) tokens.Add(lease.Token);
                if (tokens.Count > 0) linked = CancellationTokenSource.CreateLinkedTokenSource(tokens.ToArray());
            }
            return new VolumeReadSet(leases, linked, linked?.Token ?? token);
        }
        catch
        {
            foreach (var lease in leases) lease.Dispose();
            throw;
        }
    }

    public VolumeWriteLease? TryReserveWrite(IEnumerable<VolumeIdentity> volumes)
    {
        var ordered = volumes.Where(volume => !string.IsNullOrWhiteSpace(volume.Key))
            .GroupBy(volume => volume.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(volume => volume.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        List<CancellationTokenSource> cancelled = [];
        VolumeWriteLease lease;
        lock (_sync)
        {
            if (_shutdown) return null;
            if (_readOwners.Value is { } owners && owners.Any(owner =>
                owner.Lease is { IsDisposed: false } read &&
                ordered.Any(volume => StringComparer.OrdinalIgnoreCase.Equals(volume.Key, read.Volume.Key))))
                return null;
            foreach (var volume in ordered)
                if (_states.TryGetValue(volume.Key, out var existing) && existing.WriteReserved)
                    return null;
            foreach (var volume in ordered)
            {
                var state = GetOrCreateStateLocked(volume.Key);
                state.WriteReserved = true;
                state.ReadersAllowed.Reset();
                if (state.ReadersGate.Task.IsCompleted)
                    state.ReadersGate = CreateSignal();
                state.DrainSignal = state.ActiveReads > 0 ? CreateSignal() : null;
                cancelled.Add(state.PreemptSource);
                state.PreemptSource = new CancellationTokenSource();
                state.RetiredPreempt.Add(cancelled[^1]);
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
                TestReservationOrder.Add(volume.Key);
#endif
            }
            _reservations++;
            lease = new VolumeWriteLease(this, ordered);
            foreach (var volume in ordered)
                GetOrCreateStateLocked(volume.Key).Writer = lease;
        }
        foreach (var source in cancelled)
        {
            CancelReaders(source);
            Interlocked.Increment(ref _preemptions);
        }
        if (cancelled.Count > 0) NotifyStateChanged();
        return lease;
    }

    public bool IsWriteBlocked(VolumeIdentity volume)
    {
        lock (_sync)
        {
            if (_shutdown) return true;
            return _states.TryGetValue(volume.Key, out var state) && state.WriteReserved;
        }
    }

    public bool IsWriteBlockedForPath(string path) => IsWriteBlocked(Resolve(path));

    public bool IsShuttingDown
    {
        get { lock (_sync) return _shutdown; }
    }

    private static void CancelReaders(CancellationTokenSource source)
    {
        try { source.Cancel(); }
        catch (ObjectDisposedException) { }
        catch (AggregateException) { } // Faulty callbacks must not strand a reservation.
    }

    private bool OwnsWriter(VolumeWriteLease writer) =>
        !writer.IsDisposed && _writeOwnership.Value?.Contains(writer) == true;

    private bool OwnsWriteVolume(string key) =>
        _states.TryGetValue(key, out var state) && state.Writer is { } writer && OwnsWriter(writer);

    internal IDisposable EnterOwnership(VolumeWriteLease lease)
    {
        var previous = _writeOwnership.Value;
        _writeOwnership.Value = [.. previous ?? [], lease];
        return new OwnershipScope(() => _writeOwnership.Value = previous);
    }

    private sealed class OwnershipScope : IDisposable
    {
        private readonly Action _restore;
        private int _disposed;

        public OwnershipScope(Action restore) => _restore = restore;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) _restore();
        }
    }

    internal async Task WaitForReadsDrainedAsync(VolumeWriteLease lease, CancellationToken token)
    {
        Task[] waits;
        lock (_sync)
        {
            waits = lease.VolumeKeys
                .Select(key => _states.TryGetValue(key, out var state) && state.ActiveReads > 0
                    ? (state.DrainSignal?.Task ?? Task.CompletedTask)
                    : Task.CompletedTask)
                .Where(task => !task.IsCompleted)
                .ToArray();
        }
        if (waits.Length == 0) return;
        await Task.WhenAll(waits).WaitAsync(token).ConfigureAwait(false);
    }

    internal void ReleaseRead(string key, VolumeState state)
    {
        TaskCompletionSource<bool>? drained = null;
        List<CancellationTokenSource>? dispose = null;
        lock (_sync)
        {
            if (!_states.TryGetValue(key, out var current) || !ReferenceEquals(current, state)) return;
            if (state.ActiveReads <= 0) return;
            state.ActiveReads--;
            if (state.ActiveReads == 0)
            {
                drained = state.DrainSignal;
                state.DrainSignal = null;
                if (!state.WriteReserved)
                {
                    dispose = new List<CancellationTokenSource>(state.RetiredPreempt);
                    state.RetiredPreempt.Clear();
                }
            }
        }
        drained?.TrySetResult(true);
        if (dispose is not null)
            foreach (var source in dispose)
                try { source.Dispose(); } catch { }
        NotifyStateChanged();
    }

    internal void ReleaseWrite(VolumeWriteLease lease)
    {
        List<TaskCompletionSource<bool>> gates = [];
        List<CancellationTokenSource> toDispose = [];
        lock (_sync)
        {
            foreach (var key in lease.VolumeKeys)
            {
                if (!_states.TryGetValue(key, out var state) || !ReferenceEquals(state.Writer, lease)) continue;
                state.Writer = null;
                state.WriteReserved = false;
                state.ReadersAllowed.Set();
                gates.Add(state.ReadersGate);
                if (state.ActiveReads == 0)
                {
                    toDispose.AddRange(state.RetiredPreempt);
                    state.RetiredPreempt.Clear();
                }
            }
        }
        foreach (var gate in gates) gate.TrySetResult(true);
        foreach (var source in toDispose)
            try { source.Dispose(); } catch { }
        NotifyStateChanged();
    }

    public void BeginShutdown()
    {
        List<CancellationTokenSource> cancels = [];
        List<TaskCompletionSource<bool>> gates = [];
        lock (_sync)
        {
            if (_shutdown) return;
            _shutdown = true;
            foreach (var state in _states.Values)
            {
                cancels.Add(state.PreemptSource);
                gates.Add(state.ReadersGate);
                state.ReadersAllowed.Set();
            }
        }
        foreach (var gate in gates) gate.TrySetResult(true);
        foreach (var source in cancels)
            CancelReaders(source);
        NotifyStateChanged();
    }

    public const string CrossProcessCleanMutexName = @"Global\PurgeWin-CrossProcess-WriteGate";

    // Registration and writer admission share the same mutex. A live GUI
    // keeps a named handle until process exit, including between scans when
    // its completed results can still be used for a confirmation.
    private const int MaxSessions = 32;
    private static EventWaitHandle? _interactive;

    internal static EventWaitHandle? RegisterSession(string name)
    {
        using var guard = new CrossProcessCleanLease(name);
        if (!guard.Acquired) return null;
        try
        {
            for (int i = 0; i < MaxSessions; i++)
            {
                var marker = new EventWaitHandle(false, EventResetMode.ManualReset, $"{name}-GUI-{i}", out bool created);
                if (created) return marker;
                marker.Dispose();
            }
        }
        catch (Exception) { }
        return null;
    }

    internal static bool RegisterInteractive() =>
        (_interactive ??= RegisterSession(CrossProcessCleanMutexName)) is not null;

    public static CrossProcessCleanLease? TryEnterCrossProcessClean() =>
        TryEnterWriter(CrossProcessCleanMutexName, _interactive is null ? 0 : 1, null);

    internal static CrossProcessCleanLease? TryEnterHeadless(string cachePath, string name = CrossProcessCleanMutexName) =>
        TryEnterWriter(name, 0, cachePath);

    private static CrossProcessCleanLease? TryEnterWriter(string name, int allowedSessions, string? cachePath)
    {
        var lease = new CrossProcessCleanLease(name);
        try
        {
            if (lease.Acquired)
            {
                int sessions = 0;
                for (int i = 0; i < MaxSessions; i++)
                {
                    if (!EventWaitHandle.TryOpenExisting($"{name}-GUI-{i}", out var marker)) continue;
                    marker.Dispose();
                    sessions++;
                }
                if (sessions == allowedSessions)
                {
                    // Invalidate before the first mutation, including on a crash mid-write.
                    if (cachePath is not null) File.Delete(cachePath);
                    return lease;
                }
            }
        }
        catch (Exception) { /* Failed identity/access checks must not admit a writer. */ }
        lease.Dispose();
        return null;
    }

    public async Task DrainAsync(CancellationToken token = default)
    {
        while (true)
        {
            Task signal;
            lock (_sync)
            {
                bool busy = _states.Values.Any(state => state.ActiveReads > 0 || state.WriteReserved);
                if (!busy) return;
                signal = _changeSignal.Task;
            }
            await signal.WaitAsync(token).ConfigureAwait(false);
        }
    }

    private void NotifyStateChanged()
    {
        TaskCompletionSource<bool> signal;
        lock (_sync)
        {
            signal = _changeSignal;
            _changeSignal = CreateSignal();
        }
        signal.TrySetResult(true);
    }

    private VolumeState GetOrCreateStateLocked(string key)
    {
        if (!_states.TryGetValue(key, out var state))
        {
            state = new VolumeState();
            _states[key] = state;
        }
        return state;
    }

#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
    internal static Func<string, VolumeIdentity?>? TestVolumeResolver { get; set; }
    internal List<string> TestReservationOrder { get; } = [];

    internal int TestActiveReadCount(string path)
    {
        var key = Resolve(path).Key;
        lock (_sync) return _states.TryGetValue(key, out var state) ? state.ActiveReads : 0;
    }

    internal int TestActiveReadCount(VolumeIdentity volume)
    {
        lock (_sync) return _states.TryGetValue(volume.Key, out var state) ? state.ActiveReads : 0;
    }

    internal bool TestIsWriteReserved(VolumeIdentity volume) => IsWriteBlocked(volume);
    internal bool TestIsWriteReserved(string path) => IsWriteBlockedForPath(path);
    internal int TestReservationCount => (int)Interlocked.Read(ref _reservations);
    internal int TestPreemptionCount => (int)Interlocked.Read(ref _preemptions);
    internal int TestTotalActiveReads
    {
        get { lock (_sync) return _states.Values.Sum(state => state.ActiveReads); }
    }
    internal bool TestHasActiveWrites
    {
        get { lock (_sync) return _states.Values.Any(state => state.WriteReserved); }
    }

    internal void TestResetShutdown()
    {
        List<TaskCompletionSource<bool>> gates = [];
        List<CancellationTokenSource> dispose = [];
        lock (_sync)
        {
            _shutdown = false;
            foreach (var state in _states.Values)
            {
                state.WriteReserved = false;
                state.Writer = null;
                state.ActiveReads = 0;
                state.DrainSignal = null;
                state.ReadersAllowed.Set();
                gates.Add(state.ReadersGate);
                dispose.Add(state.PreemptSource);
                state.PreemptSource = new CancellationTokenSource();
                dispose.AddRange(state.RetiredPreempt);
                state.RetiredPreempt.Clear();
            }
            var previous = _changeSignal;
            _changeSignal = CreateSignal();
            previous.TrySetResult(true);
        }
        foreach (var gate in gates) gate.TrySetResult(true);
        foreach (var source in dispose)
            try { source.Dispose(); } catch { }
    }

    internal void TestReset()
    {
        TestVolumeResolver = null;
        lock (_sync)
        {
            foreach (var state in _states.Values)
            {
                try { state.PreemptSource.Cancel(); } catch { }
                try { state.ReadersGate.TrySetResult(true); } catch { }
                try { state.ReadersAllowed.Set(); } catch { }
                foreach (var retired in state.RetiredPreempt)
                    try { retired.Dispose(); } catch { }
                state.RetiredPreempt.Clear();
                state.DrainSignal?.TrySetResult(true);
                state.ActiveReads = 0;
                state.WriteReserved = false;
                state.Writer = null;
            }
            _states.Clear();
            _rootCache.Clear();
            _shutdown = false;
            _preemptions = 0;
            _reservations = 0;
            TestReservationOrder.Clear();
            var previous = _changeSignal;
            _changeSignal = CreateSignal();
            previous.TrySetResult(true);
        }
        _writeOwnership.Value = null;
        _readOwners.Value = null;
    }
#endif
}

public sealed class CrossProcessCleanLease : IDisposable
{
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _entered = new(false);
    private readonly ManualResetEventSlim _stop = new(false);
    private bool _acquired;
    private int _disposed;

    public bool Acquired => _acquired;

    public CrossProcessCleanLease(string name)
    {
        _thread = new Thread(() =>
        {
            Mutex? mutex = null;
            bool hold = false;
            try
            {
                mutex = new Mutex(false, name);
                try
                {
                    hold = mutex.WaitOne(0, false);
                }
                catch (AbandonedMutexException)
                {
                    hold = true;
                }
            }
            catch (Exception)
            {
                // Access denied or a conflicting kernel object cannot prove exclusion.
                hold = false;
            }
            _acquired = hold;
            _entered.Set();
            if (!hold)
            {
                mutex?.Dispose();
                return;
            }
            _stop.Wait();
            if (mutex is not null)
            {
                try { mutex.ReleaseMutex(); }
                catch { }
                mutex.Dispose();
            }
        })
        {
            IsBackground = true,
            Name = "Purge cross-process clean gate",
        };
        _thread.Start();
        _entered.Wait();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Set();
        try { _thread.Join(); }
        catch { }
        _entered.Dispose();
        _stop.Dispose();
    }
}
