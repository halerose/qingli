#if PURGE_UX_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using PurgeWin.Controls;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class MainWindow
{
    private async Task RunComboBoxProbeAsync()
    {
        var store = PurgeStore.Shared;
        var results = new List<string>();
        void Check(bool passed, string label) => results.Add((passed ? "PASS " : "FAIL ") + label);
        var originalItems = store.CacheItems.ToArray();
        var originalFilter = store.CurrentFilter;
        var originalSort = store.CurrentSort;
        var originalLanguage = Loc.CurrentLanguage;
        var originalAppearance = store.Settings.Appearance;
        var originalSize = AppWindow.Size;
        var originalTab = store.SelectedTab;
        var originalMode = store.Mode;
        var originalDevSort = store.DevSort;
        var originalLargeBytes = store.LargeMinBytes;
        var originalLargeAge = store.LargeMinAgeDays;
        var originalOneDriveSort = store.OneDriveSort;
        var originalUninstallSort = store.UninstallSortOption;
        var originalStaleDays = store.Settings.StaleProjectDays;
        var originalScheduledFrequency = store.Settings.ScheduledFrequency;
        try
        {
            await Task.Delay(300);
            if (store.Mode != CleanupMode.Careful && !store.TrySwitchMode(CleanupMode.Careful))
                throw new InvalidOperationException("Careful mode is required for the ComboBox probe.");
            store.SetLanguage("zh");
            ThemeBrushes.ApplyAppearance("light", this);
            AppWindow.Resize(new(1040, 800));
            await Task.Delay(240);

            var stamp = new DateTime(2026, 1, 10, 12, 0, 0, DateTimeKind.Local);
            CacheItem Make(string key, string title, string tag, long bytes, DateTime modified) => new()
            {
                Entry = new CatalogEntry
                {
                    Key = key, Tag = tag, Mode = "folder",
                    DisplayNameFr = title, DisplayNameEn = title,
                    ExplanationFr = "Fixture explanation", ExplanationEn = "Fixture explanation",
                },
                Paths = [Path.Combine(Path.GetTempPath(), "purge-sort-combobox-fixture", key)],
                Bytes = bytes, LastModified = modified
            };
            CacheItem[] fixtures =
            [
                Make("fixture-sort-safe-alpha", "Alpha Cache", "safe", 300_000_000, stamp.AddDays(-2)),
                Make("fixture-sort-safe-bravo", "Bravo Cache", "safe", 100_000_000, stamp),
                Make("fixture-sort-safe-charlie", "Charlie Cache", "safe", 200_000_000, stamp.AddDays(-5)),
                Make("fixture-sort-check-delta", "Delta Update", "medium", 50_000_000, stamp.AddDays(-3)),
                Make("fixture-sort-check-echo", "Echo Update", "medium", 90_000_000, stamp.AddDays(-1)),
                Make("fixture-sort-check-foxtrot", "Foxtrot Update", "medium", 70_000_000, stamp.AddDays(-7)),
            ];
            store.CacheItems.Clear();
            foreach (var fixture in fixtures) store.CacheItems.Add(fixture);
            store.SetFilter(SafetyFilter.Safe);
            store.SetSort(SortOrder.Largest);

            async Task<bool> WaitForAsync(Func<bool> condition, int attempts = 120)
            {
                for (int i = 0; i < attempts; i++)
                {
                    if (condition()) return true;
                    await Task.Delay(25);
                }
                return condition();
            }
            async Task<bool> RespondsAsync()
            {
                var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!DispatcherQueue.TryEnqueue(() => signal.TrySetResult(true))) return false;
                var completed = await Task.WhenAny(signal.Task, Task.Delay(2000));
                return completed == signal.Task && signal.Task.Result;
            }
            static Popup? DropDownPopup(ComboBox combo) =>
                VisualTreeHelper.GetChildrenCount(combo) > 0 && VisualTreeHelper.GetChild(combo, 0) is FrameworkElement templateRoot
                    ? templateRoot.FindName("Popup") as Popup
                    : null;
            static bool ClosedStateStoryboardIntact(ComboBox combo) =>
                VisualTreeHelper.GetChildrenCount(combo) > 0 && VisualTreeHelper.GetChild(combo, 0) is FrameworkElement templateRoot
                && VisualStateManager.GetVisualStateGroups(templateRoot)
                    .Where(group => group.Name == "DropDownStates")
                    .SelectMany(group => group.States)
                    .Any(state => state.Name == "Closed" && state.Storyboard is not null);
            async Task<bool> WaitPopupClosedAsync(ComboBox combo, int attempts = 80)
            {
                var popup = DropDownPopup(combo);
                return await WaitForAsync(() => !combo.IsDropDownOpen && (popup is null || !popup.IsOpen), attempts);
            }
            bool closedStoryboardsIntact = true;
            void TrackTemplate(ComboBox combo) => closedStoryboardsIntact &= ClosedStateStoryboardIntact(combo);
            async Task<bool> ChooseAsync(ComboBox combo, int index)
            {
                if (index < 0 || index >= combo.Items.Count || combo.Items[index] is not ComboBoxItem item) return false;
                if (combo.IsDropDownOpen) combo.IsDropDownOpen = false;
                combo.IsDropDownOpen = true;
                bool opened = await WaitForAsync(() => combo.IsDropDownOpen && item.IsLoaded && item.ActualHeight > 0, 80);
                if (!opened) return false;
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(item);
                if (peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
                {
                    invoke.Invoke();
                }
                else if (peer?.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider selection)
                {
                    selection.Select();
                }
                else
                {
                    combo.SelectedIndex = index;
                    if (combo.IsDropDownOpen) combo.IsDropDownOpen = false;
                }
                await WaitForAsync(() => combo.SelectedIndex == index && !combo.IsDropDownOpen, 80);
                bool popupClosed = await WaitPopupClosedAsync(combo);
                return combo.SelectedIndex == index && popupClosed;
            }
            static T? FindDescendant<T>(DependencyObject? parent) where T : DependencyObject
            {
                if (parent is null) return null;
                if (parent is T match) return match;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                    if (FindDescendant<T>(VisualTreeHelper.GetChild(parent, i)) is { } found) return found;
                return null;
            }
            void Invoke(Button button)
            {
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button);
                ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            }
            static IEnumerable<DependencyObject> Descendants(DependencyObject root)
            {
                int count = VisualTreeHelper.GetChildrenCount(root);
                for (int i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(root, i);
                    yield return child;
                    foreach (var nested in Descendants(child)) yield return nested;
                }
            }
            static string? RenderedTextFor(DependencyObject root, object item)
            {
                if (root is TextBlock rootBlock && ReferenceEquals(rootBlock.DataContext, item) && !string.IsNullOrEmpty(rootBlock.Text))
                    return rootBlock.Text;
                foreach (var descendant in Descendants(root))
                    if (descendant is TextBlock block && ReferenceEquals(block.DataContext, item) && !string.IsNullOrEmpty(block.Text))
                        return block.Text;
                return null;
            }
            static string? OptionText(ComboBox combo, int index)
            {
                if (combo.ContainerFromIndex(index) is not FrameworkElement container) return null;
                return RenderedTextFor(container, combo.Items[index]) ?? FindDescendant<TextBlock>(container)?.Text;
            }
            async Task<bool> OpenDropDownAsync(ComboBox combo)
            {
                if (combo.IsDropDownOpen) combo.IsDropDownOpen = false;
                combo.IsDropDownOpen = true;
                return await WaitForAsync(() => combo.IsDropDownOpen && DropDownPopup(combo) is { IsOpen: true } && combo.Items.Count > 0
                    && combo.ContainerFromIndex(0) is FrameworkElement { IsLoaded: true, ActualHeight: > 0 }, 120);
            }
            async Task<bool> CloseDropDownAsync(ComboBox combo)
            {
                if (combo.IsDropDownOpen) combo.IsDropDownOpen = false;
                await WaitForAsync(() => !combo.IsDropDownOpen, 80);
                bool closed = await WaitPopupClosedAsync(combo);
                await Task.Delay(80);
                return closed;
            }
            static string[] InlineComboTexts(ComboBox combo) =>
                combo.Items.OfType<ComboBoxItem>().Select(item => item.Content?.ToString() ?? "").ToArray();
            static string? ClosedDisplayText(ComboBox combo) =>
                Descendants(combo).OfType<TextBlock>()
                    .Where(text => text.Visibility == Visibility.Visible && text.ActualHeight > 0 && !string.IsNullOrWhiteSpace(text.Text))
                    .Select(text => text.Text)
                    .FirstOrDefault();
            async Task<string?> WaitClosedTextAsync(ComboBox combo, string expected)
            {
                string? current = null;
                for (int i = 0; i < 100; i++)
                {
                    current = ClosedDisplayText(combo);
                    if (current == expected) return current;
                    await Task.Delay(25);
                }
                return current;
            }
            async Task VerifyClosedDisplayFollowsLanguageAsync(ComboBox combo, string label)
            {
                bool ok = true;
                string detail = "";
                foreach (var language in new[] { "zh", "en", "fr", "zh" })
                {
                    Loc.SetLanguage(language);
                    await Task.Delay(170);
                    var options = InlineComboTexts(combo);
                    int index = combo.SelectedIndex;
                    string expected = index >= 0 && index < options.Length ? options[index] : "";
                    string? current = await WaitClosedTextAsync(combo, expected);
                    if (index < 0 || index >= options.Length || string.IsNullOrWhiteSpace(expected) || current != expected)
                    {
                        ok = false;
                        detail = $"{language}: closed={current ?? "<blank>"} expected={expected}";
                        break;
                    }
                }
                Check(ok, $"{label} closed ComboBox display follows the zh/en/fr selected option and is never blank"
                    + (ok ? "" : $" ({detail})"));
            }
            async Task VerifyOpenLanguageRefreshAsync(ComboBox combo, string label, string[] expectedEnglish,
                Func<bool>? unchangedState = null)
            {
                if (Loc.CurrentLanguage != "fr")
                {
                    Loc.SetLanguage("fr");
                    await Task.Delay(180);
                }
                var before = InlineComboTexts(combo);
                var selectedBefore = combo.SelectedIndex;
                if (!await OpenDropDownAsync(combo))
                {
                    Check(false, $"{label} opens for the open-dropdown language probe");
                    return;
                }
                int languageNotifications = 0;
                void OnLanguageChanged() => languageNotifications++;
                Loc.LanguageChanged += OnLanguageChanged;
                try
                {
                    Loc.SetLanguage("en");
                    bool responsive = await RespondsAsync();
                    await Task.Delay(80);
                    var whileOpen = InlineComboTexts(combo);
                    bool untouched = combo.IsDropDownOpen && DropDownPopup(combo) is { IsOpen: true } && whileOpen.SequenceEqual(before)
                        && combo.SelectedIndex == selectedBefore && (unchangedState?.Invoke() ?? true);
                    bool closedPopup = await CloseDropDownAsync(combo);
                    bool refreshed = await WaitForAsync(() => InlineComboTexts(combo).SequenceEqual(expectedEnglish)
                        && combo.SelectedIndex == selectedBefore, 100);
                    await Task.Delay(60);
                    Check(responsive && untouched && refreshed && closedPopup && languageNotifications == 1
                        && (unchangedState?.Invoke() ?? true) && await RespondsAsync(),
                        $"{label} stays untouched while open during a language change and refreshes after closing with its Popup dismissed");
                }
                finally
                {
                    Loc.LanguageChanged -= OnLanguageChanged;
                    if (combo.IsDropDownOpen) combo.IsDropDownOpen = false;
                }
            }
            static double ContrastRatio(Windows.UI.Color first, Windows.UI.Color second)
            {
                static double Linear(byte component)
                {
                    double value = component / 255.0;
                    return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
                }
                static double Luminance(Windows.UI.Color color) =>
                    0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
                double a = Luminance(first), b = Luminance(second);
                return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
            }
            static Windows.UI.Color Composite(Windows.UI.Color top, Windows.UI.Color bottom)
            {
                double alpha = top.A / 255.0;
                byte Channel(byte upper, byte lower) => (byte)Math.Round(upper * alpha + lower * (1 - alpha));
                return Windows.UI.Color.FromArgb(255, Channel(top.R, bottom.R), Channel(top.G, bottom.G), Channel(top.B, bottom.B));
            }

            store.SelectedTab = AppTab.AppCaches;
            await Task.Delay(320);
            var appCachesView = DetailHost.Children.OfType<AppCachesView>().SingleOrDefault();
            Check(appCachesView is not null, "App Caches view is hosted for the sort ComboBox probe");
            if (appCachesView is null) throw new InvalidOperationException("App Caches view was not created.");
            var sortCombo = appCachesView.FindName("CmbSort") as ComboBox;
            var tabSafe = appCachesView.FindName("TabSafeBtn") as Button;
            var tabCheck = appCachesView.FindName("TabCheckBtn") as Button;
            var tabManual = appCachesView.FindName("TabManualBtn") as Button;
            Check(sortCombo is not null && sortCombo.Items.Count == 3 && sortCombo.SelectedIndex == 0
                && tabSafe is not null && tabCheck is not null && tabManual is not null,
                "Sort ComboBox exposes its three options before interaction");
            if (sortCombo is null || tabSafe is null || tabCheck is null || tabManual is null)
                throw new InvalidOperationException("Sort ComboBox controls were not found.");
            TrackTemplate(sortCombo);
            await VerifyClosedDisplayFollowsLanguageAsync(sortCombo, "App Caches sort ComboBox");
            Check(InlineComboTexts(sortCombo).SequenceEqual(new[] { "从大到小", "名称", "修改时间" })
                && await WaitClosedTextAsync(sortCombo, "从大到小") == "从大到小",
                "App Caches sort ComboBox shows the Chinese options and selected value instead of French");

            var sortCases = new (int Index, string Label, SortOrder Sort, string[] SafeTitles, string[] CheckTitles)[]
            {
                (1, "Name", SortOrder.Name,
                    ["Alpha Cache", "Bravo Cache", "Charlie Cache"],
                    ["Delta Update", "Echo Update", "Foxtrot Update"]),
                (2, "Date modified", SortOrder.DateModified,
                    ["Bravo Cache", "Alpha Cache", "Charlie Cache"],
                    ["Echo Update", "Delta Update", "Foxtrot Update"]),
                (0, "Largest", SortOrder.Largest,
                    ["Alpha Cache", "Charlie Cache", "Bravo Cache"],
                    ["Echo Update", "Foxtrot Update", "Delta Update"]),
            };
            foreach (var (index, label, sort, safeOrder, checkOrder) in sortCases)
            {
                foreach (var (tabButton, tabFilter, expectedOrder, otherButton, otherFilter) in new[]
                {
                    (tabSafe, SafetyFilter.Safe, safeOrder, tabCheck, SafetyFilter.CheckFirst),
                    (tabCheck, SafetyFilter.CheckFirst, checkOrder, tabSafe, SafetyFilter.Safe),
                })
                {
                    if (store.CurrentFilter != tabFilter)
                    {
                        Invoke(tabButton);
                        await WaitForAsync(() => store.CurrentFilter == tabFilter, 80);
                        await Task.Delay(80);
                    }
                    bool chosen = await ChooseAsync(sortCombo, index);
                    bool applied = await WaitForAsync(() => store.CurrentSort == sort
                        && store.FilteredCacheItems.Select(item => item.Title).SequenceEqual(expectedOrder), 80);
                    Check(chosen && applied && !sortCombo.IsDropDownOpen && sortCombo.SelectedIndex == index,
                        $"Choosing {label} from the open {tabFilter} sort dropdown collapses it, applies the sort and leaves the UI thread responsive");
                    Invoke(otherButton);
                    bool switched = await WaitForAsync(() => store.CurrentFilter == otherFilter, 80);
                    Invoke(tabButton);
                    bool returned = await WaitForAsync(() => store.CurrentFilter == tabFilter, 80);
                    Check(switched && returned && await RespondsAsync(),
                        $"Other controls keep responding after choosing {label} on the {tabFilter} tab");
                }
            }

            if (store.CurrentFilter != SafetyFilter.CheckFirst)
            {
                Invoke(tabCheck);
                await WaitForAsync(() => store.CurrentFilter == SafetyFilter.CheckFirst, 80);
                await Task.Delay(80);
            }
            for (int round = 0; round < 3; round++)
            {
                foreach (int index in new[] { 1, 2, 0 })
                {
                    var expectedSort = index switch { 1 => SortOrder.Name, 2 => SortOrder.DateModified, _ => SortOrder.Largest };
                    bool chosen = await ChooseAsync(sortCombo, index);
                    bool applied = await WaitForAsync(() => store.CurrentSort == expectedSort, 80);
                    Check(chosen && applied && !sortCombo.IsDropDownOpen && await RespondsAsync(),
                        $"Rapid repeated sort selection {round + 1}.{index} on the Check first tab never freezes the window");
                }
            }
            Invoke(tabManual);
            bool manualSwitched = await WaitForAsync(() => store.CurrentFilter == SafetyFilter.ManualOnly, 80);
            await Task.Delay(60);
            bool manualChosen = await ChooseAsync(sortCombo, 2);
            bool manualApplied = await WaitForAsync(() => store.CurrentSort == SortOrder.DateModified, 80);
            Check(manualSwitched && manualChosen && manualApplied && !sortCombo.IsDropDownOpen,
                "Sort ComboBox also works on the Manual cleanup tab");
            Invoke(tabSafe);
            await WaitForAsync(() => store.CurrentFilter == SafetyFilter.Safe, 80);

            foreach (var (theme, dark) in new[] { ("light", false), ("dark", true) })
            {
                ThemeBrushes.ApplyAppearance(theme, this);
                await Task.Delay(220);
                sortCombo.IsDropDownOpen = true;
                var opened = await WaitForAsync(() =>
                {
                    var first = sortCombo.Items[0] as ComboBoxItem;
                    return sortCombo.IsDropDownOpen && first is { IsLoaded: true, ActualHeight: > 0 };
                }, 80);
                var probeItem = (ComboBoxItem)sortCombo.Items[0];
                var foreground = (probeItem.Foreground ?? FindDescendant<TextBlock>(probeItem)?.Foreground) as SolidColorBrush;
                var backdrop = ThemeBrushes.Get("SurfaceCard", dark).Color;
                var effectiveForeground = foreground is null ? backdrop : Composite(foreground.Color, backdrop);
                Check(opened && foreground is not null
                    && ContrastRatio(effectiveForeground, backdrop) >= 4.5,
                    $"{theme} sort dropdown options keep readable contrast ({foreground?.Color} on {backdrop})");
                sortCombo.IsDropDownOpen = false;
                await WaitForAsync(() => !sortCombo.IsDropDownOpen, 80);
                bool popupClosed = await WaitPopupClosedAsync(sortCombo);
                Check(!sortCombo.IsDropDownOpen && popupClosed && await RespondsAsync(),
                    $"{theme} sort dropdown closes cleanly and the UI thread stays responsive");
            }

            ThemeBrushes.ApplyAppearance("dark", this);
            ThemeBrushes.TestHighContrastOverride = true;
            ThemeBrushes.TestHighContrastPaletteOverride = new ThemeBrushes.HighContrastPalette(
                Window: Windows.UI.Color.FromArgb(255, 255, 255, 255),
                WindowText: Windows.UI.Color.FromArgb(255, 0, 0, 0),
                Highlight: Windows.UI.Color.FromArgb(255, 0, 0, 192),
                HighlightText: Windows.UI.Color.FromArgb(255, 255, 255, 255),
                GrayText: Windows.UI.Color.FromArgb(255, 96, 96, 96));
            LiquidMotion.TestNotifySettingsChanged();
            await Task.Delay(140);
            bool highContrastChosen = await ChooseAsync(sortCombo, 1);
            bool highContrastApplied = await WaitForAsync(() => store.CurrentSort == SortOrder.Name, 80);
            Check(highContrastChosen && highContrastApplied && !sortCombo.IsDropDownOpen && await RespondsAsync()
                && sortCombo.ReadLocalValue(Control.ForegroundProperty) == DependencyProperty.UnsetValue
                && sortCombo.ReadLocalValue(Control.BackgroundProperty) == DependencyProperty.UnsetValue,
                "High-contrast notification leaves the sort ComboBox usable with native system brushes");
            ThemeBrushes.TestHighContrastOverride = null;
            ThemeBrushes.TestHighContrastPaletteOverride = null;
            LiquidMotion.TestNotifySettingsChanged();
            await Task.Delay(100);
            ThemeBrushes.ApplyAppearance("light", this);

            store.SelectedTab = AppTab.DevTools;
            await Task.Delay(280);
            var devView = DetailHost.Children.OfType<DevToolsView>().Single();
            var devSort = devView.FindName("SortCombo") as ComboBox
                ?? throw new InvalidOperationException("Dev Tools sort ComboBox was not found.");
            TrackTemplate(devSort);
            await VerifyClosedDisplayFollowsLanguageAsync(devSort, "Dev Tools sort ComboBox");
            Check(InlineComboTexts(devSort).SequenceEqual(new[] { "从大到小", "名称", "修改时间" })
                && await WaitClosedTextAsync(devSort, InlineComboTexts(devSort)[devSort.SelectedIndex]) == InlineComboTexts(devSort)[devSort.SelectedIndex],
                "Dev Tools sort ComboBox shows the Chinese options and selected value instead of French");
            bool devOk = true;
            foreach (var (index, sort) in new[] { (1, SortOrder.Name), (2, SortOrder.DateModified), (0, SortOrder.Largest) })
            {
                bool chosen = await ChooseAsync(devSort, index);
                bool applied = await WaitForAsync(() => store.DevSort == sort, 80);
                devOk &= chosen && applied && !devSort.IsDropDownOpen;
            }
            Check(devOk && await RespondsAsync(),
                "Dev Tools sort ComboBox opens, selects and collapses without freezing");

            store.SelectedTab = AppTab.LargeFiles;
            await Task.Delay(280);
            var largeView = DetailHost.Children.OfType<LargeFilesView>().Single();
            var sizeCombo = largeView.FindName("SizeCombo") as ComboBox
                ?? throw new InvalidOperationException("Large Files size ComboBox was not found.");
            var ageCombo = largeView.FindName("AgeCombo") as ComboBox
                ?? throw new InvalidOperationException("Large Files age ComboBox was not found.");
            TrackTemplate(sizeCombo);
            TrackTemplate(ageCombo);
            if (largeView.FindName("CategoryCombo") is ComboBox categoryCombo) TrackTemplate(categoryCombo);
            await VerifyClosedDisplayFollowsLanguageAsync(sizeCombo, "Large Files size ComboBox");
            await VerifyClosedDisplayFollowsLanguageAsync(ageCombo, "Large Files age ComboBox");
            var sizeTexts = InlineComboTexts(sizeCombo);
            var ageTexts = InlineComboTexts(ageCombo);
            Check(sizeTexts.SequenceEqual(new[] { "> 5 MB", "> 50 MB", "> 250 MB", "> 1 GB" })
                && ageTexts.SequenceEqual(new[] { "不限时间", "超过 30 天", "超过 90 天", "超过 1 年" })
                && await WaitClosedTextAsync(sizeCombo, sizeTexts[sizeCombo.SelectedIndex]) == sizeTexts[sizeCombo.SelectedIndex]
                && await WaitClosedTextAsync(ageCombo, ageTexts[ageCombo.SelectedIndex]) == ageTexts[ageCombo.SelectedIndex],
                "Large Files size and age ComboBoxes show Chinese options and are never blank");
            bool largeOk = true;
            foreach (var (index, bytes) in new[] { (1, 50L * 1024 * 1024), (2, 250L * 1024 * 1024), (3, 1024L * 1024 * 1024), (0, 5L * 1024 * 1024) })
            {
                bool chosen = await ChooseAsync(sizeCombo, index);
                bool applied = await WaitForAsync(() => store.LargeMinBytes == bytes, 80);
                largeOk &= chosen && applied && !sizeCombo.IsDropDownOpen;
            }
            foreach (var (index, days) in new[] { (1, 30), (2, 90), (3, 365), (0, 0) })
            {
                bool chosen = await ChooseAsync(ageCombo, index);
                bool applied = await WaitForAsync(() => store.LargeMinAgeDays == days, 80);
                largeOk &= chosen && applied && !ageCombo.IsDropDownOpen;
            }
            Check(largeOk && await RespondsAsync(),
                "Large Files size and age ComboBoxes open, select and collapse without freezing");

            store.SelectedTab = AppTab.OneDrive;
            await Task.Delay(280);
            var oneDriveView = DetailHost.Children.OfType<OneDriveView>().Single();
            var oneDriveSort = oneDriveView.FindName("SortCombo") as ComboBox
                ?? throw new InvalidOperationException("OneDrive sort ComboBox was not found.");
            TrackTemplate(oneDriveSort);
            await VerifyClosedDisplayFollowsLanguageAsync(oneDriveSort, "OneDrive sort ComboBox");
            Check(InlineComboTexts(oneDriveSort).SequenceEqual(new[] { "大小（降序）", "修改时间", "名称（A–Z）" })
                && await WaitClosedTextAsync(oneDriveSort, InlineComboTexts(oneDriveSort)[oneDriveSort.SelectedIndex]) == InlineComboTexts(oneDriveSort)[oneDriveSort.SelectedIndex],
                "OneDrive sort ComboBox shows the Chinese options and selected value instead of French");
            bool oneDriveOk = true;
            foreach (var (index, sort) in new[] { (1, SortOrder.DateModified), (2, SortOrder.Name), (0, SortOrder.Largest) })
            {
                bool chosen = await ChooseAsync(oneDriveSort, index);
                bool applied = await WaitForAsync(() => store.OneDriveSort == sort, 80);
                oneDriveOk &= chosen && applied && !oneDriveSort.IsDropDownOpen;
            }
            Check(oneDriveOk && await RespondsAsync(),
                "OneDrive sort ComboBox opens, selects and collapses without freezing");

            store.SelectedTab = AppTab.Uninstaller;
            await Task.Delay(280);
            var uninstallerView = DetailHost.Children.OfType<UninstallerView>().Single();
            var uninstallerSort = uninstallerView.FindName("SortCombo") as ComboBox
                ?? throw new InvalidOperationException("Uninstaller sort ComboBox was not found.");
            TrackTemplate(uninstallerSort);
            await VerifyClosedDisplayFollowsLanguageAsync(uninstallerSort, "Uninstaller sort ComboBox");
            Check(InlineComboTexts(uninstallerSort).SequenceEqual(new[] { "大小（降序）", "大小（升序）", "名称（A 到 Z）" })
                && await WaitClosedTextAsync(uninstallerSort, InlineComboTexts(uninstallerSort)[uninstallerSort.SelectedIndex]) == InlineComboTexts(uninstallerSort)[uninstallerSort.SelectedIndex],
                "Uninstaller sort ComboBox shows the Chinese options and selected value instead of French");
            bool uninstallerOk = true;
            foreach (var (index, option) in new[] { (2, AppSortOption.NameAZ), (1, AppSortOption.Smallest), (0, AppSortOption.Largest) })
            {
                bool chosen = await ChooseAsync(uninstallerSort, index);
                bool applied = await WaitForAsync(() => store.UninstallSortOption == option, 80);
                uninstallerOk &= chosen && applied && !uninstallerSort.IsDropDownOpen;
            }
            Check(uninstallerOk && await RespondsAsync(),
                "Uninstaller sort ComboBox opens, selects and collapses without freezing");

            foreach (var (modeTab, zhOptions, enOptions, frOptions) in new[]
            {
                (AppTab.AppCaches,
                    new[] { "移入回收站", "永久删除" },
                    new[] { "Move to Recycle Bin", "Delete Permanently" },
                    new[] { "Corbeille", "Supprimer définitivement" }),
                (AppTab.DevTools,
                    new[] { "移入回收站", "永久删除" },
                    new[] { "Move to Recycle Bin", "Delete Permanently" },
                    new[] { "Corbeille", "Supprimer définitivement" }),
                (AppTab.LargeFiles,
                    new[] { "移入回收站", "永久删除" },
                    new[] { "Move to Recycle Bin", "Delete Permanently" },
                    new[] { "Corbeille", "Supprimer définitivement" }),
                (AppTab.OneDrive,
                    new[] { "移入回收站", "永久删除" },
                    new[] { "Move to Recycle Bin", "Delete Permanently" },
                    new[] { "Corbeille", "Supprimer définitivement" }),
                (AppTab.Uninstaller,
                    new[] { "移入回收站", "永久删除" },
                    new[] { "Move to Recycle Bin", "Delete Permanently" },
                    new[] { "Corbeille", "Supprimer définitivement" }),
            })
            {
                store.SelectedTab = modeTab;
                await Task.Delay(280);
                var modeView = (FrameworkElement)DetailHost.Children.Single();
                var modeCombo = modeView.FindName("ModeCombo") as ComboBox;
                Check(modeCombo is not null && modeCombo.Items.Count == 2 && modeCombo.Height == 32
                    && modeCombo.CornerRadius.Equals(new CornerRadius(8)),
                    $"{modeTab} delete-mode ComboBox is compact with 32px height and 8px corners");
                if (modeCombo is null) continue;
                TrackTemplate(modeCombo);
                await VerifyClosedDisplayFollowsLanguageAsync(modeCombo, $"{modeTab} delete-mode ComboBox");
                bool optionsMatch = true;
                foreach (var (lang, expectedOptions) in new[] { ("zh", zhOptions), ("en", enOptions), ("fr", frOptions) })
                {
                    Loc.SetLanguage(lang);
                    await Task.Delay(170);
                    var options = InlineComboTexts(modeCombo);
                    int index = modeCombo.SelectedIndex;
                    string expected = index >= 0 && index < expectedOptions.Length ? expectedOptions[index] : "";
                    string? closed = await WaitClosedTextAsync(modeCombo, expected);
                    optionsMatch &= options.SequenceEqual(expectedOptions) && index >= 0 && closed == expected;
                }
                Check(optionsMatch, $"{modeTab} delete-mode ComboBox shows the zh/en/fr options and closed value");
                Loc.SetLanguage("zh");
                await Task.Delay(140);
                if (store.Mode != CleanupMode.Careful)
                {
                    store.TrySwitchMode(CleanupMode.Careful);
                    await Task.Delay(140);
                }
                long modeRevision = store.ModeRevision;
                bool toSafe = await ChooseAsync(modeCombo, 1);
                bool safeApplied = await WaitForAsync(() => store.Mode == CleanupMode.Safe && store.ModeRevision == modeRevision + 1, 80);
                bool safeDisplay = modeCombo.SelectedIndex == 1 && await WaitClosedTextAsync(modeCombo, "永久删除") == "永久删除";
                bool backToCareful = await ChooseAsync(modeCombo, 0);
                bool carefulApplied = await WaitForAsync(() => store.Mode == CleanupMode.Careful, 80);
                Check(toSafe && safeApplied && safeDisplay && backToCareful && carefulApplied
                    && !modeCombo.IsDropDownOpen && await RespondsAsync(),
                    $"{modeTab} delete-mode ComboBox switches to permanent mode and back without freezing");
            }

            store.SelectedTab = AppTab.Settings;
            await Task.Delay(280);
            var settingsView = DetailHost.Children.OfType<SettingsView>().Single();
            var languageCombo = settingsView.FindName("CmbLang") as ComboBox
                ?? throw new InvalidOperationException("Settings language ComboBox was not found.");
            var staleCombo = settingsView.FindName("CmbStale") as ComboBox
                ?? throw new InvalidOperationException("Settings project-age ComboBox was not found.");
            var scheduleCombo = settingsView.FindName("CmbSchedule") as ComboBox
                ?? throw new InvalidOperationException("Settings scheduled-frequency ComboBox was not found.");
            TrackTemplate(languageCombo);
            TrackTemplate(staleCombo);
            TrackTemplate(scheduleCombo);
            bool languageChosen = await ChooseAsync(languageCombo, 1);
            bool languageApplied = await WaitForAsync(() => Loc.CurrentLanguage == "en", 80);
            bool languageRestored = await ChooseAsync(languageCombo, 2);
            bool languageBack = await WaitForAsync(() => Loc.CurrentLanguage == "zh", 80);
            Check(languageChosen && languageApplied && languageRestored && languageBack && !languageCombo.IsDropDownOpen
                && await RespondsAsync(),
                "Settings language ComboBox switches languages and collapses without freezing");
            bool staleOk = true;
            foreach (var (index, days) in new[] { (1, 30), (2, 90), (3, 180), (0, 0) })
            {
                bool chosen = await ChooseAsync(staleCombo, index);
                bool applied = await WaitForAsync(() => store.Settings.StaleProjectDays == days, 80);
                staleOk &= chosen && applied && !staleCombo.IsDropDownOpen;
            }
            Check(staleOk && await RespondsAsync(),
                "Settings project-age ComboBox opens, selects and collapses without freezing");

            string FrequencyAt(int index) => index switch { 1 => "weekly", 2 => "monthly", 3 => "quarterly", _ => "off" };
            int FrequencyIndex(string frequency) => frequency switch { "weekly" => 1, "monthly" => 2, "quarterly" => 3, _ => 0 };
            int DaysAt(int index) => index switch { 1 => 30, 2 => 90, 3 => 180, _ => 0 };
            int DaysIndex(int days) => days switch { 30 => 1, 90 => 2, 180 => 3, _ => 0 };

            // Same-tick A -> B -> A regression coverage (sort, drive, language, schedule, project age).
            store.SelectedTab = AppTab.AppCaches;
            await Task.Delay(280);
            var scopeView = DetailHost.Children.OfType<AppCachesView>().Single();
            var scopeBar = (Controls.DriveScopeBar)scopeView.FindName("ScopeBar");
            var drivePicker = scopeBar.FindName("DrivePicker") as ComboBox
                ?? throw new InvalidOperationException("Drive scope bar ComboBox was not found.");
            TrackTemplate(drivePicker);
            store.SetSort(SortOrder.Largest);
            await WaitForAsync(() => sortCombo.SelectedIndex == 0, 80);
            int sortNotifications = 0;
            void CountSort(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(PurgeStore.CurrentSort)) sortNotifications++;
            }
            store.PropertyChanged += CountSort;
            try
            {
                sortCombo.SelectedIndex = 1;
                sortCombo.SelectedIndex = 0;
                await Task.Delay(140);
                Check(store.CurrentSort == SortOrder.Largest && sortCombo.SelectedIndex == 0 && sortNotifications == 0,
                    "Same-tick A -> B -> A sort selection settles on A without applying B");
            }
            finally { store.PropertyChanged -= CountSort; }

            var driveItemsNow = (drivePicker.ItemsSource as IEnumerable<DriveVolumeItem> ?? store.Drives).ToArray();
            var driveKeyA = store.Settings.SelectedDrive;
            int driveIndexA = Array.FindIndex(driveItemsNow, d => string.Equals(d.Key, driveKeyA, StringComparison.OrdinalIgnoreCase));
            int driveIndexB = Enumerable.Range(0, driveItemsNow.Length).FirstOrDefault(i => i != driveIndexA);
            var driveScopeRevision = store.ScopeRevision;
            var driveCatalogVersion = store.DriveCatalogVersion;
            if (driveIndexA >= 0 && driveItemsNow.Length > 1)
            {
                drivePicker.SelectedIndex = driveIndexB;
                drivePicker.SelectedIndex = driveIndexA;
            }
            await Task.Delay(160);
            Check(driveIndexA >= 0 && driveItemsNow.Length > 1
                && string.Equals(store.Settings.SelectedDrive, driveKeyA, StringComparison.OrdinalIgnoreCase)
                && drivePicker.SelectedItem is DriveVolumeItem driveSelected
                && string.Equals(driveSelected.Key, driveKeyA, StringComparison.OrdinalIgnoreCase)
                && store.ScopeRevision == driveScopeRevision && store.DriveCatalogVersion == driveCatalogVersion,
                "Same-tick A -> B -> A drive selection settles on A without changing scope or catalog");

            store.SelectedTab = AppTab.DevTools;
            await Task.Delay(280);
            store.DevSort = SortOrder.Largest;
            await WaitForAsync(() => devSort.SelectedIndex == 0, 80);
            int devSortNotifications = 0;
            void CountDevSort(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(PurgeStore.DevSort)) devSortNotifications++;
            }
            store.PropertyChanged += CountDevSort;
            try
            {
                devSort.SelectedIndex = 1;
                devSort.SelectedIndex = 0;
                await Task.Delay(140);
                Check(store.DevSort == SortOrder.Largest && devSort.SelectedIndex == 0 && devSortNotifications == 0,
                    "Same-tick A -> B -> A Dev Tools sort selection settles on A");
            }
            finally { store.PropertyChanged -= CountDevSort; }

            store.SelectedTab = AppTab.OneDrive;
            await Task.Delay(280);
            store.OneDriveSort = SortOrder.Largest;
            await WaitForAsync(() => oneDriveSort.SelectedIndex == 0, 80);
            int oneDriveSortNotifications = 0;
            void CountOneDriveSort(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(PurgeStore.OneDriveSort)) oneDriveSortNotifications++;
            }
            store.PropertyChanged += CountOneDriveSort;
            try
            {
                oneDriveSort.SelectedIndex = 1;
                oneDriveSort.SelectedIndex = 0;
                await Task.Delay(140);
                Check(store.OneDriveSort == SortOrder.Largest && oneDriveSort.SelectedIndex == 0 && oneDriveSortNotifications == 0,
                    "Same-tick A -> B -> A OneDrive sort selection settles on A");
            }
            finally { store.PropertyChanged -= CountOneDriveSort; }

            store.SelectedTab = AppTab.Uninstaller;
            await Task.Delay(280);
            store.UninstallSortOption = AppSortOption.Largest;
            await WaitForAsync(() => uninstallerSort.SelectedIndex == 0, 80);
            int uninstallerSortNotifications = 0;
            void CountUninstallerSort(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(PurgeStore.UninstallSortOption)) uninstallerSortNotifications++;
            }
            store.PropertyChanged += CountUninstallerSort;
            try
            {
                uninstallerSort.SelectedIndex = 2;
                uninstallerSort.SelectedIndex = 0;
                await Task.Delay(140);
                Check(store.UninstallSortOption == AppSortOption.Largest && uninstallerSort.SelectedIndex == 0
                    && uninstallerSortNotifications == 0,
                    "Same-tick A -> B -> A Uninstaller sort selection settles on A");
            }
            finally { store.PropertyChanged -= CountUninstallerSort; }

            store.SelectedTab = AppTab.Settings;
            await Task.Delay(280);
            store.SetLanguage("zh");
            await Task.Delay(160);
            int languageNotifications = 0;
            void CountLanguage() => languageNotifications++;
            Loc.LanguageChanged += CountLanguage;
            try
            {
                int languageAIndex = languageCombo.SelectedIndex;
                int languageBIndex = Enumerable.Range(0, languageCombo.Items.Count).First(i => i != languageAIndex);
                languageCombo.SelectedIndex = languageBIndex;
                languageCombo.SelectedIndex = languageAIndex;
                await Task.Delay(140);
                Check(Loc.CurrentLanguage == "zh" && Equals(languageCombo.SelectedValue, "zh")
                    && store.Settings.Language == "zh" && languageNotifications == 0,
                    "Same-tick A -> B -> A language selection settles on A without a language callback");
            }
            finally { Loc.LanguageChanged -= CountLanguage; }

            var scheduleCalls = new List<string>();
            var originalScheduleProbe = SystemIntegration.TestApplyScheduledCleaningProbe;
            SystemIntegration.TestApplyScheduledCleaningProbe = frequency =>
            {
                scheduleCalls.Add(frequency);
                return true;
            };
            try
            {
                int scheduleAIndex = scheduleCombo.SelectedIndex;
                int scheduleBIndex = (scheduleAIndex + 1) % scheduleCombo.Items.Count;
                scheduleCombo.SelectedIndex = scheduleBIndex;
                scheduleCombo.SelectedIndex = scheduleAIndex;
                await Task.Delay(160);
                Check(scheduleCombo.SelectedIndex == scheduleAIndex
                    && store.Settings.ScheduledFrequency == FrequencyAt(scheduleAIndex)
                    && scheduleCalls.Count == 0,
                    "Same-tick A -> B -> A schedule frequency settles on A without applying B");
            }
            catch
            {
                scheduleCombo.SelectedIndex = FrequencyIndex(store.Settings.ScheduledFrequency);
                throw;
            }

            // Hold the fake scheduler until the cached page has genuinely unloaded.
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var applySchedule = SystemIntegration.TestApplyScheduledCleaningProbe;
            int originalIndex = scheduleCombo.SelectedIndex;
            int nextIndex = (originalIndex + 1) % scheduleCombo.Items.Count;
            SystemIntegration.TestApplyScheduledCleaningProbe = _ =>
            {
                started.TrySetResult();
                return release.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            };
            try
            {
                scheduleCombo.SelectedIndex = nextIndex;
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check(!scheduleCombo.IsEnabled, "Schedule is disabled during save");
                store.SelectedTab = AppTab.AppCaches;
                Check(await WaitForAsync(() => !settingsView.IsLoaded, 80), "Settings unloaded during save");
                release.TrySetResult(true);
                Check(await WaitForAsync(() => store.Settings.ScheduledFrequency == FrequencyAt(nextIndex), 80)
                    && !settingsView.IsLoaded, "Schedule saved while away from Settings");
            }
            finally
            {
                release.TrySetResult(false);
                SystemIntegration.TestApplyScheduledCleaningProbe = applySchedule;
            }
            store.SelectedTab = AppTab.Settings;
            Check(await WaitForAsync(() => settingsView.IsLoaded && scheduleCombo.IsEnabled
                && scheduleCombo.SelectedIndex == nextIndex, 80), "Cached Settings restores schedule after off-page save");
            scheduleCombo.SelectedIndex = originalIndex;
            Check(await WaitForAsync(() => scheduleCombo.IsEnabled
                && store.Settings.ScheduledFrequency == FrequencyAt(originalIndex), 80)
                && scheduleCalls.SequenceEqual([FrequencyAt(originalIndex)]), "Schedule accepts another change after returning");

            int staleAIndex = staleCombo.SelectedIndex;
            int staleBIndex = (staleAIndex + 1) % staleCombo.Items.Count;
            int staleDaysA = store.Settings.StaleProjectDays;
            staleCombo.SelectedIndex = staleBIndex;
            staleCombo.SelectedIndex = staleAIndex;
            await Task.Delay(140);
            Check(staleCombo.SelectedIndex == staleAIndex && store.Settings.StaleProjectDays == staleDaysA
                && store.Settings.StaleProjectDays == DaysAt(staleAIndex),
                "Same-tick A -> B -> A project-age selection settles on A");
            SystemIntegration.TestApplyScheduledCleaningProbe = originalScheduleProbe;

            // DriveScopeBar language switch must rebuild the rendered selection display and all options.
            store.SelectedTab = AppTab.AppCaches;
            await Task.Delay(300);
            store.SetLanguage("zh");
            await Task.Delay(180);
            bool driveLanguageOk = true;
            var scopeRevisionBeforeLanguage = store.ScopeRevision;
            foreach (var language in new[] { "en", "fr", "zh" })
            {
                store.SetLanguage(language);
                await Task.Delay(220);
                var items = (drivePicker.ItemsSource as IEnumerable<DriveVolumeItem> ?? store.Drives).ToArray();
                var selectedDrive = drivePicker.SelectedItem as DriveVolumeItem;
                var expectedSelected = selectedDrive?.PickerTitle;
                var displayed = selectedDrive is null ? null : RenderedTextFor(drivePicker, selectedDrive);
                bool opened = await OpenDropDownAsync(drivePicker);
                var optionTexts = opened
                    ? Enumerable.Range(0, drivePicker.Items.Count).Select(i => OptionText(drivePicker, i)).ToArray()
                    : [];
                var expectedOptions = items.Select(d => d.PickerTitle).ToArray();
                if (opened) await CloseDropDownAsync(drivePicker);
                bool matched = opened && selectedDrive is not null && displayed == expectedSelected
                    && optionTexts.Length == expectedOptions.Length && optionTexts.SequenceEqual(expectedOptions);
                driveLanguageOk &= matched;
                Check(matched, $"{language} DriveScopeBar selected display and option text match the target language");
            }
            Check(driveLanguageOk && store.ScopeRevision == scopeRevisionBeforeLanguage && await RespondsAsync(),
                "DriveScopeBar language switches stay responsive without triggering a drive callback");

            // Open dropdowns must not be rewritten while expanded; refresh after closing with no spurious callbacks.
            store.SetLanguage("zh");
            await Task.Delay(160);
            {
                var before = InlineComboTexts(sortCombo);
                var indexBefore = sortCombo.SelectedIndex;
                int sortChangeCallbacks = 0;
                void OnSortChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (e.PropertyName == nameof(PurgeStore.CurrentSort)) sortChangeCallbacks++;
                }
                store.PropertyChanged += OnSortChanged;
                try
                {
                    bool opened = await OpenDropDownAsync(sortCombo);
                    store.RefreshDrives();
                    store.RefreshDrives();
                    bool responsive = await RespondsAsync();
                    await Task.Delay(80);
                    bool untouched = sortCombo.IsDropDownOpen && InlineComboTexts(sortCombo).SequenceEqual(before)
                        && sortCombo.SelectedIndex == indexBefore;
                    await CloseDropDownAsync(sortCombo);
                    bool settled = await WaitForAsync(() => InlineComboTexts(sortCombo).SequenceEqual(before)
                        && sortCombo.SelectedIndex == indexBefore && store.CurrentSort == SortOrder.Largest, 100);
                    Check(opened && responsive && untouched && settled && sortChangeCallbacks == 0
                        && await RespondsAsync(),
                        "App Caches sort dropdown is not rewritten while drives refresh during an open dropdown");
                }
                finally
                {
                    store.PropertyChanged -= OnSortChanged;
                    if (sortCombo.IsDropDownOpen) sortCombo.IsDropDownOpen = false;
                }
            }

            await VerifyOpenLanguageRefreshAsync(sortCombo, "App Caches sort dropdown",
                ["Largest", "Name", "Date Modified"],
                () => store.CurrentSort == SortOrder.Largest && sortCombo.SelectedIndex == 0);

            {
                store.SetLanguage("zh");
                await Task.Delay(180);
                if (await OpenDropDownAsync(drivePicker))
                {
                    try
                    {
                        var selectedBefore = drivePicker.SelectedItem as DriveVolumeItem;
                        var optionsBefore = Enumerable.Range(0, drivePicker.Items.Count).Select(i => OptionText(drivePicker, i)).ToArray();
                        var revisionBefore = store.ScopeRevision;
                        var catalogBefore = store.DriveCatalogVersion;
                        bool sameSelection = selectedBefore is not null
                            && string.Equals(store.Settings.SelectedDrive, selectedBefore.Key, StringComparison.OrdinalIgnoreCase);
                        store.RefreshDrives();
                        store.SetLanguage("en");
                        bool responsive = await RespondsAsync();
                        await Task.Delay(100);
                        bool stillOpen = drivePicker.IsDropDownOpen;
                        var optionsDuring = Enumerable.Range(0, drivePicker.Items.Count).Select(i => OptionText(drivePicker, i)).ToArray();
                        bool untouchedWhileOpen = ReferenceEquals(drivePicker.SelectedItem, selectedBefore)
                            && optionsDuring.SequenceEqual(optionsBefore);
                        var revisionDuring = store.ScopeRevision;
                        await CloseDropDownAsync(drivePicker);
                        bool refreshed = await WaitForAsync(() =>
                        {
                            var current = drivePicker.SelectedItem as DriveVolumeItem;
                            return current is not null && RenderedTextFor(drivePicker, current) == current.PickerTitle;
                        }, 120);
                        Check(stillOpen && responsive && untouchedWhileOpen && refreshed
                            && sameSelection && revisionDuring == revisionBefore && store.ScopeRevision == revisionBefore
                            && store.DriveCatalogVersion == catalogBefore + 2 && await RespondsAsync(),
                            "DriveScopeBar open dropdown is untouched by drive refresh and language change then refreshes on close");
                    }
                    finally
                    {
                        if (drivePicker.IsDropDownOpen) drivePicker.IsDropDownOpen = false;
                    }
                }
                else
                {
                    Check(false, "DriveScopeBar dropdown opens for the open-refresh probe");
                }
            }

            store.SelectedTab = AppTab.DevTools;
            await Task.Delay(280);
            await VerifyOpenLanguageRefreshAsync(devSort, "Dev Tools sort dropdown",
                ["Largest", "Name", "Date Modified"],
                () => store.DevSort == SortOrder.Largest && devSort.SelectedIndex == 0);

            store.SelectedTab = AppTab.LargeFiles;
            await Task.Delay(280);
            await VerifyOpenLanguageRefreshAsync(ageCombo, "Large Files age dropdown",
                ["Any age", "> 30 days", "> 90 days", "> 1 year"],
                () => store.LargeMinAgeDays == 0 && ageCombo.SelectedIndex == 0);

            store.SelectedTab = AppTab.OneDrive;
            await Task.Delay(280);
            await VerifyOpenLanguageRefreshAsync(oneDriveSort, "OneDrive sort dropdown",
                ["Size (largest)", "Date Modified", "Name (A–Z)"],
                () => store.OneDriveSort == SortOrder.Largest && oneDriveSort.SelectedIndex == 0);

            store.SelectedTab = AppTab.Uninstaller;
            await Task.Delay(280);
            await VerifyOpenLanguageRefreshAsync(uninstallerSort, "Uninstaller sort dropdown",
                ["Size (largest first)", "Size (smallest first)", "Name (A to Z)"],
                () => store.UninstallSortOption == AppSortOption.Largest && uninstallerSort.SelectedIndex == 0);

            store.SelectedTab = AppTab.Settings;
            await Task.Delay(280);
            var staleDaysBefore = store.Settings.StaleProjectDays;
            await VerifyOpenLanguageRefreshAsync(staleCombo, "Settings project-age dropdown",
                ["All projects", "> 30 days", "> 90 days", "> 180 days"],
                () => store.Settings.StaleProjectDays == staleDaysBefore && staleCombo.SelectedIndex == DaysIndex(staleDaysBefore));

            scheduleCalls.Clear();
            var scheduleFrequencyBefore = store.Settings.ScheduledFrequency;
            await VerifyOpenLanguageRefreshAsync(scheduleCombo, "Settings scheduled-frequency dropdown",
                ["Off", "Weekly", "Monthly", "Quarterly"],
                () => store.Settings.ScheduledFrequency == scheduleFrequencyBefore && scheduleCalls.Count == 0
                    && scheduleCombo.SelectedIndex == FrequencyIndex(scheduleFrequencyBefore));

            {
                Loc.SetLanguage("zh");
                await Task.Delay(180);
                if (await OpenDropDownAsync(languageCombo))
                {
                    int languageEvents = 0;
                    void OnLanguageEvent() => languageEvents++;
                    Loc.LanguageChanged += OnLanguageEvent;
                    try
                    {
                        Loc.SetLanguage("en");
                        bool responsive = await RespondsAsync();
                        await Task.Delay(80);
                        bool stillOldWhileOpen = Equals(languageCombo.SelectedValue, "zh") && languageCombo.IsDropDownOpen;
                        await CloseDropDownAsync(languageCombo);
                        bool updatedAfterClose = await WaitForAsync(() => Equals(languageCombo.SelectedValue, "en"), 100);
                        Check(responsive && stillOldWhileOpen && updatedAfterClose && languageEvents == 1
                            && await RespondsAsync(),
                            "Settings language ComboBox open during an external language change updates after closing");
                    }
                    finally
                    {
                        Loc.LanguageChanged -= OnLanguageEvent;
                        if (languageCombo.IsDropDownOpen) languageCombo.IsDropDownOpen = false;
                    }
                }
                else
                {
                    Check(false, "Settings language ComboBox opens for the open-language probe");
                }
                Loc.SetLanguage("zh");
                await Task.Delay(140);
            }

            // Page switch and window-deactivation collapse while a dropdown is open.
            store.SetLanguage("zh");
            store.SelectedTab = AppTab.AppCaches;
            await Task.Delay(300);
            var switchView = DetailHost.Children.OfType<AppCachesView>().SingleOrDefault();
            var switchCombo = switchView?.FindName("CmbSort") as ComboBox;
            if (switchView is not null && switchCombo is not null)
            {
                if (await OpenDropDownAsync(switchCombo))
                {
                    bool wasOpen = switchCombo.IsDropDownOpen && DropDownPopup(switchCombo) is { IsOpen: true };
                    store.SelectedTab = AppTab.Overview;
                    bool collapsed = await WaitForAsync(() => !switchCombo.IsDropDownOpen, 80);
                    bool popupClosed = await WaitPopupClosedAsync(switchCombo, 120);
                    Check(wasOpen && collapsed && popupClosed,
                        "Switching page while a dropdown is open collapses IsDropDownOpen and closes its Popup");
                }
                else
                {
                    Check(false, "App Caches sort dropdown opens for the page-switch probe");
                }

                store.SelectedTab = AppTab.AppCaches;
                bool reloaded = await WaitForAsync(() =>
                    DetailHost.Children.Count == 1 && ReferenceEquals(DetailHost.Children[0], switchView), 120);
                await Task.Delay(180);
                if (await OpenDropDownAsync(switchCombo))
                {
                    bool visuallyOpen = switchCombo.IsDropDownOpen && DropDownPopup(switchCombo) is { IsOpen: true };
                    CollapseOpenComboBoxes();
                    bool collapseProp = await WaitForAsync(() => !switchCombo.IsDropDownOpen, 80);
                    bool collapsePopup = await WaitPopupClosedAsync(switchCombo, 120);
                    Check(reloaded && visuallyOpen && collapseProp && collapsePopup,
                        "Window deactivation collapse closes the open ComboBox and its Popup");
                }
                else
                {
                    Check(false, "App Caches sort dropdown reopens for the deactivation probe");
                }
            }
            else
            {
                Check(false, "App Caches view is hosted for the page-switch probe");
            }
            Check(closedStoryboardsIntact,
                "Every probed ComboBox keeps WinUI's Closed dropdown storyboard so Popup dismissal completes");

            // Unload invalidation: open dropdown, queue a deferred refresh, unload the page before the queue runs.
            store.SelectedTab = AppTab.AppCaches;
            await Task.Delay(320);
            var unloadView = DetailHost.Children.OfType<AppCachesView>().SingleOrDefault();
            var unloadCombo = unloadView?.FindName("CmbSort") as ComboBox;
            Check(unloadView is not null && unloadCombo is not null,
                "App Caches view is hosted for the unload invalidation probe");
            if (unloadView is not null && unloadCombo is not null)
            {
                store.SetLanguage("zh");
                await Task.Delay(220);
                var staleTexts = InlineComboTexts(unloadCombo);
                int staleIndex = unloadCombo.SelectedIndex;
                if (await OpenDropDownAsync(unloadCombo))
                {
                    store.SetLanguage("en");
                    await Task.Delay(80);
                    bool untouchedOpen = unloadCombo.IsDropDownOpen
                        && InlineComboTexts(unloadCombo).SequenceEqual(staleTexts)
                        && unloadCombo.SelectedIndex == staleIndex;
                    unloadCombo.IsDropDownOpen = false;
                    store.SelectedTab = AppTab.Overview;
                    await Task.Delay(260);
                    bool unloadedUntouched = InlineComboTexts(unloadCombo).SequenceEqual(staleTexts)
                        && unloadCombo.SelectedIndex == staleIndex;
                    bool responsiveAfterUnload = await RespondsAsync();
                    store.SelectedTab = AppTab.AppCaches;
                    bool reloaded = await WaitForAsync(() =>
                        DetailHost.Children.Count == 1 && ReferenceEquals(DetailHost.Children[0], unloadView), 120);
                    bool resynced = await WaitForAsync(() =>
                        InlineComboTexts(unloadCombo).SequenceEqual(new[] { "Largest", "Name", "Date Modified" })
                        && unloadCombo.SelectedIndex == staleIndex, 120);
                    Check(untouchedOpen && unloadedUntouched && responsiveAfterUnload && reloaded && resynced,
                        "An open-dropdown pending refresh is discarded after page unload and the reloaded page syncs cleanly");
                    store.SetLanguage("zh");
                    await Task.Delay(140);
                }
                else
                {
                    Check(false, "App Caches sort dropdown opens for the unload invalidation probe");
                }
            }
            SystemIntegration.TestApplyScheduledCleaningProbe = originalScheduleProbe;
        }
        catch (Exception ex)
        {
            results.Add("FAIL " + ex);
        }
        finally
        {
            ThemeBrushes.TestHighContrastOverride = null;
            ThemeBrushes.TestHighContrastPaletteOverride = null;
            store.CacheItems.Clear();
            foreach (var item in originalItems) store.CacheItems.Add(item);
            store.SetFilter(originalFilter);
            store.SetSort(originalSort);
            store.DevSort = originalDevSort;
            store.LargeMinBytes = originalLargeBytes;
            store.LargeMinAgeDays = originalLargeAge;
            store.OneDriveSort = originalOneDriveSort;
            store.UninstallSortOption = originalUninstallSort;
            store.Settings.StaleProjectDays = originalStaleDays;
            store.Settings.ScheduledFrequency = originalScheduledFrequency;
            SystemIntegration.TestApplyScheduledCleaningProbe = null;
            store.SetLanguage(originalLanguage);
            ThemeBrushes.ApplyAppearance(originalAppearance, this);
            AppWindow.Resize(originalSize);
            store.SelectedTab = originalTab;
            if (originalMode != store.Mode) store.TrySwitchMode(originalMode);
        }
        await File.WriteAllLinesAsync(Path.Combine(AppData.Folder, "combobox-probe.txt"), results);
        Environment.ExitCode = results.Any(result => result.StartsWith("FAIL")) ? 1 : 0;
        Close();
    }
}
#endif
