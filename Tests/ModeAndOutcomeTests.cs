using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;
using PurgeWin.Views;

internal static class ModeAndOutcomeTests
{
    public static void Run(Action<string, bool> check)
    {
        var originalLanguage = Loc.CurrentLanguage;
        try
        {
            Loc.SetLanguage("zh");
            CheckSettingsAndHistory(check);
            CheckVolumeSampler(check);
            CheckConfirmationGuard(check);
            CheckEntryPoints(check);
            CheckAccounting(check);
            CheckMeasuredSpaceSummary(check);
        }
        finally
        {
            Loc.SetLanguage(originalLanguage);
        }
    }

    private static void CheckSettingsAndHistory(Action<string, bool> check)
    {
        check("Retired auto-empty setting is absent from AppSettings",
            typeof(AppSettings).GetProperty("EmptyRecycleBinAfterCleaning", BindingFlags.Public | BindingFlags.Instance) is null);

        var legacy = new AppSettings
        {
            Appearance = "dark",
            Language = "en",
            SelectedDrive = @"C:\",
            ExcludedPaths = [@"C:\skip"],
            CustomProjectRoots = [@"C:\projects"],
            ScheduledFrequency = "monthly",
            StaleProjectDays = 90,
            AutoCheckUpdates = false,
            HasCompletedOnboarding = true,
        };
        var node = JsonNode.Parse(JsonSerializer.Serialize(legacy))!.AsObject();
        node["EmptyRecycleBinAfterCleaning"] = true;
        var loadedTrue = JsonSerializer.Deserialize<AppSettings>(node.ToJsonString());
        check("Legacy settings with EmptyRecycleBinAfterCleaning true load without resetting other preferences",
            loadedTrue is not null && loadedTrue.Appearance == "dark" && loadedTrue.Language == "en"
            && loadedTrue.SelectedDrive == @"C:\" && loadedTrue.ExcludedPaths.SequenceEqual([@"C:\skip"])
            && loadedTrue.CustomProjectRoots.SequenceEqual([@"C:\projects"])
            && loadedTrue.ScheduledFrequency == "monthly" && loadedTrue.StaleProjectDays == 90
            && !loadedTrue.AutoCheckUpdates && loadedTrue.HasCompletedOnboarding);
        check("Serializing settings never emits the retired auto-empty key",
            !JsonSerializer.Serialize(loadedTrue).Contains("EmptyRecycleBinAfterCleaning", StringComparison.Ordinal));

        node["EmptyRecycleBinAfterCleaning"] = false;
        var loadedFalse = JsonSerializer.Deserialize<AppSettings>(node.ToJsonString());
        var loadedMissing = JsonSerializer.Deserialize<AppSettings>("{}");
        check("Legacy settings with EmptyRecycleBinAfterCleaning false or missing still load",
            loadedFalse is not null && loadedFalse.Appearance == "dark" && loadedFalse.ScheduledFrequency == "monthly"
            && loadedMissing is not null && loadedMissing.ScheduledFrequency == "off" && loadedMissing.AutoCheckUpdates);
        check("Default session mode is Careful and sessions never inherit a permanent mode from settings",
            new CleanupModeState().Mode == CleanupMode.Careful && new CleanupModeState().ModeRevision == 0);

        const string oldHistoryJson = "{\"Entries\":[{\"Date\":\"2025-01-02T03:04:05Z\",\"Trigger\":\"safe\",\"FreedBytes\":123456," +
            "\"ItemCount\":7,\"RecycleBinEmptied\":true,\"RecycleBinEmptyRequested\":true,\"Skipped\":[\"old detail\"]," +
            "\"SkippedCount\":2,\"FailedCount\":1}]}";
        var oldLog = JsonSerializer.Deserialize<HistoryLog>(oldHistoryJson);
        var oldEntry = oldLog?.Entries.FirstOrDefault();
        check("Old history keeps both recycle fields and legacy fields after deserialization",
            oldEntry is not null && oldEntry.FreedBytes == 123456 && oldEntry.ItemCount == 7
            && oldEntry.RecycleBinEmptied && oldEntry.RecycleBinEmptyRequested
            && oldEntry.Skipped.SequenceEqual(["old detail"]) && oldEntry.SkippedCount == 2 && oldEntry.FailedCount == 1
            && oldEntry.Action == CleanAction.RecycleBin && oldEntry.Volumes.Count == 0);
        var oldRoundTrip = JsonSerializer.Deserialize<HistoryLog>(JsonSerializer.Serialize(oldLog!));
        check("Old history round-trips with both recycle fields intact",
            oldRoundTrip?.Entries.FirstOrDefault() is { RecycleBinEmptied: true, RecycleBinEmptyRequested: true,
                FreedBytes: 123456, ItemCount: 7 } && oldRoundTrip.Entries[0].Skipped.SequenceEqual(["old detail"]));

        var newEntry = new HistoryEntry
        {
            Date = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            Trigger = "manual",
            FreedBytes = 3000,
            ItemCount = 3,
            Action = CleanAction.RecycleBin,
            MovedEstimatedBytes = 3000,
            Volumes = [new VolumeSpaceDelta(@"C:\", @"\\?\Volume{test}\", 42, 1000, 2500)],
            SkippedCount = 1,
            FailedCount = 0,
            UnknownCount = 2,
            Cancelled = true,
        };
        var newRoundTrip = JsonSerializer.Deserialize<HistoryLog>(JsonSerializer.Serialize(new HistoryLog { Entries = [newEntry] }))!;
        var restored = newRoundTrip.Entries.Single();
        check("New history round-trips action, split byte fields and volume measurements",
            restored.Action == CleanAction.RecycleBin && restored.MovedEstimatedBytes == 3000
            && restored.UnknownCount == 2 && restored.Cancelled && restored.SkippedCount == 1
            && restored.Volumes.Single() is { RootPath: @"C:\", VolumeGuid: @"\\?\Volume{test}\", SerialNumber: 42,
                BeforeFreeBytes: 1000, AfterFreeBytes: 2500 } volume && volume.Delta == 1500 && volume.IsMeasured);
    }

    private static void CheckVolumeSampler(Action<string, bool> check)
    {
        var roots = VolumeSpaceSampler.ResolveRoots([@"C:\a\b", @"c:\other", @"C:\third", @"relative\path", ""]);
        check("Target roots are normalized to distinct drive roots", roots.SequenceEqual([@"C:\"]));
        check("Non-drive and invalid roots are ignored", VolumeSpaceSampler.NormalizeRoot(null) is null
            && VolumeSpaceSampler.NormalizeRoot(@"relative") is null
            && VolumeSpaceSampler.NormalizeRoot(@"\\server\share") is null
            && VolumeSpaceSampler.NormalizeRoot(@"d:") == @"D:\");

        var before = new VolumeSpaceProbe(@"\\?\Volume{volume-a}\", 123, 4000);
        VolumeSpaceDelta Run(VolumeSpaceProbe first, VolumeSpaceProbe? second, bool throwSecond = false, bool throwFirst = false)
        {
            int calls = 0;
            VolumeSpaceProbe Probe(string root)
            {
                calls++;
                if (calls == 1)
                {
                    if (throwFirst) throw new IOException("before failed");
                    return first;
                }
                if (throwSecond) throw new UnauthorizedAccessException("after failed");
                return second ?? default;
            }
            var session = VolumeSpaceSampler.Begin([@"C:\target\path"], Probe, _ => @"C:\");
            return session.Complete().Single();
        }

        var positive = Run(before, new VolumeSpaceProbe(@"\\?\Volume{volume-a}\", 123, 6000));
        check("Volume sampler freezes identity and reports a positive after-before delta",
            positive.RootPath == @"C:\" && positive.VolumeGuid == @"\\?\Volume{volume-a}\" && positive.SerialNumber == 123
            && positive.BeforeFreeBytes == 4000 && positive.AfterFreeBytes == 6000 && positive.Delta == 2000);
        var negative = Run(before, new VolumeSpaceProbe(@"\\?\Volume{volume-a}\", 123, 1500));
        check("Volume sampler reports negative and zero deltas",
            negative.Delta == -2500 && Run(before, new VolumeSpaceProbe(@"\\?\Volume{volume-a}\", 123, 4000)).Delta == 0);
        var missingBefore = Run(default, new VolumeSpaceProbe(@"\\?\Volume{volume-a}\", 123, 6000));
        var missingAfter = Run(before, new VolumeSpaceProbe(null, 0, null));
        check("Missing volume identity or free-space reading is recorded as unknown",
            missingBefore.Delta is null && !missingBefore.IsMeasured && missingAfter.Delta is null && !missingAfter.IsMeasured);
        var swappedGuid = Run(before, new VolumeSpaceProbe(@"\\?\Volume{other}\", 123, 6000));
        var swappedSerial = Run(before, new VolumeSpaceProbe(@"\\?\Volume{volume-a}\", 456, 6000));
        check("A replaced volume or changed serial number is recorded as unknown",
            swappedGuid.Delta is null && swappedGuid.AfterFreeBytes is null
            && swappedSerial.Delta is null && swappedSerial.AfterFreeBytes is null);
        var afterFailed = Run(before, null, throwSecond: true);
        var beforeFailed = Run(default, new VolumeSpaceProbe(@"\\?\Volume{volume-a}\", 123, 6000), throwFirst: true);
        check("Sampling exceptions never escape and leave the measurement unknown",
            afterFailed.Delta is null && beforeFailed.Delta is null && beforeFailed.BeforeFreeBytes is null);

        var probedMounts = new List<string>();
        var mounted = VolumeSpaceSampler.Begin(
            [@"C:\Mounted\Other\data"],
            mount =>
            {
                probedMounts.Add(mount);
                return mount.Equals(@"C:\Mounted\Other\", StringComparison.OrdinalIgnoreCase)
                    ? new VolumeSpaceProbe(@"\\?\Volume{mounted}\", 55, 9000)
                    : new VolumeSpaceProbe(@"\\?\Volume{parent}\", 11, 1000);
            },
            _ => @"C:\Mounted\Other\");
        check("A folder-mounted path resolves to the real volume mount point, not the parent drive",
            mounted.Targets.Count == 1 && mounted.Targets[0].RootPath == @"C:\Mounted\Other\"
            && mounted.Targets[0].VolumeGuid == @"\\?\Volume{mounted}\"
            && probedMounts.SequenceEqual([@"C:\Mounted\Other\"]));
        var mountedDeltas = mounted.Complete();
        check("The mounted volume keeps its real identity after cleanup",
            mountedDeltas.Count == 1 && mountedDeltas[0].VolumeGuid == @"\\?\Volume{mounted}\"
            && mountedDeltas[0].SerialNumber == 55 && mountedDeltas[0].Delta == 0);

        int sharedCalls = 0;
        var sharedVolume = VolumeSpaceSampler.Begin(
            [@"C:\one\a", @"C:\two\b", @"D:\alias\c"],
            mount =>
            {
                sharedCalls++;
                return new VolumeSpaceProbe(@"\\?\Volume{shared}\", 42, 7000);
            },
            path => path.StartsWith(@"D:\", StringComparison.OrdinalIgnoreCase) ? @"D:\" : @"C:\");
        int callsAfterBegin = sharedCalls;
        var sharedDeltas = sharedVolume.Complete();
        check("Paths and drive aliases of one physical volume are deduplicated by GUID and serial",
            sharedVolume.Targets.Count == 1 && sharedVolume.Targets[0].RootPath == @"C:\"
            && sharedDeltas.Count == 1 && sharedCalls == callsAfterBegin + 1);

        var differentSerial = VolumeSpaceSampler.Begin(
            [@"X:\one", @"Y:\two"],
            mount => mount.StartsWith(@"X:", StringComparison.OrdinalIgnoreCase)
                ? new VolumeSpaceProbe(@"\\?\Volume{same}\", 1, 1000)
                : new VolumeSpaceProbe(@"\\?\Volume{same}\", 2, 2000),
            path => path.StartsWith(@"X:", StringComparison.OrdinalIgnoreCase) ? @"X:\" : @"Y:\");
        var differentGuid = VolumeSpaceSampler.Begin(
            [@"X:\one", @"Y:\two"],
            mount => mount.StartsWith(@"X:", StringComparison.OrdinalIgnoreCase)
                ? new VolumeSpaceProbe(@"\\?\Volume{first}\", 7, 1000)
                : new VolumeSpaceProbe(@"\\?\Volume{second}\", 7, 1000),
            path => path.StartsWith(@"X:", StringComparison.OrdinalIgnoreCase) ? @"X:\" : @"Y:\");
        check("Volume identity requires both the GUID and the serial number to match",
            differentSerial.Targets.Count == 2 && differentGuid.Targets.Count == 2);

        var unresolved = VolumeSpaceSampler.Begin(
            [@"C:\unknown\path"],
            _ => new VolumeSpaceProbe(@"\\?\Volume{parent}\", 9, 5000),
            _ => null);
        var unresolvedDelta = unresolved.Complete().Single();
        check("Failed mount-point resolution falls back conservatively and marks the volume unknown",
            unresolved.Targets.Count == 1 && unresolved.Targets[0].RootPath == @"C:\"
            && unresolved.Targets[0].VolumeGuid is null && unresolved.Targets[0].SerialNumber == 0
            && unresolvedDelta.Delta is null && !unresolvedDelta.IsMeasured);
    }

    private static void CheckConfirmationGuard(Action<string, bool> check)
    {
        var state = new CleanupModeState();
        var scopeRevision = 4L;
        var context = new ScanContext(@"C:\", new PathScope([@"C:\"]), CancellationToken.None, 1);
        var categoryVersion = PermanentPolicy.CategoryVersion;
        ConfirmationSnapshot Capture() =>
            ConfirmationSnapshot.Capture(scopeRevision, context, state.ModeRevision, state.Mode, categoryVersion);

        using (var guard = new ConfirmationGuard(Capture, () => true))
        {
            check("Fresh confirmation guard is valid", guard.IsValid());
            check("Blocked mode switch is rejected without changing the mode or revision",
                !state.TrySwitch(CleanupMode.Safe, blocked: true, out bool blockedChanged)
                && !blockedChanged && state.Mode == CleanupMode.Careful && state.ModeRevision == 0);
            check("Unknown cleanup modes are rejected",
                !state.TrySwitch((CleanupMode)42, blocked: false, out _) && state.ModeRevision == 0);
            check("Switching to the current mode is a no-op",
                state.TrySwitch(CleanupMode.Careful, blocked: false, out bool sameChanged)
                && !sameChanged && state.ModeRevision == 0);
            check("Allowed mode switch changes mode and increments ModeRevision",
                state.TrySwitch(CleanupMode.Safe, blocked: false, out bool safeChanged) && safeChanged
                && state.Mode == CleanupMode.Safe && state.ModeRevision == 1);
            check("Switching mode invalidates an existing confirmation guard", !guard.IsValid());
            check("Returning to the original mode still advances ModeRevision",
                state.TrySwitch(CleanupMode.Careful, blocked: false, out _) && state.Mode == CleanupMode.Careful
                && state.ModeRevision == 2);
            check("Careful -> Safe -> Careful round trip keeps the old guard invalid", !guard.IsValid());
        }

        using (var guard = new ConfirmationGuard(Capture, () => true))
        {
            categoryVersion++;
            check("Changing the category version invalidates an existing confirmation guard", !guard.IsValid());
            categoryVersion--;
        }

        var items = new ObservableCollection<FakeSelectable> { new() { IsSelected = true } };
        using (var guard = new ConfirmationGuard(Capture, () => true))
        {
            guard.Watch(items, selections: true);
            items[0].IsSelected = false;
            items[0].IsSelected = true;
            check("Changing selection invalidates confirmation even if restored", !guard.IsValid());
        }
        using (var guard = new ConfirmationGuard(Capture, () => true))
        {
            guard.Watch(items, selections: true);
            items.Add(new FakeSelectable());
            check("Changing target collection invalidates confirmation", !guard.IsValid());
        }
    }

    private static void CheckEntryPoints(Action<string, bool> check)
    {
        CleanupOrigin[] isolated = [CleanupOrigin.TrayQuickClean, CleanupOrigin.OnboardingQuickClean, CleanupOrigin.ScheduledClean];
        CleanupMode[] modes = [CleanupMode.Careful, CleanupMode.Safe];
        check("Tray, onboarding and scheduled entry points stay recycle-only in both modes",
            isolated.All(origin => CleanupEntryPointPolicy.IsRecycleOnly(origin)
                && modes.All(mode => CleanupEntryPointPolicy.ResolveDisposition(origin, mode) == CleanupDisposition.RecycleBin
                    && !CleanupEntryPointPolicy.AllowsPermanentDeletion(origin, mode))));
        check("Unknown origin is recycle-only", CleanupEntryPointPolicy.IsRecycleOnly(CleanupOrigin.Unknown)
            && !CleanupEntryPointPolicy.AllowsPermanentDeletion(CleanupOrigin.Unknown, CleanupMode.Safe));
        CleanupOrigin[] interactive = [CleanupOrigin.InteractiveCleanHome, CleanupOrigin.InteractiveAppCaches, CleanupOrigin.InteractiveDevTools];
        check("Interactive origins are recycle-only in Careful mode and may permanently delete only in Safe mode",
            interactive.All(origin => !CleanupEntryPointPolicy.IsRecycleOnly(origin)
                && CleanupEntryPointPolicy.ResolveDisposition(origin, CleanupMode.Careful) == CleanupDisposition.RecycleBin
                && !CleanupEntryPointPolicy.AllowsPermanentDeletion(origin, CleanupMode.Careful)
                && CleanupEntryPointPolicy.ResolveDisposition(origin, CleanupMode.Safe) == CleanupDisposition.PermanentDelete
                && CleanupEntryPointPolicy.AllowsPermanentDeletion(origin, CleanupMode.Safe)));
    }

    private static void CheckAccounting(Action<string, bool> check)
    {
        var volume = new VolumeSpaceDelta(@"C:\", @"\\?\Volume{a}\", 1, 1000, 1000 + 287_000_000);
        var recycle = new CleanOutcome(287_000_000, 99, [], [], Action: CleanAction.RecycleBin,
            MovedEstimatedBytes: 287_000_000, Volumes: [volume]);
        check("Recycle accounting reports moved count and estimated size separately",
            CleanAccounting.DispositionSummary(recycle).Contains("已移入回收站 99 项")
            && CleanAccounting.DispositionSummary(recycle).Contains("估算大小 287 MB")
            && CleanAccounting.OutcomeSubtitle(recycle).Contains("估算")
            && CleanAccounting.EstimatedLogicalBytes(recycle) == 287_000_000);
        var volumeText = CleanAccounting.VolumeSpaceSummary(recycle.Volumes);
        check("Volume accounting reports measured free-space change with the caveat",
            volumeText.Contains("目标盘可用空间实测变化") && volumeText.Contains("+287 MB")
            && volumeText.Contains("并发写入") && volumeText.Contains("压缩") && volumeText.Contains("延迟释放"));
        check("Signed byte deltas distinguish positive, negative, zero and unknown",
            CleanAccounting.SignedBytes(2048) == "+2 KB" && CleanAccounting.SignedBytes(-2048) == "-2 KB"
            && CleanAccounting.SignedBytes(0) == "0" && CleanAccounting.SignedBytes(null) == "未能测量");
        var unknownVolume = new VolumeSpaceDelta(@"D:\", "", 0, null, null);
        check("Unknown volume measurement stays explicit",
            CleanAccounting.VolumeSpaceSummary([unknownVolume]).Contains("未能测量")
            && CleanAccounting.VolumeSpaceSummary(null).Contains("未能测量"));
        var partialFailure = new CleanFailure(@"C:\fixture\folder", "", CleanFailureKind.PartialMove, MayBePartial: true);
        var partialOutcome = new CleanOutcome(0, 0, [], [partialFailure], SkippedCount: 0, FailedCount: 1,
            Action: CleanAction.RecycleBin, Volumes: [volume]);
        var partialZh = CleanAccounting.DispositionSummary(partialOutcome);
        var partialSubtitleZh = CleanAccounting.OutcomeSubtitle(partialOutcome);
        var partialHistoryZh = CleanAccounting.HistoryDisposition(CleanAction.RecycleBin, 0, 0, 0, 0, 0, 0,
            isMixedUninstall: false, hasPartialUncertainty: true);
        check("Partial-move uncertainty with zero confirmed moves never claims nothing moved",
            partialZh.Contains("已确认移入回收站 0 项") && partialZh.Contains("部分内容可能已移入回收站")
            && !partialZh.Contains("没有项目移入回收站")
            && partialSubtitleZh.Contains("已确认移入回收站 0 项") && !partialSubtitleZh.Contains("没有项目移入回收站")
            && partialHistoryZh.Contains("已确认移入回收站 0 项") && !partialHistoryZh.Contains("没有项目移入回收站")
            && CleanAccounting.DispositionSummary(new CleanOutcome(0, 0, [], [])) == "没有项目移入回收站");

        Loc.SetLanguage("en");
        check("English accounting names recycle, permanent deletion and measured volume changes",
            CleanAccounting.DispositionSummary(recycle).Contains("Moved 99 item(s) to Recycle Bin")
            && CleanAccounting.DispositionSummary(recycle).Contains("estimated size 287 MB")
            && CleanAccounting.VolumeSpaceSummary(recycle.Volumes).Contains("Measured free-space change")
            && CleanAccounting.VolumeSpaceSummary(recycle.Volumes).Contains("concurrent writes"));
        var permanent = new CleanOutcome(0, 0, [], [], Action: CleanAction.PermanentDelete,
            DeletedCount: 3, DeletedLogicalBytes: 2048, MovedEstimatedBytes: 0);
        check("Permanent deletion accounting uses deleted count and logical size",
            CleanAccounting.DispositionSummary(permanent).Contains("Permanently deleted 3 item(s), logical size 2 KB")
            && CleanAccounting.OutcomeSubtitle(permanent).Contains("logical size")
            && CleanAccounting.EstimatedLogicalBytes(permanent) == 2048 && CleanAccounting.HasMovement(permanent));
        check("Recycle outcome with no moved items reports zero movement",
            CleanAccounting.DispositionSummary(new CleanOutcome(0, 0, [], [])) == "No items moved to Recycle Bin"
            && !CleanAccounting.HasMovement(new CleanOutcome(0, 0, [], [])));
        check("Maintenance and mixed outcomes keep processed-size wording",
            CleanAccounting.DispositionSummary(new CleanOutcome(500, 2, [], [], IsMaintenance: true,
                Action: CleanAction.Maintenance, MovedEstimatedBytes: 500)).Contains("2 maintenance task(s) processed")
            && CleanAccounting.DispositionSummary(new CleanOutcome(500, 2, [], [], IsMixedUninstall: true,
                Action: CleanAction.Mixed, MovedEstimatedBytes: 500)).Contains("2 item(s) processed"));
        var partialEn = CleanAccounting.DispositionSummary(partialOutcome);
        var partialSubtitleEn = CleanAccounting.OutcomeSubtitle(partialOutcome);
        var partialHistoryEn = CleanAccounting.HistoryDisposition(CleanAction.RecycleBin, 0, 0, 0, 0, 0, 0,
            isMixedUninstall: false, hasPartialUncertainty: true);
        check("English partial-move wording confirms zero moves and keeps the uncertainty",
            partialEn.Contains("Confirmed 0 item(s) moved to the Recycle Bin") && partialEn.Contains("may have been moved")
            && !partialEn.Contains("No items moved to Recycle Bin")
            && partialSubtitleEn.Contains("Confirmed 0 item(s)") && partialHistoryEn.Contains("Confirmed 0 item(s)")
            && !partialHistoryEn.Contains("No items moved") && !HasCjk(partialEn) && !HasCjk(partialSubtitleEn));
        check("English unknown-volume text is localized",
            CleanAccounting.SignedBytes(null) == "not measured"
            && CleanAccounting.VolumeSpaceSummary([unknownVolume]).Contains("not measured")
            && !HasCjk(CleanAccounting.VolumeSpaceSummary([unknownVolume])));

        Loc.SetLanguage("fr");
        check("French accounting is localized",
            CleanAccounting.DispositionSummary(recycle).Contains("99 élément(s) déplacé(s) vers la Corbeille")
            && CleanAccounting.VolumeSpaceSummary(recycle.Volumes).Contains("Variation mesurée de l'espace libre"));
        var frenchUnknown = CleanAccounting.VolumeSpaceSummary([unknownVolume]);
        var frenchUnknownEmpty = CleanAccounting.VolumeSpaceSummary(null);
        check("French unknown-volume text is idiomatic and contains no CJK",
            CleanAccounting.SignedBytes(null) == "non mesurée"
            && frenchUnknown.Contains("non mesurée") && frenchUnknownEmpty.Contains("non mesurée")
            && !HasCjk(frenchUnknown) && !HasCjk(frenchUnknownEmpty));
        var partialFr = CleanAccounting.DispositionSummary(partialOutcome);
        var partialSubtitleFr = CleanAccounting.OutcomeSubtitle(partialOutcome);
        var partialHistoryFr = CleanAccounting.HistoryDisposition(CleanAction.RecycleBin, 0, 0, 0, 0, 0, 0,
            isMixedUninstall: false, hasPartialUncertainty: true);
        check("French partial-move wording confirms zero moves without CJK",
            partialFr.Contains("0 élément(s) confirmé(s) déplacé(s) vers la Corbeille")
            && partialFr.Contains("peut-être été déplacée")
            && !partialFr.Contains("Aucun élément déplacé vers la Corbeille")
            && partialSubtitleFr.Contains("0 élément(s) confirmé(s)") && !partialSubtitleFr.Contains("Aucun élément")
            && partialHistoryFr.Contains("0 élément(s) confirmé(s)") && !partialHistoryFr.Contains("Aucun élément")
            && !HasCjk(partialFr) && !HasCjk(partialSubtitleFr) && !HasCjk(partialHistoryFr));
        Loc.SetLanguage("zh");
    }

    private static void CheckMeasuredSpaceSummary(Action<string, bool> check)
    {
        var measuredA = new VolumeSpaceDelta(@"C:\", @"\\?\Volume{a}\", 1, 1000, 2500);
        var measuredB = new VolumeSpaceDelta(@"D:\", @"\\?\Volume{b}\", 2, 5000, 3000);
        var unknownVolume = new VolumeSpaceDelta(@"E:\", "", 0, null, null);
        static HistoryEntry Entry(params VolumeSpaceDelta[] volumes) => new() { Volumes = [.. volumes] };

        var complete = CleanAccounting.SummarizeMeasuredSpace([Entry(measuredA), Entry(measuredB)]);
        check("All-known history measurements form a complete measured total",
            complete is { HasMeasurement: true, IsComplete: true, Delta: -500, MeasuredVolumes: 2,
                UnknownVolumes: 0, UnmeasuredRecords: 0 });
        var partialUnknown = CleanAccounting.SummarizeMeasuredSpace([Entry(measuredA, unknownVolume)]);
        check("An unknown volume makes the history total a partial measured total",
            partialUnknown is { HasMeasurement: true, IsComplete: false, Delta: 1500, MeasuredVolumes: 1,
                UnknownVolumes: 1, UnmeasuredRecords: 0 });
        var partialLegacy = CleanAccounting.SummarizeMeasuredSpace([Entry(measuredA), new HistoryEntry()]);
        check("Legacy records without volumes make the history total partial",
            partialLegacy is { HasMeasurement: true, IsComplete: false, Delta: 1500, MeasuredVolumes: 1,
                UnknownVolumes: 0, UnmeasuredRecords: 1 });
        var none = CleanAccounting.SummarizeMeasuredSpace([Entry(unknownVolume), new HistoryEntry()]);
        check("All-unknown history has no measured total",
            none is { HasMeasurement: false, IsComplete: false, Delta: null, MeasuredVolumes: 0,
                UnknownVolumes: 1, UnmeasuredRecords: 1 });

        var completeZh = CleanAccounting.MeasuredSpaceText(complete);
        check("Complete measured history uses the measured-change label",
            completeZh.Contains("目标盘可用空间实测变化") && completeZh.Contains(CleanAccounting.SignedBytes(-500))
            && !completeZh.Contains("部分实测合计"));
        var partialUnknownZh = CleanAccounting.MeasuredSpaceText(partialUnknown);
        check("Chinese partial history labels unknown volumes and the measured subset",
            partialUnknownZh.Contains("部分实测合计") && partialUnknownZh.Contains(CleanAccounting.SignedBytes(1500))
            && partialUnknownZh.Contains("1 个未测卷") && !partialUnknownZh.Contains("目标盘可用空间实测变化："));
        var partialLegacyZh = CleanAccounting.MeasuredSpaceText(partialLegacy);
        check("Chinese partial history labels legacy records without measurement",
            partialLegacyZh.Contains("部分实测合计") && partialLegacyZh.Contains("1 条无实测记录"));
        var noneZh = CleanAccounting.MeasuredSpaceText(none);
        check("All-unknown Chinese history shows the not-measured hint",
            noneZh.Contains("未能测量") && !noneZh.Contains("部分实测合计"));
        var lifetimeZh = CleanAccounting.LifetimeSummary([Entry(measuredA, unknownVolume), new HistoryEntry()]);
        check("Chinese lifetime summary combines logical size with the partial measured total",
            lifetimeZh.Contains("估算处理大小") && lifetimeZh.Contains("部分实测合计")
            && lifetimeZh.Contains("1 个未测卷") && lifetimeZh.Contains("1 条无实测记录"));

        Loc.SetLanguage("en");
        var completeEn = CleanAccounting.MeasuredSpaceText(complete);
        check("English complete measured history uses the measured-change label",
            completeEn.Contains("Measured free-space change") && completeEn.Contains(CleanAccounting.SignedBytes(-500))
            && !completeEn.Contains("Partial measured total") && !HasCjk(completeEn));
        var partialUnknownEn = CleanAccounting.MeasuredSpaceText(partialUnknown);
        var partialLegacyEn = CleanAccounting.MeasuredSpaceText(partialLegacy);
        var noneEn = CleanAccounting.MeasuredSpaceText(none);
        check("English partial and unknown history is localized without CJK",
            partialUnknownEn.Contains("Partial measured total")
            && partialUnknownEn.Contains("1 unmeasured volume(s)")
            && partialUnknownEn.Contains(CleanAccounting.SignedBytes(1500))
            && partialLegacyEn.Contains("Partial measured total")
            && partialLegacyEn.Contains("1 record(s) without measurement")
            && noneEn.Contains("Measured free-space change: not measured")
            && !noneEn.Contains("Partial measured total")
            && !HasCjk(partialUnknownEn) && !HasCjk(partialLegacyEn) && !HasCjk(noneEn));
        var lifetimeEn = CleanAccounting.LifetimeSummary([Entry(measuredA, unknownVolume)]);
        check("English lifetime summary is localized without CJK",
            lifetimeEn.Contains("Estimated processed size") && lifetimeEn.Contains("Partial measured total")
            && !HasCjk(lifetimeEn));

        Loc.SetLanguage("fr");
        var completeFr = CleanAccounting.MeasuredSpaceText(complete);
        check("French complete measured history uses the measured-change label without CJK",
            completeFr.Contains("Variation mesurée de l'espace libre")
            && completeFr.Contains(CleanAccounting.SignedBytes(-500))
            && !completeFr.Contains("Total partiel mesuré") && !HasCjk(completeFr));
        var partialUnknownFr = CleanAccounting.MeasuredSpaceText(partialUnknown);
        var partialLegacyFr = CleanAccounting.MeasuredSpaceText(partialLegacy);
        var noneFr = CleanAccounting.MeasuredSpaceText(none);
        check("French partial and unknown history is idiomatic without CJK",
            partialUnknownFr.Contains("Total partiel mesuré")
            && partialUnknownFr.Contains("1 volume(s) non mesuré(s)")
            && partialUnknownFr.Contains(CleanAccounting.SignedBytes(1500))
            && partialLegacyFr.Contains("Total partiel mesuré")
            && partialLegacyFr.Contains("1 enregistrement(s) sans mesure")
            && noneFr.Contains("non mesurée") && !noneFr.Contains("Total partiel mesuré")
            && !HasCjk(partialUnknownFr) && !HasCjk(partialLegacyFr) && !HasCjk(noneFr));
        var lifetimeFr = CleanAccounting.LifetimeSummary([Entry(measuredA, unknownVolume)]);
        check("French lifetime summary is localized without CJK",
            lifetimeFr.Contains("Taille estimée traitée") && lifetimeFr.Contains("Total partiel mesuré")
            && !HasCjk(lifetimeFr));
        Loc.SetLanguage("zh");
    }

    private static bool HasCjk(string text) => text.Any(ch =>
        ch is (>= '\u2E80' and <= '\u9FFF') or (>= '\uF900' and <= '\uFAFF') or (>= '\uFF00' and <= '\uFFEF'));

    private sealed class FakeSelectable : INotifyPropertyChanged
    {
        private bool _selected;
        public bool IsSelected
        {
            get => _selected;
            set { _selected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
