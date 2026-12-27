namespace PurgeWin.Services;

internal sealed class FileSystemTreeSource : ITreeSource
{
    internal static readonly ITreeSource Instance = new FileSystemTreeSource();

    public IEnumerable<FileSystemInfo> Entries(string directory, EnumerationOptions options, CancellationToken token) =>
        PathExpander.Stream(() => new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options), token);

    public IEnumerable<string> Directories(string directory, string pattern, CancellationToken token) =>
        PathExpander.Stream(() => Directory.EnumerateDirectories(directory, pattern), token);
}
