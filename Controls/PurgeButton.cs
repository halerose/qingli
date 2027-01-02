using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using PurgeWin.Theme;
using Windows.UI;

namespace PurgeWin.Controls;

public enum ButtonRole { Primary, Secondary, Destructive, Quiet, Soft, Ghost, Safe, Ink, Warning }
public enum ButtonSize { Small, Compact, Regular, Large }

public enum PurgeButtonVariant { Primary, Secondary, Destructive, Ghost, Soft }
public enum PurgeButtonSize { Small, Compact, Regular, Large }

/// Port of PurgeButtonStyle: every action is a pill. Hover, pressed,
/// disabled (0.45 opacity), and active spinner (IsBusy) come from here.
public sealed class PurgeButton : Button
{
    private const string PillTemplateXaml = """
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         TargetType="Button">
          <Border x:Name="PillBorder" Background="{TemplateBinding Background}"
                  BorderBrush="{TemplateBinding BorderBrush}"
                  BorderThickness="{TemplateBinding BorderThickness}"
                  CornerRadius="{TemplateBinding CornerRadius}"
                  Padding="{TemplateBinding Padding}">
            <Border.BackgroundTransition>
              <BrushTransition Duration="0:0:0.14"/>
            </Border.BackgroundTransition>
            <StackPanel Orientation="Horizontal" HorizontalAlignment="Center" VerticalAlignment="Center" Spacing="6">
              <ProgressRing x:Name="BusySpinner" Width="13" Height="13"
                            IsActive="False" Visibility="Collapsed"
                            Foreground="{TemplateBinding Foreground}"/>
              <ContentPresenter Content="{TemplateBinding Content}"
                                ContentTemplate="{TemplateBinding ContentTemplate}"
                                Foreground="{TemplateBinding Foreground}"
                                HorizontalAlignment="Center"
                                VerticalAlignment="Center"/>
            </StackPanel>
          </Border>
        </ControlTemplate>
        """;

    private static ControlTemplate? _pillTemplate;
    private ProgressRing? _busySpinner;
    private Border? _pillBorder;
    private const double BackgroundTransitionMs = 140;

    public static readonly DependencyProperty RoleProperty = DependencyProperty.Register(
        nameof(Role), typeof(ButtonRole), typeof(PurgeButton),
        new PropertyMetadata(ButtonRole.Secondary, (d, _) => ((PurgeButton)d).Refresh()));

    public static readonly DependencyProperty VariantProperty = DependencyProperty.Register(
        nameof(Variant), typeof(PurgeButtonVariant), typeof(PurgeButton),
        new PropertyMetadata(PurgeButtonVariant.Secondary, (d, e) =>
        {
            var pb = (PurgeButton)d;
            pb.Role = (PurgeButtonVariant)e.NewValue switch
            {
                PurgeButtonVariant.Primary => ButtonRole.Primary,
                PurgeButtonVariant.Destructive => ButtonRole.Destructive,
                PurgeButtonVariant.Ghost => ButtonRole.Quiet,
                PurgeButtonVariant.Soft => ButtonRole.Soft,
                _ => ButtonRole.Secondary,
            };
        }));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(PurgeButtonSize), typeof(PurgeButton),
        new PropertyMetadata(PurgeButtonSize.Regular, (d, _) => ((PurgeButton)d).ApplySize()));

    public static readonly DependencyProperty IsBusyProperty = DependencyProperty.Register(
        nameof(IsBusy), typeof(bool), typeof(PurgeButton),
        new PropertyMetadata(false, (d, _) => ((PurgeButton)d).OnBusyChanged()));

    public ButtonRole Role { get => (ButtonRole)GetValue(RoleProperty); set => SetValue(RoleProperty, value); }
    public PurgeButtonVariant Variant { get => (PurgeButtonVariant)GetValue(VariantProperty); set => SetValue(VariantProperty, value); }
    public PurgeButtonSize Size { get => (PurgeButtonSize)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public bool IsBusy { get => (bool)GetValue(IsBusyProperty); set => SetValue(IsBusyProperty, value); }

    private bool _hover;
    private bool _pressed;

    public PurgeButton()
    {
        Template = _pillTemplate ??= (ControlTemplate)XamlReader.Load(PillTemplateXaml);
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        ApplySize();
        RegisterPropertyChangedCallback(IsPressedProperty, LiquidMotion.OnPress);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => Refresh();
        IsEnabledChanged += (_, _) => Refresh();
        PointerEntered += (_, _) => { _hover = true; Refresh(); };
        PointerExited += (_, _) => { _hover = false; _pressed = false; Refresh(); };
        AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => { _pressed = true; Refresh(); }), true);
        AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => { _pressed = false; Refresh(); }), true);
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        LiquidMotion.SettingsChanged -= OnThemeSettingsChanged;
        LiquidMotion.SettingsChanged += OnThemeSettingsChanged;
        Refresh();
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e) =>
        LiquidMotion.SettingsChanged -= OnThemeSettingsChanged;

    private void OnThemeSettingsChanged()
    {
        if (DispatcherQueue is { HasThreadAccess: false } queue)
        {
            queue.TryEnqueue(() => { if (IsLoaded) Refresh(); });
            return;
        }
        if (IsLoaded) Refresh();
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _pillBorder = GetTemplateChild("PillBorder") as Border;
        _busySpinner = GetTemplateChild("BusySpinner") as ProgressRing;
        UpdateBusyUi();
        ApplyBackgroundTransition();
    }

    private void OnBusyChanged()
    {
        UpdateBusyUi();
        Refresh();
    }

    private void UpdateBusyUi()
    {
        if (_busySpinner is not null)
        {
            _busySpinner.IsActive = IsBusy;
            _busySpinner.Visibility = IsBusy ? Visibility.Visible : Visibility.Collapsed;
        }
        IsHitTestVisible = !IsBusy;
    }

    private void ApplySize()
    {
        (Height, FontSize, Padding) = Size switch
        {
            PurgeButtonSize.Small or PurgeButtonSize.Compact => (26d, 12d, new Thickness(11, 0, 11, 0)),
            PurgeButtonSize.Large => (38d, 15d, new Thickness(20, 0, 20, 0)),
            _ => (30d, 13d, new Thickness(14, 0, 14, 0)),
        };
        CornerRadius = new CornerRadius(Height / 2);
    }

#if PURGE_UX_TEST
    internal void TestSetState(bool hover, bool pressed)
    {
        _hover = hover;
        _pressed = pressed;
        Refresh();
    }
#endif

    public void Refresh()
    {
        ApplyBackgroundTransition();
        if (ThemeBrushes.IsHighContrast)
        {
            RefreshHighContrast();
            return;
        }
        Opacity = IsBusy ? 0.95 : 1.0;
        var state = _pressed ? "Pressed" : _hover ? "Hover" : "";
        string fill, label;
        string? border = null;
        if (!IsEnabled && Role != ButtonRole.Safe)
        {
            bool quiet = Role is ButtonRole.Quiet or ButtonRole.Ghost;
            var disabledFg = ThemeBrushes.Get(this, "OnActionPrimaryDisabled");
            Background = quiet ? new SolidColorBrush(Microsoft.UI.Colors.Transparent) : ThemeBrushes.Get(this, "ActionPrimaryDisabled");
            Foreground = disabledFg;
            BorderBrush = null;
            BorderThickness = new Thickness(0);
            if (_busySpinner is not null) _busySpinner.Foreground = disabledFg;
            PropagateForeground(Content as DependencyObject, disabledFg);
            return;
        }
        switch (Role)
        {
            case ButtonRole.Primary:
                fill = "ActionPrimary" + state; label = "OnActionPrimary"; break;
            case ButtonRole.Ink:
                fill = "ActionInk" + state; label = "OnActionInk"; break;
            case ButtonRole.Safe when !IsEnabled:
                fill = "ActionSafeDisabled"; label = "OnActionSafeDisabled"; break;
            case ButtonRole.Safe:
                fill = "ActionSafe" + state; label = "OnActionSafe"; break;
            case ButtonRole.Warning:
                fill = "ActionWarning" + state; label = "OnActionWarning"; break;
            case ButtonRole.Destructive:
                fill = "ActionDestructive" + state; label = "OnActionPrimary"; break;
            case ButtonRole.Quiet or ButtonRole.Ghost:
                fill = state == "" ? "" : "FillSecondary" + (state == "Pressed" ? "Hover" : ""); label = "TextPrimary"; break;
            case ButtonRole.Soft:
                fill = "FillSecondary" + state; label = "TextPrimary"; break;
            default:
                fill = state switch
                {
                    "Pressed" => "FillSecondary",
                    "Hover" => "SurfaceCardHover",
                    _ => "SurfaceCard"
                };
                label = "TextPrimary";
                border = "BorderStrong";
                break;
        }
        var fg = Role == ButtonRole.Destructive
            ? new SolidColorBrush(Microsoft.UI.Colors.White)
            : ThemeBrushes.Get(this, label);

        Background = fill == "" ? new SolidColorBrush(Microsoft.UI.Colors.Transparent) : ThemeBrushes.Get(this, fill);
        Foreground = fg;
        BorderBrush = border is null ? null : ThemeBrushes.Get(this, border);
        BorderThickness = new Thickness(border is null ? 0 : 1);
        if (_busySpinner is not null) _busySpinner.Foreground = fg;
        PropagateForeground(Content as DependencyObject, fg);
    }

    private void ApplyBackgroundTransition()
    {
        if (_pillBorder is null) return;
        if (ThemeBrushes.IsHighContrast)
            // Paired system colors must switch in the same frame; a brush
            // transition would briefly show identical text and background.
            _pillBorder.BackgroundTransition = null;
        else
            _pillBorder.BackgroundTransition ??= new BrushTransition { Duration = TimeSpan.FromMilliseconds(BackgroundTransitionMs) };
    }

    private void RefreshHighContrast()
    {
        var colors = ThemeBrushes.HighContrastColors();
        bool filled = Role is ButtonRole.Primary or ButtonRole.Ink or ButtonRole.Destructive or ButtonRole.Warning
            || (Role == ButtonRole.Safe && IsEnabled);
        Color background, foreground, border;
        if (!IsEnabled)
        {
            (background, foreground, border) = (colors.Window, colors.GrayText, colors.GrayText);
        }
        else if (filled)
        {
            (background, foreground, border) = (_pressed, _hover) switch
            {
                (true, _) => (colors.WindowText, colors.Window, colors.WindowText),
                (false, true) => (colors.HighlightText, colors.Highlight, colors.HighlightText),
                _ => (colors.Highlight, colors.HighlightText, colors.HighlightText),
            };
        }
        else
        {
            (background, foreground, border) = (_pressed, _hover) switch
            {
                (true, _) => (colors.WindowText, colors.Window, colors.WindowText),
                (false, true) => (colors.Highlight, colors.HighlightText, colors.HighlightText),
                _ => (colors.Window, colors.WindowText, colors.WindowText),
            };
        }
        Opacity = IsBusy ? 0.95 : 1.0;
        var fg = new SolidColorBrush(foreground);
        Background = new SolidColorBrush(background);
        Foreground = fg;
        BorderBrush = new SolidColorBrush(border);
        BorderThickness = new Thickness(1);
        if (_busySpinner is not null) _busySpinner.Foreground = fg;
        PropagateForeground(Content as DependencyObject, fg);
    }

    private static void PropagateForeground(DependencyObject? node, Brush fg)
    {
        if (node is null) return;
        if (node is TextBlock tb) tb.Foreground = fg;
        else if (node is IconElement icon) icon.Foreground = fg;
        else if (node is Panel panel)
        {
            foreach (var child in panel.Children) PropagateForeground(child, fg);
        }
    }
}
