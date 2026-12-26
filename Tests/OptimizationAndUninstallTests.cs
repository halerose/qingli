using System.Text.RegularExpressions;
using PurgeWin.Models;

internal static class OptimizationAndUninstallTests
{
    public static void Run(Action<string, bool> check)
    {
        var sourceKinds = Enum.GetValues<StartupSourceKind>();
        var mappedGroups = sourceKinds
            .GroupBy(StartupSourceGrouping.GroupFor)
            .ToDictionary(group => group.Key, group => group.ToHashSet());
        var expectedCurrent = new HashSet<StartupSourceKind>
        {
            StartupSourceKind.CurrentUserRun,
            StartupSourceKind.UserStartupFolder,
        };
        var expectedSystem = new HashSet<StartupSourceKind>
        {
            StartupSourceKind.LocalMachineRun,
            StartupSourceKind.LocalMachineRun32,
            StartupSourceKind.CommonStartupFolder,
        };
        var expectedPackaged = new HashSet<StartupSourceKind>
        {
            StartupSourceKind.PackagedTask,
        };

        check("All six startup source kinds map to the three source groups without omissions",
            sourceKinds.Length == 6
            && StartupSourceGrouping.OrderedGroups.Count == 3
            && StartupSourceGrouping.OrderedGroups.Distinct().Count() == 3
            && mappedGroups.Count == 3
            && mappedGroups.TryGetValue(StartupSourceGroup.CurrentUser, out var current) && current.SetEquals(expectedCurrent)
            && mappedGroups.TryGetValue(StartupSourceGroup.SystemAllUsers, out var system) && system.SetEquals(expectedSystem)
            && mappedGroups.TryGetValue(StartupSourceGroup.PackagedApps, out var packaged) && packaged.SetEquals(expectedPackaged)
            && mappedGroups.Values.SelectMany(group => group).ToHashSet().SetEquals(sourceKinds));
        check("Only the system startup group carries the administrator note",
            StartupSourceGrouping.RequiresAdminNote(StartupSourceGroup.SystemAllUsers)
            && !StartupSourceGrouping.RequiresAdminNote(StartupSourceGroup.CurrentUser)
            && !StartupSourceGrouping.RequiresAdminNote(StartupSourceGroup.PackagedApps));

        var split = UninstallLeftoverRules.Count(new[] { true, false, true, true, false, false });
        check("Installed app leftover exact and needs-confirmation counts are accurate",
            split.ExactMatch == 3 && split.NeedsConfirmation == 3 && split.Total == 6);
        var emptySplit = UninstallLeftoverRules.Count(Array.Empty<bool>());
        check("Installed app with no leftovers reports zero split counts",
            emptySplit.ExactMatch == 0 && emptySplit.NeedsConfirmation == 0 && emptySplit.Total == 0);
        var partition = UninstallLeftoverRules.Partition(
            new[] { ("exact-a", true), ("confirm-b", false), ("exact-c", true), ("confirm-d", false) },
            item => item.Item2);
        check("Installed app leftovers partition by exact-match flag without changing order",
            partition.ExactMatches.Select(item => item.Item1).SequenceEqual(new[] { "exact-a", "exact-c" })
            && partition.NeedsConfirmation.Select(item => item.Item1).SequenceEqual(new[] { "confirm-b", "confirm-d" }));
        check("Possible leftover criteria stay at 30 days and 512 KB",
            UninstallLeftoverRules.PossibleLeftoverMinAgeDays == 30
            && UninstallLeftoverRules.PossibleLeftoverMinBytes == 512L * 1024);

        string root = FindRepositoryRoot();
        string models = File.ReadAllText(Path.Combine(root, "Models", "UninstallModels.cs"));
        string viewCode = File.ReadAllText(Path.Combine(root, "Views", "UninstallerView.xaml.cs"));
        string purpleLiteral = @"(?:124\s*,\s*58\s*,\s*237|140\s*,\s*95\s*,\s*245|#(?:7C3AED|8C5FF5))";
        check("UninstallModels contains no hardcoded purple selection colors",
            !Regex.IsMatch(models, purpleLiteral, RegexOptions.IgnoreCase)
            && !models.Contains("FromArgb", StringComparison.Ordinal));
        check("UninstallerView contains no hardcoded purple hover or selection colors",
            !Regex.IsMatch(viewCode, purpleLiteral, RegexOptions.IgnoreCase));
    }

    private static string FindRepositoryRoot()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "PurgeWin.csproj"))
                    && File.Exists(Path.Combine(directory.FullName, "Models", "UninstallModels.cs")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }

        throw new DirectoryNotFoundException("Could not locate the repository root for optimization and uninstall checks.");
    }
}
