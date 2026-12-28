namespace PurgeWin.Services;

// Call Enter as the callback's first statement. The scheduler holds its dispatch gate
// through callback entry, then releases it for the potentially long directory read.
internal sealed class DirectoryStart(object gate, CancellationToken token)
{
    internal bool Entered { get; private set; }

    public CancellationToken Enter()
    {
        if (Entered || !Monitor.IsEntered(gate)) throw new InvalidOperationException();
        Entered = true;
        Monitor.Exit(gate);
        return token;
    }
}

// One synchronous directory per dispatch keeps I/O on the policy-controlled thread.
internal interface IScanBackend
{
    Task ScanDirectoryAsync(DriveMedia drive, long generation, Action<DirectoryStart> scan,
        CancellationToken token = default);
}
