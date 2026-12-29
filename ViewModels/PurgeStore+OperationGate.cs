using PurgeWin.Services;

namespace PurgeWin.ViewModels;

public sealed partial class PurgeStore
{
    private readonly object _operationGate = new();
    private bool _writeOperationActive;
    private VolumeWriteLease? _writeLease;
    private bool _scanOperationActive;
    private object? _activeScanPump;

    private bool IsWriteOperationActive
    {
        get { lock (_operationGate) return _writeOperationActive; }
    }

    private bool IsWriteOperationConditionValid(ScanContext context, long modeRevision, bool homeRequestHeld = false)
    {
        return IsWriteOperationActive
            && IsCleaning
            && HasActiveDrives
            && ReferenceEquals(_scopeSession.Current, context)
            && !context.Token.IsCancellationRequested
            && ModeRevision == modeRevision
            && (homeRequestHeld || Volatile.Read(ref _homeCleanRequest) == 0);
    }
}
