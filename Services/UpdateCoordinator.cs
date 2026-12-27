using PurgeWin.Utilities;

namespace PurgeWin.Services;

internal sealed class UpdateCoordinator(UpdateGitHub github, string folder, string currentVersion, string architecture,
    Action<string, string, int>? startInstaller = null, Func<bool>? isCurrentStable = null,
    string? informationalVersion = null)
{
    private readonly SemaphoreSlim _operation = new(1, 1);
    private readonly UpdateDownloader _downloader = new(github, folder);
    private readonly UpdateRollbackCache _rollback = new(folder);
    private readonly bool _betaChannel = ReleaseChannel.IsBetaChannel(informationalVersion ?? currentVersion, currentVersion);
    private readonly string _currentFullVersion = ReleaseChannel.IsBetaChannel(informationalVersion ?? currentVersion, currentVersion)
        ? informationalVersion! : currentVersion;
    private CancellationTokenSource? _downloadCts;
    private UpdateState _state = new();
    public UpdateState State => Volatile.Read(ref _state);
    public event Action<UpdateState>? StateChanged;

#if PURGE_UX_TEST
    internal void TestSetReady(UpdateInfo info, string path) => Set(new(UpdateStage.Ready, info, InstallerPath: path));
#endif

    private void Set(UpdateState state)
    {
        Volatile.Write(ref _state, state);
        StateChanged?.Invoke(state);
    }

    public async Task CheckAsync()
    {
        if (!await _operation.WaitAsync(0)) return;
        try
        {
            if (State.Stage is UpdateStage.Installing or UpdateStage.Ready) return;
            Set(new(UpdateStage.Checking));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var (info, anyRelease) = _betaChannel
                ? await CheckBetaAsync(timeout.Token)
                : await CheckStableAsync(timeout.Token);
            if (info == null) { Set(new(anyRelease ? UpdateStage.UpToDate : UpdateStage.NoRelease)); return; }
            if (info.Asset == null) { Set(new(UpdateStage.CheckFailed, Error: UpdateError.NoInstaller)); return; }
            string path = _downloader.GetPath(info);
            Set(await _downloader.IsVerifiedForReadyAsync(path, info, timeout.Token)
                ? new(UpdateStage.Ready, info, info.Asset.Size, info.Asset.Size, path)
                : new(UpdateStage.Available, info));
        }
        catch (UpdateException e) { Set(new(UpdateStage.CheckFailed, Error: e.Error)); }
        catch (System.Text.Json.JsonException) { Set(new(UpdateStage.CheckFailed, Error: UpdateError.Release)); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            Set(new(UpdateStage.CheckFailed, Error: UpdateError.Network));
        }
        catch (Exception) { Set(new(UpdateStage.CheckFailed, Error: UpdateError.Release)); }
        finally { _operation.Release(); }
    }

    private async Task<(UpdateInfo? Info, bool AnyRelease)> CheckStableAsync(CancellationToken token)
    {
        string? json = await github.GetLatestReleaseAsync(token);
        if (json == null) return (null, false);
        return (UpdateRelease.Parse(json, _currentFullVersion, architecture), true);
    }

    private async Task<(UpdateInfo? Info, bool AnyRelease)> CheckBetaAsync(CancellationToken token)
    {
        var betaTask = github.GetBetaReleaseAsync(token);
        var stableTask = github.GetLatestReleaseAsync(token);
        await Task.WhenAll(betaTask, stableTask);
        string? betaJson = betaTask.Result;
        string? stableJson = stableTask.Result;
        UpdateInfo? beta = betaJson is null ? null : UpdateRelease.ParseBeta(betaJson, _currentFullVersion, architecture);
        UpdateInfo? stable = stableJson is null ? null : UpdateRelease.Parse(stableJson, _currentFullVersion, architecture);
        bool anyRelease = betaJson != null || stableJson != null;
        if (beta == null) return (stable, anyRelease);
        if (stable == null) return (beta, anyRelease);
        return UpdateVersion.Parse(beta.LatestVersion).CompareTo(UpdateVersion.Parse(stable.LatestVersion)) > 0
            ? (beta, true)
            : (stable, true);
    }

    public async Task DownloadAsync()
    {
        if (!await _operation.WaitAsync(0)) return;
        var info = State.Info;
        try
        {
            if (info?.Asset == null || State.Stage is UpdateStage.Ready or UpdateStage.Installing) return;
            using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            _downloadCts = cancel;
            Set(new(UpdateStage.Downloading, info, TotalBytes: info.Asset.Size));
            string path = await _downloader.DownloadAsync(info,
                bytes => Set(new(UpdateStage.Downloading, info, bytes, info.Asset.Size)),
                () => Set(new(UpdateStage.Verifying, info, info.Asset.Size, info.Asset.Size)), cancel.Token);
            Set(new(UpdateStage.Ready, info, info.Asset.Size, info.Asset.Size, path));
        }
        catch (OperationCanceledException) { Set(new(UpdateStage.Available, info)); }
        catch (UpdateException e) when (e.Error == UpdateError.ReleaseChanged)
        {
            Set(new(UpdateStage.CheckFailed, Error: e.Error));
        }
        catch (UpdateException e) { Set(new(UpdateStage.Error, info, Error: e.Error)); }
        catch (Exception) { Set(new(UpdateStage.Error, info, Error: UpdateError.Download)); }
        finally { _downloadCts = null; _operation.Release(); }
    }

    public void CancelDownload()
    {
        try { _downloadCts?.Cancel(); }
        catch (ObjectDisposedException) { /* A completed download cannot be cancelled. */ }
    }

    public async Task<bool> RestartToInstallAsync(string installationFolder, int processId, Func<bool>? canRestart = null,
        Func<Task>? beforeVerification = null)
    {
        if (!await _operation.WaitAsync(0)) return false;
        var state = State;
        try
        {
            if (state.Stage != UpdateStage.Ready || state.Info?.Asset == null || state.InstallerPath == null) return false;
            Set(state with { Stage = UpdateStage.Installing });
            // A blocked disk read must not consume the verification timeout.
            if (beforeVerification is not null) await beforeVerification();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            if (!await _downloader.IsVerifiedAsync(state.InstallerPath, state.Info, timeout.Token))
                throw new UpdateException(UpdateError.Integrity);
            if (canRestart?.Invoke() == false) { Set(state); return false; }
            await PrepareRecoveryAsync(state, timeout.Token);
            // Preparing recovery may take time; do not run a changed installer.
            if (!await _downloader.IsVerifiedAsync(state.InstallerPath, state.Info, timeout.Token))
                throw new UpdateException(UpdateError.Integrity);
            if (canRestart?.Invoke() == false) { Set(state); return false; }
            (startInstaller ?? UpdateInstaller.Start)(state.InstallerPath, installationFolder, processId);
            return true;
        }
        catch (UpdateException e) { Set(state with { Stage = UpdateStage.Error, Error = e.Error }); }
        catch (Exception) { Set(state with { Stage = UpdateStage.Ready, Error = UpdateError.Install }); }
        finally { _operation.Release(); }
        return false;
    }

    private async Task PrepareRecoveryAsync(UpdateState state, CancellationToken token)
    {
        var info = state.Info!;
        try
        {
            // Preserve the current, previously verified package before staging the new one.
            bool healthySession = isCurrentStable?.Invoke() != false;
            bool hasCurrent = healthySession && await Task.Run(() => _rollback.CopyVerified("current", "rollback",
                _currentFullVersion, _betaChannel ? UpdateChannel.Beta : UpdateChannel.Stable, architecture), token);
            if (!_betaChannel && healthySession && !hasCurrent)
            {
                // First stable upgrade after this feature: seed the current release from its fixed GitHub tag.
                // Beta builds never seed from the rolling beta tag.
                using var seedTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                seedTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                string? json = await github.GetReleaseByTagAsync(currentVersion, seedTimeout.Token);
                var previous = json is null ? null : UpdateRelease.Parse(json, "0.0.0", architecture);
                if (previous is { Asset: { } asset, Channel: UpdateChannel.Stable }
                    && UpdateVersion.Parse(previous.LatestVersion).CompareTo(UpdateVersion.Parse(currentVersion)) == 0)
                {
                    string path = await _downloader.DownloadAsync(previous, _ => { }, () => { }, seedTimeout.Token);
                    await Task.Run(() => _rollback.Save("rollback", path, previous.LatestVersion, asset,
                        UpdateChannel.Stable, architecture), seedTimeout.Token);
                }
            }
        }
        catch (Exception) { /* An unavailable cache must not prevent a verified update. */ }

        try
        {
            await Task.Run(() => _rollback.Save("candidate", state.InstallerPath!, info.LatestVersion,
                info.Asset!, info.Channel, architecture), token);
        }
        catch (Exception) { /* Recovery remains available through the download page. */ }
    }
}
