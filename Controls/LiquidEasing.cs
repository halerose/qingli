namespace PurgeWin.Controls;

internal static class LiquidEasing
{
    internal static double Smooth(double progress)
    {
        progress = Math.Clamp(progress, 0, 1);
        return progress * progress * (3 - 2 * progress);
    }
}
