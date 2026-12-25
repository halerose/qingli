using System.Security.Cryptography;
using PurgeWin.Services;

internal static class StartupRecoveryTests
{
    internal static async Task RunAsync(Action<string, bool> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "purge-recovery-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
            var guard = new StartupRecovery(root);
            check("First startup proceeds", guard.Begin([], now) == StartupAction.Normal);
            guard = new StartupRecovery(root);
            check("Second failed startup proceeds", guard.Begin([], now.AddSeconds(15)) == StartupAction.Normal);
            guard = new StartupRecovery(root);
            check("Third startup in 60 seconds enters recovery", guard.Begin([], now.AddSeconds(30)) == StartupAction.Recover);

            guard.Clear();
            guard.Begin([], now);
            new StartupRecovery(root).Begin([], now.AddSeconds(61));
            check("Startups outside 60 seconds do not trip recovery",
                new StartupRecovery(root).Begin([], now.AddSeconds(62)) == StartupAction.Normal);

            guard.Clear();
            guard.Begin([], now);
            new StartupRecovery(root).Begin([], now.AddSeconds(1));
            var stable = new StartupRecovery(root);
            stable.Begin([], now.AddSeconds(2));
            stable.MarkStable();
            check("A stable startup clears all failed attempts", new StartupRecovery(root).Begin([], now.AddSeconds(3)) == StartupAction.Normal
                && new StartupRecovery(root).Begin([], now.AddSeconds(4)) == StartupAction.Normal);

            File.WriteAllText(Path.Combine(root, "startup-state.json"), "{broken");
            check("A damaged state file is safely replaced", new StartupRecovery(root).Begin([], now) == StartupAction.Normal);
            string settings = Path.Combine(root, "settings.json");
            string history = Path.Combine(root, "history.json");
            File.WriteAllText(settings, "original settings");
            File.WriteAllText(history, "cleanup history");
            string? backup = guard.ResetSettings(now);
            check("Safe reset backs up settings before removing them and preserves history",
                backup is not null && backup.EndsWith(".bak", StringComparison.Ordinal)
                && File.ReadAllText(backup) == "original settings" && !File.Exists(settings)
                && File.ReadAllText(history) == "cleanup history");

            check("Recover argument is recognized", StartupRecovery.ParseArguments(["--RECOVER"]) == StartupAction.Recover);
            check("Self-test and all probe arguments bypass recovery", new[] { "--selftest", "--scope-probe", "--anyprobe", "--screenshots", "--scheduled-clean", "--uninstall-cleanup" }
                .All(a => StartupRecovery.ParseArguments(["--recover", a]) == StartupAction.Bypass));
            string before = File.ReadAllText(Path.Combine(root, "startup-state.json"));
            check("A bypass does not alter crash state", new StartupRecovery(root).Begin(["--scope-probe"], now) == StartupAction.Bypass
                && File.ReadAllText(Path.Combine(root, "startup-state.json")) == before);

            var cache = new UpdateRollbackCache(Path.Combine(root, "updates"));
            byte[] bytes = [1, 2, 3, 4];
            string payload = Path.Combine(root, "fixture.exe");
            File.WriteAllBytes(payload, bytes);
            string digest = Convert.ToHexString(SHA256.HashData(bytes));
            UpdateAsset Asset(string version) => new($"Purge-{version}-win-x64-Setup.exe", 1, bytes.Length, digest);
            check("Verified rollback packages can be saved", cache.Save("rollback", payload, "1.0.1", Asset("1.0.1"))
                && cache.Save("rollback", payload, "1.0.2", Asset("1.0.2")));
            string? previous = cache.GetRollbackInstaller("1.0.3");
            check("Only the most recent previous installer is retained", previous is not null && previous.EndsWith(Asset("1.0.2").Name, StringComparison.Ordinal)
                && Directory.GetDirectories(Path.Combine(root, "updates", "rollback")).Length == 1);
            UpdateService.PurgeStaleInstallers(Path.Combine(root, "updates"), "1.0.3");
            check("Temporary update cleanup preserves the rollback folder", cache.GetRollbackInstaller("1.0.3") == previous);
            File.WriteAllBytes(previous!, [4, 3, 2, 1]);
            int launches = 0;
            check("A tampered installer is never launched", !cache.TryLaunchRollback("1.0.3", _ => launches++) && launches == 0);

            var fixture = new UpdateScenarios { SeedCurrent = true };
            try
            {
                var updater = fixture.Create();
                await updater.CheckAsync();
                await updater.DownloadAsync();
                check("A verified upgrade can start with a seeded previous release", await updater.RestartToInstallAsync(@"C:\Purge Test", 123));
                var updateCache = new UpdateRollbackCache(fixture.Folder);
                check("First upgrade caches its current release for offline rollback", updateCache.GetRollbackInstaller("1.0.4") is not null);
                check("Downloaded upgrade stays a candidate until a stable startup", updateCache.GetVerified("candidate") is not null
                    && updateCache.GetVerified("current") is null);
                updateCache.PromoteCandidate("1.0.4");
                check("Stable startup promotes the matching candidate and removes its duplicate", updateCache.GetVerified("current") is not null
                    && updateCache.GetVerified("candidate") is null);
                fixture.Version = "1.0.5";
                var next = fixture.Create(current: "1.0.4");
                await next.CheckAsync();
                await next.DownloadAsync();
                check("Next upgrade starts", await next.RestartToInstallAsync(@"C:\Purge Test", 123));
                check("Next upgrade replaces rollback with the last stable version", updateCache.GetRollbackInstaller("1.0.5")?.EndsWith("Purge-1.0.4-win-x64-Setup.exe", StringComparison.Ordinal) == true
                    && Directory.GetDirectories(Path.Combine(fixture.Folder, "rollback")).Length == 1);
            }
            finally { fixture.Cleanup(); }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }
}
