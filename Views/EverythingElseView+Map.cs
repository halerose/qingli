using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media.Animation;
using PurgeWin.Models;
using PurgeWin.Utilities;
using Windows.Foundation;

namespace PurgeWin.Views;

public sealed partial class EverythingElseView
{
    private const double MapLabelWidth = 55;
    private const double MapLabelHeight = 60;
    private const double MapTileGap = 3;
    private const double DefaultOtherTileSide = 40;
    private const string OtherItemsId = "\0other-map-items";

    private static bool CanShowMapLabel(Rect frame) => frame.Width >= MapLabelWidth && frame.Height >= MapLabelHeight;

    private void OnCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width != e.PreviousSize.Width) RenderTreemap();
    }

    private void OnBucketGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (BucketGrid == null) return;
        bool narrow = e.NewSize.Width < 540;
        if (narrow)
        {
            if (BucketGrid.ColumnDefinitions.Count != 2)
            {
                BucketGrid.ColumnDefinitions.Clear();
                BucketGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
                BucketGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            }
            Grid.SetRow(BucketCard1, 0); Grid.SetColumn(BucketCard1, 0);
            Grid.SetRow(BucketCard2, 0); Grid.SetColumn(BucketCard2, 1);
            Grid.SetRow(BucketCard3, 1); Grid.SetColumn(BucketCard3, 0);
            Grid.SetRow(BucketCard4, 1); Grid.SetColumn(BucketCard4, 1);
        }
        else
        {
            if (BucketGrid.ColumnDefinitions.Count != 4)
            {
                BucketGrid.ColumnDefinitions.Clear();
                for (int i = 0; i < 4; i++)
                    BucketGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            }
            Grid.SetRow(BucketCard1, 0); Grid.SetColumn(BucketCard1, 0);
            Grid.SetRow(BucketCard2, 0); Grid.SetColumn(BucketCard2, 1);
            Grid.SetRow(BucketCard3, 0); Grid.SetColumn(BucketCard3, 2);
            Grid.SetRow(BucketCard4, 0); Grid.SetColumn(BucketCard4, 3);
        }
    }

    private void RenderTreemap()
    {
        if (TreemapCanvas == null) return;

        double width = TreemapCanvas.ActualWidth;
        string? focusedId = TreemapCanvas.Children.OfType<Button>()
            .FirstOrDefault(t => t.FocusState == FocusState.Keyboard)?.Tag is EverythingElseFolder focused ? focused.Id : null;
        TreemapCanvas.Children.Clear();
        if (width <= 0) return;

        var bounds = new Rect(0, 0, width, TreemapCanvas.Height);
        var (entries, tiles) = LayoutMap(_visible, bounds);
        if (GroupMembersList?.ItemsSource is IReadOnlyList<EverythingElseFolder> openMembers
            && (!entries.TryGetValue(OtherItemsId, out var group) || !openMembers.SequenceEqual(group.GroupMembers!)))
            CloseGroupDetails();

        foreach (var tile in tiles)
        {
            var button = CreateMapButton(entries[tile.Id], tile.Frame);
            Canvas.SetLeft(button, tile.Frame.X);
            Canvas.SetTop(button, tile.Frame.Y);
            TreemapCanvas.Children.Add(button);
            if (tile.Id == focusedId) button.Focus(FocusState.Keyboard);
        }
    }

    private static (Dictionary<string, EverythingElseFolder> Entries, List<TreemapTile> Tiles) LayoutMap(
        IReadOnlyList<EverythingElseFolder> entries, Rect bounds)
    {
        double area = bounds.Width * bounds.Height;
        double totalBytes = entries.Sum(entry => (double)entry.Bytes);
        double minimumLabelArea = (MapLabelWidth + MapTileGap) * (MapLabelHeight + MapTileGap);
        var individual = new Dictionary<string, EverythingElseFolder>();
        var grouped = new List<EverythingElseFolder>();
        foreach (var entry in entries)
        {
            if (CanShowMapLabel(bounds) && entry.Bytes > 0 && entry.Bytes * area >= totalBytes * minimumLabelArea)
                individual.Add(entry.Id, entry);
            else
                grouped.Add(entry);
        }

        long groupedBytes = grouped.Sum(entry => entry.Bytes);
        while (true)
        {
            var weights = individual.Values.Select(entry => new TreemapItem(entry.Id, entry.Bytes)).ToArray();
            var tiles = grouped.Count == 0
                ? LayoutTiles(weights, bounds)
                : LayoutTilesWithOther(weights, groupedBytes, bounds);
            var readable = tiles.Where(tile => CanShowMapLabel(tile.Frame)).Select(tile => tile.Id).ToHashSet();
            var tooSmall = individual.Values.Where(entry => !readable.Contains(entry.Id)).ToArray();
            if (tooSmall.Length == 0)
            {
                if (grouped.Count > 0)
                {
                    var members = grouped.OrderByDescending(entry => entry.Bytes).ToArray();
                    individual.Add(OtherItemsId, new EverythingElseFolder(OtherItemsId, "", "", "", "", members[0].Bucket, groupedBytes)
                    {
                        IsDirectory = false,
                        IsEstimate = members.Any(entry => entry.IsEstimate),
                        GroupMembers = members
                    });
                }
                return (individual, tiles);
            }

            // A large-enough area can still yield a rectangle that is too narrow or short.
            foreach (var entry in tooSmall)
            {
                individual.Remove(entry.Id);
                grouped.Add(entry);
                groupedBytes += entry.Bytes;
            }
        }
    }

    private static List<TreemapTile> LayoutTiles(IEnumerable<TreemapItem> items, Rect bounds) =>
        TreemapLayout.Squarify(items.OrderByDescending(item => item.Weight).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray(),
            bounds, spacing: MapTileGap, keepSmallTiles: true);

    private static List<TreemapTile> LayoutTilesWithOther(TreemapItem[] individual, long groupedBytes, Rect bounds)
    {
        double defaultArea = DefaultOtherTileSide * DefaultOtherTileSide;
        var natural = LayoutTiles(individual.Append(new TreemapItem(OtherItemsId, groupedBytes)), bounds);
        var actual = natural.Find(tile => tile.Id == OtherItemsId);
        if (actual is { } && actual.Frame.Width * actual.Frame.Height >= defaultArea)
            return natural;

        if (individual.Length == 0)
        {
            double side = Math.Min(DefaultOtherTileSide, Math.Min(bounds.Width, bounds.Height));
            return [new TreemapTile(OtherItemsId, new Rect(bounds.X, bounds.Y, side, side), groupedBytes)];
        }

        // Ordinary rectangles must fit a label, so the default area is smaller than any of them.
        double area = bounds.Width * bounds.Height;
        double slotArea = Math.Pow(DefaultOtherTileSide + MapTileGap, 2);
        double total = individual.Sum(item => item.Weight);
        double defaultWeight = total * slotArea / (area - slotArea);
        var tiles = LayoutTiles(individual.Append(new TreemapItem(OtherItemsId, defaultWeight)), bounds);
        var slot = tiles.Find(tile => tile.Id == OtherItemsId);
        if (slot is { } && Math.Min(slot.Frame.Width, slot.Frame.Height) >= DefaultOtherTileSide / 2)
            return tiles;

        // If the proportional slot is a sliver, keep the target square within the same map.
        var main = new Rect(bounds.X, bounds.Y, bounds.Width - DefaultOtherTileSide - MapTileGap, bounds.Height);
        var remaining = LayoutTiles(individual, main);
        remaining.Add(new TreemapTile(OtherItemsId,
            new Rect(bounds.Right - DefaultOtherTileSide, bounds.Bottom - DefaultOtherTileSide, DefaultOtherTileSide, DefaultOtherTileSide),
            groupedBytes));
        return remaining;
    }

    private Button CreateMapButton(EverythingElseFolder entry, Rect frame)
    {
        double shortSide = Math.Min(frame.Width, frame.Height);
        bool showLabels = CanShowMapLabel(frame);
        var button = (Button)((DataTemplate)Resources["MapTileTemplate"]).LoadContent();
        button.Width = frame.Width;
        button.Height = frame.Height;
        button.MinWidth = 0;
        button.MinHeight = 0;
        button.Padding = new(showLabels ? 4 : 0);
        button.CornerRadius = new(Math.Min(8, shortSide / 3));
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.UseSystemFocusVisuals = true;
        button.BorderThickness = new(shortSide < 12 ? 0 : 1);
        button.Tag = entry;
        string label = entry.NameAndSize;
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, CreateMapToolTip(entry));

        if (!showLabels && entry.GroupMembers != null && frame.Width >= 36 && frame.Height >= 30)
        {
            button.Content = new TextBlock
            {
                Text = Loc.T("Autres éléments", "Other items"), FontSize = 10,
                TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap
            };
        }
        else if (shortSide >= 20)
        {
            var icon = new FontIcon
            {
                Glyph = entry.IsDirectory ? "\uE8B7" : entry.GroupMembers != null ? "\uE8C8" : "\uE8A5",
                FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = showLabels ? Math.Clamp(shortSide * 0.28, 15, 66) : Math.Min(shortSide * 0.57, 20),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var content = new StackPanel { Spacing = 2, IsHitTestVisible = false };
            content.Children.Add(icon);
            if (showLabels)
            {
                string title = entry.GroupMembers != null ? Loc.T("Autres éléments", "Other items") : entry.DisplayName;
                content.Children.Add(new TextBlock
                {
                    Text = title, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                    FontSize = shortSide >= 125 ? 14 : 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                });
                content.Children.Add(new TextBlock
                {
                    Text = entry.SizeText, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                    FontSize = shortSide >= 125 ? 13 : 11
                });
            }
            button.Content = content;
        }

        button.Click += OnMapButtonClick;
        return button;
    }

    private static ToolTip CreateMapToolTip(EverythingElseFolder entry)
    {
        const int previewLimit = 5;
        var title = new TextBlock
        {
            Text = entry.NameAndSize, MaxWidth = 360, TextWrapping = TextWrapping.Wrap
        };
        if (entry.GroupMembers is not { } members)
            return new ToolTip { Content = title };

        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var content = new StackPanel { MaxWidth = 360, Spacing = 4, Children = { title } };
        foreach (var member in members.Take(previewLimit))
        {
            content.Children.Add(new TextBlock
            {
                Text = member.NameAndSize, TextWrapping = TextWrapping.Wrap, MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        int remaining = members.Count - previewLimit;
        if (remaining > 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = Loc.Format($"… et {remaining} de plus. Cliquez pour tout voir.", $"… and {remaining} more. Click to see all."),
                TextWrapping = TextWrapping.Wrap
            });
        }
        return new ToolTip { Content = content };
    }

    private void InitializeMapEntrance()
    {
        AddMapEntranceAnimation(TreemapCanvas, "Opacity", 0.7, 1);
        AddMapEntranceAnimation(MapEntranceScale, "ScaleX", 0.97, 1);
        AddMapEntranceAnimation(MapEntranceScale, "ScaleY", 0.97, 1);
    }

    private void AddMapEntranceAnimation(DependencyObject target, string property, double from, double to)
    {
        var animation = new DoubleAnimation
        {
            From = from, To = to, Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        _mapEntrance.Children.Add(animation);
    }

    private void PlayMapEntrance()
    {
        _mapEntrance.Stop();
        if (MapAnimationsEnabled && TreemapCanvas.Children.Count > 0)
        {
            _mapEntrance.Begin();
#if PURGE_UX_TEST
            MapEntranceCount++;
#endif
        }
    }

    private async void OnMapButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EverythingElseFolder entry } button)
            await OpenMapEntryAsync(entry, button.FocusState == FocusState.Keyboard);
    }

    private void OnGroupMemberContainerChanged(ListViewBase sender, ContainerContentChangingEventArgs e)
    {
        if (!e.InRecycleQueue && e.Item is EverythingElseFolder entry)
            AutomationProperties.SetName(e.ItemContainer, entry.NameAndSize);
    }

    private async Task OpenMapEntryAsync(EverythingElseFolder entry, bool keyboard)
    {
        if (entry.GroupMembers is { } members)
        {
            _selected = null;
            UpdateInspector();
            GroupDetailsTitle.Text = entry.NameAndSize;
            GroupMembersList.ItemsSource = members;
            GroupDetails.Visibility = Visibility.Visible;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (GroupDetails.Visibility != Visibility.Visible || !ReferenceEquals(GroupMembersList.ItemsSource, members)) return;
                ExplorerScroll.UpdateLayout();
                GroupDetails.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
                GroupMembersList.UpdateLayout();
                var state = keyboard ? FocusState.Keyboard : FocusState.Programmatic;
                if (GroupMembersList.ContainerFromIndex(0) is not Control first || !first.Focus(state))
                    CloseGroupBtn.Focus(state);
            });
            return;
        }
        CloseGroupDetails();
        if (!entry.IsDirectory)
        {
            _selected = entry;
            UpdateInspector();
            return;
        }

        await NavigateAsync(entry.FullPath);
        if (keyboard && _path == entry.FullPath)
            (TreemapCanvas.Children.OfType<Button>().FirstOrDefault() ?? BackBtn).Focus(FocusState.Keyboard);
    }

    private async void OnGroupMemberClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not EverythingElseFolder entry || GroupMembersList.ItemsSource is not IReadOnlyList<EverythingElseFolder> members
            || !members.Contains(entry)) return;

        if (entry.IsDirectory)
        {
            bool keyboard = IsKeyboardFocusWithin(GroupMembersList);
            await Task.Yield();
            if (ReferenceEquals(GroupMembersList.ItemsSource, members))
                await OpenMapEntryAsync(entry, keyboard);
            return;
        }

        _selected = entry;
        UpdateInspector();
    }

#if PURGE_UX_TEST
    internal Task OpenMapEntryForKeyboardProbeAsync(EverythingElseFolder entry) => OpenMapEntryAsync(entry, true);
#endif

}
