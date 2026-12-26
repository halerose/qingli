using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;

namespace PurgeWin.Views;

internal static class UncleanedItemsDialog
{
    public static async Task ShowAsync(XamlRoot root, IReadOnlyList<CleanFailure> failures,
        IReadOnlyList<CleanRetentionSummary>? savedTotals = null, IReadOnlyList<string>? legacy = null)
    {
        var groups = failures.ToLookup(CleanResultText.GroupReason);
        var totals = (savedTotals is { Count: > 0 } ? savedTotals : CleanResultText.SummarizeRetained(failures)).ToList();
        if (groups.Contains(CleanRetentionReason.RecycleBin))
        {
            int count = groups[CleanRetentionReason.RecycleBin].Count();
            totals.Add(new(CleanRetentionReason.RecycleBin, count, 0, count));
        }

        var panel = new StackPanel { Spacing = 8 };
        if (totals.Count == 0 && legacy is { Count: > 0 })
            panel.Children.Add(DetailsText(string.Join("\n", legacy)));

        foreach (var total in totals)
        {
            var examples = groups[total.Reason].Take(50).Select(CleanResultText.Detail).ToList();
            int remaining = total.Count - examples.Count;
            if (remaining > 0)
                examples.Add(Loc.T($"{remaining} autre(s) élément(s) non affiché(s)",
                    $"{remaining} more item(s) not shown", $"还有 {remaining} 项未显示明细"));
            string reason = CleanResultText.ReasonLabel(total.Reason);
            panel.Children.Add(new Expander
            {
                Header = $"{reason} · {CleanResultText.RetainedAmount([total])}",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = DetailsText(string.Join("\n", examples)),
            });
        }

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = ThemeBrushes.IsDarkTheme() ? ElementTheme.Dark : ElementTheme.Light,
            Title = failures.Any(f => f.MayBePartial) ? Loc.T("Détails", "Details", "详情")
                : Loc.T("Éléments non nettoyés", "Items not cleaned", "未清理项"),
            Content = new ScrollViewer
            {
                MaxHeight = Math.Max(120, Math.Min(360, root.Size.Height - 200)),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = panel,
            },
            CloseButtonText = Loc.T("Fermer", "Close", "关闭"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
            dialog.Style = (Style)Application.Current.Resources["PurgeDialogStyle"];
        await dialog.ShowAsync();
    }

    private static TextBlock DetailsText(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
        Style = (Style)Application.Current.Resources["CalloutText"],
    };
}
