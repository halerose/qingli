using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PurgeWin.Utilities;
using PurgeWin.Services;

namespace PurgeWin.Models;

public enum DevSectionKind { GlobalCache, AndroidAvd, ProjectArtifact, OrphanWorktree }

public enum DevGroup
{
    Unspecified,
    NodeJs,
    Python,
    DotNetJavaRustGo,
    OtherLanguages,
    EditorsAndTestTools,
    ProjectFrontendNode,
    ProjectPython,
    ProjectRust,
    ProjectJavaKotlin,
    AndroidEmulator,
    AiWorkspace,
}

public static class DevGroupInfo
{
    public static IReadOnlyList<DevGroup> GlobalCacheGroups { get; } =
        [DevGroup.NodeJs, DevGroup.Python, DevGroup.DotNetJavaRustGo, DevGroup.OtherLanguages, DevGroup.EditorsAndTestTools];

    public static IReadOnlyList<DevGroup> ProjectGroups { get; } =
        [DevGroup.ProjectFrontendNode, DevGroup.ProjectPython, DevGroup.ProjectRust, DevGroup.ProjectJavaKotlin];

    public static IReadOnlyList<DevGroup> OnDemandGroups { get; } =
        [DevGroup.AndroidEmulator, DevGroup.AiWorkspace];

    public static IReadOnlyList<DevGroup> AllGroups { get; } =
        [.. GlobalCacheGroups, .. ProjectGroups, .. OnDemandGroups];

    public static string Title(DevGroup group) => group switch
    {
        DevGroup.NodeJs => Loc.T("JS / Node", "JS / Node"),
        DevGroup.Python => Loc.T("Python", "Python"),
        DevGroup.DotNetJavaRustGo => Loc.T(".NET / Java / Rust / Go", ".NET / Java / Rust / Go"),
        DevGroup.OtherLanguages => Loc.T("Autres langages", "Other languages"),
        DevGroup.EditorsAndTestTools => Loc.T("Éditeurs et outils de test", "Editors & test tools"),
        DevGroup.ProjectFrontendNode => Loc.T("Frontend / Node", "Frontend / Node"),
        DevGroup.ProjectPython => Loc.T("Python", "Python"),
        DevGroup.ProjectRust => Loc.T("Rust", "Rust"),
        DevGroup.ProjectJavaKotlin => Loc.T("Java / Kotlin", "Java / Kotlin"),
        DevGroup.AndroidEmulator => Loc.T("Émulateurs Android", "Android Emulators"),
        DevGroup.AiWorkspace => Loc.T("Espaces de travail IA", "AI workspaces"),
        _ => Loc.T("Autre", "Other"),
    };

    public static string Description(DevGroup group) => group switch
    {
        DevGroup.NodeJs => "npm · pnpm · Yarn · Bun",
        DevGroup.Python => "pip · uv",
        DevGroup.DotNetJavaRustGo => "NuGet · Gradle · Cargo · Go",
        DevGroup.OtherLanguages => "Composer",
        DevGroup.EditorsAndTestTools => "VS Code · Cursor · JetBrains · Playwright",
        DevGroup.ProjectFrontendNode => "node_modules · Next.js · Nuxt · SvelteKit · Astro · Turbo",
        DevGroup.ProjectPython => ".venv · venv · pytest",
        DevGroup.ProjectRust => "Cargo target",
        DevGroup.ProjectJavaKotlin => "Gradle",
        DevGroup.AndroidEmulator => "AVD",
        DevGroup.AiWorkspace => "Claude · Codex · Cursor",
        _ => "",
    };
}

/// One visual group inside a Dev Tools tab (language/tool heading plus its items).
public sealed class DevItemGroup
{
    public required DevGroup Key { get; init; }
    public required IReadOnlyList<DevItem> Items { get; init; }
    public string Title => DevGroupInfo.Title(Key);
    public string Description => DevGroupInfo.Description(Key);
    public int Count => Items.Count;
    public long Bytes => Items.Sum(i => i.Bytes);
    public string SummaryText => Loc.Format(
        $"{Count} éléments · {ByteFormatter.Format(Bytes)}",
        $"{Count} items · {ByteFormatter.Format(Bytes)}");
}

/// One row in Dev Tools (global cache, Android emulator, project artifact, or
/// orphaned AI worktree). Represents a developer cache, build artifact, Android AVD, or AI worktree.
public sealed partial class DevItem : ObservableObject, IDevSelectableItem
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
    public required SafetyLevel Level { get; init; }
    public required DevSectionKind Section { get; init; }
    public DevGroup Group { get; init; }
    public string? Icon { get; init; }
    public string? ProjectRoot { get; init; }
    public string? ReinstallHint { get; init; }
    public GitWorktreeState GitState { get; init; } = GitWorktreeState.Clean;

    [ObservableProperty] public partial bool IsSelected { get; set; }

    public bool IsSafe => Level == SafetyLevel.Safe;
    internal bool IsInAutomaticCleanup => IsSafe && Section == DevSectionKind.GlobalCache;
    public bool CanSelect => Section != DevSectionKind.OrphanWorktree || GitState == GitWorktreeState.Clean;
    public bool IsProtected => !CanSelect;
    public bool IsSafeBadge => !IsProtected && IsSafe;
    public bool IsCheckBadge => !IsProtected && !IsSafe;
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
    public string GroupTitle => DevGroupInfo.Title(Group);
    public string RevealHint => Loc.T("Afficher dans l'Explorateur", "Show in File Explorer");
    public string ExcludeHint => Loc.T("Exclure des analyses", "Exclude from scans");
    public string SelectLabel => Loc.Format($"Sélectionner {Title}", $"Select {Title}");

    private string? ResolvedIconFile => Services.BrandIconResolver.Resolve(Icon);

    public bool HasIcon => ResolvedIconFile is not null;
    public ImageSource? IconSource => ResolvedIconFile is { } f ? new BitmapImage(new Uri(f)) : null;
    public Visibility IconVisibility => HasIcon ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FallbackIconVisibility => HasIcon ? Visibility.Collapsed : Visibility.Visible;
    public string PrimaryPath => Paths.Count > 0 ? Paths[0] : "";

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Explanation));
        OnPropertyChanged(nameof(SafetyText));
        OnPropertyChanged(nameof(SectionBadge));
        OnPropertyChanged(nameof(GroupTitle));
        OnPropertyChanged(nameof(RevealHint));
        OnPropertyChanged(nameof(ExcludeHint));
        OnPropertyChanged(nameof(SelectLabel));
        OnPropertyChanged(nameof(SizeText));
    }
}
