using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PurgeWin.Models;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

/// <summary>
/// Confirmation dialog for single or multi-app batch uninstallation. Only
/// exact-match AppData leftovers are cleaned automatically; looser matches are
/// shown separately for manual review or opening their location.
/// </summary>
public static class UninstallReviewDialog
{
    public static Task<bool> ShowAsync(XamlRoot xamlRoot, InstalledAppItem app, PurgeStore store) =>
        ShowBatchAsync(xamlRoot, [app], store);

    public static async Task<bool> ShowBatchAsync(
        XamlRoot xamlRoot, IReadOnlyList<InstalledAppItem> apps, PurgeStore store)
    {
        if (xamlRoot is null || apps.Count == 0) return false;

        var entries = apps
            .Select(app => (App: app, Split: UninstallLeftoverRules.Partition(app.Leftovers, leftover => leftover.IsExactMatch)))
            .ToList();
        long totalBytes = apps.Sum(a => a.TotalBytes);
        int exactFolders = entries.Sum(e => e.Split.ExactMatches.Count);
        long exactBytes = entries.Sum(e => e.Split.ExactMatches.Sum(l => l.Bytes));
        bool anyCanUninstall = apps.Any(a => a.CanUninstall);

        var panel = new StackPanel { Spacing = 12, MinWidth = 380, MaxWidth = 420 };

        panel.Children.Add(new TextBlock
        {
            Text = apps.Count == 1
                ? Loc.T(
                    "Purge va désinstaller cette application. Après la désinstallation, seuls les dossiers de données en correspondance exacte sont nettoyés automatiquement ; les dossiers à confirmer ne sont pas supprimés et servent seulement à vérifier ou ouvrir leur emplacement.",
                    "Purge will uninstall this application. After uninstallation, only exactly matched data folders are cleaned automatically; folders marked for confirmation are not deleted and are shown only so you can review them or open their location.")
                : Loc.Format(
                    $"Purge va désinstaller ces {apps.Count} applications à la suite. Après la désinstallation, seuls les dossiers de données en correspondance exacte sont nettoyés automatiquement ; les dossiers à confirmer ne sont pas supprimés et servent seulement à vérifier ou ouvrir leur emplacement.",
                    $"Purge will uninstall all {apps.Count} selected applications sequentially. After uninstallation, only exactly matched data folders are cleaned automatically; folders marked for confirmation are not deleted and are shown only so you can review them or open their location."),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeBrushes.Get("TextSecondary"),
        });

        void AddLeftoverGroup(StackPanel card, string heading, Brush headingBrush, IReadOnlyList<AppLeftoverItem> leftovers, bool canOpen)
        {
            var group = new StackPanel { Spacing = 3 };
            group.Children.Add(new TextBlock
            {
                Text = heading,
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = headingBrush,
                TextWrapping = TextWrapping.Wrap,
            });
            foreach (var leftover in leftovers)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var pathText = new TextBlock
                {
                    Text = $"{leftover.ScopeLabel} · {leftover.Path}",
                    FontSize = 11,
                    Foreground = ThemeBrushes.Get("TextSecondary"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                ToolTipService.SetToolTip(pathText, leftover.Path);
                Grid.SetColumn(pathText, 0);
                row.Children.Add(pathText);

                var sizeText = new TextBlock
                {
                    Text = leftover.SizeText,
                    FontSize = 11,
                    Foreground = ThemeBrushes.Get("TextTertiary"),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(sizeText, 1);
                row.Children.Add(sizeText);

                if (canOpen)
                {
                    var path = leftover.Path;
                    var openButton = new Button
                    {
                        Content = Loc.T("Ouvrir l’emplacement", "Open location"),
                        FontSize = 11,
                        Padding = new Thickness(8, 2, 8, 2),
                        MinHeight = 0,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    AutomationProperties.SetName(openButton, Loc.Format($"Ouvrir l’emplacement de {path}", $"Open location of {path}"));
                    openButton.Click += (_, _) =>
                    {
                        if (Directory.Exists(path)) ExplorerReveal.Show(path);
                    };
                    Grid.SetColumn(openButton, 2);
                    row.Children.Add(openButton);
                }

                group.Children.Add(row);
            }
            card.Children.Add(group);
        }

        var listStack = new StackPanel { Spacing = 8 };
        foreach (var (app, split) in entries)
        {
            var card = new StackPanel { Spacing = 6 };

            var header = new Grid { ColumnSpacing = 10 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new TextBlock
            {
                Text = app.DisplayName,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            var headerSize = new TextBlock
            {
                Text = app.TotalSizeText,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeBrushes.Get("TextSecondary"),
            };
            Grid.SetColumn(headerSize, 1);
            header.Children.Add(headerSize);
            card.Children.Add(header);

            if (split.ExactMatches.Count > 0)
            {
                long groupBytes = split.ExactMatches.Sum(l => l.Bytes);
                AddLeftoverGroup(card,
                    Loc.Format(
                        $"Correspondance exacte · nettoyé automatiquement après désinstallation ({split.ExactMatches.Count} dossier(s) · {ByteFormatter.Format(groupBytes)})",
                        $"Exact match · cleaned automatically after uninstall ({split.ExactMatches.Count} folder(s) · {ByteFormatter.Format(groupBytes)})"),
                    ThemeBrushes.Get("StatusSafeText"),
                    split.ExactMatches,
                    canOpen: false);
            }

            if (split.NeedsConfirmation.Count > 0)
            {
                long groupBytes = split.NeedsConfirmation.Sum(l => l.Bytes);
                AddLeftoverGroup(card,
                    Loc.Format(
                        $"À confirmer · non supprimé automatiquement — à vérifier ou ouvrir l’emplacement ({split.NeedsConfirmation.Count} dossier(s) · {ByteFormatter.Format(groupBytes)})",
                        $"Needs confirmation · not deleted automatically — review or open location ({split.NeedsConfirmation.Count} folder(s) · {ByteFormatter.Format(groupBytes)})"),
                    ThemeBrushes.Get("StatusCheckText"),
                    split.NeedsConfirmation,
                    canOpen: true);
            }

            listStack.Children.Add(new Border
            {
                Background = ThemeBrushes.Get("FillSecondary"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 8),
                Child = card,
            });
        }

        panel.Children.Add(new ScrollViewer
        {
            MaxHeight = 280,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = listStack,
        });

        var cleanLeftoversCheck = new CheckBox
        {
            IsChecked = true,
            Content = exactFolders > 0
                ? Loc.Format(
                    $"Nettoyer aussi les dossiers de données en correspondance exacte et les caches correspondants ({exactFolders} dossier(s) · {ByteFormatter.Format(exactBytes)})",
                    $"Also clean exact-match data folders and matching caches ({exactFolders} folder(s) · {ByteFormatter.Format(exactBytes)})")
                : Loc.T(
                    "Nettoyer aussi les caches correspondants après la désinstallation",
                    "Also clean matching caches after uninstall"),
            FontSize = 12,
        };
        AutomationProperties.SetName(cleanLeftoversCheck, cleanLeftoversCheck.Content?.ToString() ?? "");
        panel.Children.Add(cleanLeftoversCheck);

        var silentCheck = new CheckBox
        {
            IsChecked = true,
            Content = Loc.T(
                "Désinstallation automatique sans intervention (mode silencieux si supporté)",
                "Unattended automatic uninstallation (silent mode when supported)"),
            FontSize = 12,
        };
        panel.Children.Add(silentCheck);

        var title = apps.Count == 1
            ? Loc.Format($"Désinstaller {apps[0].DisplayName} ?", $"Uninstall {apps[0].DisplayName}?")
            : Loc.Format($"Désinstaller {apps.Count} applications ({ByteFormatter.Format(totalBytes)}) ?",
                    $"Uninstall {apps.Count} applications ({ByteFormatter.Format(totalBytes)})?");

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = ThemeBrushes.IsDarkTheme() ? ElementTheme.Dark : ElementTheme.Light,
            Title = title,
            Content = panel,
            PrimaryButtonText = apps.Count == 1
                ? Loc.T("Désinstaller et nettoyer", "Uninstall & clean")
                : Loc.Format($"Tout désinstaller ({apps.Count})", $"Uninstall all ({apps.Count})"),
            IsPrimaryButtonEnabled = anyCanUninstall || exactFolders > 0,
            CloseButtonText = Loc.T("Annuler", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (!ThemeBrushes.IsHighContrast)
            dialog.Style = (Style)Application.Current.Resources["PurgeDialogStyle"];

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;

        await store.UninstallAppsAndCleanAsync(
            apps,
            cleanLeftovers: cleanLeftoversCheck.IsChecked == true,
            preferUnattended: silentCheck.IsChecked == true);
        return true;
    }
}
