using PurgeWin.Services;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    private readonly object _operationGate = new();
    private bool _writeOperationActive;
    private bool _scanOperationActive;
    private object? _activeScanPump;
    private TaskCompletionSource<bool> _scanPumpIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private bool IsWriteOperationActive
    {
        get { lock (_operationGate) return _writeOperationActive; }
    }

    private bool IsScanOperationActive
    {
        get { lock (_operationGate) return _scanOperationActive; }
    }

    private bool TryReserveWriteOperation(bool homeRequestHeld = false)
    {
        lock (_operationGate)
        {
            if (_writeOperationActive || _scanOperationActive || Volatile.Read(ref _exitRequested) != 0) return false;
            if (IsScanning || IsCleaning || ActiveClean is not null || !HasActiveDrives) return false;
            if (!homeRequestHeld && Volatile.Read(ref _homeCleanRequest) != 0) return false;
            _writeOperationActive = true;
            return true;
        }
    }

    private void ReleaseWriteOperation()
    {
        lock (_operationGate) _writeOperationActive = false;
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
