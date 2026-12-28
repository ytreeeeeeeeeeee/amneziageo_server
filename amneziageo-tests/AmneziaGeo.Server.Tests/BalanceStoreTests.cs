using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Balance;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Tests;

public class BalanceStoreTests
{
    [Fact]
    public async Task AFreshInstallCarriesNoBalancers()
    {
        using var bench = new Bench();

        Assert.Empty(await bench.Balancers.ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ABalancerTakesThePlaceAtTheEnd()
    {
        using var bench = new Bench();

        var first = await bench.Balancers.AddAsync(Group("home"), CancellationToken.None);
        var second = await bench.Balancers.AddAsync(Group("abroad"), CancellationToken.None);

        Assert.True(first.IsOk, first.Message);
        Assert.Equal(1, first.Record!.Position);
        Assert.Equal(2, second.Record!.Position);
    }

    [Fact]
    public async Task ABalancerUnderTheNameOfAnOutboundIsRefused()
    {
        using var bench = new Bench();

        var added = await bench.Balancers.AddAsync(Group("direct"), CancellationToken.None);

        Assert.Equal(BalanceOutcome.NameTaken, added.Outcome);
    }

    [Fact]
    public async Task ASettingOutOfShapeIsRefusedWithItsCode()
    {
        using var bench = new Bench();

        var added = await bench.Balancers.AddAsync(
            Group("home") with { Strategy = "sideways" },
            CancellationToken.None);

        Assert.Equal(BalanceOutcome.Invalid, added.Outcome);
        Assert.Equal("bad-strategy", added.Code);
    }

    [Theory]
    [InlineData(BalanceStrategy.Round, BalanceStrategy.Priority)]
    [InlineData(BalanceStrategy.Sticky, BalanceStrategy.Priority)]
    [InlineData(BalanceStrategy.Random, BalanceStrategy.Random)]
    [InlineData(BalanceStrategy.Best, BalanceStrategy.Best)]
    public async Task AStrategyIsReadBackInItsCurrentForm(string strategy, string expected)
    {
        using var bench = new Bench();
        var added = await bench.Balancers.AddAsync(
            Group("home") with { Strategy = strategy, Members = ["direct", "awgbor"] },
            CancellationToken.None);

        var held = await bench.Balancers.FindAsync(added.Record!.Id, CancellationToken.None);

        Assert.Equal(expected, held?.Strategy);
        Assert.Equal(["direct", "awgbor"], held?.Members);
        Assert.True(held?.IsEnabled);
    }

    [Fact]
    public async Task ABalancerIsTurnedOffAndBackOn()
    {
        using var bench = new Bench();
        var added = await bench.Balancers.AddAsync(Group("home"), CancellationToken.None);

        var off = await bench.Balancers.SwitchAsync(added.Record!.Id, false, CancellationToken.None);
        var on = await bench.Balancers.SwitchAsync(added.Record.Id, true, CancellationToken.None);

        Assert.False(off.Record!.IsEnabled);
        Assert.True(on.Record!.IsEnabled);
    }

    [Fact]
    public async Task ABalancerARuleLeavesThroughStays()
    {
        using var bench = new Bench();
        var added = await bench.Balancers.AddAsync(Group("home"), CancellationToken.None);
        await bench.Rules.AddAsync(
            RouteDefaults.Fresh("ru") with { Outbound = "home", Targets = ["geoip:ru"] },
            CancellationToken.None);

        var gone = await bench.Balancers.RemoveAsync(added.Record!.Id, CancellationToken.None);

        Assert.Equal("balancer-in-use", gone.Code);
        Assert.Single(await bench.Balancers.ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ABalancerNoRuleNamesIsRemoved()
    {
        using var bench = new Bench();
        var added = await bench.Balancers.AddAsync(Group("home"), CancellationToken.None);

        var gone = await bench.Balancers.RemoveAsync(added.Record!.Id, CancellationToken.None);

        Assert.True(gone.IsOk, gone.Message);
        Assert.Empty(await bench.Balancers.ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task RemovingABalancerMovesAllItsRulesAndPreservesDns()
    {
        using var bench = new Bench();
        var ct = CancellationToken.None;
        var pool = await bench.Balancers.AddAsync(Group("home"), ct).ConfigureAwait(false);
        var replacement = await bench.Balancers.AddAsync(Group("abroad"), ct).ConfigureAwait(false);
        Assert.True(pool.IsOk, pool.Message);
        Assert.True(replacement.IsOk, replacement.Message);

        var criterion = new TrafficRule
        {
            Name = "chosen",
            Targets = ["example.test"],
            DnsMode = TrafficDnsMode.Custom,
            Dns = ["192.0.2.53"],
        };
        var first = await bench.Rules.AddAsync(RouteDefaults.Fresh("chosen") with
        {
            Outbound = "home", Clients = ["poco"], Protocol = RouteProtocol.Udp, Ports = ["443"],
        }, ct, criterion).ConfigureAwait(false);
        var second = await bench.Rules.AddAsync(RouteDefaults.Fresh("disabled") with
        {
            Outbound = "home", Targets = ["geoip:ru"], IsEnabled = false,
        }, ct).ConfigureAwait(false);
        Assert.True(first.IsOk, first.Message);
        Assert.True(second.IsOk, second.Message);

        RouteLink[] changes =
        [
            new(first.Record!.Id, RouteAction.Out, "home", RouteAction.Out, "abroad"),
            new(second.Record!.Id, RouteAction.Out, "home", RouteAction.Direct, string.Empty),
        ];
        var gone = await bench.Balancers.RemoveAsync(pool.Record!.Id, ct, changes).ConfigureAwait(false);

        Assert.True(gone.IsOk, gone.Message);
        var saved = Assert.Single(await bench.Balancers.ListAsync(ct).ConfigureAwait(false));
        Assert.Equal("abroad", saved.Name);
        var moved = (await bench.Rules.FindAsync(first.Record.Id, ct).ConfigureAwait(false))!;
        Assert.Equal("abroad", moved.Outbound);
        Assert.Equal(first.Record.Clients, moved.Clients);
        Assert.Equal(first.Record.Ports, moved.Ports);
        Assert.Equal(first.Record.Protocol, moved.Protocol);
        Assert.Equal(first.Record.Position, moved.Position);
        var dns = Assert.Single(moved.Criteria);
        Assert.Equal(criterion.Dns, dns.Dns);
        Assert.Equal(criterion.DnsMode, dns.DnsMode);
        var disabled = (await bench.Rules.FindAsync(second.Record.Id, ct).ConfigureAwait(false))!;
        Assert.Equal(RouteAction.Direct, disabled.Action);
        Assert.Empty(disabled.Outbound);
        Assert.False(disabled.IsEnabled);
    }

    [Theory]
    [InlineData(false, "balancer-in-use")]
    [InlineData(true, "unknown-outbound")]
    public async Task RemovingABalancerRejectsIncompleteOrInvalidChanges(bool includeSecond, string error)
    {
        using var bench = new Bench();
        var ct = CancellationToken.None;
        var pool = await bench.Balancers.AddAsync(Group("home"), ct).ConfigureAwait(false);
        var first = await bench.Rules.AddAsync(
            RouteDefaults.Fresh("first") with { Outbound = "home", Targets = ["geoip:ru"] }, ct).ConfigureAwait(false);
        var second = await bench.Rules.AddAsync(
            RouteDefaults.Fresh("second") with { Outbound = "home", Targets = ["geoip:de"] }, ct).ConfigureAwait(false);
        var changes = new List<RouteLink> { new(first.Record!.Id, RouteAction.Out, "home", RouteAction.Direct, string.Empty) };
        if (includeSecond)
        {
            changes.Add(new(second.Record!.Id, RouteAction.Out, "home", RouteAction.Out, "missing"));
        }

        var gone = await bench.Balancers.RemoveAsync(pool.Record!.Id, ct, changes).ConfigureAwait(false);

        Assert.False(gone.IsOk);
        Assert.Equal(error, gone.Code);
        Assert.Single(await bench.Balancers.ListAsync(ct).ConfigureAwait(false));
        Assert.Equal("home", (await bench.Rules.FindAsync(first.Record.Id, ct).ConfigureAwait(false))?.Outbound);
        Assert.Equal("home", (await bench.Rules.FindAsync(second.Record.Id, ct).ConfigureAwait(false))?.Outbound);
    }

    [Fact]
    public async Task ABalancerThePanelDoesNotHoldIsNamedInTheRefusal()
    {
        using var bench = new Bench();

        var changed = await bench.Balancers.ChangeAsync(7, Group("home"), CancellationToken.None);

        Assert.Equal(BalanceOutcome.Unknown, changed.Outcome);
        Assert.Equal("unknown-balancer", changed.Code);
    }

    [Fact]
    public async Task ARenamedBalancerCarriesItsNameIntoTheEntriesAndKeepsTheirDns()
    {
        using var bench = new Bench();
        var added = await bench.Balancers.AddAsync(Group("home"), CancellationToken.None);
        var rule = await bench.Rules.AddAsync(
            RouteDefaults.Fresh("home") with { Outbound = "home", Targets = ["geoip:ru"] },
            CancellationToken.None);
        var criteria = new TrafficRuleStore(bench.Db);
        var criterion = Assert.Single(rule.Record!.Criteria);
        await criteria.ChangeAsync(criterion.Id, criterion with { Dns = ["1.1.1.1"] }, default).ConfigureAwait(false);

        var changed = await bench.Balancers.ChangeAsync(added.Record!.Id, Group("abroad"), CancellationToken.None);
        var removed = await bench.Balancers.RemoveAsync(added.Record.Id, CancellationToken.None);

        Assert.True(changed.IsOk, changed.Message);
        Assert.Equal("abroad", (await bench.Rules.FindAsync(rule.Record!.Id, CancellationToken.None))?.Outbound);
        Assert.Equal(["1.1.1.1"], (await criteria.FindAsync(criterion.Id, default).ConfigureAwait(false))!.Dns);
        Assert.Equal("balancer-in-use", removed.Code);
    }

    [Fact]
    public async Task AnUnusedBalancerIsNotHeldByResolverSettings()
    {
        using var bench = new Bench();
        var added = await bench.Balancers.AddAsync(Group("home"), default).ConfigureAwait(false);
        await bench.Resolver.SaveAsync(DnsDefaults.Settings with { IsEnabled = true }, default).ConfigureAwait(false);
        Assert.True((await bench.Balancers.RemoveAsync(added.Record!.Id, default).ConfigureAwait(false)).IsOk);
    }

    private static Balancer Group(string name) => BalanceDefaults.Fresh(name) with { Members = ["direct"] };
}
