using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AmneziaGeo.Server.Api.ClientUpdates;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Updates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AmneziaGeo.Server.Tests;

public sealed class ReleaseLinkedSourcesTests
{
    private const string Address = "https://mirror.example:8443/secret-path/";
    private const string Both = """[{"role":"updates","direction":"both"},{"role":"subscriptions","direction":"receive"}]""";
    private const string Sending = """[{"role":"updates","direction":"send"}]""";
    private const string Link = "linked-updates";

    [Theory]
    [InlineData("send", false, true)]
    [InlineData("receive", true, false)]
    [InlineData("both", true, true)]
    public async Task PauseAndResumeRespectNegotiatedDirections(
        string direction,
        bool receive,
        bool send)
    {
        var ct = TestContext.Current.CancellationToken;
        using var bench = CreateBench();
        var store = bench.Services.GetRequiredService<FederationStore>();
        var sources = bench.Services.GetRequiredService<ReleaseLinkedSources>();
        var roles = new[] { new { role = "updates", direction } };
        var json = JsonSerializer.Serialize(roles);
        var id = await LinkAsync(store, json, ct).ConfigureAwait(false);
        var expected = new ReleaseLinkedSource(id, "https://mirror.example:8443", receive, send, true);
        var initial = await sources.ListAsync(ct).ConfigureAwait(false);
        var first = Assert.Single(initial);
        Assert.Equal(expected, first);

        var paused = await sources.ChangeAsync(id, false, false, ct).ConfigureAwait(false);
        Assert.Null(paused);
        var after = await sources.ListAsync(ct).ConfigureAwait(false);
        var inactive = expected with { Enabled = false };
        var stopped = Assert.Single(after);
        Assert.Equal(inactive, stopped);
        var state = await store.FindExchangeAsync(id, ct).ConfigureAwait(false);
        Assert.NotNull(state);
        Assert.True(state.Link.Enabled);
        var role = Assert.Single(state.Policy.Roles);
        Assert.False(role.SendCatalog);
        Assert.False(role.ReceiveCatalog);

        var restored = await sources.ChangeAsync(id, true, false, ct).ConfigureAwait(false);
        Assert.Null(restored);
        var final = await sources.ListAsync(ct).ConfigureAwait(false);
        var restoredSource = Assert.Single(final);
        Assert.Equal(expected, restoredSource);
        var count = await bench.Db.AuditEntries.CountAsync(row => row.Action == "federation.policy", ct).ConfigureAwait(false);
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task RemovingUpdatesPreservesOtherCatalogsAndRequiresExplicitReactivation()
    {
        var ct = TestContext.Current.CancellationToken;
        using var bench = CreateBench();
        var store = bench.Services.GetRequiredService<FederationStore>();
        var sources = bench.Services.GetRequiredService<ReleaseLinkedSources>();
        var id = await LinkAsync(store, Both, ct).ConfigureAwait(false);
        var paired = await store.FindExchangeAsync(id, ct).ConfigureAwait(false);
        Assert.NotNull(paired);
        var subscription = paired.Policy.Roles.Single(role => role.Role == "subscriptions");
        var update = paired.Policy.Roles.Single(role => role.Role == "updates");
        var receiveOnly = update with { SendCatalog = false };
        var partial = paired.Policy with { Roles = [receiveOnly, subscription] };
        var saved = await store.SetPeerPolicyAsync(id, Link, partial, ct).ConfigureAwait(false);
        Assert.True(saved);

        var paused = await sources.ChangeAsync(id, false, false, ct).ConfigureAwait(false);
        Assert.Null(paused);
        var resumed = await sources.ChangeAsync(id, true, false, ct).ConfigureAwait(false);
        Assert.Null(resumed);
        var active = await store.FindExchangeAsync(id, ct).ConfigureAwait(false);
        Assert.NotNull(active);
        var role = active.Policy.Roles.Single(item => item.Role == "updates");
        Assert.False(role.SendCatalog);
        Assert.True(role.ReceiveCatalog);
        const string catalogs = """[{"role":"updates","items":[]},{"role":"subscriptions","items":[]}]""";
        var now = bench.Clock.GetUtcNow();
        var received = await store.ReceiveExchangeAsync(id, Link, 1, catalogs, now, ct).ConfigureAwait(false);
        Assert.True(received);
        var subscriptions = new FederationServiceResult("subscriptions", now);
        var updates = new FederationServiceResult("updates", now);
        FederationServiceResult[] services = [updates, subscriptions];
        await store.RecordServicesAsync(id, Link, active.Policy.Revision, 1, services, ct).ConfigureAwait(false);

        var removed = await sources.ChangeAsync(id, null, true, ct).ConfigureAwait(false);
        Assert.Null(removed);
        var hidden = await sources.ListAsync(ct).ConfigureAwait(false);
        Assert.Empty(hidden);
        var bypass = await sources.ChangeAsync(id, true, false, ct).ConfigureAwait(false);
        AssertStatus(404, bypass);
        var state = await store.FindExchangeAsync(id, ct).ConfigureAwait(false);
        Assert.NotNull(state);
        Assert.True(state.Link.Enabled);
        Assert.Equal(Both, state.Peer.RolesJson);
        Assert.Equal(Link, state.Credentials?.LinkId);
        Assert.Contains(subscription, state.Policy.Roles);
        var service = Assert.Single(state.Services);
        Assert.Equal(subscriptions, service);
        Assert.Equal("""[{"role":"subscriptions","items":[]}]""", state.ReceivedJson);
        var disabled = state.Policy.Roles.Single(item => item.Role == "updates");
        Assert.False(disabled.SendCatalog);
        Assert.False(disabled.ReceiveCatalog);

        var explicitRole = disabled with { ReceiveEnabled = true };
        var reactivated = state.Policy with { Roles = [subscription, explicitRole] };
        var allowed = await store.SetPeerPolicyAsync(id, Link, reactivated, ct).ConfigureAwait(false);
        Assert.True(allowed);
        var visible = await sources.ListAsync(ct).ConfigureAwait(false);
        var source = Assert.Single(visible);
        Assert.True(source.Enabled);
        Assert.True(source.Receive);
        Assert.False(source.Send);
    }

    [Fact]
    public async Task RoleChangesCannotEnableADisabledPeerOrAddAnUnpairedRole()
    {
        var ct = TestContext.Current.CancellationToken;
        using var bench = CreateBench();
        var store = bench.Services.GetRequiredService<FederationStore>();
        var sources = bench.Services.GetRequiredService<ReleaseLinkedSources>();
        var id = await LinkAsync(store, Both, ct).ConfigureAwait(false);
        var state = await store.FindExchangeAsync(id, ct).ConfigureAwait(false);
        Assert.NotNull(state);
        var disabled = await store.SetEnabledAsync(id, state.Peer.PairedUtc, false, ct).ConfigureAwait(false);
        Assert.True(disabled);
        var rows = await sources.ListAsync(ct).ConfigureAwait(false);
        var row = Assert.Single(rows);
        Assert.False(row.Enabled);
        var activate = await sources.ChangeAsync(id, true, false, ct).ConfigureAwait(false);
        AssertStatus(409, activate);
        var after = await store.FindExchangeAsync(id, ct).ConfigureAwait(false);
        Assert.False(after?.Link.Enabled);
        const string other = """[{"role":"proxy","direction":"send"}]""";
        var proxy = await LinkAsync(store, other, ct).ConfigureAwait(false);
        var invalid = await sources.ChangeAsync(proxy, false, false, ct).ConfigureAwait(false);
        AssertStatus(404, invalid);
        var stillLinked = await store.FindPeerAsync(proxy, ct).ConfigureAwait(false);
        Assert.Equal(other, stillLinked?.RolesJson);
    }

    [Theory]
    [InlineData(Scopes.ManageAccess, true)]
    [InlineData(Scopes.ManageRouting, true)]
    [InlineData(Scopes.ManageClientUpdates, true)]
    [InlineData(Scopes.ManageClients, true)]
    [InlineData(null, false)]
    public async Task PublishedUpdatesRequireFederationRightsAndHttps(string? missing, bool https)
    {
        var ct = TestContext.Current.CancellationToken;
        using var bench = CreateBench(missing, https);
        var store = bench.Services.GetRequiredService<FederationStore>();
        var sources = bench.Services.GetRequiredService<ReleaseLinkedSources>();
        var id = await LinkAsync(store, Sending, ct, publish: true).ConfigureAwait(false);
        var paused = await sources.ChangeAsync(id, false, false, ct).ConfigureAwait(false);
        AssertStatus(403, paused);
        var removed = await sources.ChangeAsync(id, null, true, ct).ConfigureAwait(false);
        AssertStatus(403, removed);
        var state = await store.FindExchangeAsync(id, ct).ConfigureAwait(false);
        Assert.NotNull(state);
        Assert.Equal(0, state.Policy.Revision);
        var role = Assert.Single(state.Policy.Roles);
        Assert.True(role.SendCatalog);
        Assert.True(role.PublishToClients);
    }

    private static Bench CreateBench(string? missing = null, bool https = true)
    {
        var bench = new Bench(configure: services =>
        {
            services.AddClientUpdates();
            services.AddSingleton<FederationOperations>();
            services.AddSingleton<IFederationAvailability, Availability>();
            services.AddSingleton<FederationChanges>();
        });
        var context = new DefaultHttpContext { RequestServices = bench.Services };
        context.Request.Scheme = https ? "https" : "http";
        var scopes = Scopes.All.Where(scope => scope != missing).ToHashSet();
        context.Items["amneziageo.caller"] = new Principal(1, "tester", AuthScheme.Password, 1, scopes);
        var accessor = bench.Services.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = context;
        return bench;
    }

    private static async Task<Guid> LinkAsync(
        FederationStore store,
        string roles,
        CancellationToken ct,
        bool publish = false)
    {
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var link = new FederationCredentials(Link, [1]);
        var saved = await store.AddPeerAsync(id, Address, roles, now, ct, link, publish).ConfigureAwait(false);
        Assert.True(saved);
        return id;
    }

    private static void AssertStatus(int expected, IResult? result)
    {
        var refusal = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
        Assert.Equal(expected, refusal.StatusCode);
    }

    private sealed class Availability : IFederationAvailability
    {
        public Task<string[]> ReadAsync(CancellationToken ct) => Task.FromResult<string[]>(["updates", "subscriptions"]);
    }
}

public sealed partial class ReleaseSyncApiTests
{
    [Fact]
    public async Task StandaloneRestrictsLinkedChangesToManagementAndRejectsSchedulingOutgoingUpdates()
    {
        const string prefix = "/feed";
        const string path = prefix + "/sync/linked";
        const string roles = """[{"role":"updates","direction":"send"}]""";
        var ct = TestContext.Current.CancellationToken;
        var store = new ReleaseStore(_folder.FullName);
        var token = UpdateToken.Make();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await builder.AddStandaloneUpdateFederationAsync(store, ct).ConfigureAwait(false);
        builder.Services.RemoveAll<IHostedService>();
        var app = builder.Build();
        await using (app.ConfigureAwait(false))
        {
            app.MapStandaloneReleaseSync(prefix, token);
            await app.StartAsync(ct).ConfigureAwait(false);
            using var scope = app.Services.CreateScope();
            var links = scope.ServiceProvider.GetRequiredService<FederationStore>();
            var id = Guid.NewGuid();
            var link = new FederationCredentials("test-link", [1]);
            var now = DateTimeOffset.UtcNow;
            var added = await links.AddPeerAsync(id, "https://mirror.example/", roles, now, ct, link).ConfigureAwait(false);
            Assert.True(added);

            using var api = Client(app);
            var key = id.ToString("N");
            var disable = new ReleaseLinkedSetting(key, Enabled: false);
            using var denied = await api.PutAsJsonAsync(path, disable, ct).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var schedule = new ReleaseLinkedSetting(key, Automatic: true);
            using var ignored = await api.PutAsJsonAsync(path, schedule, ct).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Conflict, ignored.StatusCode);
            using var changed = await api.PutAsJsonAsync(path, disable, ct).ConfigureAwait(false);
            changed.EnsureSuccessStatusCode();
            var state = await links.FindExchangeAsync(id, ct).ConfigureAwait(false);
            Assert.NotNull(state);
            Assert.True(state.Link.Enabled);
            var disabled = Assert.Single(state.Policy.Roles);
            Assert.False(disabled.SendCatalog);

            var enable = new ReleaseLinkedSetting(key, Enabled: true);
            using var resumed = await api.PutAsJsonAsync(path, enable, ct).ConfigureAwait(false);
            resumed.EnsureSuccessStatusCode();
            var restored = await links.FindExchangeAsync(id, ct).ConfigureAwait(false);
            Assert.NotNull(restored);
            var active = Assert.Single(restored.Policy.Roles);
            Assert.True(active.SendCatalog);
            Assert.False(active.ReceiveCatalog);
            await app.StopAsync(ct).ConfigureAwait(false);
        }
    }
}
