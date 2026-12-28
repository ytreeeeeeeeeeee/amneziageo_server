using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AmneziaGeo.Server.Api.ClientUpdates;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Updates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Data.Sqlite;

namespace AmneziaGeo.Server.Tests;

public sealed partial class ReleaseSyncApiTests : IDisposable
{
    private const string Sync = "/api/client-updates/sync";
    private const string Official = ReleaseSyncConfiguration.Official;
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("amneziageo-sync-api-");

    private static async Task<ReleaseSyncStatus> AddDefaultAsync(
        HttpClient client,
        string path,
        ReleasePreset preset)
    {
        using var response = await client.PostAsJsonAsync(path, preset).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var status = await response.Content.ReadFromJsonAsync<ReleaseSyncStatus>().ConfigureAwait(false);
        Assert.NotNull(status);
        return status;
    }

    public void Dispose()
    {
        var path = Path.Combine(_folder.FullName, "federation", "exchange.db");
        var options = new StandaloneFederationOptions("updates", true, path);
        using var connection = new SqliteConnection(options.ConnectionString);
        SqliteConnection.ClearPool(connection);
        Pools.ClearUnder(_folder.FullName);
        _folder.Delete(recursive: true);
    }

    [Fact]
    public async Task RemovingAndAddingDefaultsPreservesOtherSourcesAndReleases()
    {
        using var bench = new Bench();
        var store = new ClientUpdateStore(bench.Db);
        var extra = new ClientUpdateSource("https://mirror.example.org/feed/", "");
        var original = new ClientUpdateSettings
        {
            IsEnabled = false,
            Default = false,
            Directory = _folder.FullName,
            Path = "custom",
            Token = UpdateToken.Make(),
            AdditionalSources = [extra],
        };
        var alternate = new GitHubReleaseSource("https://github.com/acme/client", false, true);
        var previous = new ReleaseSyncOptions(false, [alternate]);
        var json = System.Text.Json.JsonSerializer.Serialize(previous);
        await store.SaveAsync(original, default, json).ConfigureAwait(false);

        var app = await PanelAsync(bench).ConfigureAwait(false);
        await using (app.ConfigureAwait(false))
        {
            using var api = Client(app);
            var first = await api.GetFromJsonAsync<ReleaseSyncStatus>(Sync).ConfigureAwait(false);
            Assert.False(first!.Available);
            Assert.NotNull(first.Preset);

            var applied = await AddDefaultAsync(api, Sync + "/defaults", first.Preset).ConfigureAwait(false);
            Assert.True(applied.Available);
            Assert.False(applied.Automatic);
            Assert.Equal(alternate, applied.Github[0]);
            Assert.Equal(2, applied.Github.Length);
            var expected = new GitHubReleaseSource(Official, true, false) { IsDefault = true, Automatic = true };
            Assert.Equal(expected, applied.Github[1]);

            using var repeated = await api.PostAsJsonAsync(Sync + "/defaults", first.Preset).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);
            var local = await store.ReadAsync(default).ConfigureAwait(false);
            Assert.True(local.IsEnabled);
            Assert.True(local.Default);
            Assert.Equal(original.Token, local.Token);
            Assert.Equal(original.Path, local.Path);
            Assert.Equal(original.Directory, local.Directory);
            var release = new ReleaseStore(_folder.FullName);
            await release.CreateAsync("2.0.10.0", "stable", null, default).ConfigureAwait(false);

            var status = await api.GetStringAsync(Sync).ConfigureAwait(false);
            Assert.DoesNotContain(original.Token, status, StringComparison.Ordinal);
            Assert.DoesNotContain(extra.Url, status, StringComparison.Ordinal);
            var update = new ReleaseSyncSetting(false, [alternate]);
            using var changed = await api.PutAsJsonAsync(Sync, update).ConfigureAwait(false);
            changed.EnsureSuccessStatusCode();
        }

        var restarted = await PanelAsync(bench).ConfigureAwait(false);
        await using (restarted.ConfigureAwait(false))
        {
            using var api = Client(restarted);
            var removed = await api.GetFromJsonAsync<ReleaseSyncStatus>(Sync).ConfigureAwait(false);
            Assert.NotNull(removed);
            Assert.True(removed.Available);
            Assert.NotNull(removed.Preset);
            var repository = Assert.Single(removed.Github);
            Assert.Equal(alternate, repository);
            var reapplied = await AddDefaultAsync(api, Sync + "/defaults", removed.Preset).ConfigureAwait(false);
            Assert.Equal(2, reapplied.Github.Length);
            Assert.Equal(alternate, reapplied.Github[0]);
            Assert.True(reapplied.Github[1].IsDefault);
            var saved = await store.ReadAsync(default).ConfigureAwait(false);
            var additional = Assert.Single(saved.AdditionalSources);
            Assert.Equal(extra, additional);
            Assert.Equal(original.Token, saved.Token);
            var release = new ReleaseStore(_folder.FullName);
            var page = release.List(1, 10);
            Assert.Equal(1, page.Total);
        }
    }

    [Fact]
    public async Task UpgradeKeepsAnExistingServerAndItsAdditionalSources()
    {
        using var bench = new Bench();
        var store = new ClientUpdateStore(bench.Db);
        var alternate = new ClientUpdateSource("https://mirror.example.org/feed/", "");
        var original = new ClientUpdateSettings
        {
            IsEnabled = true, Token = UpdateToken.Make(), Path = "custom", AdditionalSources = [alternate],
        };
        await store.SaveAsync(original, default).ConfigureAwait(false);
        var legacy = await LegacyDatabase.FromAsync(bench.Db, "DnsExpiry").ConfigureAwait(false);
        await using (legacy.ConfigureAwait(false))
        {
            await legacy.MigrateAsync().ConfigureAwait(false);
            var upgraded = new ClientUpdateStore(legacy.Db);
            var (held, sync) = await upgraded.ReadWithSyncAsync(default).ConfigureAwait(false);
            Assert.Null(sync);
            var additional = Assert.Single(held.AdditionalSources);
            Assert.Equal(alternate, additional);
            var comparable = held with { AdditionalSources = original.AdditionalSources };
            Assert.Equal(original, comparable);
        }
    }

    [Fact]
    public async Task InvalidEditsDoNotReplaceAnExistingSourceOrDisableTheOldAutomaticFlag()
    {
        using var bench = new Bench();
        var store = new ClientUpdateStore(bench.Db);
        var settings = new ClientUpdateSettings
        {
            IsEnabled = true, Directory = _folder.FullName, Path = "feed", Token = UpdateToken.Make(),
        };
        await store.SaveAsync(settings, default).ConfigureAwait(false);
        var flag = Path.Combine(_folder.FullName, ".federation-auto-sync");
        File.WriteAllText(flag, "");
        var app = await PanelAsync(bench).ConfigureAwait(false);
        await using (app.ConfigureAwait(false))
        {
            using var api = Client(app);
            var first = await api.GetFromJsonAsync<ReleaseSyncStatus>(Sync).ConfigureAwait(false);
            Assert.True(first!.Automatic);
            var valid = new GitHubReleaseSource(Official, true, true);
            var duplicate = valid with { Url = "https://github.com/Ytreeeeeeeeeeee/AmneziaGeo.git/" };
            var credentials = valid with { Url = "https://user:token@github.com/org/client" };
            var empty = valid with { Stable = false, Beta = false };
            var excess = Enumerable.Range(1, 9).Select(i => valid with { Url = $"https://github.com/owner/repo{i}" }).ToArray();
            GitHubReleaseSource[][] cases = [[valid, duplicate], [credentials], [empty], excess, [null!]];
            foreach (var sources in cases)
            {
                var invalid = new ReleaseSyncSetting(false, sources);
                using var result = await api.PutAsJsonAsync(Sync, invalid).ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
            }

            var unchanged = await api.GetFromJsonAsync<ReleaseSyncStatus>(Sync).ConfigureAwait(false);
            Assert.True(unchanged!.Automatic);
            Assert.Empty(unchanged.Github);
            var edit = new ReleaseSyncSetting(false, [duplicate]);
            using var saved = await api.PutAsJsonAsync(Sync, edit).ConfigureAwait(false);
            saved.EnsureSuccessStatusCode();
            var updated = await api.GetFromJsonAsync<ReleaseSyncStatus>(Sync).ConfigureAwait(false);
            Assert.False(updated!.Automatic);
            var source = Assert.Single(updated.Github);
            Assert.Equal(valid, source);
        }
    }

    [Fact]
    public async Task StandaloneAutomaticallyMirrorsWithoutLinksAndRequiresTheAdminToken()
    {
        const string prefix = "/feed";
        const string path = prefix + "/sync";
        var token = UpdateToken.Make();
        var release = new ReleaseStore(_folder.FullName);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await builder.AddStandaloneUpdateFederationAsync(release, default).ConfigureAwait(false);
        var handler = new GitHubReleaseFeedTests.Requests();
        const string tag = "v2.0.10.0";
        var fixture = new GitHubReleaseFeedTests.Fixture(tag);
        var row = fixture.Row();
        handler.Page("https://api.github.com/repos/ytreeeeeeeeeeee/amneziageo/releases?per_page=100", [row]);
        handler.File(fixture.ManifestUrl, fixture.Manifest);
        const string file = "AmneziaGeo-2.0.10.0-win-x64.exe";
        handler.File(Official + "/releases/download/" + tag + "/" + file, fixture.Bytes);
        handler.NotModified();
        builder.Services.AddHttpClient<GitHubReleaseFeed>().ConfigurePrimaryHttpMessageHandler(() => handler);
        var app = builder.Build();
        await using (app.ConfigureAwait(false))
        {
            app.MapStandaloneReleaseSync(prefix, token);
            app.MapFallback("{**path}", async context =>
            {
                await UpdateApi.TryAnswerAsync(context, prefix, release, http => UpdateToken.Holds(http, token)).ConfigureAwait(false);
            });
            await app.StartAsync().ConfigureAwait(false);
            using var admin = Client(app);
            using var client = Client(app);
            using var unauthorized = await client.GetAsync(path).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
            using var rejected = await client.PostAsync(path + "/defaults", null).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
            admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var initial = await admin.GetFromJsonAsync<ReleaseSyncStatus>(path).ConfigureAwait(false);
            Assert.NotNull(initial?.Preset);
            var config = Path.Combine(_folder.FullName, "github-defaults");
            string[] lines = [Official, "both", "manual"];
            File.WriteAllLines(config, lines);
            using var stale = await admin.PostAsJsonAsync(path + "/defaults", initial.Preset).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            var fresh = await admin.GetFromJsonAsync<ReleaseSyncStatus>(path).ConfigureAwait(false);
            Assert.NotNull(fresh?.Preset);
            Assert.False(fresh.Preset.Automatic);
            Assert.True(fresh.Preset.Source.Beta);
            Assert.Empty(fresh.Github);
            File.Delete(config);
            var status = await AddDefaultAsync(admin, path + "/defaults", initial.Preset).ConfigureAwait(false);
            Assert.True(status.Automatic);
            Assert.True(status.Running || status.Last is not null);
            using var timeout = new CancellationTokenSource(15000);
            while (status.Running)
            {
                await Task.Delay(50, timeout.Token).ConfigureAwait(false);
                status = await admin.GetFromJsonAsync<ReleaseSyncStatus>(path, timeout.Token).ConfigureAwait(false);
                Assert.NotNull(status);
            }

            Assert.Equal(1, status.Last?.Downloaded);
            var manifest = await client.GetStringAsync(prefix + "/stable/update.json").ConfigureAwait(false);
            Assert.DoesNotContain("github", manifest, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(token, manifest, StringComparison.Ordinal);
            var again = await PostAsync(admin, path).ConfigureAwait(false);
            Assert.Equal(0, again.Last?.Downloaded);
            Assert.Equal(1, again.Last?.Skipped);
            Assert.Empty(handler.Pending);
            var remove = new ReleaseSyncSetting(false, []);
            using var removed = await admin.PutAsJsonAsync(path, remove).ConfigureAwait(false);
            removed.EnsureSuccessStatusCode();
            var downloadToken = UpdateToken.Make();
            var protect = new ReleaseSyncSetting(false, DownloadToken: downloadToken);
            using var protectedStore = await admin.PutAsJsonAsync(path, protect).ConfigureAwait(false);
            protectedStore.EnsureSuccessStatusCode();
            using var blocked = await client.GetAsync(prefix + "/stable/update.json").ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Unauthorized, blocked.StatusCode);
            using var reader = Client(app);
            reader.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", downloadToken);
            var permitted = await reader.GetStringAsync(prefix + "/stable/update.json").ConfigureAwait(false);
            Assert.Equal(manifest, permitted);
            using var management = await reader.GetAsync(path).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Unauthorized, management.StatusCode);
            var clear = new ReleaseSyncSetting(false, DownloadToken: "");
            using var cleared = await admin.PutAsJsonAsync(path, clear).ConfigureAwait(false);
            cleared.EnsureSuccessStatusCode();
            var privateMode = new ReleaseSyncSetting(false, LinkedOnly: true);
            using var refused = await client.PutAsJsonAsync(path, privateMode).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            using var saved = await admin.PutAsJsonAsync(path, privateMode).ConfigureAwait(false);
            saved.EnsureSuccessStatusCode();
            var restricted = await admin.GetFromJsonAsync<ReleaseSyncStatus>(path).ConfigureAwait(false);
            Assert.NotNull(restricted);
            Assert.True(restricted.LinkedOnly);
            using var index = await client.GetAsync(prefix + "/stable/update.json").ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.NotFound, index.StatusCode);
            using var download = await client.GetAsync(prefix + "/releases/" + tag + "/" + file).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
            using var head = new HttpRequestMessage(HttpMethod.Head, prefix + "/stable/" + file);
            using var probe = await client.SendAsync(head).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.NotFound, probe.StatusCode);
            using var details = await admin.GetAsync(prefix + "/releases/" + tag).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.OK, details.StatusCode);
            var publicMode = privateMode with { LinkedOnly = false };
            using var resumed = await admin.PutAsJsonAsync(path, publicMode).ConfigureAwait(false);
            resumed.EnsureSuccessStatusCode();
            var copy = await client.GetByteArrayAsync(prefix + "/stable/" + file).ConfigureAwait(false);
            Assert.Equal(fixture.Bytes, copy);
            await app.StopAsync().ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task SourceCredentialsStayWithTheirOriginalAddressAndCanBeRemoved()
    {
        using var bench = new Bench();
        var store = new ClientUpdateStore(bench.Db);
        var settings = new ClientUpdateSettings
        {
            IsEnabled = true, Directory = _folder.FullName, Path = "feed", Token = UpdateToken.Make(),
        };
        await store.SaveAsync(settings, default).ConfigureAwait(false);
        var app = await PanelAsync(bench).ConfigureAwait(false);
        await using (app.ConfigureAwait(false))
        {
            using var api = Client(app);
            var secret = UpdateToken.Make();
            var write = new { automatic = false, github = new[] { new { url = Official, stable = true, beta = false, token = secret } } };
            using var response = await api.PutAsJsonAsync(Sync, write).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            Assert.DoesNotContain(secret, body, StringComparison.Ordinal);
            Assert.Contains("\"hasToken\":true", body, StringComparison.Ordinal);
            var saved = await store.ReadWithSyncAsync(default).ConfigureAwait(false);
            Assert.DoesNotContain(secret, saved.Sync, StringComparison.Ordinal);
            var original = new GitHubReleaseSource(Official, true, true);
            var change = new ReleaseSyncSetting(false, [original]);
            using var changed = await api.PutAsJsonAsync(Sync, change).ConfigureAwait(false);
            changed.EnsureSuccessStatusCode();
            var kept = await api.GetStringAsync(Sync).ConfigureAwait(false);
            Assert.Contains("\"hasToken\":true", kept, StringComparison.Ordinal);
            var other = original with { Url = "https://github.com/acme/another" };
            var replace = change with { Github = [other] };
            using var replaced = await api.PutAsJsonAsync(Sync, replace).ConfigureAwait(false);
            replaced.EnsureSuccessStatusCode();
            var moved = await api.GetStringAsync(Sync).ConfigureAwait(false);
            Assert.DoesNotContain("\"hasToken\":true", moved, StringComparison.Ordinal);
            using var added = await api.PutAsJsonAsync(Sync, write).ConfigureAwait(false);
            added.EnsureSuccessStatusCode();
            var clear = new { automatic = false, github = new[] { new { url = Official, stable = true, beta = false, token = "" } } };
            using var cleared = await api.PutAsJsonAsync(Sync, clear).ConfigureAwait(false);
            cleared.EnsureSuccessStatusCode();
            var result = await api.GetStringAsync(Sync).ConfigureAwait(false);
            Assert.DoesNotContain("\"hasToken\":true", result, StringComparison.Ordinal);
            var duplicate = new ReleaseSyncSetting(false, DownloadToken: settings.Token);
            using var denied = await api.PutAsJsonAsync(Sync, duplicate).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
            var password = new ReleaseSyncSetting(false, DownloadToken: secret);
            using var secured = await api.PutAsJsonAsync(Sync, password).ConfigureAwait(false);
            secured.EnsureSuccessStatusCode();
            var visible = await api.GetStringAsync(Sync).ConfigureAwait(false);
            Assert.Contains("\"hasDownloadToken\":true", visible, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, visible, StringComparison.Ordinal);
        }

        var restarted = await PanelAsync(bench).ConfigureAwait(false);
        await using (restarted.ConfigureAwait(false))
        {
            var state = restarted.Services.GetRequiredService<ClientUpdateState>();
            Assert.True(state.Store?.HasDownloadToken);
            using var api = Client(restarted);
            var reset = new ReleaseSyncSetting(false, DownloadToken: "");
            using var saved = await api.PutAsJsonAsync(Sync, reset).ConfigureAwait(false);
            saved.EnsureSuccessStatusCode();
            Assert.False(state.Store?.HasDownloadToken);
        }
    }

    private static async Task<WebApplication> PanelAsync(
        Bench bench,
        HttpMessageHandler? handler = null)
    {
        var catalog = new ReleaseStore(bench.DatabasePath + ".mirror");
        var app = await PlainWireGuardApiTests.CreateAsync(bench,
            configure: panel => panel.MapClientUpdates(),
            services: services =>
            {
                services.AddSingleton(catalog);
                services.AddSingleton<IFederationAvailability, StandaloneUpdateCatalog>();
                services.AddSingleton<IFederationCatalogSource, StandaloneUpdateCatalog>();
                services.AddSingleton<IFederationTransport, FederationTransport>();
                services.AddSingleton<FederationOperations>();
                services.AddSingleton<FederationSignatures>();
                services.AddScoped<FederationSync>();
                if (handler is not null)
                {
                    services.AddHttpClient<GitHubReleaseFeed>().ConfigurePrimaryHttpMessageHandler(() => handler);
                }
            }).ConfigureAwait(false);
        var server = app.Services.GetRequiredService<ClientUpdateServer>();
        await server.StartAsync(default).ConfigureAwait(false);
        return app;
    }

    private static HttpClient Client(WebApplication app)
    {
        var url = app.Urls.Single();
        return new HttpClient { BaseAddress = new Uri(url) };
    }

    private static async Task<ReleaseSyncStatus> PostAsync(HttpClient client, string path)
    {
        using var response = await client.PostAsync(path, null).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var status = await response.Content.ReadFromJsonAsync<ReleaseSyncStatus>().ConfigureAwait(false);
        Assert.NotNull(status);
        return status;
    }
}
