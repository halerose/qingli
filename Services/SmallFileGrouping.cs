using PurgeWin.Models;

namespace PurgeWin.Services;

public static class SmallFileGrouping
{
    public const long DefaultThreshold = 1_000_000;
    public const long MaximumThreshold = 1_000_000_000_000;
    // A file path cannot contain a NUL, so this cannot collide with a scanned entry.
    private const string GroupId = "\0small-files";

    public static List<EverythingElseFolder> Apply(IReadOnlyList<EverythingElseFolder> entries, bool singleDirectory, long threshold)
    {
        if (!singleDirectory || threshold <= 0) return entries.ToList();
        var members = entries.Where(i => !i.IsDirectory && i.Bytes >= 0 && i.Bytes < threshold).ToArray();
        if (members.Length == 0) return entries.ToList();
        var result = entries.Where(i => i.IsDirectory || i.Bytes < 0 || i.Bytes >= threshold).ToList();
        result.Add(new EverythingElseFolder(GroupId, "", "", "", "", EverythingElseBucket.YourFiles,
            members.Sum(i => i.Bytes)) { IsDirectory = false, IsEstimate = false, SmallFileMembers = members });
        return result.OrderByDescending(i => i.Bytes).ToList();
    }
}
