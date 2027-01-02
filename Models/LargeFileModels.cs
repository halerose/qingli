using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using PurgeWin.Utilities;

namespace PurgeWin.Models;

/// Purge for Windows: a personal file, VM bundle, disk image, unfinished
/// download, or local AI model weight found by Large Files.
public sealed partial class LargeFileItem : ObservableObject
{
    public required string FullPath { get; init; }
    private string _nameFr = "";
    private string _folderFr = "";
    private string? _specialLabelFr;
    private string? _specialExplanationFr;
    public required string Name { get => NameEn is { } english ? Loc.T(_nameFr, english) : _nameFr; init => _nameFr = value; }
    public string NameFr => _nameFr;
    public string? NameEn { get; init; }
    public required string FolderDisplay { get => LargeFileDisplay.WithPath(Loc.T(_folderFr, FolderDisplayEn ?? _folderFr), FolderPath); init => _folderFr = value; }
    public string FolderLabel => Loc.T(_folderFr, FolderDisplayEn ?? _folderFr);
    public string FolderDisplayFr => _folderFr;
    public string? FolderDisplayEn { get; init; }
    public string? FolderPath { get; init; }
    public required long Bytes { get; init; }
    public required DateTime LastModified { get; init; }
    public required LargeFileCategory Category { get; init; }
    public string? SpecialLabel
    {
        get
        {
            if (_specialLabelFr is null) return null;
            var english = SpecialLabelEn ?? LargeFileDisplay.LegacySpecialLabelEn(_specialLabelFr);
            return english is null ? _specialLabelFr : Loc.T(_specialLabelFr, english);
        }
        init => _specialLabelFr = value;
    }
    public string? SpecialLabelFr => _specialLabelFr;
    public string? SpecialLabelEn { get; init; }
    public string? SpecialExplanation { get => _specialExplanationFr is null ? null : Loc.T(_specialExplanationFr, SpecialExplanationEn ?? _specialExplanationFr); init => _specialExplanationFr = value; }
    public string? SpecialExplanationFr => _specialExplanationFr;
    public string? SpecialExplanationEn { get; init; }
    public bool IsOneDriveSynced { get; init; }

    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial string? DuplicateGroupId { get; set; }
    [ObservableProperty] public partial bool IsDuplicateKeeper { get; set; }
    [ObservableProperty] public partial int DuplicateGroupCount { get; set; }

    partial void OnDuplicateGroupIdChanged(string? value) => RefreshDuplicateBadge();
    partial void OnIsDuplicateKeeperChanged(bool value) => RefreshDuplicateBadge();
    partial void OnDuplicateGroupCountChanged(int value) => RefreshDuplicateBadge();

    private void RefreshDuplicateBadge()
    {
        OnPropertyChanged(nameof(IsDuplicate));
        OnPropertyChanged(nameof(IsDuplicateWarning));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(DuplicateBadgeVisibility));
        OnPropertyChanged(nameof(NeutralBadgeVisibility));
        OnPropertyChanged(nameof(Subtitle));
    }

    public bool IsDuplicate => !string.IsNullOrEmpty(DuplicateGroupId);
    public bool IsDuplicateWarning => IsDuplicate && !IsDuplicateKeeper;
    public Visibility DuplicateBadgeVisibility => IsDuplicateWarning ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NeutralBadgeVisibility => IsDuplicateWarning ? Visibility.Collapsed : Visibility.Visible;
    public string SizeText => ByteFormatter.Format(Bytes);
    public string AgeText => Loc.T("Modifié ", "Modified ") + RelativeDate.Format(LastModified);
    public string ModifiedLabel => RelativeDate.Format(LastModified);
    public string Subtitle => $"{FolderLabel} · {ModifiedLabel}";

    public string BadgeText
    {
        get
        {
            if (IsDuplicate)
                return IsDuplicateKeeper
                    ? Loc.T("Doublon · À garder", "Duplicate · Keep")
                    : Loc.Format($"Doublon ({DuplicateGroupCount} copies)", $"Duplicate ({DuplicateGroupCount} copies)");
            if (IsOneDriveSynced) return Loc.T("Synchronisé OneDrive", "Synced in OneDrive");
            if (!string.IsNullOrEmpty(SpecialLabel)) return SpecialLabel!;
            return CategoryDisplay(Category);
        }
    }

    public Visibility CloudActionVisibility => IsOneDriveSynced ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SpecialExplanationVisibility => string.IsNullOrWhiteSpace(SpecialExplanation) ? Visibility.Collapsed : Visibility.Visible;
    public string SelectLabel => Loc.Format($"Sélectionner {Name}", $"Select {Name}");
    public string RevealHint => Loc.T("Afficher dans l'Explorateur", "Show in File Explorer");
    public string CloudActionLabel => Loc.T("OneDrive", "OneDrive");
    public string CloudActionHint => Loc.T(
        "Passer en ligne uniquement (libère l'espace sur ce PC sans supprimer de OneDrive)",
        "Make online-only (frees disk space on this PC without deleting from OneDrive)");

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(FolderDisplay));
        OnPropertyChanged(nameof(FolderLabel));
        OnPropertyChanged(nameof(SpecialLabel));
        OnPropertyChanged(nameof(SpecialExplanation));
        OnPropertyChanged(nameof(SpecialExplanationVisibility));
        OnPropertyChanged(nameof(AgeText));
        OnPropertyChanged(nameof(ModifiedLabel));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(SelectLabel));
        OnPropertyChanged(nameof(RevealHint));
        OnPropertyChanged(nameof(CloudActionLabel));
        OnPropertyChanged(nameof(CloudActionHint));
    }

    public string Glyph => LargeFileTypeIcons.GlyphFor(FullPath, Category);
    public Visibility FontGlyphVisibility => LargeFileTypeIcons.IsDatabase(FullPath) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility DatabaseGlyphVisibility => LargeFileTypeIcons.IsDatabase(FullPath) ? Visibility.Visible : Visibility.Collapsed;

    public static string CategoryDisplay(LargeFileCategory cat) => LargeFileCategoryText.Display(cat);
}

/// <summary>Extension-aware line icons for large file rows.</summary>
public static class LargeFileTypeIcons
{
    private static readonly HashSet<string> InstallerExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle",
    };
    private static readonly HashSet<string> MobilePackageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".apk", ".apks", ".aab", ".xapk",
    };
    private static readonly HashSet<string> DatabaseExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".sql", ".db", ".sqlite", ".sqlite3", ".mdb", ".accdb", ".mdf", ".ldf", ".dbf", ".dbschema",
    };
    private static readonly HashSet<string> ScriptExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bat", ".cmd", ".ps1", ".psm1", ".sh", ".vbs",
    };

    public static bool IsDatabase(string fullPath) =>
        DatabaseExtensions.Contains(Path.GetExtension(fullPath));

    public static string GlyphFor(string fullPath, LargeFileCategory category)
    {
        var ext = Path.GetExtension(fullPath);
        if (InstallerExtensions.Contains(ext)) return "\uE7B8";
        if (MobilePackageExtensions.Contains(ext)) return "\uE8EA";
        if (DatabaseExtensions.Contains(ext)) return "\uE8F1";
        if (ScriptExtensions.Contains(ext)) return "\uE756";
        if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase)) return "\uEA90";
        return category switch
        {
            LargeFileCategory.Video => "\uE714",
            LargeFileCategory.Audio => "\uE8D6",
            LargeFileCategory.Image => "\uEB9F",
            LargeFileCategory.Archive => "\uF012",
            LargeFileCategory.Document => "\uE8A5",
            LargeFileCategory.DiskImage => "\uE958",
            LargeFileCategory.VirtualMachine => "\uEDA2",
            LargeFileCategory.AiModel => "\uE945",
            _ => "\uE7C3",
        };
    }
}
