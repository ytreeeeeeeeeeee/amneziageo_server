using System.Net.Http.Json;
using AmneziaGeo.Server.Api.Dns;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Traffic;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

#pragma warning disable xUnit1030

namespace AmneziaGeo.Server.Tests;

public sealed partial class FederationNodesTests
{
    private sealed record SharedSubscription(
        ServerConfig Endpoint,
        TunnelClient First,
        TunnelClient Second,
        FederationReplicaMintedGroup Group,
        ServiceProvider Services);

    private static Task<SharedSubscription> ShareSubscriptionAsync(
        Node source,
        Node receiver,
        CancellationToken ct) =>
        ShareSubscriptionInDirectionAsync(source, receiver, "send", ct);

    private static async Task<SharedSubscription> ShareSubscriptionInDirectionAsync(
        Node source,
        Node receiver,
        string direction,
        CancellationToken ct)
    {
        var outgoing = new FederationRole("subscriptions", direction);
        await PairNodesAsync(source, receiver, [outgoing], ct).ConfigureAwait(false);
        var db = source.Database;
        var configs = new ConfigStore(db);
        var clients = new ClientStore(db);
        var ledger = new TrafficLedger();
        var templates = new TemplateStore(db);
        var dns = new DnsStore(db);
        var state = new DnsState();
        var holders = new DnsHolders();
        var panel = new PanelStore(db);
        var feed = new SubscriptionFeed(clients, configs, templates, ledger, dns, state, holders, panel);
        var subscriptions = new SubscriptionState { Current = new SubscriptionSettings { IsEnabled = true } };
        source.ReplicaSource = new FederationReplicaFeeds(source.Store, clients, configs, subscriptions, feed, ledger);
        var draft = ConfigDefaults.Fresh("awg0") with { Host = "vpn.example.test" };
        var endpoint = (await configs.AddAsync(draft, ct).ConfigureAwait(false)).Record!;
        var anchor = ClientDefaults.Fresh(endpoint.Id, "first");
        var first = (await clients.AddAsync(anchor, ct).ConfigureAwait(false)).Record!;
        var sibling = ClientDefaults.Fresh(endpoint.Id, "second") with { SubscriptionId = first.SubscriptionId };
        var second = (await clients.AddAsync(sibling, ct).ConfigureAwait(false)).Record!;
        var initial = (await source.Store.FindExchangeAsync(receiver.Id, ct).ConfigureAwait(false))!;
        var link = initial.Credentials!.LinkId;
        var version = FederationStore.ReplicaGroupVersion(first.SubscriptionId, [first.Id, second.Id]);
        var selection = new FederationReplicaGroupSelection(first.Id, null, version);
        var grants = await source.Store.SetReplicaSelectionsAsync(receiver.Id, link, [], [],
            [selection], [], ct, publicOnly: true).ConfigureAwait(false);
        var group = Assert.Single(grants!.Groups);
        await PollAsync(receiver, ct).ConfigureAwait(false);
        var services = new ServiceCollection().AddSingleton(source.Changes).AddSingleton(source.Store)
            .AddSingleton(source.Sync).AddSingleton<IFederationAvailability>(source)
            .AddSingleton(ledger).AddSingleton(feed).AddSingleton(configs).AddSingleton(clients).BuildServiceProvider();
        return new SharedSubscription(endpoint, first, second, group, services);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PausingSubscriptionDeliveryKeepsPublicationChoiceForBothProfiles(bool publish)
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", "subscriptions");
        using var receiver = new Node("receiver", "subscriptions");
        var (endpoint, first, second, group, provider) = await ShareSubscriptionAsync(source, receiver, ct).ConfigureAwait(false);
        using var services = provider;
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var feature = new LinkedNodesOffer(scopes, TimeProvider.System, NullLogger<LinkedNodesOffer>.Instance);
        var operations = new FederationOperations();
        var audit = new AuditStore(source.Database);
        if (!publish)
        {
            await SaveAsync(true, false).ConfigureAwait(false);
        }

        await CheckOffersAsync(publish).ConfigureAwait(false);
        await SaveAsync(false, publish).ConfigureAwait(false);
        await CheckOffersAsync(false).ConfigureAwait(false);
        await SaveAsync(true, null).ConfigureAwait(false);
        await CheckOffersAsync(publish).ConfigureAwait(false);
        var copy = await ReadSubscriptionAsync(receiver, group.Token, ct).ConfigureAwait(false);
        Assert.Equal(200, copy.Status);
        Assert.DoesNotContain(first.PrivateKey, copy.Body);
        Assert.DoesNotContain(second.PrivateKey, copy.Body);
        var received = await receiver.Store.FindExchangeAsync(source.Id, ct).ConfigureAwait(false);
        Assert.NotNull(received);
        var answer = receiver.Sync.Answer(received);
        var service = Assert.Single(answer.Services);
        Assert.Equal(1, service.Subscriptions);
        Assert.Equal(2, service.Profiles);

        async Task SaveAsync(bool send, bool? publication)
        {
            var before = await source.Store.FindExchangeAsync(receiver.Id, ct).ConfigureAwait(false);
            Assert.NotNull(before);
            var change = new FederationRolePolicyRequest("subscriptions", send, null, false, null, null, PublishToClients: publication);
            var request = new FederationPolicyRequest(before.Policy.Revision, before.Peer.PairedUtc, null, [change]);
            if (publish)
            {
                var forbidden = await ApplyAsync(request, "https", false).ConfigureAwait(false);
                var insecure = await ApplyAsync(request, "http", true).ConfigureAwait(false);
                Assert.Equal(403, forbidden);
                Assert.Equal(403, insecure);
                var pending = source.Changes.Take();
                Assert.Empty(pending);
            }

            var status = await ApplyAsync(request, "https", true).ConfigureAwait(false);
            Assert.Equal(200, status);
            var after = await source.Store.FindExchangeAsync(receiver.Id, ct).ConfigureAwait(false);
            Assert.NotNull(after);
            var card = source.Sync.Answer(after);
            var role = Assert.Single(card.Policy.Roles);
            Assert.Equal(send, role.SendCatalog);
            Assert.Equal(publish, role.PublishToClients);
            Assert.False(role.Own);
            Assert.False(role.ReceiveCatalog);
            await DispatchAsync(source, ct).ConfigureAwait(false);
            await DispatchAsync(receiver, ct).ConfigureAwait(false);
        }

        async Task<int?> ApplyAsync(
            FederationPolicyRequest request,
            string scheme,
            bool manageClients)
        {
            var http = new DefaultHttpContext { RequestServices = services };
            http.Request.Scheme = scheme;
            var permissions = new HashSet<string> { Scopes.ManageAccess, Scopes.ManageRouting };
            if (manageClients)
            {
                permissions.Add(Scopes.ManageClients);
            }

            http.Items["amneziageo.caller"] = new Principal(1, "operator", AuthScheme.Password, 1, permissions, "operator");
            var result = await FederationEndpoints.UpdatePolicyAsync(receiver.Id, request, http, source.Store,
                source, operations, source.Sync, audit, TimeProvider.System, ct).ConfigureAwait(false);
            var response = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result);
            return response.StatusCode;
        }

        async Task CheckOffersAsync(bool expected)
        {
            foreach (var member in new[] { first, second })
            {
                var http = new DefaultHttpContext();
                var peer = new HelloPeer(member, endpoint, null, http);
                var result = await feature.OfferAsync(peer, ct).ConfigureAwait(false);
                var offer = Assert.IsType<LinkedOffers>(result);
                if (expected)
                {
                    var node = Assert.Single(offer.Catalog.Nodes);
                    var access = Assert.Single(offer.Access.Entries);
                    Assert.Equal(receiver.Id, node.Server);
                    Assert.Equal(receiver.Id, access.Server);
                    Assert.Equal(member.Id, offer.Catalog.Member);
                    Assert.Equal("profile", node.Id);
                    var address = receiver.Address + LinkedProfileAccess.Path;
                    Assert.Equal(address, access.Address);
                }
                else
                {
                    Assert.Empty(offer.Catalog.Nodes);
                    Assert.Empty(offer.Access.Entries);
                }
            }
        }
    }

    [Fact]
    public async Task SelectionChangesWakeTheConsumerAndRevokeTheOldPass()
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", "subscriptions");
        using var receiver = new Node("receiver", "subscriptions");
        var (endpoint, first, second, group, provider) = await ShareSubscriptionAsync(source, receiver, ct).ConfigureAwait(false);
        using var services = provider;
        var db = source.Database;
        var clients = services.GetRequiredService<ClientStore>();
        var configs = services.GetRequiredService<ConfigStore>();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Scheme = "https";
        var feature = new LinkedNodesOffer(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<LinkedNodesOffer>.Instance);
        var old = Assert.Single(await PassesAsync(first).ConfigureAwait(false));
        var removed = Assert.Single(await PassesAsync(second).ConfigureAwait(false));
        Assert.Equal(200, await StatusAsync(removed).ConfigureAwait(false));
        var answer = await FederationReplicaAdmin.ReadAsync(receiver.Id, "subscriptions", "public", http, source.Store,
            source, db, ct).ConfigureAwait(false);
        var form = Assert.IsType<FederationReplicaGrantAnswer>(Assert.IsAssignableFrom<IValueHttpResult>(answer).Value);
        var selection = new FederationReplicaGrantRequest([first.Id], [], form.LinkVersion, [], [group.Id]);
        var operations = new FederationOperations();
        source.Calls.Clear();
        receiver.Calls.Clear();
        var rejected = await SaveAsync(selection with { ExpectedLinkVersion = "outdated" }).ConfigureAwait(false);
        Assert.Equal(409, Assert.IsAssignableFrom<IStatusCodeHttpResult>(rejected).StatusCode);
        Assert.Empty(source.Changes.Take());
        var saved = await SaveAsync(selection).ConfigureAwait(false);
        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(saved).StatusCode);
        Assert.Empty(source.Calls);
        await DispatchAsync(source, ct).ConfigureAwait(false);
        Assert.Equal(["changed"], source.Calls);
        Assert.Empty(receiver.Calls);
        await DispatchAsync(receiver, ct).ConfigureAwait(false);
        Assert.Equal(["check", "sync", "replicate-v4"], receiver.Calls);
        var current = (await receiver.Store.FindExchangeAsync(source.Id, ct).ConfigureAwait(false))!;
        var service = Assert.Single(receiver.Sync.Answer(current).Services);
        Assert.Equal(1, service.Subscriptions);
        Assert.Equal(1, service.Profiles);
        Assert.Equal(404, await StatusAsync(old).ConfigureAwait(false));
        Assert.Equal(404, await StatusAsync(removed).ConfigureAwait(false));
        Assert.Empty(await PassesAsync(second).ConfigureAwait(false));
        var allowed = Assert.Single(await PassesAsync(first).ConfigureAwait(false));
        Assert.Equal(200, await StatusAsync(allowed).ConfigureAwait(false));
        Assert.Empty(source.Changes.Take());
        Assert.Empty(receiver.Changes.Take());

        Task<IResult> SaveAsync(FederationReplicaGrantRequest request) =>
            FederationReplicaAdmin.SaveAsync(receiver.Id, "subscriptions", "public", request, http, source.Store,
                clients, configs, db, source, operations, ct);

        async Task<LinkedAccess[]> PassesAsync(TunnelClient client)
        {
            var offer = await feature.OfferAsync(new HelloPeer(client, endpoint, null, http), ct).ConfigureAwait(false);
            return Assert.IsType<LinkedOffers>(offer).Access.Entries;
        }

        async Task<int> StatusAsync(LinkedAccess access)
        {
            var result = await LinkedProfileAccess.ReadAsync(access.Pass, http, receiver.Store,
                new FederationSignatures(NullLogger<FederationSignatures>.Instance), receiver.Protection,
                receiver, NullLoggerFactory.Instance, TimeProvider.System, ct).ConfigureAwait(false);
            if (result is IValueHttpResult { Value: FederationPublicProfile profile })
            {
                Assert.Equal(access == removed ? second.Id : first.Id, profile.MemberId);
                return StatusCodes.Status200OK;
            }

            Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.NotFound>(result);
            return StatusCodes.Status404NotFound;
        }
    }

    [Theory]
    [InlineData("send")]
    [InlineData("receive")]
    [InlineData("both")]
    public async Task ChangesCoalesceAndFollowTheAgreedDirection(string direction)
    {
        var ct = TestContext.Current.CancellationToken;
        using var first = new Node("first", "proxy", "updates");
        using var second = new Node("second", "proxy", "updates");
        await PairNodesAsync(first, second, [new("proxy", direction), new("updates", "receive")], ct).ConfigureAwait(false);
        await PollAsync(first, ct).ConfigureAwait(false);
        await PollAsync(second, ct).ConfigureAwait(false);
        first.Calls.Clear();
        second.Calls.Clear();
        first.Changes.Publish("subscriptions", "updates", "proxy");
        first.Changes.Publish("proxy");
        await DispatchAsync(first, ct).ConfigureAwait(false);
        await DispatchAsync(second, ct).ConfigureAwait(false);
        Assert.Equal(direction == "receive" ? [] : new[] { "changed" }, first.Calls);
        Assert.Equal(direction == "receive" ? [] : new[] { "check", "sync" }, second.Calls);
        Assert.Empty(first.Changes.Take());
        Assert.Empty(second.Changes.Take());
    }

    [Fact]
    public async Task NotificationsRequireSignedFreshMessagesForTheCurrentLink()
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", "updates");
        using var receiver = new Node("receiver", "updates");
        await PairNodesAsync(source, receiver, [new("updates", "send")], ct).ConfigureAwait(false);
        var peer = (await receiver.Store.FindExchangeAsync(source.Id, ct).ConfigureAwait(false))!;
        var identity = await source.Store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        var notice = new FederationChangeNotice("settings-changed-v1", source.Id, receiver.Id, peer.PolicyLinkId!,
            DateTimeOffset.UtcNow, ["updates"]);
        var valid = FederationSignatures.SignDocument(identity, notice);
        Assert.False(await receiver.Notifications.AcceptAsync(valid with { Signature = "invalid" }, ct).ConfigureAwait(false));
        Assert.False(await ReceiveAsync(notice with { LinkId = "other" }).ConfigureAwait(false));
        Assert.False(await ReceiveAsync(notice with { RecipientId = source.Id }).ConfigureAwait(false));
        Assert.False(await ReceiveAsync(notice with { SentAt = notice.SentAt.AddMinutes(-5) }).ConfigureAwait(false));
        Assert.False(await ReceiveAsync(notice with { Roles = ["proxy"] }).ConfigureAwait(false));
        Assert.False(await ReceiveAsync(notice with { Purpose = "other" }).ConfigureAwait(false));
        Assert.Empty(receiver.Changes.Take());
        Assert.True(await ReceiveAsync(notice).ConfigureAwait(false));
        Assert.Single(receiver.Changes.Take());
        Assert.True(await ReceiveAsync(notice).ConfigureAwait(false));
        Assert.Empty(receiver.Changes.Take());
        Assert.True(await receiver.Store.SetEnabledAsync(source.Id, peer.Peer.PairedUtc, false, ct).ConfigureAwait(false));
        Assert.False(await ReceiveAsync(notice with { SentAt = DateTimeOffset.UtcNow }).ConfigureAwait(false));
        Assert.Empty(receiver.Changes.Take());

        Task<bool> ReceiveAsync(FederationChangeNotice value) =>
            receiver.Notifications.AcceptAsync(FederationSignatures.SignDocument(identity, value), ct);
    }

    [Fact]
    public async Task DisabledProviderSignalsWithdrawalAndReenabledProviderResumes()
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", "updates");
        using var receiver = new Node("receiver", "updates");
        await PairNodesAsync(source, receiver, [new("updates", "send")], ct).ConfigureAwait(false);
        await PollAsync(receiver, ct).ConfigureAwait(false);
        await ChangeAsync(false).ConfigureAwait(false);
        Assert.Equal(["check"], receiver.Calls);
        var stopped = (await receiver.Store.FindExchangeAsync(source.Id, ct).ConfigureAwait(false))!;
        Assert.Equal("remote-disabled", stopped.Link.Status);
        Assert.Empty(receiver.Sync.Answer(stopped).Exchange.Catalogs);
        source.Calls.Clear();
        source.Changes.Publish("updates");
        await DispatchAsync(source, ct).ConfigureAwait(false);
        Assert.Empty(source.Calls);
        await ChangeAsync(true).ConfigureAwait(false);
        Assert.Equal(["check", "sync"], receiver.Calls);
        var restored = (await receiver.Store.FindExchangeAsync(source.Id, ct).ConfigureAwait(false))!;
        Assert.Equal("online", restored.Link.Status);
        Assert.Single(receiver.Sync.Answer(restored).Exchange.Catalogs);

        async Task ChangeAsync(bool enabled)
        {
            source.Calls.Clear();
            receiver.Calls.Clear();
            var before = (await source.Store.FindExchangeAsync(receiver.Id, ct).ConfigureAwait(false))!;
            Assert.True(await source.Store.SetEnabledAsync(receiver.Id, before.Peer.PairedUtc, enabled, ct).ConfigureAwait(false));
            var after = (await source.Store.FindExchangeAsync(receiver.Id, ct).ConfigureAwait(false))!;
            source.Changes.PolicyChanged(before, after);
            await DispatchAsync(source, ct).ConfigureAwait(false);
            Assert.Equal(["changed"], source.Calls);
            await DispatchAsync(receiver, ct).ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task LostNotificationDoesNotPreventTheNextScheduledExchange()
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", "proxy");
        using var receiver = new Node("receiver", "proxy");
        await PairNodesAsync(source, receiver, [new("proxy", "send")], ct).ConfigureAwait(false);
        source.Calls.Clear();
        receiver.Online = false;
        source.Changes.Publish("proxy");
        await DispatchAsync(source, ct).ConfigureAwait(false);
        Assert.Equal(["changed"], source.Calls);
        Assert.Empty(receiver.Changes.Take());
        receiver.Online = true;
        await PollAsync(receiver, ct).ConfigureAwait(false);
        Assert.Equal(["check", "sync"], receiver.Calls);
        var state = (await receiver.Store.FindExchangeAsync(source.Id, ct).ConfigureAwait(false))!;
        Assert.Single(receiver.Sync.Answer(state).Exchange.Catalogs);
    }

    [Fact]
    public async Task OnlySuccessfulInterfaceWritesPublishProfileChanges()
    {
        using var bench = new Bench();
        var ct = TestContext.Current.CancellationToken;
        var changes = new FederationChanges();
        await using var app = await PlainWireGuardApiTests.CreateAsync(bench,
            services: services => services.AddSingleton(changes)).ConfigureAwait(false);
        using var api = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var endpoint = ConfigDefaults.Fresh("events982") with { IsEnabled = false, Host = "vpn.example" };
        var draft = PlainWireGuardApiTests.Request(endpoint);
        using var invalid = await api.PostAsJsonAsync("/api/configs", draft with { Name = "" }, ct).ConfigureAwait(false);
        Assert.False(invalid.IsSuccessStatusCode);
        Assert.Empty(changes.Take());
        using var added = await api.PostAsJsonAsync("/api/configs", draft, ct).ConfigureAwait(false);
        added.EnsureSuccessStatusCode();
        Assert.Equal(["amnezia", "subscriptions"], changes.Take().Select(item => item.Role).Order());
        using var list = await api.GetAsync("/api/configs", ct).ConfigureAwait(false);
        list.EnsureSuccessStatusCode();
        Assert.Empty(changes.Take());
    }

    [Fact]
    public async Task HostedWorkerDeliversChangesWithoutWaitingForScheduledPolls()
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", "subscriptions");
        using var receiver = new Node("receiver", "subscriptions");
        await PairNodesAsync(source, receiver, [new("subscriptions", "send")], ct).ConfigureAwait(false);
        source.Calls.Clear();
        var services = new ServiceCollection().AddLogging().AddSingleton(source.Store)
            .AddSingleton<IFederationTransport>(source).AddSingleton(TimeProvider.System)
            .AddSingleton<FederationOperations>().AddSingleton<FederationSignatures>();
        services.AddFederationChanges();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        var changes = provider.GetRequiredService<FederationChanges>();
        var worker = Assert.Single(provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>());
        await worker.StartAsync(ct).ConfigureAwait(false);
        try
        {
            changes.Publish("subscriptions");
            changes.Publish("subscriptions");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            Assert.True(await receiver.Changes.WaitAsync(timeout.Token).ConfigureAwait(false));
        }
        finally
        {
            await worker.StopAsync(ct).ConfigureAwait(false);
        }

        Assert.Equal(["changed"], source.Calls);
        var request = Assert.Single(receiver.Changes.Take());
        Assert.True(request.Pull);
        Assert.Equal("subscriptions", request.Role);
    }

    private static async Task DispatchAsync(Node node, CancellationToken ct)
    {
        using var services = new ServiceCollection().AddSingleton(node.Store).AddSingleton(node.Sync)
            .AddSingleton(node.Check).AddSingleton(node.Notifications).BuildServiceProvider();
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        using var worker = new FederationChangeWorker(scopes, new FederationOperations(), node.Changes,
            TimeProvider.System, NullLogger<FederationChangeWorker>.Instance);
        await worker.DispatchAsync(node.Changes.Take(), ct).ConfigureAwait(false);
    }
}
