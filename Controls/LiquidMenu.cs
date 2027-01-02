using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace PurgeWin.Controls;

/// Open the real popup through a growing rounded aperture. Text and hit targets
/// retain their native size and the control keeps its own keyboard behavior.
internal static class LiquidMenu
{
    internal static void Connect(object sender, RoutedEventArgs args)
    {
        var combo = (ComboBox)sender;
        if (VisualTreeHelper.GetChildrenCount(combo) == 0 ||
            VisualTreeHelper.GetChild(combo, 0) is not FrameworkElement root ||
            root.FindName("Popup") is not Popup { Child: FrameworkElement content }) return;

        // Replace WinUI's split opening animation, which otherwise moves a second
        // copy of the selected label while our clip is opening. Never clear the
        // Closed storyboard: WinUI caches it at OnApplyTemplate and only calls
        // FinishClosingDropDown (which actually closes the Popup) once it completes.
        foreach (var group in VisualStateManager.GetVisualStateGroups(root))
        {
            if (group.Name != "DropDownStates") continue;
            foreach (var state in group.States)
            {
                var storyboard = state.Storyboard;
                if (storyboard is null) continue;
                if (storyboard.Children.Any(x => x is Microsoft.UI.Xaml.Media.Animation.SplitCloseThemeAnimation)) continue;
                if (storyboard.Children.Any(x => x is Microsoft.UI.Xaml.Media.Animation.SplitOpenThemeAnimation))
                    state.Storyboard = null;
            }
        }

        content.Loaded += OnOpened;
        combo.Unloaded += Disconnect;
        void OnOpened(object sender, RoutedEventArgs e) => Reveal(combo, content);
        void Disconnect(object sender, RoutedEventArgs e)
        {
            content.Loaded -= OnOpened;
            combo.Unloaded -= Disconnect;
        }
    }

    internal static void Connect(MenuFlyout menu, MenuFlyoutItem firstItem)
    {
        menu.AreOpenCloseAnimationsEnabled = false;
        menu.Opened += (_, _) =>
        {
            if (!LiquidMotion.Enabled) return;
            for (DependencyObject? parent = firstItem; parent != null; parent = VisualTreeHelper.GetParent(parent))
                if (parent is MenuFlyoutPresenter presenter)
                {
                    var visual = ElementCompositionPreview.GetElementVisual(presenter);
                    var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
                    fade.Duration = TimeSpan.FromMilliseconds(190);
                    fade.InsertKeyFrame(0, .82f);
                    fade.InsertKeyFrame(1, 1);
                    visual.StartAnimation("Opacity", fade);
                    break;
                }
        };
    }

    private static void Reveal(FrameworkElement trigger, FrameworkElement content)
    {
        if (!LiquidMotion.Enabled || content.ActualWidth < 1 || content.ActualHeight < 1) return;
        var visual = ElementCompositionPreview.GetElementVisual(content);
        var compositor = visual.Compositor;
        var center = trigger.TransformToVisual(content).TransformPoint(
            new Point(trigger.ActualWidth / 2, trigger.ActualHeight / 2));
        Vector2 size = content.ActualSize;
        var anchor = Vector2.Clamp(new((float)center.X, (float)center.Y), Vector2.Zero, size);
        // A native combo can open over its own selection. Keep overlapping
        // text perfectly aligned and opaque throughout that reveal.
        bool overlaps = center.Y > 0 && center.Y < size.Y;
        float edge = center.Y >= size.Y ? 1 : -1;
        var shape = compositor.CreateRoundedRectangleGeometry();
        var clip = compositor.CreateGeometricClip(shape);
        var previous = visual.Clip;
        visual.Clip = clip;

        var grow = compositor.CreateVector2KeyFrameAnimation();
        var offset = compositor.CreateVector2KeyFrameAnimation();
        var radius = compositor.CreateVector2KeyFrameAnimation();
        var ease = compositor.CreateCubicBezierEasingFunction(new(.25f, .7f), new(.25f, 1));
        void Frame(float time, float width, float height, float corner)
        {
            var extent = size * new Vector2(width, height);
            var position = Vector2.Clamp(anchor - extent / 2, Vector2.Zero, size - extent);
            grow.InsertKeyFrame(time, extent, ease);
            offset.InsertKeyFrame(time, position, ease);
            radius.InsertKeyFrame(time, new(Math.Min(corner, Math.Min(extent.X, extent.Y) / 2)), ease);
        }

        Frame(0, .2f, .12f, 22);
        Frame(.32f, .67f, .34f, 20);
        Frame(.82f, 1, 1, 12);
        Frame(1, 1, 1, 8);
        grow.Duration = offset.Duration = radius.Duration = TimeSpan.FromMilliseconds(340);
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        if (!overlaps)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(content, true);
            var slide = compositor.CreateVector3KeyFrameAnimation();
            slide.Duration = grow.Duration;
            slide.InsertKeyFrame(0, new(0, edge * 17, 0));
            slide.InsertKeyFrame(.32f, new(0, edge * 5, 0), ease);
            slide.InsertKeyFrame(.82f, new(0, -edge * 2, 0), ease);
            slide.InsertKeyFrame(1, Vector3.Zero, ease);
            visual.StartAnimation("Translation", slide);
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.Duration = TimeSpan.FromMilliseconds(110);
            fade.InsertKeyFrame(0, .5f);
            fade.InsertKeyFrame(1, 1, ease);
            visual.StartAnimation("Opacity", fade);
        }
        shape.StartAnimation("Size", grow);
        shape.StartAnimation("Offset", offset);
        shape.StartAnimation("CornerRadius", radius);
        batch.Completed += (_, _) => Restore();
        content.Unloaded += OnUnloaded;
        batch.End();

        void OnUnloaded(object sender, RoutedEventArgs e) => Restore();
        void Restore()
        {
            content.Unloaded -= OnUnloaded;
            if (visual.Clip != clip) return;
            visual.Clip = previous;
            if (!overlaps)
            {
                visual.StopAnimation("Translation");
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                visual.Opacity = 1;
            }
        }
    }
}
