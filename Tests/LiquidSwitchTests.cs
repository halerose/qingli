using System.Xml.Linq;

internal static class LiquidSwitchTests
{
    internal static void Run(Action<string, bool> check)
    {
        string root = Directory.GetCurrentDirectory();
        while (!File.Exists(Path.Combine(root, "PurgeWin.csproj")))
            root = Directory.GetParent(root)?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var colors = XDocument.Load(Path.Combine(root, "Theme", "Colors.xaml"));
        var themes = colors.Descendants().Where(e => e.Name.LocalName == "ResourceDictionary"
            && e.Attribute(x + "Key") is not null).ToDictionary(e => e.Attribute(x + "Key")!.Value);
        string Color(string theme, string key) => themes[theme].Elements()
            .Single(e => (string?)e.Attribute(x + "Key") == key).Attribute("Color")!.Value;
        static double Contrast(string first, string second)
        {
            static double Lum(string hex)
            {
                static double Channel(string value)
                {
                    double c = Convert.ToInt32(value, 16) / 255d;
                    return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
                }
                return .2126 * Channel(hex.Substring(1, 2)) + .7152 * Channel(hex.Substring(3, 2))
                    + .0722 * Channel(hex.Substring(5, 2));
            }
            var a = Lum(first); var b = Lum(second);
            return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
        }
        foreach (string theme in new[] { "Light", "Dark" })
            foreach (string state in new[] { "On", "Off" })
            {
                string track = Color(theme, "GlassSwitch" + state);
                string border = Color(theme, "GlassSwitchBorder" + state);
                string knob = Color(theme, "GlassSwitchKnob" + state);
                check($"{theme} {state} liquid switch contrasts with its knob and surface",
                    Contrast(track, knob) >= 3 && Contrast(border, Color(theme, "SurfaceBase")) >= 3
                    && Contrast(border, Color(theme, "SurfaceCard")) >= 3);
            }
        check("Light on track uses the softer slate palette with a deeper hover tone",
            Color("Light", "GlassSwitchOn") == "#334155"
            && Color("Light", "GlassSwitchOnHover") == "#1E293B"
            && Color("Light", "GlassSwitchBorderOn") == "#334155");
        check("High contrast switch uses paired Windows window and highlight colors",
            Color("HighContrast", "GlassSwitchOff") == "{ThemeResource SystemColorWindowColor}"
            && Color("HighContrast", "GlassSwitchKnobOff") == "{ThemeResource SystemColorWindowTextColor}"
            && Color("HighContrast", "GlassSwitchBorderOff") == "{ThemeResource SystemColorWindowTextColor}"
            && Color("HighContrast", "GlassSwitchOn") == "{ThemeResource SystemColorHighlightColor}"
            && Color("HighContrast", "GlassSwitchOnHover") == "{ThemeResource SystemColorHighlightColor}"
            && Color("HighContrast", "GlassSwitchKnobOn") == "{ThemeResource SystemColorHighlightTextColor}"
            && Color("HighContrast", "GlassSwitchBorderOn") == "{ThemeResource SystemColorWindowTextColor}");
        var styles = XDocument.Load(Path.Combine(root, "Theme", "Styles.xaml"));
        var on = styles.Descendants().Single(e => e.Name.LocalName == "VisualState" && (string?)e.Attribute(x + "Name") == "On");
        var onSetters = on.Descendants().Where(e => e.Name.LocalName == "Setter")
            .ToDictionary(e => (string)e.Attribute("Target")!, e => (string)e.Attribute("Value")!);
        check("Toggle on state reveals the slate track and switches the knob",
            onSetters.GetValueOrDefault("SwitchOnTrack.Visibility") == "Visible"
            && onSetters.GetValueOrDefault("Knob.Background") == "{ThemeResource GlassSwitchKnobOn}");
        var pointerOver = styles.Descendants().Single(e => e.Name.LocalName == "VisualState"
            && (string?)e.Attribute(x + "Name") == "PointerOver"
            && e.Descendants().Any(d => d.Name.LocalName == "Setter" && (string?)d.Attribute("Target") == "SwitchOnTrack.Fill"));
        var hoverSetters = pointerOver.Descendants().Where(e => e.Name.LocalName == "Setter")
            .ToDictionary(e => (string)e.Attribute("Target")!, e => (string)e.Attribute("Value")!);
        check("Toggle hover deepens the visible on track",
            hoverSetters.GetValueOrDefault("SwitchOnTrack.Fill") == "{ThemeResource GlassSwitchOnHover}"
            && hoverSetters.GetValueOrDefault("SwitchOnTrack.Stroke") == "{ThemeResource GlassSwitchOnHover}");
    }
}
