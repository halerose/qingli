using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PurgeWin.Services;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;
using Windows.UI.ViewManagement;

namespace PurgeWin.Views;

public sealed partial class MainWindow
{
    private void ApplyMoreMenuAppearance()
    {
        var resources = Application.Current.Resources;
        bool standardTheme = !new AccessibilitySettings().HighContrast;
        MoreMenu.MenuFlyoutPresenterStyle = standardTheme ? (Style)resources["PurgeMenuPresenter"] : null;
        MoreRecycleBinItem.Style = standardTheme ? (Style)resources["PurgeMenuSubItem"] : null;
        MoreOptimizationItem.Style = MoreAboutItem.Style = OpenTrashItem.Style = RestoreTrashItem.Style =
            standardTheme ? (Style)resources["PurgeMenuAction"] : null;
        TrashScopeLabel.Style = standardTheme ? (Style)resources["PurgeMenuScope"] : null;
        EmptyTrashItem.Style = standardTheme ? (Style)resources["PurgeMenuDestructiveAction"] : null;
        MoreMenuDivider.Style = TrashMenuDivider.Style = standardTheme ? (Style)resources["PurgeMenuDivider"] : null;
    }

    private void SyncMoreMenuTexts()
    {
        var store = PurgeStore.Shared;
        MoreOptimizationItem.Text = Loc.T("Optimisation & Démarrage", "Optimization & Startup");
        MoreAboutItem.Text = AboutMenuItemText(CurrentUpdateState);
        MoreRecycleBinItem.Text = Loc.T("Gérer la Corbeille", "Manage Recycle Bin");
        TrashScopeLabel.Text = Loc.T("Corbeille · ", "Recycle Bin · ") + store.ScopeTitle;
        OpenTrashItem.Text = Loc.T("Ouvrir dans Windows", "Open in Windows");
        RestoreTrashItem.Text = Loc.T("Restaurer les éléments…", "Restore items…");
        EmptyTrashItem.Text = Loc.T("Vider la Corbeille…", "Empty Recycle Bin…");
        RestoreTrashItem.IsEnabled = EmptyTrashItem.IsEnabled = store.CanAdmitTrashAction(false);
    }

    private static string AboutMenuItemText(UpdateState state)
    {
        if (!state.HasUpdate) return Loc.T("À propos", "About");
        string version = state.Info?.LatestVersion ?? "";
        return Loc.Format($"À propos · Mise à jour {version} disponible", $"About · Update {version} available");
    }

    private void OnMoreMenuOpening(object? sender, object e)
    {
        var store = PurgeStore.Shared;
        store.RefreshDisk();
        SyncMoreMenuTexts();
        ApplyMoreMenuAppearance();
    }

    private void OnOpenTrashInWindows(object sender, RoutedEventArgs e) => ExplorerReveal.Show("shell:RecycleBinFolder");

    private bool _emptyTrashConfirmationOpen;

    private async void OnEmptyTrash(object sender, RoutedEventArgs e)
    {
        try { await ConfirmEmptyRecycleBinAsync(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { App.LogCrash("Empty Recycle Bin", ex); }
    }

    internal async Task ConfirmEmptyRecycleBinAsync()
    {
        if (_emptyTrashConfirmationOpen)
        {
            // A confirmation is already on screen: bring the window forward and
            // reuse the existing dialog instead of creating a concurrent one.
            BringToFront();
            return;
        }
        _emptyTrashConfirmationOpen = true;
        try
        {
            var store = PurgeStore.Shared;
            // Refresh disk information first, then freeze the identity of every
            // target volume (drive letter, volume GUID, serial, label) before
            // the user confirms.
            store.RefreshDisk();
            var roots = store.ActiveDriveRoots.ToArray();
            var stamps = RecycleBin.CaptureVolumeStamps(roots);
            var confirmation = store.CaptureConfirmationSnapshot();
            var scopeText = VolumeStampSummary(stamps, store.ScopeTitle);
            var detail = Loc.T(
                "Les éléments de ce périmètre seront supprimés définitivement, y compris ceux déjà présents avant le dernier nettoyage.",
                "Items in this scope will be permanently deleted, including those present before the last cleanup.");
            if (stamps.Count > 0)
                detail += "\n" + Loc.T($"Volumes ciblés : {scopeText}", $"Target volumes: {scopeText}", $"目标卷：{scopeText}");
            var dialog = TrashDialog(Loc.Format($"Vider la Corbeille · {store.ScopeTitle} ?", $"Empty Recycle Bin · {store.ScopeTitle}?"),
                detail, Loc.T("Vider définitivement", "Permanently empty"));
            ContentDialogResult choice;
            try { choice = await dialog.ShowAsync(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Another ContentDialog is already showing on this XamlRoot.
                // Never bypass the confirmation: record the conflict safely.
                App.LogCrash("Empty Recycle Bin confirmation", ex);
                return;
            }
            if (choice == ContentDialogResult.Primary)
            {
                if (confirmation.Matches(store.CaptureConfirmationSnapshot()))
                    await ShowTrashResult(await store.ActOnTrashAsync(false, roots, stamps));
                else
                    await ShowTrashResult(new TrashActionResult(0, []),
                        Loc.T("Le périmètre a changé pendant la confirmation. Rien n'a été vidé ; confirmez à nouveau.",
                            "The scope changed during confirmation. Nothing was emptied; confirm again.",
                            "确认期间范围已发生变化，未清空任何内容；请重新确认。"));
            }
        }
        finally
        {
            _emptyTrashConfirmationOpen = false;
        }
    }

    private static string VolumeStampSummary(IReadOnlyList<RecycleBinVolumeStamp> stamps, string fallback)
    {
        if (stamps.Count == 0) return fallback;
        return string.Join(Loc.T(" ; ", "; ", "；"), stamps.Select(stamp =>
        {
            var root = stamp.RootPath.Length == 3 ? stamp.RootPath : stamp.RootPath.TrimEnd('\\', '/');
            var label = string.IsNullOrWhiteSpace(stamp.VolumeLabel) ? "" : $" · {stamp.VolumeLabel.Trim()}";
            var unknown = stamp.HasIdentity ? "" : $" ({Loc.T("non vérifiable", "unverifiable", "无法验证")})";
            return root + label + unknown;
        }));
    }

    private async void OnRestoreTrash(object sender, RoutedEventArgs e)
    {
        try
        {
            var store = PurgeStore.Shared;
            store.RefreshDisk();
            var roots = store.ActiveDriveRoots.ToArray();
            var stamps = RecycleBin.CaptureVolumeStamps(roots);
            var confirmation = store.CaptureConfirmationSnapshot();
            var dialog = TrashDialog(Loc.Format($"Restaurer · {store.ScopeTitle} ?", $"Restore · {store.ScopeTitle}?"),
                Loc.T("Windows remettra les éléments de ce périmètre à leur emplacement d'origine. Les conflits éventuels seront à confirmer dans Windows.",
                    "Windows will return items in this scope to their original locations. Confirm any file conflicts in Windows."),
                Loc.T("Restaurer ce périmètre", "Restore this scope"));
            dialog.SecondaryButtonText = Loc.T("Choisir dans Windows", "Choose in Windows");
            ContentDialogResult choice;
            try { choice = await dialog.ShowAsync(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.LogCrash("Restore Recycle Bin confirmation", ex);
                return;
            }
            if (choice == ContentDialogResult.Secondary) ExplorerReveal.Show("shell:RecycleBinFolder");
            if (choice == ContentDialogResult.Primary && confirmation.Matches(store.CaptureConfirmationSnapshot()))
                await ShowTrashResult(await store.ActOnTrashAsync(true, roots, stamps));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { App.LogCrash("Restore Recycle Bin", ex); }
    }

    private ContentDialog TrashDialog(string title, string content, string action) => new()
    {
        XamlRoot = RootGrid.XamlRoot, Title = title,
        Content = new TextBlock { Text = content, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 },
        PrimaryButtonText = action, CloseButtonText = Loc.T("Annuler", "Cancel"), DefaultButton = ContentDialogButton.Close
    };

    private async Task ShowTrashResult(TrashActionResult? result, string? message = null)
    {
        if (result == null) return;
        try
        {
            await new ContentDialog { XamlRoot = RootGrid.XamlRoot,
                Title = Loc.T("Corbeille", "Recycle Bin"),
                Content = new TextBlock { Text = message ?? PurgeStore.Shared.TrashActionMessage, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 },
                CloseButtonText = "OK" }.ShowAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            App.LogCrash("Recycle Bin result dialog", ex);
        }
    }
}
