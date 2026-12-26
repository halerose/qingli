using System.Runtime.InteropServices;
using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

internal sealed record MaintenanceTaskOutcome(
    long FreedBytes,
    bool Success,
    string ResultFr,
    string ResultEn,
    string ResultZh,
    IReadOnlyList<CarefulRecycleError> Failures);

/// <summary>
/// Executes safe, reversible Windows maintenance tasks (DNS flush, Explorer
/// thumbnail cache refresh, Microsoft Store cache, stale app updaters). Every
/// file or folder removal goes through the fail-closed CarefulRecycleAdapter;
/// a disabled or full Recycle Bin refuses the item and reports an honest error.
/// </summary>
public static partial class MaintenanceRunner
{
    public const string FlushDnsId = "flush-dns";
    public const string ThumbnailsId = "refresh-thumbnails";
    public const string StoreCacheId = "store-cache";
    public const string StaleUpdatersId = "stale-updaters";

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern bool DnsFlushResolverCache();

    internal static async Task<MaintenanceTaskOutcome> RunTaskCoreAsync(string taskId) =>
        await Task.Run(() => taskId switch
        {
            FlushDnsId => RunFlushDns(),
            ThumbnailsId => RunThumbnailRefresh(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Explorer")),
            StoreCacheId => RunStoreCacheClean(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Packages", "Microsoft.WindowsStore_8wekyb3d8bbwe", "LocalCache")),
            StaleUpdatersId => RunStaleUpdatersClean(
                Path.Combine(AppData.Folder, "Updates"), UpdateService.CurrentVersion,
                PathExpander.Expand("%LOCALAPPDATA%\\*-updater\\pending")),
            _ => new MaintenanceTaskOutcome(0, false, "Tâche inconnue", "Unknown task", "未知任务", []),
        });

    private static MaintenanceTaskOutcome RunFlushDns()
    {
        try
        {
            bool ok = DnsFlushResolverCache();
            return ok
                ? new(0, true, "✓ Cache DNS vidé avec succès", "✓ DNS cache flushed successfully", "✓ DNS 缓存已清空", [])
                : new(0, false, "Service Client DNS indisponible", "DNS Client service unavailable", "DNS 客户端服务不可用", []);
        }
        catch
        {
            return new(0, false, "Impossible de vider le cache DNS", "Could not flush DNS cache", "无法清空 DNS 缓存", []);
        }
    }

    internal static MaintenanceTaskOutcome RunThumbnailRefresh(string explorerDir)
    {
        if (!Directory.Exists(explorerDir))
            return new(0, true, "✓ Aucun cache de miniatures superflu", "✓ No stale thumbnail cache found",
                "✓ 未找到过期的缩略图缓存", []);

        long freed = 0;
        int moved = 0;
        var failures = new List<CarefulRecycleError>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(explorerDir, "thumbcache_*.db"))
            {
                try
                {
                    var len = new FileInfo(file).Length;
                    if (len == 0) continue;
                    using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                    var result = RecycleContentsEntry(file, explorerDir);
                    if (result.Success)
                    {
                        freed += len;
                        moved++;
                    }
                    else
                    {
                        failures.Add(result.Error);
                    }
                }
                catch { /* active thumbcache locked by Explorer is safely kept */ }
            }
        }
        catch { }

        if (failures.Count > 0)
            return Failure(freed, moved, failures.Count, failures, "fichier(s)", "file(s)", "项文件");
        return moved > 0
            ? new(freed, true,
                $"✓ {moved} fichier(s) nettoyé(s) ({ByteFormatter.Format(freed)})",
                $"✓ {moved} file(s) cleaned ({ByteFormatter.Format(freed)})",
                $"✓ 已清理 {moved} 个文件（{ByteFormatter.Format(freed)}）", [])
            : new(0, true, "✓ Miniatures actives déjà propres (fichiers ouverts conservés)",
                "✓ Active thumbnails already clean (in-use files kept)",
                "✓ 正在使用的缩略图已是最新（已保留占用中的文件）", []);
    }

    internal static MaintenanceTaskOutcome RunStoreCacheClean(string storeCache)
    {
        if (!Directory.Exists(storeCache))
            return new(0, true, "✓ Cache Microsoft Store déjà vide", "✓ Microsoft Store cache already empty",
                "✓ Microsoft Store 缓存已为空", []);

        long freed = 0;
        int moved = 0;
        var failures = new List<CarefulRecycleError>();
        try
        {
            foreach (var entry in new DirectoryInfo(storeCache).EnumerateFileSystemInfos())
            {
                try
                {
                    if (PathExpander.IsReparseLink(entry)) continue;
                    var size = FolderSizing.MeasureEntry(entry);
                    var result = RecycleContentsEntry(entry.FullName, storeCache);
                    if (result.Success)
                    {
                        freed += size;
                        moved++;
                    }
                    else
                    {
                        failures.Add(result.Error);
                    }
                }
                catch { }
            }
        }
        catch { }

        if (failures.Count > 0)
            return Failure(freed, moved, failures.Count, failures, "élément(s)", "item(s)", "项缓存");
        if (moved > 0)
            return freed > 0
                ? new(freed, true, $"✓ Cache nettoyé ({ByteFormatter.Format(freed)})",
                    $"✓ Cache cleaned ({ByteFormatter.Format(freed)})", $"✓ 已清理缓存（{ByteFormatter.Format(freed)}）", [])
                : new(0, true, "✓ Cache nettoyé", "✓ Cache cleaned", "✓ 已清理缓存", []);
        return new(0, true, "✓ Cache Microsoft Store déjà propre", "✓ Microsoft Store cache already clean",
            "✓ Microsoft Store 缓存已干净", []);
    }

    internal static MaintenanceTaskOutcome RunStaleUpdatersClean(
        string updatesFolder, string currentVersion, IEnumerable<string>? pendingFolders = null)
    {
        var stale = UpdateService.RecycleStaleInstallers(updatesFolder, currentVersion);
        long freed = stale.FreedBytes;
        int moved = stale.RecycledCount;
        var failures = new List<CarefulRecycleError>(stale.Failures);

        foreach (var rawDir in pendingFolders ?? [])
        {
            try
            {
                var dir = PathScope.Normalize(rawDir);
                if (dir is null || !Directory.Exists(dir) || DeletionSafetyPolicy.IsProtected(dir)) continue;
                var size = FolderSizing.Measure(dir).Bytes;
                if (size <= 0) continue;
                var parent = Path.GetDirectoryName(dir)?.TrimEnd('\\') ?? dir;
                var result = RecycleFolderEntry(dir, parent);
                if (result.Success)
                {
                    freed += size;
                    moved++;
                }
                else
                {
                    failures.Add(result.Error);
                }
            }
            catch { }
        }

        if (failures.Count > 0)
            return Failure(freed, moved, failures.Count, failures, "élément(s)", "item(s)", "项安装包");
        return moved > 0
            ? new(freed, true,
                $"✓ {ByteFormatter.Format(freed)} d'installeurs obsolètes purgés",
                $"✓ {ByteFormatter.Format(freed)} of stale installers purged",
                $"✓ 已回收 {ByteFormatter.Format(freed)} 的过期安装程序", [])
            : new(0, true, "✓ Aucun installeur obsolète en attente",
                "✓ No stale update installers found", "✓ 未发现待处理的过期安装程序", []);
    }

    private static MaintenanceTaskOutcome Failure(
        long freed, int moved, int rejected, IReadOnlyList<CarefulRecycleError> failures,
        string frKind, string enKind, string zhKind)
    {
        string frReason = string.Join(", ", failures.Distinct().Select(RecycleErrorText.DescribeFr));
        string enReason = string.Join(", ", failures.Distinct().Select(RecycleErrorText.DescribeEn));
        string zhReason = string.Join(", ", failures.Distinct().Select(RecycleErrorText.DescribeZh));
        string size = ByteFormatter.Format(freed);
        string fr = moved > 0
            ? $"{size} recyclé(s) ; {rejected} {frKind} conservé(s) : {frReason}"
            : $"{rejected} {frKind} conservé(s) : {frReason}";
        string en = moved > 0
            ? $"{size} recycled; {rejected} {enKind} kept: {enReason}"
            : $"{rejected} {enKind} kept: {enReason}";
        string zh = moved > 0
            ? $"已回收 {size}；保留了 {rejected} {zhKind}：{zhReason}"
            : $"保留了 {rejected} {zhKind}：{zhReason}";
        return new(freed, false, fr, en, zh, failures);
    }

    private static CarefulRecycleResult RecycleContentsEntry(string path, string parentRoot)
    {
        var entry = new CatalogEntry
        {
            Key = "maintenance-contents",
            Tag = "safe",
            Mode = "contents",
            MinAgeHours = 0,
            Paths = [parentRoot],
        };
        return CarefulRecycleAdapter.Recycle(path, entry, new PathScope([parentRoot]));
    }

    private static CarefulRecycleResult RecycleFolderEntry(string path, string scopeRoot)
    {
        var entry = new CatalogEntry
        {
            Key = "maintenance-folder",
            Tag = "safe",
            Mode = "folder",
            MinAgeHours = 0,
            Paths = [path],
        };
        return CarefulRecycleAdapter.Recycle(path, entry, new PathScope([scopeRoot]));
    }
}
