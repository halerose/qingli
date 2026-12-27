using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PurgeWin.Services;

internal sealed class UpdateScenarios
{
    public const long StableAssetId = 123;
    public const long BetaInstallerAssetId = 220;
    public const long BetaSumsAssetId = 221;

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
    public bool MixedListRequested;
    public bool SeedRequested;
    public string? SeedTag;
    public Uri? AssetRedirect;
    public HttpStatusCode CdnStatus = HttpStatusCode.OK;
    public string? LastDirectory;
    public string? DigestOverride;
    public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string? BetaVersion;
    public string? BetaTitle;
    public string BetaTag = "beta";
    public bool BetaDraft;
    public bool BetaPreRelease = true;
    public bool BetaMissingInstaller;
    public bool BetaMissingSums;
    public bool BetaSumDuplicate;
    public long BetaInstallerId = BetaInstallerAssetId;
    public long BetaSumsId = BetaSumsAssetId;
    public string? BetaSumDigestOverride;
    public string? BetaInstallerDigestOverride;
    public string? BetaSumsDigestOverride;
    public bool BetaOmitSumsDigest;
    public long? BetaInstallerSizeOverride;
    public long? BetaSumsSizeOverride;
    public HttpStatusCode BetaStatus = HttpStatusCode.OK;
    public bool BetaInvalidJson;
    public bool BetaAssetGone;
    public bool BetaSumsGone;
    public bool SumsOmitContentLength;
    public bool BetaRequested;
    public bool BetaRequestVerified;
    public bool BetaAssetRequestVerified;
    public bool SumsRequestVerified;
    public int SumsRequests;
    public TaskCompletionSource? SumsGate;
    public TaskCompletionSource SumsStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Release(string architecture = "x64", string? digest = null, long id = StableAssetId) => JsonSerializer.Serialize(new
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

    public string BetaRelease(string architecture = "x64", string? digest = null, long? id = null, long? sumsId = null)
    {
        string version = BetaVersion ?? throw new InvalidOperationException("BetaVersion is required.");
        string title = BetaTitle ?? "Purge " + version;
        var assets = new List<object>();
        if (!BetaMissingInstaller)
        {
            string installerDigest = BetaInstallerDigestOverride ?? ("sha256:" + (digest ?? Digest));
            assets.Add(new
            {
                name = $"PurgeSetup-beta-win-{architecture}.exe",
                id = id ?? BetaInstallerId,
                size = BetaInstallerSizeOverride ?? Payload.Length,
                digest = installerDigest
            });
        }
        if (!BetaMissingSums)
        {
            byte[] sumBytes = BuildSumsBytes(architecture);
            long size = BetaSumsSizeOverride ?? sumBytes.Length;
            if (BetaOmitSumsDigest)
            {
                assets.Add(new { name = "SHA256SUMS.txt", id = sumsId ?? BetaSumsId, size });
            }
            else
            {
                string sumsDigest = BetaSumsDigestOverride
                    ?? "sha256:" + Convert.ToHexString(SHA256.HashData(sumBytes));
                assets.Add(new { name = "SHA256SUMS.txt", id = sumsId ?? BetaSumsId, size, digest = sumsDigest });
            }
        }
        return JsonSerializer.Serialize(new
        {
            tag_name = BetaTag,
            name = title,
            body = "Beta fixture",
            prerelease = BetaPreRelease,
            draft = BetaDraft,
            assets
        });
    }

    public UpdateCoordinator Create(Action<string, string, int>? start = null, string current = "1.0.3",
        string? informationalVersion = null)
    {
        var http = new HttpClient(new Handler(async (request, token) =>
        {
            var uri = request.RequestUri!;
            if (Offline) throw new HttpRequestException("Offline fixture");
            if (uri.AbsolutePath.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                LatestRequestVerified = uri.AbsoluteUri == "https://api.github.com/repos/halerose/qingli/releases/latest"
                    && request.Headers.Authorization == null
                    && request.Headers.Accept.SingleOrDefault()?.MediaType == "application/vnd.github+json";
                return new(LatestStatus)
                {
                    Content = new StringContent(Release(digest: DigestOverride), Encoding.UTF8, "application/json")
                };
            }
            if (uri.AbsolutePath.EndsWith("/releases/tags/beta", StringComparison.Ordinal))
            {
                BetaRequested = true;
                BetaRequestVerified = uri.AbsoluteUri == "https://api.github.com/repos/halerose/qingli/releases/tags/beta"
                    && request.Headers.Authorization == null
                    && request.Headers.Accept.SingleOrDefault()?.MediaType == "application/vnd.github+json";
                if (BetaStatus != HttpStatusCode.OK) return new(BetaStatus);
                if (BetaVersion is null) return new(HttpStatusCode.NotFound);
                if (BetaInvalidJson)
                    return new(HttpStatusCode.OK) { Content = new StringContent("{broken", Encoding.UTF8, "application/json") };
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent(BetaRelease(), Encoding.UTF8, "application/json")
                };
            }
            if (uri.AbsolutePath.StartsWith("/repos/halerose/qingli/releases/tags/v", StringComparison.Ordinal))
            {
                SeedRequested = true;
                SeedTag = uri.Segments[^1];
                if (!SeedCurrent) return new(HttpStatusCode.NotFound);
                var original = Version;
                Version = SeedTag[1..];
                try
                {
                    return new(HttpStatusCode.OK)
                    {
                        Content = new StringContent(Release(id: 124), Encoding.UTF8, "application/json")
                    };
                }
                finally { Version = original; }
            }
            if (uri.AbsolutePath == "/repos/halerose/qingli/releases")
            {
                MixedListRequested = true;
                ReleaseListRequestVerified = uri.AbsoluteUri == "https://api.github.com/repos/halerose/qingli/releases?per_page=1"
                    && request.Headers.Authorization == null
                    && request.Headers.Accept.SingleOrDefault()?.MediaType == "application/vnd.github+json";
                return new(ReleaseListStatus);
            }
            if (uri.Host == "api.github.com")
            {
                if (uri.AbsolutePath.Contains("/releases/assets/", StringComparison.Ordinal))
                {
                    string idText = uri.AbsolutePath[(uri.AbsolutePath.LastIndexOf('/') + 1)..];
                    bool assetHeaders = request.Headers.Authorization == null
                        && request.Headers.Accept.SingleOrDefault()?.MediaType == "application/octet-stream";
                    if (idText == StableAssetId.ToString())
                        AssetRequestVerified |= uri.AbsoluteUri == "https://api.github.com/repos/halerose/qingli/releases/assets/123"
                            && assetHeaders;
                    if (idText == BetaInstallerId.ToString())
                        BetaAssetRequestVerified |= uri.AbsoluteUri
                            == $"https://api.github.com/repos/halerose/qingli/releases/assets/{BetaInstallerId}"
                            && assetHeaders;
                    if (idText == BetaSumsId.ToString())
                    {
                        Interlocked.Increment(ref SumsRequests);
                        SumsRequestVerified |= uri.AbsoluteUri
                            == $"https://api.github.com/repos/halerose/qingli/releases/assets/{BetaSumsId}"
                            && assetHeaders;
                        if (BetaSumsGone) return new(HttpStatusCode.NotFound);
                        if (SumsGate is { } gate)
                        {
                            SumsStarted.TrySetResult();
                            await gate.Task.WaitAsync(token);
                        }
                        byte[] sums = BuildSumsBytes();
                        HttpContent content = SumsOmitContentLength
                            ? new StreamContent(new MemoryStream(sums))
                            : new ByteArrayContent(sums);
                        return new(HttpStatusCode.OK) { Content = content };
                    }
                    if (idText == BetaInstallerId.ToString() && BetaAssetGone)
                        return new(HttpStatusCode.NotFound);
                    if (AssetRedirect != null)
                        return new(HttpStatusCode.Found) { Headers = { Location = AssetRedirect } };
                }
                Interlocked.Increment(ref Downloads);
                await Task.Yield();
                return new(HttpStatusCode.OK) { Content = PayloadContent(Corrupt) };
            }
            else
            {
                RedirectRequestVerified = request.RequestUri == AssetRedirect && request.Headers.Authorization == null;
                if (CdnStatus != HttpStatusCode.OK) return new(CdnStatus);
                Interlocked.Increment(ref Downloads);
                await Task.Yield();
                return new(HttpStatusCode.OK) { Content = PayloadContent(Corrupt) };
            }
        }));
        return new(new UpdateGitHub(http), Folder, current, "x64",
            start ?? ((path, dir, pid) => { Launches++; LastDirectory = dir; }),
            isCurrentStable: null,
            informationalVersion: informationalVersion);
    }

    private HttpContent PayloadContent(bool corrupt) => Slow
        ? new StreamContent(new SlowStream(Payload, Started))
        : new ByteArrayContent(corrupt ? new byte[Payload.Length] : Payload);

    private byte[] BuildSumsBytes(string architecture = "x64")
    {
        string hash = BetaSumDigestOverride ?? Digest;
        string line = $"{hash}  PurgeSetup-beta-win-{architecture}.exe\n";
        if (BetaSumDuplicate) line += line;
        return Encoding.UTF8.GetBytes(line);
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
