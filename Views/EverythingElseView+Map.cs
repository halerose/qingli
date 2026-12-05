using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using PurgeWin.Models;
using PurgeWin.Theme;
using Windows.Foundation;

namespace PurgeWin.Views;

public sealed partial class EverythingElseView
{
    private void OnCanvasSizeChanged(object sender, SizeChangedEventArgs e) => RenderTreemap();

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
        if (TreemapCanvas == null || UnmappedList == null) return;

        string? focusedId = TreemapCanvas.Children.OfType<Button>()
            .FirstOrDefault(t => t.FocusState == FocusState.Keyboard)?.Tag is EverythingElseFolder focused ? focused.Id : null;
        TreemapCanvas.Children.Clear();
        double width = TreemapCanvas.ActualWidth, height = TreemapCanvas.ActualHeight;
        var items = _visible.Where(i => i.Bytes > 0).Take(256).ToArray();
        var tiles = width >= 40 && height >= 40
            ? TreemapLayout.Squarify(items.Select(i => new TreemapItem(i.Id, i.Bytes)).ToArray(), new Rect(0, 0, width, height))
            : [];
        var index = items.ToDictionary(i => i.Id);
        foreach (var tile in tiles)
        {
            var entry = index[tile.Id];
            var button = CreateMapButton(entry, tile.Frame);
            Canvas.SetLeft(button, tile.Frame.X);
            Canvas.SetTop(button, tile.Frame.Y);
            TreemapCanvas.Children.Add(button);
            if (entry.Id == focusedId) button.Focus(FocusState.Keyboard);
        }

        var drawn = tiles.Select(t => t.Id).ToHashSet();
        var outsideMap = _visible.Where(entry => !drawn.Contains(entry.Id)).ToArray();
        UnmappedList.ItemsSource = outsideMap;
        UnmappedEntries.Visibility = outsideMap.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (outsideMap.Length == 0) UnmappedEntries.IsExpanded = false;
    }

    private Button CreateMapButton(EverythingElseFolder entry, Rect frame)
    {
        string fill = entry.Bucket switch
        {
            EverythingElseBucket.ManagedInApps => "ManagedInApps",
            EverythingElseBucket.YourFiles => "YourFiles",
            EverythingElseBucket.LeftAlone => "LeftAlone",
            EverythingElseBucket.ManagedByWindows => "ManagedByWindows",
            _ => "ChartEverythingElse"
        };
        var background = ThemeBrushes.Get(this, fill);
        var foreground = ThemeBrushes.Get(this,
            entry.Bucket == EverythingElseBucket.ManagedByWindows ? "ManagedByWindowsLabel" : "BucketLabel");
        double shortSide = Math.Min(frame.Width, frame.Height);
        bool showLabels = frame.Width >= 55 && frame.Height >= 60;
        var button = new Button
        {
            Width = frame.Width,
            Height = frame.Height,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new(showLabels ? 4 : 0),
            CornerRadius = new(Math.Min(8, shortSide / 3)),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            UseSystemFocusVisuals = true,
            Background = background,
            BorderBrush = ThemeBrushes.Get(this, "BorderSubtle"),
            BorderThickness = new(shortSide < 12 ? 0 : 1),
            Tag = entry
        };
        button.Resources["ButtonBackgroundPointerOver"] = background;
        var color = background.Color;
        button.Resources["ButtonBackgroundPressed"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(
            Windows.UI.Color.FromArgb(color.A, (byte)(color.R * 0.88), (byte)(color.G * 0.88), (byte)(color.B * 0.88)));
        button.Resources["ButtonBorderBrushPointerOver"] = foreground;
        button.Resources["ButtonBorderBrushPressed"] = foreground;
        string label = entry.NameAndSize;
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, new ToolTip
        {
            Content = new TextBlock { Text = label, MaxWidth = 360, TextWrapping = TextWrapping.Wrap }
        });

        if (shortSide >= 20)
        {
            var icon = new FontIcon
            {
                Glyph = entry.IsDirectory ? "\uE8B7" : "\uE8A5",
                FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = showLabels ? Math.Clamp(shortSide * 0.28, 15, 66) : Math.Min(shortSide * 0.57, 20),
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = foreground
            };
            var content = new StackPanel { Spacing = 2, IsHitTestVisible = false };
            content.Children.Add(icon);
            if (showLabels)
            {
                content.Children.Add(new TextBlock
                {
                    Text = entry.DisplayName, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                    FontSize = shortSide >= 125 ? 14 : 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = foreground
                });
                content.Children.Add(new TextBlock
                {
                    Text = entry.SizeText, TextAlignment = TextAlignment.Center,
                    FontSize = shortSide >= 125 ? 13 : 11, Foreground = foreground
                });
            }
            button.Content = content;
        }

        button.Click += OnMapButtonClick;
        return button;
    }

    private async void OnMapButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EverythingElseFolder entry } button)
            await OpenMapEntryAsync(entry, button.FocusState == FocusState.Keyboard);
    }

    private async void OnUnmappedItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is EverythingElseFolder entry)
            await OpenMapEntryAsync(entry, UnmappedList.FocusState == FocusState.Keyboard);
    }

    private void OnUnmappedContainerChanged(ListViewBase sender, ContainerContentChangingEventArgs e)
    {
        if (!e.InRecycleQueue && e.Item is EverythingElseFolder entry)
            AutomationProperties.SetName(e.ItemContainer, entry.NameAndSize);
    }

    private async Task OpenMapEntryAsync(EverythingElseFolder entry, bool keyboard)
    {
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

}
