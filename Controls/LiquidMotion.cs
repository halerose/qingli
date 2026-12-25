using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Windows.UI.ViewManagement;

namespace PurgeWin.Controls;

/// Small responses applied to the existing visual. No snapshots or duplicate labels.
public sealed class LiquidMotion : DependencyObject
{
    private static readonly UISettings Settings = new();
    private static readonly AccessibilitySettings Accessibility = new();
    private static readonly object SettingsLock = new();
    private static Action? _settingsChanged;
    private static bool _animationsSubscribed, _preferenceSubscribed;
    private static Microsoft.UI.System.ThemeSettings? _themeSettings;
#if PURGE_UX_TEST
    internal static bool? TestEnabledOverride { get; set; }
    internal static int TestSubscriberCount { get { lock (SettingsLock) return _settingsChanged?.GetInvocationList().Length ?? 0; } }
    internal static bool TestHasContrastNotifications => _themeSettings is not null;
    internal static bool TestHasAnimationNotifications => _animationsSubscribed || _preferenceSubscribed;
    internal static void TestNotifySettingsChanged() => NotifySettingsChanged();
    internal static bool Enabled => TestEnabledOverride ?? (Settings.AnimationsEnabled && !Accessibility.HighContrast);
#else
    internal static bool Enabled => Settings.AnimationsEnabled && !Accessibility.HighContrast;
#endif

    internal static event Action SettingsChanged
    {
        add
        {
            lock (SettingsLock)
            {
                if (_settingsChanged is null)
                {
                    if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                    {
                        try { Settings.AnimationsEnabledChanged += OnAnimationsChanged; _animationsSubscribed = true; }
                        catch (COMException) { }
                    }
                    if (!_animationsSubscribed)
                    {
                        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
                        _preferenceSubscribed = true;
                    }
                }
                _settingsChanged += value;
                // The UWP HighContrastChanged event requires CoreWindow. WinUI
                // desktop uses the window-scoped Windows App SDK event instead.
                if (_themeSettings is null && App.CurrentWindow is { } window)
                {
                    _themeSettings = Microsoft.UI.System.ThemeSettings.CreateForWindowId(window.AppWindow.Id);
                    _themeSettings.Changed += OnThemeChanged;
                }
            }
        }
        remove
        {
            lock (SettingsLock)
            {
                _settingsChanged -= value;
                if (_settingsChanged is not null) return;
                if (_animationsSubscribed && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                { Settings.AnimationsEnabledChanged -= OnAnimationsChanged; _animationsSubscribed = false; }
                if (_preferenceSubscribed) { SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; _preferenceSubscribed = false; }
                if (_themeSettings is not null)
                {
                    _themeSettings.Changed -= OnThemeChanged;
                    _themeSettings = null;
                }
            }
        }
    }

    private static void OnAnimationsChanged(UISettings sender, object args) => NotifySettingsChanged();
    private static void OnThemeChanged(Microsoft.UI.System.ThemeSettings sender, object args) => NotifySettingsChanged();
    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs args) => NotifySettingsChanged();
    private static void NotifySettingsChanged() => Volatile.Read(ref _settingsChanged)?.Invoke();

    // ThemeSettings is tied to the native window; detach while its HWND is
    // still alive rather than waiting for the XAML tree to unload afterward.
    internal static void PrepareForWindowClose()
    {
        lock (SettingsLock)
        {
            if (_themeSettings is null) return;
            _themeSettings.Changed -= OnThemeChanged;
            _themeSettings = null;
        }
    }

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
            visual.StopAnimation("Scale");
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
