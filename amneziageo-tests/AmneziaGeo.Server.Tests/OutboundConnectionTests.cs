
using System.Text.Json;
using AmneziaGeo.Server.Api.Outbounds;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Core.Proxy;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Dal.Exchange;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Balance;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Exchange;
using AmneziaGeo.Server.Routing.Outbound;
using AmneziaGeo.Server.Routing.Route;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Tests;

public sealed class OutboundConnectionTests
{
    [Fact]
    public async Task RoutingAndBalancingKeepTwoConnectionsToOneServer()
    {
        using var bench = new Bench();
        var primary = (await bench.Outbounds.AddAsync(Draft("bor", "10.7.0.2/32"), default).ConfigureAwait(false)).Record!;
        var other = Draft("bor-ws", "10.7.0.3/32") with
        {
            ParentId = primary.Id, Kind = OutboundKind.Ws, Proxy = "wss://relay.example.test:443/relay",
        };
        Assert.Equal("outbound-peer-in-use", (await bench.Outbounds.AddAsync(other with { Address = ["10.7.0.2/24"] }, default)
            .ConfigureAwait(false)).Code);
        Assert.Equal("outbound-peer-in-use", (await bench.Outbounds.AddAsync(other with { PrivateKey = Assert.IsType<AwgOutboundConfig>(primary).PrivateKey }, default)
            .ConfigureAwait(false)).Code);

        var via = (await bench.Outbounds.AddAsync(other, default).ConfigureAwait(false)).Record!;
        Assert.Equal(primary.Id, (await bench.Outbounds.FindAsync(via.Id, default).ConfigureAwait(false))!.ParentId);
        Assert.NotEqual(primary.Mark, via.Mark);
        Assert.NotEqual(Assert.IsType<AwgOutboundConfig>(primary).PublicKey, Assert.IsType<AwgOutboundConfig>(via).PublicKey);
        Assert.Equal("outbound-has-connections", (await bench.Outbounds.RemoveAsync(primary.Id, default).ConfigureAwait(false)).Code);

        var group = (await bench.Balancers.AddAsync(BalanceDefaults.Fresh("pool") with
        {
            Members = [primary.Name, via.Name],
        }, default).ConfigureAwait(false)).Record!;
        var first = RouteDefaults.Fresh("office") with { Action = RouteAction.Out, Outbound = primary.Name };
        var second = RouteDefaults.Fresh("remote") with { Action = RouteAction.Out, Outbound = via.Name };
        Assert.True((await bench.Rules.AddAsync(first, default, Criterion(first.Name, "192.0.2.0/24", "9.9.9.9"))
            .ConfigureAwait(false)).IsOk);
        Assert.True((await bench.Rules.AddAsync(second, default, Criterion(second.Name, "198.51.100.0/24", "1.1.1.1"))
            .ConfigureAwait(false)).IsOk);

        var exported = await RoutingExport.TakeAsync(bench.Rules, bench.Presets, bench.Geo, default, bench.Balancers).ConfigureAwait(false);
        var read = RoutingFile.Read(RoutingExport.Text(exported));
        Assert.True(read.IsOk, read.Message);
        Assert.Equal([primary.Name, via.Name], Assert.Single(read.Doc!.Balancers!).Members);
        Assert.Equal([primary.Name, via.Name], read.Doc.Entries.Where(one => one.Name is "office" or "remote").Select(one => one.Outbound));
        var added = await RoutingImport.PlanAsync(read.Doc, bench.Rules, bench.Presets, bench.Geo, bench.Outbounds, bench.Clients, default,
            bench.Balancers).ConfigureAwait(false);
        Assert.Empty(added.MissingOutbounds);
        Assert.Equal([primary.Name, via.Name], group.Members);
        var rules = (await bench.Rules.TableAsync(default).ConfigureAwait(false)).Where(one => one.Name is "office" or "remote").ToArray();
        var index = GeoIndex.Load([], new MemoryGeoFiles());
        var plan = RoutePlan.Build(rules, [primary, via], index, ["awg0"], balancers: [group]);
        Assert.Equal(primary.Mark, Assert.Single(plan.Legs, one => one.Rule.Name == first.Name).Mark);
        Assert.Equal(via.Mark, Assert.Single(plan.Legs, one => one.Rule.Name == second.Name).Mark);
        Assert.Equal(primary.Mark, DnsExit.Way(group.Name, plan.Ways).Mark);
        var fallback = RoutePlan.Build(rules, [primary, via], index, ["awg0"], balancers: [group],
            alive: new HashSet<string> { via.Name });
        Assert.Equal(via.Mark, DnsExit.Way(group.Name, fallback.Ways).Mark);
        Assert.Equal("outbound-in-use", (await bench.Outbounds.RemoveAsync(via.Id, default).ConfigureAwait(false)).Code);
    }

    [Fact]
    public async Task CatalogConnectionUsesTheCurrentEndpointAndDoesNotExposeItsToken()
    {
        using var bench = new Bench();
        var store = new TransportProxyStore(bench.Db);
        var relay = await store.SaveAsync(0, new TransportProxyEntity
        {
            Name = "relay", Host = "relay.example.test", Port = 443, Path = "gateway", IsEnabled = true,
            TargetsJson = ProxyTargetRules.Write(new ProxyTargets(true, [new ProxyDestination("bor.example.test", 51820)])),
        }, default).ConfigureAwait(false);
        var draft = Draft("bor-ws", "10.7.0.3/32") with { Kind = OutboundKind.Ws, ProxyId = relay.Id };
        Assert.Single(await store.ForOutboundAsync("bor.example.test", 51820, default).ConfigureAwait(false));
        Assert.Empty(await store.ForOutboundAsync("bor.example.test", 51821, default).ConfigureAwait(false));
        Assert.Equal("outbound-proxy-unavailable", (await bench.Outbounds.AddAsync(draft, default).ConfigureAwait(false)).Code);

        var token = Guid.NewGuid().ToString("D");
        var result = await bench.Outbounds.AddAsync(draft with { ProxyToken = token }, default).ConfigureAwait(false);
        Assert.True(result.IsOk, result.Message);
        var saved = result.Record!;
        Assert.Equal("wss://relay.example.test/gateway", saved.ProxyLink!.Url);
        var answer = new OutboundAnswers([new AwgOutboundResponses()]).Outbound(saved, null, true);
        Assert.True(Assert.IsType<AwgOutboundResponse>(answer).HasProxyToken);
        Assert.DoesNotContain(token, JsonSerializer.Serialize(answer));
        Assert.False(await store.RemoveUnusedAsync(relay.Id, default).ConfigureAwait(false));

        relay.Path = "replacement";
        await store.SaveAsync(relay.Id, relay, default).ConfigureAwait(false);
        var refreshed = (await bench.Outbounds.ListAsync(default).ConfigureAwait(false)).Single(one => one.Id == saved.Id);
        Assert.Equal("wss://relay.example.test/replacement", refreshed.ProxyLink!.Url);
        Assert.Equal(token, refreshed.ProxyToken);
    }

    [Fact]
    public async Task UpgradeRetainsLegacyOutboundAndBalancerInPlace()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync().ConfigureAwait(false);
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261110081001_DnsRouting").ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Outbounds
                (Name, Kind, Position, Mark, "Table", IsEnabled, CreatedUtc, UpdatedUtc, Proxy, Dns, Host, Port,
                 PrivateKey, PublicKey, PeerKey, PresharedKey, Address, Mtu, Keepalive,
                 Jc, Jmin, Jmax, S1, S2, S3, S4, H1, H2, H3, H4, RandomTrailers, DisableCookies,
                 HeaderProtectionKey, ContentPaddingAddition, RekeyAfterTime, RekeyTimeout, RejectAfterTime, KeepaliveTimeout,
                 MaxHandshakeAttempts, Probe, ProbeEvery, ClosePrivate)
            VALUES ('bor', 'ws', 7, 42498, 42602, 1, '2026-11-28', '2026-11-28', 'wss://relay.example.test:443/legacy',
                '9.9.9.9', 'bor.example.test', 51820, '', '', '', '', '10.7.0.2/32', 1420, 25,
                0, 0, 0, 0, 0, 0, 0, '1', '2', '3', '4', 0, 0, '', '', '', '', '', '', '', '', 0, 1);
            INSERT INTO Balancers (Name, Position, Strategy, Members, IsEnabled, CreatedUtc, UpdatedUtc)
            VALUES ('pool', 2, 'priority', 'bor', 1, '2026-11-28', '2026-11-28');
            """).ConfigureAwait(false);
        await migrator.MigrateAsync().ConfigureAwait(false);
        var legacy = Assert.IsType<AwgOutboundConfig>(Assert.Single(await Store(db).ListAsync(default).ConfigureAwait(false)));
        Assert.Null(legacy.ParentId);
        Assert.Null(legacy.ProxyId);
        Assert.Equal(7, legacy.Position);
        Assert.Equal(42498u, legacy.Mark);
        Assert.Equal(["9.9.9.9"], legacy.Dns);
        Assert.Equal("wss://relay.example.test:443/legacy", legacy.Proxy);
        Assert.Equal(["bor"], Assert.Single(await new BalanceStore(db).ListAsync(default).ConfigureAwait(false)).Members);

        await migrator.MigrateAsync("20261128151000_BalanceStrategies").ConfigureAwait(false);
        await migrator.MigrateAsync().ConfigureAwait(false);
        Assert.Equal(legacy.Proxy, Assert.IsType<AwgOutboundConfig>(Assert.Single(await Store(db).ListAsync(default).ConfigureAwait(false))).Proxy);

        await migrator.MigrateAsync("20261129193000_OutboundDiscovery").ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE Outbounds SET DiscoveryJson = {0} WHERE Name = 'bor';
            INSERT INTO RoutingEntries
                (Name, Position, IsEnabled, Action, Outbound, Clients, Inbounds, Ports, SourcePorts, Protocol, CreatedUtc, UpdatedUtc)
            VALUES ('through-bor', 1, 1, 'out', 'bor', '', '', '', '', 'any', '2026-11-28', '2026-11-28');
            """, """{"active":"advertised"}""").ConfigureAwait(false);
        await migrator.MigrateAsync().ConfigureAwait(false);

        var rule = await db.Rules.AsNoTracking().SingleAsync(one => one.Name == "through-bor").ConfigureAwait(false);
        Assert.Equal("advertised", rule.ProxyChoice);
        var pool = Assert.Single(await new BalanceStore(db).ListAsync(default).ConfigureAwait(false));
        Assert.Equal("advertised", pool.ProxyChoices["bor"]);
        var outbound = Assert.IsType<AwgOutboundConfig>(Assert.Single(await Store(db).ListAsync(default).ConfigureAwait(false)));
        Assert.Null(outbound.Discovery.Active);
        Assert.Equal("advertised", outbound.ActiveProxy);
    }

    private static OutboundStore Store(AppDbContext db) =>
        new(db, [new LocalOutboundEntityFactory(), new InterfaceOutboundEntityFactory(), new AwgOutboundEntityFactory()]);

    private static AwgOutboundConfig Draft(string name, string address) => new()
    {
        Name = name, Kind = OutboundKind.Wg, Host = "bor.example.test", Port = 51820,
        PrivateKey = Curve25519.Create().PrivateKey, PeerKey = Curve25519.Create().PublicKey, Address = [address],
        Dns = ["9.9.9.9"],
    };

    private static TrafficRule Criterion(string name, string target, string dns) =>
        new() { Name = name, Targets = [target], Dns = [dns], DnsMode = TrafficDnsMode.Custom };
}
