using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AmneziaGeo.Server.Api.ClientUpdates;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Updates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AmneziaGeo.Server.Tests;

public sealed partial class ReleaseSyncApiTests
{
    [Theory]
    [InlineData(ClientUpdateDefaults.Own, "")]
    [InlineData(ClientUpdateDefaults.Address, "https://mirror.example/feed")]
    public async Task ChangingManagementTokenPreservesDownloadProtection(string source, string address)
    {
        const string endpoint = "/api/client-updates";
        using var bench = new Bench();
        var store = new ClientUpdateStore(bench.Db);
        var admin = UpdateToken.Make();
        var reader = UpdateToken.Make();
        var settings = new ClientUpdateSettings
        {
            IsEnabled = true, Directory = _folder.FullName, Path = "feed", Token = admin,
        };
        await store.SaveAsync(settings, default).ConfigureAwait(false);
        var app = await PanelAsync(bench).ConfigureAwait(false);
        await using (app.ConfigureAwait(false))
        {
            using var api = Client(app);
            var password = new ReleaseSyncSetting(false, DownloadToken: reader);
            using var secured = await api.PutAsJsonAsync(Sync, password).ConfigureAwait(false);
            secured.EnsureSuccessStatusCode();

            var request = new ClientUpdateRequest(true, source, address, reader, settings.Directory, 0, "feed", true);
            using var denied = await api.PutAsJsonAsync(endpoint, request).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
            var problem = await denied.Content.ReadAsStringAsync().ConfigureAwait(false);
            Assert.Contains("updates-download-token", problem, StringComparison.Ordinal);
            Assert.DoesNotContain(reader, problem, StringComparison.Ordinal);
            var state = app.Services.GetRequiredService<ClientUpdateState>();
            var held = await store.ReadAsync(default).ConfigureAwait(false);
            Assert.Equal(admin, held.Token);
            Assert.Equal(admin, state.Current.Token);
            Assert.NotNull(held.DownloadTokenHash);
            Assert.True(state.Store?.HasDownloadToken);

            var rotated = UpdateToken.Make();
            var valid = request with { Source = settings.Source, Address = "", Token = rotated };
            using var changed = await api.PutAsJsonAsync(endpoint, valid).ConfigureAwait(false);
            changed.EnsureSuccessStatusCode();
            var saved = await store.ReadAsync(default).ConfigureAwait(false);
            Assert.Equal(rotated, saved.Token);
            Assert.Equal(held.DownloadTokenHash, saved.DownloadTokenHash);
            Assert.Equal(rotated, state.Current.Token);
            Assert.NotNull(state.Store);
            await AssertProtectedAsync(state.Store, app.Services, reader).ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task StandaloneRejectsManagementTokenMatchingSavedDownloadTokenAtStartup()
    {
        const string prefix = "/feed";
        const string path = prefix + "/sync";
        var admin = UpdateToken.Make();
        var reader = UpdateToken.Make();
        var release = new ReleaseStore(_folder.FullName);
        var first = await CreateServerAsync(release).ConfigureAwait(false);
        await using (first.ConfigureAwait(false))
        {
            first.MapStandaloneReleaseSync(prefix, admin);
            await first.StartAsync().ConfigureAwait(false);
            using var api = Client(first);
            api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admin);
            var invalid = new ReleaseSyncSetting(false, DownloadToken: admin);
            using var denied = await api.PutAsJsonAsync(path, invalid).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
            var valid = new ReleaseSyncSetting(false, DownloadToken: reader);
            using var saved = await api.PutAsJsonAsync(path, valid).ConfigureAwait(false);
            saved.EnsureSuccessStatusCode();
            await first.StopAsync().ConfigureAwait(false);
        }

        var restored = new ReleaseStore(_folder.FullName);
        var app = await CreateServerAsync(restored).ConfigureAwait(false);
        await using (app.ConfigureAwait(false))
        {
            var fault = Assert.Throws<InvalidOperationException>(() => app.MapStandaloneReleaseSync(prefix, reader));
            Assert.DoesNotContain(reader, fault.Message, StringComparison.Ordinal);
            var next = UpdateToken.Make();
            app.MapStandaloneReleaseSync(prefix, next);
            await app.StartAsync().ConfigureAwait(false);
            using var api = Client(app);
            api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reader);
            using var denied = await api.GetAsync(path).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", next);
            using var allowed = await api.GetAsync(path).ConfigureAwait(false);
            allowed.EnsureSuccessStatusCode();
            await AssertProtectedAsync(restored, app.Services, reader).ConfigureAwait(false);
            await app.StopAsync().ConfigureAwait(false);
        }

        static async Task<WebApplication> CreateServerAsync(ReleaseStore store)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            await builder.AddStandaloneUpdateFederationAsync(store, default).ConfigureAwait(false);
            return builder.Build();
        }
    }

    private static async Task AssertProtectedAsync(
        ReleaseStore store,
        IServiceProvider services,
        string reader)
    {
        const string manifest = "https://mirror.example/feed/stable/update.json";
        const string tag = "v2.0.10.0";
        const string file = "AmneziaGeo-2.0.10.0-win-x64.exe";
        var fixture = new GitHubReleaseFeedTests.Fixture(tag);
        await store.CreateAsync("2.0.10.0", "stable", "", default).ConfigureAwait(false);
        using var input = new MemoryStream(fixture.Bytes);
        await store.PutFileAsync(tag, file, input, null, default).ConfigureAwait(false);
        var bridge = new ServerReleaseFeedTests.Bridge(store, services);
        using var downloads = new HttpClient(bridge);
        using var anonymous = await downloads.GetAsync(manifest).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        downloads.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reader);
        using var authenticated = await downloads.GetAsync(manifest).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, authenticated.StatusCode);
    }

    [Fact]
    public async Task StandaloneSynchronizesProtectedMirrorAfterRestartWithoutExposingTheToken()
    {
        const string url = "https://mirror.example/feed";
        const string path = "/feed/sync";
        const string file = "AmneziaGeo-2.0.10.0-win-x64.exe";
        var token = UpdateToken.Make();
        var admin = UpdateToken.Make();
        var originDirectory = Path.Combine(_folder.FullName, "origin");
        var origin = new ReleaseStore(originDirectory);
        var fixture = await ServerReleaseFeedTests.PrepareMirrorAsync(origin, token).ConfigureAwait(false);
        var local = new ReleaseStore(_folder.FullName);
        var first = await StartReceiverAsync().ConfigureAwait(false);
        await using (first.ConfigureAwait(false))
        {
            using var client = Client(first);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admin);
            var source = new { url, kind = "server", stable = true, beta = false, token };
            var input = new { automatic = false, github = new[] { source } };
            using var response = await client.PutAsJsonAsync(path, input).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            Assert.DoesNotContain(token, text);
            using var json = JsonDocument.Parse(text);
            var sources = json.RootElement.GetProperty("github");
            var hasToken = sources[0].GetProperty("hasToken").GetBoolean();
            Assert.True(hasToken);
            using var scope = first.Services.CreateScope();
            var settings = scope.ServiceProvider.GetRequiredService<ClientUpdateStore>();
            var saved = await settings.ReadWithSyncAsync(CancellationToken.None).ConfigureAwait(false);
            Assert.NotNull(saved.Sync);
            Assert.DoesNotContain(token, saved.Sync);
            await first.StopAsync().ConfigureAwait(false);
        }

        var restarted = await StartReceiverAsync().ConfigureAwait(false);
        await using (restarted.ConfigureAwait(false))
        {
            using var client = Client(restarted);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", admin);
            var result = await PostAsync(client, path).ConfigureAwait(false);
            Assert.Equal(1, result.Last?.Downloaded);
            var installed = local.Resolve("stable", file);
            Assert.NotNull(installed);
            var bytes = File.ReadAllBytes(installed);
            Assert.Equal(fixture.Bytes, bytes);

            var rotated = new string('f', 64);
            origin.SetDownloadTokenHash(rotated);
            var failed = await PostAsync(client, path).ConfigureAwait(false);
            Assert.NotNull(failed.Last);
            var id = Assert.Single(failed.Last.FailedIds);
            Assert.Equal("mirror.example", id);
            var retained = local.Resolve("stable", file);
            Assert.Equal(installed, retained);
            await restarted.StopAsync().ConfigureAwait(false);
        }

        async Task<WebApplication> StartReceiverAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            await builder.AddStandaloneUpdateFederationAsync(local, default).ConfigureAwait(false);
            builder.Services.AddHttpClient<ServerReleaseFeed>()
                .ConfigurePrimaryHttpMessageHandler(services => new ServerReleaseFeedTests.Bridge(origin, services));
            var app = builder.Build();
            app.MapStandaloneReleaseSync("/feed", admin);
            await app.StartAsync().ConfigureAwait(false);
            return app;
        }
    }
}
