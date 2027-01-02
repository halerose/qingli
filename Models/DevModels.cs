using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PurgeWin.Utilities;
using PurgeWin.Services;

namespace PurgeWin.Models;

public enum DevSectionKind { GlobalCache, AndroidAvd, ProjectArtifact, OrphanWorktree }

/// One row in Dev Tools (global cache, Android emulator, project artifact, or
/// orphaned AI worktree). Represents a developer cache, build artifact, Android AVD, or AI worktree.
public sealed partial class DevItem : ObservableObject, IDevGroupedItem
{
    public required string Id { get; init; }
    private string _titleFr = "";
    private string _explanationFr = "";
    public required string Title { get => TitleEn is { } english ? Loc.T(_titleFr, english) : _titleFr; init => _titleFr = value; }
    public string? TitleEn { get; init; }
    public required string Subtitle { get; init; }
    public required string Explanation { get => Loc.T(_explanationFr, ExplanationEn ?? _explanationFr); init => _explanationFr = value; }
    public string? ExplanationEn { get; init; }
    public required IReadOnlyList<string> Paths { get; init; }
    public required long Bytes { get; init; }
    public required DateTime LastModified { get; init; }
    internal IReadOnlyList<CleanupTargetSize>? CleanupTargets { get; init; }
    private static readonly HashSet<string> PurposeOnlyCacheIds = new(StringComparer.Ordinal)
    {
        "dev-npm", "dev-yarn", "dev-bun", "dev-go", "dev-composer",
    };

    public required SafetyLevel Level { get; init; }
    public required DevSectionKind Section { get; init; }
    public Visibility ExplanationVisibility => Section == DevSectionKind.GlobalCache && PurposeOnlyCacheIds.Contains(Id)
        ? Visibility.Collapsed : Visibility.Visible;
    public DevGroup Group { get; init; }
    public string? Icon { get; init; }
    public string? ProjectRoot { get; init; }
    public string? ReinstallHint { get; init; }
    public GitWorktreeState GitState { get; init; } = GitWorktreeState.Clean;

    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial PermanentSkipReason PermanentRestriction { get; set; }

    partial void OnIsSelectedChanged(bool value)
    {
        if (value && PermanentRestriction != PermanentSkipReason.None) IsSelected = false;
    }

    partial void OnPermanentRestrictionChanged(PermanentSkipReason value)
    {
        if (value != PermanentSkipReason.None && IsSelected) IsSelected = false;
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(IsProtected));
        OnPropertyChanged(nameof(IsSafeBadge));
        OnPropertyChanged(nameof(IsCheckBadge));
        OnPropertyChanged(nameof(SafeBadgeVisibility));
        OnPropertyChanged(nameof(PermanentHintText));
        OnPropertyChanged(nameof(PermanentHintVisibility));
        OnPropertyChanged(nameof(SelectLabel));
    }

    public bool IsSafe => Level == SafetyLevel.Safe;
    internal bool IsInAutomaticCleanup => IsSafe && Section == DevSectionKind.GlobalCache;
    private bool IsSelectableBase => Section != DevSectionKind.OrphanWorktree || GitState == GitWorktreeState.Clean;
    public bool CanSelect => IsSelectableBase && PermanentRestriction == PermanentSkipReason.None;
    public bool IsProtected => !IsSelectableBase;
    public string PermanentHintText => PermanentRestriction == PermanentSkipReason.None
        ? "" : PermanentCleanPlanner.Describe(PermanentRestriction);
    public Visibility PermanentHintVisibility => PermanentRestriction == PermanentSkipReason.None
        ? Visibility.Collapsed : Visibility.Visible;
    public bool IsSafeBadge => !IsProtected && IsSafe;
    public bool IsCheckBadge => !IsProtected && !IsSafe;
    private bool _showSafeBadge = true;
    public bool ShowSafeBadge
    {
        get => _showSafeBadge;
        set
        {
            if (_showSafeBadge == value) return;
            _showSafeBadge = value;
            OnPropertyChanged(nameof(ShowSafeBadge));
            OnPropertyChanged(nameof(SafeBadgeVisibility));
        }
    }
    public Visibility SafeBadgeVisibility => IsSafeBadge && _showSafeBadge ? Visibility.Visible : Visibility.Collapsed;
    public string SizeText => ByteFormatter.Format(Bytes);
    public string SafetyText => GitState switch
    {
        GitWorktreeState.Registered => Loc.T("Worktree Git actif · protégé", "Registered Git worktree · protected"),
        GitWorktreeState.Dirty => Loc.T("Modifications Git · protégé", "Git changes · protected"),
        GitWorktreeState.Unknown => Loc.T("État Git inconnu · protégé", "Unknown Git state · protected"),
        _ => Level.DisplayName(),
    };

    public string SectionBadge => Section switch
    {
        DevSectionKind.GlobalCache => Loc.T("Cache global", "Global cache"),
        DevSectionKind.AndroidAvd => Loc.T("Émulateur Android", "Android Emulator"),
        DevSectionKind.ProjectArtifact => Loc.T("Projet de dev", "Dev project"),
        DevSectionKind.OrphanWorktree => Loc.T("Espace IA", "AI workspace"),
        _ => Loc.T("Outil de dev", "Dev tool"),
    };
    private bool _showSectionBadge = true;
    public bool ShowSectionBadge
    {
        get => _showSectionBadge;
        set
        {
            if (_showSectionBadge == value) return;
            _showSectionBadge = value;
            OnPropertyChanged(nameof(ShowSectionBadge));
            OnPropertyChanged(nameof(SectionBadgeVisibility));
        }
    }
    public Visibility SectionBadgeVisibility => _showSectionBadge ? Visibility.Visible : Visibility.Collapsed;
    public string GroupTitle => DevGroupInfo.Title(Group);
    public string RevealHint => Loc.T("Afficher dans l'Explorateur", "Show in File Explorer");
    public string ExcludeHint => Loc.T("Exclure des analyses", "Exclude from scans");
    public string ExcludeText => Loc.T("Exclure", "Exclude", "排除");
    public string SelectLabel => Loc.Format($"Sélectionner {Title}", $"Select {Title}");

    private string? ResolvedIconFile => Services.BrandIconResolver.Resolve(Icon);

    public bool HasIcon => ResolvedIconFile is not null;
    public ImageSource? IconSource => ResolvedIconFile is { } f ? new BitmapImage(new Uri(f)) : null;
    public Visibility IconVisibility => HasIcon ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FallbackIconVisibility => HasIcon ? Visibility.Collapsed : Visibility.Visible;
    public string PrimaryPath => Paths.Count > 0 ? Paths[0] : "";
    public string PathToolTip => string.Join("\n", Paths);

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Explanation));
        OnPropertyChanged(nameof(SafetyText));
        OnPropertyChanged(nameof(SectionBadge));
        OnPropertyChanged(nameof(SectionBadgeVisibility));
        OnPropertyChanged(nameof(GroupTitle));
        OnPropertyChanged(nameof(RevealHint));
        OnPropertyChanged(nameof(ExcludeHint));
        OnPropertyChanged(nameof(ExcludeText));
        OnPropertyChanged(nameof(SelectLabel));
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(IsProtected));
        OnPropertyChanged(nameof(IsSafeBadge));
        OnPropertyChanged(nameof(IsCheckBadge));
        OnPropertyChanged(nameof(SafeBadgeVisibility));
        OnPropertyChanged(nameof(PermanentHintText));
        OnPropertyChanged(nameof(PermanentHintVisibility));
        OnPropertyChanged(nameof(SizeText));
    }
}
