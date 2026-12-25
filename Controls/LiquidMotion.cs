using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace PurgeWin.Controls;

/// Small responses applied to the existing visual. No snapshots or duplicate labels.
public sealed class LiquidMotion : DependencyObject
{
    private static readonly UISettings Settings = new();
    private static readonly AccessibilitySettings Accessibility = new();
    internal static bool Enabled => Settings.AnimationsEnabled && !Accessibility.HighContrast;

    public static readonly DependencyProperty AnimateProperty = DependencyProperty.RegisterAttached(
        "Animate", typeof(bool), typeof(LiquidMotion), new PropertyMetadata(false, OnAnimateChanged));
    private static readonly DependencyProperty PressTokenProperty = DependencyProperty.RegisterAttached(
        "PressToken", typeof(long), typeof(LiquidMotion), new PropertyMetadata(0L));

    public static bool GetAnimate(DependencyObject target) => (bool)target.GetValue(AnimateProperty);
    public static void SetAnimate(DependencyObject target, bool value) => target.SetValue(AnimateProperty, value);

    private static void OnAnimateChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        bool attach = (bool)e.NewValue;
        switch (sender)
        {
            case ComboBox combo:
                if (attach) combo.Loaded += LiquidMenu.Connect;
                else combo.Loaded -= LiquidMenu.Connect;
                break;
            case CheckBox check:
                if (attach) check.Click += CheckClicked;
                else check.Click -= CheckClicked;
                break;
            case Button button:
                if (attach)
                    button.SetValue(PressTokenProperty, button.RegisterPropertyChangedCallback(ButtonBase.IsPressedProperty, OnPress));
                else
                {
                    button.UnregisterPropertyChangedCallback(ButtonBase.IsPressedProperty, (long)button.GetValue(PressTokenProperty));
                    button.ClearValue(PressTokenProperty);
                }
                break;
        }
    }

    private static void CheckClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not CheckBox { IsChecked: not false } check || !Enabled) return;
        if (VisualTreeHelper.GetChildrenCount(check) > 0 &&
            VisualTreeHelper.GetChild(check, 0) is FrameworkElement root &&
            root.FindName("CheckGlyph") is FrameworkElement glyph)
            Pop(glyph, .86f, 1.06f, 240);
    }

    internal static void OnPress(DependencyObject sender, DependencyProperty property)
    {
        if (sender is not Button button || !button.IsLoaded ||
            VisualTreeHelper.GetChildrenCount(button) == 0) return;
        var face = (FrameworkElement)VisualTreeHelper.GetChild(button, 0);
        float down = .97f;
        if (button.Content is Grid grid && grid.Children.FirstOrDefault() is FontIcon icon)
        {
            face = icon;
            down = .9f;
        }
        else if (button is not PurgeButton) down = .95f;
        Scale(face, button.IsPressed ? down : 1f, button.IsPressed ? 105 : 195, button.IsPressed ? 0 : 1.018f);
    }

    internal static void Pop(FrameworkElement element, float from = .94f, float peak = 1.04f, int ms = 310)
    {
        if (Enabled && element.IsLoaded) Scale(element, 1, ms, peak, from);
    }

    internal static void Scale(FrameworkElement element, float to, int ms, float peak = 0, float? from = null)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!Enabled)
        {
            visual.Scale = Vector3.One;
            return;
        }
        var compositor = visual.Compositor;
        visual.CenterPoint = new Vector3(element.ActualSize / 2, 0);
        var curve = compositor.CreateCubicBezierEasingFunction(new(.22f, .62f), new(.35f, 1));
        var animation = compositor.CreateVector3KeyFrameAnimation();
        animation.Duration = TimeSpan.FromMilliseconds(ms);
        if (from.HasValue) animation.InsertKeyFrame(0, new(from.Value, from.Value, 1));
        else animation.InsertExpressionKeyFrame(0, "this.StartingValue");
        if (peak > 0) animation.InsertKeyFrame(.58f, new(peak, peak, 1), curve);
        animation.InsertKeyFrame(1, new(to, to, 1), curve);
        visual.StartAnimation("Scale", animation);
    }
}
