namespace PurgeWin.Services;

internal sealed class FileSystemTreeSource : ITreeSource
{
    internal static readonly ITreeSource Instance = new FileSystemTreeSource();

    public TreeRead<FileSystemInfo> Entries(string directory, EnumerationOptions options, CancellationToken token) =>
        new(() => new DirectoryInfo(directory).EnumerateFileSystemInfos("*", new EnumerationOptions
        {
            // TreeRead must see access failures even for best-effort display scans.
            IgnoreInaccessible = false,
            AttributesToSkip = options.AttributesToSkip,
            BufferSize = options.BufferSize,
            MatchCasing = options.MatchCasing,
            MatchType = options.MatchType,
            MaxRecursionDepth = options.MaxRecursionDepth,
            RecurseSubdirectories = options.RecurseSubdirectories,
            ReturnSpecialDirectories = options.ReturnSpecialDirectories,
        }), token);

    public TreeRead<string> Directories(string directory, string pattern, CancellationToken token) =>
        new(() => Directory.EnumerateDirectories(directory, pattern), token);
}
