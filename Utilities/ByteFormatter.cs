namespace PurgeWin.Utilities;

/// Purge for Windows: decimal storage units ("GB" in English, "Go" in French).
public static class ByteFormatter
{
    private static readonly string[] UnitsFr = ["octets", "Ko", "Mo", "Go", "To"];
    private static readonly string[] UnitsEn = ["B", "KB", "MB", "GB", "TB"];

    public static string Format(long bytes)
    {
        var units = Loc.IsFrench ? UnitsFr : UnitsEn;
        if (bytes <= 0) return Loc.IsFrench ? "0 Ko" : "0 KB";
        double value = bytes;
        var unit = 0;
        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1000;
            unit++;
        }
        if (unit == 0) return $"{bytes} {units[0]}";
        var format = value >= 100 || unit == 1 ? "0" : "0.0";
        return $"{value.ToString(format, Loc.FormattingCulture)} {units[unit]}";
    }

    public static string Percent(long part, long total)
    {
        if (total <= 0) return Loc.IsFrench ? "0 %" : "0%";
        var pct = (double)part / total * 100;
        var number = pct.ToString("0.0", Loc.FormattingCulture);
        return Loc.IsFrench ? $"{number} %" : $"{number}%";
    }
}
