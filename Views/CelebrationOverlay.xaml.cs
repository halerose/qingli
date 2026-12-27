using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class CelebrationOverlay : UserControl
{
    private bool _emptyRecycleBinOpen;
    public CelebrationOverlay()
    {
        InitializeComponent();
        PurgeStore.Shared.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PurgeStore.ShowCelebration)) SafeDispatch(UpdateVisibility);
        };
        Loc.LanguageChanged += () => SafeDispatch(UpdateVisibility);
    }

    private void SafeDispatch(Action action)
    {
        if (DispatcherQueue is { } q)
        {
            if (q.HasThreadAccess) action();
            else q.TryEnqueue(() => action());
        }
    }

    private void UpdateVisibility()
    {
        var store = PurgeStore.Shared;
        if (!store.ShowCelebration || store.LastCleanOutcome is not { } outcome)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        TxtTitle.Text = Loc.T("Résultat du nettoyage", "Cleanup result", "清理结果");
        BtnDone.Content = Loc.T("Terminé", "Done", "完成");
        long logicalBytes = CleanAccounting.EstimatedLogicalBytes(outcome);
        bool hasMovement = CleanAccounting.HasMovement(outcome);
        TxtFreedBytes.Visibility = hasMovement ? Visibility.Visible : Visibility.Collapsed;
        TxtFreedBytes.Text = ByteFormatter.Format(logicalBytes);
        TxtSubtitle.Text = CleanAccounting.OutcomeSubtitle(outcome);
        TxtSubtitle.Visibility = Visibility.Visible;
        var counts = new List<string>();
        if (outcome.Action == CleanAction.PermanentDelete && outcome.DeletedCount > 0)
            counts.Add(Loc.T($"{outcome.DeletedCount} élément(s) supprimé(s) définitivement",
                $"{outcome.DeletedCount} item(s) permanently deleted", $"已永久删除 {outcome.DeletedCount} 项"));
        else if (outcome.MovedCount > 0)
            counts.Add(outcome.IsMixedUninstall
                ? Loc.T($"{outcome.MovedCount} élément{(outcome.MovedCount > 1 ? "s" : "")} traité{(outcome.MovedCount > 1 ? "s" : "")}", $"{outcome.MovedCount} item{(outcome.MovedCount == 1 ? "" : "s")} processed", $"已处理 {outcome.MovedCount} 项")
                : Loc.T($"{outcome.MovedCount} élément{(outcome.MovedCount > 1 ? "s" : "")} nettoyé{(outcome.MovedCount > 1 ? "s" : "")}", $"{outcome.MovedCount} item{(outcome.MovedCount == 1 ? "" : "s")} cleaned", $"已清理 {outcome.MovedCount} 项"));
        int skipped = outcome.SkippedCount ?? outcome.Failures.Count(f => FileDeleter.IsSkipped(f.Kind));
        int failed = outcome.FailedCount ?? outcome.Failures.Count(f => !FileDeleter.IsSkipped(f.Kind)
            && f.Kind is not (CleanFailureKind.Emptying or CleanFailureKind.Inventory));
        int uncertain = Math.Max(
            outcome.Failures.Count(f => f.MayBePartial),
            outcome.MayBePartial ? 1 : 0);
        skipped = Math.Max(0, skipped - outcome.Failures.Count(f => f.MayBePartial && FileDeleter.IsSkipped(f.Kind)));
        failed = Math.Max(0, failed - outcome.Failures.Count(f => f.MayBePartial && !FileDeleter.IsSkipped(f.Kind)
            && f.Kind is not (CleanFailureKind.Emptying or CleanFailureKind.Inventory)));
        if (uncertain > 0) counts.Add(Loc.T($"{uncertain} résultat(s) non confirmé(s)",
            $"{uncertain} unconfirmed", $"{uncertain} 项结果未完全确认"));
        if (skipped > 0) counts.Add(Loc.T($"{skipped} ignoré(s)", $"{skipped} skipped", $"跳过 {skipped} 项"));
        if (failed > 0) counts.Add(Loc.T($"{failed} non nettoyé(s)", $"{failed} not cleaned", $"未清理 {failed} 项"));
        TxtItemCount.Text = string.Join(" · ", counts);
        TxtItemCount.Visibility = counts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtDisposition.Text = CleanAccounting.DispositionSummary(outcome);
        TxtDisposition.Visibility = TxtDisposition.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtVolumeSpace.Text = CleanAccounting.VolumeSpaceSummary(outcome.Volumes);
        bool hasMeasuredVolume = outcome.Volumes is { Count: > 0 } && outcome.Volumes.Any(volume => volume.IsMeasured);
        // Zero confirmed moves behind a possible partial move still needs the
        // explicit "not measured / unknown" volume line instead of hiding it.
        bool hasPartialUncertainty = CleanAccounting.HasPartialUncertainty(outcome);
        TxtVolumeSpace.Visibility = hasMovement || hasMeasuredVolume || hasPartialUncertainty
            ? Visibility.Visible : Visibility.Collapsed;
        bool showRecovery = CleanResultCta.ShowsRecoveryHint(outcome, store.Mode);
        TxtRecoveryHint.Text = showRecovery ? CleanResultCta.RecoveryHintText() : "";
        TxtRecoveryHint.Visibility = showRecovery ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(TxtRecoveryHint, TxtRecoveryHint.Text);
        bool showEmpty = CleanResultCta.ShouldShowEmptyButton(outcome, store.Mode);
        string emptyLabel = showEmpty ? CleanResultCta.EmptyButtonText() : "";
        BtnEmptyRecycleBin.Content = emptyLabel;
        AutomationProperties.SetName(BtnEmptyRecycleBin, emptyLabel);
        BtnEmptyRecycleBin.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
        BtnEmptyRecycleBin.IsEnabled = showEmpty && store.CanOpenResultTrash(outcome);
        RecoveryPanel.Visibility = showRecovery ? Visibility.Visible : Visibility.Collapsed;
        TxtFailureSummary.Text = CleanResultText.Summary(outcome.Failures, skipped, failed, outcome.Action);
        TxtFailureSummary.Visibility = TxtFailureSummary.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var retained = CleanResultText.SummarizeRetained(outcome.Failures.Where(f => !f.MayBePartial)).ToList();
        string retainedAmount = CleanResultText.RetainedAmount(retained);
        TxtRetained.Text = Loc.T($"Restés en place : {retainedAmount}", $"Left in place: {retainedAmount}", $"仍留在原处 {retainedAmount}");
        TxtRetained.Visibility = retained.Count > 0 && (retained.Any(group => group.KnownBytes > 0)
            || outcome.Failures.Any(failure => failure.SourceKey == "user-temp")) ? Visibility.Visible : Visibility.Collapsed;
        BtnUncleanedItems.Content = uncertain > 0 ? Loc.T("Voir les détails", "View details", "查看详情") : Loc.T("Voir les éléments non nettoyés", "View items not cleaned", "查看未清理项");
        BtnUncleanedItems.Visibility = outcome.Failures.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Visibility = Visibility.Visible;
    }

    private async void BtnUncleanedItems_Click(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is { } root && PurgeStore.Shared.LastCleanOutcome is { } outcome)
            await UncleanedItemsDialog.ShowAsync(root, outcome.Failures);
    }

    private async void BtnEmptyRecycleBin_Click(object sender, RoutedEventArgs e)
    {
        if (_emptyRecycleBinOpen) return;
        var store = PurgeStore.Shared;
        if (store.LastCleanOutcome is not { } outcome || XamlRoot is not { } xamlRoot) return;
        var roots = CleanResultCta.ResultRoots(outcome);
        if (roots.Count == 0 || store.Mode != CleanupMode.Careful
            || !CleanResultCta.ShouldShowEmptyButton(outcome, store.Mode)) return;
        _emptyRecycleBinOpen = true;
        try
        {
            store.RefreshDisk();
            if (!ReferenceEquals(store.LastCleanOutcome, outcome) || store.Mode != CleanupMode.Careful) return;
            var confirmation = store.CaptureConfirmationSnapshot();
            var stamps = CleanResultCta.ResultStamps(outcome);
            if (stamps.Count == 0) return;
            var identityFailures = CleanResultCta.VerifyResultVolumes(outcome);
            if (identityFailures.Count > 0)
            {
                await ShowResultMessageAsync(xamlRoot, Loc.T(
                        "Les volumes ont changé depuis le nettoyage. Aucun vidage n'a été effectué.",
                        "Volumes changed since cleanup. Nothing was emptied.",
                        "卷已在清理后发生变化，未清空任何内容。")
                    + "\n" + string.Join(Environment.NewLine, identityFailures));
                return;
            }
            var rootsText = string.Join(Loc.T(" ; ", "; ", "；"), stamps.Select(DescribeStamp));
            string detail = Loc.T(
                "Les éléments de la Corbeille sur ces volumes seront supprimés définitivement, y compris ceux présents avant le dernier nettoyage.",
                "Items in the Recycle Bin on these volumes will be permanently deleted, including those present before the last cleanup.",
                "这些卷回收站中的项目将被永久删除，包括上次清理前已有的项目。");
            detail += "\n" + Loc.T($"Volumes ciblés : {rootsText}", $"Target volumes: {rootsText}", $"目标卷：{rootsText}");
            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = Loc.T(
                    "Vider la Corbeille pour libérer de l’espace ?",
                    "Empty Recycle Bin to free space?",
                    "清空回收站释放空间？"),
                Content = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 },
                PrimaryButtonText = Loc.T("Vider définitivement", "Permanently empty", "永久清空"),
                CloseButtonText = Loc.T("Annuler", "Cancel", "取消"),
                DefaultButton = ContentDialogButton.Close,
            };
            ContentDialogResult choice;
            try { choice = await dialog.ShowAsync(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.LogCrash("Result Recycle Bin confirmation", ex);
                return;
            }
            if (choice != ContentDialogResult.Primary || !confirmation.Matches(store.CaptureConfirmationSnapshot())) return;
            if (!ReferenceEquals(store.LastCleanOutcome, outcome) || store.Mode != CleanupMode.Careful) return;
            var result = await store.EmptyResultRecycleBinAsync(outcome, roots);
            if (result is null) return;
            await ShowResultMessageAsync(xamlRoot, result.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            App.LogCrash("Empty Recycle Bin from result", ex);
        }
        finally
        {
            _emptyRecycleBinOpen = false;
        }
    }

    private static async Task ShowResultMessageAsync(Microsoft.UI.Xaml.XamlRoot xamlRoot, string message)
    {
        try
        {
            await new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = Loc.T("Corbeille", "Recycle Bin", "回收站"),
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 },
                CloseButtonText = "OK",
                DefaultButton = ContentDialogButton.Close,
            }.ShowAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            App.LogCrash("Result Recycle Bin outcome dialog", ex);
        }
    }

    private static string DescribeStamp(RecycleBinVolumeStamp stamp)
    {
        var root = stamp.RootPath.Length == 3 ? stamp.RootPath : stamp.RootPath.TrimEnd('\\', '/');
        var label = string.IsNullOrWhiteSpace(stamp.VolumeLabel) ? "" : $" · {stamp.VolumeLabel.Trim()}";
        var unknown = stamp.HasIdentity ? "" : $" ({Loc.T("non vérifiable", "unverifiable", "无法验证")})";
        return root + label + unknown;
    }

    private void BtnDone_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.DismissCelebration();
}
