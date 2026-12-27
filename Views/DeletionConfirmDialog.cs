using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;

namespace PurgeWin.Views;

/// Purge for Windows: confirms moving selected items to the
/// Windows Recycle Bin, highlighting any "Check first" (Medium) items at the top.
public static class DeletionConfirmDialog
{
#if PURGE_UX_TEST
    internal static Func<IEnumerable<string>, RunningAppDetector.Snapshot>? TestFindRunning { get; set; }
    internal static Func<ContentDialog, Task<ContentDialogResult>>? TestShow { get; set; }
    internal static Func<RunningAppDetector.Snapshot, Task<bool>>? TestClose { get; set; }
#endif
    private static readonly object DialogGateLock = new();
    private static readonly HashSet<XamlRoot> ActiveDialogs = new(ReferenceEqualityComparer.Instance);

    private static bool TryEnterDialog(XamlRoot? xamlRoot, out Action exit)
    {
        exit = static () => { };
        if (xamlRoot is null) return false;
        lock (DialogGateLock)
        {
            if (!ActiveDialogs.Add(xamlRoot)) return false;
        }
        exit = () => { lock (DialogGateLock) ActiveDialogs.Remove(xamlRoot); };
        return true;
    }

    internal static async Task ShowApprovalRejectedAsync(XamlRoot? xamlRoot)
    {
        if (xamlRoot is null || !TryEnterDialog(xamlRoot, out var exitDialog)) return;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                RequestedTheme = ThemeBrushes.IsDarkTheme() ? ElementTheme.Dark : ElementTheme.Light,
                Title = Loc.T("Nettoyage annulé", "Cleanup cancelled", "清理已取消"),
                Content = Loc.T(
                    "Les conditions de nettoyage ont changé. Aucun fichier n’a été supprimé. Vérifiez la sélection et réessayez.",
                    "Cleanup conditions changed. No files were deleted. Review your selection and try again.",
                    "清理条件已变化，未删除任何文件。请检查所选项目后重试。"),
                CloseButtonText = "OK",
            };
#if PURGE_UX_TEST
            if (TestShow is { } show) { await show(dialog); return; }
#endif
            await dialog.ShowAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            App.LogCrash("Cleanup approval dialog", ex);
        }
        finally { exitDialog(); }
    }

    public sealed record Candidate(string Title, string Subtitle, long Bytes, SafetyLevel Level, string? CacheKey = null);

    public static Task<bool> ConfirmAsync(XamlRoot? xamlRoot, IReadOnlyList<Candidate> candidates, Func<bool>? stillValid = null) =>
        ConfirmAsync(xamlRoot, candidates, stillValid, temporaryReview: null);

    internal static async Task<bool> ConfirmAsync(XamlRoot? xamlRoot, IReadOnlyList<Candidate> candidates, Func<bool>? stillValid,
        Func<CancellationToken, Task<FileDeleter.TemporaryCleanupPlan?>>? temporaryReview)
    {
        if (xamlRoot is null || candidates.Count == 0) return false;
        if (!TryEnterDialog(xamlRoot, out var exitDialog)) return false;
        try { return await ConfirmAsyncCore(xamlRoot, candidates, stillValid, temporaryReview); }
        finally { exitDialog(); }
    }

    private static async Task<bool> ConfirmAsyncCore(XamlRoot? xamlRoot, IReadOnlyList<Candidate> candidates, Func<bool>? stillValid,
        Func<CancellationToken, Task<FileDeleter.TemporaryCleanupPlan?>>? temporaryReview)
    {
        if (xamlRoot is null || candidates.Count == 0) return false;

        var resources = Application.Current.Resources;
        long totalBytes = candidates.Sum(c => c.Bytes);
        int checkCount = candidates.Count(c => c.Level != SafetyLevel.Safe);
        var keys = candidates.Select(c => c.CacheKey).OfType<string>();
#if PURGE_UX_TEST
        using var runningApps = TestFindRunning is { } find ? find(keys) : RunningAppDetector.FindRunning(keys);
#else
        using var runningApps = RunningAppDetector.FindRunning(keys);
#endif

        var rootPanel = new StackPanel { Spacing = 12, MaxWidth = 520 };

        rootPanel.Children.Add(new TextBlock
        {
            Text = Loc.T(
                "Purge envoie ces éléments dans la Corbeille Windows. Vous pourrez les restaurer si vous changez d'avis.",
                "Purge moves these items to the Windows Recycle Bin. You can restore anything if you change your mind."),
            Style = (Style)resources["CalloutText"],
            TextWrapping = TextWrapping.Wrap,
        });

        CheckBox? closeRunningCheck = null;
        if (runningApps.Apps.Count > 0)
            rootPanel.Children.Add(CreateRunningAppsPanel(runningApps.Apps, true, out closeRunningCheck));

        if (checkCount > 0)
        {
            var warnBorder = new Border
            {
                Background = ThemeBrushes.Get("StatusCheckFill"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 8),
            };
            warnBorder.Child = new TextBlock
            {
                Text = Loc.Format(
                    $"⚠ {checkCount} élément{(checkCount > 1 ? "s" : "")} marqué{(checkCount > 1 ? "s" : "")} « À vérifier » : assurez-vous de ne plus en avoir besoin.",
                    $"⚠ {checkCount} item{(checkCount > 1 ? "s" : "")} marked 'Check first': make sure you won't miss {(checkCount > 1 ? "them" : "it")}."),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeBrushes.Get("StatusCheckText"),
            };
            rootPanel.Children.Add(warnBorder);
        }

        var listStack = new StackPanel { Spacing = 6 };
        foreach (var item in candidates.OrderByDescending(c => c.Level != SafetyLevel.Safe).ThenByDescending(c => c.Bytes).Take(25))
        {
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Spacing = 2 };
            left.Children.Add(new TextBlock
            {
                Text = item.Title,
                Style = (Style)resources["RowTitleText"],
            });
            left.Children.Add(new TextBlock
            {
                Text = item.Subtitle,
                Style = (Style)resources["MetadataText"],
                Foreground = ThemeBrushes.Get("TextTertiary"),
            });

            var right = new TextBlock
            {
                Text = item.CacheKey == "user-temp" && temporaryReview is not null
                    ? Loc.T($"{ByteFormatter.Format(item.Bytes)} détectés", $"{ByteFormatter.Format(item.Bytes)} scanned",
                        $"扫描到 {ByteFormatter.Format(item.Bytes)}") : ByteFormatter.Format(item.Bytes),
                Style = (Style)resources["NumbersText"],
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeBrushes.Get("TextSecondary"),
            };
            Grid.SetColumn(right, 1);
            grid.Children.Add(left);
            grid.Children.Add(right);

            listStack.Children.Add(new Border
            {
                Style = (Style)resources["Card"],
                Padding = new Thickness(12, 8, 12, 8),
                Child = grid,
            });
        }

        rootPanel.Children.Add(new ScrollViewer
        {
            MaxHeight = 260,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = listStack,
        });

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = ThemeBrushes.IsDarkTheme() ? ElementTheme.Dark : ElementTheme.Light,
            Title = Loc.Format(
                $"Envoyer {candidates.Count} élément{(candidates.Count > 1 ? "s" : "")} ({ByteFormatter.Format(totalBytes)}) à la Corbeille ?",
                $"Move {candidates.Count} item{(candidates.Count > 1 ? "s" : "")} ({ByteFormatter.Format(totalBytes)}) to Recycle Bin?"),
            Content = new ScrollViewer { Content = rootPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = Math.Max(120, xamlRoot.Size.Height - 200) },
            PrimaryButtonText = temporaryReview is not null
                ? Loc.T("Envoyer à la Corbeille", "Move to Recycle Bin", "移入回收站")
                : Loc.Format(
                    $"Envoyer à la Corbeille ({ByteFormatter.Format(totalBytes)})",
                    $"Move to Recycle Bin ({ByteFormatter.Format(totalBytes)})"),
            CloseButtonText = Loc.T("Annuler", "Cancel"),
            DefaultButton = temporaryReview is not null ? ContentDialogButton.Close : ContentDialogButton.Primary,
        };
        if (!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
            dlg.Style = (Style)resources["PurgeDialogStyle"];

        StackPanel? reviewPanel = null;
        if (temporaryReview is not null)
        {
            dlg.IsPrimaryButtonEnabled = false;
            dlg.Title = Loc.T("Confirmer le nettoyage", "Confirm cleanup", "确认清理");
            reviewPanel = new StackPanel { Spacing = 5 };
            rootPanel.Children.Add(new Border
            {
                Style = (Style)resources["InsetCard"],
                Padding = new Thickness(12),
                Child = reviewPanel,
            });
            AddReviewLine(CheckingTemporaryText());
        }
        void AddReviewLine(string text, string style = "CalloutText") => reviewPanel?.Children.Add(new TextBlock
        {
            Style = (Style)resources[style], Text = text, TextWrapping = TextWrapping.Wrap,
        });

        var store = PurgeWin.ViewModels.PurgeStore.Shared;
        var expectedContext = store.CurrentScanContext;
        var modeRevision = store.ModeRevision;
        var mode = store.Mode;
        var categoryVersion = PermanentPolicy.CategoryVersion;
        var reviewCancellation = new CancellationTokenSource();
        bool modeInvalidated = false;

        bool StillValid() => !modeInvalidated
            && ReferenceEquals(store.CurrentScanContext, expectedContext)
            && store.ModeRevision == modeRevision && store.Mode == mode
            && PermanentPolicy.CategoryVersion == categoryVersion
            && (stillValid is null || stillValid());

        async Task UpdateReviewAsync()
        {
            if (temporaryReview is null || reviewPanel is null) return;
            var preview = await temporaryReview(reviewCancellation.Token);
            if (reviewCancellation.IsCancellationRequested || !StillValid()) return;
            reviewPanel.Children.Clear();
            AddReviewLine(Loc.T("Vérification des fichiers temporaires", "Temporary file review", "临时文件检查结果"), "HeadlineText");
            if (preview is null || !StillValid())
            {
                AddReviewLine(Loc.T("Vérification interrompue. Fermez cette fenêtre et réessayez.",
                    "Review stopped. Close this dialog and try again.", "检查已停止，请关闭弹窗后重试。"));
                return;
            }
            string scanned = ByteFormatter.Format(preview.Item.Bytes);
            string eligible = ByteFormatter.Format(preview.EstimatedBytes);
            int count = preview.Targets.Count;
            AddReviewLine(Loc.T($"{scanned} détectés lors de l’analyse", $"{scanned} scanned", $"扫描到 {scanned}"));
            AddReviewLine(Loc.T($"À envoyer à la Corbeille : {count} · {eligible}",
                $"Estimated to move to Recycle Bin: {count} · {eligible}", $"预计移入回收站 {count} 项 · {eligible}"));
            var retained = CleanResultText.SummarizeRetained(preview.Failures).ToList();
            string amount = CleanResultText.RetainedAmount(retained);
            AddReviewLine(Loc.T($"Seront conservés : {amount}", $"Expected to stay: {amount}", $"预计保留 {amount}"));
            foreach (var group in retained)
                AddReviewLine($"{CleanResultText.ReasonLabel(group.Reason)} · {CleanResultText.RetainedAmount([group])}", "MetadataText");
            dlg.IsPrimaryButtonEnabled = count > 0 || candidates.Any(candidate => candidate.CacheKey != "user-temp");
        }

        bool showing = false;
        void OnModeSwitched(object? sender, EventArgs e)
        {
            modeInvalidated = true;
            reviewCancellation.Cancel();
            if (!showing) return;
            try
            {
                if (dlg.DispatcherQueue is { } queue && !queue.HasThreadAccess) queue.TryEnqueue(dlg.Hide);
                else dlg.Hide();
            }
            catch { }
        }

        store.ModeSwitched += OnModeSwitched;
        Task review = Task.CompletedTask;
        ContentDialogResult result;
        try
        {
            review = UpdateReviewAsync();
            showing = true;
            result =
#if PURGE_UX_TEST
                TestShow is { } show ? await show(dlg) :
#endif
                await dlg.ShowAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Another window-level dialog already occupies this XamlRoot.
            // Never bypass confirmation: treat the conflict as cancelled.
            App.LogCrash("Deletion confirmation", ex);
            return false;
        }
        finally
        {
            showing = false;
            try
            {
                reviewCancellation.Cancel();
                await review;
            }
            finally
            {
                store.ModeSwitched -= OnModeSwitched;
                reviewCancellation.Dispose();
            }
        }
        if (result != ContentDialogResult.Primary || !dlg.IsPrimaryButtonEnabled || !StillValid()) return false;
        if (closeRunningCheck?.IsChecked == true && runningApps.Apps.Count > 0)
        {
#if PURGE_UX_TEST
            if (TestClose is { } close) return await close(runningApps) && StillValid();
#endif
            return await store.WaitForCleaningAppsAsync(runningApps, expectedContext, modeRevision) && StillValid();
        }
        return true;
    }

    internal static async Task<bool> ConfirmPermanentAsync(
        XamlRoot? xamlRoot, PermanentCleanPreparation? preparation, Func<bool>? stillValid = null)
    {
        if (xamlRoot is null || preparation is null || !preparation.HasTargets) return false;
        if (!TryEnterDialog(xamlRoot, out var exitDialog)) return false;
        try { return await ConfirmPermanentCoreAsync(xamlRoot, preparation, stillValid); }
        finally { exitDialog(); }
    }

    private static async Task<bool> ConfirmPermanentCoreAsync(
        XamlRoot xamlRoot, PermanentCleanPreparation preparation, Func<bool>? stillValid)
    {
        var store = PurgeWin.ViewModels.PurgeStore.Shared;
        var resources = Application.Current.Resources;
        var expectedModeRevision = store.ModeRevision;
        var expectedCategoryVersion = PermanentPolicy.CategoryVersion;
        var expectedContext = store.CurrentScanContext;
        var expectedScopeRevision = store.ScopeRevision;
        if (store.Mode != CleanupMode.Safe || preparation.ModeRevision != expectedModeRevision
            || preparation.CategoryVersion != expectedCategoryVersion)
            return false;

        var rootPanel = new StackPanel { Spacing = 12, MaxWidth = 520 };

        var warningStack = new StackPanel { Spacing = 4 };
        warningStack.Children.Add(new TextBlock
        {
            Text = Loc.T(
                "⚠ Suppression définitive irréversible",
                "⚠ Irreversible permanent deletion",
                "⚠ 不可逆永久删除"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeBrushes.Get("StatusCheckText"),
            TextWrapping = TextWrapping.Wrap,
        });
        warningStack.Children.Add(new TextBlock
        {
            Text = Loc.T(
                "Ces caches seront supprimés définitivement, sans passer par la Corbeille Windows ; cette action est irréversible après confirmation.",
                "These caches will be permanently deleted directly, bypassing the Windows Recycle Bin; they cannot be recovered after confirmation.",
                "这些缓存将被直接永久删除，不会进入 Windows 回收站，确认后无法恢复"),
            FontSize = 12,
            Foreground = ThemeBrushes.Get("StatusCheckText"),
            TextWrapping = TextWrapping.Wrap,
        });
        rootPanel.Children.Add(new Border
        {
            Name = "PermanentWarningStrip",
            Background = ThemeBrushes.Get("StatusCheckFill"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Child = warningStack,
        });

        rootPanel.Children.Add(new TextBlock
        {
            Text = Loc.T(
                $"Éléments sur liste blanche à supprimer définitivement ({preparation.Targets.Count} · {ByteFormatter.Format(preparation.LogicalBytes)})",
                $"Allowlisted items to permanently delete ({preparation.Targets.Count} · {ByteFormatter.Format(preparation.LogicalBytes)})",
                $"将被永久删除的白名单项目（{preparation.Targets.Count} · {ByteFormatter.Format(preparation.LogicalBytes)}）"),
            Style = (Style)resources["CalloutText"],
            TextWrapping = TextWrapping.Wrap,
        });

        var targetItems = new List<UIElement>(preparation.Targets.Count);
        foreach (var target in preparation.Targets.OrderByDescending(target => target.LogicalBytes))
        {
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { Spacing = 2 };
            left.Children.Add(new TextBlock
            {
                Text = target.DisplayTitle,
                Style = (Style)resources["RowTitleText"],
                TextWrapping = TextWrapping.Wrap,
            });
            left.Children.Add(new TextBlock
            {
                Text = target.TargetPath,
                Style = (Style)resources["MetadataText"],
                Foreground = ThemeBrushes.Get("TextTertiary"),
                TextWrapping = TextWrapping.Wrap,
            });
            var right = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(new TextBlock
            {
                Text = ByteFormatter.Format(target.LogicalBytes),
                Style = (Style)resources["NumbersText"],
                HorizontalAlignment = HorizontalAlignment.Right,
                Foreground = ThemeBrushes.Get("TextSecondary"),
            });
            right.Children.Add(new TextBlock
            {
                Text = Loc.T($"{target.FileCount} fichier(s)", $"{target.FileCount} file(s)", $"{target.FileCount} 个文件"),
                Style = (Style)resources["MetadataText"],
                HorizontalAlignment = HorizontalAlignment.Right,
                Foreground = ThemeBrushes.Get("TextTertiary"),
            });
            Grid.SetColumn(right, 1);
            grid.Children.Add(left);
            grid.Children.Add(right);
            targetItems.Add(new Border
            {
                Style = (Style)resources["Card"],
                Padding = new Thickness(12, 8, 12, 8),
                Child = grid,
            });
        }
        rootPanel.Children.Add(CreateReviewList("PermanentTargetList",
            Loc.T("Éléments à supprimer définitivement", "Items to permanently delete", "将永久删除的项目"),
            targetItems, 240));

        if (preparation.Denied.Count > 0)
        {
            rootPanel.Children.Add(new TextBlock
            {
                Text = Loc.T(
                    $"Écartés automatiquement ({preparation.Denied.Count})",
                    $"Skipped by policy ({preparation.Denied.Count})",
                    $"被策略自动跳过（{preparation.Denied.Count}）"),
                Style = (Style)resources["CalloutText"],
                TextWrapping = TextWrapping.Wrap,
            });
            var deniedItems = new List<UIElement>(preparation.Denied.Count);
            foreach (var denied in preparation.Denied)
            {
                var panel = new StackPanel { Spacing = 1 };
                panel.Children.Add(new TextBlock
                {
                    Text = denied.Title,
                    Style = (Style)resources["MetadataText"],
                    TextWrapping = TextWrapping.Wrap,
                });
                if (!string.IsNullOrWhiteSpace(denied.Path))
                    panel.Children.Add(new TextBlock
                    {
                        Text = denied.Path,
                        Style = (Style)resources["MetadataText"],
                        Foreground = ThemeBrushes.Get("TextTertiary"),
                        TextWrapping = TextWrapping.Wrap,
                    });
                panel.Children.Add(new TextBlock
                {
                    Text = denied.ReasonText,
                    Style = (Style)resources["MetadataText"],
                    Foreground = ThemeBrushes.Get("StatusCheckText"),
                    TextWrapping = TextWrapping.Wrap,
                });
                deniedItems.Add(new Border
                {
                    Background = ThemeBrushes.Get("FillSecondary"),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 6, 10, 6),
                    Child = panel,
                });
            }
            rootPanel.Children.Add(CreateReviewList("PermanentDeniedList",
                Loc.T("Éléments écartés automatiquement", "Items skipped by policy", "自动跳过的项目"),
                deniedItems, 150));
        }

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = ThemeBrushes.IsDarkTheme() ? ElementTheme.Dark : ElementTheme.Light,
            Title = Loc.T(
                $"Supprimer définitivement {preparation.Targets.Count} élément(s) ({ByteFormatter.Format(preparation.LogicalBytes)}) ?",
                $"Permanently delete {preparation.Targets.Count} item(s) ({ByteFormatter.Format(preparation.LogicalBytes)})?",
                $"永久删除 {preparation.Targets.Count} 项缓存（{ByteFormatter.Format(preparation.LogicalBytes)}）？"),
            Content = new ScrollViewer
            {
                Content = rootPanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = Math.Max(120, xamlRoot.Size.Height - 200),
            },
            PrimaryButtonText = Loc.T("Supprimer définitivement", "Permanently delete", "永久删除"),
            CloseButtonText = Loc.T("Annuler", "Cancel", "取消"),
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = preparation.HasTargets,
        };
        if (!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
            dlg.Style = (Style)resources["PurgeDialogStyle"];

        bool modeInvalidated = false;
        bool showing = false;
        void OnModeSwitched(object? sender, EventArgs e)
        {
            modeInvalidated = true;
            if (!showing) return;
            try
            {
                if (dlg.DispatcherQueue is { } queue && !queue.HasThreadAccess) queue.TryEnqueue(dlg.Hide);
                else dlg.Hide();
            }
            catch { }
        }

        bool StillValid() => !modeInvalidated
            && store.Mode == CleanupMode.Safe
            && store.ModeRevision == expectedModeRevision
            && PermanentPolicy.CategoryVersion == expectedCategoryVersion
            && store.ScopeRevision == expectedScopeRevision
            && ReferenceEquals(store.CurrentScanContext, expectedContext)
            && (stillValid is null || stillValid());

        store.ModeSwitched += OnModeSwitched;
        ContentDialogResult result;
        try
        {
            showing = true;
            result =
#if PURGE_UX_TEST
                TestShow is { } show ? await show(dlg) :
#endif
                await dlg.ShowAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Another window-level dialog already occupies this XamlRoot.
            // Never bypass confirmation: treat the conflict as cancelled.
            App.LogCrash("Permanent deletion confirmation", ex);
            return false;
        }
        finally
        {
            showing = false;
            store.ModeSwitched -= OnModeSwitched;
        }
        return result == ContentDialogResult.Primary && dlg.IsPrimaryButtonEnabled && StillValid();
    }

    private static ListView CreateReviewList(string name, string automationName, List<UIElement> items, double maxHeight)
    {
        var itemStyle = new Style(typeof(ListViewItem));
        itemStyle.Setters.Add(new Setter { Property = Control.HorizontalContentAlignmentProperty, Value = HorizontalAlignment.Stretch });
        itemStyle.Setters.Add(new Setter { Property = Control.PaddingProperty, Value = new Thickness(0) });
        itemStyle.Setters.Add(new Setter { Property = FrameworkElement.MinHeightProperty, Value = 0 });
        itemStyle.Setters.Add(new Setter { Property = FrameworkElement.MarginProperty, Value = new Thickness(0, 0, 0, 6) });
        var list = new ListView
        {
            Name = name,
            ItemsSource = items,
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = false,
            IsTabStop = true,
            MaxHeight = maxHeight,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemContainerStyle = itemStyle,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, automationName);
        return list;
    }

    /// <summary>
    /// Explains why a Safe-mode selection produced zero executable permanent
    /// targets instead of silently returning after the background review.
    /// </summary>
    internal static async Task ShowNoPermanentTargetsAsync(
        XamlRoot? xamlRoot, PermanentCleanPreparation? preparation)
    {
        if (xamlRoot is null || preparation is null || preparation.HasTargets || preparation.Denied.Count == 0) return;
        if (!TryEnterDialog(xamlRoot, out var exitDialog)) return;
        try { await ShowNoPermanentTargetsCoreAsync(xamlRoot, preparation); }
        finally { exitDialog(); }
    }

    private static async Task ShowNoPermanentTargetsCoreAsync(
        XamlRoot xamlRoot, PermanentCleanPreparation preparation)
    {
        var resources = Application.Current.Resources;
        var rootPanel = new StackPanel { Spacing = 10, MaxWidth = 520 };
        rootPanel.Children.Add(new TextBlock
        {
            Text = Loc.T(
                "Aucun élément sélectionné ne peut être supprimé définitivement selon la politique de sécurité. Voici pourquoi :",
                "None of the selected items can be permanently deleted under the safety policy. Reasons:",
                "所选项目均无法按安全策略永久删除，原因如下："),
            Style = (Style)resources["CalloutText"],
            TextWrapping = TextWrapping.Wrap,
        });
        var items = new List<UIElement>(preparation.Denied.Count);
        foreach (var denied in preparation.Denied)
        {
            var panel = new StackPanel { Spacing = 1 };
            panel.Children.Add(new TextBlock
            {
                Text = denied.Title,
                Style = (Style)resources["MetadataText"],
                TextWrapping = TextWrapping.Wrap,
            });
            if (!string.IsNullOrWhiteSpace(denied.Path))
                panel.Children.Add(new TextBlock
                {
                    Text = denied.Path,
                    Style = (Style)resources["MetadataText"],
                    Foreground = ThemeBrushes.Get("TextTertiary"),
                    TextWrapping = TextWrapping.Wrap,
                });
            panel.Children.Add(new TextBlock
            {
                Text = denied.ReasonText,
                Style = (Style)resources["MetadataText"],
                Foreground = ThemeBrushes.Get("StatusCheckText"),
                TextWrapping = TextWrapping.Wrap,
            });
            items.Add(new Border
            {
                Background = ThemeBrushes.Get("FillSecondary"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6, 10, 6),
                Child = panel,
            });
        }
        rootPanel.Children.Add(CreateReviewList("PermanentDeniedList",
            Loc.T("Éléments non supprimables et raisons", "Items that cannot be deleted and why", "无法删除的项目及原因"),
            items, 240));
        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = ThemeBrushes.IsDarkTheme() ? ElementTheme.Dark : ElementTheme.Light,
            Title = Loc.T(
                "Aucun élément supprimable définitivement",
                "No item can be permanently deleted",
                "没有可永久删除的项目"),
            Content = new ScrollViewer
            {
                Content = rootPanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = Math.Max(120, xamlRoot.Size.Height - 200),
            },
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close,
        };
        if (!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
            dlg.Style = (Style)resources["PurgeDialogStyle"];
#if PURGE_UX_TEST
        if (TestShow is { } show)
        {
            try { await show(dlg); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                App.LogCrash("No permanent targets dialog", ex);
            }
            return;
        }
#endif
        try { await dlg.ShowAsync(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Another window-level dialog already occupies this XamlRoot.
            App.LogCrash("No permanent targets dialog", ex);
        }
    }

    private static string CheckingTemporaryText() =>
        Loc.T("Vérification des fichiers temporaires…", "Checking temporary files…", "正在检查临时文件…");
    internal static Border CreateRunningAppsPanel(IReadOnlyList<RunningAppDetector.RunningAppInfo> apps,
        bool withCheckBox, out CheckBox? closeCheck)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = Loc.T("Ces applications associées sont ouvertes et utilisent peut-être les caches sélectionnés :",
                "These associated applications are running and may be using the selected caches:",
                "以下关联软件正在运行，可能正在使用所选缓存："),
            TextWrapping = TextWrapping.Wrap, FontSize = 12, FontWeight = FontWeights.SemiBold,
            Foreground = ThemeBrushes.Get("StatusCheckText"),
        });
        closeCheck = null;
        if (withCheckBox)
        {
            closeCheck = new CheckBox { IsChecked = false, FontSize = 12,
                Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Loc.T(
                    "Demander la fermeture normale des applications ci-dessous avant le nettoyage",
                    "Request a normal close of the applications below before cleaning",
                    "清理前请求下列软件正常退出") } };
            panel.Children.Add(closeCheck);
        }
        if (apps.Count > 4)
            panel.Children.Add(new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap,
                Text = Loc.T($"Faites défiler la liste complète ({apps.Count} applications)",
                    $"Scroll to view the complete list ({apps.Count} applications)",
                    $"滚动查看完整名单（共 {apps.Count} 个软件）") });
        var names = new StackPanel { Spacing = 4 };
        foreach (var app in apps)
            names.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12,
                Text = Loc.T($"{app.AppName} — {app.InstanceCount} processus, {app.WindowCount} fenêtres",
                    $"{app.AppName} — {app.InstanceCount} processes, {app.WindowCount} windows",
                    $"{app.AppName} — {app.InstanceCount} 个进程，{app.WindowCount} 个窗口") });
        var scroll = new ScrollViewer { Content = names, MaxHeight = 130, IsTabStop = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(scroll,
            Loc.T("Liste des applications à fermer", "Applications to request closing", "请求退出的软件名单"));
        panel.Children.Add(scroll);
        return new Border { Background = ThemeBrushes.Get("StatusCheckFill"), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8), Child = panel };
    }

}
