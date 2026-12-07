using PurgeWin.Utilities;

namespace PurgeWin.Models;

public enum EverythingElseBucket { ManagedInApps, YourFiles, LeftAlone, ManagedByWindows }

public sealed record EverythingElseFolder(string Id, string Name, string FullPath,
    string Description, string ActionHint, EverythingElseBucket Bucket, long Bytes)
{
    public string? NameEn { get; init; }
    public string? DescriptionEn { get; init; }
    public string? ActionHintEn { get; init; }
    public bool IsDirectory { get; init; } = true;
    public bool IsEstimate { get; init; } = true;
    public IReadOnlyList<EverythingElseFolder>? SmallFileMembers { get; init; }
    public bool IsSmallFileGroup => SmallFileMembers != null;
    public string DisplayName => SmallFileMembers is { } members
        ? Loc.Format($"Autres fichiers ({members.Count})", $"Other files ({members.Count})")
        : NameEn is { } english ? Loc.T(Name, english) : Name;
    public string ActionAdvice => Loc.T(ActionHint, ActionHintEn ?? ActionHint);
    public string SizeText => ByteFormatter.FormatRoundedUp(Bytes);
    public string NameAndSize => DisplayName + " · " + SizeText;
    public string LocationText => string.IsNullOrEmpty(FullPath) ? Loc.T(Description, DescriptionEn ?? Description) : FullPath;
}
