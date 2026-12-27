namespace PurgeWin.Services;

public enum UpdateStage { Idle, Checking, UpToDate, Available, Downloading, Verifying, Ready, Installing, Error, NoRelease, CheckFailed }
public enum UpdateError { Network, Release, NoInstaller, Integrity, Download, Install, ReleaseChanged }

public sealed record UpdateAsset(string Name, long Id, long Size, string Sha256,
    long ChecksumAssetId = 0, long ChecksumSize = 0, string? ChecksumSha256 = null);
public sealed record UpdateInfo(string LatestVersion, string ReleaseTitle, string ReleaseNotes,
    string ReleaseUrl, UpdateAsset? Asset, UpdateChannel Channel = UpdateChannel.Stable);

public sealed record UpdateState(UpdateStage Stage = UpdateStage.Idle, UpdateInfo? Info = null,
    long DownloadedBytes = 0, long TotalBytes = 0, string? InstallerPath = null,
    UpdateError? Error = null)
{
    public bool IsBusy => Stage is UpdateStage.Checking or UpdateStage.Downloading
        or UpdateStage.Verifying or UpdateStage.Installing;
    public bool HasUpdate => Info != null && Stage != UpdateStage.UpToDate;
    public double Percent => TotalBytes > 0 ? Math.Clamp(DownloadedBytes * 100d / TotalBytes, 0, 100) : 0;
}

public sealed class UpdateException(UpdateError error) : Exception(error.ToString())
{
    public UpdateError Error { get; } = error;
}
