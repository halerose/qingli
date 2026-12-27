using System.Security.Cryptography;
using System.Text.Json.Nodes;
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
            UpdateAsset BetaAsset() => new("PurgeSetup-beta-win-x64.exe", 1, bytes.Length, digest);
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

            check("Beta rollback packages validate full version, channel and architecture",
                cache.Save("rollback", payload, "2.2.0-beta.10+aaaaaaa", BetaAsset(),
                    UpdateChannel.Beta, "x64")
                && cache.Save("rollback", payload, "2.2.0-beta.10+aaaaaaa",
                    new UpdateAsset("Purge-2.2.0-beta.10+aaaaaaa-win-x64-Setup.exe", 1, bytes.Length, digest),
                    UpdateChannel.Beta, "x64")
                && cache.GetRollbackInstaller("2.2.0-beta.11+bbbbbbb", UpdateChannel.Beta, "x64") is not null
                && cache.GetRollbackInstaller("2.2.0-beta.11+bbbbbbb", UpdateChannel.Beta, "x86") is null
                && cache.GetRollbackInstaller("2.2.0-beta.10+ccccccc", UpdateChannel.Beta, "x64") is null
                && cache.GetRollbackInstaller("2.2.0", UpdateChannel.Stable, "x64") is null);
            check("Stable recovery never falls back to a Beta package",
                cache.GetRollbackInstaller("2.2.0") is null
                && !cache.TryLaunchRollback("2.2.0", UpdateChannel.Stable, "x64", _ => launches++));

            string rollbackRoot = Path.Combine(root, "updates", "rollback");
            string activeId = File.ReadAllText(Path.Combine(rollbackRoot, "active.txt")).Trim();
            string metadataPath = Path.Combine(rollbackRoot, activeId, "metadata.json");
            string savedMetadata = File.ReadAllText(metadataPath);
            File.WriteAllText(metadataPath, savedMetadata.Replace("\"beta\"", "\"stable\"", StringComparison.Ordinal));
            check("A rollback entry whose stored channel disagrees with its version is rejected",
                cache.GetVerified("rollback") is null);
            File.WriteAllText(metadataPath, savedMetadata);
            check("Restoring valid beta rollback metadata makes the package usable again",
                cache.GetVerified("rollback") is not null);

            var legacyCache = new UpdateRollbackCache(Path.Combine(root, "legacy-updates"));
            check("Legacy stable rollback metadata can be written without channel fields",
                legacyCache.Save("rollback", payload, "1.0.2", Asset("1.0.2")));
            string legacyDirectory = Path.Combine(root, "legacy-updates", "rollback");
            string legacyId = File.ReadAllText(Path.Combine(legacyDirectory, "active.txt")).Trim();
            string legacyMetadataPath = Path.Combine(legacyDirectory, legacyId, "metadata.json");
            var legacyNode = JsonNode.Parse(File.ReadAllText(legacyMetadataPath))!.AsObject();
            legacyNode.Remove("Channel");
            legacyNode.Remove("Architecture");
            File.WriteAllText(legacyMetadataPath, legacyNode.ToJsonString());
            check("Legacy rollback metadata without channel or architecture remains usable for stable recovery",
                legacyCache.GetRollbackInstaller("1.0.3") is not null);

            var exactCache = new UpdateRollbackCache(Path.Combine(root, "exact-updates"));
            check("Beta candidate and current fixtures sharing beta.N with different +commit are saved",
                exactCache.Save("candidate", payload, "2.2.0-beta.10+aaaaaaa",
                    new UpdateAsset("Purge-2.2.0-beta.10+aaaaaaa-win-x64-Setup.exe", 1, bytes.Length, digest),
                    UpdateChannel.Beta, "x64")
                && exactCache.Save("current", payload, "2.2.0-beta.10+bbbbbbb",
                    new UpdateAsset("Purge-2.2.0-beta.10+bbbbbbb-win-x64-Setup.exe", 1, bytes.Length, digest),
                    UpdateChannel.Beta, "x64"));
            exactCache.PromoteCandidate("2.2.0", "2.2.0-beta.10+bbbbbbb", "x64");
            check("Same beta.N with a different +commit candidate is never promoted to current",
                exactCache.GetVerified("current")?.Metadata.Version == "2.2.0-beta.10+bbbbbbb"
                && exactCache.GetVerified("candidate")?.Metadata.Version == "2.2.0-beta.10+aaaaaaa");
            check("Rollback cache identity matching compares the complete canonical version including +commit",
                !exactCache.CopyVerified("current", "rollback", "2.2.0-beta.10+aaaaaaa", UpdateChannel.Beta, "x64")
                && exactCache.CopyVerified("current", "rollback", "2.2.0-beta.10+bbbbbbb", UpdateChannel.Beta, "x64"));
            exactCache.PromoteCandidate("2.2.0", "2.2.0-beta.10+aaaaaaa", "x64");
            check("Exact matching +commit candidate promotes normally",
                exactCache.GetVerified("current")?.Metadata.Version == "2.2.0-beta.10+aaaaaaa"
                && exactCache.GetVerified("candidate") is null);

            var revisionCache = new UpdateRollbackCache(Path.Combine(root, "revision-updates"));
            check("Stable four-part running version rolls back to a lower three-part package",
                revisionCache.Save("rollback", payload, "2.2.0", Asset("2.2.0"), UpdateChannel.Stable, "x64")
                && revisionCache.GetRollbackInstaller("2.2.0.1", UpdateChannel.Stable, "x64") is not null
                && revisionCache.GetRollbackInstaller("2.2.0.1") is not null
                && revisionCache.GetRollbackInstaller("2.2.0", UpdateChannel.Stable, "x64") is null
                && revisionCache.GetRollbackInstaller("2.2.0.1", UpdateChannel.Stable, "x86") is null);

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

            var betaFixture = new UpdateScenarios(Path.Combine(root, "beta-updates"))
            {
                Version = "2.1.2",
                BetaVersion = "2.2.0-beta.11+bbbbbbb"
            };
            try
            {
                var betaUpdater = betaFixture.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.10+aaaaaaa");
                await betaUpdater.CheckAsync();
                check("Beta update is offered from the rolling beta release",
                    betaUpdater.State.Stage == UpdateStage.Available
                    && betaUpdater.State.Info?.Channel == UpdateChannel.Beta
                    && betaUpdater.State.Info?.LatestVersion == "2.2.0-beta.11+bbbbbbb");
                await betaUpdater.DownloadAsync();
                check("Beta download is stored under its full version",
                    betaUpdater.State.Stage == UpdateStage.Ready
                    && betaUpdater.State.InstallerPath?.EndsWith("Purge-2.2.0-beta.11+bbbbbbb-win-x64-Setup.exe",
                        StringComparison.Ordinal) == true);
                check("Beta update can start", await betaUpdater.RestartToInstallAsync(@"C:\Purge Test", 123));
                var betaCache = new UpdateRollbackCache(betaFixture.Folder);
                check("First manual Beta never seeds rollback from a v tag",
                    !betaFixture.SeedRequested && betaCache.GetVerified("candidate") is not null
                    && betaCache.GetRollbackInstaller("2.2.0-beta.11+bbbbbbb", UpdateChannel.Beta, "x64") is null);
                betaCache.PromoteCandidate("2.2.0", "2.2.0-beta.11+bbbbbbb", "x64");
                var promoted = betaCache.GetVerified("current");
                check("Beta startup promotes the full-version candidate",
                    promoted is not null && promoted.Value.Metadata.Version == "2.2.0-beta.11+bbbbbbb"
                    && promoted.Value.Metadata.Channel == "beta" && promoted.Value.Metadata.Architecture == "x64");

                betaFixture.BetaVersion = "2.2.0-beta.12+ccccccc";
                var nextBeta = betaFixture.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.11+bbbbbbb");
                await nextBeta.CheckAsync();
                await nextBeta.DownloadAsync();
                check("Next Beta update starts", await nextBeta.RestartToInstallAsync(@"C:\Purge Test", 123));
                check("Next Beta upgrade preserves the previous Beta package in rollback without tag seeding",
                    !betaFixture.SeedRequested
                    && betaCache.GetRollbackInstaller("2.2.0-beta.12+ccccccc", UpdateChannel.Beta, "x64")
                        ?.EndsWith("PurgeSetup-beta-win-x64.exe", StringComparison.Ordinal) == true
                    && betaCache.GetRollbackInstaller("2.2.0-beta.12+ccccccc", UpdateChannel.Stable, "x64") is null);

                betaCache.PromoteCandidate("2.2.0", "2.2.0-beta.12+ccccccc", "x64");
                betaFixture.Version = "2.2.0";
                var switchUpdater = betaFixture.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.12+ccccccc");
                await switchUpdater.CheckAsync();
                check("Same-core stable release wins over the running Beta",
                    switchUpdater.State.Stage == UpdateStage.Available
                    && switchUpdater.State.Info?.Channel == UpdateChannel.Stable
                    && switchUpdater.State.Info?.LatestVersion == "2.2.0");
                await switchUpdater.DownloadAsync();
                check("Stable switch downloads install and start", await switchUpdater.RestartToInstallAsync(@"C:\Purge Test", 123)
                    && switchUpdater.State.Info?.Channel == UpdateChannel.Stable);
                betaCache.PromoteCandidate("2.2.0", "2.2.0", "x64");
                check("After switching to stable, rollback still holds Beta but stable recovery ignores it",
                    betaCache.GetVerified("current")?.Metadata.Version == "2.2.0"
                    && betaCache.GetRollbackInstaller("2.2.0", UpdateChannel.Stable, "x64") is null
                    && betaCache.GetVerified("rollback")?.Metadata.Channel == "beta");
            }
            finally { betaFixture.Cleanup(); }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }
}
