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
        TxtFreedBytes.Visibility = outcome.MovedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtFreedBytes.Text = ByteFormatter.Format(outcome.FreedBytes);
        TxtSubtitle.Text = (outcome.IsMaintenance || outcome.IsMixedUninstall)
            ? Loc.T("Taille traitée (estimation)", "Size processed (estimate)", "已处理项目大小（估算）")
            : outcome.MovedCount == 0
                ? Loc.T("Aucun élément déplacé vers la Corbeille", "No items moved to the Recycle Bin", "没有项目移入回收站")
                : outcome.RecycleBinEmptyRequested
                    ? Loc.T("Taille des éléments déplacés (estimation)", "Size of items moved (estimate)", "已移入项目大小（估算）")
                    : Loc.T("Déplacés vers la Corbeille (taille estimée, espace non encore libéré)",
                        "Moved to Recycle Bin (estimated size; space not yet freed)", "已移入回收站（大小为估算，空间尚未释放）");
        TxtSubtitle.Visibility = outcome.MovedCount == 0 && outcome.Failures.Any(f => f.MayBePartial)
            ? Visibility.Collapsed : Visibility.Visible;
        var counts = new List<string>();
        if (outcome.MovedCount > 0)
            counts.Add(outcome.IsMixedUninstall
                ? Loc.T($"{outcome.MovedCount} élément{(outcome.MovedCount > 1 ? "s" : "")} traité{(outcome.MovedCount > 1 ? "s" : "")}", $"{outcome.MovedCount} item{(outcome.MovedCount == 1 ? "" : "s")} processed", $"已处理 {outcome.MovedCount} 项")
                : Loc.T($"{outcome.MovedCount} élément{(outcome.MovedCount > 1 ? "s" : "")} nettoyé{(outcome.MovedCount > 1 ? "s" : "")}", $"{outcome.MovedCount} item{(outcome.MovedCount == 1 ? "" : "s")} cleaned", $"已清理 {outcome.MovedCount} 项"));
        int skipped = outcome.SkippedCount ?? outcome.Failures.Count(f => FileDeleter.IsSkipped(f.Kind));
        int failed = outcome.FailedCount ?? outcome.Failures.Count(f => !FileDeleter.IsSkipped(f.Kind)
            && f.Kind is not (CleanFailureKind.Emptying or CleanFailureKind.Inventory));
        if (skipped > 0) counts.Add(Loc.T($"{skipped} ignoré(s)", $"{skipped} skipped", $"跳过 {skipped} 项"));
        if (failed > 0) counts.Add(Loc.T($"{failed} non nettoyé(s)", $"{failed} not cleaned", $"未清理 {failed} 项"));
        TxtItemCount.Text = string.Join(" · ", counts);
        TxtItemCount.Visibility = counts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtStatus.Visibility = outcome.RecycleBinEmptyRequested ? Visibility.Visible : Visibility.Collapsed;
        TxtStatus.Text = outcome.RecycleBinEmptied
            ? Loc.T("Corbeille vidée.", "Recycle Bin emptied.", "回收站已清空。")
            : Loc.T("La Corbeille n’a pas pu être entièrement vidée.", "Recycle Bin could not be completely emptied.", "回收站未能完全清空。");
        TxtFailureSummary.Text = CleanResultText.Summary(outcome.Failures, skipped, failed);
        TxtFailureSummary.Visibility = TxtFailureSummary.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var retained = CleanResultText.SummarizeRetained(outcome.Failures).ToList();
        string retainedAmount = CleanResultText.RetainedAmount(retained);
        TxtRetained.Text = Loc.T($"Restés en place : {retainedAmount}", $"Left in place: {retainedAmount}", $"仍留在原处 {retainedAmount}");
        TxtRetained.Visibility = retained.Count > 0 && (retained.Any(group => group.KnownBytes > 0)
            || outcome.Failures.Any(failure => failure.SourceKey == "user-temp")) ? Visibility.Visible : Visibility.Collapsed;
        BtnUncleanedItems.Content = Loc.T("Voir les éléments non nettoyés", "View items not cleaned", "查看未清理项");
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
