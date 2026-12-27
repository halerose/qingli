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
    private string? _pendingLanguage;
    private bool _languageQueued;
    private string? _pendingScheduleFrequency;
    private bool _scheduleQueued;
    private int? _pendingStaleDays;
    private bool _staleQueued;
    private bool _comboRefreshPending;

    public SettingsView()
    {
        InitializeComponent();
        ComboBoxText.WatchClosed(CmbLang, OnComboDropDownClosed);
        ComboBoxText.WatchClosed(CmbSchedule, OnComboDropDownClosed);
        ComboBoxText.WatchClosed(CmbStale, OnComboDropDownClosed);
        Loc.LanguageChanged += SyncTexts;
        ThemeBrushes.ThemeChanged += UpdateThemeCardBorders;
        Loaded += (_, _) => LoadSettings();
    }

    private void LoadSettings()
    {
        _loading = true;
        var settings = PurgeStore.Shared.Settings;
        var history = PurgeStore.Shared.History;

        CmbLang.SelectedValue = Loc.CurrentLanguage;
        TglStartup.IsOn = SystemIntegration.IsLaunchAtStartupEnabled();
        CmbSchedule.SelectedIndex = settings.ScheduledFrequency switch
        {
            "weekly" => 1, "monthly" => 2, "quarterly" => 3, _ => 0
        };
        CmbStale.SelectedIndex = settings.StaleProjectDays switch
        {
            30 => 1, 90 => 2, 180 => 3, _ => 0
        };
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
        if (!Equals(CmbLang.SelectedValue, Loc.CurrentLanguage))
        {
            if (CmbLang.IsDropDownOpen)
            {
                _comboRefreshPending = true;
            }
            else
            {
                bool wasLoading = _loading;
                _loading = true;
                CmbLang.SelectedValue = Loc.CurrentLanguage;
                _loading = wasLoading;
            }
        }

        TxtSecAutomation.Text = Loc.T("Automatisation & Projets", "Automation & Projects");
        TxtStartupTitle.Text = Loc.T("Lancer au démarrage de Windows", "Launch at Windows Startup");
        TxtStartupSub.Text = Loc.T("Démarre Purge automatiquement à l'ouverture de session", "Starts Purge automatically when you sign in");
        TxtScheduleTitle.Text = Loc.T("Nettoyage automatique sécurisé", "Scheduled Safe Cleaning");
        TxtScheduleSub.Text = Loc.T("Nettoie uniquement les caches marqués « Sûr » vers la Corbeille", "Cleans only items marked 'Safe' into the Recycle Bin");
        if (CmbSchedule.IsDropDownOpen)
        {
            _comboRefreshPending = true;
        }
        else
        {
            bool scheduleLabelsChanged = ComboBoxText.Set(CmbSchedule, SchedOffItem, Loc.T("Désactivé", "Off"));
            scheduleLabelsChanged |= ComboBoxText.Set(CmbSchedule, SchedWeeklyItem, Loc.T("Chaque semaine", "Weekly"));
            scheduleLabelsChanged |= ComboBoxText.Set(CmbSchedule, SchedMonthlyItem, Loc.T("Chaque mois", "Monthly"));
            scheduleLabelsChanged |= ComboBoxText.Set(CmbSchedule, SchedQuarterlyItem, Loc.T("Chaque trimestre", "Quarterly"));
            if (scheduleLabelsChanged) RefreshComboSelectionDeferred(CmbSchedule);
        }

        TxtStaleTitle.Text = Loc.T("Ancienneté des artefacts de projets", "Project Build Artifact Age");
        TxtStaleSub.Text = Loc.T("Filtrer node_modules, target et .next selon leur dernière modification", "Filter node_modules, target, and .next by last modified date");
        if (CmbStale.IsDropDownOpen)
        {
            _comboRefreshPending = true;
        }
        else
        {
            bool staleLabelsChanged = ComboBoxText.Set(CmbStale, StaleAllItem, Loc.T("Tous les projets", "All projects"));
            staleLabelsChanged |= ComboBoxText.Set(CmbStale, Stale30Item, Loc.T("> 30 jours", "> 30 days"));
            staleLabelsChanged |= ComboBoxText.Set(CmbStale, Stale90Item, Loc.T("> 90 jours", "> 90 days"));
            staleLabelsChanged |= ComboBoxText.Set(CmbStale, Stale180Item, Loc.T("> 180 jours", "> 180 days"));
            if (staleLabelsChanged) RefreshComboSelectionDeferred(CmbStale);
        }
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

    private void RefreshComboSelectionDeferred(ComboBox cmb)
    {
        if (cmb is null) return;
        if (cmb.IsDropDownOpen)
        {
            _comboRefreshPending = true;
            return;
        }
        if (!IsLoaded || DispatcherQueue is not { } queue || !queue.TryEnqueue(() => RefreshComboSelection(cmb)))
            RefreshComboSelection(cmb);
    }

    private void RefreshComboSelection(ComboBox cmb)
    {
        if (cmb is null || cmb.SelectedIndex < 0) return;
        if (cmb.IsDropDownOpen)
        {
            _comboRefreshPending = true;
            return;
        }
        bool prev = _loading;
        _loading = true;
        int idx = cmb.SelectedIndex;
        cmb.SelectedIndex = -1;
        cmb.SelectedIndex = idx;
        _loading = prev;
    }

    private void OnComboDropDownClosed()
    {
        if (!_comboRefreshPending) return;
        _comboRefreshPending = false;
        if (DispatcherQueue is { } queue && queue.TryEnqueue(SyncTexts)) return;
        SyncTexts();
    }

    private void OnThemeCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string mode })
        {
            PurgeStore.Shared.SetAppearance(mode);
            UpdateThemeCardBorders();
        }
    }

    private void CmbLang_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CmbLang?.SelectedItem is not ComboBoxItem { Tag: string language }) return;
        if (!_languageQueued && language == Loc.CurrentLanguage) return;
        _pendingLanguage = language;
        if (_languageQueued) return;
        _languageQueued = true;
        if (DispatcherQueue is not { } queue || !queue.TryEnqueue(ApplyPendingLanguage))
        {
            _languageQueued = false;
            ApplyPendingLanguage();
        }
    }

    private void ApplyPendingLanguage()
    {
        _languageQueued = false;
        if (_pendingLanguage is not { } language) return;
        _pendingLanguage = null;
        if (Loc.CurrentLanguage != language) PurgeStore.Shared.SetLanguage(language);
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

    private void CmbSchedule_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CmbSchedule is null) return;
        var freq = CmbSchedule.SelectedIndex switch { 1 => "weekly", 2 => "monthly", 3 => "quarterly", _ => "off" };
        if (!_scheduleQueued && freq == PurgeStore.Shared.Settings.ScheduledFrequency) return;
        _pendingScheduleFrequency = freq;
        if (_scheduleQueued) return;
        _scheduleQueued = true;
        if (DispatcherQueue is not { } queue || !queue.TryEnqueue(ApplyPendingSchedule))
            _ = ApplyPendingScheduleAsync();
    }

    private void ApplyPendingSchedule() => _ = ApplyPendingScheduleAsync();

    private async Task ApplyPendingScheduleAsync()
    {
        try
        {
            while (_pendingScheduleFrequency is { } freq)
            {
                _pendingScheduleFrequency = null;
                if (freq == PurgeStore.Shared.Settings.ScheduledFrequency) continue;
                CmbSchedule.IsEnabled = false;
                bool applied;
                try { applied = await Task.Run(() => SystemIntegration.ApplyScheduledCleaning(freq)); }
                finally { CmbSchedule.IsEnabled = true; }
                if (applied)
                {
                    PurgeStore.Shared.Settings.ScheduledFrequency = freq;
                    PurgeStore.Shared.SaveSettings();
                    continue;
                }
                if (_pendingScheduleFrequency is not null) continue;
                RevertScheduleSelection();
                await ShowIntegrationFailureAsync(Loc.T("Windows n'a pas pu enregistrer la tâche planifiée. Le réglage précédent a été conservé.",
                    "Windows could not register the scheduled task. The previous setting was kept."));
            }
        }
        finally { _scheduleQueued = false; }
    }

    private void RevertScheduleSelection()
    {
        if (CmbSchedule is null) return;
        if (CmbSchedule.IsDropDownOpen)
        {
            _comboRefreshPending = true;
            return;
        }
        _loading = true;
        CmbSchedule.SelectedIndex = PurgeStore.Shared.Settings.ScheduledFrequency switch
        {
            "weekly" => 1, "monthly" => 2, "quarterly" => 3, _ => 0
        };
        _loading = false;
    }
}
