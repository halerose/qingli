using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;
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
    public IReadOnlyList<VolumeIdentity> Volumes { get; }
    private readonly IReadOnlyList<VolumeReadLease> _leases;
    private readonly CancellationTokenSource? _linked;
    private int _disposed;

    internal VolumeReadSet(IReadOnlyList<VolumeReadLease> leases, CancellationTokenSource? linked, CancellationToken token)
    {
        _leases = leases;
        Volumes = Array.AsReadOnly(leases.Select(lease => lease.Volume).ToArray());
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

    // Resolve only the drive root. A mount-point query on the candidate itself
    // could follow an unverified ancestor before ReadPathPins reaches it.
    internal VolumeIdentity ResolveReadRoot(string localPath)
    {
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
        if (TestVolumeResolver?.Invoke(localPath) is { } simulated) return simulated;
#endif
        return ResolveFresh(localPath[..3]);
    }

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

internal sealed class LeasedReadPaths(PathScope scope, VolumeReadSet reads) : IDisposable
{
    private readonly ReadPathPins _pins = new();

    internal bool AllowsLocalPath(string path, bool requireDirectory = false) =>
        TryOpen(path, requireDirectory, out _, out _);

    private bool TryResolveLease(string? path, out string normalized, out VolumeIdentity leased)
    {
        normalized = "";
        leased = default;
        if (reads.IsDisposed || reads.Token.IsCancellationRequested
            || PathScope.LexicalLocalPath(path) is not { } local || !scope.AllowsLexical(local)
            || !reads.Volumes.Any(v => v.HasPhysicalIdentity
                && v.RootPath.StartsWith(local[..3], StringComparison.OrdinalIgnoreCase))) return false;
        try
        {
            var fresh = VolumeIoGate.Shared.ResolveReadRoot(local);
            leased = reads.Volumes.FirstOrDefault(v =>
                v.RootPath.StartsWith(local[..3], StringComparison.OrdinalIgnoreCase)
                && ReadPathPins.SameVolume(v, fresh));
            if (!leased.HasPhysicalIdentity) return false;
            normalized = local;
            return true;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception
            or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    internal bool TryOpen(string? path, bool directory, out string fullPath, out SafeFileHandle handle)
    {
        fullPath = "";
        handle = null!;
        if (!TryResolveLease(path, out var normalized, out var leased)) return false;
        try
        {
            handle = _pins.Open(normalized, leased, directory)!;
            fullPath = normalized;
            return true;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception
            or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    // Package locations can sit under ancestors that deny handle access to
    // standard users (for example WindowsApps). Verify the opened leaf itself:
    // its handle volume must match the frozen lease and its final path must be
    // the requested path on that volume.
    internal bool TryOpenLeaf(string? path, bool directory, out string fullPath, out SafeFileHandle handle)
    {
        fullPath = "";
        handle = null!;
        if (!TryResolveLease(path, out var normalized, out var leased)) return false;
        try
        {
            var opened = _pins.OpenLeaf(normalized, leased, directory);
            if (opened is null) return false;
            handle = opened;
            fullPath = normalized;
            return true;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception
            or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    public void Dispose() => _pins.Dispose();
}

/// Opens the path from its root down. Keep the entire chain until consumers that
/// require a filename (ShellLink and associated icons) have finished.
internal sealed class ReadPathPins : IDisposable
{
    private const uint PinReadData = 0x00000001;
    private const uint PinReadAttributes = 0x0080;
    private const uint PinShareReadWrite = 3;
    private const uint PinOpenExisting = 3;
    private const uint PinBackupSemantics = 0x02000000;
    private const uint PinOpenReparsePoint = 0x00200000;
    private const uint PinAttributeDirectory = 0x00000010;
    private const uint PinAttributeReparsePoint = 0x00000400;
    private const uint PinVolumeNameGuid = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct PinFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreatePinFileHandle(string lpFileName, uint dwDesiredAccess,
        uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out PinFileInformation lpFileInformation);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle hFile, StringBuilder lpszFilePath,
        uint cchFilePath, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeName { public ushort Length, MaximumLength; public IntPtr Buffer; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public IntPtr RootDirectory, ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor, SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatus { public IntPtr Status; public nuint Information; }

    [DllImport("ntdll.dll")]
    private static extern int NtCreateFile(out SafeFileHandle file, uint access, ref ObjectAttributes attributes,
        out IoStatus status, IntPtr allocation, uint fileAttributes, uint share, uint disposition,
        uint options, IntPtr ea, uint eaLength);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryDirectoryFile(SafeFileHandle directory, IntPtr signal, IntPtr apc,
        IntPtr context, out IoStatus status, [Out] byte[] buffer, uint length, int informationClass,
        byte singleEntry, IntPtr filter, byte restart);

    private const uint Synchronize = 0x100000, SynchronousNonAlert = 0x20, ListDirectory = 1;
    private const int NoSuchFile = unchecked((int)0xc000000f), NoMoreFiles = unchecked((int)0x80000006);

    // FileDirectoryInformation, one entry per call. The kernel captures a search
    // filter on the first query, so every descent uses a freshly opened parent.
    private static (string Name, uint Attributes)? QueryEntry(SafeFileHandle parent, IntPtr filter,
        byte[] buffer, bool restart)
    {
        int status = NtQueryDirectoryFile(parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var io,
            buffer, (uint)buffer.Length, 1, 1, filter, restart ? (byte)1 : (byte)0);
        if (status is NoSuchFile or NoMoreFiles) return null;
        if (status != 0 || io.Information < 64 || io.Information > (nuint)buffer.Length)
            throw new IOException($"Directory lookup failed ({status:X8})");
        int length = BitConverter.ToInt32(buffer, 60);
        if (length <= 0 || (length & 1) != 0 || length > (int)io.Information - 64)
            throw new IOException("Invalid directory entry");
        return (Encoding.Unicode.GetString(buffer, 64, length), BitConverter.ToUInt32(buffer, 56));
    }

    internal static IEnumerable<string> EnumerateFiles(SafeFileHandle directory)
    {
        var buffer = new byte[1024];
        bool restart = true;
        while (QueryEntry(directory, IntPtr.Zero, buffer, restart) is { } entry)
        {
            restart = false;
            if ((entry.Attributes & (PinAttributeDirectory | PinAttributeReparsePoint)) == 0)
                yield return entry.Name;
        }
    }

    private static void VerifyParent(SafeFileHandle parent, string path)
    {
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
        if (TestParentReparse?.Invoke(path) == true) throw new IOException("Parent changed");
#endif
        if (!GetFileInformationByHandle(parent, out var info)
            || (info.FileAttributes & (PinAttributeDirectory | PinAttributeReparsePoint)) != PinAttributeDirectory)
            throw new IOException("Parent changed");
    }

    private static SafeFileHandle? OpenChild(SafeFileHandle parent, string path, uint access, uint share, bool optional)
    {
        string leaf = Path.GetFileName(path);
        if (leaf.Length is 0 or > 255) throw new IOException("Invalid child name");
        string parentPath = Path.GetDirectoryName(path)!;
        VerifyParent(parent, parentPath);
        var name = new UnicodeName
        {
            Length = checked((ushort)(leaf.Length * 2)), MaximumLength = checked((ushort)((leaf.Length + 1) * 2))
        };
        var attributes = new ObjectAttributes
        {
            Length = Marshal.SizeOf<ObjectAttributes>(), RootDirectory = parent.DangerousGetHandle(),
            ObjectName = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeName>()), Attributes = 0x40 // OBJ_CASE_INSENSITIVE
        };
        try
        {
            name.Buffer = Marshal.StringToHGlobalUni(leaf);
            Marshal.StructureToPtr(name, attributes.ObjectName, false);
            var entry = QueryEntry(parent, attributes.ObjectName, new byte[1024], true);
            if (entry is null)
            {
                if (optional) return null;
                throw new FileNotFoundException();
            }
            if (!string.Equals(entry.Value.Name, leaf, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Ambiguous directory entry");
            VerifyParent(parent, parentPath);
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
            TestBeforeOpen?.Invoke(path);
#endif
            int status = NtCreateFile(out var child, access | Synchronize, ref attributes, out _, IntPtr.Zero,
                0, share, 1, PinOpenReparsePoint | SynchronousNonAlert, IntPtr.Zero, 0); // FILE_OPEN
            if (status == 0 && !child.IsInvalid) return child;
            child.Dispose();
            throw new IOException($"Relative open failed ({status:X8})");
        }
        finally
        {
            GC.KeepAlive(parent);
            Marshal.FreeHGlobal(name.Buffer);
            Marshal.FreeHGlobal(attributes.ObjectName);
        }
    }

    private readonly List<SafeFileHandle> _pins = [];
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
    internal static Func<string, bool>? TestParentReparse { get; set; }
    internal static Action<string>? TestBeforeOpen { get; set; }
    internal static Func<string, VolumeIdentity?>? TestHandleVolume { get; set; }
#endif

    // Open has already verified both GUIDs and serials against the same lease.
    internal static bool SameFile(SafeFileHandle left, SafeFileHandle right)
    {
        static (uint Serial, uint High, uint Low) Identity(SafeFileHandle file)
        {
            if (!GetFileInformationByHandle(file, out var info)
                || info.VolumeSerialNumber == 0 || (info.FileIndexHigh == 0 && info.FileIndexLow == 0))
                throw new IOException("Cannot verify file identity");
            return (info.VolumeSerialNumber, info.FileIndexHigh, info.FileIndexLow);
        }
        return Identity(left) == Identity(right);
    }

    internal SafeFileHandle? Open(string path, VolumeIdentity leased, bool directory,
        bool optional = false, bool denyWrite = false)
    {
        if (!leased.HasPhysicalIdentity || PathScope.LexicalLocalPath(path) is not { } normalized)
            throw new IOException("Invalid read root");
        var chain = new Stack<string>();
        for (string? part = normalized; part != null;
             part = Path.GetDirectoryName(part))
            chain.Push(part);
        SafeFileHandle? parent = null;
        while (chain.TryPop(out var current))
        {
            bool folder = directory || chain.Count > 0;
            uint access = PinReadAttributes | (folder ? 0x20u | ListDirectory : PinReadData);
            uint share = !folder && denyWrite ? 1u : PinShareReadWrite;
            SafeFileHandle? handle;
            if (parent is null)
            {
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
                TestBeforeOpen?.Invoke(current);
#endif
                handle = CreatePinFileHandle(current, access | Synchronize, share, IntPtr.Zero, PinOpenExisting,
                    PinBackupSemantics | PinOpenReparsePoint, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    throw new System.ComponentModel.Win32Exception(error);
                }
            }
            else
            {
                handle = OpenChild(parent, current, access, share, optional);
                if (handle is null) return null;
            }
            parent = handle;
            _pins.Add(handle);
            VerifyHandle(handle, path, normalized, leased, folder);
        }
        return _pins[^1];
    }

    internal SafeFileHandle? OpenLeaf(string path, VolumeIdentity leased, bool directory = false,
        bool optional = false, bool denyWrite = false)
    {
        if (!leased.HasPhysicalIdentity || PathScope.LexicalLocalPath(path) is not { } normalized)
            throw new IOException("Invalid read root");
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
        TestBeforeOpen?.Invoke(normalized);
#endif
        var handle = CreatePinFileHandle(normalized,
            PinReadAttributes | (directory ? 0x20u | ListDirectory : PinReadData) | Synchronize,
            !directory && denyWrite ? 1u : PinShareReadWrite, IntPtr.Zero, PinOpenExisting,
            PinBackupSemantics | PinOpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (optional && error is 2 or 3) return null;
            throw new System.ComponentModel.Win32Exception(error);
        }
        _pins.Add(handle);
        string final = VerifyHandle(handle, path, normalized, leased, directory);
        int end = final.IndexOf('}');
        if (!string.Equals(final[(end + 1)..], normalized[2..], StringComparison.OrdinalIgnoreCase))
            throw new IOException("Unexpected final path");
        return handle;
    }

    private static string VerifyHandle(SafeFileHandle handle, string path, string normalized,
        VolumeIdentity leased, bool folder)
    {
        if (!GetFileInformationByHandle(handle, out var info)
            || (info.FileAttributes & PinAttributeReparsePoint) != 0
            || ((info.FileAttributes & PinAttributeDirectory) != 0) != folder)
            throw new IOException("Unexpected read target");
        string final = FinalVolumePath(handle) ?? throw new IOException("Unknown handle volume");
        int end = final.IndexOf('}');
        if (end < 0) throw new IOException("Unknown handle volume");
        var actual = VolumeIdentity.FromPhysical(final[..(end + 1)], info.VolumeSerialNumber, normalized[..3]);
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
        actual = TestHandleVolume?.Invoke(path) ?? actual;
#endif
        if (!SameVolume(actual, leased)) throw new IOException("Read volume changed");
        return final;
    }

    internal static string? FinalVolumePath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(512);
        uint size = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, PinVolumeNameGuid);
        if (size >= buffer.Capacity && size <= 32768)
        {
            buffer = new StringBuilder((int)size + 1);
            size = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, PinVolumeNameGuid);
        }
        if (size == 0 || size >= buffer.Capacity) return null;
        string final = buffer.ToString();
        return final.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) ? final : null;
    }

    internal static bool SameVolume(VolumeIdentity left, VolumeIdentity right) =>
        left.HasPhysicalIdentity && right.HasPhysicalIdentity && left.SerialNumber == right.SerialNumber
        && string.Equals(VolumeSpaceSampler.NormalizeVolumeGuid(left.VolumeGuid),
            VolumeSpaceSampler.NormalizeVolumeGuid(right.VolumeGuid), StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        for (int i = _pins.Count - 1; i >= 0; i--) _pins[i].Dispose();
        _pins.Clear();
    }
}
