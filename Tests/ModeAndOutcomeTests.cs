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
            var session = VolumeSpaceSampler.Begin([@"C:\target\path"], Probe);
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
        check("Measured deltas sum only known measurements",
            CleanAccounting.SumMeasuredDelta([positive, afterFailed, negative]) == -500
            && CleanAccounting.SumMeasuredDelta([afterFailed]) is null
            && CleanAccounting.SumMeasuredDelta([]) is null);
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
        check("Tray, onboarding and scheduled entry points stay recycle-only with zero auto-empty in both modes",
            isolated.All(origin => CleanupEntryPointPolicy.IsRecycleOnly(origin)
                && CleanupEntryPointPolicy.ShouldAutoEmptyRecycleBinAfterClean(origin, CleanupMode.Careful) == false
                && CleanupEntryPointPolicy.ShouldAutoEmptyRecycleBinAfterClean(origin, CleanupMode.Safe) == false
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
                && CleanupEntryPointPolicy.AllowsPermanentDeletion(origin, CleanupMode.Safe)
                && !CleanupEntryPointPolicy.ShouldAutoEmptyRecycleBinAfterClean(origin, CleanupMode.Safe)));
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
        Loc.SetLanguage("fr");
        check("French accounting is localized",
            CleanAccounting.DispositionSummary(recycle).Contains("99 élément(s) déplacé(s) vers la Corbeille")
            && CleanAccounting.VolumeSpaceSummary(recycle.Volumes).Contains("Variation mesurée de l'espace libre"));
        Loc.SetLanguage("zh");
    }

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
