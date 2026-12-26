using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class CelebrationOverlay : UserControl
{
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
        int uncertain = outcome.Failures.Count(f => f.MayBePartial);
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
        TxtFailureSummary.Text = CleanResultText.Summary(outcome.Failures, skipped, failed);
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

    private void BtnDone_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.DismissCelebration();
}
