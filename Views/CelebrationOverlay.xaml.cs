using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class CelebrationOverlay : UserControl
{
    private CleanOutcome? _shownOutcome;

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
            _shownOutcome = null;
            return;
        }
        if (!ReferenceEquals(_shownOutcome, outcome)) FailureDetails.IsExpanded = false;
        _shownOutcome = outcome;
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
        var counts = new List<string>();
        if (outcome.MovedCount > 0)
            counts.Add(outcome.IsMixedUninstall
                ? Loc.T($"{outcome.MovedCount} élément{(outcome.MovedCount > 1 ? "s" : "")} traité{(outcome.MovedCount > 1 ? "s" : "")}", $"{outcome.MovedCount} item{(outcome.MovedCount == 1 ? "" : "s")} processed", $"已处理 {outcome.MovedCount} 项")
                : Loc.T($"{outcome.MovedCount} élément{(outcome.MovedCount > 1 ? "s" : "")} nettoyé{(outcome.MovedCount > 1 ? "s" : "")}", $"{outcome.MovedCount} item{(outcome.MovedCount == 1 ? "" : "s")} cleaned", $"已清理 {outcome.MovedCount} 项"));
        int skipped = outcome.SkippedCount ?? outcome.Failures.Count(f => f.Kind is CleanFailureKind.Skipped or CleanFailureKind.SharingSkipped);
        int failed = outcome.FailedCount ?? outcome.Failures.Count(f => f.Kind is not (CleanFailureKind.Skipped or CleanFailureKind.SharingSkipped or CleanFailureKind.Emptying or CleanFailureKind.Inventory));
        if (skipped > 0) counts.Add(Loc.T($"{skipped} ignoré(s)", $"{skipped} skipped", $"跳过 {skipped} 项"));
        if (failed > 0) counts.Add(Loc.T($"{failed} non nettoyé(s)", $"{failed} not cleaned", $"未清理 {failed} 项"));
        TxtItemCount.Text = string.Join(" · ", counts);
        TxtItemCount.Visibility = counts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtStatus.Visibility = outcome.RecycleBinEmptyRequested ? Visibility.Visible : Visibility.Collapsed;
        TxtStatus.Text = outcome.RecycleBinEmptied
            ? Loc.T("Corbeille vidée.", "Recycle Bin emptied.", "回收站已清空。")
            : Loc.T("La Corbeille n’a pas pu être entièrement vidée.", "Recycle Bin could not be completely emptied.", "回收站未能完全清空。");
        var itemFailures = outcome.Failures.Where(f => f.Kind != CleanFailureKind.Emptying).ToList();
        SkippedBanner.Visibility = outcome.Failures.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtSkippedSummary.Text = CleanResultText.Summary(itemFailures);
        TxtSkippedSummary.Visibility = itemFailures.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FailureDetails.Header = Loc.T("Voir les détails", "View details", "查看详情");
        TxtFailureDetails.Text = string.Join("\n", outcome.Failures.Select(CleanResultText.Detail));
        Visibility = Visibility.Visible;
    }

    private void BtnDone_Click(object sender, RoutedEventArgs e) => PurgeStore.Shared.DismissCelebration();
}
