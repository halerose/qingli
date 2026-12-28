using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PurgeWin.Models;
using PurgeWin.Services;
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
    private static bool _reviewOpen;

    public static Task<bool> ShowAsync(XamlRoot xamlRoot, InstalledAppItem app, PurgeStore store) =>
        ShowBatchAsync(xamlRoot, [app], store);

    public static async Task<bool> ShowBatchAsync(
        XamlRoot xamlRoot, IReadOnlyList<InstalledAppItem> apps, PurgeStore store)
    {
        if (_reviewOpen || xamlRoot is null || apps.Count == 0 || !store.CanOpenUninstallReview(apps))
            return false;
        // Preparing the protection index is asynchronous, before the modal dialog owns input.
        _reviewOpen = true;
        try { return await ReviewAsync(xamlRoot, apps, store); }
        finally { _reviewOpen = false; }
    }

    private static async Task<bool> ReviewAsync(
        XamlRoot xamlRoot, IReadOnlyList<InstalledAppItem> apps, PurgeStore store)
    {
        using var guard = new ConfirmationGuard(store, () => store.CanOpenUninstallReview(apps)
            && apps.All(app => store.InstalledApps.Any(current =>
                string.Equals(current.Key, app.Key, StringComparison.OrdinalIgnoreCase))));
        guard.Watch(store.InstalledApps, selections: true);
        var selectedPlans = apps.Select(app => app.ToPlanApp(willUninstall: app.CanUninstall)).ToList();
        var cleanupPlan = await store.BuildUninstallCleanupPlanAsync(apps);
        if (cleanupPlan is null || !guard.IsValid()) return false;
        var reviewTargets = PurgeStore.UninstallAdmissionTargetPaths(apps, cleanupPlan);
        var reviewCategories = new List<CleanCategory> { CleanCategory.Uninstaller };
        if (cleanupPlan.CleanableCaches.Count > 0) reviewCategories.Add(CleanCategory.AppCaches);
        var frozenVolumes = PurgeStore.IsExternalUninstallBatch(apps) ? store.ScopeVolumeIdentities() : null;
        using var reviewGuard = frozenVolumes is not null
            ? new ConfirmationGuard(store, () => store.CanOpenUninstallReview(apps, cleanupPlan)
                && apps.All(app => store.InstalledApps.Any(current =>
                    string.Equals(current.Key, app.Key, StringComparison.OrdinalIgnoreCase))),
                frozenVolumes, reviewCategories, reviewTargets)
            : new ConfirmationGuard(store, () => store.CanOpenUninstallReview(apps, cleanupPlan)
                && apps.All(app => store.InstalledApps.Any(current =>
                    string.Equals(current.Key, app.Key, StringComparison.OrdinalIgnoreCase))),
                reviewTargets, reviewCategories);
        reviewGuard.Watch(store.InstalledApps, selections: true);
        if (!reviewGuard.IsValid()) return false;
        var entries = apps.Select((app, index) => (App: app, Plan: cleanupPlan.Apps[index])).ToList();
        long totalBytes = apps.Sum(a => a.TotalBytes);
        int plannedItemCount = cleanupPlan.CleanableExactLeftoverCount
            + cleanupPlan.CleanableCacheCount
            + cleanupPlan.Apps.Count(app => app.CleanableInstallLocation is not null);
        long plannedBytes = cleanupPlan.CleanableExactLeftoverBytes + cleanupPlan.CleanableCacheBytes
            + entries.Where(entry => entry.Plan.CleanableInstallLocation is not null).Sum(entry => entry.App.AppBytes);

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
        var installHeadings = new List<TextBlock>();
        var cacheHeadings = new List<(TextBlock Heading, int Count, long Bytes)>();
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

            var cleanableInstallLocation = plan.CleanableInstallLocation;
            if (!string.IsNullOrWhiteSpace(cleanableInstallLocation))
            {
                var group = new StackPanel { Spacing = 3 };
                var headingText = new TextBlock
                {
                    Text = UninstallLeftoverRules.InstallDirectoryGroupHeading(cleanLeftovers: true),
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = ThemeBrushes.Get("StatusSafeText"),
                    TextWrapping = TextWrapping.Wrap,
                };
                group.Children.Add(headingText);
                var pathText = new TextBlock
                {
                    Text = cleanableInstallLocation,
                    FontSize = 11,
                    Foreground = ThemeBrushes.Get("TextSecondary"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                ToolTipService.SetToolTip(pathText, cleanableInstallLocation);
                group.Children.Add(pathText);
                card.Children.Add(group);
                installHeadings.Add(headingText);
            }

            if (plan.CleanableCaches.Count > 0)
            {
                long groupBytes = plan.CleanableCaches.Sum(cache => cache.Bytes);
                var group = new StackPanel { Spacing = 3 };
                var headingText = new TextBlock
                {
                    Text = UninstallLeftoverRules.CacheGroupHeading(cleanLeftovers: true, plan.CleanableCaches.Count, groupBytes),
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = ThemeBrushes.Get("StatusSafeText"),
                    TextWrapping = TextWrapping.Wrap,
                };
                group.Children.Add(headingText);
                foreach (var cache in plan.CleanableCaches)
                {
                    var row = new Grid { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    string pathSummary = cache.Targets.Count == 0 ? ""
                        : cache.Targets.Count == 1 ? cache.Targets[0]
                        : $"{cache.Targets[0]}  (+{cache.Targets.Count - 1})";
                    var text = new TextBlock
                    {
                        Text = pathSummary.Length == 0 ? cache.Title : $"{cache.Title} · {pathSummary}",
                        FontSize = 11,
                        Foreground = ThemeBrushes.Get("TextSecondary"),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    ToolTipService.SetToolTip(text, cache.Targets.Count == 0 ? cache.Title : $"{cache.Title}\n{string.Join("\n", cache.Targets)}");
                    Grid.SetColumn(text, 0);
                    row.Children.Add(text);
                    var sizeText = new TextBlock
                    {
                        Text = ByteFormatter.Format(cache.Bytes),
                        FontSize = 11,
                        Foreground = ThemeBrushes.Get("TextTertiary"),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetColumn(sizeText, 1);
                    row.Children.Add(sizeText);
                    group.Children.Add(row);
                }
                card.Children.Add(group);
                cacheHeadings.Add((headingText, plan.CleanableCaches.Count, groupBytes));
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
            Content = plannedItemCount > 0
                ? Loc.Format(
                    $"Nettoyer aussi les dossiers de données en correspondance exacte, les dossiers d’installation résiduels et les caches correspondants répertoriés ({plannedItemCount} élément(s) · {ByteFormatter.Format(plannedBytes)})",
                    $"Also clean the listed exact-match data folders, residual install directories, and matching caches ({plannedItemCount} item(s) · {ByteFormatter.Format(plannedBytes)})")
                : Loc.T(
                    "Nettoyer aussi les dossiers de données en correspondance exacte, les dossiers d’installation résiduels et les caches correspondants",
                    "Also clean the listed exact-match data folders, residual install directories, and matching caches"),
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

        var initialPlan = UninstallLeftoverRules.PlanDialog(cleanupPlan, selectedPlans, cleanLeftovers: true);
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
            var plan = UninstallLeftoverRules.PlanDialog(cleanupPlan, selectedPlans, cleanLeftovers);
            foreach (var (heading, count, bytes) in exactHeadings)
                heading.Text = UninstallLeftoverRules.ExactGroupHeading(cleanLeftovers, count, bytes);
            foreach (var heading in installHeadings)
                heading.Text = UninstallLeftoverRules.InstallDirectoryGroupHeading(cleanLeftovers);
            foreach (var (heading, count, bytes) in cacheHeadings)
                heading.Text = UninstallLeftoverRules.CacheGroupHeading(cleanLeftovers, count, bytes);
            dialog.IsPrimaryButtonEnabled = plan.PrimaryButtonEnabled;
            if (plan.DisabledReason == UninstallDialogDisabledReason.None)
            {
                disabledReasonText.Text = "";
                disabledReasonText.Visibility = Visibility.Collapsed;
            }
            else
            {
                disabledReasonText.Text = UninstallLeftoverRules.DisabledReasonText(plan);
                disabledReasonText.Visibility = Visibility.Visible;
            }
        }

        cleanLeftoversCheck.Checked += (_, _) => ApplyDialogState();
        cleanLeftoversCheck.Unchecked += (_, _) => ApplyDialogState();
        ApplyDialogState();

        if (!ThemeBrushes.IsHighContrast)
            dialog.Style = (Style)Application.Current.Resources["PurgeDialogStyle"];

        bool showing = false;
        void OnModeSwitched(object? sender, EventArgs e)
        {
            if (!showing) return;
            try
            {
                if (dialog.DispatcherQueue is { } queue && !queue.HasThreadAccess) queue.TryEnqueue(dialog.Hide);
                else dialog.Hide();
            }
            catch { }
        }
        store.ModeSwitched += OnModeSwitched;
        ContentDialogResult result;
        try
        {
            showing = true;
            result = await dialog.ShowAsync();
        }
        finally
        {
            showing = false;
            store.ModeSwitched -= OnModeSwitched;
        }
        if (result != ContentDialogResult.Primary || !guard.IsValid() || !reviewGuard.IsValid()) return false;

        await store.UninstallAppsAndCleanAsync(
            apps, cleanupPlan,
            cleanLeftovers: cleanLeftoversCheck.IsChecked == true,
            preferUnattended: silentCheck.IsChecked == true,
            snapshot: reviewGuard.Expected);
        return true;
    }
}
