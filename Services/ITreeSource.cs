namespace PurgeWin.Services;

internal interface ITreeSource
{
    IEnumerable<FileSystemInfo> Entries(string directory, EnumerationOptions options, CancellationToken token);
    IEnumerable<string> Directories(string directory, string pattern, CancellationToken token);
}
