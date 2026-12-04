using System.Net;
using System.Net.Http.Headers;

namespace PurgeWin.Services;

internal sealed class UpdateGitHub(HttpClient http, Func<string?> getToken)
{
    internal async Task<string?> GetLatestReleaseAsync(CancellationToken token)
    {
        string accessToken = RequireToken();
        using var response = await GetAsync(UpdateRelease.Endpoint, accessToken, "application/vnd.github+json", token);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // GitHub also returns 404 for a private repository the token cannot read.
            await VerifyAccessAsync(accessToken, token);
            return null;
        }
        EnsureApiSuccess(response);
        return await response.Content.ReadAsStringAsync(token);
    }

    internal async Task VerifyAccessAsync(string accessToken, CancellationToken token)
    {
        using var response = await GetAsync(UpdateRelease.AccessCheckEndpoint, accessToken, "application/vnd.github+json", token);
        EnsureApiSuccess(response);
    }

    internal async Task<HttpResponseMessage> OpenAssetAsync(long id, CancellationToken token)
    {
        var response = await GetAsync(UpdateRelease.AssetEndpoint(id), RequireToken(), "application/octet-stream", token);
        if (response.IsSuccessStatusCode) return response;

        Uri? location;
        using (response)
        {
            if (response.StatusCode != HttpStatusCode.Found) EnsureApiSuccess(response);
            location = response.Headers.Location;
        }
        if (location is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 }
            || location.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"
                or "github-releases.githubusercontent.com"))
            throw new UpdateException(UpdateError.Integrity);

        // Follow GitHub's signed asset URL with a fresh, unauthenticated request.
        var download = await http.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, token);
        if (download.IsSuccessStatusCode) return download;
        download.Dispose();
        throw new UpdateException(UpdateError.Download);
    }

    private string RequireToken() => getToken() is { Length: > 0 } value
        ? value : throw new UpdateException(UpdateError.TokenRequired);

    private async Task<HttpResponseMessage> GetAsync(string url, string accessToken, string mediaType, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(mediaType));
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }

    private static void EnsureApiSuccess(HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound
            || (response.StatusCode == HttpStatusCode.Forbidden && response.Headers.RetryAfter == null
                && !(response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0"))))
            throw new UpdateException(UpdateError.AccessDenied);
        response.EnsureSuccessStatusCode();
    }
}
