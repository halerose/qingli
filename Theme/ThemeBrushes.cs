using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace PurgeWin.Theme;

/// Purge for Windows:. Provides fail-safe brush
/// lookup in C# and manages Light/Dark/System theme switching + TitleBar styling.
public static class ThemeBrushes
{
    public static event Action? ThemeChanged;

    private static readonly Dictionary<string, (uint Light, uint Dark)> Palette = new()
    {
        ["TextPrimary"] = (0x1C2431, 0xEDF1F7),
        ["TextSecondary"] = (0x556173, 0xB1BCCB),
        ["TextTertiary"] = (0x697587, 0x96A2B3),
        ["TextCaptionStrong"] = (0x415064, 0xC6D0DE),
        ["BodySecondary"] = (0x475569, 0xB1BCCB),
        ["InfoIconInk"] = (0x64748B, 0x94A3B8),
        ["GroupBadgeFill"] = (0xE8EEF5, 0x333B47),
        ["GroupBadgeInk"] = (0x334155, 0xD5DDE8),
        ["LeftoverConfirmInk"] = (0x475569, 0xD5DDE8),
        ["LeftoverConfirmDot"] = (0xB45309, 0xF59E0B),
        ["LeftoverConfirmBadgeFill"] = (0xFEF9EC, 0x302A1E),
        ["SettingsDescriptionInk"] = (0x526071, 0xA9B5C5),
        ["SettingsComboBorder"] = (0xCBD5E1, 0x4B5563),
        ["CategoryTabSelectedInk"] = (0x1E3A8A, 0xBFDBFE),
        ["UpdateWarningIconInk"] = (0xC2410C, 0xFB923C),
        ["OneDriveCardSelectedBorder"] = (0x3B82F6, 0x60A5FA),
        ["OneDriveCardSelectedFill"] = (0xF8FBFF, 0x1C2836),
        ["HeadingInk"] = (0x0F172A, 0xF1F4F8),
        ["SegmentDisabledForeground"] = (0x596374, 0xE4EAF2),
        ["SurfaceBase"] = (0xF4F5F7, 0x171A1F),
        ["SurfacePrimary"] = (0xF4F5F7, 0x171A1F),
        ["SurfaceCard"] = (0xFFFFFF, 0x21252B),
        ["SurfaceElevated"] = (0xFFFFFF, 0x242932),
        ["SurfaceRaised"] = (0xFFFFFF, 0x292F38),
        ["SurfaceCardHover"] = (0xF6F8FA, 0x2A3039),
        ["FillSecondary"] = (0xEDF0F4, 0x292F38),
        ["FillSecondaryHover"] = (0xE6EAF0, 0x323A45),
        ["FillSecondaryPressed"] = (0xDDE3EB, 0x3B4451),
        ["BorderSubtle"] = (0xE2E5EA, 0x343B46),
        ["CardBorderSoft"] = (0xE9EEF5, 0x2F3641),
        ["RowDivider"] = (0xEEF2F6, 0x2F3641),
        ["SectionRule"] = (0xE2E8F0, 0x343B46),
        ["ZeroCountInk"] = (0x526071, 0x94A3B8),
        ["ThemeCardIdleBorder"] = (0xE2E8F0, 0x343B46),
        ["Hairline"] = (0xE2E5EA, 0x343B46),
        ["BorderStrong"] = (0xCDD4DF, 0x46505F),
        ["ActionPrimary"] = (0x29323E, 0xE3EAF4),
        ["ActionPrimaryHover"] = (0x384454, 0xEDF2FA),
        ["ActionPrimaryPressed"] = (0x1D2530, 0xC9D3E2),
        ["ActionPrimaryDisabled"] = (0xECEFF3, 0x2A303A),
        ["OnActionPrimary"] = (0xFFFFFF, 0x171A1F),
        ["OnActionPrimaryDisabled"] = (0x8B95A5, 0x8E9AAC),
        ["FocusRingBrush"] = (0x475569, 0x94A3B8),
        ["OverviewCanvas"] = (0xF4F5F7, 0x171A1F),
        ["SidebarSurface"] = (0xF8F9FB, 0x1B1E24),
        ["SidebarFooterInk"] = (0x657185, 0x96A2B3),
        ["OverviewInk"] = (0x111827, 0xF1F4F8),
        ["OverviewMuted"] = (0x556173, 0xB6BFCC),
        ["OverviewReviewInk"] = (0x596678, 0xA9B5C6),
        ["OverviewChevron"] = (0x7E8998, 0x919DAF),
        ["OverviewModeSelected"] = (0x5A6678, 0x5A6678),
        ["GlassLabel"] = (0x0F172A, 0xFFFFFF),
        ["SidebarSelectedGlyph"] = (0x334155, 0xD5DDE8),
        ["GlassNavigation"] = (0xE4E8ED, 0x343B46),
        ["OverviewOnPanelMuted"] = (0xD0D7E2, 0xD0D7E2),
        ["OverviewOnPanel"] = (0xFFFFFF, 0xFFFFFF),
        ["OverviewModeUnselected"] = (0xDDE4EE, 0xDDE4EE),
        ["OverviewPanelWarning"] = (0xF5C572, 0xF5C572),
        ["ActionInk"] = (0x0F172A, 0x0F172A),
        ["ActionInkHover"] = (0x1E293B, 0x1E293B),
        ["ActionInkPressed"] = (0x0A1320, 0x0A1320),
        ["OnActionInk"] = (0xFFFFFF, 0xFFFFFF),
        ["ActionSafe"] = (0xA3E6C3, 0xA3E6C3),
        ["ActionSafeHover"] = (0xB3EED1, 0xB3EED1),
        ["ActionSafePressed"] = (0x93D6B3, 0x93D6B3),
        ["OnActionSafe"] = (0x182116, 0x182116),
        ["ActionSafeDisabled"] = (0x404B52, 0x505050),
        ["OnActionSafeDisabled"] = (0xC6CED3, 0xD5D5D5),
        ["ActionWarning"] = (0x9A5B00, 0xF2B84B),
        ["ActionWarningHover"] = (0x8A5100, 0xF7C667),
        ["ActionWarningPressed"] = (0x7A4700, 0xDFA53A),
        ["OnActionWarning"] = (0xFFFFFF, 0x171615),
        ["ActionDestructive"] = (0xD1312A, 0xD9372D),
        ["ActionDestructiveHover"] = (0xBC2B25, 0xE2453B),
        ["ActionDestructivePressed"] = (0xA92620, 0xC4302A),
        ["StatusSafeText"] = (0x1F7A35, 0x5FD36B),
        ["StatusSafeFill"] = (0xE6F4EA, 0x1B2E22),
        ["StatusCheckText"] = (0x8A5300, 0xF2B84B),
        ["StatusCheckFill"] = (0xFAEEDA, 0x332910),
        ["StatusManualText"] = (0x24559A, 0xA8C8FF),
        ["StatusManualFill"] = (0xE7F0FF, 0x213652),
        ["StatusDangerText"] = (0xB4302A, 0xF47468),
        ["StatusDangerFill"] = (0xFBE8E5, 0x321B19),
        ["StatusUnsureText"] = (0x556173, 0xB1BCCB),
        ["StatusUnsureFill"] = (0xEDF0F4, 0x292F38),
        ["AccentCelebrate"] = (0xD18F00, 0xFFC70D),
        ["ChartAppCaches"] = (0x56B4E9, 0x6CC3F0),
        ["ChartDevTools"] = (0x0072B2, 0x3A94D0),
        ["ChartLargeFiles"] = (0xE69F00, 0xF0B020),
        ["ChartApps"] = (0xD55E00, 0xE8772A),
        ["ChartInstalledApps"] = (0xD55E00, 0xE8772A),
        ["ChartLeftovers"] = (0xCC79A7, 0xDA93BA),
        ["ChartAppLeftovers"] = (0xCC79A7, 0xDA93BA),
        ["ChartAppCachesTile"] = (0x3399D3, 0x3A9BD5),
        ["ChartDevToolsTile"] = (0x0072B2, 0x1E78BA),
        ["ChartLeftoversTile"] = (0xB35A8D, 0xBE6C9C),
        ["ChartEverythingElse"] = (0x8C8983, 0xA8A49D),
        ["ChartFreeSpace"] = (0xDAD7D2, 0x4E4B47),
        ["ManagedInApps"] = (0x3E8FD3, 0x5AA9E6),
        ["YourFiles"] = (0xD39B2F, 0xE3B04B),
        ["LeftAlone"] = (0xCC6655, 0xD9786A),
        ["ManagedByWindows"] = (0x8A8781, 0x6E6B66),
        ["BucketLabel"] = (0x171615, 0x171615),
        ["ManagedByWindowsLabel"] = (0x171615, 0xF4F2EE),
    };

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public readonly record struct HighContrastPalette(Color Window, Color WindowText, Color Highlight,
        Color HighlightText, Color GrayText);

    private const int SysColorWindow = 5;
    private const int SysColorWindowText = 8;
    private const int SysColorHighlight = 13;
    private const int SysColorHighlightText = 14;
    private const int SysColorGrayText = 17;

    [DllImport("user32.dll")]
    private static extern uint GetSysColor(int index);

#if PURGE_UX_TEST
    internal static bool? TestHighContrastOverride { get; set; }
    internal static HighContrastPalette? TestHighContrastPaletteOverride { get; set; }
#endif

    public static bool IsHighContrast
    {
        get
        {
#if PURGE_UX_TEST
            if (TestHighContrastOverride is { } forced) return forced;
#endif
            try { return new AccessibilitySettings().HighContrast; }
            catch { return false; }
        }
    }

    public static HighContrastPalette HighContrastColors()
    {
#if PURGE_UX_TEST
        if (TestHighContrastPaletteOverride is { } forced) return forced;
#endif
        return new(SystemColor(SysColorWindow), SystemColor(SysColorWindowText), SystemColor(SysColorHighlight),
            SystemColor(SysColorHighlightText), SystemColor(SysColorGrayText));
    }

    private static Color SystemColor(int index)
    {
        uint value = GetSysColor(index);
        return Color.FromArgb(255, (byte)(value & 0xFF), (byte)((value >> 8) & 0xFF), (byte)((value >> 16) & 0xFF));
    }

    private static volatile bool _cachedIsDark = true;

    public static bool IsDarkTheme(FrameworkElement? element = null)
    {
        try
        {
            if (App.CurrentWindow?.DispatcherQueue?.HasThreadAccess == true)
            {
                if (element is not null && element.ActualTheme != ElementTheme.Default)
                    return _cachedIsDark = (element.ActualTheme == ElementTheme.Dark);
                if (App.CurrentWindow?.Content is FrameworkElement root && root.ActualTheme != ElementTheme.Default)
                    return _cachedIsDark = (root.ActualTheme == ElementTheme.Dark);
                if (Application.Current is not null)
                    return _cachedIsDark = (Application.Current.RequestedTheme == ApplicationTheme.Dark);
            }
        }
        catch { }
        return _cachedIsDark;
    }

    public static void ApplyAppearance(string? appearance, Window? window = null)
    {
        var win = window ?? App.CurrentWindow;
        if (win?.Content is FrameworkElement root)
        {
            root.RequestedTheme = appearance switch
            {
                "light" => ElementTheme.Light,
                "dark" => ElementTheme.Dark,
                _ => ElementTheme.Default,
            };
        }
        UpdateWindowTitleBar(win);
        ThemeChanged?.Invoke();
    }

    public static void UpdateWindowTitleBar(Window? window = null)
    {
        var win = window ?? App.CurrentWindow;
        if (win is null) return;
        try
        {
            bool dark = IsDarkTheme(win.Content as FrameworkElement);
            var hWnd = WinRT.Interop.WindowNative.GetWindowHandle(win);
            int useDark = dark ? 1 : 0;
            _ = DwmSetWindowAttribute(hWnd, 20, ref useDark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE

            var windowId = Win32Interop.GetWindowIdFromWindow(hWnd);
            var appWindow = AppWindow.GetFromWindowId(windowId);
            if (appWindow?.TitleBar is { } tb && AppWindowTitleBar.IsCustomizationSupported())
            {
                var bg = Colors.Transparent;
                var fg = Get("TextPrimary", dark).Color;
                var hoverBg = Get("FillSecondaryHover", dark).Color;
                var pressedBg = Get("FillSecondaryPressed", dark).Color;
                var mutedFg = Get("TextTertiary", dark).Color;

                tb.BackgroundColor = bg;
                tb.ForegroundColor = fg;
                tb.InactiveBackgroundColor = bg;
                tb.InactiveForegroundColor = mutedFg;
                tb.ButtonBackgroundColor = bg;
                tb.ButtonForegroundColor = fg;
                tb.ButtonInactiveBackgroundColor = bg;
                tb.ButtonInactiveForegroundColor = mutedFg;
                tb.ButtonHoverBackgroundColor = hoverBg;
                tb.ButtonHoverForegroundColor = fg;
                tb.ButtonPressedBackgroundColor = pressedBg;
                tb.ButtonPressedForegroundColor = fg;
            }
        }
        catch { }
    }

    public static SolidColorBrush Get(FrameworkElement? element, string key) =>
        Get(key, IsDarkTheme(element));

    public static SolidColorBrush Get(string key, bool? isDark = null)
    {
        if (IsHighContrast)
        {
            var colors = HighContrastColors();
            return new SolidColorBrush(HighContrastColor(key, colors));
        }
        var dark = isDark ?? IsDarkTheme();
        if (Palette.TryGetValue(key, out var pair))
        {
            var hex = dark ? pair.Dark : pair.Light;
            return new SolidColorBrush(FromHex(hex));
        }
        return new SolidColorBrush(Colors.Transparent);
    }

    private static Color HighContrastColor(string key, in HighContrastPalette colors) => key switch
    {
        "SurfaceBase" or "SurfacePrimary" or "SurfaceCard" or "SurfaceElevated" or "SurfaceRaised"
            or "SurfaceCardHover" or "FillSecondary" or "FillSecondaryHover" or "FillSecondaryPressed"
            or "OverviewCanvas" or "SidebarSurface" or "OverviewTile"
            or "ActionSafeDisabled" or "ActionPrimaryDisabled" or "StatusSafeFill" or "StatusCheckFill"
            or "StatusManualFill" or "StatusDangerFill" or "StatusUnsureFill" or "GroupBadgeFill"
            or "LeftoverConfirmBadgeFill" or "OneDriveCardSelectedFill" => colors.Window,
        "BorderSubtle" or "CardBorderSoft" or "SectionRule" or "ThemeCardIdleBorder" or "Hairline" or "BorderStrong" or "OverviewRule" or "OverviewFree"
            or "FocusRingBrush" or "SettingsComboBorder" => colors.WindowText,
        "ActionPrimary" or "ActionPrimaryHover" or "ActionPrimaryPressed"
            or "ActionInk" or "ActionInkHover" or "ActionInkPressed"
            or "ActionSafe" or "ActionSafeHover" or "ActionSafePressed"
            or "ActionWarning" or "ActionWarningHover" or "ActionWarningPressed"
            or "ActionDestructive" or "ActionDestructiveHover" or "ActionDestructivePressed"
            or "AccentCelebrate" or "GlassNavigation" or "OneDriveCardSelectedBorder" => colors.Highlight,
        "OnActionPrimary" or "OnActionInk" or "OnActionSafe" or "OnActionWarning" or "GlassLabel" or "SidebarSelectedGlyph"
            or "CategoryTabSelectedInk" => colors.HighlightText,
        "OnActionSafeDisabled" or "OnActionPrimaryDisabled" or "ZeroCountInk" or "RowDivider" => colors.GrayText,
        _ => colors.WindowText,
    };

    public static Color FromHex(uint hex, byte alpha = 255) =>
        Color.FromArgb(
            alpha,
            (byte)((hex >> 16) & 0xFF),
            (byte)((hex >> 8) & 0xFF),
            (byte)(hex & 0xFF));
}
