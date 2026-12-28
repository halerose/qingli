#if SCAN_CORE_TEST
using PurgeWin.Services;
using System.Runtime.CompilerServices;

internal static partial class Program
{
    private static async Task Main()
    {
        await MediaTests();
        await SchedulerTests().WaitAsync(TimeSpan.FromSeconds(15));
        await CacheTests();
        TreeTests();
        Console.WriteLine($"4/4 suites passed ({IntPtr.Size * 8}-bit)");
    }

    private static void Check(bool value, [CallerArgumentExpression(nameof(value))] string? expression = null)
    {
        if (!value) throw new InvalidOperationException(expression);
    }

    private static async Task Expect<T>(Task task) where T : Exception
    {
        try { await task; }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }
}
#endif
