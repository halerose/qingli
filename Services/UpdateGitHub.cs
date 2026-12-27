using System.Net;
using System.Net.Http.Headers;

namespace PurgeWin.Services;

internal sealed class UpdateGitHub(HttpClient http)
{
    internal async Task<string?> GetLatestReleaseAsync(CancellationToken token)
    {
        using var response = await GetAsync(UpdateRelease.Endpoint, "application/vnd.github+json", token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(token);
    }

    internal async Task<string?> GetBetaReleaseAsync(CancellationToken token)
    {
        using var response = await GetAsync(UpdateRelease.BetaEndpoint, "application/vnd.github+json", token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(token);
    }

    internal async Task<string?> GetReleaseByTagAsync(string version, CancellationToken token)
    {
        if (!UpdateVersion.TryParse(version, out var parsed) || parsed.IsBeta) return null;
        using var response = await GetAsync($"https://api.github.com/repos/halerose/qingli/releases/tags/v{version}",
            "application/vnd.github+json", token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(token);
    }

    internal async Task<HttpResponseMessage> OpenAssetAsync(long id, CancellationToken token)
    {
        var response = await GetAsync(UpdateRelease.AssetEndpoint(id), "application/octet-stream", token);
        if (response.IsSuccessStatusCode) return response;

        Uri? location;
        using (response)
        {
            if (IsGone(response.StatusCode)) throw new UpdateException(UpdateError.ReleaseChanged);
            if (response.StatusCode != HttpStatusCode.Found)
            {
                response.EnsureSuccessStatusCode();
                throw new UpdateException(UpdateError.Download);
            }
            location = response.Headers.Location;
        }
        if (location is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 }
            || location.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"
                or "github-releases.githubusercontent.com"))
            throw new UpdateException(UpdateError.Integrity);

        // Follow GitHub's signed asset URL with a fresh request.
        var download = await http.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, token);
        if (download.IsSuccessStatusCode) return download;
        var status = download.StatusCode;
        download.Dispose();
        if (IsGone(status)) throw new UpdateException(UpdateError.ReleaseChanged);
        throw new UpdateException(UpdateError.Download);
    }

    private static bool IsGone(HttpStatusCode status) =>
        status is HttpStatusCode.NotFound or HttpStatusCode.Gone;

    private async Task<HttpResponseMessage> GetAsync(string url, string mediaType, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(mediaType));
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }
}
