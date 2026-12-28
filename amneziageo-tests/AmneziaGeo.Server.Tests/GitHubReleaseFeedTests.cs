using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Updates;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public sealed class GitHubReleaseFeedTests : IDisposable
{
    private const string Repository = "https://github.com/ytreeeeeeeeeeee/amneziageo";
    private const string Catalog = "https://api.github.com/repos/ytreeeeeeeeeeee/amneziageo/releases?per_page=100";
    private const string Assets = "https://api.github.com/repos/ytreeeeeeeeeeee/amneziageo/releases/assets/";
    private const string Downloads = Repository + "/releases/download/";
    private const string Stable = "v2.0.10.0";
    private const string Beta = "v2.0.10.1-beta.11";
    private const string Installer = "AmneziaGeo-2.0.10.0-win-x64.exe";
    private const string InstallerUrl = Downloads + Stable + "/" + Installer;
    private static readonly GitHubReleaseSource Default = new(Repository, true, false);
    private readonly Requests _requests = new();
    private readonly HttpClient _client;
    private readonly MemoryCache _cache;
    private readonly GitHubReleaseFeed _feed;

    /// <summary>
    /// ctor
    /// </summary>
    public GitHubReleaseFeedTests()
    {
        _client = new HttpClient(_requests);
        var options = new MemoryCacheOptions();
        _cache = new MemoryCache(options);
        _feed = new GitHubReleaseFeed(_client, _cache);
    }

    public void Dispose()
    {
        _client.Dispose();
        _cache.Dispose();
    }

    [Theory]
    [InlineData("  https://GITHUB.COM/Ytreeeeeeeeeeee/AmneziaGeo.git/ ", Repository)]
    [InlineData("https://github.com/org/foo.Bar_1", "https://github.com/org/foo.bar_1")]
    [InlineData("https://github.com/owner/repo?token=forbidden", null)]
    [InlineData("https://login@github.com/org/repo", null)]
    [InlineData("https://github.com/owner/%2e%2e", null)]
    [InlineData("https://github.com/org/..", null)]
    [InlineData("https://github.com.evil.example/org/repo", null)]
    [InlineData("https://github.com/org/repo/releases", null)]
    [InlineData("http://github.com/org/repo", null)]
    [InlineData("https://github.com/org/repo.git.git", null)]
    [InlineData("https://github.com/owner/repo#tag", null)]
    [InlineData("https://github.com/owner/repo\\extra", null)]
    public void NormalizesOnlyPublicRepositoryLinks(string input, string? expected)
    {
        var normalized = GitHubReleaseSource.Normalize(input);
        Assert.Equal(expected, normalized);
    }

    [Fact]
    public async Task UsesBearerForPrivateMetadataAndAssetsButNeverForSignedRedirects()
    {
        const string cdn = "https://release-assets.githubusercontent.com/asset?temporary=example";
        const string token = "test-read-token";
        var source = Default with { Token = token };
        var release = new Fixture(Stable);
        var row = release.Row();
        _requests.Bearer = token;
        _requests.Page(Catalog, [row]);
        _requests.File(Assets + "1001", release.Manifest);
        _requests.Redirect(Assets + "1002", cdn);
        _requests.File(cdn, release.Bytes);
        _requests.NotModified();

        var offer = await _feed.ReadAsync(source, CancellationToken.None).ConfigureAwait(false);
        var item = Assert.Single(offer.Items);
        using var output = new MemoryStream();
        await _feed.DownloadAsync(offer.ServerId, item, output, CancellationToken.None).ConfigureAwait(false);
        var bytes = output.ToArray();
        Assert.Equal(release.Bytes, bytes);
        var repeated = await _feed.ReadAsync(source, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(offer.Items, repeated.Items);
        Assert.Empty(_requests.Pending);

        var json = JsonSerializer.Serialize(source);
        var catalog = JsonSerializer.Serialize(offer);
        var description = source.ToString();
        Assert.DoesNotContain(token, json);
        Assert.DoesNotContain(token, catalog);
        Assert.DoesNotContain(token, description);
        Assert.Contains("\"HasToken\":true", json);
    }

    [Fact]
    public async Task NeverReusesCredentialsOrPrivateMetadataAfterTokenRotation()
    {
        var release = new Fixture(Stable);
        var row = release.Row();
        foreach (var token in new[] { "token-one", "token-two", null })
        {
            var source = Default with { Token = token };
            var url = token is null ? release.ManifestUrl : Assets + "1001";
            _requests.Bearer = token;
            _requests.Page(Catalog, [row]);
            _requests.File(url, release.Manifest);
            var offer = await _feed.ReadAsync(source, CancellationToken.None).ConfigureAwait(false);
            Assert.Single(offer.Items);
            Assert.False(_requests.SentETag);
            Assert.Empty(_requests.Pending);
        }
    }

    [Fact]
    public async Task DoesNotRetryPrivateSourceWithoutTokenOnAccessDenied()
    {
        const string token = "revoked-token";
        var source = Default with { Token = token };
        _requests.Bearer = token;
        var response = new HttpResponseMessage(HttpStatusCode.Unauthorized) { ReasonPhrase = token };
        var step = (Catalog, response);
        _requests.Pending.Enqueue(step);
        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => _feed.ReadAsync(source, CancellationToken.None)).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.DoesNotContain(token, exception.Message);
        Assert.Empty(_requests.Pending);
    }

    [Fact]
    public async Task RejectsMissingAssetIdRatherThanFallingBackToBrowserUrl()
    {
        var source = Default with { Token = "test-read-token" };
        var release = new Fixture(Stable, "missing-id");
        var row = release.Row();
        _requests.Bearer = source.Token;
        _requests.Page(Catalog, [row]);
        await Assert.ThrowsAsync<InvalidDataException>(() => _feed.ReadAsync(source, CancellationToken.None)).ConfigureAwait(false);
        Assert.Empty(_requests.Pending);
    }

    [Fact]
    public async Task PicksTheHighestTagPerSelectedChannelAndChecksTheSecondPage()
    {
        var old = new Fixture("v2.0.9.0");
        var current = new Fixture(Stable);
        var beta = new Fixture(Beta);
        var oldBeta = new Fixture("v2.0.10.1-beta.2");
        var wrongChannel = new Fixture("v2.0.11.0");
        var draft = new Fixture("v2.0.20.0");
        var test = new Fixture("v2.0.20.1-test.1");
        var page = new List<object> { old.Row(), current.Row(), draft.Row(draft: true), test.Row(), wrongChannel.Row(prerelease: true) };
        var ignored = new { tag_name = "ignored" };
        while (page.Count < 100)
        {
            page.Add(ignored);
        }

        _requests.Page(Catalog, page);
        var secondPage = Catalog + "&page=2";
        var second = new[] { beta.Row(), oldBeta.Row() };
        _requests.Page(secondPage, second);
        _requests.File(current.ManifestUrl, current.Manifest);
        _requests.File(beta.ManifestUrl, beta.Manifest);
        var source = Default with { Beta = true };
        var result = await _feed.ReadAsync(source, CancellationToken.None).ConfigureAwait(false);

        var ids = result.Items.Select(x => x.Id).ToArray();
        var expected = new[] { current.Id, beta.Id };
        Assert.Equal(expected, ids);
        Assert.Empty(_requests.Pending);
    }

    [Fact]
    public async Task MirrorsVerifiedAssetOnceAndOffersItLocallyEvenAfterARecheck()
    {
        var current = new Fixture(Stable);
        var beta = new Fixture(Beta);
        var old = new Fixture("v2.0.9.0");
        var page = new[] { beta.Row(), current.Row() };
        _requests.Page(Catalog, page);
        _requests.File(current.ManifestUrl, current.Manifest);
        const string cdn = "https://release-assets.githubusercontent.com/asset?temporary=example";
        _requests.Redirect(InstallerUrl, cdn);
        _requests.File(cdn, current.Bytes);
        _requests.NotModified();
        var previous = old.Row();
        _requests.Page(Catalog, [previous]);
        _requests.File(old.ManifestUrl, old.Manifest);
        var folder = Directory.CreateTempSubdirectory("amneziageo-github-");
        try
        {
            var store = new ReleaseStore(folder.FullName);
            var first = await SyncAsync().ConfigureAwait(false);
            var repeated = await SyncAsync().ConfigureAwait(false);
            var older = await SyncAsync().ConfigureAwait(false);
            Assert.Equal(1, first.Downloaded);
            Assert.Equal(1, repeated.Skipped);
            Assert.Equal(1, older.Skipped);
            Assert.Empty(_requests.Pending);
            var latest = store.Latest("stable");
            Assert.Equal(Stable, latest?.Tag);
            var path = store.ResolveIn(Stable, Installer);
            Assert.NotNull(path);
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(current.Bytes, bytes);

            async Task<FederationReleaseResult> SyncAsync()
            {
                var feed = new GitHubReleaseFeed(_client, _cache);
                var catalog = await feed.ReadAsync(Default, CancellationToken.None).ConfigureAwait(false);
                var entries = new[] { catalog };
                var known = Task.FromResult(entries);
                return await FederationReleaseSync.RunAsync(
                    store, _ => known, feed.DownloadAsync, NullLogger.Instance, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("manifest")]
    [InlineData("installer")]
    [InlineData("size")]
    [InlineData("missing")]
    [InlineData("channel")]
    [InlineData("variant")]
    public async Task RejectsInvalidMetadataBeforeDownloadingAnInstaller(string problem)
    {
        var release = new Fixture(Stable, problem);
        var row = release.Row();
        _requests.Page(Catalog, [row]);
        _requests.File(release.ManifestUrl, release.Manifest);

        await Assert.ThrowsAsync<InvalidDataException>(() => _feed.ReadAsync(Default, CancellationToken.None)).ConfigureAwait(false);
        Assert.Empty(_requests.Pending);
    }

    [Theory]
    [InlineData("http://release-assets.githubusercontent.com/asset")]
    [InlineData("https://release-assets.githubusercontent.com.evil.example/asset")]
    [InlineData("https://release-assets.githubusercontent.com:9443/asset")]
    [InlineData("https://127.0.0.1/asset")]
    [InlineData("https://user@objects.githubusercontent.com/asset")]
    public async Task RefusesUnexpectedAssetRedirects(string redirect)
    {
        var release = new Fixture(Stable);
        var row = release.Row();
        _requests.Page(Catalog, [row]);
        _requests.Redirect(release.ManifestUrl, redirect);
        await Assert.ThrowsAsync<InvalidDataException>(() => _feed.ReadAsync(Default, CancellationToken.None)).ConfigureAwait(false);
        Assert.Empty(_requests.Pending);
    }

    [Theory]
    [InlineData(true, "empty")]
    [InlineData(false, "channel")]
    [InlineData(true, "version")]
    [InlineData(true, "manifest")]
    [InlineData(false, "installer")]
    [InlineData(false, "duplicate")]
    [InlineData(true, "null-file")]
    [InlineData(false, "null-name")]
    [InlineData(true, "null-sha256")]
    [InlineData(false, "malformed-json")]
    public async Task KeepsTheHealthyChannelAndRetriesTheBrokenManifest(bool brokenBeta, string problem)
    {
        var stableProblem = brokenBeta ? null : problem;
        var betaProblem = brokenBeta ? problem : null;
        var stable = new Fixture(Stable, stableProblem);
        var beta = new Fixture(Beta, betaProblem);
        var page = new[] { stable.Row(), beta.Row() };
        _requests.Page(Catalog, page);
        _requests.File(stable.ManifestUrl, stable.Manifest);
        _requests.File(beta.ManifestUrl, beta.Manifest);
        var source = Default with { Beta = true };
        var first = await _feed.ReadAsync(source, CancellationToken.None).ConfigureAwait(false);
        var expected = brokenBeta ? stable.Id : beta.Id;
        var broken = brokenBeta ? ReleaseChannel.Beta : ReleaseChannel.Stable;
        var item = Assert.Single(first.Items);
        var failures = _feed.FailedChannels(first.ServerId);
        var failure = Assert.Single(failures);
        Assert.Equal(expected, item.Id);
        Assert.Equal(broken, failure);
        var code = _feed.ChannelError(first.ServerId, broken);
        var expectedCode = problem switch
        {
            "empty" => "no-installers",
            "malformed-json" => "manifest",
            "channel" or "version" => problem,
            "installer" or "null-sha256" => "metadata",
            "manifest" => "integrity",
            _ => "invalid",
        };
        Assert.Equal(expectedCode, code);

        var repairedTag = brokenBeta ? Beta : Stable;
        var repaired = new Fixture(repairedTag);
        var stableRow = brokenBeta ? stable.Row() : repaired.Row();
        var betaRow = brokenBeta ? repaired.Row() : beta.Row();
        _requests.Page(Catalog, [stableRow, betaRow]);
        _requests.File(repaired.ManifestUrl, repaired.Manifest);
        var second = await _feed.ReadAsync(source, CancellationToken.None).ConfigureAwait(false);
        var nextFailures = _feed.FailedChannels(second.ServerId);
        Assert.Empty(nextFailures);
        var resolved = _feed.ChannelError(second.ServerId, broken);
        Assert.Null(resolved);
        Assert.Equal(2, second.Items.Length);
        Assert.Empty(_requests.Pending);
        Assert.False(_requests.SentETag);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "http-401")]
    [InlineData(HttpStatusCode.Forbidden, "http-403")]
    public async Task KeepsTheHttpStatusForTheRejectedChannel(
        HttpStatusCode status,
        string expected)
    {
        var stable = new Fixture(Stable);
        var beta = new Fixture(Beta);
        var page = new[] { stable.Row(), beta.Row() };
        _requests.Page(Catalog, page);
        _requests.File(stable.ManifestUrl, stable.Manifest);
        var denied = _requests.File(beta.ManifestUrl, []);
        denied.StatusCode = status;
        denied.ReasonPhrase = "private diagnostic";
        var source = Default with { Beta = true };
        var result = await _feed.ReadAsync(source, CancellationToken.None).ConfigureAwait(false);
        var item = Assert.Single(result.Items);
        Assert.Equal(stable.Id, item.Id);
        var failed = _feed.ChannelError(result.ServerId, ReleaseChannel.Beta);
        var healthy = _feed.ChannelError(result.ServerId, ReleaseChannel.Stable);
        Assert.Equal(expected, failed);
        Assert.Null(healthy);
        Assert.Empty(_requests.Pending);
    }

    [Fact]
    public async Task FailsTheSourceWhenNeitherSelectedChannelIsValid()
    {
        var stable = new Fixture(Stable, "null-file");
        var beta = new Fixture(Beta, "missing");
        var page = new[] { stable.Row(), beta.Row() };
        _requests.Page(Catalog, page);
        _requests.File(stable.ManifestUrl, stable.Manifest);
        _requests.File(beta.ManifestUrl, beta.Manifest);
        var source = Default with { Beta = true };
        await Assert.ThrowsAsync<InvalidDataException>(() => _feed.ReadAsync(source, CancellationToken.None)).ConfigureAwait(false);
        Assert.Empty(_requests.Pending);
    }

    [Fact]
    public async Task BindsDownloadsToTheOfferAndChecksTheDigest()
    {
        var release = new Fixture(Stable);
        var row = release.Row();
        _requests.Page(Catalog, [row]);
        _requests.File(release.ManifestUrl, release.Manifest);
        var source = await _feed.ReadAsync(Default, CancellationToken.None).ConfigureAwait(false);
        var file = Assert.Single(source.Items);
        var unlisted = file with { Id = Stable + ":different.exe" };
        using var output = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            _feed.DownloadAsync(source.ServerId, unlisted, output, CancellationToken.None)).ConfigureAwait(false);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            _feed.DownloadAsync(Guid.Empty, file, output, CancellationToken.None)).ConfigureAwait(false);

        release.Bytes[0] = 0;
        _requests.File(InstallerUrl, release.Bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            _feed.DownloadAsync(source.ServerId, file, output, CancellationToken.None)).ConfigureAwait(false);
        Assert.Empty(_requests.Pending);
    }

    internal sealed class Fixture
    {
        private readonly string _tag;
        private readonly object[] _assets;
        internal byte[] Bytes { get; } = new byte[128];
        internal byte[] Manifest { get; }
        internal string ManifestUrl => Downloads + _tag + "/update.json";
        internal string Id { get; }

        /// <summary>
        /// ctor
        /// </summary>
        internal Fixture(string name, string? problem = null)
        {
            _tag = name;
            ReleaseTag.TryParse(name, out var tag);
            "MZ"u8.CopyTo(Bytes);
            Bytes[60] = 64;
            var header = Bytes.AsSpan(64);
            "PE"u8.CopyTo(header);
            Bytes[68] = 0x64;
            Bytes[69] = 0x86;
            var version = tag.Version.ToString();
            var installer = $"AmneziaGeo-{version}-win-x64.exe";
            Id = name + ":" + installer;
            var hash = Digest(Bytes);
            var channel = problem == "channel" ? "test" : tag.Channel;
            var variant = problem == "variant" ? "fdd" : "scd";
            var file = new ManifestInstaller(installer, "windows", "x64", variant, hash, Bytes.Length, null);
            var files = problem switch
            {
                "empty" => Array.Empty<ManifestInstaller>(),
                "duplicate" => new[] { file, file },
                "null-file" => new ManifestInstaller[] { null! },
                "null-name" => new[] { file with { Name = null! } },
                "null-sha256" => new[] { file with { Sha256 = null! } },
                _ => new[] { file },
            };
            var declared = problem == "version" ? "1.0.0.0" : version;
            var manifest = new ReleaseManifest(declared, "", channel, null, files);
            var json = problem == "malformed-json" ? "{" : manifest.Serialize();
            Manifest = Encoding.UTF8.GetBytes(json);
            var bad = new string('b', 64);
            var descriptor = problem == "manifest" ? bad : Digest(Manifest);
            var asset = problem == "installer" ? bad : hash;
            _assets =
            [
                new
                {
                    id = problem == "missing-id" ? 0 : 1001,
                    name = "update.json",
                    size = Manifest.Length,
                    digest = "sha256:" + descriptor,
                    state = "uploaded",
                },
                new
                {
                    id = 1002,
                    name = installer,
                    size = problem == "size" ? 9 : Bytes.Length,
                    digest = problem == "missing" ? null : "sha256:" + asset,
                    state = "uploaded",
                    browser_download_url = "https://example.invalid/ignore",
                },
            ];
        }

        internal object Row(bool draft = false, bool? prerelease = null) =>
            new { tag_name = _tag, draft, prerelease = prerelease ?? _tag.Contains('-'), assets = _assets };

        private static string Digest(byte[] bytes)
        {
            var hash = SHA256.HashData(bytes);
            return Convert.ToHexStringLower(hash);
        }
    }

    internal sealed class Requests : HttpMessageHandler
    {
        internal Queue<(string Url, HttpResponseMessage Reply)> Pending { get; } = new();
        internal string? Bearer { get; set; }
        internal bool SentETag { get; private set; }

        internal void Page(string url, IEnumerable<object> releases)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(releases);
            var page = File(url, bytes);
            page.Headers.ETag = new EntityTagHeaderValue("\"page\"");
        }

        internal HttpResponseMessage File(string url, byte[] bytes)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            var step = (url, response);
            Pending.Enqueue(step);
            return response;
        }

        internal void Redirect(string url, string target)
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri(target);
            var step = (url, response);
            Pending.Enqueue(step);
        }

        internal void NotModified()
        {
            var response = new HttpResponseMessage(HttpStatusCode.NotModified);
            var step = (Catalog, response);
            Pending.Enqueue(step);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (url, reply) = Pending.Dequeue();
            Assert.Equal(url, request.RequestUri?.AbsoluteUri);
            if (request.RequestUri?.Host == "api.github.com" && Bearer is not null)
            {
                Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
                Assert.Equal(Bearer, request.Headers.Authorization?.Parameter);
                var mediaType = url.StartsWith(Assets, StringComparison.Ordinal) ? "application/octet-stream" : "application/vnd.github+json";
                var accept = Assert.Single(request.Headers.Accept);
                Assert.Equal(mediaType, accept.MediaType);
            }
            else
            {
                Assert.Null(request.Headers.Authorization);
            }

            Assert.NotEmpty(request.Headers.UserAgent);
            SentETag |= request.Headers.IfNoneMatch.Count != 0;
            if (reply.StatusCode == HttpStatusCode.NotModified)
            {
                Assert.Single(request.Headers.IfNoneMatch);
            }

            return Task.FromResult(reply);
        }
    }
}
