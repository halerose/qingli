using PurgeWin.Services;

namespace PurgeWin.Utilities;

public static class ReleaseChannel
{
    public static bool IsBetaChannel(string? informationalVersion, string? currentVersion)
    {
        if (!UpdateVersion.TryParse(informationalVersion, out var build) || !build.IsBetaChannelBuild) return false;
        if (!UpdateVersion.TryParse(currentVersion, out var current)) return false;
        return build.CoreEquals(current);
    }

    public static bool IsPrereleaseVersion(string? informationalVersion)
    {
        if (string.IsNullOrEmpty(informationalVersion)) return false;

        int metadataStart = informationalVersion.IndexOf('+');
        if (metadataStart >= 0 && !ValidIdentifiers(informationalVersion[(metadataStart + 1)..], false)) return false;

        string version = metadataStart < 0 ? informationalVersion : informationalVersion[..metadataStart];
        int prereleaseStart = version.IndexOf('-');
        if (prereleaseStart <= 0) return false;

        string core = version[..prereleaseStart];
        if (core.Any(c => !char.IsAsciiDigit(c) && c != '.')
            || !Version.TryParse(core, out var parsed)
            || parsed.Build < 0) return false;

        return ValidIdentifiers(version[(prereleaseStart + 1)..], true);
    }

    private static bool ValidIdentifiers(string value, bool prerelease)
    {
        foreach (string identifier in value.Split('.'))
        {
            if (identifier.Length == 0 || identifier.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')) return false;
            if (prerelease && identifier.Length > 1 && identifier[0] == '0' && identifier.All(char.IsAsciiDigit)) return false;
        }
        return true;
    }
}
