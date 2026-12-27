using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class SettingsView
{
    private async void OnHistoryFailureClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: HistoryEntry entry } || XamlRoot is null) return;

        await UncleanedItemsDialog.ShowAsync(XamlRoot, entry.Failures, entry.Retained, entry.Skipped);
    }

    private async Task ShowIntegrationFailureAsync(string message)
    {
        if (XamlRoot is null) return;
        await new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Loc.T("Action impossible", "Action failed"),
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK",
        }.ShowAsync();
    }

    private void CmbStale_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CmbStale is null) return;
        int days = CmbStale.SelectedIndex switch { 1 => 30, 2 => 90, 3 => 180, _ => 0 };
        if (!_staleQueued && PurgeStore.Shared.Settings.StaleProjectDays == days) return;
        _pendingStaleDays = days;
        if (_staleQueued) return;
        _staleQueued = true;
        if (DispatcherQueue is not { } queue || !queue.TryEnqueue(ApplyPendingStaleDays))
        {
            _staleQueued = false;
            ApplyPendingStaleDays();
        }
    }

    private void ApplyPendingStaleDays()
    {
        _staleQueued = false;
        if (_pendingStaleDays is not { } days) return;
        _pendingStaleDays = null;
        ApplyStaleProjectDays(days);
    }

    private void ApplyStaleProjectDays(int days)
    {
        if (PurgeStore.Shared.Settings.StaleProjectDays == days) return;
        PurgeStore.Shared.Settings.StaleProjectDays = days;
        PurgeStore.Shared.SaveSettings();
        PurgeStore.Shared.InvalidateAnalysis();
    }

    private void OnAutoUpdateToggled(object sender, RoutedEventArgs e)
    {
        if (_loading || TglAutoUpdate is null) return;
        PurgeStore.Shared.Settings.AutoCheckUpdates = TglAutoUpdate.IsOn;
        PurgeStore.Shared.SaveSettings();
    }

    private async void OnAddProjectFolderClick(object sender, RoutedEventArgs e)
    {
        if (App.CurrentWindow is null) return;
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.CurrentWindow));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null && !PurgeStore.Shared.Settings.CustomProjectRoots.Contains(folder.Path, StringComparer.OrdinalIgnoreCase))
        {
            PurgeStore.Shared.Settings.CustomProjectRoots.Add(folder.Path);
            PurgeStore.Shared.SaveSettings();
            PurgeStore.Shared.InvalidateAnalysis();
            RefreshFolderList(CustomRootsPanel, PurgeStore.Shared.Settings.CustomProjectRoots, OnRemoveCustomRootClick);
        }
    }

    private void OnRemoveCustomRootClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
        {
            PurgeStore.Shared.Settings.CustomProjectRoots.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            PurgeStore.Shared.SaveSettings();
            PurgeStore.Shared.InvalidateAnalysis();
            RefreshFolderList(CustomRootsPanel, PurgeStore.Shared.Settings.CustomProjectRoots, OnRemoveCustomRootClick);
        }
    }

    private void OnRemoveExclusionClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
        {
            PurgeStore.Shared.Settings.ExcludedPaths.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            PurgeStore.Shared.SaveSettings();
            PurgeStore.Shared.InvalidateAnalysis();
            RefreshExclusions();
        }
    }

    private void OnReplayOnboardingClick(object sender, RoutedEventArgs e) =>
        ReplayOnboardingRequested?.Invoke();

    private async void OnSelfUninstallClick(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null) return;
        var dlg = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ThemeBrushes.IsDarkTheme() ? ElementTheme.Dark : ElementTheme.Light,
            Title = Loc.T("Désinstaller Purge ?", "Uninstall Purge?"),
            Content = Loc.T(
                "Cela supprimera le démarrage automatique, la tâche planifiée et enverra les données locales (%LOCALAPPDATA%\\Purge) dans la Corbeille.",
                "This removes the startup entry, scheduled task, and moves local app data (%LOCALAPPDATA%\\Purge) to the Recycle Bin."),
            PrimaryButtonText = Loc.T("Désinstaller et quitter", "Uninstall & Quit"),
            CloseButtonText = Loc.T("Annuler", "Cancel"),
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary)
        {
            SystemIntegration.UninstallPurge(removeAppData: true);
            App.CurrentWindow?.Close();
        }
    }
}
