using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

internal static class SafeModeTests
{
    public static void Run(Action<string, bool> check)
    {
        var originalLanguage = Loc.CurrentLanguage;
        try
        {
            Loc.SetLanguage("zh");
            using var sandbox = new Sandbox();
            CheckPlannerAllowlist(check, sandbox);
            CheckApprovalConsumptionAndSwitch(check, sandbox);
            CheckEdgeRecheckBeforeExecution(check, sandbox);
            CheckCleanableCapacitySizing(check, sandbox);
            CheckLargeTargetPlannerCounts(check, sandbox);
            CheckRecycleErrorLocalization(check);
            CheckCarefulNeverPermanent(check);
            CheckResultCtaAndHistoryIsolation(check);
            CheckAccountingPermanentWording(check);
            CheckThreeLanguageCopy(check);
        }
        finally
        {
            Loc.SetLanguage(originalLanguage);
        }
    }

    private static void CheckPlannerAllowlist(Action<string, bool> check, Sandbox sandbox)
    {
        var scope = new PathScope([Path.GetPathRoot(sandbox.Root)!]);
        var version = PermanentPolicy.CategoryVersion;
        var chrome = new PermanentCacheInput(Entry("chrome"), [sandbox.ChromeDir], "Chrome", 2048);
        var edge = new PermanentCacheInput(Entry("edge"), [sandbox.EdgeDir], "Edge", 512);
        var slack = new PermanentCacheInput(Entry("slack"), [sandbox.SlackCacheDir, sandbox.SlackStorageDir], "Slack", 400);
        var npm = new PermanentDevInput("dev-npm", "npm", SafetyLevel.Safe, PermanentSection.DevGlobalCache, [sandbox.NpmDir], 1024);
        var forbiddenCaches = new[]
        {
            new PermanentCacheInput(Entry("user-temp", mode: "contents"), [Path.Combine(sandbox.Root, "temp")], "user-temp", 1),
            new PermanentCacheInput(Entry("inet-cache", mode: "contents"), [Path.Combine(sandbox.Root, "inet")], "inet-cache", 1),
            new PermanentCacheInput(Entry("crash-dumps", mode: "contents"), [Path.Combine(sandbox.Root, "crash")], "crash-dumps", 1),
            new PermanentCacheInput(Entry("wer-reports", mode: "contents"), [Path.Combine(sandbox.Root, "wer")], "wer-reports", 1),
            new PermanentCacheInput(Entry("ubisoft"), [Path.Combine(sandbox.Root, "ubisoft")], "ubisoft", 1),
            new PermanentCacheInput(Entry("telegram-temp"), [Path.Combine(sandbox.Root, "telegram")], "telegram-temp", 1),
            new PermanentCacheInput(Entry("electron-updaters"), [Path.Combine(sandbox.Root, "electron")], "electron-updaters", 1),
            new PermanentCacheInput(Entry("directx-shader-cache", manual: true, mode: "contents"),
                [Path.Combine(sandbox.Root, "d3d")], "directx-shader-cache", 1),
            new PermanentCacheInput(Entry("gpu-driver-cache", manual: true, mode: "contents"),
                [Path.Combine(sandbox.Root, "gpu")], "gpu-driver-cache", 1),
            new PermanentCacheInput(Entry("spotify", tag: "medium"), [Path.Combine(sandbox.Root, "spotify")], "spotify", 1),
            new PermanentCacheInput(Entry("windows-temp", tag: "medium", mode: "contents"),
                [Path.Combine(sandbox.Root, "wintemp")], "windows-temp", 1),
            new PermanentCacheInput(Entry("davinci-resolve", tag: "medium"), [Path.Combine(sandbox.Root, "resolve")], "davinci-resolve", 1),
        };
        var forbiddenDev = new[]
        {
            new PermanentDevInput("dev-pnpm", "pnpm", SafetyLevel.Safe, PermanentSection.DevGlobalCache,
                [Path.Combine(sandbox.Local, "pnpm", "store")], 1),
            new PermanentDevInput("dev-playwright", "playwright", SafetyLevel.Safe, PermanentSection.DevGlobalCache,
                [Path.Combine(sandbox.Local, "ms-playwright")], 1),
            new PermanentDevInput("dev-npm", "npm project artifact", SafetyLevel.Safe, PermanentSection.DevProjectArtifact,
                [sandbox.NpmDir], 1),
        };

        var prepared = PermanentCleanPlanner.Build(
            CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe, 11, scope, version, EdgeIdleState.Idle,
            [chrome, edge, slack, .. forbiddenCaches],
            [npm, .. forbiddenDev]);
        var targetPaths = prepared.Targets.Select(target => target.TargetPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        check("Safe mode plan includes only the evaluated positive allowlist targets",
            prepared.HasTargets
            && targetPaths.SetEquals([sandbox.ChromeDir, sandbox.EdgeDir, sandbox.SlackCacheDir, sandbox.NpmDir]));
        check("Safe mode plan never includes forbidden cache targets",
            forbiddenCaches.All(item => prepared.Targets.All(target =>
                !targetPaths.Contains(PathScope.Normalize(item.Paths[0])!))));
        check("Safe mode plan denies user-temp, inet-cache, dev-pnpm, Playwright and project artifact inputs",
            prepared.Denied.Any(item => item.Title == "npm project artifact" && item.Reason == PermanentSkipReason.OnlyCarefulMode)
            && prepared.Denied.Any(item => item.Title == "user-temp" && item.Reason == PermanentSkipReason.OnlyCarefulMode)
            && prepared.Denied.Any(item => item.Title == "inet-cache" && item.Reason == PermanentSkipReason.OnlyCarefulMode)
            && prepared.Denied.Any(item => item.Title == "pnpm" && item.Reason == PermanentSkipReason.OnlyCarefulMode)
            && prepared.Denied.Any(item => item.Title == "playwright" && item.Reason == PermanentSkipReason.OnlyCarefulMode));
        check("Safe mode plan denies medium and manual-only entries as manual/check-first",
            prepared.Denied.Any(item => item.Title == "spotify" && item.Reason == PermanentSkipReason.ManualOrCheckFirst)
            && prepared.Denied.Any(item => item.Title == "directx-shader-cache" && item.Reason == PermanentSkipReason.ManualOrCheckFirst)
            && prepared.Denied.Any(item => item.Title == "windows-temp" && item.Reason == PermanentSkipReason.ManualOrCheckFirst));
        check("Safe mode plan skips the excluded Slack subpath with an explicit reason",
            prepared.Denied.Any(item => item.Path == sandbox.SlackStorageDir
                && item.Reason == PermanentSkipReason.ExcludedSubpath));
        check("Safe mode plan reports inspected whitelist sizes and file counts",
            prepared.LogicalBytes == 2048 + 512 + 300 + 1024 && prepared.FileCount == 4);
        var mergedDenied = PermanentCleanPlanner.IncludeDenied(
            new CleanOutcome(0, 0, [], [], Action: CleanAction.PermanentDelete), prepared.Denied);
        check("Preparation-denied items feed the independent skipped accounting",
            mergedDenied.SkippedCount == prepared.Denied.Count && (mergedDenied.FailedCount ?? 0) == 0
            && mergedDenied.Failures.Count == prepared.Denied.Count
            && mergedDenied.Failures.Any(f => f.SourceName == "user-temp" && f.Kind == CleanFailureKind.Skipped)
            && mergedDenied.Failures.Any(f => f.SourceName == "Slack"
                && f.RetentionReason == CleanRetentionReason.ProtectedLocation));
        var deniedOnly = PermanentCleanPlanner.Build(
            CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe, 11, scope, version, EdgeIdleState.Idle,
            [new PermanentCacheInput(Entry("user-temp", mode: "contents"), [Path.Combine(sandbox.Root, "temp")], "user-temp", 1)],
            [new PermanentDevInput("dev-pnpm", "pnpm", SafetyLevel.Safe, PermanentSection.DevGlobalCache,
                [Path.Combine(sandbox.Local, "pnpm", "store")], 1)]);
        check("A plan with only denied items has zero executable targets and records every reason",
            !deniedOnly.HasTargets && deniedOnly.Denied.Count == 2
            && deniedOnly.Denied.Any(item => item.Title == "user-temp" && item.Reason == PermanentSkipReason.OnlyCarefulMode)
            && deniedOnly.Denied.Any(item => item.Title == "pnpm" && item.Reason == PermanentSkipReason.OnlyCarefulMode));

        var edgeRunning = PermanentCleanPlanner.Build(
            CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe, 11, scope, version, EdgeIdleState.Running,
            [edge, chrome], [npm]);
        check("Running Edge excludes its cache from the safe plan while other allowlisted targets remain",
            edgeRunning.Targets.All(target => target.Id != "edge")
            && edgeRunning.Targets.Any(target => target.Id == "chrome")
            && edgeRunning.Targets.Any(target => target.Id == "dev-npm")
            && edgeRunning.Denied.Any(item => item.Title == "Edge" && item.Reason == PermanentSkipReason.EdgeRunning));
        var edgeUnknown = PermanentCleanPlanner.Build(
            CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe, 11, scope, version, EdgeIdleState.Unknown, [edge]);
        check("Unknown Edge idle state excludes its cache with an explicit reason",
            !edgeUnknown.HasTargets
            && edgeUnknown.Denied.Any(item => item.Reason == PermanentSkipReason.EdgeUnknown));

        var carefulPlan = PermanentCleanPlanner.Build(
            CleanupOrigin.InteractiveAppCaches, CleanupMode.Careful, 11, scope, version, EdgeIdleState.Idle,
            [chrome], [npm]);
        check("Careful mode builds no permanent targets at all", !carefulPlan.HasTargets);
        var isolatedPlan = PermanentCleanPlanner.Build(
            CleanupOrigin.TrayQuickClean, CleanupMode.Safe, 11, scope, version, EdgeIdleState.Idle,
            [chrome], [npm]);
        check("Non-interactive entry points never build permanent targets in Safe mode", !isolatedPlan.HasTargets);
        var wrongVersion = PermanentCleanPlanner.Build(
            CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe, 11, scope, version + 1, EdgeIdleState.Idle,
            [chrome], [npm]);
        check("A category version mismatch builds no permanent targets", !wrongVersion.HasTargets);
        var excludedScope = new PathScope(scope.Roots, [sandbox.ChromeDir]);
        var excludedPlan = PermanentCleanPlanner.Build(
            CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe, 11, excludedScope, version, EdgeIdleState.Idle,
            [chrome, edge], [npm]);
        check("An excluded target is denied by the active scope snapshot",
            excludedPlan.Targets.All(target => !target.TargetPath.Equals(sandbox.ChromeDir, StringComparison.OrdinalIgnoreCase))
            && excludedPlan.Targets.Any(target => target.TargetPath.Equals(sandbox.EdgeDir, StringComparison.OrdinalIgnoreCase)));
    }

    private static void CheckApprovalConsumptionAndSwitch(Action<string, bool> check, Sandbox sandbox)
    {
        var scope = new PathScope([Path.GetPathRoot(sandbox.Root)!]);
        var version = PermanentPolicy.CategoryVersion;
        var chrome = new PermanentCacheInput(Entry("chrome"), [sandbox.ChromeDir], "Chrome", 2048);

        var preparation = PermanentCleanPlanner.Build(
            CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe, 7, scope, version, EdgeIdleState.Idle, [chrome]);
        check("Safe preparation captures one whitelisted permanent target",
            preparation.Targets.Count == 1
            && preparation.Targets[0].TargetPath.Equals(sandbox.ChromeDir, StringComparison.OrdinalIgnoreCase)
            && preparation.Denied.Count == 0);
        check("ApproveAll refuses mode revision, category version, scope, exclusion and Edge mismatches",
            PermanentCleanPlanner.ApproveAll(preparation, 8, scope, version, EdgeIdleState.Idle) is null
            && PermanentCleanPlanner.ApproveAll(preparation, 7, scope, version + 1, EdgeIdleState.Idle) is null
            && PermanentCleanPlanner.ApproveAll(preparation, 7, new PathScope(scope.Roots, [sandbox.ChromeDir]), version, EdgeIdleState.Idle) is null
            && PermanentCleanPlanner.ApproveAll(preparation, 7, scope, version, EdgeIdleState.Running) is null);
        var approved = PermanentCleanPlanner.ApproveAll(preparation, 7, scope, version, EdgeIdleState.Idle);
        check("ApproveAll issues one single-use plan bound to the inspected inventory",
            approved is { Count: 1 }
            && approved[0].Plan.SelectionFingerprint == PermanentPolicy.ComputeSelectionFingerprint(preparation.Targets[0].Candidate)
            && approved[0].Plan.InventoryFingerprint == preparation.Targets[0].Inventory.Fingerprint);
        var tampered = PermanentPolicy.Approve(
            preparation.Targets[0].Candidate, preparation.Targets[0].Intent, "tampered",
            preparation.Targets[0].Inventory.Fingerprint);
        check("Approval requires the exact pre-confirmation selection fingerprint", tampered is null);

        var plan = approved![0];
        var first = PermanentDeleter.Execute(plan.Plan, plan.Target.Inventory, plan.State);
        check("Approved plan deletes the white-listed target once",
            first.DeletedCount == 1 && first.DeletedBytes == 2048
            && !first.AuthorizationRejected && !first.MayBePartial
            && !File.Exists(sandbox.ChromeFile));
        var mapped = PermanentCleanPlanner.ToCleanOutcome(plan.Target, first);
        check("Permanent outcome maps deleted count and logical bytes without recycle accounting",
            mapped.Action == CleanAction.PermanentDelete
            && mapped.DeletedCount == 1 && mapped.DeletedLogicalBytes == 2048
            && mapped.MovedCount == 0 && mapped.MovedEstimatedBytes == 0 && mapped.MovedPaths.Count == 0
            && mapped.SkippedCount == 0 && mapped.FailedCount == 0
            && !mapped.MayBePartial && !mapped.Cancelled);
        var replay = PermanentDeleter.Execute(plan.Plan, plan.Target.Inventory, plan.State);
        check("A consumed plan cannot be replayed even with the same state",
            replay.AuthorizationRejected && replay.DeletedCount == 0);

        Directory.CreateDirectory(sandbox.ChromeDir);
        File.WriteAllBytes(sandbox.ChromeFile, new byte[2048]);
        var switchPrep = PermanentCleanPlanner.Build(
            CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe, 9, scope, version, EdgeIdleState.Idle, [chrome]);
        var switchApproved = PermanentCleanPlanner.ApproveAll(switchPrep, 9, scope, version, EdgeIdleState.Idle)!;
        var switchedOutcome = PermanentDeleter.Execute(
            switchApproved[0].Plan, switchApproved[0].Target.Inventory,
            switchApproved[0].State with { ModeRevision = 10 });
        check("A mode switch after confirmation invalidates the approved permanent plan",
            switchedOutcome.AuthorizationRejected && switchedOutcome.DeletedCount == 0
            && File.Exists(sandbox.ChromeFile));

        var edgeInput = new PermanentCacheInput(Entry("edge"), [sandbox.EdgeDir], "Edge", 512);
        var edgePrep = PermanentCleanPlanner.Build(
            CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe, 12, scope, version, EdgeIdleState.Idle, [edgeInput]);
        var edgeApproved = PermanentCleanPlanner.ApproveAll(edgePrep, 12, scope, version, EdgeIdleState.Idle)!;
        var edgeOutcome = PermanentDeleter.Execute(
            edgeApproved[0].Plan, edgeApproved[0].Target.Inventory,
            edgeApproved[0].State with { EdgeIdleState = EdgeIdleState.Running });
        check("Edge becoming busy after confirmation rejects the approved Edge plan",
            edgeOutcome.AuthorizationRejected && File.Exists(sandbox.EdgeFile));
    }

    private static void CheckEdgeRecheckBeforeExecution(Action<string, bool> check, Sandbox sandbox)
    {
        var scope = new PathScope([Path.GetPathRoot(sandbox.Root)!]);
        var version = PermanentPolicy.CategoryVersion;
        Directory.CreateDirectory(sandbox.EdgeDir);
        File.WriteAllBytes(sandbox.EdgeFile, new byte[512]);
        var edgeInput = new PermanentCacheInput(Entry("edge"), [sandbox.EdgeDir], "Edge", 512);

        var runningPrep = PermanentCleanPlanner.Build(CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe,
            13, scope, version, EdgeIdleState.Idle, [edgeInput]);
        var runningApproved = PermanentCleanPlanner.ApproveAll(runningPrep, 13, scope, version, EdgeIdleState.Idle)!;
        var running = PermanentDeleter.ExecuteBatch(runningApproved, new CleanProgress(0), CancellationToken.None,
            () => EdgeIdleState.Running);
        check("Edge starting after approval and before execution rejects the Edge target with zero files deleted",
            running.DeletedCount == 0 && running.DeletedLogicalBytes == 0 && File.Exists(sandbox.EdgeFile)
            && running.SkippedCount == 1
            && running.Failures.Any(f => f.SourceKey == "edge" && f.Kind == CleanFailureKind.AppInUseSkipped
                && f.RetentionReason == CleanRetentionReason.InUse));

        var unknownPrep = PermanentCleanPlanner.Build(CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe,
            14, scope, version, EdgeIdleState.Idle, [edgeInput]);
        var unknownApproved = PermanentCleanPlanner.ApproveAll(unknownPrep, 14, scope, version, EdgeIdleState.Idle)!;
        var unknown = PermanentDeleter.ExecuteBatch(unknownApproved, new CleanProgress(0), CancellationToken.None,
            () => EdgeIdleState.Unknown);
        check("Edge state becoming Unknown after approval and before execution rejects the Edge target with zero files deleted",
            unknown.DeletedCount == 0 && File.Exists(sandbox.EdgeFile) && unknown.SkippedCount == 1
            && unknown.Failures.Any(f => f.SourceKey == "edge" && f.Kind == CleanFailureKind.UnverifiedSkipped
                && f.RetentionReason == CleanRetentionReason.Unverified));

        var idlePrep = PermanentCleanPlanner.Build(CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe,
            15, scope, version, EdgeIdleState.Idle, [edgeInput]);
        var idleApproved = PermanentCleanPlanner.ApproveAll(idlePrep, 15, scope, version, EdgeIdleState.Idle)!;
        var idle = PermanentDeleter.ExecuteBatch(idleApproved, new CleanProgress(0), CancellationToken.None,
            () => EdgeIdleState.Idle);
        check("Edge confirmed idle at execution consumes the plan and deletes the allowlisted target once",
            idle.DeletedCount == 1 && !File.Exists(sandbox.EdgeFile) && idle.SkippedCount == 0);
    }

    private static void CheckCleanableCapacitySizing(Action<string, bool> check, Sandbox sandbox)
    {
        var scope = new PathScope([Path.GetPathRoot(sandbox.Root)!]);
        var intent = new PermanentIntent(CleanupOrigin.InteractiveCleanHome, CleanupMode.Safe, 5, scope,
            PermanentPolicy.CategoryVersion, EdgeIdleState.Idle);
        var slackCache = Path.Combine(sandbox.Roaming, "Slack", "Cache");
        var slackStorage = Path.Combine(sandbox.Roaming, "Slack", "Service Worker", "CacheStorage");
        var slackTargets = new[] { new CleanupTargetSize(slackCache, 300), new CleanupTargetSize(slackStorage, 100) };
        var slackSafe = PermanentCleanPlanner.CacheRowCleanableBytes(
            Entry("slack"), [slackCache, slackStorage], slackTargets, 400, CleanupMode.Safe, intent);
        var slackCareful = PermanentCleanPlanner.CacheRowCleanableBytes(
            Entry("slack"), [slackCache, slackStorage], slackTargets, 400, CleanupMode.Careful, null);
        var tempPath = Path.Combine(sandbox.Root, "temp-cache");
        var tempTargets = new[] { new CleanupTargetSize(tempPath, 900) };
        var tempSafe = PermanentCleanPlanner.CacheRowCleanableBytes(
            Entry("user-temp", mode: "contents"), [tempPath], tempTargets, 900, CleanupMode.Safe, intent);
        var tempCareful = PermanentCleanPlanner.CacheRowCleanableBytes(
            Entry("user-temp", mode: "contents"), [tempPath], tempTargets, 900, CleanupMode.Careful, null);
        var edgeTargets = new[] { new CleanupTargetSize(sandbox.EdgeDir, 512) };
        var edgeIdle = PermanentCleanPlanner.CacheRowCleanableBytes(
            Entry("edge"), [sandbox.EdgeDir], edgeTargets, 512, CleanupMode.Safe, intent);
        var edgeRunning = PermanentCleanPlanner.CacheRowCleanableBytes(
            Entry("edge"), [sandbox.EdgeDir], edgeTargets, 512, CleanupMode.Safe,
            intent with { EdgeIdleState = EdgeIdleState.Running });
        check("Safe capacity excludes Slack CacheStorage, user-temp and running Edge while Careful keeps scanned rows",
            slackSafe == 300 && slackCareful == 400 && tempSafe == 0 && tempCareful == 900
            && edgeIdle == 512 && edgeRunning == 0);

        var nugetCache = Path.Combine(sandbox.Local, "NuGet", "v3-cache");
        var nugetScratch = Path.Combine(sandbox.Local, "Temp", "NuGetScratch");
        var nugetTargets = new[] { new CleanupTargetSize(nugetCache, 700), new CleanupTargetSize(nugetScratch, 300) };
        var nugetSafe = PermanentCleanPlanner.DevRowCleanableBytes("dev-nuget-http", SafetyLevel.Safe,
            PermanentSection.DevGlobalCache, [nugetCache, nugetScratch], nugetTargets, 1000, CleanupMode.Safe, intent);
        var nugetCareful = PermanentCleanPlanner.DevRowCleanableBytes("dev-nuget-http", SafetyLevel.Safe,
            PermanentSection.DevGlobalCache, [nugetCache, nugetScratch], nugetTargets, 1000, CleanupMode.Careful, null);
        var gradleCache = Path.Combine(sandbox.Home, ".gradle", "caches");
        var gradleDaemon = Path.Combine(sandbox.Home, ".gradle", "daemon");
        var gradleTargets = new[] { new CleanupTargetSize(gradleCache, 600), new CleanupTargetSize(gradleDaemon, 200) };
        var gradleSafe = PermanentCleanPlanner.DevRowCleanableBytes("dev-gradle", SafetyLevel.Safe,
            PermanentSection.DevGlobalCache, [gradleCache, gradleDaemon], gradleTargets, 800, CleanupMode.Safe, intent);
        var vscodeData = Path.Combine(sandbox.Roaming, "Code", "CachedData");
        var vscodeVsix = Path.Combine(sandbox.Roaming, "Code", "CachedExtensionVSIXs");
        var vscodeTargets = new[] { new CleanupTargetSize(vscodeData, 500), new CleanupTargetSize(vscodeVsix, 300) };
        var vscodeSafe = PermanentCleanPlanner.DevRowCleanableBytes("dev-vscode", SafetyLevel.Safe,
            PermanentSection.DevGlobalCache, [vscodeData, vscodeVsix], vscodeTargets, 800, CleanupMode.Safe, intent);
        var pnpmStore = Path.Combine(sandbox.Local, "pnpm", "store");
        var pnpmTargets = new[] { new CleanupTargetSize(pnpmStore, 300) };
        var pnpmSafe = PermanentCleanPlanner.DevRowCleanableBytes("dev-pnpm", SafetyLevel.Safe,
            PermanentSection.DevGlobalCache, [pnpmStore], pnpmTargets, 300, CleanupMode.Safe, intent);
        var pnpmCareful = PermanentCleanPlanner.DevRowCleanableBytes("dev-pnpm", SafetyLevel.Safe,
            PermanentSection.DevGlobalCache, [pnpmStore], pnpmTargets, 300, CleanupMode.Careful, null);
        check("Safe dev capacity excludes NuGetScratch, Gradle daemon, CachedExtensionVSIXs and dev-pnpm; Careful keeps scanned totals",
            nugetSafe == 700 && nugetCareful == 1000 && gradleSafe == 600 && vscodeSafe == 500
            && pnpmSafe == 0 && pnpmCareful == 300);
    }

    private static void CheckLargeTargetPlannerCounts(Action<string, bool> check, Sandbox sandbox)
    {
        var scope = new PathScope([Path.GetPathRoot(sandbox.Root)!]);
        var version = PermanentPolicy.CategoryVersion;
        var paths = new List<string>();
        for (int i = 0; i < 32; i++)
        {
            var dir = Path.Combine(sandbox.Local, "Google", "Chrome", "User Data", $"Profile{i}", "Cache");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "cache.bin"), new byte[100]);
            paths.Add(dir);
        }
        var prepared = PermanentCleanPlanner.Build(CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe, 31, scope,
            version, EdgeIdleState.Idle, [new PermanentCacheInput(Entry("chrome"), paths, "Chrome", 3200)]);
        check("A 32-target Safe preparation keeps every allowlisted target without truncation",
            prepared.Targets.Count == 32 && prepared.Targets.Select(t => t.TargetPath).Distinct().Count() == 32);

        var deniedInputs = Enumerable.Range(0, 32)
            .Select(i => new PermanentCacheInput(Entry("spotify", tag: "medium"),
                [Path.Combine(sandbox.Root, $"denied-{i}")], $"Denied {i}", 1))
            .ToArray();
        var deniedOnly = PermanentCleanPlanner.Build(CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe, 31, scope,
            version, EdgeIdleState.Idle, deniedInputs);
        check("A 32-item denied-only preparation has zero executable targets and keeps all skipped items",
            deniedOnly.Targets.Count == 0 && !deniedOnly.HasTargets && deniedOnly.Denied.Count == 32
            && deniedOnly.Denied.All(item => item.Reason == PermanentSkipReason.ManualOrCheckFirst));
    }

    private static void CheckRecycleErrorLocalization(Action<string, bool> check)
    {
        var failure = new CleanFailure(@"C:\fixture\cache", "diagnostic", CleanFailureKind.MoveError,
            unchecked((int)0x80070005), SourceName: "Chrome", SourceKey: "chrome", IsCache: true,
            RecycleError: CarefulRecycleError.RecycleBinDisabled);
        Loc.SetLanguage("en");
        string en = CleanResultText.Detail(failure);
        Loc.SetLanguage("fr");
        string fr = CleanResultText.Detail(failure);
        Loc.SetLanguage("zh");
        string zh = CleanResultText.Detail(failure);
        check("Recycle Bin refusal details are localized in en/fr/zh without CJK in English or French",
            en.Contains("Recycle Bin is disabled") && !HasCjk(en)
            && fr.Contains("Corbeille désactivée") && !HasCjk(fr) && fr != en
            && zh.Contains("回收站已禁用") && HasCjk(zh) && zh != en && zh != fr);
        var full = failure with { RecycleError = CarefulRecycleError.RecycleBinCapacityExceeded };
        Loc.SetLanguage("fr");
        string fullFr = CleanResultText.Detail(full);
        check("French full Recycle Bin detail is idiomatic and contains no CJK",
            fullFr.Contains("Corbeille pleine") && !HasCjk(fullFr));
        Loc.SetLanguage("zh");
    }

    private static void CheckCarefulNeverPermanent(Action<string, bool> check)
    {
        CleanupOrigin[] allOrigins = Enum.GetValues<CleanupOrigin>();
        check("Careful mode resolves every origin to the Recycle Bin, never permanent deletion",
            allOrigins.All(origin =>
                CleanupEntryPointPolicy.ResolveDisposition(origin, CleanupMode.Careful) == CleanupDisposition.RecycleBin
                && !CleanupEntryPointPolicy.AllowsPermanentDeletion(origin, CleanupMode.Careful)));
        check("Isolated entry points remain recycle-only even in Safe mode",
            new[] { CleanupOrigin.TrayQuickClean, CleanupOrigin.OnboardingQuickClean, CleanupOrigin.ScheduledClean, CleanupOrigin.Unknown }
                .All(origin => CleanupEntryPointPolicy.ResolveDisposition(origin, CleanupMode.Safe) == CleanupDisposition.RecycleBin));

        var root = FindRepoRoot();
        check("Repository root was located for safe-mode structural checks", root is not null);
        if (root is null) return;
        var cleaning = File.ReadAllText(Path.Combine(root, "ViewModels", "PurgeStore+Cleaning.cs"));
        var safeClean = File.ReadAllText(Path.Combine(root, "ViewModels", "PurgeStore+SafeClean.cs"));
        var fileDeleter = File.ReadAllText(Path.Combine(root, "Services", "FileDeleter.cs"));
        var uninstall = File.ReadAllText(Path.Combine(root, "ViewModels", "PurgeStore+Uninstall.cs"));
        var system = File.ReadAllText(Path.Combine(root, "Services", "SystemIntegration.cs"));
        var adapter = File.ReadAllText(Path.Combine(root, "Services", "CarefulRecycleAdapter.cs"));
        check("Recycle flows route through the fail-closed adapter with no permanent fallback",
            cleaning.Contains("carefulRecycle: true")
            && !cleaning.Contains("PermanentDeleter", StringComparison.Ordinal)
            && !cleaning.Contains("PermanentPolicy.Approve", StringComparison.Ordinal)
            && uninstall.Contains("CarefulRecycle: true")
            && !uninstall.Contains("PermanentDeleter", StringComparison.Ordinal)
            && system.Contains("carefulRecycle: true")
            && !system.Contains("PermanentDeleter", StringComparison.Ordinal)
            && !fileDeleter.Contains("PermanentDeleter", StringComparison.Ordinal)
            && !adapter.Contains("PermanentDeleter", StringComparison.Ordinal));
        check("Permanent store paths are gated on Safe mode and only use the planner/deleter chain",
            safeClean.Contains("Mode != CleanupMode.Safe")
            && safeClean.Contains("PermanentCleanPlanner.Build")
            && safeClean.Contains("PermanentCleanPlanner.ApproveAll")
            && safeClean.Contains("PermanentDeleter.Execute")
            && cleaning.Contains("if (Mode == CleanupMode.Safe) return Task.FromResult<CleanOutcome?>(null);"));
    }

    private static void CheckResultCtaAndHistoryIsolation(Action<string, bool> check)
    {
        var measuredA = new VolumeSpaceDelta(@"C:\", @"\\?\Volume{a}\", 1, 1000, 2000);
        var measuredB = new VolumeSpaceDelta(@"D:\", @"\\?\Volume{b}\", 2, 1000, 2000);
        var unlocated = new VolumeSpaceDelta("Opera", "", 0, null, null);
        var cleanedA = new CleanVolumeIdentity(@"C:\", @"\\?\Volume{a}\", 1);
        var cleanedB = new CleanVolumeIdentity(@"D:\", @"\\?\Volume{b}\", 2);
        var recycle = new CleanOutcome(2000, 2, ["a", "b"], [], Action: CleanAction.RecycleBin,
            MovedEstimatedBytes: 2000, Volumes: [measuredA, measuredB, unlocated, measuredA],
            CleanedVolumes: [cleanedA, cleanedB]);
        check("Result CTA roots come only from that outcome's verified cleaned volumes and are normalized/distinct",
            CleanResultCta.ResultRoots(recycle).SequenceEqual([@"C:\", @"D:\"]));
        check("Result CTA excludes unlocated labels, empty GUID volumes and non-root paths",
            CleanResultCta.ResultRoots(new CleanOutcome(10, 1, [], [], Action: CleanAction.RecycleBin,
                Volumes: [unlocated, new VolumeSpaceDelta(@"\\server\share\folder", "", 0, null, null)])).Count == 0
            && CleanResultCta.ResultRoots(new CleanOutcome(10, 1, ["a"], [], Action: CleanAction.RecycleBin,
                CleanedVolumes: [new CleanVolumeIdentity(@"C:\", "", 0)])).Count == 0
            && !CleanResultCta.ShouldShowEmptyButton(new CleanOutcome(10, 1, ["a"], [],
                Action: CleanAction.RecycleBin, CleanedVolumes: [new CleanVolumeIdentity(@"C:\", "", 0)]), CleanupMode.Careful));
        check("Result CTA is shown only for Careful recycle movement or partial uncertainty",
            CleanResultCta.ShowsRecoveryHint(recycle, CleanupMode.Careful)
            && CleanResultCta.ShouldShowEmptyButton(recycle, CleanupMode.Careful)
            && !CleanResultCta.ShowsRecoveryHint(recycle, CleanupMode.Safe)
            && !CleanResultCta.ShouldShowEmptyButton(recycle, CleanupMode.Safe)
            && !CleanResultCta.ShowsRecoveryHint(new CleanOutcome(0, 0, [], [], Action: CleanAction.RecycleBin), CleanupMode.Careful)
            && CleanResultCta.ShowsRecoveryHint(new CleanOutcome(0, 0, [], [
                new CleanFailure("x", "", CleanFailureKind.PartialMove, MayBePartial: true)],
                Action: CleanAction.RecycleBin), CleanupMode.Careful)
            && CleanResultCta.ShowsRecoveryHint(new CleanOutcome(0, 0, [], [], Action: CleanAction.RecycleBin,
                MayBePartial: true), CleanupMode.Careful)
            && !CleanResultCta.ShowsRecoveryHint(new CleanOutcome(0, 0, [], [], Action: CleanAction.PermanentDelete,
                DeletedCount: 2, Volumes: [measuredA]), CleanupMode.Careful)
            && !CleanResultCta.ShowsRecoveryHint(new CleanOutcome(0, 0, [], [], IsMaintenance: true,
                Action: CleanAction.Maintenance, Volumes: [measuredA]), CleanupMode.Careful)
            && !CleanResultCta.ShowsRecoveryHint(new CleanOutcome(0, 0, [], [], IsMixedUninstall: true,
                Action: CleanAction.Mixed, Volumes: [measuredA]), CleanupMode.Careful)
            && !CleanResultCta.ShouldShowEmptyButton(new CleanOutcome(10, 1, [], [],
                Action: CleanAction.RecycleBin, Volumes: [unlocated], CleanedVolumes: []), CleanupMode.Careful));
        check("Result CTA binds only to exactly the outcome roots, never ALL or a changed set",
            CleanResultCta.IsBoundToOutcome(recycle, [@"c:\", @"d:\"])
            && !CleanResultCta.IsBoundToOutcome(recycle, [@"C:\"])
            && !CleanResultCta.IsBoundToOutcome(recycle, [@"C:\", @"D:\", @"Z:\"])
            && !CleanResultCta.IsBoundToOutcome(recycle, ["ALL"])
            && !CleanResultCta.IsBoundToOutcome(recycle, [@"C:\", @"C:\"])
            && !CleanResultCta.IsBoundToOutcome(recycle, null));

        var snapshots = new[]
        {
            new VolumeSpaceTarget(@"C:\", @"\\?\Volume{a}\", 1, 1000),
            new VolumeSpaceTarget(@"D:\", @"\\?\Volume{b}\", 2, 1000),
            new VolumeSpaceTarget(@"E:\", null, 0, 1000),
        };
        var matchedC = CleanResultCta.MatchResultVolumes(snapshots, [@"C:\cache\moved"]);
        var refusedOutcome = new CleanOutcome(100, 1, [@"C:\cache\moved"], [
                new CleanFailure(@"D:\cache\refused", "rejected", CleanFailureKind.MoveError)],
            Action: CleanAction.RecycleBin, MovedEstimatedBytes: 100, Volumes: [measuredA, measuredB],
            CleanedVolumes: matchedC);
        check("C: moved plus D: entirely refused keeps only C: in the CTA, never D:",
            CleanResultCta.ResultRoots(refusedOutcome).SequenceEqual([@"C:\"])
            && CleanResultCta.IsBoundToOutcome(refusedOutcome, [@"C:\"])
            && !CleanResultCta.IsBoundToOutcome(refusedOutcome, [@"C:\", @"D:\"]));
        var matchedPartial = CleanResultCta.MatchResultVolumes(snapshots,
            [@"C:\cache\moved", @"D:\cache\partial"]);
        check("A MayBePartial failure keeps its verified volume while unresolved empty-GUID volumes never enter the CTA",
            matchedPartial.Select(volume => volume.RootPath).OrderBy(root => root).SequenceEqual([@"C:\", @"D:\"])
            && CleanResultCta.MatchResultVolumes(snapshots, [@"E:\cache\moved"]).Count == 0);

        var stamps = CleanResultCta.ResultStamps(recycle);
        check("Result CTA frozen stamps carry the cleanup-time volume GUID and serial number",
            stamps.Count == 2 && stamps[0] is { RootPath: @"C:\", VolumeGuid: @"\\?\Volume{a}\", SerialNumber: 1 }
            && stamps[1] is { RootPath: @"D:\", VolumeGuid: @"\\?\Volume{b}\", SerialNumber: 2 });
        var current = new Dictionary<string, RecycleBinVolumeStamp?>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\"] = new(@"C:\", @"\\?\Volume{a}\", 1, ""),
            [@"D:\"] = new(@"D:\", @"\\?\Volume{b}\", 2, ""),
        };
        check("Matching current volume identities pass cleanup-time verification",
            CleanResultCta.VerifyResultVolumes(recycle, root => current[root]).Count == 0);
        current[@"D:\"] = new(@"D:\", @"\\?\Volume{swapped}\", 999, "");
        var swapped = CleanResultCta.VerifyResultVolumes(recycle, root => current[root]);
        check("A same-drive-letter swap after cleanup rejects the CTA before emptying",
            swapped.Count == 1 && swapped[0].Contains(@"D:\") && swapped[0].Contains("清理后"));
        current[@"D:\"] = new(@"D:\", @"\\?\Volume{b}\", 999, "");
        check("A changed serial number after cleanup rejects the CTA before emptying",
            CleanResultCta.VerifyResultVolumes(recycle, root => current[root]).Count == 1);
        current[@"D:\"] = null;
        check("A missing volume after cleanup rejects the CTA before emptying",
            CleanResultCta.VerifyResultVolumes(recycle, root => current[root]).Count == 1);

        var priorOutcome = recycle;
        var priorHistory = new HistoryLog
        {
            Entries = [new HistoryEntry { Trigger = "manual", ItemCount = 2, Action = CleanAction.RecycleBin,
                MovedEstimatedBytes = 2000, Volumes = [measuredA, measuredB] }],
        };
        _ = CleanResultCta.ResultRoots(priorOutcome);
        _ = CleanResultCta.ShowsRecoveryHint(priorOutcome, CleanupMode.Careful);
        _ = CleanResultCta.ShouldShowEmptyButton(priorOutcome, CleanupMode.Careful);
        check("Result CTA helpers leave the prior outcome and history values untouched",
            ReferenceEquals(priorOutcome, recycle) && priorOutcome.DeletedCount == 0 && priorOutcome.MovedCount == 2
            && priorHistory.Entries.Single() is { ItemCount: 2, MovedEstimatedBytes: 2000 }
                && priorHistory.Entries[0].Volumes.Count == 2);

        var root = FindRepoRoot();
        if (root is null) return;
        var resultTrash = File.ReadAllText(Path.Combine(root, "ViewModels", "PurgeStore+ResultTrash.cs"));
        check("Result Recycle Bin empty path rechecks frozen volume stamps without rewriting history",
            resultTrash.Contains("EmptyResultRecycleBinAsync")
            && resultTrash.Contains("CleanResultCta.ShouldShowEmptyButton")
            && resultTrash.Contains("CleanResultCta.IsBoundToOutcome")
            && resultTrash.Contains("RecycleBin.HasExactConfirmation")
            && resultTrash.Contains("RecycleBin.VerifyVolumeStamps")
            && resultTrash.Contains("VolumeSpaceSampler.Begin")
            && !resultTrash.Contains("RecordOutcome", StringComparison.Ordinal)
            && !resultTrash.Contains("History.", StringComparison.Ordinal)
            && !resultTrash.Contains("LastCleanOutcome", StringComparison.Ordinal));
        var overlay = File.ReadAllText(Path.Combine(root, "Views", "CelebrationOverlay.xaml.cs"));
        check("Result page CTA display and click handler share the Careful-mode predicate",
            overlay.Contains("CleanResultCta.ShowsRecoveryHint(outcome, store.Mode)")
            && overlay.Contains("CleanResultCta.ShouldShowEmptyButton(outcome, store.Mode)")
            && overlay.Contains("store.Mode != CleanupMode.Careful")
            && overlay.Contains("CleanResultCta.VerifyResultVolumes(outcome)"));
    }

    private static void CheckAccountingPermanentWording(Action<string, bool> check)
    {
        Loc.SetLanguage("zh");
        var partial = new CleanOutcome(0, 0, [], [
            new CleanFailure(@"C:\fixture\folder", "", CleanFailureKind.PermanentDeletePartial, MayBePartial: true)],
            Action: CleanAction.PermanentDelete, MayBePartial: true);
        string zh = CleanAccounting.DispositionSummary(partial);
        check("Chinese permanent partial accounting keeps zero confirmed deletion and permanent uncertainty",
            zh.Contains("已确认永久删除 0 项") && zh.Contains("部分内容可能已被永久删除")
            && !zh.Contains("移入回收站"));
        Loc.SetLanguage("en");
        string en = CleanAccounting.DispositionSummary(partial);
        check("English permanent partial accounting keeps zero confirmed deletion and permanent uncertainty",
            en.Contains("Confirmed 0 item(s) permanently deleted")
            && en.Contains("may have been permanently deleted")
            && !en.Contains("Recycle Bin") && !HasCjk(en));
        Loc.SetLanguage("fr");
        string fr = CleanAccounting.DispositionSummary(partial);
        check("French permanent partial accounting keeps zero confirmed deletion and permanent uncertainty",
            fr.Contains("0 élément(s) confirmé(s) supprimé(s) définitivement")
            && fr.Contains("peut-être été supprimée définitivement")
            && !fr.Contains("Recycle Bin") && !fr.Contains("Corbeille") && !HasCjk(fr));
        Loc.SetLanguage("zh");
    }

    private static void CheckThreeLanguageCopy(Action<string, bool> check)
    {
        void CheckNoMix(string name, Func<string> factory)
        {
            Loc.SetLanguage("en");
            string en = factory();
            Loc.SetLanguage("fr");
            string fr = factory();
            Loc.SetLanguage("zh");
            string zh = factory();
            check($"{name} is complete in en/fr/zh without mixed languages",
                !string.IsNullOrWhiteSpace(en) && !string.IsNullOrWhiteSpace(fr) && !string.IsNullOrWhiteSpace(zh)
                && !HasCjk(en) && !HasCjk(fr) && fr != en
                && HasCjk(zh) && zh != en && zh != fr);
        }

        foreach (var reason in Enum.GetValues<PermanentSkipReason>().Where(reason => reason != PermanentSkipReason.None))
            CheckNoMix($"Skip reason {reason}", () => PermanentCleanPlanner.Describe(reason));
        foreach (var mode in new[] { CleanupMode.Careful, CleanupMode.Safe })
        {
            CheckNoMix($"Mode {mode} label", () => CleanupModeText.Label(mode));
            CheckNoMix($"Mode {mode} description", () => CleanupModeText.Description(mode));
            CheckNoMix($"Mode {mode} overview estimate label", () => CleanupModeText.OverviewEstimateLabel(mode));
            CheckNoMix($"Mode {mode} overview action", () => CleanupModeText.OverviewSafeAction(mode, showEstimate: true, "1 KB"));
            CheckNoMix($"Mode {mode} overview action base", () => CleanupModeText.OverviewSafeActionBase(mode));
            CheckNoMix($"Mode {mode} overview automation", () =>
                CleanupModeText.OverviewSafeActionAutomation(mode, showEstimate: true, "1 KB", cleaning: false));
        }
        CheckNoMix("Mode switch automation name", CleanupModeText.SwitchAutomationName);
        CheckNoMix("Mode selection status selected", () => CleanupModeText.SelectionStatus(true));
        CheckNoMix("Mode selection status not selected", () => CleanupModeText.SelectionStatus(false));
        foreach (var error in Enum.GetValues<CarefulRecycleError>().Where(error => error != CarefulRecycleError.None))
            CheckNoMix($"Recycle error {error}", () => RecycleErrorText.Describe(error));
        CheckNoMix("Safe mode App Caches hint", CleanupModeText.SafeModeAppCachesHint);
        CheckNoMix("Safe mode Dev Tools hint", CleanupModeText.SafeModeDevToolsHint);
        CheckNoMix("Recycle-only page notice", CleanupModeText.RecycleOnlyPageNotice);
        CheckNoMix("Result recovery hint", CleanResultCta.RecoveryHintText);
        CheckNoMix("Result empty Recycle Bin button", CleanResultCta.EmptyButtonText);

        Loc.SetLanguage("zh");
        check("Chinese result CTA copy matches the expected wording",
            CleanResultCta.RecoveryHintText() == "可尝试在 Windows 回收站恢复，清空或系统移除后可能无法恢复"
            && CleanResultCta.EmptyButtonText() == "清空回收站释放空间");
        Loc.SetLanguage("en");
        check("English result CTA copy names the Recycle Bin honestly",
            CleanResultCta.RecoveryHintText().Contains("Windows Recycle Bin")
            && CleanResultCta.RecoveryHintText().Contains("no longer be recoverable")
            && CleanResultCta.EmptyButtonText() == "Empty Recycle Bin to free space");
        Loc.SetLanguage("fr");
        check("French result CTA copy is idiomatic without English placeholders",
            CleanResultCta.RecoveryHintText().Contains("Corbeille Windows")
            && CleanResultCta.RecoveryHintText().Contains("ne plus être récupérables")
            && CleanResultCta.EmptyButtonText().Contains("Vider la Corbeille")
            && !CleanResultCta.EmptyButtonText().Contains("Recycle Bin"));
        Loc.SetLanguage("zh");
    }

    private static CatalogEntry Entry(string key, string tag = "safe", bool manual = false, string mode = "folder") =>
        new() { Key = key, Tag = tag, ManualOnly = manual, Mode = mode };

    private static bool HasCjk(string text) => text.Any(ch =>
        ch is (>= '\u2E80' and <= '\u9FFF') or (>= '\uF900' and <= '\uFAFF') or (>= '\uFF00' and <= '\uFFEF'));

    private static string? FindRepoRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Services", "PermanentCleanPlanner.cs"))
                    && File.Exists(Path.Combine(directory.FullName, "PurgeWin.csproj")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }
        return null;
    }

    private sealed class Sandbox : IDisposable
    {
        private readonly string? _previousLocal;
        private readonly string? _previousRoaming;
        private readonly string? _previousHome;

        public Sandbox()
        {
            _previousLocal = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            _previousRoaming = Environment.GetEnvironmentVariable("APPDATA");
            _previousHome = Environment.GetEnvironmentVariable("USERPROFILE");
            Root = Path.Combine(Path.GetTempPath(), "PurgeSafeMode-" + Guid.NewGuid().ToString("N"));
            Local = Path.Combine(Root, "Local");
            Roaming = Path.Combine(Root, "Roaming");
            Home = Path.Combine(Root, "Home");
            ChromeDir = Path.Combine(Local, "Google", "Chrome", "User Data", "Default", "Cache");
            EdgeDir = Path.Combine(Local, "Microsoft", "Edge", "User Data", "Default", "Cache");
            NpmDir = Path.Combine(Local, "npm-cache");
            SlackCacheDir = Path.Combine(Roaming, "Slack", "Cache");
            SlackStorageDir = Path.Combine(Roaming, "Slack", "Service Worker", "CacheStorage");
            try
            {
                Directory.CreateDirectory(ChromeDir);
                File.WriteAllBytes(ChromeFile, new byte[2048]);
                Directory.CreateDirectory(EdgeDir);
                File.WriteAllBytes(EdgeFile, new byte[512]);
                Directory.CreateDirectory(NpmDir);
                File.WriteAllBytes(Path.Combine(NpmDir, "pkg.tgz"), new byte[1024]);
                Directory.CreateDirectory(SlackCacheDir);
                File.WriteAllBytes(Path.Combine(SlackCacheDir, "slack.bin"), new byte[300]);
                Directory.CreateDirectory(SlackStorageDir);
                File.WriteAllBytes(Path.Combine(SlackStorageDir, "storage.bin"), new byte[100]);
                Directory.CreateDirectory(Home);
                Environment.SetEnvironmentVariable("LOCALAPPDATA", Local);
                Environment.SetEnvironmentVariable("APPDATA", Roaming);
                Environment.SetEnvironmentVariable("USERPROFILE", Home);
            }
            catch
            {
                Restore();
                TryDelete();
                throw;
            }
        }

        public string Root { get; }
        public string Local { get; }
        public string Roaming { get; }
        public string Home { get; }
        public string ChromeDir { get; }
        public string EdgeDir { get; }
        public string NpmDir { get; }
        public string SlackCacheDir { get; }
        public string SlackStorageDir { get; }
        public string ChromeFile => Path.Combine(ChromeDir, "cache.bin");
        public string EdgeFile => Path.Combine(EdgeDir, "edge.bin");

        public void Dispose()
        {
            Restore();
            TryDelete();
        }

        private void Restore()
        {
            Environment.SetEnvironmentVariable("LOCALAPPDATA", _previousLocal);
            Environment.SetEnvironmentVariable("APPDATA", _previousRoaming);
            Environment.SetEnvironmentVariable("USERPROFILE", _previousHome);
        }

        private void TryDelete()
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); }
            catch { }
        }
    }
}
