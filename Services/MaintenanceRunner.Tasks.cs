using PurgeWin.Models;

namespace PurgeWin.Services;

public static partial class MaintenanceRunner
{
    public static List<MaintenanceTaskItem> CreateDefaultTasks() =>
    [
        new()
        {
            Id = FlushDnsId,
            Glyph = "\uE774",
            TitleFr = "Vider le cache DNS Windows",
            TitleEn = "Flush Windows DNS Cache",
            DescriptionFr = "Efface les résolutions de domaines obsolètes (cache DNS Windows) pour corriger les lenteurs ou erreurs réseau.",
            DescriptionEn = "Clears stale DNS resolver entries (Windows DNS cache) to fix slow connections or domain lookup issues.",
        },
        new()
        {
            Id = ThumbnailsId,
            Glyph = "\uEB9F",
            TitleFr = "Régénérer le cache de miniatures de l'Explorateur",
            TitleEn = "Refresh Explorer Thumbnail Cache",
            DescriptionFr = "Envoie à la Corbeille les bases thumbcache non verrouillées pour corriger les icônes ou aperçus corrompus.",
            DescriptionEn = "Moves unlocked thumbcache databases to the Recycle Bin so Windows rebuilds crisp file previews.",
        },
        new()
        {
            Id = StoreCacheId,
            Glyph = "\uE719",
            TitleFr = "Nettoyer le cache local du Microsoft Store",
            TitleEn = "Clean Microsoft Store Local Cache",
            DescriptionFr = "Libère les fichiers temporaires du Microsoft Store (LocalCache) sans toucher à vos applications installées.",
            DescriptionEn = "Clears temporary Microsoft Store LocalCache files without affecting installed apps.",
        },
        new()
        {
            Id = StaleUpdatersId,
            Glyph = "\uE896",
            TitleFr = "Purger les installeurs de mises à jour obsolètes",
            TitleEn = "Purge Stale App Update Packages",
            DescriptionFr = "Met à la Corbeille les paquets d'installation déjà appliqués (mises à jour Purge et caches *-updater).",
            DescriptionEn = "Moves already-applied update installers (Purge updates and pending *-updater packages) to the Recycle Bin.",
        },
    ];

    public static async Task<(long FreedBytes, bool Success)> RunTaskAsync(MaintenanceTaskItem task)
    {
        var taskId = task.Id;
        task.IsRunning = true;
        try
        {
            var outcome = await RunTaskCoreAsync(taskId);
            task.LastSucceeded = outcome.Success;
            task.LastResultFr = outcome.ResultFr;
            task.LastResultEn = outcome.ResultEn;
            task.LastResultZh = outcome.ResultZh;
            return (outcome.FreedBytes, outcome.Success);
        }
        finally
        {
            task.IsRunning = false;
        }
    }
}
