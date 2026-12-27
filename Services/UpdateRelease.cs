using System.Text.Json;
using System.Text.RegularExpressions;

namespace PurgeWin.Services;

public static class UpdateRelease
{
    private const string Repository = "halerose/qingli";
    private const string Api = "https://api.github.com/repos/" + Repository + "/releases";
    public const string Endpoint = Api + "/latest";
    public const string BetaEndpoint = Api + "/tags/beta";
    public const string ReleasesPage = "https://github.com/" + Repository + "/releases";
    public const string BetaReleasePage = "https://github.com/" + Repository + "/releases/tag/beta";

    internal const long MaxAssetSize = 512L * 1024 * 1024;
    internal const long MaxChecksumManifestSize = 64L * 1024;

    private static readonly Regex BetaTitlePattern = new(
        @"^Purge (?<version>[0-9]+\.[0-9]+\.[0-9]+-beta\.(?:0|[1-9][0-9]*)(?:\+[0-9a-fA-F]{7,40})?)\z",
        RegexOptions.CultureInvariant);

    internal static string AssetEndpoint(long id) => FormattableString.Invariant($"{Api}/assets/{id}");

    public static Version ParseVersion(string value) => UpdateVersion.Parse(value).Core;

    public static int CompareVersions(string left, string right) =>
        UpdateVersion.Parse(left).CompareTo(UpdateVersion.Parse(right));

    public static UpdateInfo? Parse(string json, string currentVersion, string architecture)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new UpdateException(UpdateError.Release);
        if (ReadFlag(root, "draft") || ReadFlag(root, "prerelease")) return null;
        if (!root.TryGetProperty("tag_name", out var tagProperty)
            || tagProperty.ValueKind != JsonValueKind.String
            || tagProperty.GetString() is not { Length: > 0 } tag) throw new UpdateException(UpdateError.Release);
        var version = UpdateVersion.Parse(tag);
        if (version.IsBeta) return null;
        if (version.CompareTo(UpdateVersion.Parse(currentVersion)) <= 0) return null;
        string displayVersion = version.CoreText;
        string releaseBody = ReadString(root, "body");
        string releaseName = ReadString(root, "name");
        string expected = UpdateFilePolicy.TryGetReleaseAssetFileName(UpdateChannel.Stable, version, architecture,
            out var stableName) ? stableName : "";
        UpdateAsset? installer = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object
                    || ReadString(asset, "name") != expected || expected.Length == 0) continue;
                string digest = ReadString(asset, "digest");
                if (string.IsNullOrEmpty(digest))
                {
                    var fromBody = TryExtractSha256FromBody(releaseBody, expected);
                    if (fromBody is not null) digest = "sha256:" + fromBody;
                }
                long size = ReadSize(asset);
                if (!TryReadAssetId(asset, out long id) || !TryReadSha256(digest, out string sha256)
                    || size <= 0 || size > MaxAssetSize)
                    throw new UpdateException(UpdateError.Integrity);
                installer = new(expected, id, size, sha256);
                break;
            }
        }
        return new(displayVersion, releaseName, releaseBody, ReleasesPage, installer);
    }

    internal static UpdateInfo? ParseBeta(string json, string currentVersion, string architecture)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new UpdateException(UpdateError.Release);
        if (ReadFlag(root, "draft")) return null;
        if (root.TryGetProperty("prerelease", out var prereleaseProperty))
        {
            if (prereleaseProperty.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new UpdateException(UpdateError.Release);
            if (!prereleaseProperty.GetBoolean()) return null;
        }
        if (root.TryGetProperty("tag_name", out var tagProperty)
            && (tagProperty.ValueKind != JsonValueKind.String || tagProperty.GetString() != "beta"))
            throw new UpdateException(UpdateError.Release);
        if (!root.TryGetProperty("name", out var nameProperty) || nameProperty.ValueKind != JsonValueKind.String
            || nameProperty.GetString() is not { Length: > 0 } title) throw new UpdateException(UpdateError.Release);
        var titleMatch = BetaTitlePattern.Match(title);
        if (!titleMatch.Success || !UpdateVersion.TryParse(titleMatch.Groups["version"].Value, out var version)
            || !version.IsBeta) throw new UpdateException(UpdateError.Release);
        if (version.CompareTo(UpdateVersion.Parse(currentVersion)) <= 0) return null;
        string releaseBody = ReadString(root, "body");
        if (!UpdateFilePolicy.TryGetReleaseAssetFileName(UpdateChannel.Beta, version, architecture, out var expected))
            return new(version.Display, title, releaseBody, BetaReleasePage, null, UpdateChannel.Beta);

        UpdateAsset? installer = null;
        long checksumId = 0, checksumSize = 0;
        string? checksumSha256 = null;
        int installerCount = 0, checksumCount = 0;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object) throw new UpdateException(UpdateError.Integrity);
                string name = ReadString(asset, "name");
                if (name == expected)
                {
                    installerCount++;
                    if (!TryReadAssetId(asset, out long id) || !TryReadSha256(ReadString(asset, "digest"), out string sha256)
                        || !TryReadAssetSize(asset, out long size) || size <= 0 || size > MaxAssetSize)
                        throw new UpdateException(UpdateError.Integrity);
                    installer = new(expected, id, size, sha256);
                }
                else if (name == "SHA256SUMS.txt")
                {
                    checksumCount++;
                    if (!TryReadAssetId(asset, out long id) || !TryReadAssetSize(asset, out long size)
                        || size <= 0 || size > MaxChecksumManifestSize)
                        throw new UpdateException(UpdateError.Integrity);
                    string digest = ReadString(asset, "digest");
                    if (digest.Length > 0)
                    {
                        if (!TryReadSha256(digest, out string sumsSha)) throw new UpdateException(UpdateError.Integrity);
                        checksumSha256 = sumsSha;
                    }
                    checksumId = id;
                    checksumSize = size;
                }
            }
        }
        if (installerCount > 1 || checksumCount > 1) throw new UpdateException(UpdateError.Integrity);
        if (installer is not null)
        {
            if (checksumCount != 1) throw new UpdateException(UpdateError.Integrity);
            installer = installer with
            {
                ChecksumAssetId = checksumId,
                ChecksumSize = checksumSize,
                ChecksumSha256 = checksumSha256
            };
        }
        return new(version.Display, title, releaseBody, BetaReleasePage, installer, UpdateChannel.Beta);
    }

    private static bool ReadFlag(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var property)) return false;
        if (property.ValueKind is JsonValueKind.True or JsonValueKind.False) return property.GetBoolean();
        throw new UpdateException(UpdateError.Release);
    }

    private static string ReadString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property) || property.ValueKind == JsonValueKind.Null) return "";
        if (property.ValueKind != JsonValueKind.String) throw new UpdateException(UpdateError.Release);
        return property.GetString() ?? "";
    }

    private static bool TryReadAssetId(JsonElement asset, out long id)
    {
        id = 0;
        return asset.TryGetProperty("id", out var property) && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt64(out id) && id > 0;
    }

    private static long ReadSize(JsonElement asset) =>
        TryReadAssetSize(asset, out long size) ? size : 0;

    private static bool TryReadAssetSize(JsonElement asset, out long size)
    {
        size = 0;
        return asset.TryGetProperty("size", out var property) && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt64(out size);
    }

    private static bool TryReadSha256(string digest, out string sha256)
    {
        sha256 = "";
        if (!digest.StartsWith("sha256:", StringComparison.Ordinal)
            || digest.Length != 71 || !digest[7..].All(Uri.IsHexDigit)) return false;
        sha256 = digest[7..];
        return true;
    }

    private static string? TryExtractSha256FromBody(string body, string assetName)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        foreach (var rawLine in body.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.EndsWith(assetName, StringComparison.OrdinalIgnoreCase) || line.Length < 66) continue;
            var hex = line[..64];
            if (char.IsWhiteSpace(line[64]) && hex.All(Uri.IsHexDigit)) return hex.ToLowerInvariant();
        }
        return null;
    }
}
