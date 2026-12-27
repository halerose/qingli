using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PurgeWin.Services;

internal sealed class UpdateScenarios
{
    public UpdateScenarios(string? folder = null)
    {
        Folder = folder ?? Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
    }

    public readonly byte[] Payload = Enumerable.Range(0, 131072).Select(i => (byte)(i % 251)).ToArray();
    public string Folder { get; }
    public string Digest => Convert.ToHexString(SHA256.HashData(Payload));
    public int Downloads;
    public int Launches;
    public bool Offline;
    public bool Corrupt;
    public bool Slow;
    public string Version = "1.0.4";
    public bool PreRelease;
    public bool Draft;
    public bool MissingAsset;
    public bool SeedCurrent;
    public bool LatestRequestVerified;
    public bool AssetRequestVerified;
    public bool RedirectRequestVerified;
    public HttpStatusCode LatestStatus = HttpStatusCode.OK;
    public HttpStatusCode ReleaseListStatus = HttpStatusCode.OK;
    public bool ReleaseListRequestVerified;
    public Uri? AssetRedirect;
    public HttpStatusCode CdnStatus = HttpStatusCode.OK;
    public string? LastDirectory;
    public string? DigestOverride;
    public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Release(string architecture = "x64", string? digest = null, long id = 123) => JsonSerializer.Serialize(new
    {
        tag_name = "v" + Version,
        name = "Purge " + Version,
        body = "Update fixture",
        prerelease = PreRelease,
        draft = Draft,
        assets = MissingAsset ? [] : new[] { new {
            name = $"Purge-{Version}-win-{architecture}-Setup.exe",
            id,
            size = Payload.Length,
            digest = "sha256:" + (digest ?? Digest)
        } }
    });

    public UpdateCoordinator Create(Action<string, string, int>? start = null, string current = "1.0.3")
    {
        var http = new HttpClient(new Handler(async (request, token) =>
        {
            if (Offline) throw new HttpRequestException("Offline fixture");
            if (request.RequestUri!.AbsolutePath.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                LatestRequestVerified = request.RequestUri.AbsoluteUri == "https://api.github.com/repos/halerose/qingli/releases/latest"
                    && request.Headers.Authorization == null
                    && request.Headers.Accept.SingleOrDefault()?.MediaType == "application/vnd.github+json";
                return new(LatestStatus) { Content = new StringContent(Release(digest: DigestOverride), Encoding.UTF8, "application/json") };
            }
            if (request.RequestUri.AbsolutePath.EndsWith("/releases/tags/v1.0.3", StringComparison.Ordinal))
            {
                if (!SeedCurrent) return new(HttpStatusCode.NotFound);
                var original = Version;
                Version = "1.0.3";
                try { return new(HttpStatusCode.OK) { Content = new StringContent(Release(id: 124), Encoding.UTF8, "application/json") }; }
                finally { Version = original; }
            }
            if (request.RequestUri.AbsolutePath == "/repos/halerose/qingli/releases")
            {
                ReleaseListRequestVerified = request.RequestUri.AbsoluteUri == "https://api.github.com/repos/halerose/qingli/releases?per_page=1"
                    && request.Headers.Authorization == null
                    && request.Headers.Accept.SingleOrDefault()?.MediaType == "application/vnd.github+json";
                return new(ReleaseListStatus);
            }
            if (request.RequestUri.Host == "api.github.com")
            {
                AssetRequestVerified |= (request.RequestUri.AbsoluteUri == "https://api.github.com/repos/halerose/qingli/releases/assets/123"
                    && request.Headers.Authorization == null
                    && request.Headers.Accept.SingleOrDefault()?.MediaType == "application/octet-stream");
                if (AssetRedirect != null)
                    return new(HttpStatusCode.Found) { Headers = { Location = AssetRedirect } };
            }
            else
            {
                RedirectRequestVerified = request.RequestUri == AssetRedirect && request.Headers.Authorization == null;
                if (CdnStatus != HttpStatusCode.OK) return new(CdnStatus);
            }
            Interlocked.Increment(ref Downloads);
            await Task.Yield();
            return new(HttpStatusCode.OK) { Content = Slow
                ? new StreamContent(new SlowStream(Payload, Started))
                : new ByteArrayContent(Corrupt ? new byte[Payload.Length] : Payload) };
        }));
        return new(new UpdateGitHub(http), Folder, current, "x64",
            start ?? ((path, dir, pid) => { Launches++; LastDirectory = dir; }));
    }

    public void Cleanup()
    {
        if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> callback) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => callback(request, token);
    }

    private sealed class SlowStream(byte[] bytes, TaskCompletionSource started) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            started.TrySetResult();
            await Task.Delay(30, token);
            return await base.ReadAsync(buffer[..Math.Min(4096, buffer.Length)], token);
        }
    }
}
