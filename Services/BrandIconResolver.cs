namespace PurgeWin.Services;

/// Resolves brand icon file paths dynamically based on active Light/Dark theme.
/// In light mode, prefers dark monochrome variants located in Assets/BrandIcons/light/.
public static class BrandIconResolver
{
    public static string? Resolve(string? iconName) =>
        Candidates(iconName, AppContext.BaseDirectory).FirstOrDefault(File.Exists);

    // Discovery is lexical. Scanners open each candidate through their own lease guard.
    internal static IEnumerable<string> Candidates(string? iconName, string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(iconName)) yield break;
        bool light;
        try { light = !Theme.ThemeBrushes.IsDarkTheme(); }
        catch { light = false; }
        string folder = Path.Combine(baseDirectory, "Assets", "BrandIcons");
        if (light) yield return Path.Combine(folder, "light", $"{iconName}.png");
        yield return Path.Combine(folder, $"{iconName}.png");
    }
}
