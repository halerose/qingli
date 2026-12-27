namespace PurgeWin.Services;

// One synchronous directory per dispatch keeps I/O on the policy-controlled thread.
internal interface IScanBackend
{
    Task ScanDirectoryAsync(DriveMedia drive, long generation, Action<CancellationToken> scan,
        CancellationToken token = default);
}
