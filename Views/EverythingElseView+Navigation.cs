using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace PurgeWin.Views;

public sealed partial class EverythingElseView
{
    private void RefreshEntries()
    {
        string search = FolderSearch?.Text?.Trim() ?? "";
        var query = _entries.Where(i => _bucket == 0 || (int)i.Bucket == _bucket - 1)
            .Where(i => search.Length == 0 || i.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || i.FullPath.Contains(search, StringComparison.OrdinalIgnoreCase));
        CloseGroupDetails();
        var matches = query.OrderByDescending(i => i.Bytes).ToArray();
        _visible = SmallFileGrouping.Apply(matches, _path != null || !Store.IsAllDrives,
            Store.Settings.GroupSmallFiles ? Store.Settings.SmallFileThresholdBytes : 0);
        if (_selected != null && !_visible.Any(i => i.Id == _selected.Id)) _selected = null;

        if (Bucket1Size != null) Bucket1Size.Text = FormatBucketSize(EverythingElseBucket.ManagedInApps);
        if (Bucket2Size != null) Bucket2Size.Text = FormatBucketSize(EverythingElseBucket.YourFiles);
        if (Bucket3Size != null) Bucket3Size.Text = FormatBucketSize(EverythingElseBucket.LeftAlone);
        if (Bucket4Size != null) Bucket4Size.Text = FormatBucketSize(EverythingElseBucket.ManagedByWindows);

        _syncing = true;
        if (BucketPicker != null) BucketPicker.SelectedIndex = _bucket;
        _syncing = false;
        UpdateCoverage();
        if (MapCard != null && MapEmpty != null)
        {
            bool hasTiles = _visible.Any(i => i.Bytes > 0);
            MapCard.Visibility = hasTiles ? Visibility.Visible : Visibility.Collapsed;
            MapEmpty.Visibility = _hasResults && !hasTiles ? Visibility.Visible : Visibility.Collapsed;
        }
        UpdateInspector();
        RenderTreemap();
    }

    private string FormatBucketSize(EverythingElseBucket bucket) =>
        ByteFormatter.FormatRoundedUp(_entries.Where(i => i.Bucket == bucket).Sum(i => i.Bytes));

    private void UpdateCoverage()
    {
        if (RootCoverage == null) return;
        bool showCoverage = _path == null && _hasResults && Store.DiskTotal > 0;
        RootCoverage.Visibility = showCoverage ? Visibility.Visible : Visibility.Collapsed;
        if (!showCoverage) return;

        long used = Store.DiskUsed;
        long found = _entries.Sum(i => i.Bytes);
        string usedText = ByteFormatter.FormatRoundedUp(used);
        string freeText = ByteFormatter.FormatRoundedUp(Store.DiskFree);
        string totalText = ByteFormatter.FormatRoundedUp(Store.DiskTotal);
        string foundText = ByteFormatter.FormatRoundedUp(found);
        VolumeUsage.Text = Loc.Format(
            $"{usedText} utilisés · {freeText} disponibles · {totalText} au total",
            $"{usedText} used · {freeText} available · {totalText} total");
        if (found < used)
        {
            string difference = ByteFormatter.FormatRoundedUp(used - found);
            ScanCoverage.Text = Loc.Format(
                $"{foundText} trouvés par l’analyse · environ {difference} utilisés sans détail",
                $"Scan found {foundText} · about {difference} of used space without detail");
        }
        else
            ScanCoverage.Text = Loc.Format($"{foundText} trouvés par l’analyse", $"Scan found {foundText}");
    }

    private void BuildBreadcrumbs()
    {
        if (Breadcrumbs == null) return;
        BackLabel.Text = _path == null ? Loc.T("Retour à la vue d’ensemble", "Back to overview")
            : Loc.T("Dossier parent", "Up one level");
        AutomationProperties.SetName(BackBtn, BackLabel.Text);
        Breadcrumbs.Children.Clear();
        AddCrumb(Store.ScopeTitle, null);
        if (_path != null)
        {
            var root = Path.GetPathRoot(_path)!;
            if (Store.IsAllDrives) AddCrumb(root.TrimEnd('\\'), root);
            var current = root;
            foreach (var part in _path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                AddCrumb(part, current);
            }
        }
    }

    private void AddCrumb(string label, string? path)
    {
        if (Breadcrumbs.Children.Count > 0)
            Breadcrumbs.Children.Add(new FontIcon { Glyph = "\uE76C", FontSize = 8, Foreground = ThemeBrushes.Get(this, "TextSecondary") });
        if (string.Equals(_path, path, StringComparison.OrdinalIgnoreCase))
        {
            var current = new TextBlock { Text = label, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Margin = new(8, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(current, path ?? label);
            Breadcrumbs.Children.Add(current);
            return;
        }
        var button = new Button { Content = label, Padding = new(8, 4, 8, 4), FontSize = 12, CornerRadius = new(6) };
        ToolTipService.SetToolTip(button, path ?? label);
        button.Click += async (_, _) => await NavigateAsync(path, restoreOffset: true);
        Breadcrumbs.Children.Add(button);
    }

    private void RevealCurrentBreadcrumb()
    {
        int version = ++_breadcrumbNavigationVersion;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (version != _breadcrumbNavigationVersion || !IsLoaded) return;
            BreadcrumbScroll.UpdateLayout();
            if (BreadcrumbScroll.ScrollableWidth > 0)
                BreadcrumbScroll.ChangeView(BreadcrumbScroll.ScrollableWidth, null, null, !BreadcrumbAnimationsEnabled);
        });
    }

    private void OnBreadcrumbWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if ((e.KeyModifiers & VirtualKeyModifiers.Shift) == 0) return;
        var wheel = e.GetCurrentPoint(BreadcrumbScroll).Properties;
        if (wheel.IsHorizontalMouseWheel || wheel.MouseWheelDelta == 0 || BreadcrumbScroll.ScrollableWidth <= 0) return;
        ScrollBreadcrumbWheel(wheel.MouseWheelDelta);
        e.Handled = true;
    }

    internal void ScrollBreadcrumbWheel(int delta) =>
        BreadcrumbScroll.ChangeView(BreadcrumbScroll.HorizontalOffset - delta, null, null, true);

    private void UpdateInspector()
    {
        if (SelectedNameText == null) return;
        SelectedNameText.Text = _selected?.DisplayName ?? Loc.T("Sélectionnez un élément", "Select an item");
        SelectedSizeText.Text = _selected?.SizeText ?? "";
        SelectedDescText.Text = _selected?.LocationText ?? Loc.T("Ouvrez un dossier ou sélectionnez un fichier pour voir ses détails.",
            "Open a folder or select a file for its details.");
        SelectedAdviceText.Text = _selected?.ActionAdvice ?? "";
        if (ExploreBtn != null) ExploreBtn.IsEnabled = _selected is { IsDirectory: true, FullPath.Length: > 0 };
        if (RevealBtn != null) RevealBtn.IsEnabled = !string.IsNullOrEmpty(_selected?.FullPath);
        if (CopyPathBtn != null)
        {
            CopyPathBtn.IsEnabled = !string.IsNullOrEmpty(_selected?.FullPath);
            ToolTipService.SetToolTip(CopyPathBtn, Loc.T("Copier le chemin", "Copy path"));
        }
    }

    private async void OnExploreClick(object sender, RoutedEventArgs e)
    {
        if (_selected is { IsDirectory: true } entry) await NavigateAsync(entry.FullPath);
    }

    private void OnRevealSelectedClick(object sender, RoutedEventArgs e) => ExplorerReveal.Show(_selected?.FullPath);

    private void OnCopyPath(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_selected?.FullPath)) return;
        var data = new DataPackage(); data.SetText(_selected.FullPath); Clipboard.SetContent(data);
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) { if (!_syncing) RefreshEntries(); }

    private void OnBucketChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && BucketPicker.SelectedIndex >= 0) { _bucket = BucketPicker.SelectedIndex; RefreshEntries(); }
    }

    private void OnBucketClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out int bucket))
        {
            _bucket = _bucket == bucket + 1 ? 0 : bucket + 1;
            RefreshEntries();
        }
    }

    private void OnGroupingChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing || SmallFileThreshold == null || ApplyThresholdBtn == null) return;
        bool enabled = GroupSmallFilesCheck.IsChecked == true;
        Store.Settings.GroupSmallFiles = enabled;
        SmallFileThreshold.IsEnabled = ApplyThresholdBtn.IsEnabled = enabled;
        SmallFileThreshold.Text = (Store.Settings.SmallFileThresholdBytes / 1_000_000m).ToString(Loc.FormattingCulture);
        ThresholdError.Visibility = Visibility.Collapsed;
        Store.SaveSettings();
        RefreshEntries();
    }

    private void OnApplyThreshold(object sender, RoutedEventArgs e) => ApplyThreshold();

    private void OnThresholdKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { ApplyThreshold(); e.Handled = true; }
    }

    private void ApplyThreshold()
    {
        if (!decimal.TryParse(SmallFileThreshold.Text, System.Globalization.NumberStyles.AllowDecimalPoint,
                Loc.FormattingCulture, out var mb)
            || mb <= 0 || mb > SmallFileGrouping.MaximumThreshold / 1_000_000m
            || decimal.Truncate(mb * 1_000_000m) != mb * 1_000_000m)
        {
            ThresholdError.Visibility = Visibility.Visible;
            SmallFileThreshold.Focus(FocusState.Programmatic);
            return;
        }
        ThresholdError.Visibility = Visibility.Collapsed;
        Store.Settings.SmallFileThresholdBytes = (long)(mb * 1_000_000m);
        Store.SaveSettings();
        RefreshEntries();
    }

    private void CloseGroupDetails()
    {
        if (GroupDetails == null || GroupMembersList == null) return;
        if (_selected != null && GroupMembersList.ItemsSource is IReadOnlyList<EverythingElseFolder> members
            && members.Contains(_selected)) _selected = null;
        if (GroupDetails.Visibility == Visibility.Visible && IsFocusWithin(GroupDetails, false))
            FolderSearch.Focus(IsKeyboardFocusWithin(GroupDetails) ? FocusState.Keyboard : FocusState.Programmatic);
        GroupDetails.Visibility = Visibility.Collapsed;
        GroupMembersList.ItemsSource = null;
        UpdateInspector();
    }

    private bool IsKeyboardFocusWithin(DependencyObject ancestor) => IsFocusWithin(ancestor, true);

    private bool IsFocusWithin(DependencyObject ancestor, bool keyboardOnly)
    {
        if (XamlRoot == null || FocusManager.GetFocusedElement(XamlRoot) is not FrameworkElement focus
            || (keyboardOnly && focus.FocusState != FocusState.Keyboard)) return false;
        for (DependencyObject? current = focus; current != null; current = VisualTreeHelper.GetParent(current))
            if (current == ancestor) return true;
        return false;
    }

    private void OnCloseGroup(object sender, RoutedEventArgs e) => CloseGroupDetails();
}
