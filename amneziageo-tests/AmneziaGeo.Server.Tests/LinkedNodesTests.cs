using System.Buffers.Text;
using System.Text.Json;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Traffic;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public sealed partial class FederationNodesTests
{
    [Fact]
    public async Task HelloRequiresPublicationAndMatchingProxyDestination()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new Node("a", "proxy", "updates");
        using var consumer = new Node("b");
        await ConnectAsync(provider, consumer, ct).ConfigureAwait(false);
        var roles = new FederationRole[] { new("proxy", "send"), new("updates", "send") };
        var invite = await provider.Pairing.InviteAsync(new(provider.Address, roles), ct).ConfigureAwait(false);
        var pair = await consumer.Pairing.PairAsync(new(invite.Data!.Invitation, consumer.Address, FederationProtocol.Invert(roles)), ct)
            .ConfigureAwait(false);
        Assert.Equal(200, pair.Status);
        var config = ConfigDefaults.Fresh("awg0") with { Id = 1, Host = "vpn.example.test", ListenPort = 443 };
        var peer = new HelloPeer(ClientDefaults.Fresh(1, "name") with { Id = 7, SubscriptionId = "secret", IsEnabled = true }, config, null, new DefaultHttpContext());
        var origin = new Uri(provider.Address);
        var expires = DateTimeOffset.UtcNow.AddMinutes(15).UtcTicks;
        var state = (await consumer.Store.FindExchangeAsync(provider.Id, ct).ConfigureAwait(false))!;
        var item = new FederationCatalogItem("1", "a.example.test", 443, Transport: "websocket", RequiresAuth: true,
            TargetHashes: [LinkedNodesOffer.Target(config.Host, config.ListenPort)]);
        var proxy = new FederationCatalog("proxy", true, [item]);
        Assert.Empty(LinkedNodesOffer.Published(state, proxy, origin, peer, expires));
        var catalogs = (await consumer.RefreshAsync(ct).ConfigureAwait(false)).Catalogs;
        Assert.All(catalogs, one => Assert.True(one.PublishToClients));
        using var services = new ServiceCollection().AddSingleton(consumer.Store).AddSingleton(consumer.Sync)
            .AddSingleton<IFederationAvailability>(consumer).AddSingleton(new TrafficLedger()).BuildServiceProvider();
        var feature = new LinkedNodesOffer(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<LinkedNodesOffer>.Instance);
        var hello = Assert.IsType<LinkedOffers>(await feature.OfferAsync(peer, ct).ConfigureAwait(false));
        Assert.Equal("updates", Assert.Single(hello.Catalog.Nodes).Role);
        Assert.Empty(hello.Access.Entries);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(hello.Catalog, FederationProtocol.Json), StringComparison.Ordinal);
        var published = proxy with { PublishToClients = true };
        var available = Assert.Single(LinkedNodesOffer.Published(state, published, origin, peer, expires));
        var update = Assert.Single(LinkedNodesOffer.Published(state, catalogs.Single(one => one.Role == "updates"), origin, peer, expires));
        Assert.Equal(available.Server, update.Server);
        Assert.Equal(available.Host, update.Host);
        Assert.Equal("updates", update.Role);
        Assert.Equal("websocket", available.Protocol);
        Assert.True(available.RequiresAuth);
        Assert.Empty(LinkedNodesOffer.Published(state, published, origin, peer with
        {
            Endpoint = config with { ListenPort = 80 },
        }, expires));
        Assert.Empty(LinkedNodesOffer.Published(state, published with { Items = [item with { TargetHashes = null }] }, origin, peer, expires));
        var reverse = (await provider.Store.FindExchangeAsync(consumer.Id, ct).ConfigureAwait(false))!;
        Assert.Empty(LinkedNodesOffer.Published(reverse, published, new Uri(consumer.Address), peer, expires));
        Assert.True(await provider.UpdateAsync(policy => policy with { PublishToClients = false }, ct).ConfigureAwait(false));
        Assert.All((await consumer.RefreshAsync(ct).ConfigureAwait(false)).Catalogs, one => Assert.False(one.PublishToClients));
        Assert.Empty(Assert.IsType<LinkedOffers>(await feature.OfferAsync(peer, ct).ConfigureAwait(false)).Catalog.Nodes);
        await provider.Store.RevokePeerAsync(consumer.Id, ct).ConfigureAwait(false);
        Assert.Empty((await consumer.RefreshAsync(ct).ConfigureAwait(false)).Catalogs);
    }

    [Fact]
    public void LargeProxyCatalogStaysWithinSignedMessageBudget()
    {
        var items = Enumerable.Range(1, FederationCatalogContract.MaxItems)
            .Select(id => new FederationCatalogItem(id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "proxy.example.test", 443, Transport: "websocket", RequiresAuth: true,
                TargetHashes: [.. Enumerable.Range(1, 64).Select(port => LinkedNodesOffer.Target("host", port))])).ToArray();
        var catalogs = FederationSync.ForExchange([new FederationCatalog("proxy", true, items, true)]);
        Assert.True(FederationCatalogContract.Valid(catalogs));
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(catalogs, FederationProtocol.Json).Length < FederationSignatures.MaxPayloadBytes);
        Assert.All(catalogs[0].Items, item => Assert.True(item.TargetHashes is null or { Length: 64 }));
        Assert.All(FederationSync.ForExchange([new FederationCatalog("proxy", true, items)])[0].Items,
            item => Assert.Null(item.TargetHashes));
    }

    [Theory]
    [InlineData("subscriptions")]
    [InlineData("amnezia")]
    public async Task PublicPassServesOnlyItsMemberAndExpiresOnRevocation(string role)
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", role) { LegacyPublicOnly = true };
        using var mirror = new Node("mirror", role);
        await ConnectAsync(source, mirror, ct).ConfigureAwait(false);
        var invite = await source.InviteAsync(new(role, "send"), ct).ConfigureAwait(false);
        var pair = await mirror.Pairing.PairAsync(new(invite, mirror.Address, [new(role, "receive")]), ct).ConfigureAwait(false);
        Assert.Equal(200, pair.Status);
        var server = Curve25519.Create();
        var config = new ServerConfig { Id = 1, Name = "awg0", Host = "vpn.example.test", PublicKey = server.PublicKey, PrivateKey = server.PrivateKey, ListenPort = 443 };
        var client = ClientDefaults.Fresh(1, "same") with { Id = 7, Address = ["10.0.0.2/32"], SubscriptionId = "fixture-subscription" };
        var other = ClientDefaults.Fresh(1, "same") with { Id = 9, Address = ["10.0.0.3/32"], SubscriptionId = client.SubscriptionId };
        var now = DateTimeOffset.UtcNow;
        var identity = await source.Store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        FederationPublicProfile Public(TunnelClient member) => LinkedProfileAccess.Sign(identity, role, config, member,
            FederationPublicProfile.FromLink(member.Id, ClientLink.Link(config, member))!, now.UtcTicks);
        var db = source.Database;
        db.Configs.Add(new ConfigEntity { Id = config.Id, Name = config.Name });
        db.Clients.Add(new ClientEntity { Id = client.Id, ConfigId = config.Id, SubscriptionId = client.SubscriptionId,
            Name = "selected", PublicKey = client.PublicKey });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var link = (await source.Store.FindExchangeAsync(mirror.Id, ct).ConfigureAwait(false))!.Credentials!.LinkId;
        var selected = await source.Store.SetReplicaSelectionsAsync(mirror.Id, link, [client.Id], [], [], [], ct, role, publicOnly: true)
            .ConfigureAwait(false);
        var hash = Base64Url.EncodeToString(RefreshTokenStore.Fingerprint(Assert.Single(selected!.Clients).Token));
        var first = Public(client);
        source.Documents = [new(hash, Role: role == "amnezia" ? role : null, PublicProfiles: [Public(other), first])];
        await source.RefreshAsync(ct).ConfigureAwait(false);
        using var bench = new Bench();
        using var services = new ServiceCollection().AddSingleton(source.Store).AddSingleton(source.Sync)
            .AddSingleton<IFederationAvailability>(source).AddSingleton(new TrafficLedger())
            .AddSingleton(bench.Services.GetRequiredService<SubscriptionFeed>()).BuildServiceProvider();
        var feature = new LinkedNodesOffer(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<LinkedNodesOffer>.Instance);
        var peer = new HelloPeer(client, config, null, new DefaultHttpContext());
        var offer = Assert.IsType<LinkedOffers>(await feature.OfferAsync(peer, ct).ConfigureAwait(false));
        var entry = Assert.Single(offer.Access.Entries);
        Assert.Equal("profile", Assert.Single(offer.Catalog.Nodes).Id);
        Assert.Equal(mirror.Address + LinkedProfileAccess.Path, entry.Address);
        var pass = JsonSerializer.Deserialize<ProfilePass>(Base64Url.DecodeFromChars(entry.Pass.Payload), FederationProtocol.Json)!;
        Assert.Equal(hash, pass.Grant);
        Assert.Empty(Assert.IsType<LinkedOffers>(await feature.OfferAsync(peer with { Client = other }, ct).ConfigureAwait(false)).Access.Entries);
        var metadata = JsonSerializer.Serialize(offer.Catalog, FederationProtocol.Json);
        Assert.DoesNotContain(hash, metadata, StringComparison.Ordinal);
        Assert.DoesNotContain(client.SubscriptionId, metadata, StringComparison.Ordinal);
        source.Online = false;
        var http = new DefaultHttpContext();
        http.Request.Scheme = "https";
        Task<IResult> Read(ProfilePass ticket) => LinkedProfileAccess.ReadAsync(FederationSignatures.SignDocument(identity, ticket),
            http, mirror.Store, new FederationSignatures(NullLogger<FederationSignatures>.Instance), mirror.Protection,
            mirror, NullLoggerFactory.Instance, TimeProvider.System, ct);
        var result = Assert.IsAssignableFrom<IValueHttpResult>(await Read(pass).ConfigureAwait(false));
        var delivered = Assert.IsType<FederationPublicProfile>(result.Value);
        Assert.Equal(client.Id, delivered.MemberId);
        Assert.Equal(first.Proof, delivered.Proof);
        var body = JsonSerializer.Serialize(delivered, FederationProtocol.Json);
        foreach (var secret in new[] { client.PrivateKey, config.PrivateKey, client.SubscriptionId, other.PublicKey })
        {
            Assert.DoesNotContain(secret, body, StringComparison.Ordinal);
        }

        Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.NotFound>(await Read(pass with { Member = other.Id }).ConfigureAwait(false));
        Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.NotFound>(await Read(pass with { Expires = now.UtcTicks }).ConfigureAwait(false));
        Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.NotFound>(await Read(pass with { Subscription = "other" }).ConfigureAwait(false));
        Assert.True(await mirror.Store.RevokePeerAsync(source.Id, ct).ConfigureAwait(false));
        Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.NotFound>(await Read(pass).ConfigureAwait(false));
    }
}
