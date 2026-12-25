using System.Net;
using System.Net.Http.Headers;

namespace PurgeWin.Services;

internal sealed class UpdateGitHub(HttpClient http)
{
    internal async Task<string?> GetLatestReleaseAsync(CancellationToken token)
    {
        using var response = await GetAsync(UpdateRelease.Endpoint, "application/vnd.github+json", token);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // GitHub returns 404 both for an inaccessible repository and for a missing stable release.
            using var releases = await GetAsync(UpdateRelease.ReleaseListEndpoint, "application/vnd.github+json", token);
            releases.EnsureSuccessStatusCode();
            return null;
        }
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(token);
    }

    internal async Task<string?> GetReleaseByTagAsync(string version, CancellationToken token)
    {
        if (!Version.TryParse(version, out _)) return null;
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
            if (response.StatusCode != HttpStatusCode.Found) response.EnsureSuccessStatusCode();
            location = response.Headers.Location;
        }
        if (location is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 }
            || location.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"
                or "github-releases.githubusercontent.com"))
            throw new UpdateException(UpdateError.Integrity);

        // Follow GitHub's signed asset URL with a fresh request.
        var download = await http.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, token);
        if (download.IsSuccessStatusCode) return download;
        download.Dispose();
        throw new UpdateException(UpdateError.Download);
    }

    private async Task<HttpResponseMessage> GetAsync(string url, string mediaType, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(mediaType));
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }
}
