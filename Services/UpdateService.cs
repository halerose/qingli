using System.Reflection;
using System.Runtime.InteropServices;
using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

internal sealed record StaleInstallerRecycleResult(
    long FreedBytes, int RecycledCount, IReadOnlyList<CarefulRecycleError> Failures);

public static class UpdateService
{
    public static string CurrentVersion { get; } =
        GetCurrentVersion();
    public static string CurrentInformationalVersion { get; } =
        GetCurrentInformationalVersion();
    public static bool IsBetaBuild { get; } =
        ReleaseChannel.IsBetaChannel(CurrentInformationalVersion, CurrentVersion);
    public static string CurrentFullVersion { get; } =
        IsBetaBuild ? CurrentInformationalVersion : CurrentVersion;
    public static string CurrentArchitecture { get; } =
        RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    private static readonly UpdateGitHub GitHub = new(CreateHttpClient());
    internal static UpdateCoordinator Shared { get; } = CreateCoordinator();

    public static int CompareVersions(string left, string right) => UpdateRelease.CompareVersions(left, right);

    private static string GetCurrentVersion()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        return version?.ToString(version.Revision > 0 ? 4 : 3) ?? "0.0.0";
    }

    private static string GetCurrentInformationalVersion()
    {
        var informational = typeof(UpdateService).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return string.IsNullOrWhiteSpace(informational) ? CurrentVersion : informational;
    }

    private static UpdateCoordinator CreateCoordinator()
    {
#if PURGE_UPDATE_PREVIEW
        return UpdatePreview.Create();
#else
        var folder = Path.Combine(AppData.Folder, "Updates");
        PurgeStaleInstallers(folder, CurrentFullVersion);
        return new(GitHub, folder, CurrentVersion, CurrentArchitecture
#if !PURGE_CONSOLE_TEST
            , isCurrentStable: () => Program.StartupStable
#endif
            , informationalVersion: CurrentInformationalVersion);
#endif
    }

    internal static IReadOnlyList<string> FindStaleInstallerFiles(string updatesFolder, string currentVersion)
    {
        var files = new List<string>();
        try
        {
            currentVersion = ResolveCleanupVersion(currentVersion);
            if (!UpdateFilePolicy.TryValidateUpdatesFolder(updatesFolder, out var root, out _)) return files;
            if (!Directory.Exists(root)) return files;
            foreach (var file in Directory.EnumerateFiles(root))
            {
                if (!UpdateFilePolicy.IsDirectChild(file, root)) continue;
                if (UpdateFilePolicy.IsReparsePointEntry(file)) continue;
                var name = Path.GetFileName(file);
                if (ActiveUpdateDownload.IsLeaseFile(name)) continue;
                bool stalePartial = UpdateFilePolicy.IsPartialUpdateFile(name);
                bool staleBetaSetup = UpdateFilePolicy.IsBetaSetupInstaller(name, out _);
                bool installedSetup = staleBetaSetup
                    || (UpdateFilePolicy.TryGetSetupInstallerVersion(name, out var setupVersion)
                        && IsStaleSetupVersion(setupVersion, currentVersion));
                if (!stalePartial && !installedSetup) continue;
                if (ActiveUpdateDownload.IsActive(file)) continue;
                files.Add(file);
            }
        }
        catch { }
        return files;
    }

    private static string ResolveCleanupVersion(string currentVersion) =>
        IsBetaBuild && string.Equals(currentVersion, CurrentVersion, StringComparison.OrdinalIgnoreCase)
            ? CurrentFullVersion : currentVersion;

    /// <summary>
    /// Recycles stale already-applied installers and orphaned update temp
    /// fragments through the fail-closed adapter. Nothing is permanently
    /// deleted here; a disabled or full Recycle Bin keeps the files and reports
    /// the failure to the caller.
    /// </summary>
    internal static StaleInstallerRecycleResult RecycleStaleInstallers(string updatesFolder, string currentVersion)
    {
        var failures = new List<CarefulRecycleError>();
        long freed = 0;
        int recycled = 0;
        try
        {
            if (!UpdateFilePolicy.TryValidateUpdatesFolder(updatesFolder, out var root, out var reparsePoint))
            {
                if (reparsePoint) failures.Add(CarefulRecycleError.ReparsePoint);
                return new(0, 0, failures);
            }
            if (!Directory.Exists(root)) return new(0, 0, failures);
            var entry = new CatalogEntry
            {
                Key = "update-installers",
                Tag = "safe",
                Mode = "contents",
                MinAgeHours = 0,
                Paths = [root],
            };
            var scope = new PathScope([root]);
            foreach (var file in FindStaleInstallerFiles(root, currentVersion))
            {
                if (!UpdateFilePolicy.IsDirectChild(file, root) || UpdateFilePolicy.IsReparsePointEntry(file)) continue;
                if (ActiveUpdateDownload.IsLeaseFile(Path.GetFileName(file))) continue;
                if (ActiveUpdateDownload.IsActive(file)) continue;
                long length = 0;
                try { length = new FileInfo(file).Length; }
                catch { }
                var result = CarefulRecycleAdapter.Recycle(file, entry, scope);
                if (result.Success)
                {
                    freed += length;
                    recycled++;
                }
                else
                {
                    failures.Add(result.Error);
                }
            }
        }
        catch { }
        return new(freed, recycled, failures);
    }

    private static bool IsStaleSetupVersion(string setupVersion, string currentVersion)
    {
        try { return UpdateVersion.Parse(setupVersion).CompareTo(UpdateVersion.Parse(currentVersion)) <= 0; }
        catch { return false; }
    }

    public static long PurgeStaleInstallers(string updatesFolder, string currentVersion) =>
        RecycleStaleInstallers(updatesFolder, currentVersion).FreedBytes;

    internal static HttpClient CreateHttpClient()
    {
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"PurgeWin/{CurrentVersion}");
        return http;
    }
}
