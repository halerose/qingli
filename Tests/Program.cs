using System.Net;
using PurgeWin.Services;
using PurgeWin.Utilities;

if (args.Contains("--window-fixture"))
{
    RunningAppTests.RunFixture(args);
    return 0;
}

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
    using var http = UpdateService.CreateHttpClient();
    var github = new UpdateGitHub(http, () => Environment.GetEnvironmentVariable("PURGE_UPDATE_TEST_TOKEN"));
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
if (args.Contains("--credential-store-probe"))
{
    var credentials = new UpdateCredentials("Qingli/verification/" + Guid.NewGuid().ToString("N"));
    try
    {
        if (credentials.Load() != null) throw new Exception("Unexpected credential at the test target.");
        credentials.Save("fixture-token");
        if (credentials.Load() != "fixture-token") throw new Exception("Credential retrieval did not match.");
        credentials.Save("replacement-token");
        if (credentials.Load() != "replacement-token") throw new Exception("Credential replacement did not persist.");
    }
    finally { credentials.Remove(); }
    if (credentials.Load() != null) throw new Exception("Credential removal did not persist.");
    Console.WriteLine("PASS: Windows Credential Manager saves, replaces, reads and removes the test credential.");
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
RunningAppTests.Run(Check);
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
    Check("Release and binary requests target only the fixed GitHub repository with the correct headers",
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
    Check("Corrupt download never becomes ready", corrupt.State.Error == UpdateError.Integrity);
    Check("Failed partial files are removed", !Directory.GetFiles(fixture.Folder, "*.partial-*").Any());
    fixture.Corrupt = false;
    await corrupt.DownloadAsync();
    Check("Retry recovers after corruption", corrupt.State.Stage == UpdateStage.Ready);
}
finally { fixture.Cleanup(); }

var privateFixture = new UpdateScenarios { AccessToken = null };
try
{
    var updater = privateFixture.Create();
    await updater.CheckAsync();
    Check("Missing credentials stop the check before any network request",
        updater.State.Error == UpdateError.TokenRequired && !privateFixture.LatestRequestVerified);
    privateFixture.AccessToken = "fixture-token";
    privateFixture.LatestStatus = System.Net.HttpStatusCode.Unauthorized;
    await updater.CheckAsync();
    Check("Expired credentials can be replaced", updater.State.Error == UpdateError.AccessDenied);
    privateFixture.LatestStatus = System.Net.HttpStatusCode.NotFound;
    privateFixture.AccessStatus = System.Net.HttpStatusCode.NotFound;
    await updater.CheckAsync();
    Check("Private repository authorization failure is not reported as no release", updater.State.Error == UpdateError.AccessDenied);
    privateFixture.AccessStatus = System.Net.HttpStatusCode.OK;
    await updater.CheckAsync();
    Check("An accessible repository can have no official release", updater.State.Stage == UpdateStage.NoRelease);
    privateFixture.LatestStatus = System.Net.HttpStatusCode.OK;
    await updater.CheckAsync();
    privateFixture.AssetRedirect = new Uri("https://untrusted.example/download");
    await updater.DownloadAsync();
    Check("Untrusted asset redirect is rejected before following it",
        updater.State.Error == UpdateError.Integrity && privateFixture.Downloads == 0);
    privateFixture.AssetRedirect = new Uri("https://release-assets.githubusercontent.com/download");
    foreach (var status in new[] { HttpStatusCode.Forbidden, HttpStatusCode.NotFound })
    {
        privateFixture.CdnStatus = status;
        await updater.DownloadAsync();
        Check($"CDN response {status} leaves the update available to retry",
            updater.State.Error == UpdateError.Download && updater.State.HasUpdate && updater.State.InstallerPath == null);
    }
    privateFixture.CdnStatus = HttpStatusCode.OK;
    await updater.DownloadAsync();
    Check("Private download follows signed asset URL without forwarding the token",
        updater.State.Stage == UpdateStage.Ready && privateFixture.AssetRequestVerified && privateFixture.RedirectRequestVerified);
    var verifiedPath = updater.State.InstallerPath!;
    privateFixture.AccessToken = null;
    await updater.CheckAsync(credentialsChanged: true);
    Check("Removing authorization clears the ready action while retaining the verified installer",
        updater.State.Error == UpdateError.TokenRequired && !updater.State.HasUpdate && File.Exists(verifiedPath));
    privateFixture.AccessToken = "fixture-token";
    await updater.CheckAsync(credentialsChanged: true);
    Check("Reauthorization reuses the verified installer", updater.State.Stage == UpdateStage.Ready && privateFixture.Downloads == 1);
}
finally { privateFixture.Cleanup(); }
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
await DiskGrowthTests.Run(Check);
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
{"tag_name":"v1.0.9","draft":false,"prerelease":false,"name":"v1.0.9","body":"{{fallbackDigestHex}}  Purge-1.0.9-win-x64-Setup.exe","assets":[{"id":123,"name":"Purge-1.0.9-win-x64-Setup.exe","size":1024}]}
""";
Check("Release parser falls back to verified SHA-256 in release body when API digest is omitted",
    UpdateRelease.Parse(bodyFallbackJson, "1.0.3", "x64")?.Asset?.Sha256 == fallbackDigestHex);
Console.WriteLine($"Failures: {failed}");
return failed == 0 ? 0 : 1;
