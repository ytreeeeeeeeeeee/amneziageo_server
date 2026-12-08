using AmneziaGeo.Server.Routing.Outbound;
using System.Net;
using AmneziaGeo.Server.Api.Dns;
using AmneziaGeo.Server.Api.Rules;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Access;
using AmneziaGeo.Server.Routing.Balance;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Names;
using AmneziaGeo.Server.Routing.Route;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public sealed class TemplateNameRoutingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheNewClientUsesTheDnsOfItsInterfaceImmediately(bool assignRule)
    {
        using var bench = new Bench();
        var ct = CancellationToken.None;
        var first = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg0") with
        {
            Address = ["10.77.65.1/24"],
        }, ct).ConfigureAwait(false);
        var second = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with
        {
            Address = ["10.77.66.1/24", "fd61:c6ae:e647::1/64"],
        }, ct).ConfigureAwait(false);
        var template = await bench.Templates.AddAsync(new ClientTemplate
        {
            Name = "names",
            Entries = ["domain:example.test"],
            StandIns = true,
        }, ct).ConfigureAwait(false);
        Assert.True(first.IsOk, first.Message);
        Assert.True(second.IsOk, second.Message);
        Assert.True(template.IsOk, template.Message);

        var route = await bench.Rules.AddAsync(new RouteRule
        {
            Name = "own-dns",
            Action = RouteAction.Direct,
            Inbounds = ["awg1"],
        }, ct, new TrafficRule
        {
            Name = "example-dns",
            Targets = ["domain:example.test"],
            Dns = ["192.0.2.53"],
        }).ConfigureAwait(false);
        Assert.True(route.IsOk, route.Message);

        var plans = new RoutePlans();
        var host = new Ledger();
        var book = new StandInBook(bench.Clock);
        var applier = new RouteApplier(bench.Rules, bench.Outbounds, bench.Balancers, bench.Configs,
            bench.Geo, bench.Resolver, new DnsState(), bench.GeoFiles, plans, new BalanceLive(), new DnsSets(host),
            bench.Clients, new OutboundHost(host, [new AwgOutboundDriver(host, new Kernel(), bench.Clock)]), new AccessGate(), new NameGate(),
            bench.Templates, book, host, NullLogger<RouteApplier>.Instance);
        await applier.BuildAsync(ct).ConfigureAwait(false);

        var ipv4 = IPAddress.Parse("10.77.66.18");
        var ipv6 = IPAddress.Parse("fd61:c6ae:e647::2");
        using var forward = new DnsRoutes(() => plans.Held);
        Assert.DoesNotContain("192.0.2.53", forward.Select("example.test", ipv4).Servers);

        var saved = await bench.Clients.AddAsync(ClientDefaults.Fresh(second.Record!.Id, "mac") with
        {
            Address = ["10.77.66.18/32", "fd61:c6ae:e647::2/128"],
            TemplateId = template.Record!.Id,
        }, ct).ConfigureAwait(false);
        Assert.True(saved.IsOk, saved.Message);
        var rulesChanged = await RuleNaming.NameAsync(bench.Rules, RuleSide.Clients, saved.Record!.Name,
            assignRule ? [route.Record!.Id] : null, ct).ConfigureAwait(false);
        Assert.Equal(assignRule, rulesChanged);
        await applier.FollowClientsAsync(ct, rulesChanged).ConfigureAwait(false);

        var names = Assert.Single(plans.Held!.Legs, leg => leg.Rule.Id == route.Record!.Id).Rule.Clients;
        Assert.Equal(assignRule ? [saved.Record!.Name] : Array.Empty<string>(), names);
        Assert.Equal(["192.0.2.53"], forward.Select("example.test", ipv4).Servers);
        Assert.Equal(["192.0.2.53"], forward.Select("example.test", ipv6).Servers);
        Assert.True(book.For(ipv4)?.Matches("example.test"));
        Assert.True(book.For(ipv6)?.Matches("example.test"));
        Assert.False(book.Due);
        Assert.DoesNotContain("192.0.2.53", forward.Select("other.test", ipv4).Servers);

        var stopped = await bench.Clients.SwitchAsync(saved.Record!.Id, false, ct).ConfigureAwait(false);
        Assert.True(stopped.IsOk, stopped.Message);
        await applier.FollowClientsAsync(ct).ConfigureAwait(false);
        Assert.Null(book.For(ipv4));
        Assert.Null(book.For(ipv6));

        Assert.DoesNotContain("192.0.2.53", forward.Select("example.test", ipv4).Servers);
    }
}
