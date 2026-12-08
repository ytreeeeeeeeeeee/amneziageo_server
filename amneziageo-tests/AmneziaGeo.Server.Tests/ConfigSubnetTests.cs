using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Dal;
using Xunit;

namespace AmneziaGeo.Server.Tests;

public sealed class ConfigSubnetTests
{
    [Theory]
    [InlineData("10.8.0.1/24")]
    [InlineData("10.8.0.129/25")]
    [InlineData("10.8.0.18")]
    [InlineData("10.8.1.1/23")]
    public async Task RefusesAnActiveOverlapEvenOnADifferentPort(string address)
    {
        using var bench = new Bench();
        var original = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg0"), default).ConfigureAwait(false);
        var draft = ConfigDefaults.Fresh("awg1") with { Address = [address], ListenPort = 443 };

        var result = await bench.Configs.AddAsync(draft, default).ConfigureAwait(false);

        Assert.Equal(ConfigOutcome.SubnetOverlap, result.Outcome);
        Assert.Equal("awg1", result.Conflict!.Name);
        Assert.Equal("awg0", result.Conflict.OtherName);
        Assert.Equal("10.8.0.0/24", result.Conflict.OtherRange);
        Assert.Equal(original.Record!.Id, Assert.Single(await bench.Configs.ListAsync(default).ConfigureAwait(false)).Id);
    }

    [Fact]
    public async Task AllowsAnInactiveDraftButChecksBeforeEnablingOrChangingAnActiveInterface()
    {
        using var bench = new Bench();
        var first = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg0"), default).ConfigureAwait(false)).Record!;
        var draft = ConfigDefaults.Fresh("awg1") with { IsEnabled = false, ListenPort = 443 };
        var second = (await bench.Configs.AddAsync(draft, default).ConfigureAwait(false)).Record!;

        var enabling = await bench.Configs.SwitchAsync(second.Id, true, default).ConfigureAwait(false);
        Assert.Equal(ConfigOutcome.SubnetOverlap, enabling.Outcome);
        Assert.False((await bench.Configs.FindAsync(second.Id, default).ConfigureAwait(false))!.IsEnabled);

        var fixedResult = await bench.Configs.ChangeAsync(second.Id, second with { Address = ["10.77.66.1/24"], IsEnabled = true }, default)
            .ConfigureAwait(false);
        Assert.True(fixedResult.IsOk, fixedResult.Message);

        var badChange = await bench.Configs.ChangeAsync(first.Id, first with { Address = ["10.77.66.1/24"] }, default)
            .ConfigureAwait(false);
        Assert.Equal(ConfigOutcome.SubnetOverlap, badChange.Outcome);
        Assert.Equal(first.Address, (await bench.Configs.FindAsync(first.Id, default).ConfigureAwait(false))!.Address);
    }

    [Fact]
    public async Task ReportsAnExistingOverlapAndKeepsItEditableDuringUpgrade()
    {
        using var bench = new Bench();
        var first = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg0"), default).ConfigureAwait(false)).Record!;
        var second = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with { IsEnabled = false, ListenPort = 443 }, default)
            .ConfigureAwait(false)).Record!;
        var legacy = bench.Db.Configs.Single(one => one.Id == second.Id);
        legacy.IsEnabled = true;
        await bench.Db.SaveChangesAsync().ConfigureAwait(false);

        var held = (await bench.Configs.FindAsync(second.Id, default).ConfigureAwait(false))!;
        var configs = await bench.Configs.ListAsync(default).ConfigureAwait(false);
        Assert.Equal(first.Name, ConfigSubnets.Conflict(held, configs)!.OtherName);

        var edit = await bench.Configs.ChangeAsync(held.Id, held with { Host = "vpn.example", Address = ["10.8.0.1", "fd00::1/64"] }, default)
            .ConfigureAwait(false);
        Assert.Equal(ConfigOutcome.SubnetOverlap, edit.Outcome);

        var kept = await bench.Configs.ChangeAsync(held.Id, held with { Host = "vpn.example", Address = ["fd00::1/64", "10.8.0.1/24"] }, default)
            .ConfigureAwait(false);
        Assert.True(kept.IsOk, kept.Message);

        var repaired = await bench.Configs.ChangeAsync(held.Id, kept.Record! with { Address = ["fd00::1/64", "10.77.66.1/24"] }, default)
            .ConfigureAwait(false);
        Assert.True(repaired.IsOk, repaired.Message);
        Assert.Null(ConfigSubnets.Conflict(repaired.Record!, await bench.Configs.ListAsync(default).ConfigureAwait(false)));
        Assert.Equal(first.Address, (await bench.Configs.FindAsync(first.Id, default).ConfigureAwait(false))!.Address);
    }

    [Fact]
    public void DraftSkipsAllocatedNetworksAndKeepsTheOriginalFirstDefault()
    {
        Assert.Equal(ConfigDefaults.Subnet, ConfigSubnets.Suggest([]));
        var held = ConfigDefaults.Fresh("awg0") with { Address = ["10.8.0.1/23", "fd00::1/64"] };
        var reserved = ConfigDefaults.Fresh("awg1") with { IsEnabled = false, Address = ["10.8.2.128/25"] };
        Assert.Equal("10.8.3.1/24", ConfigSubnets.Suggest([held, reserved]));
    }
}
