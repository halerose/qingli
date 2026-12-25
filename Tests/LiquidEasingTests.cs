using PurgeWin.Controls;

internal static class LiquidEasingTests
{
    public static void Run(Action<string, bool> check)
    {
        check("Liquid motion clamps progress at both endpoints",
            LiquidEasing.Smooth(-1) == 0 && LiquidEasing.Smooth(0) == 0
            && LiquidEasing.Smooth(1) == 1 && LiquidEasing.Smooth(2) == 1);
        var samples = Enumerable.Range(0, 101).Select(i => LiquidEasing.Smooth(i / 100d)).ToArray();
        check("Liquid motion advances smoothly without reversing or overshooting",
            samples.Zip(samples.Skip(1), (a, b) => a <= b).All(result => result)
            && samples.All(value => value is >= 0 and <= 1)
            && Math.Abs(samples[50] - 0.5) < 1e-12);
    }
}
