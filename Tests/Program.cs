using PurgeWin.Services;
using PurgeWin.Utilities;

if (args.Contains("--restore-fixture") || args.Contains("--restore-zero-fixture"))
{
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
    var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("Purge-Update-Validation/1.0");
    var live = new UpdateCoordinator(http, Path.GetFullPath(args[1]), "0.0.0", "x64",
        (_, _, _) => throw new InvalidOperationException("Live validation never installs software."));
    await live.CheckAsync();
    Console.WriteLine($"Public release check: {live.State.Stage} ({live.State.Info?.LatestVersion})");
    await live.DownloadAsync();
    Console.WriteLine($"Download and SHA-256 validation: {live.State.Stage}, {live.State.DownloadedBytes} bytes");
    return live.State.Stage == UpdateStage.Ready ? 0 : 1;
}

if (args.Contains("--installer-probe"))
{
    File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "restarted.txt"), DateTime.UtcNow.ToString("O"));
    return 0;
}
if (args.Contains("--wait-for-update"))
{
    await Task.Delay(5000);
    return 0;
}

int failed = 0;
void Check(string name, bool result)
{
    Console.WriteLine($"{(result ? "PASS" : "FAIL")}: {name}");
    if (!result) failed++;
}
var cleanRun = new CleanProgress(5);
var manualUpdater = new UpdateScenarios().Create(allowCheck: false);
await manualUpdater.CheckAsync();
Check("Manual-only updater stays idle when asked to check", manualUpdater.State.Stage == UpdateStage.Idle);
Check("Private builds disable in-app updates", !UpdateService.IsInAppUpdateEnabled);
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
string sampleFileSize = "4 GB";
Check("Simplified Chinese formats scan counts", Loc.Format("3 fichiers", $"{3} files · {sampleFileSize} total") == "3 个文件 · 共 4 GB");
Check("Simplified Chinese preserves English fallback", Loc.T("Inconnu", "A string missing from the catalog") == "A string missing from the catalog");
Check("Simplified Chinese uses standard byte units", ByteFormatter.Format(1_500_000) == "1.5 MB");
var folderWithInterfaceName = new PurgeWin.Models.EverythingElseFolder("sample", "Settings", @"C:\Settings",
    "", "", PurgeWin.Models.EverythingElseBucket.YourFiles, 0);
Check("Chinese interface preserves actual folder names", folderWithInterfaceName.DisplayName == "Settings");
Loc.SetLanguage("fr");
Check("French retains the original translation", Loc.T("Vue d'ensemble", "Overview") == "Vue d'ensemble");
Loc.SetLanguage("en");
Check("English retains the original translation", Loc.T("Vue d'ensemble", "Overview") == "Overview");
Loc.SetLanguage("fr");
Check("Version comes from the running assembly", UpdateService.CurrentVersion == "1.0.3");
Check("Three and four part versions are equal", UpdateService.CompareVersions("1.0.3", "1.0.3.0") == 0);
Check("Same version is never an update", UpdateService.CompareVersions("1.0.3", "1.0.3") == 0);
Check("New patch is an update", UpdateService.CompareVersions("1.0.4", "1.0.3") > 0);
Check("Version prefixes and metadata are normalized", UpdateService.CompareVersions("v1.0.3+build", "1.0.3.0") == 0);
var fixture = new UpdateScenarios();
Check("Current release is not offered", UpdateRelease.Parse(fixture.Release(), "1.0.4", "x64") == null);
Check("Older release is not offered", UpdateRelease.Parse(fixture.Release(), "1.1.0", "x64") == null);
Check("Correct architecture is selected", UpdateRelease.Parse(fixture.Release(), "1.0.3", "x64")?.Asset?.Name.EndsWith("x64-Setup.exe") == true);
Check("Missing architecture does not offer another installer", UpdateRelease.Parse(fixture.Release(), "1.0.3", "arm64")?.Asset == null);
fixture.PreRelease = true;
Check("Prereleases are not offered", UpdateRelease.Parse(fixture.Release(), "1.0.3", "x64") == null);
fixture.PreRelease = false;
try { UpdateRelease.Parse(fixture.Release(url: "https://evil.example/Setup.exe"), "1.0.3", "x64"); Check("Untrusted URLs rejected", false); }
catch (UpdateException) { Check("Untrusted URLs rejected", true); }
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
    Check("Corrupt download never becomes ready", corrupt.State.Error == UpdateError.Integrity);
    Check("Failed partial files are removed", !Directory.GetFiles(fixture.Folder, "*.partial-*").Any());
    fixture.Corrupt = false;
    await corrupt.DownloadAsync();
    Check("Retry recovers after corruption", corrupt.State.Stage == UpdateStage.Ready);
}
finally { fixture.Cleanup(); }

var cancelFixture = new UpdateScenarios { Slow = true };
try
{
    var updater = cancelFixture.Create();
    await updater.CheckAsync();
    var downloading = updater.DownloadAsync();
    await cancelFixture.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    updater.CancelDownload();
    await downloading;
    Check("Cancellation returns to available", updater.State.Stage == UpdateStage.Available);
    Check("Cancelled partial file is removed", !Directory.GetFiles(cancelFixture.Folder, "*.partial-*").Any());
    cancelFixture.Slow = false;
    await updater.DownloadAsync();
    Check("Cancelled download can be retried", updater.State.Stage == UpdateStage.Ready);
}
finally { cancelFixture.Cleanup(); }

var offlineFixture = new UpdateScenarios { Offline = true };
var offline = offlineFixture.Create();
await offline.CheckAsync();
Check("Offline check is recoverable", offline.State.Error == UpdateError.Network);
offlineFixture.Offline = false;
await offline.CheckAsync();
Check("Network recovery allows checking again", offline.State.Stage == UpdateStage.Available);
offlineFixture.MissingAsset = true;
await offline.CheckAsync();
Check("Missing installer is explicit", offline.State.Error == UpdateError.NoInstaller);
offlineFixture.Version = "1.0.3";
await offline.CheckAsync();
Check("A subsequent current version clears stale badge", offline.State.Stage == UpdateStage.UpToDate && offline.State.Info == null);

var plan = UpdateInstaller.BuildStartInfo(@"C:\Downloads\Purge Setup.exe", @"C:\Program Files\Purge", 123, true);
Check("Installer targets existing folder with correct scope", plan.ArgumentList.Contains(@"/DIR=C:\Program Files\Purge") && plan.ArgumentList.Contains("/ALLUSERS"));
Check("Installer waits for parent and requests relaunch", plan.ArgumentList.Contains("/PURGEPID=123") && plan.ArgumentList.Contains("/PURGEUPDATE=1"));
Check("Update never reboots Windows or force-closes applications", plan.ArgumentList.Contains("/NORESTART") && plan.ArgumentList.Contains("/NOCLOSEAPPLICATIONS"));
await ScopeTests.Run(Check);
await FolderAndTrashTests.Run(Check);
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
try
{
    File.WriteAllBytes(Path.Combine(tmpUpd, "Purge-1.0.2-win-x64-Setup.exe"), [1, 2, 3]);
    File.WriteAllBytes(Path.Combine(tmpUpd, "Purge-1.0.5-win-x64-Setup.exe"), [1, 2, 3, 4]);
    File.WriteAllBytes(Path.Combine(tmpUpd, "Purge-1.0.5-win-x64-Setup.exe.partial-abc"), [9]);
    var freedStale = UpdateService.PurgeStaleInstallers(tmpUpd, "1.0.3");
    Check("Stale installed updates and partial files are cleaned while newer ready updates stay",
        freedStale == 4 && !File.Exists(Path.Combine(tmpUpd, "Purge-1.0.2-win-x64-Setup.exe"))
        && !File.Exists(Path.Combine(tmpUpd, "Purge-1.0.5-win-x64-Setup.exe.partial-abc"))
        && File.Exists(Path.Combine(tmpUpd, "Purge-1.0.5-win-x64-Setup.exe")));
}
finally { if (Directory.Exists(tmpUpd)) Directory.Delete(tmpUpd, true); }
var fallbackDigestHex = new string('a', 64);
var bodyFallbackJson = $$"""
{"tag_name":"v1.0.9","draft":false,"prerelease":false,"name":"v1.0.9","body":"{{fallbackDigestHex}}  Purge-1.0.9-win-x64-Setup.exe","assets":[{"name":"Purge-1.0.9-win-x64-Setup.exe","browser_download_url":"https://github.com/stvekoulo/purge/releases/download/v1.0.9/Purge-1.0.9-win-x64-Setup.exe","size":1024}]}
""";
Check("Release parser falls back to verified SHA-256 in release body when API digest is omitted",
    UpdateRelease.Parse(bodyFallbackJson, "1.0.3", "x64")?.Asset?.Sha256 == fallbackDigestHex);
Console.WriteLine($"Failures: {failed}");
return failed == 0 ? 0 : 1;
