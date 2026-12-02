using System.Globalization;
using System.Text.Json;

namespace PurgeWin.Utilities;

/// Translates the interface independently of the operating system's language.
public static class Loc
{
    private static string _lang = DefaultLanguage;
    private static readonly Lazy<Dictionary<string, string>> Chinese = new(LoadChinese);

    public static event Action? LanguageChanged;

    public static string CurrentLanguage => _lang;
    public static bool IsFrench => _lang == "fr";
    public static bool IsChinese => _lang == "zh";
    public static string DefaultLanguage => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
    {
        "zh" => "zh",
        "en" => "en",
        _ => "fr"
    };
    public static CultureInfo FormattingCulture => CultureInfo.GetCultureInfo(_lang switch
    {
        "zh" => "zh-CN",
        "en" => "en-US",
        _ => "fr-FR"
    });

    public static void SetLanguage(string? code)
    {
        var normalized = code?.Split('-', 2)[0].ToLowerInvariant() switch
        {
            "zh" => "zh",
            "en" => "en",
            "fr" => "fr",
            _ => DefaultLanguage
        };

        if (_lang == normalized) return;
        _lang = normalized;
        LanguageChanged?.Invoke();
    }

    public static string T(string fr, string en) =>
        IsFrench ? fr : IsChinese && Chinese.Value.TryGetValue(en, out var translated) ? translated : en;

    public static string T(string fr, string en, string zh) => IsFrench ? fr : IsChinese ? zh : en;

    public static string Format(string fr, FormattableString en)
    {
        if (IsFrench) return fr;
        if (IsChinese && Chinese.Value.TryGetValue(en.Format, out var translated))
            return string.Format(FormattingCulture, translated, en.GetArguments());
        return en.ToString(CultureInfo.CurrentCulture);
    }

    private static Dictionary<string, string> LoadChinese()
    {
        using var stream = typeof(Loc).Assembly.GetManifestResourceStream("PurgeWin.Utilities.Strings.zh-Hans.json");
        if (stream is null) throw new InvalidOperationException("Missing Simplified Chinese resources.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidOperationException("Invalid Simplified Chinese resources.");
    }
}
