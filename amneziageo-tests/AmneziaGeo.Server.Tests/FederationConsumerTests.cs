using System.Text;
using System.Text.Json;
using AmneziaGeo.Server.Api.Dns;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Traffic;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public sealed partial class FederationNodesTests
{
    [Theory]
    [InlineData("send", false)]
    [InlineData("receive", false)]
    [InlineData("both", false)]
    [InlineData("send", true)]
    [InlineData("receive", true)]
    [InlineData("both", true)]
    public async Task OnlyConsumersPollEvenAfterUpgradingManualLinks(string direction, bool legacy)
    {
        var ct = TestContext.Current.CancellationToken;
        using var infobar = new Node("infobar", "subscriptions");
        using var panel = new Node("panel", "subscriptions");
        await PairNodesAsync(infobar, panel, [new("subscriptions", direction)], ct).ConfigureAwait(false);
        if (legacy)
        {
            await SetManualModeAsync(infobar, panel, ct).ConfigureAwait(false);
            await SetManualModeAsync(panel, infobar, ct).ConfigureAwait(false);
        }

        await PollAsync(infobar, ct).ConfigureAwait(false);
        await PollAsync(panel, ct).ConfigureAwait(false);
        var calls = new[] { "check", "sync", "replicate-v4" };
        Assert.Equal(direction == "send" ? [] : calls, infobar.Calls);
        Assert.Equal(direction == "receive" ? [] : calls, panel.Calls);
        await AssertDirectionAsync(infobar, panel, direction != "send").ConfigureAwait(false);
        await AssertDirectionAsync(panel, infobar, direction != "receive").ConfigureAwait(false);

        async Task AssertDirectionAsync(Node current, Node other, bool receives)
        {
            var state = (await current.Store.FindExchangeAsync(other.Id, ct).ConfigureAwait(false))!;
            var peer = current.Sync.Answer(state);
            Assert.Equal("online", peer.Link.Status);
            Assert.NotNull(peer.Link.CheckedAt);
            var role = Assert.Single(peer.Policy.Roles);
            Assert.Equal(receives, role.ReceiveCatalog);
            Assert.Equal(receives, role.ReceiveReplicas);
            Assert.Equal(receives, role.ServeReplicas);
            Assert.False(role.Own);
            Assert.Equal(receives, peer.Exchange.Catalogs.Any());
            var service = Assert.Single(peer.Services);
            Assert.Null(service.Error);
            Assert.NotNull(service.LastSuccessAt);
            if (receives)
            {
                Assert.Equal(0, service.Subscriptions);
                Assert.Equal(0, service.Profiles);
            }
        }
    }

    [Fact]
    public async Task MixedRolesPollOnlyForTheirIncomingServicesAndResumeOnEnable()
    {
        var ct = TestContext.Current.CancellationToken;
        using var infobar = new Node("infobar", "subscriptions", "proxy");
        using var panel = new Node("panel", "subscriptions", "proxy");
        await PairNodesAsync(infobar, panel, [new("subscriptions", "send"), new("proxy", "receive")], ct)
            .ConfigureAwait(false);
        await PollAsync(infobar, ct).ConfigureAwait(false);
        await PollAsync(panel, ct).ConfigureAwait(false);
        Assert.Equal(["check", "sync"], infobar.Calls);
        Assert.Equal(["check", "sync", "replicate-v4"], panel.Calls);
        var source = (await infobar.Store.FindExchangeAsync(panel.Id, ct).ConfigureAwait(false))!;
        var target = (await panel.Store.FindExchangeAsync(infobar.Id, ct).ConfigureAwait(false))!;
        Assert.Equal("proxy", Assert.Single(infobar.Sync.Answer(source).Exchange.Catalogs).Role);
        Assert.Equal("subscriptions", Assert.Single(panel.Sync.Answer(target).Exchange.Catalogs).Role);
        Assert.False(source.Policy.Roles.Single(role => role.Role == "subscriptions").ServeReplicas);

        Assert.True(await panel.Store.SetEnabledAsync(infobar.Id, target.Peer.PairedUtc, false, ct).ConfigureAwait(false));
        await PollAsync(panel, ct).ConfigureAwait(false);
        Assert.Empty(panel.Calls);
        Assert.True(await panel.Store.SetEnabledAsync(infobar.Id, target.Peer.PairedUtc, true, ct).ConfigureAwait(false));
        await PollAsync(panel, ct).ConfigureAwait(false);
        Assert.Equal(["check", "sync", "replicate-v4"], panel.Calls);
        var restored = (await panel.Store.FindExchangeAsync(infobar.Id, ct).ConfigureAwait(false))!;
        Assert.Equal("online", restored.Link.Status);
        Assert.Equal(target.Policy.Roles, restored.Policy.Roles);
    }

    [Fact]
    public async Task AProviderWaitsForRecentChecksAndKeepsIntentionalCatalogRestrictions()
    {
        var ct = TestContext.Current.CancellationToken;
        using var infobar = new Node("infobar", "proxy", "updates");
        using var panel = new Node("panel", "proxy", "updates");
        await PairNodesAsync(infobar, panel, [new("proxy", "send"), new("updates", "send")], ct).ConfigureAwait(false);
        Assert.True(await infobar.UpdateAsync(role => role.Role == "proxy"
            ? role with { SendCatalog = false, PublishToClients = false } : role, ct).ConfigureAwait(false));
        var target = await infobar.Store.ProbeTargetAsync(panel.Id, ct).ConfigureAwait(false);
        Assert.True(await infobar.Store.SaveCheckAsync(target!, "online", DateTimeOffset.UtcNow.AddMinutes(-3), ct)
            .ConfigureAwait(false));
        var previous = (await infobar.Store.FindExchangeAsync(panel.Id, ct).ConfigureAwait(false))!;
        Assert.Equal("stale", previous.Link.Status);
        Assert.NotNull(previous.Link.CheckedAt);
        await PollAsync(infobar, ct).ConfigureAwait(false);
        Assert.Empty(infobar.Calls);
        await PollAsync(panel, ct).ConfigureAwait(false);
        var state = (await infobar.Store.FindExchangeAsync(panel.Id, ct).ConfigureAwait(false))!;
        Assert.Equal("online", state.Link.Status);
        var service = infobar.Sync.Answer(state).Services.Single(item => item.Role == "proxy");
        Assert.Null(service.Error);
        Assert.Null(service.LastSuccessAt);
    }

    [Fact]
    public async Task UnavailableServiceKeepsItsLastSuccessWhileOtherRolesRefresh()
    {
        var ct = TestContext.Current.CancellationToken;
        using var infobar = new Node("infobar", "updates", "proxy");
        using var panel = new Node("panel", "updates", "proxy");
        await PairNodesAsync(infobar, panel, [new("updates", "send"), new("proxy", "send")], ct)
            .ConfigureAwait(false);
        var original = await CheckWithUpdatesAsync(panel, infobar, ct).ConfigureAwait(false);
        var success = original.Services.Single(service => service.Role == "proxy").LastSuccessAt;
        Assert.NotNull(success);
        infobar.Installed = ["updates"];
        var partial = await CheckWithUpdatesAsync(panel, infobar, ct).ConfigureAwait(false);
        var failed = partial.Services.Single(service => service.Role == "proxy");
        Assert.Equal("service-unavailable", failed.Error);
        Assert.Equal(success, failed.LastSuccessAt);
        infobar.Installed = ["updates", "proxy"];
        var recovered = await CheckWithUpdatesAsync(panel, infobar, ct).ConfigureAwait(false);
        Assert.All(recovered.Services, service => Assert.Null(service.Error));
    }

    [Fact]
    public async Task OneCheckReportsOnlyDeliveredSubscriptionsAndIsolatesReplicaFailures()
    {
        var ct = TestContext.Current.CancellationToken;
        using var infobar = new Node("infobar", "subscriptions", "updates");
        using var panel = new Node("panel", "subscriptions", "updates");
        await PairNodesAsync(infobar, panel, [new("subscriptions", "send"), new("updates", "send")], ct)
            .ConfigureAwait(false);
        await SetManualModeAsync(panel, infobar, ct).ConfigureAwait(false);
        var db = infobar.Database;
        var configs = new ConfigStore(db);
        var clients = new ClientStore(db);
        var ledger = new TrafficLedger();
        var feed = new SubscriptionFeed(clients, configs, new TemplateStore(db), ledger, new DnsStore(db),
            new DnsState(), new DnsHolders(), new PanelStore(db));
        infobar.ReplicaSource = new FederationReplicaFeeds(infobar.Store, clients, configs,
            new SubscriptionState { Current = new SubscriptionSettings { IsEnabled = true } }, feed, ledger);
        var draft = ConfigDefaults.Fresh("awg0") with { Host = "vpn.example.test" };
        var endpoint = (await configs.AddAsync(draft, ct).ConfigureAwait(false)).Record!;
        var first = (await clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "first"), ct).ConfigureAwait(false)).Record!;
        var sibling = ClientDefaults.Fresh(endpoint.Id, "second") with { SubscriptionId = first.SubscriptionId };
        var second = (await clients.AddAsync(sibling, ct).ConfigureAwait(false)).Record!;
        var ignored = (await clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "ignored"), ct).ConfigureAwait(false)).Record!;
        var initial = (await panel.Store.FindExchangeAsync(infobar.Id, ct).ConfigureAwait(false))!;
        var pending = panel.Sync.Answer(initial).Services.Single(service => service.Role == "subscriptions");
        Assert.Null(pending.Subscriptions);
        Assert.Null(pending.Profiles);

        panel.FailReplicas = true;
        var failed = await CheckSubscriptionAsync().ConfigureAwait(false);
        Assert.Equal("replica-failed", failed.Error);
        Assert.Null(failed.LastSuccessAt);
        Assert.Null(failed.Subscriptions);
        Assert.Null(failed.Profiles);
        panel.FailReplicas = false;
        var empty = await CheckSubscriptionAsync().ConfigureAwait(false);
        Assert.Null(empty.Error);
        Assert.NotNull(empty.LastSuccessAt);
        Assert.Equal(0, empty.Subscriptions);
        Assert.Equal(0, empty.Profiles);

        var link = initial.Credentials!.LinkId;
        var version = FederationStore.ReplicaGroupVersion(first.SubscriptionId, [first.Id, second.Id]);
        var grants = await infobar.Store.SetReplicaSelectionsAsync(panel.Id, link, [], [],
            [new(first.Id, null, version)], [], ct, publicOnly: true).ConfigureAwait(false);
        var group = Assert.Single(grants!.Groups);
        var received = await CheckSubscriptionAsync().ConfigureAwait(false);
        Assert.Null(received.Error);
        Assert.NotNull(received.LastSuccessAt);
        Assert.Equal(1, received.Subscriptions);
        Assert.Equal(2, received.Profiles);
        var publicCopy = await ReadSubscriptionAsync(panel, group.Token, ct).ConfigureAwait(false);
        Assert.Equal(200, publicCopy.Status);
        Assert.DoesNotContain("private", publicCopy.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(first.PrivateKey, publicCopy.Body, StringComparison.Ordinal);
        Assert.DoesNotContain(second.PrivateKey, publicCopy.Body, StringComparison.Ordinal);
        var response = JsonSerializer.Deserialize<FederationPublicAnswer>(publicCopy.Body, FederationProtocol.Json)!;
        Assert.Equal(new[] { first.Id, second.Id }, response.Profiles.Select(item => item.MemberId).Order());
        Assert.Equal(404, (await ReadSubscriptionAsync(panel, group.Token, ct, ignored.Id).ConfigureAwait(false)).Status);
        Assert.Equal(404, (await ReadSubscriptionAsync(panel, group.Token, ct, full: true).ConfigureAwait(false)).Status);
        Assert.Equal(0, await panel.Database.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM FederationReplicas")
            .SingleAsync(ct).ConfigureAwait(false));

        panel.FailReplicas = true;
        var broken = await CheckSubscriptionAsync().ConfigureAwait(false);
        Assert.Equal("replica-failed", broken.Error);
        Assert.Equal(received.LastSuccessAt, broken.LastSuccessAt);
        infobar.FailReplicas = true;
        await infobar.RefreshAsync(ct).ConfigureAwait(false);
        var metadata = (await panel.Store.FindExchangeAsync(infobar.Id, ct).ConfigureAwait(false))!;
        Assert.Equal(broken, panel.Sync.Answer(metadata).Services.Single(service => service.Role == "subscriptions"));
        infobar.FailReplicas = false;
        panel.FailReplicas = false;
        Assert.NotNull(await infobar.Store.SetReplicaSelectionsAsync(panel.Id, link, [], [], [], [group.Id], ct, publicOnly: true)
            .ConfigureAwait(false));
        var cleared = await CheckSubscriptionAsync().ConfigureAwait(false);
        Assert.Null(cleared.Error);
        Assert.Equal(0, cleared.Subscriptions);
        Assert.Equal(0, cleared.Profiles);
        Assert.Equal(404, (await ReadSubscriptionAsync(panel, group.Token, ct).ConfigureAwait(false)).Status);

        static FederationRolePolicy Own(FederationRolePolicy role) =>
            role.Role == "subscriptions" ? role with { Own = true } : role;
        Assert.True(await infobar.UpdateAsync(Own, ct).ConfigureAwait(false));
        Assert.True(await panel.UpdateAsync(Own, ct).ConfigureAwait(false));
        var owned = await CheckSubscriptionAsync().ConfigureAwait(false);
        Assert.Null(owned.Error);
        Assert.Equal(0, owned.Subscriptions);
        Assert.Equal(0, owned.Profiles);

        async Task<FederationServiceResult> CheckSubscriptionAsync()
        {
            var peer = await CheckWithUpdatesAsync(panel, infobar, ct).ConfigureAwait(false);
            return peer.Services.Single(service => service.Role == "subscriptions");
        }
    }

    private static async Task PairNodesAsync(Node provider, Node consumer, FederationRole[] roles, CancellationToken ct)
    {
        await ConnectAsync(provider, consumer, ct).ConfigureAwait(false);
        var offer = await provider.Pairing.InviteAsync(new(provider.Address, roles), ct).ConfigureAwait(false);
        var request = new FederationPairRequest(offer.Data!.Invitation, consumer.Address, FederationProtocol.Invert(roles));
        var link = await consumer.Pairing.PairAsync(request, ct, requireSigning: true).ConfigureAwait(false);
        Assert.Equal(200, link.Status);
    }

    private static async Task SetManualModeAsync(Node node, Node other, CancellationToken ct)
    {
        var state = (await node.Store.FindExchangeAsync(other.Id, ct).ConfigureAwait(false))!;
        var old = state.Policy.Roles.Select(role => role with
        {
            ReceiveCatalog = false,
            ReceiveReplicas = false,
            ServeReplicas = false,
        });
        var json = JsonSerializer.Serialize(old, FederationProtocol.Json);
        var changed = await node.Database.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE FederationPeers SET AutomaticRefresh = 0, PolicyJson = {json} WHERE Id = {other.Id}", ct)
            .ConfigureAwait(false);
        Assert.Equal(1, changed);
    }

    private static async Task PollAsync(Node node, CancellationToken ct)
    {
        node.Calls.Clear();
        using var services = new ServiceCollection().AddSingleton(node.Store).AddSingleton(node.Sync)
            .AddSingleton(node.Check).BuildServiceProvider();
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        using var checks = new FederationCheckWorker(scopes, TimeProvider.System, NullLogger<FederationCheckWorker>.Instance);
        using var exchanges = new FederationWorker(scopes, new FederationOperations(), TimeProvider.System,
            NullLogger<FederationWorker>.Instance);
        await checks.RefreshDueAsync(ct).ConfigureAwait(false);
        await exchanges.RefreshDueAsync(ct).ConfigureAwait(false);
        TestContext.Current.TestOutputHelper?.WriteLine($"{node.Address} {string.Join(", ", node.Calls)}");
    }

    private static async Task<FederationPeerAnswer> CheckWithUpdatesAsync(Node panel, Node infobar, CancellationToken ct)
    {
        panel.Calls.Clear();
        var initial = (await panel.Store.FindExchangeAsync(infobar.Id, ct).ConfigureAwait(false))!;
        var state = await panel.Sync.CheckAndRefreshAsync(infobar.Id, panel.Check, ct).ConfigureAwait(false);
        var expected = initial.Policy.Roles.Any(role => role.ReceiveReplicas)
            ? new[] { "check", "sync", "replicate-v4" } : ["check", "sync"];
        Assert.Equal(expected, panel.Calls);
        var peer = panel.Sync.Answer(state!);
        Assert.Equal("online", peer.Link.Status);
        Assert.Equal(initial.Policy.Roles, peer.Policy.Roles);
        Assert.Equal(initial.Policy.Revision, peer.Policy.Revision);
        Assert.Equal(2, peer.Exchange.Catalogs.Length);
        var updates = peer.Services.Single(service => service.Role == "updates");
        Assert.Null(updates.Error);
        Assert.NotNull(updates.LastSuccessAt);
        return peer;
    }

    private static async Task<(int Status, string Body)> ReadSubscriptionAsync(Node node, string token, CancellationToken ct,
        long? memberId = null, bool full = false)
    {
        using var services = new ServiceCollection().AddLogging().AddSingleton<IFederationAvailability>(node).BuildServiceProvider();
        using var body = new MemoryStream();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Scheme = "https";
        http.Request.Method = "GET";
        http.Response.Body = body;
        var settings = new SubscriptionSettings { IsEnabled = true };
        if (full)
        {
            await FederationReplicaDelivery.WriteSubscriptionAsync(http, token, node.Store, node.Protection, settings,
                TimeProvider.System, ct).ConfigureAwait(false);
        }
        else
        {
            await FederationReplicaDelivery.WritePublicAsync(http, token, node.Store, node.Protection, settings,
                TimeProvider.System, "subscriptions", ct, memberId).ConfigureAwait(false);
        }

        return (http.Response.StatusCode, Encoding.UTF8.GetString(body.ToArray()));
    }
}
