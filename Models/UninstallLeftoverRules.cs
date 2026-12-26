namespace PurgeWin.Models;

public readonly record struct LeftoverSplitCounts(int ExactMatch, int NeedsConfirmation)
{
    public int Total => ExactMatch + NeedsConfirmation;
}

public readonly record struct LeftoverPartition<T>(IReadOnlyList<T> ExactMatches, IReadOnlyList<T> NeedsConfirmation);

public static class UninstallLeftoverRules
{
    public const int PossibleLeftoverMinAgeDays = 30;
    public const long PossibleLeftoverMinBytes = 512L * 1024;

    public static LeftoverSplitCounts Count(IEnumerable<bool> isExactMatch)
    {
        int exact = 0;
        int needsConfirmation = 0;
        foreach (var value in isExactMatch)
        {
            if (value) exact++;
            else needsConfirmation++;
        }
        return new LeftoverSplitCounts(exact, needsConfirmation);
    }

    public static LeftoverPartition<T> Partition<T>(IEnumerable<T> leftovers, Func<T, bool> isExactMatch)
    {
        var exact = new List<T>();
        var needsConfirmation = new List<T>();
        foreach (var item in leftovers)
        {
            if (isExactMatch(item)) exact.Add(item);
            else needsConfirmation.Add(item);
        }
        return new LeftoverPartition<T>(exact, needsConfirmation);
    }
}
