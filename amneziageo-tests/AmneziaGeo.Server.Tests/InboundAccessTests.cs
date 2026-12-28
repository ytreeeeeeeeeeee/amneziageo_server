using System.Text.Json;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using AmneziaGeo.Server.Api.Clients;
using AmneziaGeo.Server.Api.Configs;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Host;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Tests;

public sealed class InboundAccessTests
{
    [Fact]
    public void InterfaceAccessAndSelectedClientsRemainDirectional()
    {
        var first = Client(1, 1, "10.8.0.2/32");
        var second = Client(2, 1, "10.8.0.3/32");
        var other = Client(3, 2, "10.9.0.2/32");
        var members = new InboundAccessPolicy { Interface = true };
        Assert.True(members.Allows(second, first));
        Assert.False(members.Allows(other, first));
        Assert.False(members.Allows(first, first));
        var selected = new InboundAccessPolicy { Server = true, Clients = [other.Id] };
        Assert.True(selected.Allows(other, first));
        Assert.False(selected.Allows(first, other));
        Assert.False(selected.Allows(second, first));
        Assert.True(new InboundAccessPolicy { All = true }.Allows(second, first));
    }

    [Fact]
    public void InvalidCombinationsAndIdentifiersAreRejected()
    {
        Assert.NotNull(InboundAccessPolicy.Check(new() { Inherit = true }, inherited: false));
        Assert.NotNull(InboundAccessPolicy.Check(new() { Inherit = true, Server = true }, inherited: true));
        Assert.NotNull(InboundAccessPolicy.Check(new() { All = true, Clients = [1] }, inherited: true));
        Assert.NotNull(InboundAccessPolicy.Check(new() { Clients = [0] }, inherited: true));
        Assert.NotNull(InboundAccessPolicy.Check(new() { Clients = [1, 1] }, inherited: true));
        Assert.NotNull(InboundAccessPolicy.Check(new() { Clients = null! }, inherited: true));
        Assert.Null(InboundAccessPolicy.Check(new() { Interface = true, Server = true, Clients = [1] }, inherited: false));
        Assert.Null(InboundAccessPolicy.Check(new(), inherited: false));
    }

    [Fact]
    public void SourcesExcludeDisabledClientsInterfacesAndTheTarget()
    {
        var configs = new[] { Config(1), Config(2), Config(3) with { IsEnabled = false } };
        var target = Client(1, 1, "10.8.0.2/32");
        var clients = new[]
        {
            target, Client(2, 1, "10.8.0.3/32"), Client(3, 2, "10.9.0.2/32", "fd00:9::2/128"),
            Client(4, 2, "10.9.0.3/32") with { IsEnabled = false }, Client(5, 3, "10.10.0.2/32"),
        };
        var policy = new InboundAccessPolicy { All = true };
        Assert.Equal([2L, 3L], InboundSources.Clients(policy, target, configs, clients).Select(one => one.Id));
        var sources = InboundSources.Addresses(policy, target, configs, clients);
        Assert.Contains("10.8.0.1", sources);
        Assert.Contains("10.9.0.1", sources);
        Assert.Contains("fd00:9::2", sources);
        Assert.DoesNotContain("10.8.0.2", sources);
        Assert.DoesNotContain("10.9.0.3", sources);
        Assert.DoesNotContain("10.10.0.1", sources);
    }

    [Fact]
    public void ForwardRulesBindASelectedAddressToItsSourceInterface()
    {
        var target = Client(1, 1, "10.8.0.2/32", "fd00:8::2/128") with
        {
            InboundAccess = new() { Clients = [2] },
        };
        var text = EndpointRuleset.Text([Config(1), Config(2)],
            [target, Client(2, 2, "10.9.0.2/32", "fd00:9::2/128"), Client(3, 1, "10.9.0.2/32")], "eth0");
        Assert.Contains("type ifname . ipv4_addr", text);
        Assert.Contains("\"awg2\" . 10.9.0.2", text);
        Assert.DoesNotContain("\"awg1\" . 10.9.0.2", text);
        Assert.Contains("ip daddr 10.8.0.2/32 iifname . ip saddr @src1v4 accept", text);
        Assert.Contains("ip6 daddr fd00:8::2/128 iifname . ip6 saddr @src1v6 accept", text);
        Assert.Contains("ct state established,related accept", text);
        Assert.Contains("oifname \"awg1\" ip daddr 10.8.0.2/32 drop", text);
        Assert.Contains($"tcp dport {DisconnectSignal.Port} accept", text);
        Assert.DoesNotContain("dnat", text);
    }

    [Fact]
    public void ServerAccessIsSeparateFromInterfaceAccess()
    {
        var target = Client(1, 1, "10.8.0.2/32") with { InboundAccess = new() { Interface = true } };
        var restricted = EndpointRuleset.Text([Config(1)], [target, Client(2, 1, "10.8.0.3/32")], "eth0");
        var allowed = EndpointRuleset.Text([Config(1)], [target with { InboundAccess = new() { Server = true } }], "eth0");
        Assert.Contains("\"awg1\" . 10.8.0.3", restricted);
        Assert.Contains("oifname \"awg1\" ip daddr 10.8.0.2/32 drop", restricted);
        Assert.Contains("oifname \"awg1\" ip daddr 10.8.0.2/32 accept", allowed);
        Assert.DoesNotContain("\"awg1\" . 10.8.0.3", allowed);
    }

    [Fact]
    public void ExplicitInheritanceResolvesALegacyInterfaceMode()
    {
        var target = Client(1, 1, "10.8.0.2/32") with { InboundAccess = new() { Inherit = true } };
        var config = Config(1) with { Inbound = ClientInbound.Network };
        Assert.Null(InboundAccessPolicy.Taken(target, config));
        Assert.Equal(ClientInbound.Network, InboundAccessPolicy.Legacy(target, config));
        Assert.Contains("elements = { 10.8.0.2/32 }", EndpointRuleset.Text([config], [target], "eth0"));
    }

    [Fact]
    public async Task InterfaceAndClientPoliciesRoundTripAndKeepLegacySaves()
    {
        using var bench = new Bench();
        var endpoint = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default).ConfigureAwait(false)).Record!;
        var source = (await bench.Clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "source"), default).ConfigureAwait(false)).Record!;
        var target = (await bench.Clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "target") with
        {
            InboundAccess = new() { Server = true, Clients = [source.Id] },
        }, default).ConfigureAwait(false)).Record!;
        var configResult = await bench.Configs.ChangeAsync(endpoint.Id, endpoint with
        {
            InboundAccess = new() { Interface = true, Clients = [source.Id] },
        }, default).ConfigureAwait(false);
        Assert.True(configResult.IsOk);
        var request = new ClientRequest(target.ConfigId, target.Name, target.PrivateKey, target.PublicKey,
            target.PresharedKey, target.Address, true, "changed", Inbound: "off");
        var result = await bench.Clients.ChangeAsync(target.Id, ClientAnswers.Draft(request, target), default).ConfigureAwait(false);
        Assert.True(result.IsOk);
        Assert.True(result.Record!.InboundAccess!.Server);
        Assert.Equal([source.Id], result.Record.InboundAccess.Clients);
        var legacyRecord = result.Record with { InboundAccess = null, Note = "legacy store caller" };
        Assert.True((await bench.Clients.ChangeAsync(target.Id, legacyRecord, default).ConfigureAwait(false)).Record!.InboundAccess!.Server);
        Assert.True((await bench.Configs.ChangeAsync(endpoint.Id, endpoint with { InboundAccess = null }, default).ConfigureAwait(false)).Record!.InboundAccess!.Interface);
        bench.Db.ChangeTracker.Clear();
        Assert.Equal([source.Id], (await bench.Configs.FindAsync(endpoint.Id, default).ConfigureAwait(false))!.InboundAccess!.Clients);
    }

    [Fact]
    public async Task UnknownSourcesAreRejectedAndDeletedSourcesArePruned()
    {
        using var bench = new Bench();
        var endpoint = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default).ConfigureAwait(false)).Record!;
        var source = (await bench.Clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "source"), default).ConfigureAwait(false)).Record!;
        var target = (await bench.Clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "target") with
        {
            InboundAccess = new() { Server = true, Clients = [source.Id] },
        }, default).ConfigureAwait(false)).Record!;
        Assert.Equal("unknown-inbound-client", (await bench.Clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "bad") with
        {
            InboundAccess = new() { Clients = [long.MaxValue] },
        }, default).ConfigureAwait(false)).Code);
        Assert.True((await bench.Configs.ChangeAsync(endpoint.Id, endpoint with
        {
            InboundAccess = new() { Clients = [source.Id] },
        }, default).ConfigureAwait(false)).IsOk);
        Assert.True((await bench.Clients.ChangeAsync(source.Id, source with { Name = "renamed" }, default).ConfigureAwait(false)).IsOk);
        Assert.Equal([source.Id], (await bench.Clients.FindAsync(target.Id, default).ConfigureAwait(false))!.InboundAccess!.Clients);
        Assert.True((await bench.Clients.RemoveAsync(source.Id, default).ConfigureAwait(false)).IsOk);
        var held = (await bench.Clients.FindAsync(target.Id, default).ConfigureAwait(false))!.InboundAccess!;
        Assert.Empty(held.Clients);
        Assert.True(held.Server);
        Assert.False(held.All);
        var parent = (await bench.Configs.FindAsync(endpoint.Id, default).ConfigureAwait(false))!.InboundAccess!;
        Assert.Empty(parent.Clients);
        Assert.False(parent.All);
    }

    [Fact]
    public async Task DeletingAnInterfacePrunesItsSourcesFromOtherInterfaces()
    {
        using var bench = new Bench();
        var first = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default).ConfigureAwait(false)).Record!;
        var second = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg2") with { Address = ["10.9.0.1/24"] }, default).ConfigureAwait(false)).Record!;
        var source = (await bench.Clients.AddAsync(ClientDefaults.Fresh(second.Id, "source"), default).ConfigureAwait(false)).Record!;
        var target = (await bench.Clients.AddAsync(ClientDefaults.Fresh(first.Id, "target") with
        {
            InboundAccess = new() { Clients = [source.Id] },
        }, default).ConfigureAwait(false)).Record!;
        Assert.True((await bench.Configs.RemoveAsync(second.Id, default).ConfigureAwait(false)).IsOk);
        Assert.Empty((await bench.Clients.FindAsync(target.Id, default).ConfigureAwait(false))!.InboundAccess!.Clients);
    }

    [Fact]
    public async Task TheMigrationRetainsEveryLegacyModeAndDoesNotCreateGrants()
    {
        using var bench = new Bench();
        var endpoint = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with { Inbound = ClientInbound.Network }, default).ConfigureAwait(false)).Record!;
        var clients = new List<TunnelClient>();
        foreach (var mode in Enum.GetValues<ClientInbound>())
        {
            clients.Add((await bench.Clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, mode.ToString()) with { Inbound = mode }, default).ConfigureAwait(false)).Record!);
        }

        var migrator = bench.Db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261203170000_CertificateCatalog").ConfigureAwait(false);
        await migrator.MigrateAsync().ConfigureAwait(false);
        await migrator.MigrateAsync().ConfigureAwait(false);
        bench.Db.ChangeTracker.Clear();
        Assert.Null((await bench.Configs.FindAsync(endpoint.Id, default).ConfigureAwait(false))!.InboundAccess);
        foreach (var expected in clients)
        {
            var actual = (await bench.Clients.FindAsync(expected.Id, default).ConfigureAwait(false))!;
            Assert.Equal(expected.Inbound, actual.Inbound);
            if (expected.Inbound == ClientInbound.Network)
            {
                Assert.Null(actual.InboundAccess);
            }
            else
            {
                Assert.NotNull(actual.InboundAccess);
                Assert.Equal(expected.Inbound == ClientInbound.Server, actual.InboundAccess.Server);
                Assert.Equal(expected.Inbound == ClientInbound.Endpoint, actual.InboundAccess.Inherit);
                Assert.False(actual.InboundAccess.All);
                Assert.Empty(actual.InboundAccess.Clients);
            }
        }
    }

    [Fact]
    public async Task HelloAdvertisesOnlyResolvedHostAddressesAndKeepsLegacyOffers()
    {
        using var bench = new Bench();
        var endpoint = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default).ConfigureAwait(false)).Record!;
        var source = (await bench.Clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "source"), default).ConfigureAwait(false)).Record!;
        var target = (await bench.Clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "target") with
        {
            InboundAccess = new() { Clients = [source.Id] },
        }, default).ConfigureAwait(false)).Record!;
        var offer = new InboundAccessOffer(bench.Scopes);
        var peer = new HelloPeer(target, endpoint, null, new DefaultHttpContext());
        var feature = Assert.IsType<InboundAccessFeature>(await offer.OfferAsync(peer, default).ConfigureAwait(false));
        Assert.Equal(1, feature.Version);
        Assert.Equal([source.Address[0].Split('/')[0]], feature.Sources);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(feature), StringComparison.OrdinalIgnoreCase);
        Assert.Null(await offer.OfferAsync(peer with { Client = target with { InboundAccess = null }, Endpoint = endpoint with { InboundAccess = null, Inbound = ClientInbound.Network } }, default).ConfigureAwait(false));
        var empty = Assert.IsType<InboundAccessFeature>(await offer.OfferAsync(peer with
        {
            Client = target with { InboundAccess = new() },
        }, default).ConfigureAwait(false));
        Assert.Empty(empty.Sources);
    }

    [Fact]
    public async Task AFailedFirewallApplicationIsReportedAndCanBeRetried()
    {
        using var bench = new Bench();
        var endpoint = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with { IsEnabled = false }, default).ConfigureAwait(false)).Record!;
        var target = (await bench.Clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "target"), default).ConfigureAwait(false)).Record!;
        await using var app = await PlainWireGuardApiTests.CreateAsync(bench).ConfigureAwait(false);
        var network = Assert.IsType<Ledger>(app.Services.GetRequiredService<IHostNetwork>());
        network.Refuses = "firewall";
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var body = new ClientRequest(target.ConfigId, target.Name, target.PrivateKey, target.PublicKey,
            target.PresharedKey, target.Address, true, "", InboundAccess: new() { Server = true });
        using var failed = await http.PutAsJsonAsync($"api/clients/{target.Id}", body).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        using var error = JsonDocument.Parse(await failed.Content.ReadAsStringAsync().ConfigureAwait(false));
        Assert.Equal("inbound-access-not-applied", error.RootElement.GetProperty("error").GetString());
        Assert.True((await bench.Clients.FindAsync(target.Id, default).ConfigureAwait(false))!.InboundAccess!.Server);
        Assert.Equal(target.Id, error.RootElement.GetProperty("id").GetInt64());
        var incoming = ClientDefaults.Fresh(endpoint.Id, "created");
        var incomingBody = new ClientRequest(endpoint.Id, incoming.Name, incoming.PrivateKey, incoming.PublicKey,
            incoming.PresharedKey, incoming.Address, true, "", InboundAccess: new() { Server = true });
        using var createdFailure = await http.PostAsJsonAsync("api/clients", incomingBody).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, createdFailure.StatusCode);
        using var createdError = JsonDocument.Parse(await createdFailure.Content.ReadAsStringAsync().ConfigureAwait(false));
        var createdId = createdError.RootElement.GetProperty("id").GetInt64();
        Assert.True(createdId > target.Id);
        var createdRecord = await bench.Clients.FindAsync(createdId, default).ConfigureAwait(false);
        Assert.NotNull(createdRecord);
        var configBody = ConfigAnswers.Config(ConfigDefaults.Fresh("newinterface") with
        {
            IsEnabled = false, ListenPort = 51825, Address = ["10.9.0.1/24"],
        }, true);
        using var configFailure = await http.PostAsJsonAsync("api/configs", configBody).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, configFailure.StatusCode);
        using var configError = JsonDocument.Parse(await configFailure.Content.ReadAsStringAsync().ConfigureAwait(false));
        var configId = configError.RootElement.GetProperty("id").GetInt64();
        Assert.NotNull(await bench.Configs.FindAsync(configId, default).ConfigureAwait(false));
        network.Refuses = "";
        using var configRetry = await http.PutAsJsonAsync($"api/configs/{configId}", configBody).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, configRetry.StatusCode);
        using var createdRetry = await http.PutAsJsonAsync($"api/clients/{createdId}", incomingBody with { Address = createdRecord.Address }).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, createdRetry.StatusCode);
        Assert.Equal(2, (await bench.Clients.ListAsync(default).ConfigureAwait(false)).Count);
        using var retried = await http.PutAsJsonAsync($"api/clients/{target.Id}", body).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
    }

    private static ServerConfig Config(long id) => ConfigDefaults.Fresh($"awg{id}") with
    {
        Id = id, Address = [id == 1 ? "10.8.0.1/24" : id == 2 ? "10.9.0.1/24" : "10.10.0.1/24"],
    };

    private static TunnelClient Client(long id, long config, params string[] address) => new()
    {
        Id = id, ConfigId = config, Name = $"client{id}", Address = address,
    };
}
