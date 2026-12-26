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

        var selectedKeys = apps.Select(app => app.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selectedPlans = apps.Select(app => ToPlanApp(app, willUninstall: app.CanUninstall)).ToList();
        var otherInstalledPlans = store.InstalledApps
            .Where(app => !selectedKeys.Contains(app.Key))
            .Select(app => ToPlanApp(app, willUninstall: false))
            .ToList();
        var cleanupPlan = UninstallLeftoverRules.PlanCleanup(selectedPlans, otherInstalledPlans);
        var entries = apps.Select((app, index) => (App: app, Plan: cleanupPlan.Apps[index])).ToList();
        long totalBytes = apps.Sum(a => a.TotalBytes);
        int exactFolders = cleanupPlan.CleanableExactLeftoverCount;
        long exactBytes = cleanupPlan.CleanableExactLeftoverBytes;

        var panel = new StackPanel { Spacing = 12, MinWidth = 380, MaxWidth = 420 };

        panel.Children.Add(new TextBlock
        {
            Text = apps.Count == 1
                ? Loc.T(
                    "Purge va désinstaller cette application si possible. Choisissez ci-dessous si les dossiers de données en correspondance exacte éligibles sont aussi nettoyés ; les dossiers à confirmer ne sont jamais supprimés automatiquement et servent seulement à vérifier ou ouvrir leur emplacement.",
                    "Purge will uninstall this application when possible. Choose below whether eligible exact-match data folders are also cleaned; folders marked for confirmation are never deleted automatically and are shown only so you can review them or open their location.")
                : Loc.Format(
                    $"Purge va désinstaller ces {apps.Count} applications à la suite si possible. Choisissez ci-dessous si les dossiers de données en correspondance exacte éligibles sont aussi nettoyés ; les dossiers à confirmer ne sont jamais supprimés automatiquement et servent seulement à vérifier ou ouvrir leur emplacement.",
                    $"Purge will uninstall all {apps.Count} selected applications sequentially when possible. Choose below whether eligible exact-match data folders are also cleaned; folders marked for confirmation are never deleted automatically and are shown only so you can review them or open their location."),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeBrushes.Get("TextSecondary"),
        });

        TextBlock AddLeftoverGroup(StackPanel card, string heading, Brush headingBrush, IReadOnlyList<AppLeftoverItem> leftovers, bool canOpen)
        {
            var group = new StackPanel { Spacing = 3 };
            var headingText = new TextBlock
            {
                Text = heading,
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = headingBrush,
                TextWrapping = TextWrapping.Wrap,
            };
            group.Children.Add(headingText);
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
            return headingText;
        }

        List<AppLeftoverItem> ResolveLeftovers(InstalledAppItem app, IReadOnlyList<UninstallLeftoverCandidate> candidates)
        {
            var resolved = new List<AppLeftoverItem>(candidates.Count);
            foreach (var candidate in candidates)
            {
                var item = app.Leftovers.FirstOrDefault(leftover =>
                    string.Equals(leftover.Path, candidate.Path, StringComparison.OrdinalIgnoreCase));
                if (item is not null) resolved.Add(item);
            }
            return resolved;
        }

        var exactHeadings = new List<(TextBlock Heading, int Count, long Bytes)>();
        var listStack = new StackPanel { Spacing = 8 };
        foreach (var (app, plan) in entries)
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

            if (plan.CleanableExactLeftovers.Count > 0)
            {
                long groupBytes = plan.CleanableExactLeftovers.Sum(l => l.Bytes);
                var heading = AddLeftoverGroup(card,
                    UninstallLeftoverRules.ExactGroupHeading(cleanLeftovers: true, plan.CleanableExactLeftovers.Count, groupBytes),
                    ThemeBrushes.Get("StatusSafeText"),
                    ResolveLeftovers(app, plan.CleanableExactLeftovers),
                    canOpen: false);
                exactHeadings.Add((heading, plan.CleanableExactLeftovers.Count, groupBytes));
            }

            if (plan.ManualLeftovers.Count > 0)
            {
                long groupBytes = plan.ManualLeftovers.Sum(l => l.Bytes);
                AddLeftoverGroup(card,
                    Loc.Format(
                        $"À confirmer · non supprimé automatiquement — à vérifier ou ouvrir l’emplacement ({plan.ManualLeftovers.Count} dossier(s) · {ByteFormatter.Format(groupBytes)})",
                        $"Needs confirmation · not deleted automatically — review or open location ({plan.ManualLeftovers.Count} folder(s) · {ByteFormatter.Format(groupBytes)})"),
                    ThemeBrushes.Get("StatusCheckText"),
                    ResolveLeftovers(app, plan.ManualLeftovers),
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
                    $"Also clean eligible exact-match data folders and matching caches ({exactFolders} folder(s) · {ByteFormatter.Format(exactBytes)})")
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

        var disabledReasonText = new TextBlock
        {
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeBrushes.Get("StatusCheckText"),
            Visibility = Visibility.Collapsed,
        };
        panel.Children.Add(disabledReasonText);

        var title = apps.Count == 1
            ? Loc.Format($"Désinstaller {apps[0].DisplayName} ?", $"Uninstall {apps[0].DisplayName}?")
            : Loc.Format($"Désinstaller {apps.Count} applications ({ByteFormatter.Format(totalBytes)}) ?",
                    $"Uninstall {apps.Count} applications ({ByteFormatter.Format(totalBytes)})?");

        var initialPlan = UninstallLeftoverRules.PlanDialog(selectedPlans, otherInstalledPlans, cleanLeftovers: true);
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = ThemeBrushes.IsDarkTheme() ? ElementTheme.Dark : ElementTheme.Light,
            Title = title,
            Content = panel,
            PrimaryButtonText = apps.Count == 1
                ? Loc.T("Désinstaller et nettoyer", "Uninstall & clean")
                : Loc.Format($"Tout désinstaller ({apps.Count})", $"Uninstall all ({apps.Count})"),
            IsPrimaryButtonEnabled = initialPlan.PrimaryButtonEnabled,
            CloseButtonText = Loc.T("Annuler", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        void ApplyDialogState()
        {
            bool cleanLeftovers = cleanLeftoversCheck.IsChecked == true;
            var plan = UninstallLeftoverRules.PlanDialog(selectedPlans, otherInstalledPlans, cleanLeftovers);
            foreach (var (heading, count, bytes) in exactHeadings)
                heading.Text = UninstallLeftoverRules.ExactGroupHeading(cleanLeftovers, count, bytes);
            dialog.IsPrimaryButtonEnabled = plan.PrimaryButtonEnabled;
            if (plan.DisabledReason == UninstallDialogDisabledReason.None)
            {
                disabledReasonText.Text = "";
                disabledReasonText.Visibility = Visibility.Collapsed;
            }
            else
            {
                disabledReasonText.Text = UninstallLeftoverRules.DisabledReasonText(plan.DisabledReason);
                disabledReasonText.Visibility = Visibility.Visible;
            }
        }

        cleanLeftoversCheck.Checked += (_, _) => ApplyDialogState();
        cleanLeftoversCheck.Unchecked += (_, _) => ApplyDialogState();
        ApplyDialogState();

        if (!ThemeBrushes.IsHighContrast)
            dialog.Style = (Style)Application.Current.Resources["PurgeDialogStyle"];

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;

        await store.UninstallAppsAndCleanAsync(
            apps,
            cleanLeftovers: cleanLeftoversCheck.IsChecked == true,
            preferUnattended: silentCheck.IsChecked == true);
        return true;
    }

    private static UninstallPlanApp ToPlanApp(InstalledAppItem app, bool willUninstall) => new(
        app.Key,
        app.InstallLocation,
        willUninstall,
        app.Leftovers.Select(leftover =>
            new UninstallLeftoverCandidate(leftover.Path, leftover.IsExactMatch, leftover.Bytes)).ToList());
}
