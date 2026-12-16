using System.Text.Json;

namespace PurgeWin.Services;

public static class UpdateRelease
{
    private const string Repository = "halerose/qingli";
    private const string Api = "https://api.github.com/repos/" + Repository + "/releases";
    public const string Endpoint = Api + "/latest";
    public const string ReleasesPage = "https://github.com/" + Repository + "/releases";
    internal const string ReleaseListEndpoint = Api + "?per_page=1";

    internal static string AssetEndpoint(long id) => FormattableString.Invariant($"{Api}/assets/{id}");

    public static Version ParseVersion(string value)
    {
        var clean = value.Trim().TrimStart('v', 'V').Split('+')[0];
        if (!Version.TryParse(clean, out var version)) throw new UpdateException(UpdateError.Release);
        return new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
    }

    public static int CompareVersions(string left, string right) => ParseVersion(left).CompareTo(ParseVersion(right));

    public static UpdateInfo? Parse(string json, string currentVersion, string architecture)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()
            || root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        var version = ParseVersion(tag);
        if (version <= ParseVersion(currentVersion)) return null;
        var displayVersion = version.Revision == 0 ? version.ToString(3) : version.ToString(4);
        string expected = $"Purge-{displayVersion}-win-{architecture}-Setup.exe";
        string releaseBody = root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
        UpdateAsset? installer = null;
        if (root.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != expected) continue;
                string digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
                if (string.IsNullOrEmpty(digest))
                {
                    var fromBody = TryExtractSha256FromBody(releaseBody, expected);
                    if (fromBody is not null) digest = "sha256:" + fromBody;
                }
                long size = asset.GetProperty("size").GetInt64();
                if (!asset.TryGetProperty("id", out var assetId) || assetId.ValueKind != JsonValueKind.Number
                    || !assetId.TryGetInt64(out long id) || id <= 0
                    || !digest.StartsWith("sha256:", StringComparison.Ordinal)
                    || digest.Length != 71 || !digest[7..].All(Uri.IsHexDigit)
                    || size <= 0 || size > 512L * 1024 * 1024)
                    throw new UpdateException(UpdateError.Integrity);
                installer = new(expected, id, size, digest[7..]);
                break;
            }
        }
        return new(displayVersion, root.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "",
            releaseBody, ReleasesPage, installer);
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
