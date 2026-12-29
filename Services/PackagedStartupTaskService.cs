using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using PurgeWin.Models;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace PurgeWin.Services;

internal static class PackagedStartupTaskService
{
    // Task Manager and Windows Settings use this per-user task state format.
    private const string StateRoot = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
    private const string PolicyRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";

    internal static async Task ScanAsync(List<StartupAppItem> items, PathScope scope, VolumeReadSet reads, CancellationToken token)
    {
        List<Package> packages;
        try
        {
            token.ThrowIfCancellationRequested();
            packages = new PackageManager()
                .FindPackagesForUserWithPackageTypes("", PackageTypes.Main | PackageTypes.Optional)
                .ToList();
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Could not enumerate startup task packages: {ex.Message}");
            return;
        }

        using var registry = OpenReadOnly(Registry.CurrentUser, StateRoot);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool blockedByPolicy = IsFullTrustStartupBlocked();
        foreach (var package in packages)
        {
            token.ThrowIfCancellationRequested();
            await ReadPackageAsync(items, package, registry, seen, blockedByPolicy, scope, reads, token);
        }
    }

    private static async Task ReadPackageAsync(List<StartupAppItem> items, Package package, RegistryKey? registry,
        HashSet<string> seen, bool blockedByPolicy, PathScope scope, VolumeReadSet reads, CancellationToken token)
    {
        try
        {
            var identity = package.Id;
            using var guard = new LeasedReadPaths(scope, reads);
            var path = Path.Combine(package.InstalledLocation.Path, "AppxManifest.xml");
            if (!guard.TryOpenLeaf(path, false, out _, out var handle)) return;
            using var stream = new FileStream(handle, FileAccess.Read);
            var manifest = XDocument.Load(stream);
            var properties = manifest.Root?.Element(manifest.Root.Name.Namespace + "Properties");
            var packageName = (string?)properties?.Element(properties.Name.Namespace + "DisplayName");
            var publisherName = (string?)properties?.Element(properties.Name.Namespace + "PublisherDisplayName");

            foreach (var task in PackagedStartupTasks.ReadManifest(manifest))
            {
                token.ThrowIfCancellationRequested();
                if (PackagedStartupTasks.IsExcluded(identity.FamilyName, task.TaskId)) continue;
                var id = $"{StartupSourceKind.PackagedTask}:{identity.FamilyName}:{task.TaskId}";
                if (!seen.Add(id)) continue;

                using var stateKey = OpenReadOnly(registry, $@"{identity.FamilyName}\{task.TaskId}");
                var state = ReadStartupState(stateKey);
                var enabled = PackagedStartupTasks.ReadEnabledState(state);
                items.Add(new StartupAppItem
                {
                    Id = id,
                    ValueName = task.TaskId,
                    DisplayName = ResolveName(task.DisplayName, identity)
                        ?? ResolveName(task.ApplicationDisplayName, identity)
                        ?? ResolveName(packageName, identity)
                        ?? identity.Name,
                    Publisher = ResolveName(publisherName, identity) ?? "",
                    Command = "",
                    PackagedIcon = await AppIconService.ReadPackagedIconAsync(package, task.ApplicationId, token),
                    PackageFamilyName = identity.FamilyName,
                    SourceKind = StartupSourceKind.PackagedTask,
                    CanToggle = PackagedStartupTasks.CanToggle(state, task.IsFullTrust, blockedByPolicy),
                    HasKnownState = enabled.HasValue,
                    IsEnabled = enabled == true,
                });
            }
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or SecurityException or XmlException)
        {
            Debug.WriteLine($"Could not read a startup task package: {ex.Message}");
        }
    }

    internal static bool SetEnabled(StartupAppItem item, bool enabled)
    {
        if (!item.IsPackagedTask || !item.CanToggle || item.PackageFamilyName is not { Length: > 0 } family
            || string.IsNullOrWhiteSpace(item.ValueName) || family.Contains('\\') || item.ValueName.Contains('\\')
            || PackagedStartupTasks.IsExcluded(family, item.ValueName) || IsFullTrustStartupBlocked())
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"{StateRoot}\{family}\{item.ValueName}", writable: true);
            return key is not null && PackagedStartupTasks.TrySetUserState(key, enabled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            Debug.WriteLine($"Could not change the packaged startup task: {ex.Message}");
            return false;
        }
    }

    private static bool IsFullTrustStartupBlocked()
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var policy = machine.OpenSubKey(PolicyRoot);
            return policy?.GetValue("EnableFullTrustStartupTasks") is 0 ||
                policy?.GetValue("SupportFullTrustStartupTasks") is 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            Debug.WriteLine($"Could not read the packaged startup task policy: {ex.Message}");
            return true;
        }
    }

    private static RegistryKey? OpenReadOnly(RegistryKey? root, string path)
    {
        try { return root?.OpenSubKey(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            Debug.WriteLine($"Could not open startup task registry state: {ex.Message}");
            return null;
        }
    }

    private static object? ReadStartupState(RegistryKey? key)
    {
        try { return key?.GetValue(PackagedStartupTasks.StateValue); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            Debug.WriteLine($"Could not read startup task registry state: {ex.Message}");
            return null;
        }
    }

    private static string? ResolveName(string? value, PackageId identity)
    {
        const string prefix = "ms-resource:";
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return value;

        string locator = value[prefix.Length..];
        string uri = locator.StartsWith("//", StringComparison.Ordinal) ? value
            : locator.StartsWith('/') ? $"{prefix}//{identity.Name}{locator}"
            : $"{prefix}//{identity.Name}/resources/{locator}";
        var text = new StringBuilder(1024);
        var source = $"@{{{identity.FullName}?{uri}}}";
        return SHLoadIndirectString(source, text, (uint)text.Capacity, IntPtr.Zero) == 0 && text.Length > 0
            ? text.ToString()
            : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHLoadIndirectString(string source, StringBuilder buffer, uint bufferLength, IntPtr reserved);
}
