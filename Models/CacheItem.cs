using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PurgeWin.Utilities;
using PurgeWin.Services;

namespace PurgeWin.Models;

/// Port of CacheItem: one row in App Caches. Duplicate locations for the same
/// catalog entry (several browser profiles, for instance) merge into one row.
public sealed partial class CacheItem : ObservableObject
{
    private CatalogEntry? _entry;
    public required CatalogEntry Entry
    {
        get => _entry!;
        init
        {
            _entry = value;
            if (IsSelected && value is { ManualOnly: true })
                IsSelected = false;
        }
    }
    public required IReadOnlyList<string> Paths { get; init; }
    public required long Bytes { get; init; }
    public required DateTime LastModified { get; init; }
    internal IReadOnlyList<CleanupTargetSize>? CleanupTargets { get; init; }

    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial PermanentSkipReason PermanentRestriction { get; set; }

    partial void OnIsSelectedChanged(bool value)
    {
        if (value && (Entry is { ManualOnly: true } || PermanentRestriction != PermanentSkipReason.None))
            IsSelected = false;
    }

    partial void OnPermanentRestrictionChanged(PermanentSkipReason value)
    {
        if (value != PermanentSkipReason.None && IsSelected) IsSelected = false;
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(PermanentHintText));
        OnPropertyChanged(nameof(PermanentHintVisibility));
        OnPropertyChanged(nameof(SelectLabel));
    }

    public string Id => Entry.Key;
    public string Title => Entry.DisplayName;
    public string Explanation => Entry.Explanation;
    public SafetyLevel Level => Entry.Level;
    public bool IsSafe => Level == SafetyLevel.Safe;
    public bool IsManual => Entry.ManualOnly;
    public bool CanShowCheckBox => CacheLayerPolicy.CanBatchSelect(Entry);
    public bool CanSelect => CanShowCheckBox && PermanentRestriction == PermanentSkipReason.None;
    public string PermanentHintText => PermanentRestriction == PermanentSkipReason.None
        ? "" : PermanentCleanPlanner.Describe(PermanentRestriction);
    public Visibility PermanentHintVisibility => PermanentRestriction == PermanentSkipReason.None
        ? Visibility.Collapsed : Visibility.Visible;
    public bool IsSafeBadge => !Entry.ManualOnly && IsSafe;
    public bool IsCheckBadge => !Entry.ManualOnly && !IsSafe;
    private bool _showSafetyBadge = true;
    public bool ShowSafetyBadge
    {
        get => _showSafetyBadge;
        set
        {
            if (_showSafetyBadge == value) return;
            _showSafetyBadge = value;
            OnPropertyChanged(nameof(ShowSafetyBadge));
            OnPropertyChanged(nameof(SafeBadgeVisibility));
        }
    }
    public Visibility SafeBadgeVisibility => IsSafeBadge && _showSafetyBadge ? Visibility.Visible : Visibility.Collapsed;
    public bool ShowStandardExplanation => !Entry.ManualOnly;
    public string ManualSteps => Entry.ManualSteps;
    public string ManualImpact => Entry.ManualImpact;
    public string ManualWhatLabel => Loc.T("De quoi s'agit-il", "What is this");
    public string ManualStepsLabel => Loc.T("Comment nettoyer", "How to clean");
    public string ManualImpactLabel => Loc.T("Ce que cela affecte", "What it affects");
    public string RevealLabel => Loc.T("Ouvrir l'emplacement", "Open location", "打开位置");
    public string ExcludeLabel => Loc.T("Exclure des analyses", "Exclude from scans", "排除此项");
    public string ExcludeText => Loc.T("Exclure", "Exclude", "排除");
    public string SelectLabel => Loc.Format($"Sélectionner {Title}", $"Select {Title}");
    public string SizeText => Entry.Key == "user-temp"
        ? Loc.T($"{ByteFormatter.Format(Bytes)} détectés", $"{ByteFormatter.Format(Bytes)} scanned", $"扫描到 {ByteFormatter.Format(Bytes)}")
        : ByteFormatter.Format(Bytes);
    public string SafetyText => Entry.ManualOnly
        ? Loc.T("Nettoyage manuel uniquement", "Manual cleanup only") : Level.DisplayName();
    public string PathSummary => Paths.Count switch
    {
        0 => "",
        1 => Paths[0],
        _ => $"{Paths[0]}  (+{Paths.Count - 1})"
    };
    public string PathToolTip => string.Join("\n", Paths);

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Explanation));
        OnPropertyChanged(nameof(ManualSteps));
        OnPropertyChanged(nameof(ManualImpact));
        OnPropertyChanged(nameof(ManualWhatLabel));
        OnPropertyChanged(nameof(ManualStepsLabel));
        OnPropertyChanged(nameof(ManualImpactLabel));
        OnPropertyChanged(nameof(RevealLabel));
        OnPropertyChanged(nameof(ExcludeLabel));
        OnPropertyChanged(nameof(ExcludeText));
        OnPropertyChanged(nameof(SelectLabel));
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(CanShowCheckBox));
        OnPropertyChanged(nameof(PermanentHintText));
        OnPropertyChanged(nameof(PermanentHintVisibility));
        OnPropertyChanged(nameof(SafetyText));
        OnPropertyChanged(nameof(SizeText));
    }

    private string? ResolvedIconFile => Services.BrandIconResolver.Resolve(Entry.Icon);

    public bool HasIcon => ResolvedIconFile is not null;

    public ImageSource? IconSource =>
        ResolvedIconFile is { } file ? new BitmapImage(new Uri(file)) : null;

    public string FallbackGlyph => Entry.Key switch
    {
        "steam-htmlcache" => "\uE774",
        "crash-dumps" => "\uE7BA",
        _ => "\uE8B7",
    };

    public Visibility IconVisibility => HasIcon ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FallbackIconVisibility => HasIcon ? Visibility.Collapsed : Visibility.Visible;
}
