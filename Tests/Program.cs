using System.Net;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Utilities;

bool headless = Environment.GetEnvironmentVariable("PURGE_TEST_HEADLESS") == "1";

if (args.Contains("--hold-partial-lease"))
{
    int leaseIndex = Array.IndexOf(args, "--hold-partial-lease");
    string leasePath = args[leaseIndex + 1], readyPath = args[leaseIndex + 2], releasePath = args[leaseIndex + 3];
    using var lease = ActiveUpdateDownload.Track(leasePath);
    await File.WriteAllTextAsync(readyPath, Environment.ProcessId.ToString());
    var leaseDeadline = DateTime.UtcNow.AddSeconds(20);
    while (!File.Exists(releasePath) && DateTime.UtcNow < leaseDeadline)
        await Task.Delay(25);
    return 0;
}

if (args.Contains("--window-fixture"))
{
    if (headless) throw new InvalidOperationException("The native window fixture requires an interactive test run.");
    RunningAppTests.RunFixture(args);
    return 0;
}

if (args.Contains("--restore-fixture") || args.Contains("--restore-zero-fixture"))
{
    if (headless) throw new InvalidOperationException("The native restore fixture requires access to the Recycle Bin.");
    var folder = Path.GetFullPath(args[1]);
    Directory.CreateDirectory(folder);
    var path = Path.Combine(folder, "PurgeRestoreTest_" + Guid.NewGuid().ToString("N"));
    string fixtureContent = args.Contains("--restore-zero-fixture") ? "" : "Disposable Purge restore fixture";
    await File.WriteAllTextAsync(path, fixtureContent);
    var error = RecycleBin.MoveToRecycleBin(path);
    if (error != null || File.Exists(path)) throw new Exception("Fixture was not recycled: " + error);
    if (RecycleBin.Count(Path.GetPathRoot(path)!) < 1) throw new Exception("Recycled fixture was not counted.");
    var restored = await RecycleBin.RestoreAsync([Path.GetPathRoot(path)!], [path]);
    for (int i = 0; i < 30 && !File.Exists(path); i++) await Task.Delay(100);
    bool ok = restored.Requested == 1 && File.Exists(path) && await File.ReadAllTextAsync(path) == fixtureContent;
    Console.WriteLine($"Native restore of disposable fixture only: {(ok ? "PASS" : "FAIL")}");
    if (File.Exists(path)) File.Delete(path);
    return ok ? 0 : 1;
}

if (args.Contains("--live-download"))
{
    using var http = UpdateService.CreateHttpClient();
    var github = new UpdateGitHub(http);
    var live = new UpdateCoordinator(github, Path.GetFullPath(args[1]), "0.0.0", "x64",
        (_, _, _) => throw new InvalidOperationException("Live validation never installs software."));
    await live.CheckAsync();
    Console.WriteLine($"Qingli release check: {live.State.Stage} ({live.State.Info?.LatestVersion ?? live.State.Error?.ToString()})");
    await live.DownloadAsync();
    Console.WriteLine($"Download and SHA-256 validation: {live.State.Stage}, {live.State.DownloadedBytes} bytes {live.State.Error}");
    return live.State.Stage == UpdateStage.Ready ? 0 : 1;
}

if (args.Contains("--installer-probe"))
{
    File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "restarted.txt"), DateTime.UtcNow.ToString("O"));
    return 0;
}
if (args.Contains("--wait-for-update") || args.Contains("--wait-for-update-timeout"))
{
    using var mutex = new Mutex(true, @"Local\PurgeUpdateHandoffTest_Mutex");
    using var ready = EventWaitHandle.OpenExisting(@"Local\PurgeUpdateHandoffTest_Ready");
    ready.Set();
    await Task.Delay(args.Contains("--wait-for-update-timeout") ? 60000 : 5000);
    return 0;
}

int failed = 0;
void Check(string name, bool result)
{
    Console.WriteLine($"{(result ? "PASS" : "FAIL")}: {name}");
    if (!result) failed++;
}
RunningAppTests.Run(Check, headless);
await StartupRecoveryTests.RunAsync(Check);
var cleanRun = new CleanProgress(5);
Check("Latest release comes from the Qingli repository",
    UpdateRelease.Endpoint == "https://api.github.com/repos/halerose/qingli/releases/latest");
var positions = new List<int>();
foreach (var batch in new[] { new[] { "Cache A", "Cache B" }, new[] { "Path", "Path", "Path" } })
{
    foreach (var title in cleanRun.Track(batch, name => name))
    {
        var state = cleanRun.Snapshot;
        Check("Current clean item and fixed total", state.Title == title && state.Total == 5);
        positions.Add(state.Processed);
    }
}
Check("Cleanup counts across cache and path batches", positions.SequenceEqual(new[] { 0, 1, 2, 3, 4 }) && cleanRun.Snapshot.Processed == 5);
var interrupted = new CleanProgress(1);
foreach (var _ in interrupted.Track(new[] { "Interrupted" }, name => name)) break;
Check("Interrupted item is not counted as finished", interrupted.Snapshot.Processed == 0);
Loc.SetLanguage("zh-CN");
Check("Simplified Chinese language tags normalize to zh", Loc.CurrentLanguage == "zh");
Check("Simplified Chinese translates UI strings", Loc.T("Vue d'ensemble", "Overview") == "总览");
Check("Simplified Chinese translates the Clean navigation and subpage bar",
    Loc.T("Nettoyer", "Clean") == "清理" && Loc.T("Corbeille", "Recycle Bin") == "回收站"
    && Loc.T("Retour au nettoyage", "Back to Clean") == "返回清理"
    && Loc.T("Optimisation & Démarrage", "Optimization & Startup") == "优化与启动");
string sampleFileSize = "4 GB";
Check("Simplified Chinese formats scan counts", Loc.Format("3 fichiers", $"{3} files · {sampleFileSize} total") == "3 个文件 · 共 4 GB");
int sampleApps = 12, sampleLeftovers = 46, sampleTools = 2;
Check("Simplified Chinese uses natural cleanup category copy",
    Loc.T("Aucun élément détecté sur ce périmètre", "No items found in this scope") == "未发现可清理项"
    && Loc.Format($"{sampleApps} applications · {sampleLeftovers} restes possibles",
        $"{sampleApps} apps · {sampleLeftovers} possible leftovers") == "12 个应用 · 46 项疑似残留"
    && Loc.Format($"{sampleApps} apps · {sampleLeftovers} restes possibles · {sampleTools} outils CLI",
        $"{sampleApps} apps · {sampleLeftovers} possible leftovers · {sampleTools} CLI tools") == "12 个应用 · 46 项疑似残留 · 2 个命令行工具");
Check("Simplified Chinese preserves English fallback", Loc.T("Inconnu", "A string missing from the catalog") == "A string missing from the catalog");
Check("Simplified Chinese uses standard byte units", ByteFormatter.Format(1_500_000) == "1.5 MB");
Check("Capacity labels balance when independent rounding undershoots the total",
    ByteFormatter.FormatCapacity(771_300_000_000, 225_300_000_000, 996_600_000_000)
    == ("771 GB", "226 GB", "997 GB"));
Check("Capacity labels balance when independent rounding overshoots the total",
    ByteFormatter.FormatCapacity(771_700_000_000, 225_700_000_000, 997_400_000_000)
    == ("772 GB", "225 GB", "997 GB"));
Check("Capacity labels share the total precision when the two parts use different precision",
    ByteFormatter.FormatCapacity(110_360_000_000, 9_360_000_000, 119_720_000_000)
    == ("110 GB", "10 GB", "120 GB"));
Check("Capacity labels preserve the regular display for mixed units and empty volumes",
    ByteFormatter.FormatCapacity(2_205_000_000_000, 126_200_000_000, 2_331_200_000_000)
    == ("2.2 TB", "126 GB", "2.3 TB")
    && ByteFormatter.FormatCapacity(0, 997_000_000_000, 997_000_000_000)
    == ("0 KB", "997 GB", "997 GB"));
Check("Chinese mode names and actions say what happens to files",
    CleanupModeText.SegmentLabel(CleanupMode.Careful) == "回收站"
    && CleanupModeText.SegmentLabel(CleanupMode.Safe) == "永久删除"
    && CleanupModeText.Label(CleanupMode.Safe) == "永久删除（本次会话生效）"
    && CleanupModeText.OverviewEstimateLabel() == "本次将清理"
    && CleanupModeText.OverviewAction(CleanupMode.Careful) == "移入回收站"
    && CleanupModeText.OverviewAction(CleanupMode.Safe) == "永久删除"
    && CleanupModeText.OverviewActionAutomation(CleanupMode.Safe, "1.6 GB") == "永久删除（1.6 GB）"
    && CleanupModeText.OverviewItemCount(8) == "8 项"
    && CleanupModeText.OverviewReviewLabel() == "未选择"
    && CleanupModeText.OverviewEmptyCleanableLabel() == "无可清理项"
    && CleanupModeText.OverviewUninstallerSubtitle(90, 46) == "疑似残留 46 项"
    && CleanupModeText.OverviewUninstallerSubtitle(90, 0) == "90 个应用"
    && CleanupModeText.InlineDescription(CleanupMode.Careful) == "仅移入回收站"
    && CleanupModeText.InlineDescription(CleanupMode.Safe) == "仅永久删除白名单缓存，无法恢复"
    && CleanupModeText.Description(CleanupMode.Careful) == "移入回收站（可尝试恢复），绝不静默永久删除"
    && CleanupModeText.ComboOption(CleanupMode.Careful) == "移入回收站"
    && CleanupModeText.ComboOption(CleanupMode.Safe) == "永久删除"
    && CleanupModeText.DeleteMethodLabel() == "删除方式"
    && OptimizationSummaryText.Format(9, 10, 1) == "9 项已启用 · 10 项已禁用 · 1 项状态未知"
    && OptimizationSummaryText.Format(9, 10, 0) == "9 项已启用 · 10 项已禁用");
var folderWithInterfaceName = new PurgeWin.Models.EverythingElseFolder("sample", "Settings", @"C:\Settings",
    "", "", PurgeWin.Models.EverythingElseBucket.YourFiles, 0);
Check("Chinese interface preserves actual folder names", folderWithInterfaceName.DisplayName == "Settings");
Loc.SetLanguage("fr");
Check("French retains the original translation", Loc.T("Vue d'ensemble", "Overview") == "Vue d'ensemble");
Check("French names the Recycle Bin and permanent cleanup modes",
    CleanupModeText.SegmentLabel(CleanupMode.Careful) == "Corbeille"
    && CleanupModeText.SegmentLabel(CleanupMode.Safe) == "Définitif"
    && CleanupModeText.OverviewEstimateLabel() == "Prêt à nettoyer"
    && CleanupModeText.OverviewItemCount(1) == "1 élément"
    && CleanupModeText.OverviewAction(CleanupMode.Careful) == "Mettre à la Corbeille"
    && CleanupModeText.OverviewReviewLabel() == "Non sélectionné"
    && CleanupModeText.OverviewEmptyCleanableLabel() == "Aucun"
    && CleanupModeText.OverviewUninstallerSubtitle(90, 1) == "1 reste possible"
    && CleanupModeText.OverviewAction(CleanupMode.Safe) == "Supprimer définitivement"
    && CleanupModeText.ComboOption(CleanupMode.Careful) == "Corbeille"
    && CleanupModeText.ComboOption(CleanupMode.Safe) == "Supprimer définitivement"
    && CleanupModeText.DeleteMethodLabel() == "Mode de suppression"
    && OptimizationSummaryText.Format(9, 10, 1) == "9 activées · 10 désactivées · 1 état inconnu"
    && OptimizationSummaryText.Format(9, 10, 0) == "9 activées · 10 désactivées");
Check("Terabyte capacity labels balance at the French decimal precision",
    ByteFormatter.FormatCapacity(7_660_000_000_000, 2_260_000_000_000, 9_920_000_000_000)
    == ("7,7 To", "2,2 To", "9,9 To"));
Loc.SetLanguage("en");
Check("English retains the original translation", Loc.T("Vue d'ensemble", "Overview") == "Overview");
Check("English uses the singular count for a single cleanup item",
    CleanupModeText.OverviewEstimateLabel() == "Will clean"
    && CleanupModeText.OverviewItemCount(1) == "1 item"
    && CleanupModeText.SegmentLabel(CleanupMode.Careful) == "Recycle Bin"
    && CleanupModeText.SegmentLabel(CleanupMode.Safe) == "Permanent"
    && CleanupModeText.OverviewAction(CleanupMode.Careful) == "Move to Recycle Bin"
    && CleanupModeText.OverviewReviewLabel() == "Not selected"
    && CleanupModeText.OverviewEmptyCleanableLabel() == "None"
    && CleanupModeText.OverviewUninstallerSubtitle(1, 0) == "1 app"
    && CleanupModeText.OverviewAction(CleanupMode.Safe) == "Permanently delete"
    && CleanupModeText.InlineDescription(CleanupMode.Careful) == "Moves to Recycle Bin only"
    && CleanupModeText.ComboOption(CleanupMode.Careful) == "Move to Recycle Bin"
    && CleanupModeText.ComboOption(CleanupMode.Safe) == "Delete Permanently"
    && CleanupModeText.DeleteMethodLabel() == "Delete method"
    && OptimizationSummaryText.Format(9, 10, 1) == "9 enabled · 10 disabled · 1 unknown"
    && OptimizationSummaryText.Format(9, 10, 0) == "9 enabled · 10 disabled");
Loc.SetLanguage("fr");
var testAssemblyVersion = typeof(UpdateService).Assembly.GetName().Version;
var expectedCurrentVersion = testAssemblyVersion?.ToString(testAssemblyVersion.Revision > 0 ? 4 : 3);
Check("Version comes from the running test assembly metadata",
    !string.IsNullOrWhiteSpace(expectedCurrentVersion) && UpdateService.CurrentVersion == expectedCurrentVersion);
Check("Current version is a non-empty semantic version", Version.TryParse(UpdateService.CurrentVersion, out _));
Check("Three and four part versions are equal", UpdateService.CompareVersions("1.0.3", "1.0.3.0") == 0);
Check("Same version is never an update", UpdateService.CompareVersions("1.0.3", "1.0.3") == 0);
Check("New patch is an update", UpdateService.CompareVersions("1.0.4", "1.0.3") > 0);
Check("Version prefixes and metadata are normalized", UpdateService.CompareVersions("v1.0.3+build", "1.0.3.0") == 0);
var fixture = new UpdateScenarios();
Check("Current release is not offered", UpdateRelease.Parse(fixture.Release(), "1.0.4", "x64") == null);
Check("Older release is not offered", UpdateRelease.Parse(fixture.Release(), "1.1.0", "x64") == null);
Check("Correct architecture is selected", UpdateRelease.Parse(fixture.Release(), "1.0.3", "x64")?.Asset?.Name.EndsWith("x64-Setup.exe") == true);
Check("ARM64 and x86 receive their matching installers",
    new[] { "arm64", "x86" }.All(arch => UpdateRelease.Parse(fixture.Release(arch), "1.0.3", arch)
        ?.Asset?.Name == $"Purge-1.0.4-win-{arch}-Setup.exe"));
Check("Missing architecture does not offer another installer", UpdateRelease.Parse(fixture.Release(), "1.0.3", "arm64")?.Asset == null);
fixture.PreRelease = true;
Check("Prereleases are not offered", UpdateRelease.Parse(fixture.Release(), "1.0.3", "x64") == null);
fixture.PreRelease = false;
fixture.Draft = true;
Check("Drafts are not offered", UpdateRelease.Parse(fixture.Release(), "1.0.3", "x64") == null);
fixture.Draft = false;
try { UpdateRelease.Parse(fixture.Release(id: 0), "1.0.3", "x64"); Check("Invalid asset identifiers rejected", false); }
catch (UpdateException) { Check("Invalid asset identifiers rejected", true); }
try { UpdateRelease.Parse(fixture.Release(digest: "invalid"), "1.0.3", "x64"); Check("Missing checksum rejected", false); }
catch (UpdateException) { Check("Missing checksum rejected", true); }
try { UpdateService.CompareVersions("garbage", "1.0.3"); Check("Invalid version cannot trigger a download", false); }
catch (UpdateException) { Check("Invalid version cannot trigger a download", true); }

try
{
    var updater = fixture.Create();
    List<UpdateStage> stages = [];
    updater.StateChanged += state => stages.Add(state.Stage);
    await updater.CheckAsync();
    Check("New release becomes available", updater.State.Stage == UpdateStage.Available);
    await Task.WhenAll(updater.DownloadAsync(), updater.DownloadAsync(), updater.CheckAsync());
    Check("Concurrent clicks produce one download", fixture.Downloads == 1);
    Check("Release and binary requests target the fixed GitHub repository without authentication",
        fixture.LatestRequestVerified && fixture.AssetRequestVerified);
    Check("Download passes through verification to ready", stages.Contains(UpdateStage.Downloading)
        && stages.Contains(UpdateStage.Verifying) && updater.State.Stage == UpdateStage.Ready);
    Check("Ready file has expected bytes", File.ReadAllBytes(updater.State.InstallerPath!).SequenceEqual(fixture.Payload));
    Check("Progress reaches the full size", updater.State.DownloadedBytes == fixture.Payload.Length && updater.State.Percent == 100);
    var restored = fixture.Create();
    await restored.CheckAsync();
    Check("Verified download survives application restart", restored.State.Stage == UpdateStage.Ready);
    await restored.DownloadAsync();
    Check("Ready update is not downloaded twice", fixture.Downloads == 1);
    Check("Cleaning blocks install handoff", !await restored.RestartToInstallAsync(@"C:\Purge Test", 123, () => false)
        && restored.State.Stage == UpdateStage.Ready && fixture.Launches == 0);
    Check("Restart hands off only on explicit action", await restored.RestartToInstallAsync(@"C:\Purge Test", 123)
        && fixture.Launches == 1 && fixture.LastDirectory == @"C:\Purge Test");

    var cancelledUac = fixture.Create((_, _, _) => throw new System.ComponentModel.Win32Exception(1223));
    await cancelledUac.CheckAsync();
    Check("Cancelled installer keeps app ready", !await cancelledUac.RestartToInstallAsync(@"C:\Purge Test", 123)
        && cancelledUac.State.Stage == UpdateStage.Ready && cancelledUac.State.Error == UpdateError.Install);

    var tampered = fixture.Create();
    await tampered.CheckAsync();
    File.WriteAllBytes(tampered.State.InstallerPath!, [0]);
    Check("Tampering after download blocks execution", !await tampered.RestartToInstallAsync(@"C:\Purge Test", 123)
        && tampered.State.Error == UpdateError.Integrity && fixture.Launches == 1);
    fixture.Corrupt = true;
    var corrupt = fixture.Create();
    await corrupt.CheckAsync();
    await corrupt.DownloadAsync();
    Check("Corrupt download never becomes ready", corrupt.State.Stage == UpdateStage.Error
        && corrupt.State.Error == UpdateError.Integrity && corrupt.State.HasUpdate);
    Check("Failed partial files are removed", !Directory.GetFiles(fixture.Folder, "*.partial-*").Any());
    fixture.Corrupt = false;
    await corrupt.DownloadAsync();
    Check("Retry recovers after corruption", corrupt.State.Stage == UpdateStage.Ready);
}
finally { fixture.Cleanup(); }

var publicFixture = new UpdateScenarios();
try
{
    var updater = publicFixture.Create();
    publicFixture.LatestStatus = HttpStatusCode.TooManyRequests;
    await updater.CheckAsync();
    Check("Rate limiting reports a check failure", updater.State.Stage == UpdateStage.CheckFailed
        && updater.State.Error == UpdateError.Network && !updater.State.HasUpdate && publicFixture.LatestRequestVerified);
    publicFixture.LatestStatus = HttpStatusCode.NotFound;
    await updater.CheckAsync();
    Check("Stable 404 from /releases/latest becomes no release without querying mixed lists or Beta",
        updater.State.Stage == UpdateStage.NoRelease && updater.State.Info == null
        && publicFixture.LatestRequestVerified && !publicFixture.MixedListRequested && !publicFixture.BetaRequested);
    publicFixture.LatestStatus = HttpStatusCode.OK;
    await updater.CheckAsync();
    Check("Stable builds never request the Beta tag endpoint or a mixed release list",
        updater.State.Stage == UpdateStage.Available
        && !publicFixture.MixedListRequested && !publicFixture.BetaRequested);
    publicFixture.AssetRedirect = new Uri("https://untrusted.example/download");
    await updater.DownloadAsync();
    Check("Untrusted asset redirect is rejected before following it",
        updater.State.Stage == UpdateStage.Error && updater.State.Error == UpdateError.Integrity
        && publicFixture.Downloads == 0);
    publicFixture.AssetRedirect = new Uri("https://release-assets.githubusercontent.com/download");
    publicFixture.CdnStatus = HttpStatusCode.Forbidden;
    await updater.DownloadAsync();
    Check("CDN response Forbidden leaves the update available to retry",
        updater.State.Stage == UpdateStage.Error && updater.State.Error == UpdateError.Download
        && updater.State.HasUpdate && updater.State.InstallerPath == null);
    publicFixture.CdnStatus = HttpStatusCode.NotFound;
    await updater.DownloadAsync();
    Check("Rolling replacement 404 prompts a fresh check and clears the stale info",
        updater.State.Stage == UpdateStage.CheckFailed && updater.State.Error == UpdateError.ReleaseChanged
        && updater.State.Info == null && !updater.State.HasUpdate);
    publicFixture.CdnStatus = HttpStatusCode.OK;
    await updater.CheckAsync();
    Check("A fresh check after asset invalidation offers the release again",
        updater.State.Stage == UpdateStage.Available && updater.State.Info is not null);
    await updater.DownloadAsync();
    Check("Public download follows GitHub's signed asset URL without authentication",
        updater.State.Stage == UpdateStage.Ready && publicFixture.AssetRequestVerified && publicFixture.RedirectRequestVerified);
}
finally { publicFixture.Cleanup(); }
Check("Production update HTTP client leaves redirects for the updater to validate", await UpdateTransportTests.ReportsRedirectAsync());

var cancelFixture = new UpdateScenarios { Slow = true };
try
{
    var updater = cancelFixture.Create();
    await updater.CheckAsync();
    var downloading = updater.DownloadAsync();
    await cancelFixture.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    updater.CancelDownload();
    await downloading;
    Check("Cancellation returns to available", updater.State.Stage == UpdateStage.Available
        && updater.State.Error == null && updater.State.HasUpdate);
    Check("Cancelled partial file is removed", !Directory.GetFiles(cancelFixture.Folder, "*.partial-*").Any());
    cancelFixture.Slow = false;
    await updater.DownloadAsync();
    Check("Cancelled download can be retried", updater.State.Stage == UpdateStage.Ready);
}
finally { cancelFixture.Cleanup(); }

var offlineFixture = new UpdateScenarios { Offline = true };
var offline = offlineFixture.Create();
await offline.CheckAsync();
Check("Offline check is recoverable", offline.State.Stage == UpdateStage.CheckFailed
    && offline.State.Error == UpdateError.Network && offline.State.Info == null && !offline.State.HasUpdate);
await offline.DownloadAsync();
Check("A failed check cannot start a download", offline.State.Stage == UpdateStage.CheckFailed
    && offlineFixture.Downloads == 0);
offlineFixture.Offline = false;
await offline.CheckAsync();
Check("Network recovery allows checking again", offline.State.Stage == UpdateStage.Available);
offlineFixture.MissingAsset = true;
await offline.CheckAsync();
Check("Missing installer is explicit", offline.State.Stage == UpdateStage.CheckFailed
    && offline.State.Error == UpdateError.NoInstaller && offline.State.Info == null && !offline.State.HasUpdate);
offlineFixture.Version = "1.0.3";
await offline.CheckAsync();
Check("A subsequent current version clears stale badge", offline.State.Stage == UpdateStage.UpToDate && offline.State.Info == null);

var staleCheckFixture = new UpdateScenarios();
try
{
    var staleCheck = staleCheckFixture.Create();
    await staleCheck.CheckAsync();
    Check("A newer release is offered before a failed re-check",
        staleCheck.State.Stage == UpdateStage.Available && staleCheck.State.HasUpdate);
    staleCheckFixture.Offline = true;
    await staleCheck.CheckAsync();
    Check("A failed re-check clears the stale update and reports a check failure",
        staleCheck.State.Stage == UpdateStage.CheckFailed && staleCheck.State.Error == UpdateError.Network
        && staleCheck.State.Info == null && !staleCheck.State.HasUpdate);
    staleCheckFixture.Offline = false;
    await staleCheck.CheckAsync();
    Check("A failed check recovers cleanly on the next check",
        staleCheck.State.Stage == UpdateStage.Available && staleCheck.State.HasUpdate);

    staleCheckFixture.DigestOverride = "invalid";
    await staleCheck.CheckAsync();
    Check("Malformed release metadata reports a check failure instead of an interrupted update",
        staleCheck.State.Stage == UpdateStage.CheckFailed && staleCheck.State.Error == UpdateError.Integrity
        && staleCheck.State.Info == null && !staleCheck.State.HasUpdate);
    staleCheckFixture.DigestOverride = null;

    staleCheckFixture.Version = "2.1.2";
    var sameVersion = staleCheckFixture.Create(current: "2.1.2");
    await sameVersion.CheckAsync();
    Check("A 2.1.2 build checking the latest 2.1.2 release reports up to date",
        sameVersion.State.Stage == UpdateStage.UpToDate && sameVersion.State.Error == null
        && sameVersion.State.Info == null && !sameVersion.State.HasUpdate);

    Directory.CreateDirectory(staleCheckFixture.Folder);
    string stalePartial = Path.Combine(staleCheckFixture.Folder, "Purge-1.0.4-win-x64-Setup.exe.partial-" + Guid.NewGuid().ToString("N"));
    string unrelatedPartial = Path.Combine(staleCheckFixture.Folder, "notes.partial-backup.txt");
    string corruptInstaller = Path.Combine(staleCheckFixture.Folder, "Purge-1.0.4-win-x64-Setup.exe");
    File.WriteAllBytes(stalePartial, new byte[32]);
    File.WriteAllBytes(unrelatedPartial, new byte[12]);
    File.WriteAllBytes(corruptInstaller, new byte[64]);
    staleCheckFixture.Version = "1.0.4";
    var cleanup = staleCheckFixture.Create();
    await cleanup.CheckAsync();
    Check("A check ignores a corrupt installer and leaves orphan fragments for the safe cleanup path",
        cleanup.State.Stage == UpdateStage.Available && cleanup.State.Info is not null
        && cleanup.State.InstallerPath == null && File.Exists(stalePartial) && File.Exists(unrelatedPartial));
    await cleanup.DownloadAsync();
    Check("Retrying after orphaned fragments downloads and verifies a fresh installer without touching unrelated files",
        cleanup.State.Stage == UpdateStage.Ready && File.Exists(corruptInstaller)
        && File.ReadAllBytes(corruptInstaller).SequenceEqual(staleCheckFixture.Payload)
        && File.Exists(stalePartial) && File.Exists(unrelatedPartial)
        && Directory.GetFiles(staleCheckFixture.Folder).Count(file => UpdateFilePolicy.IsPartialUpdateFile(Path.GetFileName(file))) == 1);
}
finally { staleCheckFixture.Cleanup(); }

var plan = UpdateInstaller.BuildStartInfo(@"C:\Downloads\Purge Setup.exe", @"C:\Program Files\Purge", 123, true);
Check("Installer targets existing folder with correct scope", plan.ArgumentList.Contains(@"/DIR=C:\Program Files\Purge") && plan.ArgumentList.Contains("/ALLUSERS"));
Check("Installer waits for parent and requests relaunch", plan.ArgumentList.Contains("/PURGEPID=123") && plan.ArgumentList.Contains("/PURGEUPDATE=1"));
Check("Update never reboots Windows or force-closes applications", plan.ArgumentList.Contains("/NORESTART") && plan.ArgumentList.Contains("/NOCLOSEAPPLICATIONS"));
await ScopeTests.Run(Check);
CleanStateTests.Run(Check);
CacheLayerTests.Run(Check);
PermanentPolicyTests.Run(Check);
ModeAndOutcomeTests.Run(Check);
PermanentDeleterTests.Run(Check, headless);
SafeModeTests.Run(Check);
MaintenanceTests.Run(Check);
await MaintenanceTests.RunActiveDownloadConcurrencyAsync(Check);
await MaintenanceTests.RunUpdateCleanupSafetyAsync(Check);
LocalizationTests.Run(Check);
OptimizationAndUninstallTests.Run(Check);
DevLargeFilesTests.Run(Check);
UpdateVersionTests.Run(Check);
DuplicateCheckTests.Run(Check);
ReleaseChannelTests.Run(Check);
await BetaUpdateTests.RunAsync(Check);
LiquidEasingTests.Run(Check);
CleanupEstimateTests.Run(Check);
LiquidSwitchTests.Run(Check);
await FolderAndTrashTests.Run(Check, headless);
StartupShortcutTests.Run(Check);
await StartupApprovalTests.RunAsync(Check);
PackagedStartupTaskTests.Run(Check);
var quotedUninstaller = UninstallCommand.CreateStartInfo("\"C:\\Program Files\\Sample App\\uninstall.exe\" /quiet /remove");
Check("Quoted uninstall paths are launched directly", quotedUninstaller.FileName == @"C:\Program Files\Sample App\uninstall.exe"
    && quotedUninstaller.Arguments == "/quiet /remove" && quotedUninstaller.UseShellExecute);
var unquotedUninstaller = UninstallCommand.CreateStartInfo(@"C:\Program Files\Sample App\uninstall.exe /remove");
Check("Unquoted uninstall paths with spaces preserve arguments", unquotedUninstaller.FileName == @"C:\Program Files\Sample App\uninstall.exe"
    && unquotedUninstaller.Arguments == "/remove");
Check("MSI uninstall commands need no cmd.exe wrapper", UninstallCommand.CreateStartInfo("MsiExec.exe /X{1234} /quiet").FileName == "MsiExec.exe");
var quietPreferred = UninstallCommand.CreateUnattendedStartInfo(
    "\"C:\\Program Files\\App\\uninstall.exe\"", "\"C:\\Program Files\\App\\uninstall.exe\" /VERYSILENT");
Check("QuietUninstallString is preferred when present", quietPreferred.Arguments == "/VERYSILENT");
var msiUnattended = UninstallCommand.CreateUnattendedStartInfo("MsiExec.exe /I{1234-5678}", null, preferUnattended: true, isMsi: true);
Check("MSI interactive /I is converted to unattended /X /passive /norestart",
    msiUnattended.Arguments.Contains("/X{1234-5678}") && msiUnattended.Arguments.Contains("/passive") && msiUnattended.Arguments.Contains("/norestart"));
var innoUnattended = UninstallCommand.CreateUnattendedStartInfo("\"C:\\Program Files\\App\\unins000.exe\"");
Check("Inno Setup unins000.exe receives /VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
    innoUnattended.Arguments.Contains("/VERYSILENT") && innoUnattended.Arguments.Contains("/SUPPRESSMSGBOXES"));
try { UninstallCommand.CreateStartInfo("  "); Check("Empty uninstall commands are rejected", false); }
catch (ArgumentException) { Check("Empty uninstall commands are rejected", true); }
Check("Drive roots added after startup are protected", DeletionSafetyPolicy.IsProtected(@"Z:\")
    && DeletionSafetyPolicy.IsProtected(@"Z:\Windows"));
Check("Direct cleanup protects operating system descendants", DeletionSafetyPolicy.IsSystemPath(@"Z:\Windows\System32\drivers")
    && DeletionSafetyPolicy.IsSystemPath(@"Z:\Program Files\Vendor\App")
    && !DeletionSafetyPolicy.IsSystemPath(@"Z:\Users\Steven\Documents\note.txt"));
var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
var userRoaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
Check("Credential vaults and SSH/GPG keys are hardware-protected",
    DeletionSafetyPolicy.IsProtected(Path.Combine(userHome, ".ssh", "id_ed25519"))
    && DeletionSafetyPolicy.IsProtected(Path.Combine(userHome, ".gnupg", "private-keys-v1.d"))
    && DeletionSafetyPolicy.IsProtected(Path.Combine(userRoaming, "Microsoft", "Crypto", "RSA"))
    && DeletionSafetyPolicy.IsProtected(Path.Combine(userRoaming, "1Password", "data")));
var tmpUpd = Path.Combine(Path.GetTempPath(), "PurgeStaleTest_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tmpUpd);
var stalePolicyProbe = CarefulRecycleAdapter.TestVolumePolicyProbe;
var staleUsageProbe = CarefulRecycleAdapter.TestRecycleBinUsageProbe;
var staleOperationProbe = CarefulRecycleAdapter.TestRecycleOperation;
try
{
    string exactPartialName = "Purge-1.0.5-win-x64-Setup.exe.partial-" + new string('d', 32);
    File.WriteAllBytes(Path.Combine(tmpUpd, "Purge-1.0.2-win-x64-Setup.exe"), [1, 2, 3]);
    File.WriteAllBytes(Path.Combine(tmpUpd, "Purge-1.0.5-win-x64-Setup.exe"), [1, 2, 3, 4]);
    File.WriteAllBytes(Path.Combine(tmpUpd, exactPartialName), [9]);
    File.WriteAllBytes(Path.Combine(tmpUpd, "Purge-1.0.5-win-x64-Setup.exe.partial-abc"), [8]);
    File.WriteAllBytes(Path.Combine(tmpUpd, "notes.partial-backup.txt"), [7, 6]);
    var recycledNames = new List<string>();
    CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 4096);
    CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);
    CarefulRecycleAdapter.TestRecycleOperation = path =>
    {
        recycledNames.Add(Path.GetFileName(path));
        File.Delete(path);
        return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
    };
    var listedStale = UpdateService.FindStaleInstallerFiles(tmpUpd, "1.0.3").Select(Path.GetFileName).ToArray();
    var freedStale = UpdateService.PurgeStaleInstallers(tmpUpd, "1.0.3");
    Check("Stale installers and exact .partial-<32hex> fragments are recycled while unrelated and malformed files stay",
        freedStale == 4 && listedStale.Length == 2 && listedStale.Contains(exactPartialName)
        && listedStale.Contains("Purge-1.0.2-win-x64-Setup.exe")
        && recycledNames.Count == 2 && recycledNames.Contains(exactPartialName)
        && !File.Exists(Path.Combine(tmpUpd, "Purge-1.0.2-win-x64-Setup.exe"))
        && !File.Exists(Path.Combine(tmpUpd, exactPartialName))
        && File.Exists(Path.Combine(tmpUpd, "Purge-1.0.5-win-x64-Setup.exe.partial-abc"))
        && File.Exists(Path.Combine(tmpUpd, "notes.partial-backup.txt"))
        && File.Exists(Path.Combine(tmpUpd, "Purge-1.0.5-win-x64-Setup.exe")));
}
finally
{
    CarefulRecycleAdapter.TestVolumePolicyProbe = stalePolicyProbe;
    CarefulRecycleAdapter.TestRecycleBinUsageProbe = staleUsageProbe;
    CarefulRecycleAdapter.TestRecycleOperation = staleOperationProbe;
    if (Directory.Exists(tmpUpd)) Directory.Delete(tmpUpd, true);
}
var fallbackDigestHex = new string('a', 64);
var bodyFallbackJson = $$"""
{"tag_name":"v1.0.9","draft":false,"prerelease":false,"name":"v1.0.9","body":"{{fallbackDigestHex}}  Purge-1.0.9-win-x64-Setup.exe","assets":[{"id":123,"name":"Purge-1.0.9-win-x64-Setup.exe","size":1024}]}
""";
Check("Release parser falls back to verified SHA-256 in release body when API digest is omitted",
    UpdateRelease.Parse(bodyFallbackJson, "1.0.3", "x64")?.Asset?.Sha256 == fallbackDigestHex);
Console.WriteLine($"Failures: {failed}");
return failed == 0 ? 0 : 1;
