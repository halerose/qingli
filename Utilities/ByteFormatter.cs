namespace PurgeWin.Utilities;

/// Purge for Windows: decimal storage units ("GB" in English, "Go" in French).
public static class ByteFormatter
{
    private static readonly string[] UnitsFr = ["octets", "Ko", "Mo", "Go", "To"];
    private static readonly string[] UnitsEn = ["B", "KB", "MB", "GB", "TB"];

    public static string Format(long bytes)
    {
        var (number, unit) = FormatParts(bytes);
        return $"{number} {unit}";
    }

    internal static (string Number, string Unit) FormatParts(long bytes)
    {
        var units = Loc.IsFrench ? UnitsFr : UnitsEn;
        if (bytes <= 0) return ("0", units[1]);
        var (unit, divisor) = SelectUnit(bytes);
        if (unit == 0) return (bytes.ToString(), units[0]);
        double value = (double)bytes / divisor;
        var format = value >= 100 || unit == 1 ? "0" : "0.0";
        return (value.ToString(format, Loc.FormattingCulture), units[unit]);
    }

    public static (string Used, string Free, string Total) FormatCapacity(long usedBytes, long freeBytes, long totalBytes)
    {
        if (usedBytes <= 0 || freeBytes <= 0 || totalBytes <= 0 || totalBytes - freeBytes != usedBytes)
            return (Format(usedBytes), Format(freeBytes), Format(totalBytes));

        var (unit, divisor) = SelectUnit(totalBytes);
        if (SelectUnit(usedBytes).Unit != unit || SelectUnit(freeBytes).Unit != unit)
            return (Format(usedBytes), Format(freeBytes), Format(totalBytes));

        // Use the total's display precision across the split so the displayed values add up.
        int decimals = unit <= 1 || totalBytes / divisor >= 100 ? 0 : 1;
        decimal total = Round(totalBytes);
        decimal used = Round(usedBytes);
        return (Display(used), Display(total - used), Display(total));

        decimal Round(long bytes) => Math.Round((decimal)bytes / divisor, decimals, MidpointRounding.AwayFromZero);
        string Display(decimal value)
        {
            var number = value.ToString(decimals == 0 ? "0" : "0.0", Loc.FormattingCulture);
            return $"{number} {(Loc.IsFrench ? UnitsFr : UnitsEn)[unit]}";
        }
    }

    public static string FormatRoundedUp(long bytes)
    {
        if (bytes <= 0) return Format(0);
        var (unit, divisor) = SelectUnit(bytes);
        var units = Loc.IsFrench ? UnitsFr : UnitsEn;
        long value = 1 + (bytes - 1) / divisor;
        return $"{value.ToString("0", Loc.FormattingCulture)} {units[unit]}";
    }

    private static (int Unit, long Divisor) SelectUnit(long bytes)
    {
        int unit = 0;
        long divisor = 1;
        while (unit < UnitsEn.Length - 1 && bytes / divisor >= 1000)
        {
            divisor *= 1000;
            unit++;
        }
        return (unit, divisor);
    }

    public static string Percent(long part, long total)
    {
        if (total <= 0) return Loc.IsFrench ? "0 %" : "0%";
        var pct = (double)part / total * 100;
        var number = pct.ToString("0.0", Loc.FormattingCulture);
        return Loc.IsFrench ? $"{number} %" : $"{number}%";
    }
}
