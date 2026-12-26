using System.Text.RegularExpressions;
using PurgeWin.Models;
using PurgeWin.Utilities;

internal static class OptimizationAndUninstallTests
{
    public static void Run(Action<string, bool> check)
    {
        static UninstallPlanApp PlanApp(
            string key,
            string? installLocation,
            bool willUninstall,
            params (string Path, bool ExactMatch, long Bytes)[] leftovers) =>
            new(key, installLocation, willUninstall,
                leftovers.Select(l => new UninstallLeftoverCandidate(l.Path, l.ExactMatch, l.Bytes)).ToList());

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

        const string installRoot = @"C:\Program Files\Vendor App";
        const string confirmationFolder = @"C:\Users\Test\AppData\Local\Vendor\Data";
        var samePathOverlap = PlanApp("same-overlap", confirmationFolder, true,
            (confirmationFolder, false, 4_000_000));
        var childInstallOverlap = PlanApp("child-overlap", confirmationFolder + @"\bin", true,
            (confirmationFolder, false, 4_000_000));
        var parentInstallOverlap = PlanApp("parent-overlap", @"C:\Users\Test\AppData\Local\Vendor", true,
            (confirmationFolder, false, 4_000_000));
        check("InstallLocation overlapping a needs-confirmation folder is strictly excluded from automatic cleanup",
            new[] { samePathOverlap, childInstallOverlap, parentInstallOverlap }.All(app =>
            {
                var plan = UninstallLeftoverRules.PlanCleanup([app], []).Apps[0];
                return plan.CleanableInstallLocation is null && plan.CleanableExactLeftovers.Count == 0;
            }));
        var cleanInstallApp = PlanApp("clean-install", installRoot, true,
            (@"C:\Users\Test\AppData\Local\VendorApp", true, 4096));
        var cleanInstallPlan = UninstallLeftoverRules.PlanCleanup([cleanInstallApp], []).Apps[0];
        check("Non-overlapping InstallLocation and exact-match leftovers remain cleanable",
            cleanInstallPlan.CleanableInstallLocation == installRoot
            && cleanInstallPlan.CleanableExactLeftovers.Count == 1);

        var overlappingExact = PlanApp("overlap-exact", installRoot, true,
            (@"C:\Users\Test\AppData\Local\Vendor\Data\Cache", true, 2048),
            (@"C:\Users\Test\AppData\Local\Vendor\Data", false, 1024));
        var overlappingExactPlan = UninstallLeftoverRules.PlanCleanup([overlappingExact], []).Apps[0];
        check("Exact-match leftovers overlapping a needs-confirmation folder move to manual review",
            overlappingExactPlan.CleanableExactLeftovers.Count == 0
            && overlappingExactPlan.ManualLeftovers.Any(l => l.IsExactMatch
                && l.Path == @"C:\Users\Test\AppData\Local\Vendor\Data\Cache"));

        const string sharedData = @"C:\Users\Test\AppData\Roaming\SharedData";
        var sharedApp = PlanApp("shared", installRoot, true, (sharedData, true, 4096));
        var otherInstalled = PlanApp("other", installRoot, false, (sharedData + @"\child", false, 1024));
        var sharedPlan = UninstallLeftoverRules.PlanCleanup([sharedApp], [otherInstalled]).Apps[0];
        check("Folders shared with another installed app are excluded for both leftovers and InstallLocation",
            sharedPlan.CleanableExactLeftovers.Count == 0
            && sharedPlan.CleanableInstallLocation is null
            && sharedPlan.ManualLeftovers.Any(l => l.IsExactMatch && l.Path == sharedData));

        var stillInUseApp = PlanApp("still-in-use", installRoot, false,
            (installRoot + @"\data", true, 2048),
            (@"C:\Users\Test\AppData\Local\StillInUse", false, 1024));
        var stillInUsePlan = UninstallLeftoverRules.PlanCleanup([stillInUseApp], []).Apps[0];
        check("A non-uninstallable app's own directory is excluded from automatic cleanup",
            stillInUsePlan.CleanableExactLeftovers.Count == 0
            && stillInUsePlan.CleanableInstallLocation is null
            && stillInUsePlan.ManualLeftovers.Any(l => l.IsExactMatch && l.Path == installRoot + @"\data"));

        var noTargetsDialog = UninstallLeftoverRules.PlanDialog([stillInUseApp], [], cleanLeftovers: true);
        check("Primary action is disabled with an objective reason when a non-uninstallable app has no cleanable target",
            !noTargetsDialog.PrimaryButtonEnabled
            && noTargetsDialog.DisabledReason == UninstallDialogDisabledReason.NoCleanableTargets
            && !noTargetsDialog.Cleanup.HasCleanableTargets);

        var sharedNonUninstallable = PlanApp("shared-non-uninstallable", null, false, (sharedData, true, 4096));
        var sharedDialog = UninstallLeftoverRules.PlanDialog(
            [sharedNonUninstallable],
            [PlanApp("other", installRoot, false, (sharedData + @"\child", false, 1024))],
            cleanLeftovers: true);
        check("Shared-only folders cannot enable the primary action for a non-uninstallable app",
            !sharedDialog.PrimaryButtonEnabled
            && sharedDialog.DisabledReason == UninstallDialogDisabledReason.NoCleanableTargets);

        var cleanableApp = PlanApp("cleanable", null, false,
            (@"C:\Users\Test\AppData\Local\Cleanable", true, 4096));
        var cleanupCheckedDialog = UninstallLeftoverRules.PlanDialog([cleanableApp], [], cleanLeftovers: true);
        var cleanupUncheckedDialog = UninstallLeftoverRules.PlanDialog([cleanableApp], [], cleanLeftovers: false);
        check("Checking the cleanup option enables cleanup-only execution for eligible exact leftovers",
            cleanupCheckedDialog.PrimaryButtonEnabled
            && cleanupCheckedDialog.DisabledReason == UninstallDialogDisabledReason.None
            && cleanupCheckedDialog.ExactMatchesAutoCleaned
            && cleanupCheckedDialog.Cleanup.CleanableExactLeftoverCount == 1);
        check("Unchecking the cleanup option disables cleanup-only execution with an objective reason",
            !cleanupUncheckedDialog.PrimaryButtonEnabled
            && cleanupUncheckedDialog.DisabledReason == UninstallDialogDisabledReason.CleanupUnchecked
            && !cleanupUncheckedDialog.ExactMatchesAutoCleaned);
        var uninstallableApp = PlanApp("uninstallable", installRoot, true);
        check("Uninstalling stays enabled when the cleanup option is unchecked",
            UninstallLeftoverRules.PlanDialog([uninstallableApp], [], cleanLeftovers: false).PrimaryButtonEnabled);

        string originalLanguage = Loc.CurrentLanguage;
        try
        {
            Loc.SetLanguage("en");
            string autoHeading = UninstallLeftoverRules.ExactGroupHeading(cleanLeftovers: true, 2, 4096);
            string uncheckedHeading = UninstallLeftoverRules.ExactGroupHeading(cleanLeftovers: false, 2, 4096);
            check("Exact-match group heading switches to unchecked wording when cleanup is turned off",
                autoHeading.Contains("will be cleaned automatically", StringComparison.Ordinal)
                && uncheckedHeading.Contains("will not be cleaned automatically", StringComparison.Ordinal)
                && uncheckedHeading.Contains("unchecked", StringComparison.Ordinal)
                && autoHeading != uncheckedHeading);
            check("Disabled primary-action reasons explain the objective cause",
                UninstallLeftoverRules.DisabledReasonText(UninstallDialogDisabledReason.CleanupUnchecked)
                    .Contains("unchecked", StringComparison.Ordinal)
                && UninstallLeftoverRules.DisabledReasonText(UninstallDialogDisabledReason.NoCleanableTargets)
                    .Contains("shared with another installed app", StringComparison.Ordinal));
            Loc.SetLanguage("zh");
            check("Unchecked exact-match heading is localized in Chinese",
                UninstallLeftoverRules.ExactGroupHeading(cleanLeftovers: false, 1, 1024)
                    .Contains("已取消勾选", StringComparison.Ordinal));
        }
        finally
        {
            Loc.SetLanguage(originalLanguage);
        }

        string root = FindRepositoryRoot();
        string models = File.ReadAllText(Path.Combine(root, "Models", "UninstallModels.cs"));
        string viewCode = File.ReadAllText(Path.Combine(root, "Views", "UninstallerView.xaml.cs"));
        string purpleLiteral = @"(?:124\s*,\s*58\s*,\s*237|140\s*,\s*95\s*,\s*245|#(?:7C3AED|8C5FF5))";
        check("UninstallModels contains no hardcoded purple selection colors",
            !Regex.IsMatch(models, purpleLiteral, RegexOptions.IgnoreCase)
            && !models.Contains("FromArgb", StringComparison.Ordinal));
        check("UninstallerView contains no hardcoded purple hover or selection colors",
            !Regex.IsMatch(viewCode, purpleLiteral, RegexOptions.IgnoreCase));
        check("Possible-leftover copy names the top-level folder timestamp and newer internal files",
            models.Contains("Top-level folder unchanged for 30+ days (internal files may be newer)", StringComparison.Ordinal)
            && models.Contains("check recent modification time and contents before deleting", StringComparison.Ordinal)
            && viewCode.Contains("the top-level folder has been unchanged for over 30 days", StringComparison.Ordinal)
            && viewCode.Contains("internal files may still have newer modifications", StringComparison.Ordinal));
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
