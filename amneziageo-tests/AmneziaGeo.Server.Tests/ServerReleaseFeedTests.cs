using System.Net;
using System.Security.Cryptography;
using System.Text;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Updates;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Fixture = AmneziaGeo.Server.Tests.GitHubReleaseFeedTests.Fixture;

namespace AmneziaGeo.Server.Tests;

public sealed class ServerReleaseFeedTests : IDisposable
{
    private const string Root = "https://mirror.example:8443/PrivatePath";
    private const string Stable = "v2.0.10.0";
    private const string Beta = "v2.0.10.1-beta.11";
    private const string Installer = "AmneziaGeo-2.0.10.0-win-x64.exe";
    private const string Token = "test-access";
    private static readonly GitHubReleaseSource Default = new(Root, true, false) { Kind = "server" };
    private readonly Requests _requests = new();
    private readonly HttpClient _client;
    private readonly ServerReleaseFeed _feed;

    /// <summary>
    /// ctor
    /// </summary>
    public ServerReleaseFeedTests()
    {
        _client = new HttpClient(_requests);
        _feed = new ServerReleaseFeed(_client);
    }

    public void Dispose()
    {
        _client.Dispose();
    }

    [Theory]
    [InlineData("  HTTPS://MIRROR.EXAMPLE:8443/PrivatePath/ ", Root)]
    [InlineData("https://mirror.example:443/", "https://mirror.example")]
    [InlineData("https://192.168.22.17:8443/update/a.b-c_", "https://192.168.22.17:8443/update/a.b-c_")]
    [InlineData("https://[fd00::1]:8000/A", "https://[fd00::1]:8000/A")]
    [InlineData("http://server.example", null)]
    [InlineData("https://login@server.example", null)]
    [InlineData("https://server.example/updates?token=forbidden", null)]
    [InlineData("https://server.example/updates#token", null)]
    [InlineData("https://server.example/updates/../admin", null)]
    [InlineData("https://server.example/updates/%2e%2e", null)]
    [InlineData("https://server.example/updates\\admin", null)]
    [InlineData("https://localhost:9000", null)]
    [InlineData("https://127.0.0.1:9000", null)]
    [InlineData("https://169.254.169.254", null)]
    [InlineData("https://[::ffff:169.254.169.254]", null)]
    [InlineData("https://[::1]:9000", null)]
    [InlineData("https://github.com/org/product", null)]
    [InlineData("https://API.GITHUB.COM/repos/org/product", null)]
    public void NormalizesOnlyUpdateServerAddresses(string value, string? expected)
    {
        var result = ServerReleaseFeed.Normalize(value);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Token)]
    public async Task MirrorsAnInstallerOnceAndIgnoresTheStableFallbackOnBeta(string? token)
    {
        var release = new Fixture(Stable);
        var source = Default with { Token = token, Beta = true };
        _requests.Expect("stable/update.json", release.Manifest, token);
        _requests.Expect("beta/update.json", release.Manifest, token, Stable);
        _requests.Expect("stable/" + Installer, release.Bytes, token);
        var offer = await _feed.ReadAsync(source, CancellationToken.None).ConfigureAwait(false);
        var found = _feed.Contains(offer.ServerId);
        Assert.True(found);
        var errors = _feed.FailedChannels(offer.ServerId);
        Assert.Empty(errors);
        var item = Assert.Single(offer.Items);
        Assert.Equal(release.Id, item.Id);

        var directory = Directory.CreateTempSubdirectory("amneziageo-mirror-");
        try
        {
            var store = new ReleaseStore(directory.FullName);
            var offers = new[] { offer };
            var known = Task.FromResult(offers);
            var first = await FederationReleaseSync.RunAsync(
                store, _ => known, _feed.DownloadAsync, NullLogger.Instance, CancellationToken.None).ConfigureAwait(false);
            var second = await FederationReleaseSync.RunAsync(
                store, _ => known, _feed.DownloadAsync, NullLogger.Instance, CancellationToken.None).ConfigureAwait(false);
            Assert.Equal(1, first.Downloaded);
            Assert.Equal(1, second.Skipped);
            Assert.Empty(_requests.Pending);
            var path = store.ResolveIn(Stable, Installer);
            Assert.NotNull(path);
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(release.Bytes, bytes);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(Beta, Beta)]
    [InlineData(null, "v2.0.10.1-beta.1")]
    public async Task ReadsExactBetaTagWhenAvailableAndSupportsLegacyServers(string? header, string expected)
    {
        var release = new Fixture(Beta);
        var source = Default with { Stable = false, Beta = true };
        _requests.Expect("beta/update.json", release.Manifest, tag: header);
        var offer = await _feed.ReadAsync(source, CancellationToken.None).ConfigureAwait(false);
        var item = Assert.Single(offer.Items);
        var prefix = expected + ":";
        Assert.StartsWith(prefix, item.Id);
        Assert.Empty(_requests.Pending);
    }

    [Fact]
    public async Task RejectsOversizedManifestsBeforeParsing()
    {
        var bytes = new byte[ReleaseManifest.MaxSize + 1];
        _requests.Expect("stable/update.json", bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => _feed.ReadAsync(Default, CancellationToken.None)).ConfigureAwait(false);
        Assert.Empty(_requests.Pending);
    }

    [Fact]
    public async Task DoesNotImportAStableReleaseAsBeta()
    {
        var release = new Fixture(Stable);
        var source = Default with { Stable = false, Beta = true };
        _requests.Expect("beta/update.json", release.Manifest, tag: Stable);
        var offer = await _feed.ReadAsync(source, CancellationToken.None).ConfigureAwait(false);
        Assert.Empty(offer.Items);
        Assert.Empty(_requests.Pending);
    }

    [Fact]
    public async Task RetainsTheOtherChannelWhenOneManifestIsInvalid()
    {
        var beta = new Fixture(Beta);
        var source = Default with { Beta = true };
        _requests.Expect("stable/update.json", beta.Manifest, tag: Beta);
        _requests.Expect("beta/update.json", beta.Manifest, tag: Beta);
        var offer = await _feed.ReadAsync(source, CancellationToken.None).ConfigureAwait(false);
        var item = Assert.Single(offer.Items);
        Assert.Equal(beta.Id, item.Id);
        var errors = _feed.FailedChannels(offer.ServerId);
        var channel = Assert.Single(errors);
        Assert.Equal("stable", channel);
        var error = _feed.ChannelError(offer.ServerId, channel);
        Assert.Equal("channel", error);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "http-401")]
    [InlineData(HttpStatusCode.Forbidden, "http-403")]
    public async Task ReportsTheRejectedChannelWithoutExposingTheToken(
        HttpStatusCode status,
        string expected)
    {
        var source = Default with { Beta = true, Token = Token };
        var beta = new Fixture(Beta);
        var denied = _requests.Expect("stable/update.json", [], Token);
        denied.StatusCode = status;
        denied.ReasonPhrase = Token;
        _requests.Expect("beta/update.json", beta.Manifest, Token, Beta);
        var result = await _feed.ReadAsync(source, CancellationToken.None).ConfigureAwait(false);
        var item = Assert.Single(result.Items);
        Assert.Equal(beta.Id, item.Id);
        var failed = _feed.ChannelError(result.ServerId, ReleaseChannel.Stable);
        var healthy = _feed.ChannelError(result.ServerId, ReleaseChannel.Beta);
        Assert.Equal(expected, failed);
        Assert.Null(healthy);
        Assert.Empty(_requests.Pending);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized, HttpStatusCode.NotFound)]
    public async Task KeepsAuthorizationFailureWhenNoChannelIsAvailable(
        HttpStatusCode stable,
        HttpStatusCode beta)
    {
        var source = Default with { Beta = true, Token = Token };
        var first = _requests.Expect("stable/update.json", [], Token);
        first.StatusCode = stable;
        var second = _requests.Expect("beta/update.json", [], Token);
        second.StatusCode = beta;
        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => _feed.ReadAsync(source, CancellationToken.None)).ConfigureAwait(false);
        Assert.Equal(stable, error.StatusCode);
        Assert.DoesNotContain(Token, error.Message);
        Assert.Empty(_requests.Pending);
    }

    [Theory]
    [InlineData("variant", Stable)]
    [InlineData("null-file", Stable)]
    [InlineData("duplicate", Stable)]
    [InlineData("malformed-json", Stable)]
    [InlineData("null-sha256", Stable)]
    [InlineData("path", Stable)]
    [InlineData(null, Beta)]
    [InlineData(null, "v2.0.9.0")]
    public async Task RejectsInvalidManifestAndTag(string? problem, string tag)
    {
        var release = new Fixture(Stable, problem);
        var data = release.Manifest;
        if (problem == "path")
        {
            var json = Encoding.UTF8.GetString(data);
            var changed = json.Replace(Installer, "../secret", StringComparison.Ordinal);
            data = Encoding.UTF8.GetBytes(changed);
        }

        _requests.Expect("stable/update.json", data, tag: tag);
        await Assert.ThrowsAsync<InvalidDataException>(() => _feed.ReadAsync(Default, CancellationToken.None)).ConfigureAwait(false);
        Assert.Empty(_requests.Pending);
    }

    [Theory]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task DoesNotFollowRedirectsOrExposeCredentialsOnError(HttpStatusCode status)
    {
        var source = Default with { Token = Token };
        var response = _requests.Expect("stable/update.json", [], Token);
        response.StatusCode = status;
        response.ReasonPhrase = Token;
        response.Headers.Location = new Uri("https://other.example/download");
        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => _feed.ReadAsync(source, CancellationToken.None)).ConfigureAwait(false);
        Assert.Equal(status, error.StatusCode);
        Assert.DoesNotContain(Token, error.Message);
        Assert.DoesNotContain("PrivatePath", error.Message);
        var text = source.ToString();
        Assert.DoesNotContain("PrivatePath", text);
        Assert.Empty(_requests.Pending);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifiesInstallerSizeDigestAndOffer(bool truncate)
    {
        var release = new Fixture(Stable);
        var source = Default with { Token = Token };
        _requests.Expect("stable/update.json", release.Manifest, Token);
        var offer = await _feed.ReadAsync(source, CancellationToken.None).ConfigureAwait(false);
        var item = Assert.Single(offer.Items);
        var forged = item with { Id = Stable + ":../forged.exe" };
        using var buffer = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(
            () => _feed.DownloadAsync(offer.ServerId, forged, buffer, CancellationToken.None)).ConfigureAwait(false);
        var corrupted = truncate ? release.Bytes[..^1] : release.Bytes;
        corrupted[0] = 0;
        _requests.Expect("stable/" + Installer, corrupted, Token);
        await Assert.ThrowsAsync<InvalidDataException>(
            () => _feed.DownloadAsync(offer.ServerId, item, buffer, CancellationToken.None)).ConfigureAwait(false);
        Assert.Empty(_requests.Pending);
    }

    [Fact]
    public async Task PrivateMirrorRequiresReadTokenOnManifestAndInstaller()
    {
        var folder = Directory.CreateTempSubdirectory("amneziageo-private-mirror-");
        try
        {
            var ct = CancellationToken.None;
            var store = new ReleaseStore(folder.FullName);
            var fixture = await PrepareMirrorAsync(store, Token).ConfigureAwait(false);
            using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
            var handler = new Bridge(store, services);
            using var client = new HttpClient(handler);
            var feed = new ServerReleaseFeed(client);
            var source = new GitHubReleaseSource("https://mirror.example/feed", true, false) { Kind = "server" };
            var denied = await Assert.ThrowsAsync<HttpRequestException>(() => feed.ReadAsync(source, ct)).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            var authorized = source with { Token = Token };
            var catalog = await feed.ReadAsync(authorized, ct).ConfigureAwait(false);
            var item = Assert.Single(catalog.Items);
            using var output = new MemoryStream();
            await feed.DownloadAsync(catalog.ServerId, item, output, ct).ConfigureAwait(false);
            var result = output.ToArray();
            Assert.Equal(fixture.Bytes, result);

            var rotated = new string('f', 64);
            store.SetDownloadTokenHash(rotated);
            var revoked = await Assert.ThrowsAsync<HttpRequestException>(() =>
                feed.DownloadAsync(catalog.ServerId, item, output, ct)).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    internal static async Task<Fixture> PrepareMirrorAsync(
        ReleaseStore store,
        string token)
    {
        var ct = CancellationToken.None;
        var fixture = new Fixture(Stable);
        await store.CreateAsync("2.0.10.0", "stable", "", ct).ConfigureAwait(false);
        using var input = new MemoryStream(fixture.Bytes);
        await store.PutFileAsync(Stable, Installer, input, null, ct).ConfigureAwait(false);
        var data = Encoding.ASCII.GetBytes(token);
        var sha256 = SHA256.HashData(data);
        var hash = Convert.ToHexStringLower(sha256);
        store.SetDownloadTokenHash(hash);
        return fixture;
    }

    internal sealed class Bridge : HttpMessageHandler
    {
        private readonly ReleaseStore _store;
        private readonly IServiceProvider _services;

        /// <summary>
        /// ctor
        /// </summary>
        internal Bridge(ReleaseStore store, IServiceProvider services)
        {
            _store = store;
            _services = services;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var context = new DefaultHttpContext { RequestServices = _services, RequestAborted = cancellationToken };
            context.Request.Method = request.Method.Method;
            context.Request.Path = request.RequestUri!.AbsolutePath;
            context.Request.Headers.Authorization = request.Headers.Authorization?.ToString();
            using var buffer = new MemoryStream();
            context.Response.Body = buffer;
            var served = await UpdateApi.TryDownloadAsync(context, "/feed", _store).ConfigureAwait(false);
            Assert.True(served);
            var policy = context.Response.Headers.CacheControl.ToString();
            Assert.Equal("private, no-store", policy);
            var code = (HttpStatusCode)context.Response.StatusCode;
            var bytes = buffer.ToArray();
            var content = new ByteArrayContent(bytes);
            var reply = new HttpResponseMessage(code) { Content = content };
            if (context.Request.Path.Value!.EndsWith("update.json", StringComparison.Ordinal) && code == HttpStatusCode.OK)
            {
                const string key = "X-AmneziaGeo-Release-Tag";
                var tag = context.Response.Headers[key].ToString();
                Assert.Equal(Stable, tag);
                reply.Headers.Add(key, tag);
            }

            return reply;
        }
    }

    private sealed class Requests : HttpMessageHandler
    {
        internal Queue<(string Url, string? Token, HttpResponseMessage Reply)> Pending { get; } = new();

        internal HttpResponseMessage Expect(
            string suffix,
            byte[] data,
            string? token = null,
            string? tag = null)
        {
            var content = new ByteArrayContent(data);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            if (tag is not null)
            {
                response.Headers.Add("X-AmneziaGeo-Release-Tag", tag);
            }

            var url = $"{Root}/{suffix}";
            var step = (url, token, response);
            Pending.Enqueue(step);
            return response;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (url, token, response) = Pending.Dequeue();
            Assert.Equal(url, request.RequestUri?.AbsoluteUri);
            if (token is null)
            {
                Assert.Null(request.Headers.Authorization);
            }
            else
            {
                Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
                Assert.Equal(token, request.Headers.Authorization?.Parameter);
            }

            return Task.FromResult(response);
        }
    }
}
