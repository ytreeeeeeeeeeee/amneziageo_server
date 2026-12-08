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
