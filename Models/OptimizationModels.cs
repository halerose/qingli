using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PurgeWin.Theme;
using PurgeWin.Utilities;

namespace PurgeWin.Models;

/// <summary>Startup apps grouped by where Windows loads them from.</summary>
public sealed partial class StartupGroupItem : ObservableObject
{
    public required StartupSourceGroup Group { get; init; }
    public ObservableCollection<StartupAppItem> Items { get; } = [];

    public StartupGroupItem()
    {
        Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CountText));
    }

    public string Title => Group switch
    {
        StartupSourceGroup.CurrentUser => Loc.T("Utilisateur actuel", "Current user"),
        StartupSourceGroup.SystemAllUsers => Loc.T("Système / tous les utilisateurs", "System / all users"),
        _ => Loc.T("Store / applications empaquetées", "Store / packaged apps"),
    };

    public string CountText => Items.Count.ToString();
    public Visibility AdminNoteVisibility => StartupSourceGrouping.RequiresAdminNote(Group) ? Visibility.Visible : Visibility.Collapsed;
    public string AdminNoteText => Loc.T("Peut nécessiter des droits administrateur", "May require administrator rights");

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(AdminNoteText));
    }
}

/// <summary>Represents a registered Windows startup application.</summary>
public sealed partial class StartupAppItem : ObservableObject
{
    public required string Id { get; init; }
    public required string ValueName { get; init; }
    public required string DisplayName { get; init; }
    public required string Publisher { get; init; }
    public required string Command { get; init; }
    public string? ExecutablePath { get; init; }
    public string? IconPath { get; init; }
    public byte[]? PackagedIcon { get; init; }
    public string? PackageFamilyName { get; init; }
    public string? PackageIdentifier { get; init; }
    public required StartupSourceKind SourceKind { get; init; }
    public required bool CanToggle { get; init; }
    public bool RequiresElevation { get; init; }
    public bool HasKnownState { get; init; } = true;

    [ObservableProperty] public partial bool IsEnabled { get; set; }

    private ImageSource? _cachedIcon;
    private bool _iconLoadFailed;
    public ImageSource? IconSource
    {
        get
        {
            if (_cachedIcon is not null || _iconLoadFailed) return _cachedIcon;
            try
            {
                if (PackagedIcon is { Length: > 0 } icon)
                {
                    using var bytes = new MemoryStream(icon, writable: false);
                    using var stream = bytes.AsRandomAccessStream();
                    var image = new BitmapImage();
                    image.SetSource(stream);
                    _cachedIcon = image;
                }
                else if (!string.IsNullOrEmpty(IconPath) && File.Exists(IconPath))
                {
                    _cachedIcon = new BitmapImage(new Uri(IconPath));
                }
            }
            catch { _iconLoadFailed = true; }
            return _cachedIcon;
        }
    }

    public bool IsPurgeSelf => string.Equals(DisplayName.Trim(), "Purge", StringComparison.OrdinalIgnoreCase)
        || ReferencesPurgeExecutable(ExecutablePath) || ReferencesPurgeExecutable(Command);

    private static bool ReferencesPurgeExecutable(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.Trim();
        if (text.StartsWith('"'))
        {
            int end = text.IndexOf('"', 1);
            if (end > 1) text = text[1..end];
        }
        else
        {
            int exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exe > 0) text = text[..(exe + 4)];
        }
        return string.Equals(Path.GetFileName(text), "Purge.exe", StringComparison.OrdinalIgnoreCase);
    }

    public bool HasIcon => IconSource is not null;
    public Visibility IconVisibility => !IsPurgeSelf && HasIcon ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FallbackIconVisibility => !IsPurgeSelf && !HasIcon ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PurgeBrandVisibility => IsPurgeSelf ? Visibility.Visible : Visibility.Collapsed;
    public bool IsPackagedTask => SourceKind == StartupSourceKind.PackagedTask;
    public string? RevealPath => SourceKind is StartupSourceKind.UserStartupFolder or StartupSourceKind.CommonStartupFolder
        ? Command
        : ExecutablePath;
    public Visibility RevealVisibility => IsPackagedTask ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ToggleActionsVisibility => !IsPackagedTask || CanToggle ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PackagedActionVisibility => IsPackagedTask && !CanToggle ? Visibility.Visible : Visibility.Collapsed;
    public string StartupSettingsLabel => Loc.T("Paramètres de démarrage de Windows", "Windows startup settings");
    public string RevealLabel => Loc.T("Afficher dans l’Explorateur", "Show in Explorer");
    public string RevealAccessibleName => Loc.Format($"Afficher {DisplayName} dans l’Explorateur", $"Show {DisplayName} in Explorer");

    public string SourceBadgeText => SourceKind switch
    {
        StartupSourceKind.CurrentUserRun => Loc.T("Registre", "Registry", "注册表"),
        StartupSourceKind.UserStartupFolder => Loc.T("Dossier Démarrage", "Startup Folder"),
        StartupSourceKind.CommonStartupFolder => Loc.T("Dossier Système", "System Folder"),
        StartupSourceKind.PackagedTask => Loc.T("Application empaquetée", "Packaged app"),
        _ => Loc.T("Registre (Système)", "Registry (System)"),
    };

    public string StatusBadgeText => !HasKnownState
        ? Loc.T("État inconnu", "Status unknown")
        : IsEnabled
            ? Loc.T("Actif au démarrage", "Enabled at login")
            : Loc.T("Désactivé", "Disabled");
    public Visibility StatusBadgeVisibility => !HasKnownState || !IsEnabled ? Visibility.Visible : Visibility.Collapsed;

    public Brush StatusFgBrush => !HasKnownState
        ? ThemeBrushes.Get("StatusCheckText")
        : ThemeBrushes.Get("InfoIconInk");

    public string Subtitle
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Publisher)) return Publisher.Trim();
            string? file = string.IsNullOrWhiteSpace(ExecutablePath) ? null : Path.GetFileName(ExecutablePath);
            if (string.IsNullOrWhiteSpace(file) && !string.IsNullOrWhiteSpace(Command))
                file = Path.GetFileName(Command);
            return string.IsNullOrWhiteSpace(file) ? DisplayName : file;
        }
    }
    public Visibility SubtitleVisibility => string.Equals(Subtitle.Trim(), DisplayName.Trim(), StringComparison.OrdinalIgnoreCase)
        ? Visibility.Collapsed : Visibility.Visible;

    public string DetailTooltip
    {
        get
        {
            var lines = new List<string> { DisplayName };
            if (!string.IsNullOrWhiteSpace(Publisher)) lines.Add(Publisher.Trim());
            lines.Add(SourceBadgeText);
            if (!string.IsNullOrWhiteSpace(PackageIdentifier))
                lines.Add(Loc.T("Paquet : ", "Package: ", "包标识：") + PackageIdentifier);
            else
            {
                if (!string.IsNullOrWhiteSpace(ValueName)
                    && !string.Equals(ValueName, DisplayName, StringComparison.OrdinalIgnoreCase))
                    lines.Add(Loc.T("Identifiant : ", "Identifier: ", "标识：") + ValueName);
                if (!string.IsNullOrWhiteSpace(Command))
                    lines.Add(Command);
            }
            if (!string.IsNullOrWhiteSpace(ExecutablePath)
                && !string.Equals(ExecutablePath, Command, StringComparison.OrdinalIgnoreCase))
                lines.Add(ExecutablePath);
            return string.Join("\n", lines);
        }
    }

    public string ToggleTooltip => RequiresElevation
        ? Loc.T("Windows demandera une autorisation administrateur pour cette modification",
                "Windows will request administrator permission for this change")
        : Loc.T("Activer ou désactiver au démarrage de Windows (réversible, rien n'est supprimé)",
                "Enable or disable at Windows login (reversible; nothing is deleted)");

    partial void OnIsEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(StatusBadgeVisibility));
        OnPropertyChanged(nameof(StatusFgBrush));
    }

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(SourceBadgeText));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(StatusBadgeVisibility));
        OnPropertyChanged(nameof(StatusFgBrush));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(SubtitleVisibility));
        OnPropertyChanged(nameof(DetailTooltip));
        OnPropertyChanged(nameof(ToggleTooltip));
        OnPropertyChanged(nameof(StartupSettingsLabel));
        OnPropertyChanged(nameof(RevealLabel));
        OnPropertyChanged(nameof(RevealAccessibleName));
    }
}

/// <summary>Safe, non-destructive 1-click system maintenance operation.</summary>
public sealed partial class MaintenanceTaskItem : ObservableObject
{
    public required string Id { get; init; }
    public required string Glyph { get; init; }
    public required string TitleFr { get; init; }
    public required string TitleEn { get; init; }
    public required string DescriptionFr { get; init; }
    public required string DescriptionEn { get; init; }

    [ObservableProperty] public partial bool IsSelected { get; set; } = true;
    [ObservableProperty] public partial bool IsRunning { get; set; }
    [ObservableProperty] public partial bool LastSucceeded { get; set; } = true;
    [ObservableProperty] public partial string LastResultFr { get; set; } = "";
    [ObservableProperty] public partial string LastResultEn { get; set; } = "";
    [ObservableProperty] public partial string LastResultZh { get; set; } = "";

    public string Title => Loc.T(TitleFr, TitleEn);
    public string Description => Loc.T(DescriptionFr, DescriptionEn);
    public string StatusText => Loc.T(LastResultFr, LastResultEn,
        string.IsNullOrEmpty(LastResultZh) ? LastResultEn : LastResultZh);
    public Visibility StatusVisibility => string.IsNullOrEmpty(StatusText) ? Visibility.Collapsed : Visibility.Visible;
    public Brush StatusBgBrush => ThemeBrushes.Get(LastSucceeded ? "StatusSafeFill" : "StatusDangerFill");
    public Brush StatusFgBrush => ThemeBrushes.Get(LastSucceeded ? "StatusSafeText" : "StatusDangerText");
    public string RunButtonText => IsRunning
        ? Loc.T("En cours…", "Running…")
        : Loc.T("Exécuter", "Run");
    public string RunButtonAccessibleName => IsRunning
        ? Loc.Format($"Exécution de {Title} en cours…", $"Running {Title}…")
        : Loc.Format($"Exécuter {Title}", $"Run {Title}");
    public bool CanRun => !IsRunning;

    public Brush IconBgBrush => ThemeBrushes.Get("StatusSafeFill");
    public Brush IconFgBrush => ThemeBrushes.Get("StatusSafeText");

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(RunButtonText));
        OnPropertyChanged(nameof(RunButtonAccessibleName));
        OnPropertyChanged(nameof(CanRun));
    }

    partial void OnLastSucceededChanged(bool value)
    {
        OnPropertyChanged(nameof(StatusBgBrush));
        OnPropertyChanged(nameof(StatusFgBrush));
    }

    partial void OnLastResultFrChanged(string value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusVisibility));
    }

    partial void OnLastResultEnChanged(string value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusVisibility));
    }

    partial void OnLastResultZhChanged(string value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusVisibility));
    }

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusVisibility));
        OnPropertyChanged(nameof(StatusBgBrush));
        OnPropertyChanged(nameof(StatusFgBrush));
        OnPropertyChanged(nameof(RunButtonText));
        OnPropertyChanged(nameof(RunButtonAccessibleName));
        OnPropertyChanged(nameof(IconBgBrush));
        OnPropertyChanged(nameof(IconFgBrush));
    }
}
