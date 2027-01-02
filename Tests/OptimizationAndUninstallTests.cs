using Microsoft.Win32;
using PurgeWin.Services;
using System.Text.RegularExpressions;
using PurgeWin.Models;
using PurgeWin.Utilities;

internal static class OptimizationAndUninstallTests
{
    public static void Run(Action<string, bool> check)
    {
        static string Flags(string exe, string? quiet = null) =>
            UninstallCommand.CreateUnattendedStartInfo(exe, quiet, isMsi: true).Arguments;
        check("Interactive commands ignore quiet registrations",
            UninstallCommand.CreateUnattendedStartInfo("Uninstall.exe /ask", "quiet.exe /q", false).Arguments == "/ask");
        check("Valid quiet commands remain unchanged and invalid registrations fall back before launch",
            Flags("Uninstall.exe", "unins01.exe /custom") == "/custom" &&
            new[] { "", " ", "\"bad.exe", "\"\" /x", "not a command", "bad.exe \"oops" }
                .All(q => Flags("Uninstall.exe", q) == "/S"));
        check("Inno uses only numbered names and independent flags",
            Flags("UNINS123.EXE /SILENT /NORESTART /SUPPRESSMSGBOXES") == "/SILENT /NORESTART /SUPPRESSMSGBOXES" &&
            Flags("unins.exe") == "" && Flags("unins2x.exe") == "" && Flags("wrapper.exe /I{abc}") == "/I{abc}");
        check("NSIS matches only independent uppercase /S",
            Flags("Uninstall.exe /SILENT") == "/SILENT /S" && Flags("uninst32.exe /S") == "/S" &&
            Flags("uninst.exe /s") == "/s /S" && Flags("Uninstall.exe \"path /S here\"") == "\"path /S here\" /S");
        check("NSIS requires a raw switch before the final unquoted directory",
            Flags("\"C:\\App\\Uninstall.exe\"/S") == "/S" &&
            Flags(@"Uninstall.exe _?=C:\App") == @"/S _?=C:\App" &&
            Flags(@"Uninstall.exe /NCRC _?=C:\Program Files\App") == @"/NCRC /S _?=C:\Program Files\App" &&
            Flags(@"Uninstall.exe /S _?=C:\App") == @"/S _?=C:\App" &&
            Flags("Uninstall.exe \"/S\"") == "\"/S\" /S" &&
            Flags("Uninstall.exe \"/S\" _?=C:\\App") == "\"/S\" /S _?=C:\\App");
        check("NSIS trailing backslash leaves the next raw argument independent",
            Flags(@"Uninstall.exe /CUSTOM=C:\Temp\ _?=C:\App") == @"/CUSTOM=C:\Temp\ /S _?=C:\App" &&
            Flags(@"Uninstall.exe /CUSTOM=C:\Temp\ /S _?=C:\App") == @"/CUSTOM=C:\Temp\ /S _?=C:\App" &&
            Flags(@"Uninstall.exe /CUSTOM=C:\Temp\ ""/S"" _?=C:\App") == @"/CUSTOM=C:\Temp\ ""/S"" /S _?=C:\App");
        check("Quiet executable paths retain directory names containing COM suffixes",
            new[] { @"C:\Vendor.com Suite\quiet.exe", @"C:\Program Files\Vendor.COM Tools\Bin\quiet.exe",
                @"C:\Vendor.com Suite\quiet.com", @"C:\Vendor.com Suite\More.com Tools\quiet.exe" }
            .All(path =>
            {
                var command = UninstallCommand.CreateUnattendedStartInfo("fallback.exe", path + " /S");
                return command.FileName == path && command.Arguments == "/S";
            }));
        var quietCom = UninstallCommand.CreateUnattendedStartInfo("fallback.exe", @"C:\Tools\quiet.com /S");
        check("Quiet COM programs take priority without rewriting",
            quietCom.FileName == @"C:\Tools\quiet.com" && quietCom.Arguments == "/S" &&
            Flags("fallback.exe", @"C:\Program Files\quiet.com /remove app.exe") == "/remove app.exe");
        const string com = @"C:\Tools\quiet.com";
        const string relative = @"data\helper.exe";
        const string ambiguous = com + " " + relative;
        const string suite = @"C:\Vendor.com - Suite\quiet.exe";
        check("Existing unquoted programs win in left-to-right order, even when both paths exist",
            UninstallCommand.CreateStartInfo(ambiguous, path => path == com || path == ambiguous)
                is { FileName: com, Arguments: relative } &&
            UninstallCommand.CreateStartInfo(ambiguous, path => path == ambiguous)
                is { FileName: ambiguous, Arguments: "" } &&
            UninstallCommand.CreateStartInfo(suite + " /S", path => path == suite)
                is { FileName: suite, Arguments: "/S" } &&
            UninstallCommand.CreateStartInfo(@"C:\Program Files\quiet.com /S", path => path == @"C:\Program.exe")
                is { FileName: @"C:\Program.exe", Arguments: @"Files\quiet.com /S" });
        check("Offline parsing prefers spaced COM directories and stops at switches",
            UninstallCommand.CreateStartInfo(ambiguous, _ => false) is { FileName: ambiguous, Arguments: "" } &&
            UninstallCommand.CreateStartInfo(suite + " /S", _ => false) is { FileName: suite, Arguments: "/S" } &&
            UninstallCommand.CreateStartInfo(com + " /S", _ => false) is { FileName: com, Arguments: "/S" } &&
            UninstallCommand.CreateStartInfo(@"C:\Program Files\quiet.com /remove app.exe", _ => false)
                is { FileName: @"C:\Program Files\quiet.com", Arguments: "/remove app.exe" });
        var probeDir = Directory.CreateTempSubdirectory("Purge-Uninstall-");
        try
        {
            string shortFile = Path.Combine(probeDir.FullName, "quiet.com");
            string longFile = shortFile + " " + relative;
            Directory.CreateDirectory(Path.GetDirectoryName(longFile)!);
            File.WriteAllText(longFile, "");
            var before = UninstallCommand.CreateUnattendedStartInfo("fallback.exe", longFile);
            var beforeDefault = UninstallCommand.CreateStartInfo(longFile, null);
            File.WriteAllText(shortFile, "");
            var after = UninstallCommand.CreateUnattendedStartInfo("fallback.exe", longFile);
            var afterDefault = UninstallCommand.CreateStartInfo(longFile, null);
            check("Disk presence distinguishes a COM program argument from a spaced directory",
                before.FileName == longFile && before.Arguments == "" &&
                beforeDefault.FileName == longFile && beforeDefault.Arguments == "" &&
                after.FileName == shortFile && after.Arguments == relative &&
                afterDefault.FileName == shortFile && afterDefault.Arguments == relative);
        }
        finally { probeDir.Delete(recursive: true); }
        var suiteDir = Directory.CreateTempSubdirectory("Purge-Uninstall-Suite-");
        try
        {
            string vendorCom = Path.Combine(suiteDir.FullName, "Vendor.com");
            string suiteFile = Path.Combine(suiteDir.FullName, "Vendor.com - Suite", "quiet.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(suiteFile)!);
            File.WriteAllText(suiteFile, "");
            var directoryOnly = UninstallCommand.CreateUnattendedStartInfo("fallback.exe", suiteFile + " /S");
            File.WriteAllText(vendorCom, "");
            var both = UninstallCommand.CreateUnattendedStartInfo("fallback.exe", suiteFile + " /S");
            check("Real disk presence selects the spaced-directory program unless an earlier COM file exists",
                directoryOnly.FileName == suiteFile && directoryOnly.Arguments == "/S" &&
                both.FileName == vendorCom && both.Arguments == @"- Suite\quiet.exe /S");
        }
        finally { suiteDir.Delete(recursive: true); }

        check("Invalid quiet directory segments fall back to the normal NSIS command",
            new[] { @"C:\bad?\quiet.exe", @"C:\bad*\quiet.exe", @"C:\bad<\quiet.exe", @"C:\bad>\quiet.exe",
                @"C:\bad|\quiet.exe", @"C:\bad:\quiet.exe", @"C:\bad""\quiet.exe", @"C:\bad\\quiet.exe",
                @"C:\   \quiet.exe", @"\\server\share\bad?\quiet.exe", @"\\server\\quiet.exe", @"C:\bad?.exe",
                "C:\\bad" + (char)1 + @"\quiet.exe", "C:\\bad" + (char)0x7f + @"\quiet.exe" }
            .All(path => UninstallCommand.CreateUnattendedStartInfo("Uninstall.exe", path + " /S")
                is { FileName: "Uninstall.exe", Arguments: "/S" }) &&
            Flags("Uninstall.exe", @"""\\server\share\valid folder\quiet.exe"" /custom") == "/custom" &&
            Flags("unins01.exe", @"C:\bad?\quiet.exe /S") == "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART" &&
            Flags("msiexec /I{ABC}", @"C:\bad?\quiet.exe /S") == "/X{ABC} /passive /norestart");
        var onlyQuiet = UninstallCommand.CreateUnattendedStartInfo("  ", @"C:\Tools\uninst.exe /custom", false);
        check("Interactive mode can use the only valid registration unchanged",
            onlyQuiet.FileName == @"C:\Tools\uninst.exe" && onlyQuiet.Arguments == "/custom");
        check("MSI switches are not duplicated", Flags("msiexec /I{abc} /passive /norestart") == "/X{abc} /passive /norestart");
        check("Only MSI receives installer exit meanings",
            UninstallCommand.ClassifyExit(UninstallKind.Msi, 1602) == UninstallExit.Cancelled &&
            UninstallCommand.ClassifyExit(UninstallKind.Msi, 1618) == UninstallExit.Busy &&
            new[] { 1641, 3010 }.All(c => UninstallCommand.ClassifyExit(UninstallKind.Msi, c) == UninstallExit.RebootPendingVerification) &&
            new[] { 1602, 1618, 1641, 3010 }.All(c => UninstallCommand.ClassifyExit(UninstallKind.Unknown, c) == UninstallExit.Failed) &&
            UninstallCommand.ClassifyExit(UninstallKind.Unknown, 0) == UninstallExit.VerifyRegistration &&
            UninstallCommand.ClassifyExit(UninstallKind.Msi, null) == UninstallExit.Unknown);
        static UninstallPlanApp PlanApp(
            string key,
            string? installLocation,
            bool willUninstall,
            params (string Path, bool ExactMatch, long Bytes)[] leftovers) =>
            new(key, installLocation, willUninstall,
                leftovers.Select(l => new UninstallLeftoverCandidate(l.Path, l.ExactMatch, l.Bytes)).ToList());

        var temporaryName = "PurgeUninstallTest-" + Guid.NewGuid().ToString("N");
        var temporaryPath = UninstallScanner.UninstallRoot + "\\" + temporaryName;
        var temporaryKey = UninstallLeftoverRules.RegistryAppKey("CurrentUser", "Default", temporaryName);
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(temporaryPath);
            bool missingDisplay = UninstallScanner.RegistrySubKeyExists(temporaryKey);
            key.SetValue("DisplayName", "");
            check("A real HKCU subkey with missing or blank DisplayName still blocks cleanup",
                missingDisplay && !UninstallLeftoverRules.IsUninstallConfirmed(UninstallScanner.RegistrySubKeyExists(temporaryKey)));
            key.SetValue("DisplayName", "Acme Office");
            key.SetValue("InstallLocation", @"D:\Apps\Acme Office");
            var index = UninstallScanner.ReadProtectionIndex();
            var acme = PlanApp("acme", null, true, (@"C:\Users\Test\AppData\Local\Acme", true, 1024))
                with { DisplayName = "Acme" };
            var owner = index?.SingleOrDefault(app => app.Key == temporaryKey);
            check("Unfiltered registry index protects short shared AppData names across drives",
                owner?.InstallLocation == @"D:\Apps\Acme Office"
                && !UninstallLeftoverRules.PlanCleanup([acme], [owner]).HasCleanableTargets);
        }
        finally { Registry.CurrentUser.DeleteSubKey(temporaryPath, throwOnMissingSubKey: false); }
        check("Only removal of the exact HKCU key confirms the uninstall",
            !UninstallScanner.RegistrySubKeyExists(temporaryKey) && UninstallScanner.RegistrySubKeyExists("invalid"));

        var opera = PlanApp("opera", null, true) with { DisplayName = "Opera" };
        var gx = PlanApp("gx", @"D:\Opera GX", false) with { DisplayName = "Opera GX" };
        var exclusive = new UninstallCacheCandidate("opera", "Opera", [@"C:\Data\Opera\Cache"], 500);
        var shared = exclusive with { Title = "Opera & Opera GX", Paths = [@"C:\Data\Opera\Cache", @"C:\Data\Opera GX\Cache"] };
        check("Explicit manual-only cache veto also protects its parent directory",
            !UninstallLeftoverRules.PlanCleanup([opera with { InstallLocation = @"C:\Data\Opera" }], [],
                [exclusive with { ManualOnly = true }]).HasCleanableTargets);
        check("A substring, shared title or other installed edition cannot authorize Opera cache cleanup",
            UninstallLeftoverRules.PlanCleanup([opera], [], [exclusive]).CleanableCacheCount == 1
            && !UninstallLeftoverRules.PlanCleanup([opera], [gx], [shared]).HasCleanableTargets
            && !UninstallLeftoverRules.PlanCleanup([opera], [], [shared with { Paths = exclusive.Paths }]).HasCleanableTargets
            && !UninstallLeftoverRules.PlanCleanup([opera], [gx], [exclusive]).HasCleanableTargets
            && !UninstallLeftoverRules.PlanCleanup([opera], [], [shared with { Title = "Opera" }]).HasCleanableTargets);

        var scratch = Directory.CreateTempSubdirectory("PurgeFrozen-");
        try
        {
            var cacheRoot = scratch.CreateSubdirectory("Opera").CreateSubdirectory("Cache");
            var reviewedChild = cacheRoot.CreateSubdirectory("reviewed").FullName;
            var lateInstall = Path.Combine(scratch.FullName, "install");
            var paths = new List<string> { cacheRoot.FullName };
            var targets = new List<string> { reviewedChild };
            var liveCaches = new List<UninstallCacheCandidate> { exclusive with { Paths = paths, CleanupTargets = targets } };
            var reviewed = UninstallLeftoverRules.PlanCleanup([opera with { InstallLocation = lateInstall }], [],
                liveCaches, Directory.Exists, Directory.Exists).Freeze();
            Directory.CreateDirectory(lateInstall);
            paths.Add(scratch.CreateSubdirectory("other").FullName);
            targets.Add(cacheRoot.CreateSubdirectory("late").FullName);
            liveCaches.Add(exclusive with { Key = "late" });
            var removed = new HashSet<string> { opera.Key };
            var execution = UninstallLeftoverRules.Revalidate(reviewed, removed, [], Directory.Exists);
            check("Frozen execution keeps only reviewed children even after cache and directory additions",
                execution.CleanablePaths.Count == 0 && execution.CleanableCacheCount == 1
                && execution.CleanableCaches.Single().Targets.SequenceEqual([reviewedChild])
                && execution.CleanableCaches.Single().Paths.SequenceEqual([cacheRoot.FullName]));
            var catalogEntry = new CatalogEntry { Key = exclusive.Key, Mode = "contents", Paths = [cacheRoot.FullName] };
            check("Executor supplies only the reviewed child to the mover, even with a new sibling in the catalog root",
                execution.CacheExecutionTargets([catalogEntry]).Select(t => t.Path).SequenceEqual([reviewedChild]));
            catalogEntry.ManualOnly = true;
            check("A manual-only policy change vetoes the frozen cache at execution",
                !execution.CacheExecutionTargets([catalogEntry]).Any());
            check("A new owner, failed uninstall or incomplete registry index can only veto reviewed targets",
                !UninstallLeftoverRules.Revalidate(reviewed, removed, [gx], Directory.Exists).HasCleanableTargets
                && !UninstallLeftoverRules.Revalidate(reviewed, new HashSet<string>(), [], Directory.Exists).HasCleanableTargets
                && !UninstallLeftoverRules.Revalidate(reviewed, removed, null, Directory.Exists).HasCleanableTargets);
            Directory.Move(reviewedChild, Path.Combine(scratch.FullName, "original"));
            Directory.CreateDirectory(reviewedChild);
            check("A replacement directory at the same path is not the reviewed target",
                !UninstallLeftoverRules.Revalidate(reviewed, removed, [], Directory.Exists).HasCleanableTargets);
            Directory.Delete(reviewedChild);
            check("Missing targets are never replaced with new siblings",
                !UninstallLeftoverRules.Revalidate(reviewed, removed, [], Directory.Exists).HasCleanableTargets);
        }
        finally { scratch.Delete(recursive: true); }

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
        check("A non-uninstallable app's own directory and associated data are excluded from automatic cleanup",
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

        const string dDriveInstall = @"D:\Program Files\DDriveApp";
        const string dDriveExactData = @"C:\Users\Test\AppData\Local\DDriveApp";
        var dDriveApp = PlanApp("LocalMachine:Registry64:DDriveApp", dDriveInstall, false,
            (dDriveExactData, true, 4096)) with
        {
            DisplayName = "DDriveApp",
            BlockReason = UninstallBlockReason.OutsideSelectedScope,
        };
        var dDrivePlan = UninstallLeftoverRules.PlanCleanup([dDriveApp], []).Apps[0];
        var dDriveDialog = UninstallLeftoverRules.PlanDialog([dDriveApp], [], cleanLeftovers: true);
        check("A D-drive app outside the C-drive scope never auto-cleans its exact C-drive AppData folder",
            UninstallLeftoverRules.ClassifyBlockReason(hasUninstallCommand: true, installedInScope: false)
                == UninstallBlockReason.OutsideSelectedScope
            && dDrivePlan.CleanableExactLeftovers.Count == 0
            && dDrivePlan.CleanableInstallLocation is null
            && dDrivePlan.ManualLeftovers.Any(l => l.IsExactMatch && l.Path == dDriveExactData)
            && !dDriveDialog.PrimaryButtonEnabled
            && dDriveDialog.DisabledReason == UninstallDialogDisabledReason.NoCleanableTargets);
        var otherSelectedSharingBlockedAppData = PlanApp("LocalMachine:Registry64:OtherSelected", @"C:\Program Files\OtherSelected", true,
            (dDriveExactData, true, 4096)) with { DisplayName = "OtherSelected" };
        var blockedOwnerPlan = UninstallLeftoverRules.PlanCleanup([otherSelectedSharingBlockedAppData], [dDriveApp]).Apps[0];
        check("Another installed app's exact folder stays protected when its still-installed owner is not uninstalled",
            blockedOwnerPlan.CleanableExactLeftovers.Count == 0
            && blockedOwnerPlan.ManualLeftovers.Any(l => l.IsExactMatch && l.Path == dDriveExactData));

        var firstSharedSubKey = UninstallLeftoverRules.RegistryAppKey("LocalMachine", "Registry64", "SharedSubKey");
        var secondSharedSubKey = UninstallLeftoverRules.RegistryAppKey("CurrentUser", "Default", "SharedSubKey");
        const string sharedSubKeyInstall = @"C:\Program Files\SharedSubKey";
        const string sharedSubKeyExact = @"C:\Users\Test\AppData\Roaming\SharedSubKeyData";
        const string sharedSubKeyPartial = @"C:\Users\Test\AppData\Roaming\SharedSubKeyPartial";
        var sameSubKeySelected = PlanApp(firstSharedSubKey, sharedSubKeyInstall, true,
            (sharedSubKeyExact, true, 4096)) with { DisplayName = "Shared SubKey App" };
        var sameSubKeyOther = PlanApp(secondSharedSubKey, sharedSubKeyInstall, false,
            (sharedSubKeyExact, true, 4096),
            (sharedSubKeyPartial, false, 1024)) with { DisplayName = "Shared SubKey App" };
        var sameSubKeyPlan = UninstallLeftoverRules.PlanCleanup([sameSubKeySelected], [sameSubKeyOther]);
        check("Same registry subkey name under another hive/view is a distinct app and protects all its paths",
            firstSharedSubKey != secondSharedSubKey
            && sameSubKeyPlan.Apps[0].CleanableExactLeftovers.Count == 0
            && sameSubKeyPlan.Apps[0].CleanableInstallLocation is null
            && sameSubKeyPlan.ProtectedPaths.Contains(sharedSubKeyInstall, StringComparer.OrdinalIgnoreCase)
            && sameSubKeyPlan.ProtectedPaths.Contains(sharedSubKeyExact, StringComparer.OrdinalIgnoreCase)
            && sameSubKeyPlan.ProtectedPaths.Contains(sharedSubKeyPartial, StringComparer.OrdinalIgnoreCase));
        var sameSubKeyOtherAlias = PlanApp(firstSharedSubKey, sharedSubKeyInstall, true,
            (sharedSubKeyExact, true, 4096)) with { DisplayName = "Shared SubKey App" };
        var sameSubKeyNotSelected = PlanApp(secondSharedSubKey, sharedSubKeyInstall, false,
            (sharedSubKeyExact, true, 4096)) with { DisplayName = "Shared SubKey App" };
        var sameSubKeyAliasPlan = UninstallLeftoverRules.PlanCleanup([sameSubKeyOtherAlias], [sameSubKeyNotSelected]).Apps[0];
        check("A different registry root with the same subkey name is not mistaken for the selected app",
            sameSubKeyAliasPlan.CleanableExactLeftovers.Count == 0
            && sameSubKeyAliasPlan.CleanableInstallLocation is null);
        var nonExactSelected = PlanApp(firstSharedSubKey, null, true, (sharedSubKeyPartial, true, 512)) with
        { DisplayName = "Partial Owner" };
        var nonExactOther = PlanApp(secondSharedSubKey, null, false, (sharedSubKeyPartial, false, 512)) with
        { DisplayName = "Partial Other" };
        var nonExactSharedPlan = UninstallLeftoverRules.PlanCleanup([nonExactSelected], [nonExactOther]).Apps[0];
        check("A non-exact association from another installed app protects the shared folder from exact-match cleanup",
            nonExactSharedPlan.CleanableExactLeftovers.Count == 0
            && nonExactSharedPlan.ManualLeftovers.Any(l => l.IsExactMatch && l.Path == sharedSubKeyPartial));

        const string missingInstallLocation = @"C:\Program Files\MissingInstallApp";
        const string cancelledExactData = @"C:\Users\Test\AppData\Local\MissingInstallApp";
        var cancelledUninstallApp = PlanApp(
            UninstallLeftoverRules.RegistryAppKey("LocalMachine", "Registry64", "CancelledApp"),
            missingInstallLocation, false, (cancelledExactData, true, 4096)) with { DisplayName = "CancelledApp" };
        var cancelledUninstallPlan = UninstallLeftoverRules.PlanCleanup([cancelledUninstallApp], []).Apps[0];
        check("A still-present registry entry keeps an uninstall incomplete even when InstallLocation was already missing",
            !UninstallLeftoverRules.IsUninstallConfirmed(registryEntryPresent: true)
            && UninstallLeftoverRules.IsUninstallConfirmed(registryEntryPresent: false)
            && cancelledUninstallPlan.CleanableExactLeftovers.Count == 0
            && cancelledUninstallPlan.CleanableInstallLocation is null
            && cancelledUninstallPlan.ManualLeftovers.Any(l => l.IsExactMatch && l.Path == cancelledExactData));

        const string previewInstall = @"C:\Program Files\PreviewApp";
        const string previewExactData = @"C:\Users\Test\AppData\Local\PreviewApp";
        const string previewPartialData = @"C:\Users\Test\AppData\Local\PreviewAppOther";
        var previewApp = PlanApp("LocalMachine:Registry64:PreviewApp", previewInstall, true,
            (previewExactData, true, 4096),
            (previewPartialData, false, 1024)) with { DisplayName = "PreviewApp" };
        UninstallCacheCandidate[] previewCaches =
        [
            new("preview-cache", "PreviewApp Cache", [@"C:\Users\Test\AppData\Local\PreviewApp\Cache"], 2048),
            new("unrelated-cache", "Unrelated Cache", [@"C:\Users\Test\AppData\Local\Unrelated\Cache"], 2048),
        ];
        var previewPlan = UninstallLeftoverRules.PlanCleanup([previewApp], [], previewCaches, isInstallLocationCleanable: _ => true);
        var previewAppPlan = previewPlan.Apps[0];
        var previewPaths = previewPlan.Apps
            .SelectMany(appPlan => appPlan.CleanableExactLeftovers.Select(leftover => leftover.Path)
                .Concat(appPlan.CleanableInstallLocation is null ? [] : [appPlan.CleanableInstallLocation]))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var executedPaths = previewPlan.CleanablePaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var previewCacheKeys = previewPlan.Apps
            .SelectMany(appPlan => appPlan.CleanableCaches.Select(cache => cache.Key))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var executedCacheKeys = previewPlan.CleanableCaches.Select(cache => cache.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        check("Preview lists exact leftovers, residual install directory, and matching caches matching execution targets",
            previewPaths.SetEquals(executedPaths)
            && previewPaths.SetEquals(new[] { previewExactData, previewInstall })
            && previewCacheKeys.SetEquals(executedCacheKeys)
            && executedCacheKeys.SetEquals(new[] { "preview-cache" })
            && previewAppPlan.ManualLeftovers.Any(l => !l.IsExactMatch && l.Path == previewPartialData));
        var unsafeInstallPlan = UninstallLeftoverRules.PlanCleanup([previewApp], [], previewCaches, isInstallLocationCleanable: _ => false);
        check("Residual install directory is planned only when it exists and is safe to clean",
            unsafeInstallPlan.Apps[0].CleanableInstallLocation is null
            && !unsafeInstallPlan.CleanablePaths.Contains(previewInstall, StringComparer.OrdinalIgnoreCase)
            && unsafeInstallPlan.Apps[0].CleanableExactLeftovers.Count == 1);
        var stillInstalledPreviewApp = PlanApp("LocalMachine:Registry64:PreviewApp", previewInstall, false,
            (previewExactData, true, 4096)) with { DisplayName = "PreviewApp" };
        var stillInstalledCachePlan = UninstallLeftoverRules.PlanCleanup(
            [stillInstalledPreviewApp], [], previewCaches, isInstallLocationCleanable: _ => true);
        check("Matching caches are never cleaned when their application remains installed",
            stillInstalledCachePlan.CleanableCaches.Count == 0
            && stillInstalledCachePlan.Apps[0].CleanableCaches.Count == 0
            && stillInstalledCachePlan.Apps[0].CleanableExactLeftovers.Count == 0
            && stillInstalledCachePlan.Apps[0].CleanableInstallLocation is null);

        var stillInstalledExactApp = PlanApp("still-installed-exact", null, false,
            (@"C:\Users\Test\AppData\Local\Cleanable", true, 4096)) with
        { DisplayName = "Still Installed", BlockReason = UninstallBlockReason.OutsideSelectedScope };
        var cleanupCheckedDialog = UninstallLeftoverRules.PlanDialog([stillInstalledExactApp], [], cleanLeftovers: true);
        var cleanupUncheckedDialog = UninstallLeftoverRules.PlanDialog([stillInstalledExactApp], [], cleanLeftovers: false);
        check("Exact leftovers of an app that will not be uninstalled never enable automatic cleanup",
            !cleanupCheckedDialog.PrimaryButtonEnabled
            && cleanupCheckedDialog.DisabledReason == UninstallDialogDisabledReason.NoCleanableTargets
            && cleanupCheckedDialog.Cleanup.CleanableExactLeftoverCount == 0);
        check("Unchecking the cleanup option disables cleanup-only execution with an objective reason",
            !cleanupUncheckedDialog.PrimaryButtonEnabled
            && cleanupUncheckedDialog.DisabledReason == UninstallDialogDisabledReason.CleanupUnchecked
            && !cleanupUncheckedDialog.ExactMatchesAutoCleaned);
        var uninstallableWithLeftover = PlanApp("uninstallable", installRoot, true,
            (@"C:\Users\Test\AppData\Local\Cleanable", true, 4096));
        var uninstallableDialog = UninstallLeftoverRules.PlanDialog([uninstallableWithLeftover], [], cleanLeftovers: true);
        check("Checking cleanup allows cleaning eligible exact leftovers of an app being uninstalled",
            uninstallableDialog.PrimaryButtonEnabled
            && uninstallableDialog.DisabledReason == UninstallDialogDisabledReason.None
            && uninstallableDialog.ExactMatchesAutoCleaned
            && uninstallableDialog.Cleanup.CleanableExactLeftoverCount == 1);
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
            string installAutoHeading = UninstallLeftoverRules.InstallDirectoryGroupHeading(cleanLeftovers: true);
            string installUncheckedHeading = UninstallLeftoverRules.InstallDirectoryGroupHeading(cleanLeftovers: false);
            check("Install-directory heading switches to unchecked wording when cleanup is turned off",
                installAutoHeading.Contains("will be cleaned automatically", StringComparison.Ordinal)
                && installUncheckedHeading.Contains("will not be cleaned automatically", StringComparison.Ordinal)
                && installAutoHeading != installUncheckedHeading);
            string cacheAutoHeading = UninstallLeftoverRules.CacheGroupHeading(cleanLeftovers: true, 1, 2048);
            string cacheUncheckedHeading = UninstallLeftoverRules.CacheGroupHeading(cleanLeftovers: false, 1, 2048);
            check("Matching-cache heading switches to unchecked wording when cleanup is turned off",
                cacheAutoHeading.Contains("will be cleaned automatically", StringComparison.Ordinal)
                && cacheUncheckedHeading.Contains("will not be cleaned automatically", StringComparison.Ordinal)
                && cacheAutoHeading != cacheUncheckedHeading);

            string noUninstallerHint = UninstallLeftoverRules.UninstallHintText(UninstallBlockReason.NoUninstaller);
            string outsideScopeHint = UninstallLeftoverRules.UninstallHintText(UninstallBlockReason.OutsideSelectedScope);
            check("Uninstall hints distinguish a missing uninstaller from an out-of-scope drive",
                noUninstallerHint.Contains("No uninstaller was found", StringComparison.Ordinal)
                && outsideScopeHint.Contains("outside the currently selected drive scope", StringComparison.Ordinal)
                && noUninstallerHint != outsideScopeHint);
            var noUninstallerDialog = UninstallLeftoverRules.PlanDialog(
                [PlanApp("no-uninstaller", installRoot, false) with { BlockReason = UninstallBlockReason.NoUninstaller }],
                [], cleanLeftovers: true);
            var outsideScopeDialog = UninstallLeftoverRules.PlanDialog(
                [PlanApp("outside-scope", installRoot, false) with { BlockReason = UninstallBlockReason.OutsideSelectedScope }],
                [], cleanLeftovers: true);
            var uncheckedNoUninstallerDialog = UninstallLeftoverRules.PlanDialog(
                [PlanApp("no-uninstaller", installRoot, false) with { BlockReason = UninstallBlockReason.NoUninstaller }],
                [], cleanLeftovers: false);
            string excludedReasonText = UninstallLeftoverRules.DisabledReasonText(noTargetsDialog);
            check("Disabled primary-action reasons identify the objective cause without mixing them up",
                noUninstallerDialog.DisabledReason == UninstallDialogDisabledReason.NoCandidateFolders
                && UninstallLeftoverRules.DisabledReasonText(noUninstallerDialog)
                    .Contains("No uninstaller was found for these applications", StringComparison.Ordinal)
                && UninstallLeftoverRules.DisabledReasonText(noUninstallerDialog)
                    .Contains("no candidate data folders", StringComparison.Ordinal)
                && outsideScopeDialog.DisabledReason == UninstallDialogDisabledReason.NoCandidateFolders
                && UninstallLeftoverRules.DisabledReasonText(outsideScopeDialog)
                    .Contains("outside the currently selected drive scope", StringComparison.Ordinal)
                && UninstallLeftoverRules.DisabledReasonText(outsideScopeDialog)
                    .Contains("no candidate data folders", StringComparison.Ordinal)
                && !UninstallLeftoverRules.DisabledReasonText(noUninstallerDialog)
                    .Contains("candidate data folders exist", StringComparison.Ordinal)
                && excludedReasonText.Contains("candidate data folders exist", StringComparison.Ordinal)
                && excludedReasonText.Contains("shared with another installed app", StringComparison.Ordinal)
                && !excludedReasonText.Contains("no candidate data folders", StringComparison.Ordinal)
                && uncheckedNoUninstallerDialog.DisabledReason == UninstallDialogDisabledReason.CleanupUnchecked
                && UninstallLeftoverRules.DisabledReasonText(uncheckedNoUninstallerDialog)
                    .Contains("No uninstaller was found for these applications", StringComparison.Ordinal)
                && UninstallLeftoverRules.DisabledReasonText(uncheckedNoUninstallerDialog)
                    .Contains("data-folder cleanup is unchecked", StringComparison.Ordinal));
            check("Disabled primary-action reasons match the selected objective cause",
                UninstallLeftoverRules.DisabledReasonText(UninstallDialogDisabledReason.CleanupUnchecked, UninstallBlockSummary.OutsideSelectedScope)
                    .Contains("outside the currently selected drive scope", StringComparison.Ordinal)
                && UninstallLeftoverRules.DisabledReasonText(UninstallDialogDisabledReason.NoCandidateFolders, UninstallBlockSummary.Mixed)
                    .Contains("Some applications have no uninstaller", StringComparison.Ordinal));

            Loc.SetLanguage("zh");
            check("Unchecked exact-match heading is localized in Chinese",
                UninstallLeftoverRules.ExactGroupHeading(cleanLeftovers: false, 1, 1024)
                    .Contains("已取消勾选", StringComparison.Ordinal));
            check("Missing-uninstaller and out-of-scope hints are localized in Chinese",
                UninstallLeftoverRules.UninstallHintText(UninstallBlockReason.NoUninstaller)
                    .Contains("未找到该应用的卸载程序", StringComparison.Ordinal)
                && UninstallLeftoverRules.UninstallHintText(UninstallBlockReason.OutsideSelectedScope)
                    .Contains("该应用位于当前所选磁盘范围之外，无法从此范围卸载", StringComparison.Ordinal));
            check("Disabled reasons and target headings are localized in Chinese",
                UninstallLeftoverRules.DisabledReasonText(noUninstallerDialog)
                    .Contains("未找到这些应用的卸载程序", StringComparison.Ordinal)
                && UninstallLeftoverRules.DisabledReasonText(noUninstallerDialog)
                    .Contains("未找到它们的候选数据目录", StringComparison.Ordinal)
                && UninstallLeftoverRules.DisabledReasonText(noTargetsDialog)
                    .Contains("存在候选数据目录", StringComparison.Ordinal)
                && UninstallLeftoverRules.InstallDirectoryGroupHeading(cleanLeftovers: true)
                    .Contains("残留安装目录", StringComparison.Ordinal)
                && UninstallLeftoverRules.CacheGroupHeading(cleanLeftovers: true, 1, 1024)
                    .Contains("匹配缓存", StringComparison.Ordinal));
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

        string devGroups = File.ReadAllText(Path.Combine(root, "Models", "DevGroups.cs"));
        string devXaml = File.ReadAllText(Path.Combine(root, "Views", "DevToolsView.xaml"));
        string devCode = File.ReadAllText(Path.Combine(root, "Views", "DevToolsView.xaml.cs"));
        check("Dev Tools keeps column labels on the first group header and the rebuild note in the info tooltip",
            !devXaml.Contains("TxtListSafetyHint", StringComparison.Ordinal)
            && !devXaml.Contains("TxtCapacityColumn", StringComparison.Ordinal)
            && !devXaml.Contains("TxtActionsColumn", StringComparison.Ordinal)
            && !devXaml.Contains("ListHeader", StringComparison.Ordinal)
            && devGroups.Contains("CapacityColumnLabel", StringComparison.Ordinal)
            && devGroups.Contains("ActionsColumnLabel", StringComparison.Ordinal)
            && devGroups.Contains("ShowColumnLabels", StringComparison.Ordinal)
            && devXaml.Contains("ColumnLabelsVisibility", StringComparison.Ordinal)
            && devXaml.Contains("FontSize=\"14\"", StringComparison.Ordinal)
            && devCode.Contains("缓存清理后通常自动重建；标有「清理前确认」的项目需核对", StringComparison.Ordinal));
        string devModels = File.ReadAllText(Path.Combine(root, "Models", "DevModels.cs"));
        check("Dev Tools hides redundant safe-cache explanations and aligns tabs, select-all, sort and the actions column",
            devModels.Contains("PurposeOnlyCacheIds", StringComparison.Ordinal)
            && devModels.Contains("ExplanationVisibility", StringComparison.Ordinal)
            && devModels.Contains("\"dev-npm\", \"dev-yarn\", \"dev-bun\", \"dev-go\", \"dev-composer\"", StringComparison.Ordinal)
            && devXaml.Contains("ExplanationVisibility", StringComparison.Ordinal)
            && devXaml.Contains("Grid.Column=\"4\" Orientation=\"Horizontal\" Spacing=\"4\" HorizontalAlignment=\"Center\"", StringComparison.Ordinal)
            && devXaml.Contains("x:Name=\"ScanBtn\" Grid.Column=\"1\"", StringComparison.Ordinal)
            && devXaml.Contains("x:Name=\"ModeCombo\" Grid.Column=\"3\"", StringComparison.Ordinal)
            && devXaml.Contains("x:Name=\"CleanSelectedBtn\" Grid.Column=\"4\"", StringComparison.Ordinal)
            && devXaml.Contains("x:Name=\"TabScroller\" Grid.Column=\"0\"", StringComparison.Ordinal)
            && devXaml.Contains("x:Name=\"BtnTabHint\" Width=\"26\" Height=\"26\" MinHeight=\"0\" Padding=\"0\" CornerRadius=\"13\" Margin=\"6,0,0,0\"", StringComparison.Ordinal)
            && devXaml.Contains("x:Name=\"SelectAllCheck\"", StringComparison.Ordinal)
            && devXaml.Contains("Margin=\"15,0,0,0\"", StringComparison.Ordinal)
            && devXaml.Contains("Grid.Row=\"0\" Padding=\"24,0,24,4\" ColumnSpacing=\"12\"", StringComparison.Ordinal)
            && devXaml.IndexOf("x:Name=\"SelectAllCheck\"", StringComparison.Ordinal)
                > devXaml.IndexOf("x:Name=\"TabWell\"", StringComparison.Ordinal)
            && devXaml.IndexOf("x:Name=\"SelectAllCheck\"", StringComparison.Ordinal)
                < devXaml.IndexOf("x:Name=\"SortCombo\"", StringComparison.Ordinal)
            && devXaml.Contains("Grid Margin=\"15,10,15,6\"", StringComparison.Ordinal)
            && devXaml.Contains("Foreground=\"{ThemeResource HeadingInk}\"", StringComparison.Ordinal)
            && devCode.Contains("全选本类", StringComparison.Ordinal)
            && devCode.Contains("CategoryTabSelectedInk", StringComparison.Ordinal)
            && devCode.Contains("ZeroCountInk", StringComparison.Ordinal)
            && File.ReadAllText(Path.Combine(root, "Theme", "ThemeBrushes.cs"))
                .Contains("[\"ZeroCountInk\"] = (0x526071, 0x94A3B8)", StringComparison.Ordinal));
        string devRules = File.ReadAllText(Path.Combine(root, "Services", "DevCatalogRules.cs"));
        check("Developer cache rows use concise purpose copy while pnpm keeps its check-first impact",
            devRules.Contains("Package cache downloaded by npm.", StringComparison.Ordinal)
            && devRules.Contains("Package cache downloaded by Bun.", StringComparison.Ordinal)
            && devRules.Contains("Wheels and virtual environments", StringComparison.Ordinal)
            && devRules.Contains("Build cache generated by Go.", StringComparison.Ordinal)
            && devRules.Contains("Temporary responses and packages for the .NET SDK", StringComparison.Ordinal)
            && !devRules.Contains("Rebuilt automatically on the next npm install.", StringComparison.Ordinal)
            && !devRules.Contains("recreated on the next install.", StringComparison.Ordinal)
            && !devRules.Contains("Wheels and virtual environment cache managed by uv.", StringComparison.Ordinal)
            && !devRules.Contains("Temporary HTTP responses and package cache for NuGet and the .NET SDK.", StringComparison.Ordinal)
            && devRules.Contains("new(\"dev-pnpm\", \"Store pnpm\", \"pnpm Store\", \"pnpm\", SafetyLevel.Medium,", StringComparison.Ordinal));
        check("Dev Tools and App Caches rows keep 13px exclude labels",
            devXaml.Contains("Text=\"{x:Bind ExcludeText, Mode=OneWay}\" FontSize=\"13\"", StringComparison.Ordinal)
            && File.ReadAllText(Path.Combine(root, "Views", "AppCachesView.xaml"))
                .Contains("Text=\"{x:Bind ExcludeText, Mode=OneWay}\" FontSize=\"13\"", StringComparison.Ordinal));

        string cacheCatalog = File.ReadAllText(Path.Combine(root, "Resources", "windows-cache-catalog.json"));
        string chineseCatalog = File.ReadAllText(Path.Combine(root, "Utilities", "Strings.zh-Hans.json"));
        check("Downloaded app update copy is compact and synced to Chinese",
            cacheCatalog.Contains("App updates for Discord, Slack, Cursor; safe to re-download.", StringComparison.Ordinal)
            && chineseCatalog.Contains("Discord、Slack、Cursor 等应用的更新包，可重新下载。", StringComparison.Ordinal)
            && !cacheCatalog.Contains("Installers downloaded by apps (Discord, Slack, Cursor", StringComparison.Ordinal));
        check("Chrome and Edge cache copy keeps only the retained-data detail and syncs to Chinese",
            cacheCatalog.Contains("\"explanation\": \"Favoris, mots de passe et sessions conservés.\"", StringComparison.Ordinal)
            && cacheCatalog.Contains("\"explanation_en\": \"Bookmarks, passwords and sessions are kept.\"", StringComparison.Ordinal)
            && cacheCatalog.Contains("\"explanation\": \"Favoris, mots de passe et historique conservés.\"", StringComparison.Ordinal)
            && cacheCatalog.Contains("\"explanation_en\": \"Bookmarks, passwords and history are kept.\"", StringComparison.Ordinal)
            && !cacheCatalog.Contains("Cleans the web cache", StringComparison.Ordinal)
            && chineseCatalog.Contains("\"Bookmarks, passwords and sessions are kept.\": \"保留书签、密码与会话。\"", StringComparison.Ordinal)
            && chineseCatalog.Contains("\"Bookmarks, passwords and history are kept.\": \"保留书签、密码与历史。\"", StringComparison.Ordinal)
            && !chineseCatalog.Contains("清理网页缓存，", StringComparison.Ordinal));
        check("Steam web cache copy is concise and synced to Chinese",
            cacheCatalog.Contains("\"explanation\": \"Cache les pages web de la boutique et de la communauté ; jeux et sauvegardes conservés.\"", StringComparison.Ordinal)
            && cacheCatalog.Contains("\"explanation_en\": \"Caches store and community web pages; games and save files are kept.\"", StringComparison.Ordinal)
            && chineseCatalog.Contains("\"Caches store and community web pages; games and save files are kept.\": \"缓存商店和社区网页，保留游戏和存档。\"", StringComparison.Ordinal)
            && !cacheCatalog.Contains("Steam's built-in browser cache", StringComparison.Ordinal));
        check("Crash dump copy is concise and synced to Chinese",
            cacheCatalog.Contains("Created when an app crashes; may be useful for troubleshooting.", StringComparison.Ordinal)
            && chineseCatalog.Contains("\"Created when an app crashes; may be useful for troubleshooting.\": \"应用崩溃时生成，排查问题时可能用到。\"", StringComparison.Ordinal)
            && !cacheCatalog.Contains("Memory dumps created when apps crash.", StringComparison.Ordinal)
            && cacheCatalog.Contains("Généré lorsqu’une application plante ; peut être utile pour le diagnostic.", StringComparison.Ordinal));
        check("Developer and pnpm cache descriptions are synced to Chinese",
            chineseCatalog.Contains("\"Package cache downloaded by npm.\": \"npm 下载的软件包缓存。\"", StringComparison.Ordinal)
            && chineseCatalog.Contains("\"Package cache downloaded by Bun.\": \"Bun 下载的软件包缓存。\"", StringComparison.Ordinal)
            && chineseCatalog.Contains("\"Wheels and source archives downloaded by pip.\": \"pip 下载的 Wheel 包与源码归档缓存。\"", StringComparison.Ordinal)
            && chineseCatalog.Contains("\"Temporary responses and packages for the .NET SDK\": \".NET SDK 临时响应与包\"", StringComparison.Ordinal)
            && chineseCatalog.Contains("\"Wheels and virtual environments\": \"Wheel 包与虚拟环境\"", StringComparison.Ordinal)
            && !chineseCatalog.Contains("Python Wheel 包与虚拟环境缓存。", StringComparison.Ordinal)
            && !chineseCatalog.Contains("NuGet 与 .NET SDK 临时响应和包缓存。", StringComparison.Ordinal)
            && chineseCatalog.Contains("\"Build cache generated by Go.\": \"Go 编译生成的构建缓存。\"", StringComparison.Ordinal)
            && chineseCatalog.Contains("\"Projects will re-download packages as needed after cleaning.\": \"清理后项目会按需重新下载软件包。\"", StringComparison.Ordinal)
            && devRules.Contains("Projects will re-download packages as needed after cleaning.", StringComparison.Ordinal)
            && chineseCatalog.Contains("\"pnpm Store\": \"pnpm 软件包存储\"", StringComparison.Ordinal)
            && !chineseCatalog.Contains("按内容保存的软件包", StringComparison.Ordinal));
        string appCachesCode = File.ReadAllText(Path.Combine(root, "Views", "AppCachesView.xaml.cs"));
        string appCachesXaml = File.ReadAllText(Path.Combine(root, "Views", "AppCachesView.xaml"));
        string cacheFilter = File.ReadAllText(Path.Combine(root, "ViewModels", "PurgeStore+Filter.cs"));
        check("App Caches groups scan with drive scope, merges category capacity and uses 13px small text",
            cacheFilter.Contains("全部 {CacheItems.Count} 项", StringComparison.Ordinal)
            && appCachesCode.Contains("({count} · {ByteFormatter.Format(bytes)})", StringComparison.Ordinal)
            && appCachesCode.Contains("filter == SafetyFilter.Safe", StringComparison.Ordinal)
            && appCachesCode.Contains("CategoryTabSelectedInk", StringComparison.Ordinal)
            && !appCachesCode.Contains("当前分类 ·", StringComparison.Ordinal)
            && !appCachesCode.Contains("扫描到", StringComparison.Ordinal)
            && !appCachesXaml.Contains("TxtColumnActions", StringComparison.Ordinal)
            && !appCachesXaml.Contains("TxtColumnCapacity", StringComparison.Ordinal)
            && appCachesXaml.Contains("Margin=\"15,0,0,0\"", StringComparison.Ordinal)
            && appCachesXaml.Contains("Margin=\"0,0,0,14\"", StringComparison.Ordinal)
            && appCachesXaml.Contains("x:Name=\"BtnScan\" Grid.Column=\"1\" Content=\"Analyser\" Role=\"Secondary\" Size=\"Regular\" Height=\"32\" CornerRadius=\"8\"", StringComparison.Ordinal)
            && appCachesXaml.Contains("x:Name=\"ModeCombo\" Grid.Column=\"3\"", StringComparison.Ordinal)
            && appCachesXaml.Contains("x:Name=\"BtnCleanSelected\" Grid.Column=\"4\" Content=\"Nettoyer la sélection\" Role=\"Primary\" Size=\"Regular\" Height=\"32\" CornerRadius=\"8\"", StringComparison.Ordinal)
            && appCachesXaml.IndexOf("x:Name=\"ScopeBar\"", StringComparison.Ordinal)
                < appCachesXaml.IndexOf("x:Name=\"BtnScan\"", StringComparison.Ordinal)
            && appCachesXaml.IndexOf("x:Name=\"BtnScan\"", StringComparison.Ordinal)
                < appCachesXaml.IndexOf("x:Name=\"ModeCombo\"", StringComparison.Ordinal)
            && appCachesXaml.IndexOf("x:Name=\"ModeCombo\"", StringComparison.Ordinal)
                < appCachesXaml.IndexOf("x:Name=\"BtnCleanSelected\"", StringComparison.Ordinal)
            && appCachesXaml.Contains("x:Name=\"TabSafeBtn\" Style=\"{StaticResource LiquidSegmentButton}\" FontSize=\"13\" Foreground=\"{ThemeResource HeadingInk}\"", StringComparison.Ordinal)
            && appCachesXaml.Contains("FontFamily=\"{StaticResource Onest}\" FontSize=\"13\" AutomationProperties.Name=\"Trier par :\"", StringComparison.Ordinal)
            && appCachesXaml.Contains("Text=\"{x:Bind ExcludeText, Mode=OneWay}\" FontSize=\"13\" FontWeight=\"Medium\"", StringComparison.Ordinal)
            && appCachesXaml.Contains("Margin=\"6,0,0,0\" Background=\"Transparent\" BorderThickness=\"0\" VerticalAlignment=\"Center\"", StringComparison.Ordinal)
            && appCachesXaml.Contains("Foreground=\"{ThemeResource HeadingInk}\"", StringComparison.Ordinal)
            && appCachesXaml.Contains("FontSize=\"15\"", StringComparison.Ordinal)
            && appCachesXaml.Contains("FontWeight=\"SemiBold\"", StringComparison.Ordinal)
            && appCachesXaml.Contains("HeadingInk", StringComparison.Ordinal)
            && appCachesXaml.Contains("FontSize=\"12.5\"", StringComparison.Ordinal)
            && appCachesXaml.Contains("InfoIconInk", StringComparison.Ordinal)
            && File.ReadAllText(Path.Combine(root, "Theme", "Colors.xaml"))
                .Contains("<SolidColorBrush x:Key=\"ModeHeaderSelected\" Color=\"#EFF6FF\"/>", StringComparison.Ordinal)
            && File.ReadAllText(Path.Combine(root, "Theme", "Colors.xaml"))
                .Contains("<SolidColorBrush x:Key=\"ModeHeaderSelectedEdge\" Color=\"#BFDBFE\"/>", StringComparison.Ordinal));

        string optimizationXaml = File.ReadAllText(Path.Combine(root, "Views", "OptimizationView.xaml"));
        string optimizationCode = File.ReadAllText(Path.Combine(root, "Views", "OptimizationView.xaml.cs"));
        string optimizationModels = File.ReadAllText(Path.Combine(root, "Models", "OptimizationModels.cs"));
        check("Optimization page keeps the enabled/disabled summary with refresh beside search and right-aligned status text",
            !File.ReadAllText(Path.Combine(root, "ViewModels", "PurgeStore+Optimization.cs")).Contains("outils système", StringComparison.Ordinal)
            && optimizationXaml.Contains("CornerRadius=\"8\"", StringComparison.Ordinal)
            && optimizationXaml.Contains("Height=\"32\"", StringComparison.Ordinal)
            && optimizationXaml.Contains("ScrollViewer.VerticalScrollBarVisibility=\"Visible\"", StringComparison.Ordinal)
            && optimizationXaml.Contains("Grid.Column=\"1\" Orientation=\"Horizontal\" Spacing=\"8\"", StringComparison.Ordinal)
            && optimizationXaml.Contains("x:Name=\"RunMaintenanceBtn\"", StringComparison.Ordinal)
            && optimizationXaml.Contains("x:Name=\"ScanBtn\"", StringComparison.Ordinal)
            && optimizationXaml.Contains("StatusBadgeVisibility", StringComparison.Ordinal)
            && optimizationXaml.Contains("StatusFgBrush", StringComparison.Ordinal)
            && optimizationXaml.Contains("GroupBadgeFill", StringComparison.Ordinal)
            && optimizationXaml.Contains("GroupBadgeInk", StringComparison.Ordinal)
            && optimizationXaml.Contains("StackPanel Grid.Column=\"1\" Spacing=\"3\" VerticalAlignment=\"Center\" HorizontalAlignment=\"Left\"", StringComparison.Ordinal)
            && optimizationXaml.Contains("MaxWidth=\"340\" HorizontalAlignment=\"Left\"", StringComparison.Ordinal)
            && optimizationXaml.IndexOf("StatusBadgeText", StringComparison.Ordinal)
                < optimizationXaml.IndexOf("RevealPath", StringComparison.Ordinal)
            && optimizationXaml.IndexOf("RevealPath", StringComparison.Ordinal)
                < optimizationXaml.IndexOf("x:Name=\"StartupToggle\"", StringComparison.Ordinal)
            && optimizationXaml.Contains("Width=\"38\" Height=\"38\" CornerRadius=\"9\" Background=\"{ThemeResource FillSecondary}\"", StringComparison.Ordinal)
            && optimizationXaml.Contains("Width=\"30\" Height=\"30\" CornerRadius=\"8\" Background=\"{ThemeResource BrandMarkFill}\"", StringComparison.Ordinal)
            && !optimizationXaml.Contains("Width=\"38\" Height=\"38\" CornerRadius=\"9\" Background=\"{ThemeResource BrandMarkFill}\"", StringComparison.Ordinal)
            && optimizationXaml.Contains("SubtitleVisibility", StringComparison.Ordinal)
            && !optimizationXaml.Contains("StatusBadgeBackground", StringComparison.Ordinal)
            && optimizationModels.Contains("SubtitleVisibility", StringComparison.Ordinal)
            && optimizationModels.Contains("Comparison.OrdinalIgnoreCase", StringComparison.Ordinal)
            && optimizationModels.Contains("InfoIconInk", StringComparison.Ordinal)
            && optimizationModels.Contains("StatusFgBrush", StringComparison.Ordinal)
            && optimizationCode.Contains("SearchBox.Visibility", StringComparison.Ordinal));

        string settingsXaml = File.ReadAllText(Path.Combine(root, "Views", "SettingsView.xaml"));
        string settingsCode = File.ReadAllText(Path.Combine(root, "Views", "SettingsView.xaml.cs"));
        check("Settings copy, combo widths and lightweight tour button follow the final polish",
            settingsCode.Contains("构建产物距上次修改", StringComparison.Ordinal)
            && settingsCode.Contains("Artefacts de projets modifiés depuis", StringComparison.Ordinal)
            && settingsCode.Contains("Project artifacts last modified", StringComparison.Ordinal)
            && !settingsCode.Contains("构建产物未修改时长", StringComparison.Ordinal)
            && settingsCode.Contains("开发工具页也会扫描这些文件夹", StringComparison.Ordinal)
            && !settingsCode.Contains("开发工具页也会扫描这些目录", StringComparison.Ordinal)
            && settingsCode.Contains("TxtReplayOnboarding", StringComparison.Ordinal)
            && settingsCode.Contains("ThemeCardIdleBorder", StringComparison.Ordinal)
            && Regex.Matches(settingsXaml, "Width=\"152\"").Count >= 3
            && settingsXaml.Contains("BodySecondary", StringComparison.Ordinal)
            && settingsXaml.Contains("StrokeThickness=\"1.4\"", StringComparison.Ordinal)
            && settingsXaml.Contains("UseLayoutRounding=\"True\"", StringComparison.Ordinal)
            && settingsXaml.Contains("Variant=\"Ghost\"", StringComparison.Ordinal)
            && settingsXaml.Contains("x:Name=\"TxtLangTitle\" Text=\"Langue de l'interface\" Style=\"{StaticResource RowTitleText}\"", StringComparison.Ordinal)
            && settingsXaml.Contains("FontSize=\"14\" FontWeight=\"Medium\" Foreground=\"{ThemeResource HeadingInk}\"", StringComparison.Ordinal)
            && Regex.Matches(settingsXaml, "BorderBrush=\"\\{ThemeResource SettingsComboBorder\\}\"").Count >= 3
            && File.ReadAllText(Path.Combine(root, "Theme", "Colors.xaml"))
                .Contains("<SolidColorBrush x:Key=\"SettingsComboBorder\" Color=\"#CBD5E1\"/>", StringComparison.Ordinal)
            && settingsXaml.Contains("x:Name=\"BtnAddProjectFolder\" Role=\"Secondary\" Height=\"34\" Padding=\"12,0\" CornerRadius=\"8\"", StringComparison.Ordinal));
        check("Settings keeps SemiBold section headers above Medium 14px row labels",
            settingsXaml.IndexOf("x:Name=\"TxtStartupTitle\"", StringComparison.Ordinal)
                < settingsXaml.IndexOf("x:Name=\"TxtAutoUpdateTitle\"", StringComparison.Ordinal)
            && settingsXaml.IndexOf("x:Name=\"TxtAutoUpdateTitle\"", StringComparison.Ordinal)
                < settingsXaml.IndexOf("x:Name=\"TxtScheduleTitle\"", StringComparison.Ordinal)
            && settingsXaml.IndexOf("x:Name=\"TxtScheduleTitle\"", StringComparison.Ordinal)
                < settingsXaml.IndexOf("x:Name=\"TxtStaleTitle\"", StringComparison.Ordinal)
            && settingsXaml.IndexOf("x:Name=\"TxtStaleTitle\"", StringComparison.Ordinal)
                < settingsXaml.IndexOf("x:Name=\"TxtCustomRootsTitle\"", StringComparison.Ordinal)
            && Regex.Matches(settingsXaml, "FontSize=\"14\" FontWeight=\"Medium\" Foreground=\"\\{ThemeResource HeadingInk\\}\"").Count >= 6
            && Regex.Matches(settingsXaml, "Style=\"\\{StaticResource SectionTitleText\\}\"").Count >= 2
            && !settingsXaml.Contains("FontSize=\"14\" FontWeight=\"SemiBold\" Foreground=\"{ThemeResource HeadingInk}\"", StringComparison.Ordinal)
            && settingsXaml.Contains("x:Name=\"TxtScheduleSub\"", StringComparison.Ordinal)
            && settingsXaml.Contains("x:Name=\"TxtCustomRootsSub\"", StringComparison.Ordinal)
            && Regex.Matches(settingsXaml, "FontSize=\"13\" Foreground=\"\\{ThemeResource SettingsDescriptionInk\\}\"").Count >= 2
            && !settingsXaml.Contains("FontSize=\"12\" Foreground=\"{ThemeResource InfoIconInk}\"", StringComparison.Ordinal)
            && settingsXaml.Contains("Margin=\"0,2,0,0\" Background=\"{ThemeResource BorderSubtle}\"", StringComparison.Ordinal));

        string aboutXaml = File.ReadAllText(Path.Combine(root, "Views", "AboutView.xaml"));
        string aboutCode = File.ReadAllText(Path.Combine(root, "Views", "AboutView.xaml.cs"));
        string updatePresentation = File.ReadAllText(Path.Combine(root, "Views", "UpdatePresentation.cs"));
        string updateIconXaml = File.ReadAllText(Path.Combine(root, "Controls", "UpdatePackageIcon.xaml"));
        string updateIconCode = File.ReadAllText(Path.Combine(root, "Controls", "UpdatePackageIcon.xaml.cs"));
        check("About refines the deletion condition, enlarges body text and adds retry feedback for failed checks",
            aboutCode.Contains("可在 Windows 回收站中尝试恢复。", StringComparison.Ordinal)
            && aboutCode.Contains("仅清空本次结果涉及的目标卷上的回收站。", StringComparison.Ordinal)
            && aboutCode.Contains("仅可永久删除安全清单内的缓存，核对范围并单独确认后，授权仅本次会话有效。", StringComparison.Ordinal)
            && aboutCode.Contains("Only caches on the safety list can be permanently deleted; scope is re-checked and confirmed separately, and authorization applies to this session only.", StringComparison.Ordinal)
            && aboutCode.Contains("Seuls les caches de la liste de sécurité peuvent être supprimés définitivement, après vérification de la portée et confirmation explicite ; l'autorisation ne vaut que pour cette session.", StringComparison.Ordinal)
            && !aboutCode.Contains("仅限安全清单内的缓存，需核对范围并单独确认，授权仅本次会话有效。", StringComparison.Ordinal)
            && aboutCode.Contains("磁盘扫描在本地运行，不发送遥测数据。", StringComparison.Ordinal)
            && !aboutCode.Contains("TxtBullet2BodyLine2", StringComparison.Ordinal)
            && aboutXaml.Contains("FontWeight=\"SemiBold\"", StringComparison.Ordinal)
            && Regex.Matches(aboutXaml, "FontSize=\"13.5\" FontWeight=\"SemiBold\"").Count >= 3
            && Regex.Matches(aboutXaml, "FontSize=\"16\" FontWeight=\"Bold\" Foreground=\"\\{ThemeResource HeadingInk\\}\"").Count >= 2
            && aboutXaml.Contains("x:Name=\"TxtBullet1Body\" Style=\"{StaticResource CalloutText}\" FontSize=\"14\" Foreground=\"{ThemeResource BodySecondary}\"", StringComparison.Ordinal)
            && aboutXaml.Contains("x:Name=\"TxtCard3Body\" Style=\"{StaticResource CalloutText}\" FontSize=\"14\"", StringComparison.Ordinal)
            && Regex.Matches(aboutXaml, "FontSize=\"14\"").Count >= 4
            && !aboutXaml.Contains("FontSize=\"13\" Foreground=\"{ThemeResource BodySecondary}\"", StringComparison.Ordinal)
            && aboutXaml.Contains("Margin=\"2,6,0,0\"", StringComparison.Ordinal)
            && aboutXaml.Contains("Spacing=\"18\"", StringComparison.Ordinal)
            && aboutXaml.Contains("HeadingInk", StringComparison.Ordinal)
            && aboutXaml.Contains("SectionRule", StringComparison.Ordinal)
            && aboutXaml.Contains("<StackPanel Spacing=\"6\">", StringComparison.Ordinal)
            && !aboutXaml.Contains("ColumnSpacing=\"16\"", StringComparison.Ordinal)
            && aboutXaml.Contains("TextWrapping=\"NoWrap\"", StringComparison.Ordinal)
            && !aboutXaml.Contains("Width=\"6*\"", StringComparison.Ordinal)
            && !aboutXaml.Contains("Width=\"4*\"", StringComparison.Ordinal)
            && !aboutXaml.Contains("Width=\"1\"", StringComparison.Ordinal)
            && aboutXaml.Contains("Height=\"32\" Padding=\"16,0\"", StringComparison.Ordinal)
            && aboutXaml.Contains("x:Name=\"UpdateIcon\"", StringComparison.Ordinal)
            && aboutCode.Contains("bool checkFailed = state.Stage == UpdateStage.CheckFailed;", StringComparison.Ordinal)
            && aboutCode.Contains("UpdateIcon.IsWarning = checkFailed;", StringComparison.Ordinal)
            && aboutCode.Contains("Loc.T(\"Réessayer\", \"Retry\", \"重试\")", StringComparison.Ordinal)
            && updateIconXaml.Contains("x:Name=\"PackageView\"", StringComparison.Ordinal)
            && updateIconXaml.Contains("x:Name=\"WarningView\"", StringComparison.Ordinal)
            && updateIconXaml.Contains("UpdateWarningIconInk", StringComparison.Ordinal)
            && updateIconXaml.Contains("M 12,7.5 V 13", StringComparison.Ordinal)
            && updateIconCode.Contains("public bool IsWarning", StringComparison.Ordinal)
            && File.ReadAllText(Path.Combine(root, "Theme", "Colors.xaml"))
                .Contains("<SolidColorBrush x:Key=\"UpdateWarningIconInk\" Color=\"#C2410C\"/>", StringComparison.Ordinal)
            && updatePresentation.Contains("Loc.T(\"Réessayer\", \"Retry\", \"重试\")", StringComparison.Ordinal)
            && updatePresentation.Contains("请检查网络连接后重试。", StringComparison.Ordinal)
            && updatePresentation.Contains("Check your connection and try again.", StringComparison.Ordinal)
            && updatePresentation.Contains("Vérifiez votre connexion puis réessayez.", StringComparison.Ordinal)
            && !updatePresentation.Contains("暂时无法连接 GitHub", StringComparison.Ordinal));

        string startupService = File.ReadAllText(Path.Combine(root, "Services", "StartupManagerService.cs"));
        check("Startup registry and folder fallbacks use friendly product names with raw identifiers in tooltips",
            startupService.Contains("PackagedStartupTasks.FriendlyDisplayName(friendlyName) ?? friendlyName", StringComparison.Ordinal)
            && startupService.Contains("PackagedStartupTasks.FriendlyDisplayName(displayName) ?? displayName", StringComparison.Ordinal)
            && optimizationModels.Contains("Identifiant :", StringComparison.Ordinal)
            && optimizationModels.Contains("Package: ", StringComparison.Ordinal));

        string uninstallerXaml = File.ReadAllText(Path.Combine(root, "Views", "UninstallerView.xaml"));
        check("Uninstaller shows a compact top-right pending badge, tighter cards and cool-gray line glyphs",
            models.Contains("关联残留 {exact}", StringComparison.Ordinal)
            && models.Contains("待确认 {pending} 项", StringComparison.Ordinal)
            && models.Contains("项需手动确认的残留", StringComparison.Ordinal)
            && models.Contains("LeftoverConfirmTooltip", StringComparison.Ordinal)
            && models.Contains("LeftoverConfirmInk", StringComparison.Ordinal)
            && models.Contains("LeftoverConfirmBadgeFill", StringComparison.Ordinal)
            && models.Contains("LeftoverConfirmDot", StringComparison.Ordinal)
            && models.Contains("var counts = LeftoverCountsText;", StringComparison.Ordinal)
            && models.Contains("FallbackGlyph", StringComparison.Ordinal)
            && models.Contains("FallbackFontVisibility", StringComparison.Ordinal)
            && models.Contains("FallbackDatabaseVisibility", StringComparison.Ordinal)
            && models.Contains("DatabaseTokens", StringComparison.Ordinal)
            && models.Contains("CommandLineTokens", StringComparison.Ordinal)
            && !models.Contains("FallbackMonogramText", StringComparison.Ordinal)
            && uninstallerXaml.Contains("x:Name=\"LeftoverConfirmBadge\"", StringComparison.Ordinal)
            && uninstallerXaml.Contains("LeftoverConfirmVisibility", StringComparison.Ordinal)
            && uninstallerXaml.Contains("LeftoverConfirmBadgeBrush", StringComparison.Ordinal)
            && uninstallerXaml.Contains("LeftoverConfirmDotBrush", StringComparison.Ordinal)
            && uninstallerXaml.Contains("LeftoverConfirmTooltip", StringComparison.Ordinal)
            && uninstallerXaml.Contains("FontSize=\"11.5\"", StringComparison.Ordinal)
            && uninstallerXaml.Contains("Height=\"20\" VerticalAlignment=\"Center\" Padding=\"6,0\" CornerRadius=\"10\"", StringComparison.Ordinal)
            && uninstallerXaml.Contains("MinHeight=\"80\"", StringComparison.Ordinal)
            && uninstallerXaml.Contains("Margin=\"0,24,0,6\"", StringComparison.Ordinal)
            && !uninstallerXaml.Contains("LeftoverRelatedText", StringComparison.Ordinal)
            && uninstallerXaml.Contains("FallbackGlyph", StringComparison.Ordinal)
            && uninstallerXaml.Contains("FallbackDatabaseVisibility", StringComparison.Ordinal)
            && !uninstallerXaml.Contains("FallbackMonogramText", StringComparison.Ordinal)
            && uninstallerXaml.Contains("Orientation=\"Horizontal\" Spacing=\"4\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Top\"", StringComparison.Ordinal)
            && uninstallerXaml.Contains("ItemHeight=\"150\"", StringComparison.Ordinal)
            && viewCode.Contains("AppsGridSlotHeight = 150", StringComparison.Ordinal)
            && !viewCode.Contains("UpdateActionToolbarMetrics", StringComparison.Ordinal)
            && viewCode.Contains("HeaderActions => HeaderActionsPanel", StringComparison.Ordinal)
            && uninstallerXaml.Contains("x:Name=\"DetachedHeaderActions\"", StringComparison.Ordinal)
            && uninstallerXaml.Contains("x:Name=\"HeaderActionsPanel\"", StringComparison.Ordinal)
            && uninstallerXaml.IndexOf("x:Name=\"SelectAllCheck\"", StringComparison.Ordinal)
                > uninstallerXaml.IndexOf("x:Name=\"TabWell\"", StringComparison.Ordinal)
            && File.ReadAllText(Path.Combine(root, "Theme", "Colors.xaml"))
                .Contains("<SolidColorBrush x:Key=\"LeftoverConfirmBadgeFill\" Color=\"#FEF9EC\"/>", StringComparison.Ordinal)
            && File.ReadAllText(Path.Combine(root, "Theme", "Colors.xaml"))
                .Contains("<SolidColorBrush x:Key=\"LeftoverConfirmDot\" Color=\"#B45309\"/>", StringComparison.Ordinal)
            && File.ReadAllText(Path.Combine(root, "Theme", "Colors.xaml"))
                .Contains("<SolidColorBrush x:Key=\"LeftoverConfirmInk\" Color=\"#475569\"/>", StringComparison.Ordinal));
        check("Uninstaller rows regroup header delete controls, tabs alone, then drive/scan/select-all and sort/search/view",
            uninstallerXaml.Contains("x:Name=\"DeleteActionsPanel\"", StringComparison.Ordinal)
            && uninstallerXaml.Contains("x:Name=\"ActionToolbar\"", StringComparison.Ordinal)
            && uninstallerXaml.Contains("x:Name=\"ListToolbar\"", StringComparison.Ordinal) == false
            && uninstallerXaml.IndexOf("x:Name=\"HeaderActionsPanel\"", StringComparison.Ordinal)
                < uninstallerXaml.IndexOf("x:Name=\"DeleteActionsPanel\"", StringComparison.Ordinal)
            && uninstallerXaml.IndexOf("x:Name=\"ScanBtn\"", StringComparison.Ordinal)
                < uninstallerXaml.IndexOf("x:Name=\"DetachedHeaderActions\"", StringComparison.Ordinal)
            && uninstallerXaml.Contains("x:Name=\"TxtDeleteMethod\" Text=\"Mode de suppression\" FontSize=\"12\" Foreground=\"{ThemeResource BodySecondary}\"", StringComparison.Ordinal)
            && uninstallerXaml.Contains("x:Name=\"ScanBtn\" Content=\"Analyser\" Role=\"Ink\" Height=\"32\" CornerRadius=\"8\"", StringComparison.Ordinal)
            && uninstallerXaml.Contains("x:Name=\"SelectAllCheck\" Margin=\"4,0,0,0\"", StringComparison.Ordinal)
            && uninstallerXaml.Contains("PlaceholderText=\"Rechercher une application...\"", StringComparison.Ordinal)
            && viewCode.Contains("Loc.T(\"Rechercher une application...\", \"Search apps...\", \"搜索应用...\")", StringComparison.Ordinal)
            && viewCode.Contains("CategoryTabSelectedInk", StringComparison.Ordinal)
            && viewCode.Contains("Store.IsUninstallGridView ? \"HeadingInk\" : \"InfoIconInk\"", StringComparison.Ordinal)
            && viewCode.Contains("!Store.IsUninstallGridView ? \"HeadingInk\" : \"InfoIconInk\"", StringComparison.Ordinal)
            && uninstallerXaml.IndexOf("x:Name=\"ActionToolbar\"", StringComparison.Ordinal)
                < uninstallerXaml.IndexOf("x:Name=\"TabWell\"", StringComparison.Ordinal)
            && uninstallerXaml.IndexOf("x:Name=\"TabWell\"", StringComparison.Ordinal)
                < uninstallerXaml.IndexOf("x:Name=\"ScopeBar\"", StringComparison.Ordinal)
            && uninstallerXaml.IndexOf("x:Name=\"ScopeBar\"", StringComparison.Ordinal)
                < uninstallerXaml.IndexOf("x:Name=\"ScanBtn\"", StringComparison.Ordinal)
            && uninstallerXaml.IndexOf("x:Name=\"ScanBtn\"", StringComparison.Ordinal)
                < uninstallerXaml.IndexOf("x:Name=\"SelectAllCheck\"", StringComparison.Ordinal)
            && uninstallerXaml.IndexOf("x:Name=\"SelectAllCheck\"", StringComparison.Ordinal)
                < uninstallerXaml.IndexOf("x:Name=\"SortCombo\"", StringComparison.Ordinal)
            && uninstallerXaml.IndexOf("x:Name=\"SortCombo\"", StringComparison.Ordinal)
                < uninstallerXaml.IndexOf("x:Name=\"SearchBox\"", StringComparison.Ordinal)
            && uninstallerXaml.IndexOf("x:Name=\"SearchBox\"", StringComparison.Ordinal)
                < uninstallerXaml.IndexOf("x:Name=\"ViewSwitcher\"", StringComparison.Ordinal)
            && !uninstallerXaml.Contains("SizeChanged=\"OnActionToolbarSizeChanged\"", StringComparison.Ordinal)
            && !viewCode.Contains("UpdateActionToolbarMetrics", StringComparison.Ordinal)
            && !viewCode.Contains("DeleteActionsPanel.SizeChanged", StringComparison.Ordinal));

        string oneDriveXaml = File.ReadAllText(Path.Combine(root, "Views", "OneDriveView.xaml"));
        string oneDriveCode = File.ReadAllText(Path.Combine(root, "Views", "OneDriveView.xaml.cs"));
        string themeBrushes = File.ReadAllText(Path.Combine(root, "Theme", "ThemeBrushes.cs"));
        check("OneDrive distinguishes not-scanned and scanned-empty states, strengthens zero-count ink and highlights the selected card in blue",
            oneDriveXaml.Contains("x:Name=\"HeaderActionsPanel\"", StringComparison.Ordinal)
            && oneDriveXaml.Contains("x:Name=\"ListToolbar\"", StringComparison.Ordinal)
            && oneDriveXaml.Contains("Role=\"Ink\"", StringComparison.Ordinal)
            && oneDriveXaml.Contains("Padding=\"24,10,24,12\"", StringComparison.Ordinal)
            && oneDriveCode.Contains("HeaderActions => HeaderActionsPanel", StringComparison.Ordinal)
            && oneDriveCode.Contains("ListToolbar.Visibility", StringComparison.Ordinal)
            && oneDriveCode.Contains("BatchActions.Visibility", StringComparison.Ordinal)
            && oneDriveCode.Contains("尚未扫描 OneDrive", StringComparison.Ordinal)
            && oneDriveCode.Contains("点击右上角「扫描」检查本机 OneDrive 文件。", StringComparison.Ordinal)
            && oneDriveCode.Contains("未找到 OneDrive 文件", StringComparison.Ordinal)
            && oneDriveCode.Contains("当前磁盘没有可清理的 OneDrive 文件", StringComparison.Ordinal)
            && !oneDriveCode.Contains("当前磁盘范围下暂无可清理的 OneDrive 文件。", StringComparison.Ordinal)
            && oneDriveCode.Contains("block.Foreground = ThemeBrushes.Get(this, \"BodySecondary\")", StringComparison.Ordinal)
            && !oneDriveCode.Contains("ZeroCountInk", StringComparison.Ordinal)
            && oneDriveCode.Contains("ThemeBrushes.Get(this, \"OneDriveCardSelectedBorder\")", StringComparison.Ordinal)
            && oneDriveCode.Contains("ThemeBrushes.Get(this, \"OneDriveCardSelectedFill\")", StringComparison.Ordinal)
            && oneDriveCode.Contains("card.BorderThickness = new Thickness(active ? 1.5 : 1);", StringComparison.Ordinal)
            && themeBrushes.Contains("[\"OneDriveCardSelectedBorder\"] = (0x3B82F6,", StringComparison.Ordinal)
            && themeBrushes.Contains("[\"OneDriveCardSelectedFill\"] = (0xF8FBFF,", StringComparison.Ordinal)
            && !oneDriveCode.Contains("点击上方「扫描」检查本机 OneDrive 文件。", StringComparison.Ordinal)
            && !oneDriveCode.Contains("扫描或切换筛选条件", StringComparison.Ordinal));

        string[] cleanupViews = ["AppCachesView", "DevToolsView", "LargeFilesView", "OneDriveView", "UninstallerView"];
        check("Five cleanup subpages use the shared delete-mode ComboBox without the old LiquidSelection host",
            cleanupViews.All(name =>
            {
                string xaml = File.ReadAllText(Path.Combine(root, "Views", name + ".xaml"));
                string code = File.ReadAllText(Path.Combine(root, "Views", name + ".xaml.cs"));
                return xaml.Contains("x:Name=\"ModeCombo\"", StringComparison.Ordinal)
                    && xaml.Contains("x:Name=\"ModeRecycleItem\"", StringComparison.Ordinal)
                    && xaml.Contains("x:Name=\"ModePermanentItem\"", StringComparison.Ordinal)
                    && code.Contains("new CleanupModeComboController(ModeCombo, ModeRecycleItem, ModePermanentItem)", StringComparison.Ordinal)
                    && !xaml.Contains("ModeSwitchHostElement", StringComparison.Ordinal);
            }));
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
