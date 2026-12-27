using PurgeWin.Services;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    private readonly object _operationGate = new();
    private bool _writeOperationActive;
    private VolumeWriteLease? _writeLease;
    private IReadOnlyList<VolumeIdentity> _writeVolumes = [];
    private bool _scanOperationActive;
    private object? _activeScanPump;
    private TaskCompletionSource<bool> _scanPumpIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private bool IsWriteOperationActive
    {
        get { lock (_operationGate) return _writeOperationActive; }
    }

    private IReadOnlyList<VolumeIdentity> ActiveWriteVolumes
    {
        get { lock (_operationGate) return _writeVolumes; }
    }

    private bool IsScanOperationActive
    {
        get { lock (_operationGate) return _scanOperationActive; }
    }

    private bool TryReserveWriteOperation(bool homeRequestHeld = false,
        IEnumerable<string>? targetPaths = null, IEnumerable<VolumeIdentity>? targetVolumes = null)
    {
        IReadOnlyList<VolumeIdentity> volumes;
        if (targetVolumes is not null)
        {
            volumes = targetVolumes.Where(volume => !string.IsNullOrWhiteSpace(volume.Key))
                .GroupBy(volume => volume.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderBy(volume => volume.Key, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        else if (targetPaths is not null)
        {
            volumes = VolumeIoGate.Shared.ResolveMany(targetPaths);
        }
        else
        {
            volumes = [];
        }
        lock (_operationGate)
        {
            if (_writeOperationActive || _scanOperationActive || Volatile.Read(ref _exitRequested) != 0) return false;
            if (IsScanning || IsCleaning || ActiveClean is not null || !HasActiveDrives) return false;
            if (!homeRequestHeld && Volatile.Read(ref _homeCleanRequest) != 0) return false;
            _writeOperationActive = true;
        }
        VolumeWriteLease? lease;
        try
        {
            lease = VolumeIoGate.Shared.TryReserveWrite(volumes);
        }
        catch
        {
            lease = null;
        }
        if (lease is null)
        {
            lock (_operationGate) _writeOperationActive = false;
            return false;
        }
        if (lease.VolumeKeys.Count > 0)
        {
            try { CancelScanSlotsForVolumes(lease.VolumeKeys); } catch { }
        }
        bool aborted;
        lock (_operationGate)
        {
            aborted = Volatile.Read(ref _exitRequested) != 0;
            if (!aborted)
            {
                _writeLease = lease;
                _writeVolumes = lease.Volumes;
            }
        }
        if (aborted)
        {
            lease.Dispose();
            lock (_operationGate)
            {
                _writeVolumes = [];
                _writeOperationActive = false;
            }
            return false;
        }
        return true;
    }

    private void ReleaseWriteOperation()
    {
        VolumeWriteLease? lease;
        lock (_operationGate)
        {
            lease = _writeLease;
            _writeLease = null;
            _writeVolumes = [];
            _writeOperationActive = false;
        }
        lease?.Dispose();
    }

    private Task WaitForWriteLeasesDrainedAsync(CancellationToken token)
    {
        VolumeWriteLease? lease;
        lock (_operationGate) lease = _writeLease;
        return lease is null ? Task.CompletedTask : lease.WaitForReadsDrainedAsync(token);
    }

    private IDisposable? EnterWriteOwnership()
    {
        VolumeWriteLease? lease;
        lock (_operationGate) lease = _writeLease;
        return lease?.EnterOwnership();
    }

    private bool IsWriteOperationConditionValid(ScanContext context, long modeRevision, bool homeRequestHeld = false)
    {
        return IsWriteOperationActive
            && IsCleaning
            && !IsScanning
            && HasActiveDrives
            && ReferenceEquals(_scopeSession.Current, context)
            && !context.Token.IsCancellationRequested
            && ModeRevision == modeRevision
            && (homeRequestHeld || Volatile.Read(ref _homeCleanRequest) == 0);
    }

    private async Task WaitForScanPumpIdleAsync()
    {
        while (true)
        {
            Task idle;
            lock (_operationGate)
            {
                if (!_scanOperationActive) return;
                idle = _scanPumpIdle.Task;
            }
            await idle.ConfigureAwait(false);
        }
    }
}
