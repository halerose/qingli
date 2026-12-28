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
            CheckHistoryPartialUncertainty(check);
            CheckVolumeSampler(check);
            CheckUninstallVolumeAccounting(check);
            CheckRecycleBinEmptyStampRecheck(check);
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

    private static void CheckHistoryPartialUncertainty(Action<string, bool> check)
    {
        static HistoryEntry EntryWithPartialBeyondCap()
        {
            var failures = Enumerable.Range(0, HistoryRetention.MaxPathsPerEntry)
                .Select(i => new CleanFailure($@"C:\fixture\ordinary-{i}", "error", CleanFailureKind.MoveError))
                .Append(new CleanFailure(@"C:\fixture\partial-beyond-cap", "", CleanFailureKind.MoveError, MayBePartial: true))
                .ToList();
            return new HistoryEntry
            {
                Date = DateTime.Now, Trigger = "manual", ItemCount = 0, FreedBytes = 0, MovedEstimatedBytes = 0,
                Action = CleanAction.RecycleBin, Failures = failures, SkippedCount = 0, FailedCount = failures.Count,
            };
        }

        var log = new HistoryLog { Entries = [EntryWithPartialBeyondCap()] };
        HistoryRetention.TrimForStorage(log);
        var stored = log.Entries.Single();
        var reloaded = JsonSerializer.Deserialize<HistoryLog>(JsonSerializer.Serialize(log))!.Entries.Single();
        check("Saving a long failure list keeps MayBePartial after the 51st item is trimmed",
            stored.Failures.Count == HistoryRetention.MaxPathsPerEntry && stored.MayBePartial
            && stored.Failures.All(failure => !failure.MayBePartial)
            && reloaded.Failures.Count == HistoryRetention.MaxPathsPerEntry && reloaded.MayBePartial
            && reloaded.HasPartialUncertainty);

        string zhSummary = CleanAccounting.HistorySummaryText(reloaded);
        check("Chinese reloaded history keeps the partial-move wording after truncation",
            zhSummary.Contains("已确认移入回收站 0 项") && zhSummary.Contains("部分内容可能已移入回收站")
            && !zhSummary.Contains("没有项目移入回收站"));
        Loc.SetLanguage("en");
        string enSummary = CleanAccounting.HistorySummaryText(reloaded);
        check("English reloaded history keeps the partial-move wording after truncation",
            enSummary.Contains("Confirmed 0 item(s) moved to the Recycle Bin")
            && enSummary.Contains("may have been moved") && !enSummary.Contains("No items moved")
            && !HasCjk(enSummary));
        Loc.SetLanguage("fr");
        string frSummary = CleanAccounting.HistorySummaryText(reloaded);
        check("French reloaded history keeps the partial-move wording after truncation",
            frSummary.Contains("0 élément(s) confirmé(s) déplacé(s) vers la Corbeille")
            && frSummary.Contains("peut-être été déplacée") && !frSummary.Contains("Aucun élément déplacé")
            && !HasCjk(frSummary));
        Loc.SetLanguage("zh");

        var success = EntryWithPartialBeyondCap();
        success.ItemCount = 1;
        success.MovedEstimatedBytes = 1024;
        HistoryRetention.TrimEntry(success);
        var saved = JsonSerializer.Deserialize<HistoryEntry>(JsonSerializer.Serialize(success))!;
        foreach (var (language, movement, warning) in new[] {
            ("en", "Moved 1 item", "may have been moved"), ("fr", "1 élément(s) déplacé", "peut-être été déplacée"),
            ("zh", "已移入回收站 1 项", "部分内容可能已移入回收站") })
        {
            Loc.SetLanguage(language);
            var summary = CleanAccounting.HistorySummaryText(saved);
            check($"One success and a trimmed 51st partial failure remain visible in {language}",
                saved.Failures.Count == 50 && saved.MayBePartial && summary.Contains(movement) && summary.Contains(warning));
        }

        // Older history files have no persisted MayBePartial flag: keep the
        // fallback to the per-failure flag so their wording stays correct.
        var node = JsonNode.Parse(JsonSerializer.Serialize(new HistoryLog { Entries = [EntryWithPartialBeyondCap()] }))!.AsObject();
        node["Entries"]![0]!.AsObject().Remove("MayBePartial");
        var legacy = JsonSerializer.Deserialize<HistoryLog>(node.ToJsonString())!.Entries.Single();
        check("Legacy history without the persisted flag falls back to MayBePartial failures",
            !legacy.MayBePartial && legacy.HasPartialUncertainty
            && CleanAccounting.HistorySummaryText(legacy).Contains("已确认移入回收站 0 项")
            && !CleanAccounting.HistorySummaryText(legacy).Contains("没有项目移入回收站"));
    }

    private static void CheckUninstallVolumeAccounting(Action<string, bool> check)
    {
        var measured = new VolumeSpaceDelta(@"C:\", @"\\?\Volume{apps}\", 77, 1000, 3000);
        var onlyNoPath = VolumeSpaceSampler.IncludeUnlocatedVolumes([], ["Opera"]);
        var onlySummary = CleanAccounting.SummarizeMeasuredSpace(
            [new HistoryEntry { Volumes = onlyNoPath.ToList() }]);
        check("An uninstall batch without an install location records an explicit unknown volume",
            onlyNoPath.Count == 1 && onlyNoPath[0] is { VolumeGuid: "", Delta: null, RootPath: "Opera" }
            && onlySummary is { HasMeasurement: false, IsComplete: false, MeasuredVolumes: 0, UnknownVolumes: 1 }
            && CleanAccounting.MeasuredSpaceText(onlySummary).Contains("未能测量"));

        var mixed = VolumeSpaceSampler.IncludeUnlocatedVolumes([measured], ["Opera"]);
        var mixedSummary = CleanAccounting.SummarizeMeasuredSpace(
            [new HistoryEntry { Volumes = mixed.ToList() }]);
        string mixedZh = CleanAccounting.MeasuredSpaceText(mixedSummary);
        check("A mixed known and unknown uninstall batch stays a partial measured total",
            mixed.Count == 2 && mixed.Count(volume => volume.IsMeasured) == 1 && mixed.Count(volume => !volume.IsMeasured) == 1
            && mixedSummary is { HasMeasurement: true, IsComplete: false, Delta: 2000, MeasuredVolumes: 1, UnknownVolumes: 1 }
            && mixedZh.Contains("部分实测合计") && mixedZh.Contains("1 个未测目标")
            && CleanAccounting.VolumeSpaceSummary(mixed).Contains("Opera") && CleanAccounting.VolumeSpaceSummary(mixed).Contains("未能测量"));

        Loc.SetLanguage("en");
        check("English marks the unknown uninstall volume",
            CleanAccounting.MeasuredSpaceText(mixedSummary).Contains("1 unmeasured target(s)")
            && CleanAccounting.VolumeSpaceSummary(mixed).Contains("Opera")
            && CleanAccounting.VolumeSpaceSummary(mixed).Contains("not measured"));
        Loc.SetLanguage("fr");
        check("French marks the unknown uninstall volume",
            CleanAccounting.MeasuredSpaceText(mixedSummary).Contains("1 cible(s) non mesurée(s)")
            && CleanAccounting.VolumeSpaceSummary(mixed).Contains("Opera")
            && CleanAccounting.VolumeSpaceSummary(mixed).Contains("non mesurée"));
        Loc.SetLanguage("zh");
        check("Install-location detection rejects empty, UNC and unresolvable paths",
            !VolumeSpaceSampler.CanLocateTargetVolume(null)
            && !VolumeSpaceSampler.CanLocateTargetVolume("  ")
            && !VolumeSpaceSampler.CanLocateTargetVolume(@"\\server\share\app")
            && !VolumeSpaceSampler.CanLocateTargetVolume(@"C:\Apps\Opera", _ => null)
            && VolumeSpaceSampler.CanLocateTargetVolume(@"C:\Apps\Opera", _ => @"C:\"));
    }

    private sealed class BinProgress : IProgress<TrashVolumeResult>
    {
        public List<TrashVolumeResult> Results { get; } = [];
        public void Report(TrashVolumeResult result) => Results.Add(result);
    }

    private static void CheckVolumeEvidence(Action<string, bool> check, RecycleBinVolumeStamp first, RecycleBinVolumeStamp second)
    {
        int calls = 0, reads = 0;
        var progress = new BinProgress();
        VolumeSpaceProbe Probe(string root)
        {
            var stamp = root == first.RootPath ? first : second;
            return new(stamp.VolumeGuid, stamp.SerialNumber, calls == 0 ? 300 : 100);
        }
        RecycleBin.BinRead Read(string root) => new(calls == 0 ? (16, 1) : (0, 0), 0);
        TrashVolumeResult Run(int code, Func<string, RecycleBin.BinRead>? read = null)
        {
            calls = reads = 0;
            return RecycleBin.EmptyVolumes([first.RootPath], read ?? Read, _ => { calls++; return code; },
                [first], Probe, progress).Volumes.Single();
        }

        var done = Run(0);
        check("Only S_OK with same-volume empty evidence counts and negative deltas survive",
            done.Status == TrashVolumeStatus.Emptied && done.SpaceDelta.Delta == -200 && calls == 1 &&
            done.Before?.Count == 1 && done.After?.Count == 0 && progress.Results.Single() == done);
        check("Pre-empty and unknown bins never issue a call",
            Run(0, _ => new((0, 0), 0)).Status == TrashVolumeStatus.AlreadyEmpty && calls == 0 &&
            Run(0, _ => throw new IOException()).Status == TrashVolumeStatus.Unverified && calls == 0);
        check("Remaining and unknown results cannot claim success",
            Run(0, _ => new((4, 2), 0)).Status == TrashVolumeStatus.Remaining && calls == 1 &&
            Run(0, r => calls == 0 ? Read(r) : new(null, -1)).Status == TrashVolumeStatus.Unverified && calls == 1);
        const int busy = unchecked((int)0x800700AA), sharing = unchecked((int)0x80070020);
        check("Only busy reads retry, twice at most",
            Run(0, r => ++reads <= 2 ? new(null, busy) : Read(r)).Status == TrashVolumeStatus.Emptied &&
            reads == 4 && calls == 1 &&
            Run(0, _ => { reads++; return new(null, sharing); }).Status == TrashVolumeStatus.Unverified && reads == 3 && calls == 0);
        foreach (int code in new[] { unchecked((int)0x8000FFFF), unchecked((int)0x80070002) })
            check("Benign errors with verified zero mean currently empty",
                Run(code).Status == TrashVolumeStatus.CurrentlyEmpty && calls == 1);
        foreach (string language in new[] { "zh", "fr", "en" })
        {
            Loc.SetLanguage(language);
            check("No raw HRESULT in " + language, new[] { busy, sharing, -1, unchecked((int)0x80070005) }
                .All(code => Run(code) is { Called: true } item && item.HResult == code &&
                    !item.Message.Contains("0x") && item.Status != TrashVolumeStatus.Emptied && calls == 1));
        }
        Loc.SetLanguage("zh");
        calls = 0;
        string[] roots = [first.RootPath, second.RootPath];
        var alias = first with { RootPath = second.RootPath };
        var once = RecycleBin.EmptyVolumes(roots, Read, _ => { calls++; return 0; }, [first, alias],
            _ => Probe(first.RootPath));
        check("Two letters with one volume empty only once", once.Requested == 1 && calls == 1);

        var stampC = new RecycleBinVolumeStamp(@"C:\", @"\\?\Volume{c}\", 11, "");
        var stampD = stampC with { RootPath = @"D:\" };
        var stampE = new RecycleBinVolumeStamp(@"E:\", @"\\?\Volume{e}\", 22, "");
        VolumeSpaceProbe AliasProbe(string root, bool swappedD, bool swappedE = false) =>
            root == stampD.RootPath && swappedD
                ? new(@"\\?\Volume{swapped}\", 99, 100)
                : root == stampE.RootPath && swappedE
                    ? new(@"\\?\Volume{swapped-e}\", 77, 200)
                    : root == stampE.RootPath
                        ? new(stampE.VolumeGuid, stampE.SerialNumber, 200)
                        : new(stampC.VolumeGuid, stampC.SerialNumber, 100);

        var ordered = new List<string>();
        bool swappedD = false;
        var aliasSwap = RecycleBin.EmptyVolumes([stampC.RootPath, stampD.RootPath, stampE.RootPath],
            root => new(ordered.Contains(root) ? (0, 0) : (16, 1), 0),
            root => { ordered.Add(root); if (root == stampC.RootPath) swappedD = true; return 0; },
            [stampC, stampD, stampE],
            root => AliasProbe(root, swappedD));
        check("A deduplicated alias drive swapped while an earlier drive empties stops later volumes",
            aliasSwap.Requested == 1 && ordered.SequenceEqual([stampC.RootPath])
            && aliasSwap.Volumes.Any(volume => volume.Stamp.RootPath == stampD.RootPath
                && volume is { Called: false, Status: TrashVolumeStatus.VolumeChanged })
            && aliasSwap.Volumes.All(volume => volume.Stamp.RootPath != stampE.RootPath)
            && aliasSwap.Failures.Single().Contains(stampD.RootPath));

        ordered.Clear();
        swappedD = false;
        var aliasSwapAtEnd = RecycleBin.EmptyVolumes([stampC.RootPath, stampD.RootPath, stampE.RootPath],
            root => new(ordered.Contains(root) ? (0, 0) : (16, 1), 0),
            root => { ordered.Add(root); if (root == stampE.RootPath) swappedD = true; return 0; },
            [stampC, stampD, stampE],
            root => AliasProbe(root, swappedD));
        check("A deduplicated alias drive swapped during the last volume is reported before the batch ends",
            aliasSwapAtEnd.Requested == 2 && ordered.SequenceEqual([stampC.RootPath, stampE.RootPath])
            && aliasSwapAtEnd.Volumes.Any(volume => volume.Stamp.RootPath == stampD.RootPath
                && volume.Status == TrashVolumeStatus.VolumeChanged)
            && aliasSwapAtEnd.Failures.Single().Contains(stampD.RootPath));

        ordered.Clear();
        swappedD = false;
        var aliasSwapBeforeNext = RecycleBin.EmptyVolumes([stampE.RootPath, stampC.RootPath, stampD.RootPath],
            root => new(ordered.Contains(root) ? (0, 0) : (16, 1), 0),
            root => { ordered.Add(root); if (root == stampE.RootPath) swappedD = true; return 0; },
            [stampE, stampC, stampD],
            root => AliasProbe(root, swappedD));
        check("A swapped alias blocks the next physical volume even when it belongs to a later drive",
            aliasSwapBeforeNext.Requested == 1 && ordered.SequenceEqual([stampE.RootPath])
            && aliasSwapBeforeNext.Volumes.Any(volume => volume.Stamp.RootPath == stampD.RootPath
                && volume.Status == TrashVolumeStatus.VolumeChanged)
            && aliasSwapBeforeNext.Failures.Single().Contains(stampD.RootPath));

        ordered.Clear();
        swappedD = false;
        using var cancelWithSwap = new CancellationTokenSource();
        var cancelAndAliasSwap = RecycleBin.EmptyVolumes([stampC.RootPath, stampD.RootPath, stampE.RootPath],
            root => new(ordered.Contains(root) ? (0, 0) : (16, 1), 0),
            root =>
            {
                ordered.Add(root);
                if (root == stampE.RootPath) { swappedD = true; cancelWithSwap.Cancel(); }
                return 0;
            },
            [stampC, stampD, stampE],
            root => AliasProbe(root, swappedD),
            cancellationToken: cancelWithSwap.Token);
        check("Cancelling during the last volume still reports a swapped alias drive",
            cancelAndAliasSwap.Cancelled && cancelAndAliasSwap.Requested == 2
            && ordered.SequenceEqual([stampC.RootPath, stampE.RootPath])
            && cancelAndAliasSwap.Volumes.Any(volume => volume.Stamp.RootPath == stampD.RootPath
                && volume is { Called: false, Status: TrashVolumeStatus.VolumeChanged })
            && cancelAndAliasSwap.Failures.Single().Contains(stampD.RootPath));

        ordered.Clear();
        swappedD = false;
        bool swappedE = false;
        var volumeAndAliasSwap = RecycleBin.EmptyVolumes([stampC.RootPath, stampD.RootPath, stampE.RootPath],
            root => new(ordered.Contains(root) ? (0, 0) : (16, 1), 0),
            root =>
            {
                ordered.Add(root);
                if (root == stampE.RootPath) { swappedD = true; swappedE = true; }
                return 0;
            },
            [stampC, stampD, stampE],
            root => AliasProbe(root, swappedD, swappedE));
        check("Swapping the active volume and an alias together reports both without re-emptying",
            volumeAndAliasSwap.Requested == 1 && !volumeAndAliasSwap.Cancelled
            && ordered.SequenceEqual([stampC.RootPath, stampE.RootPath])
            && volumeAndAliasSwap.Volumes.Count == 3
            && volumeAndAliasSwap.Volumes.Count(volume => volume.Stamp.RootPath == stampD.RootPath
                && volume is { Called: false, Status: TrashVolumeStatus.VolumeChanged }) == 1
            && volumeAndAliasSwap.Volumes.Count(volume => volume.Stamp.RootPath == stampE.RootPath
                && volume is { Called: true, Status: TrashVolumeStatus.VolumeChanged }) == 1
            && volumeAndAliasSwap.Failures.Count == 2
            && volumeAndAliasSwap.Failures.Any(failure => failure.Contains(stampD.RootPath))
            && volumeAndAliasSwap.Failures.Any(failure => failure.Contains(stampE.RootPath)));

        var stampG = new RecycleBinVolumeStamp(@"G:\", @"\\?\Volume{g}\", 44, "");

        using var preCancelled = new CancellationTokenSource();
        preCancelled.Cancel();
        foreach (var unprobeable in new[] { false, true })
        {
            var preCancelQueries = new List<string>();
            var preCancelEmpties = new List<string>();
            VolumeSpaceProbe PreCancelProbe(string root) =>
                unprobeable && root == stampD.RootPath ? default : AliasProbe(root, swappedD: true);
            var preCancel = RecycleBin.EmptyVolumes([stampC.RootPath, stampD.RootPath, stampE.RootPath],
                root => { preCancelQueries.Add(root); return new((16, 1), 0); },
                root => { preCancelEmpties.Add(root); return 0; },
                [stampC, stampD, stampE], PreCancelProbe, cancellationToken: preCancelled.Token);
            check(unprobeable
                    ? "A pre-cancelled emptying reports an unprobeable alias drive without querying or emptying"
                    : "A pre-cancelled emptying reports a swapped alias drive without querying or emptying",
                preCancel.Cancelled && preCancel.Requested == 0
                && preCancel.Volumes.Count == 1
                && preCancel.Volumes.Single().Stamp.RootPath == stampD.RootPath
                && preCancel.Volumes.Single() is { Called: false, Status: TrashVolumeStatus.VolumeChanged }
                && preCancel.Failures.Count == 1 && preCancel.Failures.Single().Contains(stampD.RootPath)
                && preCancelQueries.Count == 0 && preCancelEmpties.Count == 0);
        }

        var priorVolumeProbe = RecycleBin.TestVolumeProbe;
        try
        {
            RecycleBin.TestVolumeProbe = root => root == stampD.RootPath
                ? new VolumeSpaceProbe(@"\\?\Volume{swapped}", 99, 100)
                : new VolumeSpaceProbe(stampC.VolumeGuid, stampC.SerialNumber, 100);
            using var asyncPreCancelled = new CancellationTokenSource();
            asyncPreCancelled.Cancel();
            var asyncPreCancel = RecycleBin.EmptyAsync([stampC.RootPath, stampD.RootPath, stampE.RootPath],
                [stampC, stampD, stampE], cancellationToken: asyncPreCancelled.Token).GetAwaiter().GetResult();
            check("A pre-cancelled EmptyAsync still reports a swapped alias drive without emptying",
                asyncPreCancel.Cancelled && asyncPreCancel.Requested == 0
                && asyncPreCancel.Volumes.Count == 1
                && asyncPreCancel.Volumes.Single().Stamp.RootPath == stampD.RootPath
                && asyncPreCancel.Volumes.Single() is { Called: false, Status: TrashVolumeStatus.VolumeChanged }
                && asyncPreCancel.Failures.Count == 1 && asyncPreCancel.Failures.Single().Contains(stampD.RootPath));
        }
        finally
        {
            RecycleBin.TestVolumeProbe = priorVolumeProbe;
        }

        foreach (var cancelPreflight in new[] { false, true })
        {
            var preflightQueries = new List<string>();
            var preflightEmpties = new List<string>();
            var preflightProbes = new List<string>();
            bool swappedDuringPreflight = false;
            using var preflightCancelSource = new CancellationTokenSource();
            var preflightInterleave = RecycleBin.EmptyVolumes([stampC.RootPath, stampD.RootPath, stampE.RootPath],
                root => { preflightQueries.Add(root); return new((16, 1), 0); },
                root => { preflightEmpties.Add(root); return 0; },
                [stampC, stampD, stampE],
                root =>
                {
                    preflightProbes.Add(root);
                    if (root == stampE.RootPath)
                    {
                        swappedDuringPreflight = true;
                        if (cancelPreflight) preflightCancelSource.Cancel();
                        return new(@"\\?\Volume{swapped-e}", 77, 200);
                    }
                    if (root == stampD.RootPath && swappedDuringPreflight)
                        return new(@"\\?\Volume{swapped}", 99, 100);
                    return new(stampC.VolumeGuid, stampC.SerialNumber, 100);
                },
                cancellationToken: preflightCancelSource.Token);
            check(cancelPreflight
                    ? "Cancellation with a failed preflight still reports the swapped alias without emptying"
                    : "An alias swapped while a later drive fails preflight is reported together without emptying",
                preflightInterleave.Cancelled == cancelPreflight && preflightInterleave.Requested == 0
                && preflightInterleave.Volumes.Count == 2
                && preflightInterleave.Volumes.Count(volume => volume.Stamp.RootPath == stampE.RootPath
                    && volume is { Called: false, Status: TrashVolumeStatus.VolumeChanged }) == 1
                && preflightInterleave.Volumes.Count(volume => volume.Stamp.RootPath == stampD.RootPath
                    && volume is { Called: false, Status: TrashVolumeStatus.VolumeChanged }) == 1
                && preflightInterleave.Failures.Count == 2
                && preflightInterleave.Failures.Count(failure => failure.Contains(stampE.RootPath)) == 1
                && preflightInterleave.Failures.Count(failure => failure.Contains(stampD.RootPath)) == 1
                && preflightEmpties.Count == 0 && preflightQueries.Count == 0
                && preflightProbes.SequenceEqual([stampC.RootPath, stampD.RootPath, stampE.RootPath, stampD.RootPath]));
        }

        var stampDistinctD = new RecycleBinVolumeStamp(@"D:\", @"\\?\Volume{d}\", 33, "");
        var stampDistinctF = new RecycleBinVolumeStamp(@"F:\", @"\\?\Volume{f}\", 44, "");

        using var cancelFirstPreflight = new CancellationTokenSource();
        var firstPreflightProbes = new List<string>();
        var firstPreflightQueries = new List<string>();
        var firstPreflightEmpties = new List<string>();
        var cancelledFirstPreflight = RecycleBin.EmptyVolumes(
            [stampC.RootPath, stampDistinctD.RootPath, stampE.RootPath],
            root => { firstPreflightQueries.Add(root); return new((16, 1), 0); },
            root => { firstPreflightEmpties.Add(root); return 0; },
            [stampC, stampDistinctD, stampE],
            root =>
            {
                firstPreflightProbes.Add(root);
                if (root == stampC.RootPath) cancelFirstPreflight.Cancel();
                return root switch
                {
                    @"D:\" => new VolumeSpaceProbe(stampDistinctD.VolumeGuid, stampDistinctD.SerialNumber, 200),
                    @"E:\" => new VolumeSpaceProbe(stampE.VolumeGuid, stampE.SerialNumber, 300),
                    _ => new VolumeSpaceProbe(stampC.VolumeGuid, stampC.SerialNumber, 100),
                };
            },
            cancellationToken: cancelFirstPreflight.Token);
        check("Cancellation during the first preflight probe never touches later volumes",
            cancelledFirstPreflight.Cancelled && cancelledFirstPreflight.Requested == 0
            && firstPreflightProbes.SequenceEqual([stampC.RootPath])
            && firstPreflightProbes.Count(root => root == stampDistinctD.RootPath) == 0
            && firstPreflightProbes.Count(root => root == stampE.RootPath) == 0
            && firstPreflightQueries.Count == 0 && firstPreflightEmpties.Count == 0
            && cancelledFirstPreflight.Volumes.Count == 0 && cancelledFirstPreflight.Failures.Count == 0);

        using var cancelMiddlePreflight = new CancellationTokenSource();
        var middlePreflightProbes = new List<string>();
        var middlePreflightQueries = new List<string>();
        var middlePreflightEmpties = new List<string>();
        var cancelledMiddlePreflight = RecycleBin.EmptyVolumes(
            [stampC.RootPath, stampDistinctD.RootPath, stampE.RootPath],
            root => { middlePreflightQueries.Add(root); return new((16, 1), 0); },
            root => { middlePreflightEmpties.Add(root); return 0; },
            [stampC, stampDistinctD, stampE],
            root =>
            {
                middlePreflightProbes.Add(root);
                if (root == stampDistinctD.RootPath) cancelMiddlePreflight.Cancel();
                return root switch
                {
                    @"D:\" => new VolumeSpaceProbe(stampDistinctD.VolumeGuid, stampDistinctD.SerialNumber, 200),
                    @"E:\" => new VolumeSpaceProbe(stampE.VolumeGuid, stampE.SerialNumber, 300),
                    _ => new VolumeSpaceProbe(stampC.VolumeGuid, stampC.SerialNumber, 100),
                };
            },
            cancellationToken: cancelMiddlePreflight.Token);
        check("Cancellation during a middle preflight probe never touches the next volume",
            cancelledMiddlePreflight.Cancelled && cancelledMiddlePreflight.Requested == 0
            && middlePreflightProbes.SequenceEqual([stampC.RootPath, stampDistinctD.RootPath])
            && middlePreflightProbes.Count(root => root == stampE.RootPath) == 0
            && middlePreflightQueries.Count == 0 && middlePreflightEmpties.Count == 0
            && cancelledMiddlePreflight.Volumes.Count == 0 && cancelledMiddlePreflight.Failures.Count == 0);

        using var cancelAliasPreflight = new CancellationTokenSource();
        var aliasPreflightProbes = new List<string>();
        var aliasPreflightQueries = new List<string>();
        var aliasPreflightEmpties = new List<string>();
        var cancelledAliasPreflight = RecycleBin.EmptyVolumes(
            [stampC.RootPath, stampD.RootPath, stampE.RootPath, stampDistinctF.RootPath],
            root => { aliasPreflightQueries.Add(root); return new((16, 1), 0); },
            root => { aliasPreflightEmpties.Add(root); return 0; },
            [stampC, stampD, stampE, stampDistinctF],
            root =>
            {
                aliasPreflightProbes.Add(root);
                if (root == stampC.RootPath) cancelAliasPreflight.Cancel();
                return root switch
                {
                    @"D:\" => new VolumeSpaceProbe(@"\\?\Volume{swapped}", 99, 100),
                    @"E:\" => new VolumeSpaceProbe(stampE.VolumeGuid, stampE.SerialNumber, 200),
                    @"F:\" => new VolumeSpaceProbe(stampDistinctF.VolumeGuid, stampDistinctF.SerialNumber, 300),
                    _ => new VolumeSpaceProbe(stampC.VolumeGuid, stampC.SerialNumber, 100),
                };
            },
            cancellationToken: cancelAliasPreflight.Token);
        check("Preflight cancellation still reports a swapped alias without touching later volumes",
            cancelledAliasPreflight.Cancelled && cancelledAliasPreflight.Requested == 0
            && aliasPreflightProbes.SequenceEqual([stampC.RootPath, stampD.RootPath])
            && aliasPreflightProbes.Count(root => root == stampE.RootPath) == 0
            && aliasPreflightProbes.Count(root => root == stampDistinctF.RootPath) == 0
            && aliasPreflightQueries.Count == 0 && aliasPreflightEmpties.Count == 0
            && cancelledAliasPreflight.Volumes.Count == 1
            && cancelledAliasPreflight.Volumes.Single().Stamp.RootPath == stampD.RootPath
            && cancelledAliasPreflight.Volumes.Single() is { Called: false, Status: TrashVolumeStatus.VolumeChanged }
            && cancelledAliasPreflight.Failures.Count == 1
            && cancelledAliasPreflight.Failures.Single().Contains(stampD.RootPath));

        var duplicateAccounting = RecycleBin.EmptyVolumes([stampC.RootPath, stampD.RootPath, stampE.RootPath],
            root => new((16, 1), 0),
            root => 0,
            [stampC, stampD, stampE],
            root => root switch
            {
                @"D:\" => new VolumeSpaceProbe(@"\\?\Volume{swapped}", 99, 100),
                @"E:\" => new VolumeSpaceProbe(@"\\?\Volume{swapped-e}", 77, 200),
                _ => new VolumeSpaceProbe(stampC.VolumeGuid, stampC.SerialNumber, 100),
            });
        check("A preflight-mismatched alias and later drive are each reported once",
            !duplicateAccounting.Cancelled && duplicateAccounting.Requested == 0
            && duplicateAccounting.Volumes.Count == 2
            && duplicateAccounting.Volumes.Count(volume => volume.Stamp.RootPath == stampD.RootPath) == 1
            && duplicateAccounting.Volumes.Count(volume => volume.Stamp.RootPath == stampE.RootPath) == 1
            && duplicateAccounting.Failures.Count == 2
            && duplicateAccounting.Failures.Count(failure => failure.Contains(stampD.RootPath)) == 1
            && duplicateAccounting.Failures.Count(failure => failure.Contains(stampE.RootPath)) == 1);

        using var cancelDuringAliasProbe = new CancellationTokenSource();
        var cancelDuringProbeQueries = new List<string>();
        var cancelDuringProbeEmpties = new List<string>();
        int aliasProbesAfterEmpty = 0;
        var cancelledAtAlias = RecycleBin.EmptyVolumes([stampC.RootPath, stampD.RootPath, stampE.RootPath],
            root =>
            {
                cancelDuringProbeQueries.Add(root);
                return root == stampE.RootPath
                    ? new((0, 0), 0)
                    : new(cancelDuringProbeEmpties.Contains(root) ? (0, 0) : (16, 1), 0);
            },
            root => { cancelDuringProbeEmpties.Add(root); return 0; },
            [stampC, stampD, stampE],
            root =>
            {
                if (root == stampD.RootPath && cancelDuringProbeEmpties.Contains(stampC.RootPath)
                    && !cancelDuringAliasProbe.IsCancellationRequested)
                {
                    aliasProbesAfterEmpty++;
                    cancelDuringAliasProbe.Cancel();
                }
                return AliasProbe(root, swappedD: false);
            },
            cancellationToken: cancelDuringAliasProbe.Token);
        check("Cancellation during an alias probe after an empty never queries or reports the next drive",
            cancelledAtAlias.Cancelled && cancelledAtAlias.Requested == 1
            && cancelDuringProbeEmpties.SequenceEqual([stampC.RootPath])
            && cancelDuringProbeQueries.All(root => root == stampC.RootPath)
            && !cancelDuringProbeQueries.Contains(stampE.RootPath)
            && aliasProbesAfterEmpty == 1
            && cancelledAtAlias.Volumes.Count == 1
            && cancelledAtAlias.Volumes.Single().Stamp.RootPath == stampC.RootPath
            && cancelledAtAlias.Volumes.Single().Status == TrashVolumeStatus.Emptied
            && cancelledAtAlias.Failures.Count == 0);

        using var cancelSwapAlias = new CancellationTokenSource();
        var cancelSwapQueries = new List<string>();
        var cancelSwapEmpties = new List<string>();
        var cancelledWithAliasSwap = RecycleBin.EmptyVolumes([stampC.RootPath, stampD.RootPath, stampE.RootPath],
            root =>
            {
                cancelSwapQueries.Add(root);
                return root == stampE.RootPath
                    ? new((0, 0), 0)
                    : new(cancelSwapEmpties.Contains(root) ? (0, 0) : (16, 1), 0);
            },
            root => { cancelSwapEmpties.Add(root); return 0; },
            [stampC, stampD, stampE],
            root =>
            {
                if (root == stampD.RootPath && cancelSwapEmpties.Contains(stampC.RootPath)
                    && !cancelSwapAlias.IsCancellationRequested)
                {
                    cancelSwapAlias.Cancel();
                    return new(@"\\?\Volume{swapped}", 99, 100);
                }
                return AliasProbe(root, swappedD: false);
            },
            cancellationToken: cancelSwapAlias.Token);
        check("Cancellation and alias swap in the same alias probe report the alias and never touch the next drive",
            cancelledWithAliasSwap.Cancelled && cancelledWithAliasSwap.Requested == 1
            && cancelSwapEmpties.SequenceEqual([stampC.RootPath])
            && cancelSwapQueries.All(root => root == stampC.RootPath)
            && cancelledWithAliasSwap.Volumes.Count == 2
            && cancelledWithAliasSwap.Volumes.Count(volume => volume.Stamp.RootPath == stampD.RootPath
                && volume is { Called: false, Status: TrashVolumeStatus.VolumeChanged }) == 1
            && cancelledWithAliasSwap.Volumes.All(volume => volume.Stamp.RootPath != stampE.RootPath)
            && cancelledWithAliasSwap.Failures.Count == 1
            && cancelledWithAliasSwap.Failures.Single().Contains(stampD.RootPath));

        var stampF = stampC with { RootPath = @"F:\" };
        using var cancelThenSwapLaterAlias = new CancellationTokenSource();
        var laterAliasQueries = new List<string>();
        var laterAliasEmpties = new List<string>();
        var cancelledWithLaterAliasSwap = RecycleBin.EmptyVolumes(
            [stampC.RootPath, stampD.RootPath, stampF.RootPath, stampE.RootPath],
            root =>
            {
                laterAliasQueries.Add(root);
                return root == stampE.RootPath
                    ? new((0, 0), 0)
                    : new(laterAliasEmpties.Contains(root) ? (0, 0) : (16, 1), 0);
            },
            root => { laterAliasEmpties.Add(root); return 0; },
            [stampC, stampD, stampF, stampE],
            root =>
            {
                if (laterAliasEmpties.Contains(stampC.RootPath))
                {
                    if (root == stampD.RootPath && !cancelThenSwapLaterAlias.IsCancellationRequested)
                    {
                        cancelThenSwapLaterAlias.Cancel();
                        return new(stampC.VolumeGuid, stampC.SerialNumber, 100);
                    }
                    if (root == stampF.RootPath)
                        return new(@"\\?\Volume{swapped-f}", 66, 100);
                }
                return root == stampE.RootPath
                    ? new(stampE.VolumeGuid, stampE.SerialNumber, 200)
                    : new(stampC.VolumeGuid, stampC.SerialNumber, 100);
            },
            cancellationToken: cancelThenSwapLaterAlias.Token);
        check("Cancellation on one alias still records a later swapped alias without touching the next drive",
            cancelledWithLaterAliasSwap.Cancelled && cancelledWithLaterAliasSwap.Requested == 1
            && laterAliasEmpties.SequenceEqual([stampC.RootPath])
            && laterAliasQueries.All(root => root == stampC.RootPath)
            && cancelledWithLaterAliasSwap.Volumes.Count == 2
            && cancelledWithLaterAliasSwap.Volumes.Count(volume => volume.Stamp.RootPath == stampF.RootPath
                && volume is { Called: false, Status: TrashVolumeStatus.VolumeChanged }) == 1
            && cancelledWithLaterAliasSwap.Volumes.All(volume => volume.Stamp.RootPath != stampE.RootPath)
            && cancelledWithLaterAliasSwap.Volumes.All(volume => volume.Stamp.RootPath != stampD.RootPath)
            && cancelledWithLaterAliasSwap.Failures.Count == 1
            && cancelledWithLaterAliasSwap.Failures.Single().Contains(stampF.RootPath));

        using var cancelWithFollowup = new CancellationTokenSource();
        var followupEmpties = new List<string>();
        var followupQueries = new List<string>();
        bool followupSwappedD = false;
        var cancelledWithFollowup = RecycleBin.EmptyVolumes(
            [stampC.RootPath, stampD.RootPath, stampE.RootPath, stampG.RootPath],
            root => { followupQueries.Add(root); return new(followupEmpties.Contains(root) ? (0, 0) : (16, 1), 0); },
            root =>
            {
                followupEmpties.Add(root);
                if (root == stampE.RootPath) { followupSwappedD = true; cancelWithFollowup.Cancel(); }
                return 0;
            },
            [stampC, stampD, stampE, stampG],
            root => root == stampG.RootPath
                ? new VolumeSpaceProbe(stampG.VolumeGuid, stampG.SerialNumber, 300)
                : AliasProbe(root, followupSwappedD),
            cancellationToken: cancelWithFollowup.Token);
        check("Cancellation with an alias swap during a volume never starts a later drive or re-empties",
            cancelledWithFollowup.Cancelled && cancelledWithFollowup.Requested == 2
            && followupEmpties.SequenceEqual([stampC.RootPath, stampE.RootPath])
            && followupQueries.All(root => root == stampC.RootPath || root == stampE.RootPath)
            && cancelledWithFollowup.Volumes.Count(volume => volume.Stamp.RootPath == stampD.RootPath
                && volume is { Called: false, Status: TrashVolumeStatus.VolumeChanged }) == 1
            && cancelledWithFollowup.Volumes.All(volume => volume.Stamp.RootPath != stampG.RootPath)
            && cancelledWithFollowup.Failures.Count == 1
            && cancelledWithFollowup.Failures.Single().Contains(stampD.RootPath));

        var swapFollowupEmpties = new List<string>();
        var swapFollowupQueries = new List<string>();
        bool swapFollowupSwappedD = false, swapFollowupSwappedE = false;
        var swappedWithFollowup = RecycleBin.EmptyVolumes(
            [stampC.RootPath, stampD.RootPath, stampE.RootPath, stampG.RootPath],
            root => { swapFollowupQueries.Add(root); return new(swapFollowupEmpties.Contains(root) ? (0, 0) : (16, 1), 0); },
            root =>
            {
                swapFollowupEmpties.Add(root);
                if (root == stampE.RootPath) { swapFollowupSwappedD = true; swapFollowupSwappedE = true; }
                return 0;
            },
            [stampC, stampD, stampE, stampG],
            root => root == stampG.RootPath
                ? new VolumeSpaceProbe(stampG.VolumeGuid, stampG.SerialNumber, 300)
                : AliasProbe(root, swapFollowupSwappedD, swapFollowupSwappedE));
        check("Swapping the active volume and alias together never starts a later drive or re-empties",
            !swappedWithFollowup.Cancelled && swappedWithFollowup.Requested == 1
            && swapFollowupEmpties.SequenceEqual([stampC.RootPath, stampE.RootPath])
            && swapFollowupQueries.All(root => root == stampC.RootPath || root == stampE.RootPath)
            && swappedWithFollowup.Volumes.Count == 3
            && swappedWithFollowup.Volumes.Count(volume => volume.Stamp.RootPath == stampD.RootPath
                && volume is { Called: false, Status: TrashVolumeStatus.VolumeChanged }) == 1
            && swappedWithFollowup.Volumes.Count(volume => volume.Stamp.RootPath == stampE.RootPath
                && volume is { Called: true, Status: TrashVolumeStatus.VolumeChanged }) == 1
            && swappedWithFollowup.Volumes.All(volume => volume.Stamp.RootPath != stampG.RootPath)
            && swappedWithFollowup.Failures.Count == 2
            && swappedWithFollowup.Failures.Count(failure => failure.Contains(stampD.RootPath)) == 1
            && swappedWithFollowup.Failures.Count(failure => failure.Contains(stampE.RootPath)) == 1);

        calls = 0;
        using var cancel = new CancellationTokenSource();
        var cancelled = RecycleBin.EmptyVolumes(roots, Read, _ => { calls++; cancel.Cancel(); return 0; },
            [first, second], Probe, cancellationToken: cancel.Token);
        check("Cancellation still collects current evidence and skips next volume",
            cancelled.Cancelled && cancelled.Requested == 1 && cancelled.Volumes.Single().After?.Count == 0 && calls == 1);
        calls = 0;
        var changed = RecycleBin.EmptyVolumes(roots, r => { reads++; return Read(r); },
            _ => { calls++; reads = 0; return 0; }, [first, second],
            r => calls != 0 && reads != 0 ? Probe(r) with { SerialNumber = 0 } : Probe(r));
        check("Swap during readback stops later volumes and discards wrong evidence",
            changed.Requested == 0 && calls == 1 && changed.Volumes.Single() is
                { Status: TrashVolumeStatus.VolumeChanged, After: null, SpaceDelta.Delta: null });
        calls = 0;
        var exception = RecycleBin.EmptyVolumes([first.RootPath], Read, _ => { calls++; throw new IOException(); }, [first], Probe);
        check("An exception never causes replay", calls == 1 && exception.Requested == 0 &&
            exception.Volumes.Single() is { Called: true, Status: TrashVolumeStatus.Failed });
    }

    private static void CheckRecycleBinEmptyStampRecheck(Action<string, bool> check)
    {
        var stampA = new RecycleBinVolumeStamp(@"E:\", @"\\?\Volume{a}\", 111, "Alpha");
        var stampB = new RecycleBinVolumeStamp(@"E:\", @"\\?\Volume{b}\", 222, "Beta");
        RecycleBinVolumeStamp? current = stampA;
        RecycleBinVolumeStamp? Capture(string root) => current;
        var empties = new List<string>();
        long? Size(string root) => empties.Contains(root) ? 0 : 100;
        int Empty(string root) { empties.Add(root); return 0; }

        var second = stampB with { RootPath = @"D:\" };
        foreach (var replacement in new RecycleBinVolumeStamp?[] { null, second with { SerialNumber = 123 }, second with { VolumeGuid = "changed" } })
        {
            bool queried = false;
            var interrupted = RecycleBin.EmptyCore([@"E:\", @"D:\"],
                root => { queried = root == @"D:\" && empties.Count == 1; return Size(root); }, Empty, [stampA, second],
                root => root == @"E:\" ? stampA : queried ? replacement : second);
            check("A drive swapped or removed during the second query stops after the first empty",
                queried && interrupted.Requested == 1 && interrupted.Failures.Single().Contains(@"D:\")
                && empties.SequenceEqual([@"E:\"]));
            empties.Clear();
        }

        CheckVolumeEvidence(check, stampA, second);

        var matched = RecycleBin.EmptyCore([@"E:\"], Size, Empty, [stampA], Capture);
        check("Emptying proceeds only when the frozen volume GUID and serial still match",
            matched.Requested == 1 && matched.Failures.Count == 0 && empties.SequenceEqual([@"E:\"]));

        empties.Clear();
        current = stampB;
        var swapped = RecycleBin.EmptyCore([@"E:\"], Size, Empty, [stampA], Capture);
        check("A reused drive letter with another volume identity aborts the empty",
            swapped.Requested == 0 && swapped.Failures.Count == 1 && empties.Count == 0 &&
            swapped.Volumes.Single() is { Called: false, Status: TrashVolumeStatus.VolumeChanged });

        empties.Clear();
        current = null;
        var missing = RecycleBin.EmptyCore([@"E:\"], Size, Empty, [stampA], Capture);
        check("A disappeared volume aborts the empty",
            missing.Requested == 0 && missing.Failures.Count == 1 && empties.Count == 0);

        empties.Clear();
        current = new RecycleBinVolumeStamp(@"E:\", @"\\?\Volume{a}\", 999, "Alpha");
        var serialChanged = RecycleBin.EmptyCore([@"E:\"], Size, Empty, [stampA], Capture);
        check("A changed serial number alone aborts the empty",
            serialChanged.Requested == 0 && serialChanged.Failures.Count == 1 && empties.Count == 0);

        empties.Clear();
        current = stampA;
        var noIdentity = new RecycleBinVolumeStamp(@"E:\", "", 0, "Alpha");
        var unidentified = RecycleBin.EmptyCore([@"E:\"], Size, Empty, [noIdentity], Capture);
        check("A frozen volume without identity is refused before emptying",
            unidentified.Requested == 0 && unidentified.Failures.Count == 1 && empties.Count == 0);

        empties.Clear();
        var missingStamp = RecycleBin.EmptyCore([@"E:\", @"D:\"], Size, Empty, [stampA], Capture);
        check("Every requested root needs its own frozen confirmation before any empty",
            missingStamp.Requested == 0 && missingStamp.Failures.Count == 1 && empties.Count == 0);

        current = stampB;
        check("VerifyVolumeStamps reports mismatched and unidentified stamps",
            RecycleBin.VerifyVolumeStamps([stampA], Capture).Count == 1
            && RecycleBin.VerifyVolumeStamps([stampA], _ => stampA).Count == 0
            && RecycleBin.VerifyVolumeStamps([new RecycleBinVolumeStamp(@"E:\", "", 0, "")], _ => stampA).Count == 1);
        var captured = RecycleBin.CaptureVolumeStamp(@"E:\", _ => new VolumeSpaceProbe(@"\\?\Volume{probe}\", 42, 1000));
        check("CaptureVolumeStamp freezes GUID and serial from the volume probe",
            captured is { RootPath: @"E:\", VolumeGuid: @"\\?\Volume{probe}\", SerialNumber: 42, HasIdentity: true });
        Loc.SetLanguage("en");
        string enSwapped = RecycleBin.EmptyCore([@"E:\"], Size, Empty, [stampA], Capture).Failures.Single();
        Loc.SetLanguage("fr");
        string frSwapped = RecycleBin.EmptyCore([@"E:\"], Size, Empty, [stampA], Capture).Failures.Single();
        Loc.SetLanguage("zh");
        check("Volume-change abort messages are localized in English and French",
            enSwapped.Contains("volume changed since confirmation") && !HasCjk(enSwapped)
            && frSwapped.Contains("volume changé depuis la confirmation") && !HasCjk(frSwapped));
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

        VolumeSpaceProbe ParentProbe(string _) => new(@"\\?\Volume{parent}\", 9, 5000);
        Func<string, string?> resolvedOnly = path =>
            path.StartsWith(@"C:\resolved", StringComparison.OrdinalIgnoreCase) ? @"C:\" : null;
        var resolvedFirst = VolumeSpaceSampler.Begin([@"C:\resolved\path", @"C:\unresolved\path"], ParentProbe, resolvedOnly);
        var unknownFirst = VolumeSpaceSampler.Begin([@"C:\unresolved\path", @"C:\resolved\path"], ParentProbe, resolvedOnly);
        var resolvedFirstDeltas = resolvedFirst.Complete();
        var unknownFirstDeltas = unknownFirst.Complete();
        var resolvedFirstSummary = CleanAccounting.SummarizeMeasuredSpace(
            [new HistoryEntry { Volumes = resolvedFirstDeltas.ToList() }]);
        var unknownFirstSummary = CleanAccounting.SummarizeMeasuredSpace(
            [new HistoryEntry { Volumes = unknownFirstDeltas.ToList() }]);
        check("Resolved and unresolved targets in either order keep a measured volume plus an unknown marker",
            resolvedFirst.Targets.Count == 2 && unknownFirst.Targets.Count == 2
            && resolvedFirst.Targets.Count(target => target.VolumeGuid is not null) == 1
            && resolvedFirst.Targets.Count(target => target.VolumeGuid is null) == 1
            && unknownFirst.Targets.Count(target => target.VolumeGuid is not null) == 1
            && unknownFirst.Targets.Count(target => target.VolumeGuid is null) == 1
            && resolvedFirstDeltas.Count(volume => volume.IsMeasured) == 1
            && resolvedFirstDeltas.Count(volume => !volume.IsMeasured) == 1
            && unknownFirstDeltas.Count(volume => volume.IsMeasured) == 1
            && unknownFirstDeltas.Count(volume => !volume.IsMeasured) == 1
            && resolvedFirstSummary is { HasMeasurement: true, IsComplete: false, MeasuredVolumes: 1, UnknownVolumes: 1 }
            && unknownFirstSummary is { HasMeasurement: true, IsComplete: false, MeasuredVolumes: 1, UnknownVolumes: 1 });
        check("Successfully resolved roots are still deduplicated across duplicate targets",
            VolumeSpaceSampler.Begin([@"C:\resolved\one", @"C:\resolved\two"], ParentProbe, _ => @"C:\")
                .Targets.Count == 1);

        var extended = VolumeSpaceSampler.Begin([@"\\?\C:\extended\path"], ParentProbe, _ => @"C:\");
        check("Extended \\\\?\\ drive paths are normalized and measured as their volume",
            extended.Targets.Count == 1 && extended.Targets[0].RootPath == @"C:\"
            && extended.Targets[0].VolumeGuid == @"\\?\Volume{parent}\");

        var unsupported = VolumeSpaceSampler.Begin(
            [@"\\server\share\folder", @"\\?\UNC\server\share\folder", @"\\.\pipe\fixture"], ParentProbe, _ => @"C:\");
        var unsupportedDeltas = unsupported.Complete();
        check("UNC, extended UNC and device paths produce explicit unknown volume records",
            unsupported.Targets.Count == 2 && unsupported.Targets.All(target => target.VolumeGuid is null)
            && unsupportedDeltas.Count == 2 && unsupportedDeltas.All(delta => !delta.IsMeasured)
            && unsupported.Targets.Any(target => target.RootPath == @"\\server\share\folder")
            && unsupported.Targets.Any(target => target.RootPath == @"\\.\pipe\fixture")
            && CleanAccounting.SummarizeMeasuredSpace([new HistoryEntry { Volumes = unsupportedDeltas.ToList() }])
                is { HasMeasurement: false, IsComplete: false, UnknownVolumes: 2 });

        var normalizationFailure = VolumeSpaceSampler.Begin(["C:\\bad\0path"], ParentProbe, _ => @"C:\");
        check("A normalization failure is recorded as an explicit unknown volume instead of skipped",
            normalizationFailure.Targets.Count == 1 && normalizationFailure.Targets[0].VolumeGuid is null
            && !normalizationFailure.Complete().Single().IsMeasured);

        var longRoot = Path.Combine(Path.GetTempPath(), "Purge-long-volume-" + Guid.NewGuid().ToString("N"));
        var longPath = longRoot;
        for (int i = 0; i < 8; i++) longPath = Path.Combine(longPath, new string('a', 180) + i);
        try
        {
            Directory.CreateDirectory(@"\\?\" + longPath);
            var longMount = VolumeSpaceSampler.ResolveMountPointPath(longPath);
            var expectedMount = VolumeSpaceSampler.NormalizeRoot(Path.GetPathRoot(Path.GetTempPath()));
            check("GetVolumePathName grows its buffer for paths longer than 1024 characters",
                longPath.Length > 1024 && VolumeSpaceSampler.NormalizeMountPoint(longMount) == expectedMount);
            var longSession = VolumeSpaceSampler.Begin([longPath]);
            var longDeltas = longSession.Complete();
            bool described = longDeltas.Count == 1 && (longDeltas[0].IsMeasured
                ? longDeltas[0].VolumeGuid.Length > 0
                : longDeltas[0].VolumeGuid.Length == 0 && longDeltas[0].Delta is null);
            check("A long target path is never skipped and is measured or explicitly unknown",
                longSession.Targets.Count == 1 && described);
        }
        finally
        {
            try { Directory.Delete(@"\\?\" + longRoot, recursive: true); } catch { }
        }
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
            && partialUnknownZh.Contains("1 个未测目标") && !partialUnknownZh.Contains("目标盘可用空间实测变化："));
        var partialLegacyZh = CleanAccounting.MeasuredSpaceText(partialLegacy);
        check("Chinese partial history labels legacy records without measurement",
            partialLegacyZh.Contains("部分实测合计") && partialLegacyZh.Contains("1 条无实测记录"));
        var noneZh = CleanAccounting.MeasuredSpaceText(none);
        check("All-unknown Chinese history shows the not-measured hint",
            noneZh.Contains("未能测量") && !noneZh.Contains("部分实测合计"));
        var lifetimeZh = CleanAccounting.LifetimeSummary([Entry(measuredA, unknownVolume), new HistoryEntry()]);
        check("Chinese lifetime summary combines logical size with the partial measured total",
            lifetimeZh.Contains("估算处理大小") && lifetimeZh.Contains("部分实测合计")
            && lifetimeZh.Contains("1 个未测目标") && lifetimeZh.Contains("1 条无实测记录"));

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
            && partialUnknownEn.Contains("1 unmeasured target(s)")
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
            && partialUnknownFr.Contains("1 cible(s) non mesurée(s)")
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
