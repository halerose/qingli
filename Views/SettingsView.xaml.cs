using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PurgeWin.Controls;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;
using Windows.Storage.Pickers;

namespace PurgeWin.Views;

public sealed partial class SettingsView : UserControl
{
    public static event Action? ReplayOnboardingRequested;
    private bool _loading = true;
    private bool _scheduleApplying;
    private readonly ComboBoxCoordinator _langCombo;
    private readonly ComboBoxCoordinator _scheduleCombo;
    private readonly ComboBoxCoordinator _staleCombo;

    public SettingsView()
    {
        InitializeComponent();
        _langCombo = new ComboBoxCoordinator(CmbLang);
        _scheduleCombo = new ComboBoxCoordinator(CmbSchedule);
        _staleCombo = new ComboBoxCoordinator(CmbStale);
        _langCombo.SelectionCommitted += OnLanguageCommitted;
        _scheduleCombo.SelectionCommitted += OnScheduleCommitted;
        _staleCombo.SelectionCommitted += OnStaleCommitted;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loc.LanguageChanged -= OnLanguageChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        ThemeBrushes.ThemeChanged -= OnThemeChanged;
        ThemeBrushes.ThemeChanged += OnThemeChanged;
        LoadSettings();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Loc.LanguageChanged -= OnLanguageChanged;
        ThemeBrushes.ThemeChanged -= OnThemeChanged;
    }

    private void OnLanguageChanged()
    {
        if (IsLoaded) SyncTexts();
    }

    private void OnThemeChanged()
    {
        if (IsLoaded) UpdateThemeCardBorders();
    }

    private void LoadSettings()
    {
        _loading = true;
        var settings = PurgeStore.Shared.Settings;
        var history = PurgeStore.Shared.History;

        _langCombo.Refresh(() => CmbLang.SelectedValue = Loc.CurrentLanguage, SyncTexts);
        TglStartup.IsOn = SystemIntegration.IsLaunchAtStartupEnabled();
        _scheduleCombo.Refresh(() => CmbSchedule.SelectedIndex = settings.ScheduledFrequency switch
        {
            "weekly" => 1, "monthly" => 2, "quarterly" => 3, _ => 0
        }, SyncTexts);
        _staleCombo.Refresh(() => CmbStale.SelectedIndex = settings.StaleProjectDays switch
        {
            30 => 1, 90 => 2, 180 => 3, _ => 0
        }, SyncTexts);
        TglAutoUpdate.IsOn = settings.AutoCheckUpdates;
        _loading = false;

        SyncTexts();
        UpdateThemeCardBorders();

        TxtHistoryEmpty.Visibility = history.Entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryList.Visibility = history.Entries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        HistoryList.ItemsSource = null;
        HistoryList.ItemsSource = history.Entries;

        RefreshFolderList(CustomRootsPanel, settings.CustomProjectRoots, OnRemoveCustomRootClick);
        RefreshExclusions();
    }

    private void UpdateThemeCardBorders()
    {
        var mode = PurgeStore.Shared.Settings.Appearance;
        Button[] cards = [BtnThemeAuto, BtnThemeLight, BtnThemeDark];
        foreach (var card in cards)
        {
            bool active = string.Equals(card.Tag as string, mode, StringComparison.OrdinalIgnoreCase);
            card.BorderBrush = ThemeBrushes.Get(this, active ? "ActionPrimary" : "BorderSubtle");
            card.Background = ThemeBrushes.Get(this, active ? "FillSecondary" : "SurfaceCard");
        }
    }

    private void RefreshExclusions()
    {
        var excluded = PurgeStore.Shared.Settings.ExcludedPaths;
        TxtNoExclusions.Visibility = excluded.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ExclusionsPanel.Visibility = excluded.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        RefreshFolderList(ExclusionsPanel, excluded, OnRemoveExclusionClick);
    }

    private void RefreshFolderList(StackPanel panel, List<string> paths, RoutedEventHandler onRemove)
    {
        if (panel is null) return;
        panel.Children.Clear();
        foreach (var path in paths.ToList())
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var tb = new TextBlock
            {
                Text = path, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeBrushes.Get(this, "TextSecondary"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var btn = new Button
            {
                Tag = path,
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 2, 6, 2),
                Content = new FontIcon { Glyph = "\uE711", FontSize = 11 },
            };
            btn.Click += onRemove;
            Grid.SetColumn(btn, 1);
            grid.Children.Add(tb);
            grid.Children.Add(btn);

            panel.Children.Add(new Border
            {
                Background = ThemeBrushes.Get(this, "FillSecondary"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
                Child = grid,
            });
        }
    }

    private void SyncTexts()
    {
        TxtPageTitle.Text = Loc.T("Réglages", "Settings");
        TxtPageSub.Text = Loc.T("Apparence, langue, automatisation et historique", "Appearance, language, automation, and history");
        BtnReplayOnboarding.Content = Loc.T("Visite d'accueil", "Welcome Tour");
        TxtSecAppearance.Text = Loc.T("Apparence & Langue", "Appearance & Language");
        TxtThemeAuto.Text = Loc.T("Système", "System");
        TxtThemeLight.Text = Loc.T("Clair", "Light");
        TxtThemeDark.Text = Loc.T("Sombre", "Dark");
        TxtLangTitle.Text = Loc.T("Langue de l'interface", "Interface Language");
        TxtLangSub.Text = Loc.T("Choisissez la langue de l'interface.", "Choose the interface language.", "选择界面语言。");
        _langCombo.Refresh(UpdateLanguageCombo, SyncTexts);

        TxtSecAutomation.Text = Loc.T("Automatisation & Projets", "Automation & Projects");
        TxtStartupTitle.Text = Loc.T("Lancer au démarrage de Windows", "Launch at Windows Startup");
        TxtStartupSub.Text = Loc.T("Démarre Purge automatiquement à l'ouverture de session", "Starts Purge automatically when you sign in");
        TxtScheduleTitle.Text = Loc.T("Nettoyage automatique sécurisé", "Scheduled Safe Cleaning");
        TxtScheduleSub.Text = Loc.T("Nettoie uniquement les caches marqués « Sûr » vers la Corbeille", "Cleans only items marked 'Safe' into the Recycle Bin");
        _scheduleCombo.Refresh(UpdateScheduleCombo, SyncTexts);

        TxtStaleTitle.Text = Loc.T("Ancienneté des artefacts de projets", "Project Build Artifact Age");
        TxtStaleSub.Text = Loc.T("Filtrer node_modules, target et .next selon leur dernière modification", "Filter node_modules, target, and .next by last modified date");
        _staleCombo.Refresh(UpdateStaleCombo, SyncTexts);
        TxtAutoUpdateTitle.Text = Loc.T("Vérifier les mises à jour au démarrage", "Check for updates on startup");
        TxtAutoUpdateSub.Text = Loc.T("Recherche discrètement si une nouvelle version est disponible sur GitHub", "Silently checks if a newer version is available on GitHub");
        TxtCustomRootsTitle.Text = Loc.T("Dossiers de projets personnalisés", "Custom Project Folders");
        TxtCustomRootsSub.Text = Loc.T("Dossiers supplémentaires inspectés par Outils de dev", "Extra folders scanned by Dev Tools");
        BtnAddProjectFolder.Content = Loc.T("+ Ajouter", "+ Add Folder");

        TxtSecHistory.Text = Loc.T("Historique des nettoyages", "Cleaning History");
        TxtHistoryEmpty.Text = Loc.T("Aucun nettoyage effectué pour le moment.", "No cleanups recorded yet.");
        var history = PurgeStore.Shared.History;
        TxtLifetimeTotal.Text = history.Entries.Count == 0 ? "" : CleanAccounting.LifetimeSummary(history.Entries);
        // HistoryEntry does not raise property changes. Recreate the item
        // templates so computed summaries use the newly selected locale.
        HistoryList.ItemsSource = null;
        HistoryList.ItemsSource = history.Entries;
        TxtSecExclusions.Text = Loc.T("Dossiers exclus & Maintenance", "Excluded Folders & Maintenance");
        TxtExclusionsSub.Text = Loc.T("Les dossiers que vous avez demandé à Purge d'ignorer lors des analyses.", "Folders you asked Purge to skip during scans.");
        TxtNoExclusions.Text = Loc.T("Aucun dossier exclu.", "No excluded folders.");
        TxtSelfUninstallDesc.Text = Loc.T("Retirer la tâche planifiée, le démarrage automatique et les réglages locaux.", "Remove scheduled task, startup entry, and local settings.");
        BtnSelfUninstall.Content = Loc.T("Désinstaller Purge...", "Uninstall Purge...");
    }

    private void UpdateLanguageCombo()
    {
        if (!Equals(CmbLang.SelectedValue, Loc.CurrentLanguage))
            CmbLang.SelectedValue = Loc.CurrentLanguage;
    }

    private void UpdateScheduleCombo()
    {
        bool changed = ComboBoxText.Set(SchedOffItem, Loc.T("Désactivé", "Off"));
        changed |= ComboBoxText.Set(SchedWeeklyItem, Loc.T("Chaque semaine", "Weekly"));
        changed |= ComboBoxText.Set(SchedMonthlyItem, Loc.T("Chaque mois", "Monthly"));
        changed |= ComboBoxText.Set(SchedQuarterlyItem, Loc.T("Chaque trimestre", "Quarterly"));
        if (changed) _scheduleCombo.Reselect();
    }

    private void UpdateStaleCombo()
    {
        bool changed = ComboBoxText.Set(StaleAllItem, Loc.T("Tous les projets", "All projects"));
        changed |= ComboBoxText.Set(Stale30Item, Loc.T("> 30 jours", "> 30 days"));
        changed |= ComboBoxText.Set(Stale90Item, Loc.T("> 90 jours", "> 90 days"));
        changed |= ComboBoxText.Set(Stale180Item, Loc.T("> 180 jours", "> 180 days"));
        if (changed) _staleCombo.Reselect();
    }

    private void OnThemeCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string mode })
        {
            PurgeStore.Shared.SetAppearance(mode);
            UpdateThemeCardBorders();
        }
    }

    private void OnLanguageCommitted()
    {
        if (CmbLang.SelectedItem is not ComboBoxItem { Tag: string language }) return;
        if (Loc.CurrentLanguage == language) return;
        PurgeStore.Shared.SetLanguage(language);
    }

    private async void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (SystemIntegration.SetLaunchAtStartup(TglStartup.IsOn)) return;
        _loading = true;
        TglStartup.IsOn = SystemIntegration.IsLaunchAtStartupEnabled();
        _loading = false;
        await ShowIntegrationFailureAsync(Loc.T("Impossible de modifier le démarrage automatique.",
            "Could not update Windows startup registration."));
    }

    private void OnScheduleCommitted() => _ = ApplyScheduledSelectionAsync();

    private async Task ApplyScheduledSelectionAsync()
    {
        if (_scheduleApplying) return;
        _scheduleApplying = true;
        try
        {
            while (true)
            {
                string frequency = ScheduledFrequencyForIndex(CmbSchedule.SelectedIndex);
                if (frequency == PurgeStore.Shared.Settings.ScheduledFrequency) return;
                CmbSchedule.IsEnabled = false;
                bool applied;
                try { applied = await Task.Run(() => SystemIntegration.ApplyScheduledCleaning(frequency)); }
                finally { if (IsLoaded) CmbSchedule.IsEnabled = true; }
                if (!IsLoaded)
                {
                    if (applied)
                    {
                        PurgeStore.Shared.Settings.ScheduledFrequency = frequency;
                        PurgeStore.Shared.SaveSettings();
                    }
                    return;
                }
                if (applied)
                {
                    PurgeStore.Shared.Settings.ScheduledFrequency = frequency;
                    PurgeStore.Shared.SaveSettings();
                    if (ScheduledFrequencyForIndex(CmbSchedule.SelectedIndex) == frequency) return;
                    continue;
                }
                if (ScheduledFrequencyForIndex(CmbSchedule.SelectedIndex) != frequency) continue;
                RevertScheduleSelection();
                await ShowIntegrationFailureAsync(Loc.T("Windows n'a pas pu enregistrer la tâche planifiée. Le réglage précédent a été conservé.",
                    "Windows could not register the scheduled task. The previous setting was kept."));
                return;
            }
        }
        finally { _scheduleApplying = false; }
    }

    private static string ScheduledFrequencyForIndex(int index) => index switch
    {
        1 => "weekly", 2 => "monthly", 3 => "quarterly", _ => "off"
    };

    private static int ScheduledIndexForFrequency(string? frequency) => frequency switch
    {
        "weekly" => 1, "monthly" => 2, "quarterly" => 3, _ => 0
    };

    private void RevertScheduleSelection() =>
        _scheduleCombo.Refresh(
            () => CmbSchedule.SelectedIndex = ScheduledIndexForFrequency(PurgeStore.Shared.Settings.ScheduledFrequency),
            RevertScheduleSelection);

    private void OnStaleCommitted()
    {
        int days = CmbStale.SelectedIndex switch { 1 => 30, 2 => 90, 3 => 180, _ => 0 };
        if (PurgeStore.Shared.Settings.StaleProjectDays == days) return;
        PurgeStore.Shared.Settings.StaleProjectDays = days;
        PurgeStore.Shared.SaveSettings();
        PurgeStore.Shared.InvalidateAnalysis();
    }
}
