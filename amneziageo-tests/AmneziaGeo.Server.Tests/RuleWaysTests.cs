using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Tests;

public class RuleWaysTests
{
    [Fact]
    public async Task TheListedRulesLeaveThroughTheWay()
    {
        using var bench = new Bench();
        var first = await RuleAsync(bench, "first", "k1");
        var second = await RuleAsync(bench, "second", "k2");

        var refused = await bench.Rules.RefuseLeavingAsync("k2", [first, second], CancellationToken.None);
        await bench.Rules.LeaveThroughAsync("k2", [first, second], CancellationToken.None);

        Assert.Null(refused);
        Assert.Equal("k2", (await bench.Rules.FindAsync(first, CancellationToken.None))!.Outbound);
        Assert.Equal("k2", (await bench.Rules.FindAsync(second, CancellationToken.None))!.Outbound);
    }

    [Fact]
    public async Task ARuleLeavingThroughTheWayStaysOnTheList()
    {
        using var bench = new Bench();
        await RuleAsync(bench, "first", "k1");

        var refused = await bench.Rules.RefuseLeavingAsync("k1", [], CancellationToken.None);

        Assert.Equal("way-keeps-rules", refused!.Code);
    }

    [Fact]
    public async Task ARuleThatSendsNothingOutIsRefused()
    {
        using var bench = new Bench();
        var first = await RuleAsync(bench, "first", "k1");
        var direct = await RuleAsync(bench, "direct", null);

        var refused = await bench.Rules.RefuseLeavingAsync("k1", [first, direct], CancellationToken.None);

        Assert.Equal("rule-not-out", refused!.Code);
    }

    [Fact]
    public async Task AnUnknownRuleIsRefused()
    {
        using var bench = new Bench();

        var refused = await bench.Rules.RefuseLeavingAsync("k1", [999], CancellationToken.None);

        Assert.Equal("unknown-rule", refused!.Code);
    }

    [Fact]
    public async Task MovingARulePreservesItsFiltersAndDns()
    {
        using var bench = new Bench();
        var ct = CancellationToken.None;
        var criterion = new TrafficRule
        {
            Name = "linked",
            Targets = ["example.test", "2001:db8::/32"],
            DnsMode = TrafficDnsMode.Custom,
            Dns = ["192.0.2.53"],
            DnsMembers = new Dictionary<string, IReadOnlyList<string>> { ["k1"] = ["192.0.2.54"] },
        };
        var added = await bench.Rules.AddAsync(RouteDefaults.Fresh("linked") with
        {
            Action = RouteAction.Out,
            Outbound = "k1",
            Clients = ["poco"],
            Inbounds = ["awg1"],
            Protocol = RouteProtocol.Udp,
            Ports = ["443"],
            SourcePorts = ["3000-3500"],
        }, ct, criterion).ConfigureAwait(false);
        Assert.True(added.IsOk, added.Message);
        var held = added.Record!;

        RouteLink[] attach = [new(held.Id, RouteAction.Out, "k1", RouteAction.Out, "child")];
        Assert.Null(await bench.Rules.CheckLinksAsync("child", attach, ct).ConfigureAwait(false));
        await bench.Rules.ChangeLinksAsync("child", "child-new", attach, ct).ConfigureAwait(false);

        RouteLink[] detach = [new(held.Id, RouteAction.Out, "child-new", RouteAction.Direct, "")];
        Assert.Null(await bench.Rules.CheckLinksAsync("child-new", detach, ct).ConfigureAwait(false));
        await bench.Rules.ChangeLinksAsync("child-new", "child-new", detach, ct).ConfigureAwait(false);

        var saved = (await bench.Rules.FindAsync(held.Id, ct).ConfigureAwait(false))!;
        Assert.Equal(RouteAction.Direct, saved.Action);
        Assert.Empty(saved.Outbound);
        Assert.Equal(held.Position, saved.Position);
        Assert.Equal(held.RuleIds, saved.RuleIds);
        Assert.Equal(held.Targets, saved.Targets);
        Assert.Equal(held.Clients, saved.Clients);
        Assert.Equal(held.Inbounds, saved.Inbounds);
        Assert.Equal(held.Protocol, saved.Protocol);
        Assert.Equal(held.Ports, saved.Ports);
        Assert.Equal(held.SourcePorts, saved.SourcePorts);
        var dns = Assert.Single(saved.Criteria);
        Assert.Equal(criterion.DnsMode, dns.DnsMode);
        Assert.Equal(criterion.Dns, dns.Dns);
        Assert.Equal(criterion.DnsMembers["k1"], dns.DnsMembers["k1"]);
    }

    [Fact]
    public async Task MovingARuleRejectsAnUnknownRouteOrAStaleEdit()
    {
        using var bench = new Bench();
        var ct = CancellationToken.None;
        var id = await RuleAsync(bench, "first", "k1").ConfigureAwait(false);

        var unknown = await bench.Rules.CheckLinksAsync("k1", [new(id, RouteAction.Out, "k1", RouteAction.Out, "missing")], ct)
            .ConfigureAwait(false);
        var stale = await bench.Rules.CheckLinksAsync("k2", [new(id, RouteAction.Out, "initial", RouteAction.Out, "k2")], ct)
            .ConfigureAwait(false);

        Assert.Equal("unknown-outbound", unknown?.Code);
        Assert.Equal("rule-route-changed", stale?.Code);
        Assert.Equal("k1", (await bench.Rules.FindAsync(id, ct).ConfigureAwait(false))!.Outbound);
    }

    private static async Task<long> RuleAsync(Bench bench, string name, string? way)
    {
        var added = await bench.Rules.AddAsync(
            RouteDefaults.Fresh(name) with
            {
                Action = way is null ? RouteAction.Direct : RouteAction.Out,
                Outbound = way ?? string.Empty,
                Targets = ["geoip:ru"],
            },
            CancellationToken.None);

        Assert.True(added.IsOk, added.Message);

        return added.Record!.Id;
    }
}
