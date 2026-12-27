namespace PurgeWin.Services;

internal sealed class UpdateCoordinator(UpdateGitHub github, string folder, string currentVersion, string architecture,
    Action<string, string, int>? startInstaller = null, Func<bool>? isCurrentStable = null)
{
    private readonly SemaphoreSlim _operation = new(1, 1);
    private readonly UpdateDownloader _downloader = new(github, folder);
    private readonly UpdateRollbackCache _rollback = new(folder);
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
            var json = await github.GetLatestReleaseAsync(timeout.Token);
            if (json == null) { Set(new(UpdateStage.NoRelease)); return; }
            var info = UpdateRelease.Parse(json, currentVersion, architecture);
            if (info == null) { Set(new(UpdateStage.UpToDate)); return; }
            if (info.Asset == null) { Set(new(UpdateStage.CheckFailed, Error: UpdateError.NoInstaller)); return; }
            string path = _downloader.GetPath(info.Asset);
            Set(await _downloader.IsVerifiedAsync(path, info.Asset, timeout.Token)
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
            string path = await _downloader.DownloadAsync(info.Asset,
                bytes => Set(new(UpdateStage.Downloading, info, bytes, info.Asset.Size)),
                () => Set(new(UpdateStage.Verifying, info, info.Asset.Size, info.Asset.Size)), cancel.Token);
            Set(new(UpdateStage.Ready, info, info.Asset.Size, info.Asset.Size, path));
        }
        catch (OperationCanceledException) { Set(new(UpdateStage.Available, info)); }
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
            if (!await _downloader.IsVerifiedAsync(state.InstallerPath, state.Info.Asset, timeout.Token))
                throw new UpdateException(UpdateError.Integrity);
            if (canRestart?.Invoke() == false) { Set(state); return false; }
            await PrepareRecoveryAsync(state, timeout.Token);
            // Preparing recovery may take time; do not run a changed installer.
            if (!await _downloader.IsVerifiedAsync(state.InstallerPath, state.Info.Asset, timeout.Token))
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
        try
        {
            // Preserve the current, previously verified package before staging the new one.
            bool stable = isCurrentStable?.Invoke() != false;
            bool hasCurrent = stable && await Task.Run(() => _rollback.CopyVerified("current", "rollback", currentVersion), token);
            if (stable && !hasCurrent)
            {
                // First upgrade after this feature: seed the current release from its fixed GitHub tag.
                using var seedTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                seedTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                string? json = await github.GetReleaseByTagAsync(currentVersion, seedTimeout.Token);
                var previous = json is null ? null : UpdateRelease.Parse(json, "0.0.0", architecture);
                if (previous?.Asset is { } asset && UpdateRelease.CompareVersions(previous.LatestVersion, currentVersion) == 0)
                {
                    string path = await _downloader.DownloadAsync(asset, _ => { }, () => { }, seedTimeout.Token);
                    await Task.Run(() => _rollback.Save("rollback", path, previous.LatestVersion, asset), seedTimeout.Token);
                }
            }
        }
        catch (Exception) { /* An unavailable cache must not prevent a verified update. */ }

        try
        {
            await Task.Run(() => _rollback.Save("candidate", state.InstallerPath!, state.Info!.LatestVersion, state.Info.Asset!), token);
        }
        catch (Exception) { /* Recovery remains available through the download page. */ }
    }
}
