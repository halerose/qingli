using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using PurgeWin.Services;

internal static class BetaUpdateTests
{
    public static async Task RunAsync(Action<string, bool> check)
    {
        RunParserTests(check);
        RunFilePolicyTests(check);
        await RunCoordinatorTestsAsync(check);
        await RunReadyVerificationInterleavingTestsAsync(check);
        await RunTempFileSwapTestsAsync(check);
    }

    private static void RunParserTests(Action<string, bool> check)
    {
        var fixture = new UpdateScenarios { BetaVersion = "2.2.0-beta.12+aaaaaaa" };
        string json = fixture.BetaRelease();
        var parsed = UpdateRelease.ParseBeta(json, "2.2.0-beta.11+bbbbbbb", "x64");
        var asset = parsed?.Asset;
        check("Beta release parser reads full title version, fixed asset, digest and checksum reference",
            parsed is not null && parsed.LatestVersion == "2.2.0-beta.12+aaaaaaa"
            && parsed.Channel == UpdateChannel.Beta
            && asset is not null && asset.Name == "PurgeSetup-beta-win-x64.exe"
            && asset.Id == UpdateScenarios.BetaInstallerAssetId && asset.Size == fixture.Payload.Length
            && asset.Sha256 == fixture.Digest
            && asset.ChecksumAssetId == UpdateScenarios.BetaSumsAssetId && asset.ChecksumSize > 0
            && asset.ChecksumSha256 is { Length: 64 });

        var betaTen = new UpdateScenarios { BetaVersion = "2.2.0-beta.10+aaaaaaa" }.BetaRelease();
        var betaNine = new UpdateScenarios { BetaVersion = "2.2.0-beta.9+bbbbbbb" }.BetaRelease();
        check("Beta numbers order numerically and older packages are never offered",
            UpdateRelease.ParseBeta(betaTen, "2.2.0-beta.9+bbbbbbb", "x64") is not null
            && UpdateRelease.ParseBeta(betaNine, "2.2.0-beta.10+aaaaaaa", "x64") is null);
        check("Same beta number with another commit is not an update",
            UpdateRelease.ParseBeta(json, "2.2.0-beta.12+fffffff", "x64") is null
            && UpdateRelease.ParseBeta(json, "2.2.0-beta.13+fffffff", "x64") is null);
        var noCommit = new UpdateScenarios { BetaVersion = "2.2.0-beta.5" }.BetaRelease();
        check("Beta version without build metadata is parsed",
            UpdateRelease.ParseBeta(noCommit, "2.2.0-beta.4+abcdef1", "x64")?.LatestVersion == "2.2.0-beta.5");
        check("Beta drafts and non-prerelease releases are not candidates",
            UpdateRelease.ParseBeta(new UpdateScenarios { BetaVersion = "2.2.0-beta.12+aaaaaaa", BetaDraft = true }.BetaRelease(),
                "2.2.0-beta.11+bbbbbbb", "x64") is null
            && UpdateRelease.ParseBeta(new UpdateScenarios { BetaVersion = "2.2.0-beta.12+aaaaaaa", BetaPreRelease = false }.BetaRelease(),
                "2.2.0-beta.11+bbbbbbb", "x64") is null);

        var stable = new UpdateScenarios { Version = "2.2.0" }.Release();
        var stableInfo = UpdateRelease.Parse(stable, "2.2.0-beta.12+aaaaaaa", "x64");
        check("Same-core stable final release is offered to a Beta build",
            stableInfo is not null && stableInfo.Channel == UpdateChannel.Stable
            && stableInfo.LatestVersion == "2.2.0" && stableInfo.Asset?.Name == "Purge-2.2.0-win-x64-Setup.exe");

        var missingInstaller = UpdateRelease.ParseBeta(
            new UpdateScenarios { BetaVersion = "2.2.0-beta.12+aaaaaaa", BetaMissingInstaller = true }.BetaRelease(),
            "2.2.0-beta.11+bbbbbbb", "x64");
        check("Beta candidate missing its architecture installer keeps an explicit candidate without an asset",
            missingInstaller is not null && missingInstaller.Asset is null);
        check("Beta parser selects only the matching architecture installer",
            UpdateRelease.ParseBeta(fixture.BetaRelease("arm64"), "2.2.0-beta.11+bbbbbbb", "arm64")
                ?.Asset?.Name == "PurgeSetup-beta-win-arm64.exe"
            && UpdateRelease.ParseBeta(fixture.BetaRelease("arm64"), "2.2.0-beta.11+bbbbbbb", "x64")
                ?.Asset is null);
        var noSumsDigest = UpdateRelease.ParseBeta(
            new UpdateScenarios { BetaVersion = "2.2.0-beta.12+aaaaaaa", BetaOmitSumsDigest = true }.BetaRelease(),
            "2.2.0-beta.11+bbbbbbb", "x64");
        check("A SHA256SUMS asset without an API digest is still referenced by asset ID",
            noSumsDigest?.Asset is { ChecksumAssetId: UpdateScenarios.BetaSumsAssetId, ChecksumSha256: null });

        bool Rejects(Action<UpdateScenarios> configure, UpdateError expected)
        {
            var f = new UpdateScenarios { BetaVersion = "2.2.0-beta.12+aaaaaaa" };
            configure(f);
            try { UpdateRelease.ParseBeta(f.BetaRelease(), "2.2.0-beta.11+bbbbbbb", "x64"); return false; }
            catch (UpdateException e) { return e.Error == expected; }
        }

        check("Beta integrity failures are explicit",
            Rejects(f => f.BetaMissingSums = true, UpdateError.Integrity)
            && Rejects(f => f.BetaInstallerDigestOverride = "invalid", UpdateError.Integrity)
            && Rejects(f => f.BetaInstallerSizeOverride = 512L * 1024 * 1024 + 1, UpdateError.Integrity)
            && Rejects(f => f.BetaSumsSizeOverride = UpdateRelease.MaxChecksumManifestSize + 1, UpdateError.Integrity)
            && Rejects(f => f.BetaSumsDigestOverride = "sha256:xyz", UpdateError.Integrity)
            && Rejects(f => f.BetaInstallerId = 0, UpdateError.Integrity)
            && Rejects(f => f.BetaSumsId = 0, UpdateError.Integrity));
        check("Malformed beta tag or title is a parse failure rather than an update",
            Rejects(f => f.BetaTag = "v2.2.0", UpdateError.Release)
            && Rejects(f => f.BetaTitle = "Purge 2.2.0-beta.12+badz", UpdateError.Release)
            && Rejects(f => f.BetaTitle = "", UpdateError.Release));
    }

    private static void RunFilePolicyTests(Action<string, bool> check)
    {
        const string hex32 = "0123456789abcdef0123456789abcdef";
        check("UpdateFilePolicy accepts exact Beta installer and partial names",
            UpdateFilePolicy.IsPartialUpdateFile($"PurgeSetup-beta-win-x64.exe.partial-{hex32}")
            && UpdateFilePolicy.IsPartialUpdateFile($"PurgeSetup-beta-win-arm64.exe.partial-{hex32.ToUpperInvariant()}")
            && UpdateFilePolicy.IsPartialUpdateFile($"Purge-2.2.0-beta.12+aaaaaaa-win-x64-Setup.exe.partial-{hex32}")
            && UpdateFilePolicy.IsBetaSetupInstaller("PurgeSetup-beta-win-arm64.exe", out var architecture)
            && architecture == "arm64"
            && !UpdateFilePolicy.IsBetaSetupInstaller("PurgeSetup-beta-win-msix.exe", out _)
            && UpdateFilePolicy.TryGetSetupInstallerVersion("Purge-2.2.0-beta.12+aaaaaaa-win-x64-Setup.exe", out var version)
            && version == "2.2.0-beta.12+aaaaaaa");
        check("UpdateFilePolicy rejects malformed or unrelated beta-like names",
            !UpdateFilePolicy.IsPartialUpdateFile("PurgeSetup-beta-win-x64.exe.partial-abc")
            && !UpdateFilePolicy.IsPartialUpdateFile($"PurgeSetup-beta-win-msix.exe.partial-{hex32}")
            && !UpdateFilePolicy.IsPartialUpdateFile($"PurgeSetup-beta-win-x64.exe.partial-{hex32}.lease")
            && !UpdateFilePolicy.IsPartialUpdateFile($"notes.partial-{hex32}")
            && !UpdateFilePolicy.IsPartialUpdateFile($"Purge-2.2.0-beta.01-win-x64-Setup.exe.partial-{hex32}")
            && !UpdateFilePolicy.IsPartialUpdateFile($@"sub\PurgeSetup-beta-win-x64.exe.partial-{hex32}")
            && !UpdateFilePolicy.IsPartialUpdateFile("PurgeSetup-beta-win-x64.exe")
            && !UpdateFilePolicy.IsPartialUpdateFile($"Purge-2.2.0-win-x64-Setup.exe.partial-{hex32}0"));

        string root = Path.Combine(Path.GetTempPath(), "PurgeBetaCleanup-" + Guid.NewGuid().ToString("N"));
        var originalPolicy = CarefulRecycleAdapter.TestVolumePolicyProbe;
        var originalUsage = CarefulRecycleAdapter.TestRecycleBinUsageProbe;
        var originalOperation = CarefulRecycleAdapter.TestRecycleOperation;
        try
        {
            Directory.CreateDirectory(root);
            string old = Path.Combine(root, "Purge-2.2.0-beta.11+aaaaaaa-win-x64-Setup.exe");
            string current = Path.Combine(root, "Purge-2.2.0-beta.12+bbbbbbb-win-x64-Setup.exe");
            string newer = Path.Combine(root, "Purge-2.2.0-beta.13+ccccccc-win-x64-Setup.exe");
            string fixedInstaller = Path.Combine(root, "PurgeSetup-beta-win-x64.exe");
            string fixedPartial = Path.Combine(root, "PurgeSetup-beta-win-x64.exe.partial-" + hex32);
            string cachedPartial = Path.Combine(root, "Purge-2.2.0-beta.12+bbbbbbb-win-x64-Setup.exe.partial-" + hex32);
            string malformed = Path.Combine(root, "PurgeSetup-beta-win-x64.exe.partial-short");
            string unrelated = Path.Combine(root, "notes.partial-backup.txt");
            byte[] sizes = [1, 2, 3, 4, 5, 6, 7, 8];
            foreach (var (path, size) in new[] { old, current, newer, fixedInstaller, fixedPartial, cachedPartial, malformed, unrelated }
                .Zip(sizes, (path, size) => (path, size)))
                File.WriteAllBytes(path, new byte[size]);
            var recycled = new List<string>();
            CarefulRecycleAdapter.TestVolumePolicyProbe = _ => new RecycleVolumePolicyProbe(3, 0, 4096);
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = _ => new RecycleBinUsageProbe(true, 0, 0);
            CarefulRecycleAdapter.TestRecycleOperation = path =>
            {
                recycled.Add(Path.GetFileName(path));
                File.Delete(path);
                return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
            };
            var listed = UpdateService.FindStaleInstallerFiles(root, "2.2.0-beta.12+bbbbbbb")
                .Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            long freed = UpdateService.PurgeStaleInstallers(root, "2.2.0-beta.12+bbbbbbb");
            check("Stale cleanup recycles old Beta caches, the fixed beta installer and exact partials without touching unrelated files",
                listed.SetEquals(new[]
                {
                    Path.GetFileName(old), Path.GetFileName(current), Path.GetFileName(fixedInstaller),
                    Path.GetFileName(fixedPartial), Path.GetFileName(cachedPartial)
                })
                && recycled.Count == 5 && freed == 1 + 2 + 4 + 5 + 6
                && File.Exists(newer) && File.Exists(unrelated) && File.Exists(malformed)
                && !File.Exists(old) && !File.Exists(current) && !File.Exists(fixedInstaller)
                && !File.Exists(fixedPartial) && !File.Exists(cachedPartial));
        }
        finally
        {
            CarefulRecycleAdapter.TestVolumePolicyProbe = originalPolicy;
            CarefulRecycleAdapter.TestRecycleBinUsageProbe = originalUsage;
            CarefulRecycleAdapter.TestRecycleOperation = originalOperation;
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static async Task RunCoordinatorTestsAsync(Action<string, bool> check)
    {
        var dual = new UpdateScenarios { Version = "2.1.2", BetaVersion = "2.2.0-beta.12+aaaaaaa" };
        try
        {
            var updater = dual.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.11+bbbbbbb");
            await updater.CheckAsync();
            check("Beta build queries beta tag and latest stable and offers the newer beta",
                updater.State.Stage == UpdateStage.Available && dual.LatestRequestVerified && dual.BetaRequestVerified
                && updater.State.Info?.Channel == UpdateChannel.Beta
                && updater.State.Info?.LatestVersion == "2.2.0-beta.12+aaaaaaa");
            dual.Version = "2.2.0";
            await updater.CheckAsync();
            check("Same-core stable final wins over a newer beta candidate",
                updater.State.Stage == UpdateStage.Available && updater.State.Info?.Channel == UpdateChannel.Stable
                && updater.State.Info?.LatestVersion == "2.2.0");
            dual.Version = "2.1.2";
            dual.BetaVersion = "2.2.0-beta.11+ccccccc";
            await updater.CheckAsync();
            check("Same beta number with a different commit is not an update",
                updater.State.Stage == UpdateStage.UpToDate && updater.State.Info == null);
            dual.BetaVersion = "2.2.0-beta.10+ccccccc";
            await updater.CheckAsync();
            check("An older beta is never offered as a downgrade",
                updater.State.Stage == UpdateStage.UpToDate && updater.State.Info == null);
        }
        finally { dual.Cleanup(); }

        var mismatch = new UpdateScenarios { Version = "1.0.4", BetaVersion = "2.2.0-beta.12+aaaaaaa" };
        try
        {
            var updater = mismatch.Create(current: "1.0.3", informationalVersion: "2.2.0-beta.11+bbbbbbb");
            await updater.CheckAsync();
            check("A beta informational version whose core differs from the assembly stays on stable-only checks",
                !mismatch.BetaRequested && !mismatch.MixedListRequested
                && updater.State.Stage == UpdateStage.Available
                && updater.State.Info?.Channel == UpdateChannel.Stable);
        }
        finally { mismatch.Cleanup(); }

        var fourSegment = new UpdateScenarios { Version = "2.2.0", BetaVersion = "2.2.0-beta.12+aaaaaaa" };
        try
        {
            var updater = fourSegment.Create(current: "2.2.0.0",
                informationalVersion: "2.2.0.0-beta.5+abcdef1");
            await updater.CheckAsync();
            check("A four-segment prerelease never opens dual-source Beta queries",
                !fourSegment.BetaRequested && !fourSegment.MixedListRequested
                && updater.State.Stage == UpdateStage.UpToDate && updater.State.Info == null);
        }
        finally { fourSegment.Cleanup(); }

        var isolation = new UpdateScenarios { Version = "2.1.2", BetaVersion = "2.2.0-beta.12+aaaaaaa" };
        try
        {
            var updater = isolation.Create(current: "1.0.3");
            await updater.CheckAsync();
            check("A stable build never requests the beta endpoint even when a beta release exists",
                isolation.LatestRequestVerified && !isolation.BetaRequested && !isolation.MixedListRequested
                && updater.State.Info?.Channel == UpdateChannel.Stable);
        }
        finally { isolation.Cleanup(); }

        var failures = new UpdateScenarios { Version = "2.1.2", BetaVersion = "2.2.0-beta.12+aaaaaaa" };
        try
        {
            var updater = failures.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.11+bbbbbbb");
            failures.BetaStatus = HttpStatusCode.InternalServerError;
            await updater.CheckAsync();
            check("A beta tag network failure is reported instead of up-to-date or a stable-only fallback",
                updater.State.Stage == UpdateStage.CheckFailed && updater.State.Error == UpdateError.Network
                && updater.State.Info == null);
            failures.BetaStatus = HttpStatusCode.OK;
            failures.BetaInvalidJson = true;
            await updater.CheckAsync();
            check("A malformed beta release is reported instead of bypassing the failing candidate",
                updater.State.Stage == UpdateStage.CheckFailed && updater.State.Error == UpdateError.Release
                && updater.State.Info == null);
            failures.BetaInvalidJson = false;
            failures.LatestStatus = HttpStatusCode.InternalServerError;
            await updater.CheckAsync();
            check("A latest stable network failure is reported even when a beta candidate exists",
                updater.State.Stage == UpdateStage.CheckFailed && updater.State.Error == UpdateError.Network
                && updater.State.Info == null);
            failures.LatestStatus = HttpStatusCode.OK;
            failures.Version = "2.2.0";
            failures.BetaVersion = "2.3.0-beta.1+aaaaaaa";
            failures.BetaMissingInstaller = true;
            await updater.CheckAsync();
            check("A highest beta candidate missing its installer is not bypassed",
                updater.State.Stage == UpdateStage.CheckFailed && updater.State.Error == UpdateError.NoInstaller
                && updater.State.Info == null);
            failures.BetaMissingInstaller = false;
            failures.Version = "2.2.1";
            failures.BetaDraft = true;
            await updater.CheckAsync();
            check("A draft beta release is skipped while a stable candidate remains",
                updater.State.Stage == UpdateStage.Available && updater.State.Info?.Channel == UpdateChannel.Stable
                && updater.State.Info?.LatestVersion == "2.2.1");
            failures.BetaDraft = false;
            failures.BetaStatus = HttpStatusCode.NotFound;
            await updater.CheckAsync();
            check("A missing beta release is not a candidate",
                updater.State.Stage == UpdateStage.Available && updater.State.Info?.Channel == UpdateChannel.Stable);
            failures.Version = "2.1.2";
            await updater.CheckAsync();
            check("A missing beta release with no newer stable is up to date",
                updater.State.Stage == UpdateStage.UpToDate && updater.State.Info == null);
            failures.LatestStatus = HttpStatusCode.NotFound;
            await updater.CheckAsync();
            check("Both channels missing reports no release",
                updater.State.Stage == UpdateStage.NoRelease && updater.State.Info == null);
        }
        finally { failures.Cleanup(); }

        var download = new UpdateScenarios { Version = "2.1.2", BetaVersion = "2.2.0-beta.12+aaaaaaa" };
        try
        {
            var updater = download.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.11+bbbbbbb");
            await updater.CheckAsync();
            await updater.DownloadAsync();
            string firstPath = updater.State.InstallerPath ?? "";
            check("Beta download validates SHA256SUMS via asset ID before fetching the installer",
                updater.State.Stage == UpdateStage.Ready && download.SumsRequestVerified
                && download.BetaAssetRequestVerified && download.SumsRequests == 1 && download.Downloads == 1
                && firstPath.EndsWith("Purge-2.2.0-beta.12+aaaaaaa-win-x64-Setup.exe", StringComparison.Ordinal)
                && File.ReadAllBytes(firstPath).SequenceEqual(download.Payload)
                && !Directory.GetFiles(download.Folder, "*.partial-*").Any()
                && !Directory.GetFiles(download.Folder, "*.lease").Any());

            download.BetaVersion = "2.2.0-beta.13+ddddddd";
            var newer = download.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.12+aaaaaaa");
            await newer.CheckAsync();
            await newer.DownloadAsync();
            string secondPath = newer.State.InstallerPath ?? "";
            check("Beta downloads are isolated by full version and safe to keep side by side",
                newer.State.Stage == UpdateStage.Ready && secondPath != firstPath
                && File.Exists(firstPath) && File.Exists(secondPath)
                && secondPath.EndsWith("Purge-2.2.0-beta.13+ddddddd-win-x64-Setup.exe", StringComparison.Ordinal));

            int sumsBeforeCheck = download.SumsRequests;
            var cached = download.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.12+aaaaaaa");
            await cached.CheckAsync();
            check("A cached Beta package of the same full version still verifies SHA256SUMS before ready",
                cached.State.Stage == UpdateStage.Ready && cached.State.InstallerPath == secondPath
                && download.SumsRequests == sumsBeforeCheck + 1 && download.SumsRequestVerified);

            int downloadsBeforeRecheck = download.Downloads;
            download.BetaSumDigestOverride = new string('e', 64);
            var conflictCached = download.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.12+aaaaaaa");
            await conflictCached.CheckAsync();
            check("A cached Beta package is rejected when SHA256SUMS conflicts with the asset digest",
                conflictCached.State.Stage == UpdateStage.CheckFailed
                && conflictCached.State.Error == UpdateError.Integrity && conflictCached.State.Info == null
                && download.SumsRequests == sumsBeforeCheck + 2
                && download.Downloads == downloadsBeforeRecheck);
            download.BetaSumDigestOverride = null;

            download.BetaSumsGone = true;
            var goneCached = download.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.12+aaaaaaa");
            await goneCached.CheckAsync();
            check("A cached Beta package is rejected when the SHA256SUMS asset ID returns 404",
                goneCached.State.Stage == UpdateStage.CheckFailed
                && goneCached.State.Error == UpdateError.ReleaseChanged && goneCached.State.Info == null
                && download.SumsRequests == sumsBeforeCheck + 3
                && download.Downloads == downloadsBeforeRecheck);
            download.BetaSumsGone = false;

            var restoredCached = download.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.12+aaaaaaa");
            await restoredCached.CheckAsync();
            check("A cached Beta package returns ready again once the manifest matches",
                restoredCached.State.Stage == UpdateStage.Ready && restoredCached.State.InstallerPath == secondPath
                && download.SumsRequests == sumsBeforeCheck + 4
                && download.Downloads == downloadsBeforeRecheck);
        }
        finally { download.Cleanup(); }

        async Task<(UpdateState State, int Downloads, int SumsRequests, bool NoLeftovers)> AttemptAsync(
            Action<UpdateScenarios> configure)
        {
            var f = new UpdateScenarios { Version = "2.1.2", BetaVersion = "2.2.0-beta.12+aaaaaaa" };
            configure(f);
            try
            {
                var u = f.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.11+bbbbbbb");
                await u.CheckAsync();
                if (u.State.Stage == UpdateStage.Available) await u.DownloadAsync();
                bool noLeftovers = !Directory.Exists(f.Folder)
                    || (!Directory.GetFiles(f.Folder, "*.partial-*").Any()
                        && !Directory.GetFiles(f.Folder, "*.lease").Any());
                return (u.State, f.Downloads, f.SumsRequests, noLeftovers);
            }
            finally { f.Cleanup(); }
        }

        var tampered = await AttemptAsync(f => f.BetaSumDigestOverride = new string('c', 64));
        check("A SHA256SUMS entry disagreeing with the asset digest blocks the beta download",
            tampered.State.Stage == UpdateStage.Error && tampered.State.Error == UpdateError.Integrity
            && tampered.Downloads == 0 && tampered.SumsRequests == 1 && tampered.NoLeftovers);
        var duplicate = await AttemptAsync(f => f.BetaSumDuplicate = true);
        check("A duplicate SHA256SUMS entry never matches uniquely",
            duplicate.State.Stage == UpdateStage.Error && duplicate.State.Error == UpdateError.Integrity
            && duplicate.Downloads == 0 && duplicate.SumsRequests == 1 && duplicate.NoLeftovers);
        var malformedSum = await AttemptAsync(f => f.BetaSumDigestOverride = "invalid");
        check("A malformed SHA256SUMS entry is rejected",
            malformedSum.State.Stage == UpdateStage.Error && malformedSum.State.Error == UpdateError.Integrity
            && malformedSum.Downloads == 0 && malformedSum.SumsRequests == 1 && malformedSum.NoLeftovers);
        var tamperedManifest = await AttemptAsync(f => f.BetaSumsDigestOverride = "sha256:" + new string('d', 64));
        check("A tampered SHA256SUMS asset digest is rejected",
            tamperedManifest.State.Stage == UpdateStage.Error && tamperedManifest.State.Error == UpdateError.Integrity
            && tamperedManifest.Downloads == 0 && tamperedManifest.SumsRequests == 1 && tamperedManifest.NoLeftovers);
        var goneSums = await AttemptAsync(f => f.BetaSumsGone = true);
        check("A 404 while replacing SHA256SUMS prompts a fresh check",
            goneSums.State.Stage == UpdateStage.CheckFailed && goneSums.State.Error == UpdateError.ReleaseChanged
            && goneSums.State.Info == null && goneSums.Downloads == 0 && goneSums.SumsRequests == 1);
        var goneInstaller = await AttemptAsync(f => f.BetaAssetGone = true);
        check("A 404 while replacing the beta installer prompts a fresh check",
            goneInstaller.State.Stage == UpdateStage.CheckFailed
            && goneInstaller.State.Error == UpdateError.ReleaseChanged && goneInstaller.State.Info == null
            && goneInstaller.Downloads == 0 && goneInstaller.SumsRequests == 1);
        var bounded = await AttemptAsync(f => { f.SumsOmitContentLength = true; f.BetaSumsSizeOverride = 10; });
        check("A manifest stream exceeding its declared size is rejected with bounded reads",
            bounded.State.Stage == UpdateStage.Error && bounded.State.Error == UpdateError.Integrity
            && bounded.Downloads == 0 && bounded.SumsRequests == 1 && bounded.NoLeftovers);
        var noContentLength = await AttemptAsync(f => f.SumsOmitContentLength = true);
        check("A manifest without Content-Length is bounded and accepted when exact",
            noContentLength.State.Stage == UpdateStage.Ready && noContentLength.Downloads == 1
            && noContentLength.SumsRequests == 1 && noContentLength.NoLeftovers);
        var missingManifest = await AttemptAsync(f => f.BetaMissingSums = true);
        check("A Beta release without SHA256SUMS is rejected before download",
            missingManifest.State.Stage == UpdateStage.CheckFailed && missingManifest.State.Error == UpdateError.Integrity
            && missingManifest.Downloads == 0 && missingManifest.SumsRequests == 0);
        var oversizedManifest = await AttemptAsync(f => f.BetaSumsSizeOverride = UpdateRelease.MaxChecksumManifestSize + 1);
        check("A manifest declared above the size limit is rejected at parse time",
            oversizedManifest.State.Stage == UpdateStage.CheckFailed && oversizedManifest.State.Error == UpdateError.Integrity
            && oversizedManifest.Downloads == 0);
        var corrupt = await AttemptAsync(f => f.Corrupt = true);
        check("A corrupt beta installer never becomes ready and leaves no partial or lease",
            corrupt.State.Stage == UpdateStage.Error && corrupt.State.Error == UpdateError.Integrity
            && corrupt.Downloads == 1 && corrupt.SumsRequests == 1 && corrupt.NoLeftovers);

        var cancelFixture = new UpdateScenarios(Path.Combine(Path.GetTempPath(), "PurgeBetaCancel-" + Guid.NewGuid().ToString("N")))
        {
            Version = "2.1.2",
            BetaVersion = "2.2.0-beta.12+aaaaaaa",
            Slow = true
        };
        try
        {
            var updater = cancelFixture.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.11+bbbbbbb");
            await updater.CheckAsync();
            var downloading = updater.DownloadAsync();
            await cancelFixture.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            updater.CancelDownload();
            await downloading;
            check("Cancelling a beta download releases its partial and lease and returns to available",
                updater.State.Stage == UpdateStage.Available && updater.State.Error == null && updater.State.HasUpdate
                && !Directory.GetFiles(cancelFixture.Folder, "*.partial-*").Any()
                && !Directory.GetFiles(cancelFixture.Folder, "*.lease").Any());
            cancelFixture.Slow = false;
            await updater.DownloadAsync();
            check("Cancelled beta download can be retried", updater.State.Stage == UpdateStage.Ready);
        }
        finally { cancelFixture.Cleanup(); }
    }

    private static async Task RunReadyVerificationInterleavingTestsAsync(Action<string, bool> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "PurgeReadyInterleave-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            byte[] payload = Enumerable.Range(0, 131072).Select(i => (byte)(i % 251)).ToArray();
            string targetPayload = Path.Combine(root, "payload-target.exe");
            File.WriteAllBytes(targetPayload, payload);

            async Task<bool> AttemptAsync(string label, Func<string, bool>? replaceCache)
            {
                string folder = Path.Combine(root, "updates-" + label);
                var fixture = new UpdateScenarios(folder)
                {
                    Version = "2.1.2",
                    BetaVersion = "2.2.0-beta.12+aaaaaaa"
                };
                string? mutatedPath = null;
                try
                {
                    var seed = fixture.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.11+bbbbbbb");
                    await seed.CheckAsync();
                    await seed.DownloadAsync();
                    if (seed.State.Stage != UpdateStage.Ready || seed.State.InstallerPath is null) return false;
                    string cachePath = seed.State.InstallerPath;
                    if (!File.Exists(cachePath) || !File.ReadAllBytes(cachePath).SequenceEqual(payload)) return false;

                    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    fixture.SumsGate = gate;
                    fixture.SumsStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    var cached = fixture.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.11+bbbbbbb");
                    var checking = cached.CheckAsync();
                    await fixture.SumsStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

                    bool mutated;
                    if (replaceCache is null)
                    {
                        File.Delete(cachePath);
                        mutated = !File.Exists(cachePath);
                    }
                    else
                    {
                        File.Delete(cachePath);
                        mutatedPath = cachePath;
                        mutated = replaceCache(cachePath);
                    }

                    gate.TrySetResult();
                    await checking;

                    bool neverReady = cached.State.Stage == UpdateStage.Available
                        && cached.State.Info is not null
                        && cached.State.Error is null
                        && cached.State.InstallerPath is null;
                    bool targetIntact = File.Exists(targetPayload)
                        && File.ReadAllBytes(targetPayload).SequenceEqual(payload);
                    bool recovered = true;
                    if (replaceCache is null)
                    {
                        await cached.DownloadAsync();
                        recovered = cached.State.Stage == UpdateStage.Ready
                            && cached.State.InstallerPath == cachePath
                            && File.Exists(cachePath)
                            && File.ReadAllBytes(cachePath).SequenceEqual(payload);
                    }
                    return mutated && neverReady && targetIntact && recovered;
                }
                finally
                {
                    fixture.SumsGate?.TrySetResult();
                    if (mutatedPath is not null)
                    {
                        try
                        {
                            if (File.Exists(mutatedPath)) File.Delete(mutatedPath);
                            else if (Directory.Exists(mutatedPath)) RemoveJunction(mutatedPath);
                        }
                        catch { }
                    }
                    fixture.Cleanup();
                }
            }

            check("Deleting the cached package while SHA256SUMS is in flight returns to Available and redownloads safely",
                await AttemptAsync("delete", null));

            string junctionTarget = Directory.CreateDirectory(Path.Combine(root, "junction-target")).FullName;
            string probeLink = Path.Combine(root, "symlink-probe.exe");
            bool symlinkSupported = TryCreateFileSymlink(probeLink, targetPayload);
            if (symlinkSupported)
            {
                try { File.Delete(probeLink); } catch { }
                check("Replacing the cached package with a symlink while SHA256SUMS is in flight never enters Ready",
                    await AttemptAsync("symlink", path =>
                    {
                        File.Delete(path);
                        return TryCreateFileSymlink(path, targetPayload);
                    }));
            }
            else
            {
                Console.WriteLine(
                    "NOTE: symlink creation is unavailable in this environment; junction and hardlink swap coverage is used instead.");
                check("Replacing the cached package with a junction while SHA256SUMS is in flight never enters Ready",
                    await AttemptAsync("junction", path =>
                    {
                        File.Delete(path);
                        return TryCreateJunction(path, junctionTarget);
                    }));
                check("Replacing the cached package with a hardlink while SHA256SUMS is in flight never enters Ready",
                    await AttemptAsync("hardlink", path =>
                    {
                        File.Delete(path);
                        return TryCreateHardlink(path, targetPayload);
                    }));
            }
        }
        catch (Exception ex)
        {
            check("Ready cache verification interleaving fixture should not throw: " + ex.Message, false);
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static async Task RunTempFileSwapTestsAsync(Action<string, bool> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "PurgeTempSwap-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            byte[] payload = Enumerable.Range(0, 131072).Select(i => (byte)(i % 251)).ToArray();
            string targetPayload = Path.Combine(root, "payload-target.exe");
            File.WriteAllBytes(targetPayload, payload);

            async Task<bool> AttemptSwapAsync(string label, Func<string, string, bool> createLink)
            {
                string folder = Path.Combine(root, "updates-" + label);
                var fixture = new UpdateScenarios(folder)
                {
                    Version = "2.2.0",
                    BetaVersion = "2.2.0-beta.12+aaaaaaa"
                };
                string? swappedPath = null;
                try
                {
                    var updater = fixture.Create(current: "2.2.0", informationalVersion: "2.2.0-beta.11+bbbbbbb");
                    await updater.CheckAsync();
                    bool replaced = false;
                    updater.StateChanged += state =>
                    {
                        if (state.Stage != UpdateStage.Verifying || replaced) return;
                        var partial = Directory.GetFiles(folder, "*.partial-*")
                            .FirstOrDefault(file => !ActiveUpdateDownload.IsLeaseFile(Path.GetFileName(file)));
                        if (partial is null) return;
                        File.Delete(partial);
                        if (!createLink(partial, targetPayload)) return;
                        replaced = true;
                        swappedPath = partial;
                    };
                    await updater.DownloadAsync();
                    string finalPath = Path.Combine(folder, "Purge-2.2.0-beta.12+aaaaaaa-win-x64-Setup.exe");
                    check($"Temp file replaced by {label} is rejected before Ready",
                        replaced && updater.State.Stage == UpdateStage.Error
                        && updater.State.Error == UpdateError.Integrity
                        && updater.State.InstallerPath is null && !File.Exists(finalPath)
                        && File.Exists(targetPayload) && File.ReadAllBytes(targetPayload).SequenceEqual(payload));
                    return replaced;
                }
                finally
                {
                    if (swappedPath is not null)
                    {
                        try
                        {
                            if (File.Exists(swappedPath)) File.Delete(swappedPath);
                            else if (Directory.Exists(swappedPath)) RemoveJunction(swappedPath);
                        }
                        catch { }
                    }
                    fixture.Cleanup();
                }
            }

            await AttemptSwapAsync("hardlink", TryCreateHardlink);

            string junctionTarget = Directory.CreateDirectory(Path.Combine(root, "junction-target")).FullName;
            if (!await AttemptSwapAsync("junction", (link, _) => TryCreateJunction(link, junctionTarget)))
                check("Junction replacement fixture was created for the temp file check", false);

            string probeLink = Path.Combine(root, "symlink-probe.txt");
            bool symlinkSupported = TryCreateFileSymlink(probeLink, targetPayload);
            if (symlinkSupported)
            {
                try { File.Delete(probeLink); } catch { }
                if (!await AttemptSwapAsync("symlink", TryCreateFileSymlink))
                    check("Symlink replacement fixture was created for the temp file check", false);
            }
            else
            {
                Console.WriteLine(
                    "NOTE: symlink creation is unavailable in this environment; hardlink swap coverage is used instead.");
            }
        }
        catch (Exception ex)
        {
            check("Temp file link replacement fixture should not throw: " + ex.Message, false);
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static bool TryCreateFileSymlink(string linkPath, string targetPath) =>
        RunCmd($"mklink \"{linkPath}\" \"{targetPath}\"").ExitCode == 0 && File.Exists(linkPath);

    private static bool TryCreateHardlink(string linkPath, string targetPath) =>
        RunCmd($"mklink /H \"{linkPath}\" \"{targetPath}\"").ExitCode == 0 && File.Exists(linkPath);

    private static bool TryCreateJunction(string linkPath, string targetPath) =>
        RunCmd($"mklink /J \"{linkPath}\" \"{targetPath}\"").ExitCode == 0 && Directory.Exists(linkPath);

    private static void RemoveJunction(string linkPath)
    {
        try
        {
            if (Directory.Exists(linkPath)) RunCmd($"rmdir \"{linkPath}\"");
        }
        catch { }
    }

    private static (int ExitCode, string Output) RunCmd(string arguments)
    {
        var info = new ProcessStartInfo("cmd.exe", "/c " + arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(info)!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
