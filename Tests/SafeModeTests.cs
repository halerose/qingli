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
        var recycle = new CleanOutcome(2000, 2, ["a", "b"], [], Action: CleanAction.RecycleBin,
            MovedEstimatedBytes: 2000, Volumes: [measuredA, measuredB, unlocated, measuredA]);
        check("Result CTA roots come only from that outcome's target volumes and are normalized/distinct",
            CleanResultCta.ResultRoots(recycle).SequenceEqual([@"C:\", @"D:\"]));
        check("Result CTA excludes unlocated volume labels and non-root paths",
            CleanResultCta.ResultRoots(new CleanOutcome(10, 1, [], [], Action: CleanAction.RecycleBin,
                Volumes: [unlocated, new VolumeSpaceDelta(@"\\server\share\folder", "", 0, null, null)])).Count == 0);
        check("Result CTA is shown only for careful recycle movement or partial uncertainty",
            CleanResultCta.ShowsRecoveryHint(recycle)
            && CleanResultCta.ShouldShowEmptyButton(recycle)
            && !CleanResultCta.ShowsRecoveryHint(new CleanOutcome(0, 0, [], [], Action: CleanAction.RecycleBin))
            && CleanResultCta.ShowsRecoveryHint(new CleanOutcome(0, 0, [], [
                new CleanFailure("x", "", CleanFailureKind.PartialMove, MayBePartial: true)],
                Action: CleanAction.RecycleBin))
            && CleanResultCta.ShowsRecoveryHint(new CleanOutcome(0, 0, [], [], Action: CleanAction.RecycleBin,
                MayBePartial: true))
            && !CleanResultCta.ShowsRecoveryHint(new CleanOutcome(0, 0, [], [], Action: CleanAction.PermanentDelete,
                DeletedCount: 2, Volumes: [measuredA]))
            && !CleanResultCta.ShowsRecoveryHint(new CleanOutcome(0, 0, [], [], IsMaintenance: true,
                Action: CleanAction.Maintenance, Volumes: [measuredA]))
            && !CleanResultCta.ShowsRecoveryHint(new CleanOutcome(0, 0, [], [], IsMixedUninstall: true,
                Action: CleanAction.Mixed, Volumes: [measuredA]))
            && !CleanResultCta.ShouldShowEmptyButton(new CleanOutcome(10, 1, [], [],
                Action: CleanAction.RecycleBin, Volumes: [unlocated])));
        check("Result CTA binds only to exactly the outcome roots, never ALL or a changed set",
            CleanResultCta.IsBoundToOutcome(recycle, [@"c:\", @"d:\"])
            && !CleanResultCta.IsBoundToOutcome(recycle, [@"C:\"])
            && !CleanResultCta.IsBoundToOutcome(recycle, [@"C:\", @"D:\", @"Z:\"])
            && !CleanResultCta.IsBoundToOutcome(recycle, ["ALL"])
            && !CleanResultCta.IsBoundToOutcome(recycle, [@"C:\", @"C:\"])
            && !CleanResultCta.IsBoundToOutcome(recycle, null));
        var priorOutcome = recycle;
        var priorHistory = new HistoryLog
        {
            Entries = [new HistoryEntry { Trigger = "manual", ItemCount = 2, Action = CleanAction.RecycleBin,
                MovedEstimatedBytes = 2000, Volumes = [measuredA, measuredB] }],
        };
        _ = CleanResultCta.ResultRoots(priorOutcome);
        _ = CleanResultCta.ShowsRecoveryHint(priorOutcome);
        _ = CleanResultCta.ShouldShowEmptyButton(priorOutcome);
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
