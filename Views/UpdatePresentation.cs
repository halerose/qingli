using PurgeWin.Services;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

internal sealed record UpdatePresentation(string Title, string Detail, string Action)
{
    public static UpdatePresentation From(UpdateState state)
    {
        string version = state.Info?.LatestVersion ?? "";
        bool switchToStable = state.Info?.Channel == UpdateChannel.Stable && UpdateService.IsBetaBuild;
        string switchToStableAction = Loc.T("Passer à la version stable", "Switch to stable");
        if (state.Error == UpdateError.Install)
            return new(Loc.T("Installation non démarrée", "Installation did not start"),
                Loc.T("Réessayez lorsque vous êtes prêt. Purge reste ouvert.", "Try again when you are ready. Purge stays open."),
                switchToStable ? switchToStableAction : Loc.T("Redémarrer pour mettre à jour", "Restart to update"));
        return state.Stage switch
        {
            UpdateStage.Checking => new(Loc.T("Recherche de mises à jour", "Checking for updates"),
                Loc.T("Vérification de la dernière version…", "Checking the latest version…"),
                Loc.T("Vérification…", "Checking…")),
            UpdateStage.UpToDate => new(Loc.T("Purge est à jour", "Purge is up to date"),
                Loc.Format($"Vous utilisez la version {UpdateService.CurrentVersion}.", $"You are using version {UpdateService.CurrentVersion}."), ""),
            UpdateStage.NoRelease => new(Loc.T("Mises à jour du logiciel", "Software updates"),
                Loc.T("Aucune version stable n’a encore été publiée.", "No stable release has been published yet.", "目前还没有正式发布。"), ""),
            UpdateStage.Available => new(Loc.Format($"Mise à jour {version} disponible", $"Update {version} available"),
                Loc.T("Téléchargez la mise à jour ici. Vous choisirez quand redémarrer.", "Download the update here. Choose when to restart."),
                switchToStable ? switchToStableAction : Loc.T("Télécharger", "Download")),
            UpdateStage.Downloading => new(Loc.Format($"Téléchargement de Purge {version}", $"Downloading Purge {version}"),
                $"{state.Percent:0} % · {ByteFormatter.Format(state.DownloadedBytes)} / {ByteFormatter.Format(state.TotalBytes)}",
                Loc.T("Téléchargement…", "Downloading…")),
            UpdateStage.Verifying => new(Loc.T("Vérification du téléchargement", "Verifying download"),
                Loc.T("Vérification de l'intégrité du fichier…", "Checking the file's integrity…"),
                Loc.T("Vérification…", "Verifying…")),
            UpdateStage.Ready => new(Loc.Format($"Purge {version} est prêt à être installé", $"Purge {version} is ready to install"),
                PurgeStore.Shared.IsCleaning
                    ? Loc.T("Attendez la fin du nettoyage pour redémarrer.", "Wait for cleaning to finish before restarting.")
                    : Loc.T("Le téléchargement est vérifié. Vos réglages seront conservés.", "The download is verified. Your settings will be kept."),
                switchToStable ? switchToStableAction : Loc.T("Redémarrer pour mettre à jour", "Restart to update")),
            UpdateStage.Installing => new(Loc.T("Redémarrage pour la mise à jour", "Restarting to update"),
                Loc.T("Purge va se fermer puis se rouvrir après l'installation.", "Purge will close and reopen after installation."),
                Loc.T("Redémarrage…", "Restarting…")),
            UpdateStage.CheckFailed => new(Loc.T("Impossible de vérifier les mises à jour", "Could not check for updates", "无法检查更新"),
                CheckErrorText(state.Error), Loc.T("Vérifier les mises à jour", "Check for updates", "检查更新")),
            UpdateStage.Error => new(Loc.T("Mise à jour interrompue", "Update interrupted"),
                ErrorText(state.Error), Loc.T("Réessayer", "Retry")),
            _ => new(Loc.T("Mises à jour du logiciel", "Software updates"),
                Loc.T("Recherchez une nouvelle version de Purge.", "Check for a new version of Purge."), "")
        };
    }

    public static bool CanAct(UpdateState state) => !state.IsBusy
        && !(state.Stage == UpdateStage.Ready && PurgeStore.Shared.IsCleaning);

    public static async Task ActAsync()
    {
        var updater = UpdateService.Shared;
        var state = updater.State;
        if (!CanAct(state)) return;
        if (state.Stage == UpdateStage.Ready)
        {
            await RestartAsync(updater);
        }
        else if (state.Stage == UpdateStage.CheckFailed) await updater.CheckAsync();
        else if (state.Info?.Asset != null) await updater.DownloadAsync();
        else await updater.CheckAsync();
    }

    internal static async Task RestartAsync(UpdateCoordinator updater)
    {
        var store = PurgeStore.Shared;
        using var suspension = store.SuspendDuplicateCheck();
        if (await updater.RestartToInstallAsync(AppContext.BaseDirectory, Environment.ProcessId,
            () => !store.IsCleaning && !AppExitCoordinator.IsShuttingDown,
            store.CancelAndWaitDuplicateCheckAsync))
            await AppExitCoordinator.ExitAsync();
    }

    internal static string ErrorText(UpdateError? error) => error switch
    {
        UpdateError.Integrity => Loc.T("Le fichier n'a pas pu être vérifié. Téléchargez-le à nouveau.", "The file could not be verified. Download it again."),
        UpdateError.NoInstaller => Loc.T("Cette version n'a pas encore d'installateur compatible. Réessayez plus tard.", "This version has no compatible installer yet. Try again later."),
        UpdateError.Download => Loc.T("Téléchargement impossible. Vérifiez la connexion et l'espace disque, puis réessayez.", "Download failed. Check your connection and free disk space, then retry."),
        UpdateError.ReleaseChanged => Loc.T("La version de test a changé. Vérifiez à nouveau les mises à jour.",
            "The update release changed. Check for updates again.",
            "更新版本已变化，请重新检查。"),
        _ => Loc.T("Vérification impossible. Vérifiez votre connexion puis réessayez.", "Could not check for updates. Check your connection and try again.")
    };

    internal static string CheckErrorText(UpdateError? error) => error switch
    {
        UpdateError.NoInstaller => Loc.T("Cette version n'a pas encore d'installateur compatible. Réessayez plus tard.",
            "This version has no compatible installer yet. Try again later.",
            "此版本还没有兼容的安装程序，请稍后再试。"),
        UpdateError.ReleaseChanged => Loc.T("La version de test a changé. Vérifiez à nouveau les mises à jour.",
            "The update release changed. Check for updates again.",
            "更新版本已变化，请重新检查。"),
        UpdateError.Release or UpdateError.Integrity => Loc.T("Les informations de la dernière version sont inutilisables. Réessayez plus tard.",
            "The latest release information could not be read. Try again later.",
            "无法读取最新版本信息，请稍后重试。"),
        _ => Loc.T("Impossible de joindre GitHub pour le moment. Vérifiez votre connexion puis réessayez.",
            "GitHub could not be reached right now. Check your connection and try again.",
            "暂时无法连接 GitHub，请检查网络连接后重试。")
    };
}
