using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.Services;

namespace PurgeWin.Models;

/// Port of CacheItem: one row in App Caches. Duplicate locations for the same
/// catalog entry (several browser profiles, for instance) merge into one row.
public sealed partial class CacheItem : ObservableObject
{
    public required CatalogEntry Entry { get; init; }
    public required IReadOnlyList<string> Paths { get; init; }
    public required long Bytes { get; init; }
    public required DateTime LastModified { get; init; }
    internal IReadOnlyList<CleanupTargetSize>? CleanupTargets { get; init; }

    [ObservableProperty] public partial bool IsSelected { get; set; }

    public string Id => Entry.Key;
    public string Title => Entry.DisplayName;
    public string Explanation => Entry.Explanation;
    public SafetyLevel Level => Entry.Level;
    public bool IsSafe => Level == SafetyLevel.Safe;
    public bool HasStandardBadge => !Entry.ManualOnly;
    public string SizeText => Entry.Key == "user-temp"
        ? Loc.T($"{ByteFormatter.Format(Bytes)} détectés", $"{ByteFormatter.Format(Bytes)} scanned", $"扫描到 {ByteFormatter.Format(Bytes)}")
        : ByteFormatter.Format(Bytes);
    public string SafetyText => Entry.ManualOnly
        ? Loc.T("Nettoyage manuel uniquement", "Manual cleanup only", "仅手动清理") : Level.DisplayName();
    public string PathSummary => Paths.Count == 1 ? Paths[0] : $"{Paths[0]}  (+{Paths.Count - 1})";

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Explanation));
        OnPropertyChanged(nameof(SafetyText));
        OnPropertyChanged(nameof(SizeText));
    }

    private string? ResolvedIconFile => Services.BrandIconResolver.Resolve(Entry.Icon);

    public bool HasIcon => ResolvedIconFile is not null;

    public ImageSource? IconSource =>
        ResolvedIconFile is { } file ? new BitmapImage(new Uri(file)) : null;

    public Visibility IconVisibility => HasIcon ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FallbackIconVisibility => HasIcon ? Visibility.Collapsed : Visibility.Visible;
    public Brush BadgeBgBrush => ThemeBrushes.Get(IsSafe ? "StatusSafeFill" : "StatusCheckFill");
    public Brush BadgeFgBrush => ThemeBrushes.Get(IsSafe ? "StatusSafeText" : "StatusCheckText");
}
