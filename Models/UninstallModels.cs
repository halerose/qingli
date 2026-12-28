using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PurgeWin.Theme;
using PurgeWin.Utilities;

namespace PurgeWin.Models;

public enum UninstallerSubTab { InstalledApps, Leftovers, CliTools }
public enum AppSortOption { Largest, Smallest, NameAZ }

/// One associated leftover folder for an installed app (AppData\Local,
/// AppData\Roaming, ProgramData, Temp). Exact matches arrive checked; looser
/// name-only matches arrive unchecked for the user to confirm.
public sealed partial class AppLeftoverItem : ObservableObject
{
    public required string Path { get; init; }
    public required string ScopeLabel { get; init; }
    public required long Bytes { get; init; }
    public required bool IsExactMatch { get; init; }

    [ObservableProperty] public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value)
    {
        OnPropertyChanged(nameof(CardBorderBrush));
    }

    public Brush CardBorderBrush => ThemeBrushes.Get(IsSelected ? "ActionPrimary" : "BorderSubtle");

    public string SizeText => ByteFormatter.Format(Bytes);
    public string MatchBadge => IsExactMatch
        ? Loc.T("Correspondance exacte", "Exact match")
        : Loc.T("À confirmer", "Needs confirmation");

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(MatchBadge));
        OnPropertyChanged(nameof(SizeText));
    }

    public void RefreshTheme() => OnPropertyChanged(nameof(CardBorderBrush));
}

/// Purge for Windows:.
public sealed partial class InstalledAppItem : ObservableObject
{
    public required string Key { get; init; }
    public required string DisplayName { get; init; }
    public required string Publisher { get; init; }
    public required string DisplayVersion { get; init; }
    public string? InstallLocation { get; init; }
    public string? UninstallString { get; init; }
    public string? QuietUninstallString { get; init; }
    public bool IsWindowsInstaller { get; init; }
    public string? DisplayIcon { get; init; }
    public byte[]? IconBytes { get; init; }
    private ImageSource? _cachedIconSource;
    public ImageSource? IconSource
    {
        get
        {
            if (_cachedIconSource == null && IconBytes is { Length: > 0 } data)
            {
                try
                {
                    using var bytes = new MemoryStream(data, writable: false);
                    using var stream = bytes.AsRandomAccessStream();
                    var image = new BitmapImage();
                    image.SetSource(stream);
                    _cachedIconSource = image;
                }
                catch { }
            }
            return _cachedIconSource;
        }
    }
    public bool HasIcon => IconSource is not null;
    public Visibility IconVisibility => HasIcon ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FallbackIconVisibility => HasIcon ? Visibility.Collapsed : Visibility.Visible;
    public bool CanUninstall { get; init; } = true;
    public UninstallBlockReason BlockReason { get; init; } = UninstallBlockReason.None;
    private UninstallBlockReason EffectiveBlockReason => BlockReason != UninstallBlockReason.None ? BlockReason
        : CanUninstall ? UninstallBlockReason.None : UninstallBlockReason.NoUninstaller;
    public string UninstallHint => UninstallLeftoverRules.UninstallHintText(EffectiveBlockReason);
    public string UninstallActionText => Loc.T("Désinstaller", "Uninstall");
    public string UninstallAccessibleName => Loc.Format($"Désinstaller {DisplayName}", $"Uninstall {DisplayName}");
    public string SelectLabel => Loc.Format($"Sélectionner {DisplayName}", $"Select {DisplayName}");
    public required long AppBytes { get; init; }
    public required List<AppLeftoverItem> Leftovers { get; init; }

    public UninstallPlanApp ToPlanApp(bool willUninstall) => new(
        Key,
        InstallLocation,
        willUninstall,
        Leftovers.Select(leftover =>
            new UninstallLeftoverCandidate(leftover.Path, leftover.IsExactMatch, leftover.Bytes)).ToList(),
        DisplayName,
        BlockReason);

    [ObservableProperty] public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value)
    {
        OnPropertyChanged(nameof(CardBorderBrush));
        OnPropertyChanged(nameof(CardBackgroundBrush));
    }

    public Brush CardBorderBrush => ThemeBrushes.Get(IsSelected ? "ActionPrimary" : "BorderSubtle");
    public Brush CardBackgroundBrush => ThemeBrushes.Get(IsSelected ? "SurfaceRaised" : "SurfaceCard");

    public long LeftoverBytes => Leftovers.Sum(l => l.Bytes);
    public long TotalBytes => AppBytes + LeftoverBytes;
    public LeftoverSplitCounts LeftoverSplit => UninstallLeftoverRules.Count(Leftovers.Select(l => l.IsExactMatch));
    public string TotalSizeText => ByteFormatter.Format(TotalBytes);
    public string LeftoverCountsText
    {
        get
        {
            var split = LeftoverSplit;
            return Loc.Format(
                $"Exact : {split.ExactMatch} · à confirmer : {split.NeedsConfirmation}",
                $"Exact: {split.ExactMatch} · confirm: {split.NeedsConfirmation}");
        }
    }
    public Visibility LeftoverCountsVisibility => LeftoverSplit.Total > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string Subtitle
    {
        get
        {
            var pub = string.IsNullOrWhiteSpace(Publisher)
                ? Loc.T("Application installée", "Installed app")
                : Publisher;
            var split = LeftoverSplit;
            return split.Total > 0
                ? Loc.Format(
                    $"{pub} · correspondance exacte : {split.ExactMatch} · à confirmer : {split.NeedsConfirmation}",
                    $"{pub} · exact match: {split.ExactMatch} · needs confirmation: {split.NeedsConfirmation}")
                : pub;
        }
    }

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(UninstallHint));
        OnPropertyChanged(nameof(UninstallActionText));
        OnPropertyChanged(nameof(UninstallAccessibleName));
        OnPropertyChanged(nameof(SelectLabel));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(TotalSizeText));
        OnPropertyChanged(nameof(LeftoverCountsText));
        OnPropertyChanged(nameof(LeftoverCountsVisibility));
        foreach (var leftover in Leftovers) leftover.RefreshLocalizedText();
    }

    public void RefreshTheme()
    {
        OnPropertyChanged(nameof(CardBorderBrush));
        OnPropertyChanged(nameof(CardBackgroundBrush));
        foreach (var leftover in Leftovers) leftover.RefreshTheme();
    }
}

/// Port of OrphanLeftoverScanner findings: folders in AppData\Local or
/// AppData\Roaming that no longer match any installed app.
public sealed partial class OrphanLeftoverItem : ObservableObject
{
    public required string FolderName { get; init; }
    public required string FullPath { get; init; }
    public required string LocationKind { get; init; }
    public required long Bytes { get; init; }
    public required DateTime LastModified { get; init; }

    /// Reserved for the optional stage-three AI review. Always null for now.
    public string? MatchEvidence { get; set; }
    public string? AiVerdict { get; set; }
    public double? AiConfidence { get; set; }

    [ObservableProperty] public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value)
    {
        OnPropertyChanged(nameof(CardBorderBrush));
    }

    public Brush CardBorderBrush => ThemeBrushes.Get(IsSelected ? "ActionPrimary" : "BorderSubtle");

    public string SizeText => ByteFormatter.Format(Bytes);
    public string BadgeText => Loc.T("Résidu possible · à vérifier", "Possible leftover · check first");
    public string ModifiedText => Loc.T("Modifié ", "Modified ") + RelativeDate.Format(LastModified);
    public string EvidenceText => Loc.T(
        "Dossier de niveau supérieur inchangé depuis plus de 30 jours (les fichiers internes peuvent être plus récents) · aucune application installée correspondante · taille ≥ 512 Ko · vérifiez la date de modification récente et le contenu avant de supprimer",
        "Top-level folder unchanged for 30+ days (internal files may be newer) · no matching installed app · size ≥ 512 KB · check recent modification time and contents before deleting");
    public string SelectLabel => Loc.Format($"Sélectionner {FolderName}", $"Select {FolderName}");
    public string RevealLabel => Loc.Format($"Ouvrir l’emplacement de {FolderName}", $"Open location of {FolderName}");

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(ModifiedText));
        OnPropertyChanged(nameof(EvidenceText));
        OnPropertyChanged(nameof(SelectLabel));
        OnPropertyChanged(nameof(RevealLabel));
        OnPropertyChanged(nameof(SizeText));
    }

    public void RefreshTheme() => OnPropertyChanged(nameof(CardBorderBrush));
}

/// Purge for Windows:.
public sealed partial class CliToolItem : ObservableObject
{
    public required string Name { get; init; }
    public required string Manager { get; init; }
    public required string Path { get; init; }
    public required long Bytes { get; init; }
    public string? UninstallCommand { get; init; }

    [ObservableProperty] public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value)
    {
        OnPropertyChanged(nameof(CardBorderBrush));
    }

    public Brush CardBorderBrush => ThemeBrushes.Get(IsSelected ? "ActionPrimary" : "BorderSubtle");

    public string SizeText => ByteFormatter.Format(Bytes);
    public string Subtitle => $"{Manager} · {Path}";
    public string SelectLabel => Loc.Format($"Sélectionner {Name}", $"Select {Name}");
    public string RevealLabel => Loc.Format($"Ouvrir l’emplacement de {Name}", $"Open location of {Name}");

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(SelectLabel));
        OnPropertyChanged(nameof(RevealLabel));
    }

    public void RefreshTheme() => OnPropertyChanged(nameof(CardBorderBrush));
}
