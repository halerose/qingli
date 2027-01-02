using Microsoft.Win32;
using System.Xml.Linq;

namespace PurgeWin.Services;

internal static class PackagedStartupTasks
{
    internal const string StateValue = "State";
    private const string UserEnabledOnceValue = "UserEnabledStartupOnce";
    private static readonly Dictionary<string, string> KnownProductNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["curseforge"] = "CurseForge",
    };
    internal sealed record Declaration(string TaskId, string? DisplayName, string? ApplicationId,
        string? ApplicationDisplayName, bool IsFullTrust);

    internal static string? FriendlyDisplayName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string trimmed = value.Trim();
        if (!LooksLikePackageIdentifier(trimmed)) return trimmed;
        var segments = trimmed.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2) return trimmed;
        string last = segments[^1];
        if (KnownProductNames.TryGetValue(last, out var known)) return known;
        string cleaned = last.Replace('_', ' ').Replace('-', ' ').Trim();
        if (cleaned.Length == 0) return trimmed;
        if (cleaned.Any(char.IsUpper) && cleaned.Any(char.IsLower)) return cleaned;
        return char.ToUpperInvariant(cleaned[0]) + cleaned[1..];
    }

    private static bool LooksLikePackageIdentifier(string value) =>
        value.Contains('.')
        && !value.Contains(' ')
        && value.All(character => char.IsLetterOrDigit(character) || character is '.' or '-' or '_');

    internal static IEnumerable<Declaration> ReadManifest(XDocument manifest)
    {
        if (manifest.Root is not { } package) yield break;
        XNamespace ns = package.Name.Namespace;
        if (package.Element(ns + "Applications") is not { } applications) yield break;

        foreach (var application in applications.Elements(ns + "Application"))
        {
            if (application.Element(ns + "Extensions") is not { } extensions) continue;
            var visual = application.Elements().FirstOrDefault(e => e.Name.LocalName == "VisualElements");
            var appId = (string?)application.Attribute("Id");
            var appName = (string?)visual?.Attribute("DisplayName");

            foreach (var extension in extensions.Elements())
            {
                if (extension.Name.LocalName != "Extension" ||
                    (string?)extension.Attribute("Category") != "windows.startupTask") continue;

                bool isFullTrust = IsFullTrustExtension(extension, application);
                foreach (var task in extension.Elements(extension.Name.Namespace + "StartupTask"))
                {
                    var taskId = (string?)task.Attribute("TaskId");
                    if (string.IsNullOrWhiteSpace(taskId) || taskId.Contains('\\')) continue;
                    yield return new(taskId, (string?)task.Attribute("DisplayName"), appId, appName, isFullTrust);
                }
            }
        }
    }

    internal static bool IsExcluded(string packageFamily, string taskId) =>
        packageFamily.Equals("AppUp.IntelArcSoftware_8j3eq9eme6ctt", StringComparison.OrdinalIgnoreCase) &&
        taskId.Equals("IntelGraphicsSoftwareStartup", StringComparison.OrdinalIgnoreCase);

    private static bool IsFullTrustExtension(XElement extension, XElement application)
    {
        if (extension.Name.NamespaceName == "http://schemas.microsoft.com/appx/manifest/desktop/windows10")
            return true;
        var entryPoint = (string?)extension.Attribute("EntryPoint") ?? (string?)application.Attribute("EntryPoint");
        if (entryPoint is not null) return entryPoint == "Windows.FullTrustApplication";
        var runtime = extension.Attributes().FirstOrDefault(a => a.Name.LocalName == "RuntimeBehavior")
            ?? application.Attributes().FirstOrDefault(a => a.Name.LocalName == "RuntimeBehavior");
        return runtime?.Value is "packagedClassicApp" or "win32App";
    }

    internal static bool CanToggle(object? state, bool isFullTrust, bool blockedByPolicy) =>
        isFullTrust && !blockedByPolicy && state is 0 or 1 or 2;

    internal static bool TrySetUserState(RegistryKey key, bool enabled)
    {
        var originalState = key.GetValue(StateValue);
        if (originalState is not (0 or 1 or 2)) return false;
        if (ReadEnabledState(originalState) == enabled) return true;

        int targetState = enabled ? 2 : 1;
        if (!enabled)
        {
            key.SetValue(StateValue, targetState, RegistryValueKind.DWord);
            return Equals(key.GetValue(StateValue), targetState);
        }

        var originalMarker = key.GetValue(UserEnabledOnceValue);
        if (originalMarker is not (null or 0 or 1)) return false;
        if (originalMarker is not 1) key.SetValue(UserEnabledOnceValue, 1, RegistryValueKind.DWord);

        try
        {
            if (!Equals(key.GetValue(StateValue), originalState)) return false;
            key.SetValue(StateValue, targetState, RegistryValueKind.DWord);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Restore the marker if the state write failed before changing the task.
            if (originalMarker is not 1 && Equals(key.GetValue(StateValue), originalState)
                && key.GetValue(UserEnabledOnceValue) is 1)
            {
                if (originalMarker is int previous)
                    key.SetValue(UserEnabledOnceValue, previous, RegistryValueKind.DWord);
                else
                    key.DeleteValue(UserEnabledOnceValue, throwOnMissingValue: false);
            }
            throw;
        }

        return Equals(key.GetValue(StateValue), targetState) && key.GetValue(UserEnabledOnceValue) is 1;
    }

    // The observed HKCU DWORD values follow Windows.ApplicationModel.StartupTaskState.
    internal static bool? ReadEnabledState(object? value) => value switch
    {
        0 or 1 or 3 => false,
        2 or 4 => true,
        _ => null,
    };
}
