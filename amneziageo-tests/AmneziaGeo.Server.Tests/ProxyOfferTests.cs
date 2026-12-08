using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text.Json;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Api.Clients;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#pragma warning disable xUnit1030

namespace AmneziaGeo.Server.Tests;

public sealed class ProxyOfferTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task OnlyTheEnabledSelectedProxiesArePublishedInTemplateOrder()
    {
        using var bench = new Bench();
        var first = Proxy("first", "websocket");
        var second = Proxy("second", "xhttp");
        var unselected = Proxy("unselected", "websocket");
        var disabled = Proxy("disabled", "websocket");
        disabled.IsEnabled = false;
        bench.Db.TransportProxies.AddRange(first, second, unselected, disabled);
        await bench.Db.SaveChangesAsync().ConfigureAwait(false);
        var template = new ClientTemplate { Name = "selected", ProxyIds = [second.Id, first.Id, second.Id, disabled.Id, 999] };
        var peer = Peer(template);
        var feature = Assert.IsType<ProxiesFeature>(await new ProxyOffer(bench.Scopes).OfferAsync(peer, default).ConfigureAwait(false));

        Assert.Equal([second.Id.ToString(), first.Id.ToString()], feature.Items.Select(item => item.Id));
        Assert.Equal("cdn.example.net", feature.Items[0].Host);
        Assert.Equal(443, feature.Items[0].Port);
        Assert.Equal(new ProxyXHttp("packet-up", "GET", "header"), feature.Items[0].Xhttp);
        Assert.Equal("vless", feature.Items[0].Auth.Scheme);
        Assert.Equal("bearer", feature.Items[1].Auth.Scheme);
        Assert.True(Guid.TryParse(feature.Source, out _));
        Assert.NotEqual(feature.Items[0].Auth.Credential, feature.Items[1].Auth.Credential);
        var text = JsonSerializer.Serialize(feature, Web);
        Assert.DoesNotContain("private-wg-key", text);
        Assert.DoesNotContain(first.Secret, text);
        Assert.DoesNotContain(first.CertificateKey, text);
        Assert.Contains("\"uplinkHTTPMethod\":\"GET\"", text);
    }

    [Fact]
    public async Task AnEnabledTemplateEmbedsUsableCandidatesAndKeepsTheExportStable()
    {
        using var bench = new Bench();
        var first = Proxy("first", "websocket");
        first.UpstreamCredential = "first-test-credential";
        var second = Proxy("second", "xhttp");
        second.UpstreamCredential = Guid.NewGuid().ToString("D");
        var unavailable = Proxy("no-credential", "websocket");
        bench.Db.TransportProxies.AddRange(first, second, unavailable);
        await bench.Db.SaveChangesAsync().ConfigureAwait(false);

        var template = new ClientTemplate { Name = "selected", ProxyIds = [second.Id, unavailable.Id, first.Id] };
        var peer = Peer(template);
        using var scope = bench.Scopes.CreateScope();
        Assert.Null(await ProxyOffer.ConfigAsync(scope.ServiceProvider, peer.Endpoint, peer.Client, template, peer.Endpoint.Host, default).ConfigureAwait(false));
        var enabled = template with { ProxyFailover = true };
        var encoded = await ProxyOffer.ConfigAsync(scope.ServiceProvider, peer.Endpoint, peer.Client, enabled, peer.Endpoint.Host, default).ConfigureAwait(false);
        Assert.NotNull(encoded);
        var repeated = await ProxyOffer.ConfigAsync(scope.ServiceProvider, peer.Endpoint, peer.Client, enabled, peer.Endpoint.Host, default).ConfigureAwait(false);
        Assert.Equal(encoded, repeated);

        var feature = JsonSerializer.Deserialize<ProxiesFeatureV2>(Convert.FromBase64String(encoded), Web)!;
        Assert.True(feature.Automatic);
        Assert.NotNull(feature.Proof);
        Assert.Equal([second.Id.ToString(), first.Id.ToString()], feature.Items.Select(item => item.Id));
        Assert.Equal([second.UpstreamCredential, first.UpstreamCredential], feature.Items.Select(item => item.Auth.Credential));
        var config = ClientText.Text(peer.Endpoint, peer.Client, enabled, proxyList: encoded);
        Assert.Contains($"# AmneziaGeo Proxy List = {encoded}", config);
        Assert.DoesNotContain(first.Secret, config);
        Assert.DoesNotContain(first.UpstreamCredential, JsonSerializer.Serialize(AmneziaGeo.Server.Api.Proxies.ProxyResponse.Of(first), Web));
    }

    [Fact]
    public async Task AClientOverrideReplacesTheTemplateForExportsHelloAndCredentials()
    {
        using var bench = new Bench();
        var first = Proxy("template", "websocket");
        var second = Proxy("client-ws", "websocket");
        var third = Proxy("client-http", "xhttp");
        second.UpstreamCredential = "client-test-credential";
        third.UpstreamCredential = Guid.NewGuid().ToString("D");
        bench.Db.TransportProxies.AddRange(first, second, third);
        await bench.Db.SaveChangesAsync().ConfigureAwait(false);
        var template = (await bench.Templates.AddAsync(new ClientTemplate { Name = "selected", ProxyIds = [first.Id] }, default).ConfigureAwait(false)).Record!;
        var endpoint = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with
        {
            Host = "origin.example.net", Address = ["10.77.0.1/24"],
        }, default).ConfigureAwait(false)).Record!;
        var draft = ClientDefaults.Fresh(endpoint.Id, "phone") with
        {
            Address = ["10.77.0.2/32"], TemplateId = template.Id, ProxyIds = [third.Id, second.Id, third.Id],
        };
        var client = (await bench.Clients.AddAsync(draft, default).ConfigureAwait(false)).Record!;
        var sibling = (await bench.Clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "tablet") with
        {
            Address = ["10.77.0.3/32"], TemplateId = template.Id,
        }, default).ConfigureAwait(false)).Record!;
        var proxies = bench.Services.GetRequiredService<TransportProxyStore>();
        var legacy = new ProxyOffer(bench.Scopes);
        var modern = new ProxyOffer(bench.Scopes, modern: true);
        var expected = new[] { third.Id.ToString(), second.Id.ToString() };
        var peer = Peer(template) with { Client = client, Endpoint = endpoint };

        Assert.Equal([third.Id, second.Id], (await bench.Clients.FindAsync(client.Id, default).ConfigureAwait(false))!.ProxyIds);
        Assert.Equal(expected, Assert.IsType<ProxiesFeature>(await legacy.OfferAsync(peer, default).ConfigureAwait(false)).Items.Select(item => item.Id));
        Assert.Equal(expected, Assert.IsType<ProxiesFeatureV2>(await modern.OfferAsync(peer, default).ConfigureAwait(false)).Items.Select(item => item.Id));
        var exported = Decode(await ProxyOffer.ConfigAsync(bench.Services, endpoint, client, template, endpoint.Host, default).ConfigureAwait(false));
        Assert.True(exported.Automatic);
        Assert.Equal(expected, exported.Items.Select(item => item.Id));
        var feed = bench.Services.GetRequiredService<SubscriptionFeed>();
        Assert.Equal(expected, (await ReadSubscriptionAsync(feed, client).ConfigureAwait(false))!.Items.Select(item => item.Id));
        Assert.Equal(first.Id.ToString(), Assert.Single(Assert.IsType<ProxiesFeature>(await legacy.OfferAsync(peer with { Client = sibling }, default).ConfigureAwait(false)).Items).Id);
        Assert.Equal([TransportProxyStore.Credential(first, sibling.Id)], await proxies.CredentialsAsync(first, default).ConfigureAwait(false));
        Assert.Equal([TransportProxyStore.Credential(second, client.Id)], await proxies.CredentialsAsync(second, default).ConfigureAwait(false));

        var cleared = await bench.Clients.ChangeAsync(client.Id, client with { ProxyIds = [] }, default).ConfigureAwait(false);
        Assert.Empty(cleared.Record!.ProxyIds!);
        var empty = Decode(await ProxyOffer.ConfigAsync(bench.Services, endpoint, cleared.Record, template, endpoint.Host, default).ConfigureAwait(false));
        Assert.True(empty.Automatic);
        Assert.Empty(empty.Items);
        Assert.Empty((await ReadSubscriptionAsync(feed, cleared.Record).ConfigureAwait(false))!.Items);
        Assert.Empty(await proxies.CredentialsAsync(second, default).ConfigureAwait(false));

        var inherited = await bench.Clients.ChangeAsync(client.Id, cleared.Record with { ProxyIds = null }, default).ConfigureAwait(false);
        Assert.Null(inherited.Record!.ProxyIds);
        Assert.Null(await ReadSubscriptionAsync(feed, inherited.Record).ConfigureAwait(false));
        var inheritedPeer = peer with { Client = inherited.Record };
        Assert.Equal(first.Id.ToString(), Assert.Single(Assert.IsType<ProxiesFeature>(await legacy.OfferAsync(inheritedPeer, default).ConfigureAwait(false)).Items).Id);
        Assert.Contains(TransportProxyStore.Credential(first, client.Id), await proxies.CredentialsAsync(first, default).ConfigureAwait(false));
    }

    [Fact]
    public void AClientUpdateDistinguishesOmittedNullAndEmptyProxyLists()
    {
        var held = new TunnelClient { Id = 7, Name = "phone", ProxyIds = [3, 1] };
        var omitted = JsonSerializer.Deserialize<ClientRequest>("{}", Web)!;
        var inherited = JsonSerializer.Deserialize<ClientRequest>("""{"proxyIds":null}""", Web)!;
        var empty = JsonSerializer.Deserialize<ClientRequest>("""{"proxyIds":[]}""", Web)!;

        Assert.False(omitted.ProxyIdsSpecified);
        Assert.Equal(held.ProxyIds, ClientAnswers.Draft(omitted, held).ProxyIds);
        Assert.True(inherited.ProxyIdsSpecified);
        Assert.Null(ClientAnswers.Draft(inherited, held).ProxyIds);
        Assert.True(empty.ProxyIdsSpecified);
        Assert.Empty(ClientAnswers.Draft(empty, held).ProxyIds!);
    }

    private static async Task<ProxiesFeatureV2?> ReadSubscriptionAsync(SubscriptionFeed feed, TunnelClient client)
    {
        const string prefix = "# AmneziaGeo Proxy List = ";
        var current = await feed.ReadAsync(client.SubscriptionId, "origin.example.net", default).ConfigureAwait(false);
        Assert.NotNull(current);
        var sheet = Assert.Single(current.Sheets);
        var line = sheet.Text.Split('\n').SingleOrDefault(one => one.StartsWith(prefix, StringComparison.Ordinal));
        return line is null ? null : Decode(line[prefix.Length..].Trim());
    }

    private static ProxiesFeatureV2 Decode(string? payload)
    {
        Assert.NotNull(payload);
        return JsonSerializer.Deserialize<ProxiesFeatureV2>(Convert.FromBase64String(payload), Web)!;
    }

    [Fact]
    public async Task ATemplateWithNoSelectionPublishesAnEmptyCatalog()
    {
        using var bench = new Bench();
        bench.Db.TransportProxies.Add(Proxy("not-selected", "websocket"));
        await bench.Db.SaveChangesAsync().ConfigureAwait(false);
        var offer = new ProxyOffer(bench.Scopes);
        var first = Assert.IsType<ProxiesFeature>(await offer.OfferAsync(Peer(null), default).ConfigureAwait(false));
        var second = Assert.IsType<ProxiesFeature>(await offer.OfferAsync(Peer(new ClientTemplate { Name = "empty" }), default).ConfigureAwait(false));

        Assert.Empty(first.Items);
        Assert.Empty(second.Items);
        Assert.Equal(first.Source, second.Source);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishedFingerprintFollowsTheHostedCertificate(bool modern)
    {
        using var bench = new Bench();
        using var first = new ProxyTlsFixture();
        using var replacement = new ProxyTlsFixture();
        var proxy = first.Proxy();
        proxy.Pin = "";
        bench.Db.TransportProxies.Add(proxy);
        await bench.Db.SaveChangesAsync().ConfigureAwait(false);
        var template = new ClientTemplate { Name = "selected", ProxyIds = [proxy.Id], ProxyFailover = true };
        var peer = Peer(template);
        var offer = new ProxyOffer(bench.Scopes, modern);

        await CheckPinAsync(first.Pin).ConfigureAwait(false);
        proxy.Certificate = replacement.Chain;
        proxy.CertificateKey = replacement.Key;
        await bench.Db.SaveChangesAsync().ConfigureAwait(false);
        await CheckPinAsync(replacement.Pin).ConfigureAwait(false);
        Assert.Empty(proxy.Pin);

        async Task CheckPinAsync(string expected)
        {
            var feature = await offer.OfferAsync(peer, default).ConfigureAwait(false);
            var offered = JsonSerializer.SerializeToElement(feature, Web).GetProperty("items")[0].GetProperty("tls");
            Assert.Equal(expected, offered.GetProperty("pin").GetString());
            var exported = Decode(await ProxyOffer.ConfigAsync(
                bench.Services, peer.Endpoint, peer.Client, template, peer.Endpoint.Host, default).ConfigureAwait(false));
            Assert.Equal(expected, Assert.Single(exported.Items).Tls.Pin);
        }
    }

    [Fact]
    public async Task TheCatalogIdentityPersistsAcrossScopesAndDiffersBetweenServers()
    {
        using var one = new Bench();
        using var two = new Bench();
        var first = Assert.IsType<ProxiesFeature>(await new ProxyOffer(one.Scopes).OfferAsync(Peer(null), default).ConfigureAwait(false));
        var reread = Assert.IsType<ProxiesFeature>(await new ProxyOffer(one.Scopes).OfferAsync(Peer(null), default).ConfigureAwait(false));
        var another = Assert.IsType<ProxiesFeature>(await new ProxyOffer(two.Scopes).OfferAsync(Peer(null), default).ConfigureAwait(false));
        Assert.Equal(first.Source, reread.Source);
        Assert.NotEqual(first.Source, another.Source);
    }

    [Fact]
    public void TheCredentialFollowsTheClientAndProxySecretAlone()
    {
        var proxy = Proxy("selected", "xhttp");
        var first = TransportProxyStore.Credential(proxy, 7);
        Assert.Equal(first, TransportProxyStore.Credential(proxy, 7));
        Assert.NotEqual(first, TransportProxyStore.Credential(proxy, 8));
        Assert.True(Guid.TryParse(first, out _));
        proxy.Secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        Assert.NotEqual(first, TransportProxyStore.Credential(proxy, 7));
    }

    [Fact]
    public async Task TheLegacyWebSocketFeatureKeepsItsOriginalShape()
    {
        using var bench = new Bench();
        using var identity = new ProxyTlsFixture("origin.example.net");
        var source = Peer(null);
        var endpoint = (await bench.Configs.AddAsync(source.Endpoint, default).ConfigureAwait(false)).Record!;
        var peer = new HelloPeer(source.Client, endpoint, null, source.Context);
        var proxy = identity.Proxy();
        proxy.LegacyConfigId = endpoint.Id;
        proxy.Path = endpoint.WebSocketPath;
        var store = new TransportProxyStore(bench.Db);
        proxy.Secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        bench.Db.TransportProxies.Add(proxy);
        await bench.Db.SaveChangesAsync().ConfigureAwait(false);
        var saved = proxy;
        var services = new ServiceCollection();
        services.AddSingleton(store);
        services.AddSingleton(new AmneziaGeo.Server.Core.Panel.PanelSettings());
        services.AddSingleton(new AmneziaGeo.Server.Api.Web.WebOptions());
        using var provider = services.BuildServiceProvider();
        var offer = new WebSocketOffer(scopes: provider.GetRequiredService<IServiceScopeFactory>());
        var feature = await offer.OfferAsync(peer, default).ConfigureAwait(false);
        Assert.Equal(new WebSocketFeature(8443, "legacy-path"), feature);
        Assert.Equal("{\"port\":8443,\"path\":\"legacy-path\"}", JsonSerializer.Serialize(feature, Web));
        saved.UseCertificate = false;
        await store.SaveAsync(saved.Id, saved, default).ConfigureAwait(false);
        Assert.Null(await offer.OfferAsync(peer, default).ConfigureAwait(false));
    }

    [Fact]
    public async Task LegacyEmptyHostUsesHelloNameWithoutChangingStoredIdentity()
    {
        using var bench = new Bench();
        using var identity = new ProxyTlsFixture("origin.example.net");
        var source = Peer(null);
        var endpoint = (await bench.Configs.AddAsync(source.Endpoint with { Host = "" }, default).ConfigureAwait(false)).Record!;
        var proxy = identity.Proxy();
        proxy.Host = "";
        proxy.LegacyConfigId = endpoint.Id;
        proxy.Secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        bench.Db.TransportProxies.Add(proxy);
        await bench.Db.SaveChangesAsync().ConfigureAwait(false);
        var secret = proxy.Secret;
        var credential = TransportProxyStore.Credential(proxy, source.Client.Id);
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("origin.example.net");
        var peer = new HelloPeer(source.Client, endpoint, new ClientTemplate { Name = "selected", ProxyIds = [proxy.Id] }, context);
        Assert.Null(AmneziaGeo.Server.Api.Proxies.ProxySecurity.Check(proxy));
        var feature = Assert.IsType<ProxiesFeatureV2>(await new ProxyOffer(bench.Scopes, true).OfferAsync(peer, default).ConfigureAwait(false));
        Assert.Equal("origin.example.net", Assert.Single(feature.Items).Host);
        context.Request.Host = new HostString("other.example.net");
        var refused = Assert.IsType<ProxiesFeatureV2>(await new ProxyOffer(bench.Scopes, true).OfferAsync(peer, default).ConfigureAwait(false));
        Assert.Empty(refused.Items);
        var stored = (await new TransportProxyStore(bench.Db).FindAsync(proxy.Id, default).ConfigureAwait(false))!;
        Assert.Empty(stored.Host);
        Assert.Equal(proxy.Id, stored.Id);
        Assert.Equal(endpoint.Id, stored.LegacyConfigId);
        Assert.Equal(secret, stored.Secret);
        Assert.Equal(credential, TransportProxyStore.Credential(stored, source.Client.Id));
    }

    [Fact]
    public async Task ApplyingTheFailoverMigrationKeepsLegacyProxyAssignments()
    {
        using var bench = new Bench();
        var first = Proxy("old-first", "websocket");
        var second = Proxy("old-second", "xhttp");
        bench.Db.TransportProxies.AddRange(first, second);
        await bench.Db.SaveChangesAsync().ConfigureAwait(false);
        var template = (await bench.Templates.AddAsync(new ClientTemplate
        {
            Name = "old-template", ProxyIds = [second.Id, first.Id],
        }, default).ConfigureAwait(false)).Record!;
        await using var legacy = await LegacyDatabase.FromAsync(bench.Db, "20261128182000_OutboundConnections").ConfigureAwait(false);
        await legacy.MigrateAsync().ConfigureAwait(false);

        var migrated = await new TemplateStore(legacy.Db).FindAsync(template.Id, default).ConfigureAwait(false);
        Assert.NotNull(migrated);
        Assert.False(migrated.ProxyFailover);
        Assert.Equal([second.Id, first.Id], migrated.ProxyIds);
        Assert.All(await legacy.Db.TransportProxies.ToListAsync().ConfigureAwait(false), proxy => Assert.Empty(proxy.UpstreamCredential));
    }

    [Fact]
    public async Task ATemplateRetainsItsProxySelectionInTheDatabase()
    {
        using var bench = new Bench();
        var first = Proxy("first", "websocket");
        var second = Proxy("second", "xhttp");
        bench.Db.TransportProxies.AddRange(first, second);
        await bench.Db.SaveChangesAsync().ConfigureAwait(false);
        var added = await bench.Templates.AddAsync(new ClientTemplate { Name = "selected", ProxyIds = [second.Id, first.Id, second.Id] }, default).ConfigureAwait(false);
        Assert.True(added.IsOk);
        var read = await bench.Templates.FindAsync(added.Record!.Id, default).ConfigureAwait(false);
        Assert.Equal([second.Id, first.Id], read!.ProxyIds);
    }

    [Fact]
    public async Task UpgradingTheOldSchemaRetainsTheExistingWebSocketAndClientKeys()
    {
        using var bench = new Bench();
        var endpoint = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with
        {
            Host = "origin.example.net", WebSocket = true, ServicesPort = 8443, Address = ["10.77.0.1/24"],
        }, default).ConfigureAwait(false)).Record!;
        var client = (await bench.Clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "phone") with
        {
            Address = ["10.77.0.2/32"],
        }, default).ConfigureAwait(false)).Record!;
        await using var legacy = await LegacyDatabase.FromAsync(bench.Db, "ConfigRequireUpdate").ConfigureAwait(false);
        await legacy.MigrateAsync().ConfigureAwait(false);
        var readEndpoint = await new ConfigStore(legacy.Db).FindAsync(endpoint.Id, default).ConfigureAwait(false);
        var readClient = await new ClientStore(legacy.Db).FindAsync(client.Id, default).ConfigureAwait(false);
        Assert.True(readEndpoint!.WebSocket);
        Assert.Equal(endpoint.ServicesPort, readEndpoint.ServicesPort);
        Assert.Equal(endpoint.WebSocketPath, readEndpoint.WebSocketPath);
        Assert.Equal(endpoint.PrivateKey, readEndpoint.PrivateKey);
        Assert.Equal(client.PrivateKey, readClient!.PrivateKey);
        Assert.Empty(await legacy.Db.TransportProxies.ToListAsync().ConfigureAwait(false));
    }

    private static TransportProxyEntity Proxy(string name, string transport) => new()
    {
        Hosted = false,
        Name = name, Transport = transport, ProtocolVersion = transport == "xhttp" ? 2 : 0, Host = "cdn.example.net", Port = 443, Path = "transport",
        Secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        CertificateKey = "/tls/private-server-key.pem", UpdatedUtc = DateTimeOffset.Parse("2026-11-04T10:00:00Z", null),
    };

    private static HelloPeer Peer(ClientTemplate? template) => new(
        new TunnelClient { Id = 7, Name = "phone", PrivateKey = "private-wg-key" },
        ConfigDefaults.Fresh("vpn") with { Host = "origin.example.net", ListenPort = 51820, ServicesPort = 8443, WebSocket = true, WebSocketPath = "legacy-path" },
        template, new DefaultHttpContext());
}
