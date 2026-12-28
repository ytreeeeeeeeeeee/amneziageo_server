using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Outbound;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AmneziaGeo.Server.Tests;

public sealed class TunnelAddressConflictTests
{
    [Theory]
    [InlineData("10.8.0.5/24", "10.8.0.5/32")]
    [InlineData("fd00:0:0:0:0:0:cafe:5/112", "fd00::cafe:5/128")]
    public async Task OutboundCannotClaimAnActiveClientAddress(string imported, string address)
    {
        using var bench = new Bench();
        var endpoint = await InterfaceAsync(bench).ConfigureAwait(false);
        var client = await bench.Clients.AddAsync(Milena(endpoint.Id), default).ConfigureAwait(false);
        Assert.True(client.IsOk, client.Message);

        var failed = await bench.Outbounds.AddAsync(Linked(imported), default).ConfigureAwait(false);

        Assert.Equal(OutboundOutcome.AddressTaken, failed.Outcome);
        Assert.Equal(TunnelAddressConflict.Error, failed.Code);
        Assert.Equal(new TunnelAddressConflict("panel.sytes.net", address, "milena-pc", address), failed.AddressConflict);
        Assert.Single(await bench.Outbounds.ListAsync(default).ConfigureAwait(false));
        Assert.Equal(client.Record!.Address, (await bench.Clients.FindAsync(client.Record.Id, default).ConfigureAwait(false))!.Address);
    }

    [Theory]
    [InlineData("10.8.0.5/32")]
    [InlineData("fd00::cafe:5/128")]
    public async Task ClientSaveAndImportCannotClaimAnActiveOutboundAddress(string address)
    {
        using var bench = new Bench();
        var endpoint = await InterfaceAsync(bench).ConfigureAwait(false);
        var link = await bench.Outbounds.AddAsync(Linked(address), default).ConfigureAwait(false);
        Assert.True(link.IsOk, link.Message);

        var failed = await bench.Clients.AddAsync(Milena(endpoint.Id), default).ConfigureAwait(false);
        var invalidImport = await bench.Clients.ImportAsync(Milena(endpoint.Id), default).ConfigureAwait(false);
        var untouched = await bench.Clients.ListAsync(default).ConfigureAwait(false);
        var unique = await bench.Clients.AddAsync(Milena(endpoint.Id) with { Address = ["10.8.0.4/32", "fd00::cafe:4/128"] }, default)
            .ConfigureAwait(false);

        Assert.Equal(ClientOutcome.AddressTaken, failed.Outcome);
        Assert.Equal(ClientOutcome.AddressTaken, invalidImport.Outcome);
        Assert.Equal(new TunnelAddressConflict("milena-pc", address, "panel.sytes.net", address), failed.AddressConflict);
        Assert.Empty(untouched);
        Assert.True(unique.IsOk, unique.Message);
        Assert.Equal(Assert.IsType<AwgOutboundConfig>(link.Record).Address, Assert.IsType<AwgOutboundConfig>(await bench.Outbounds.FindAsync(link.Record!.Id, default).ConfigureAwait(false)).Address);
    }

    [Fact]
    public async Task AddressEditsKeepPreviouslyWorkingSettingsWhenRefused()
    {
        using var bench = new Bench();
        var endpoint = await InterfaceAsync(bench).ConfigureAwait(false);
        var client = (await bench.Clients.AddAsync(Milena(endpoint.Id), default).ConfigureAwait(false)).Record!;
        var link = Assert.IsType<AwgOutboundConfig>((await bench.Outbounds.AddAsync(Linked("10.8.0.250/32"), default).ConfigureAwait(false)).Record);

        var badLink = await bench.Outbounds.ChangeAsync(link.Id, link with { Address = ["10.8.0.5/32"] }, default)
            .ConfigureAwait(false);
        var badClient = await bench.Clients.ChangeAsync(client.Id, client with { Address = ["10.8.0.250/32", "fd00::cafe:5/128"] }, default)
            .ConfigureAwait(false);
        var badEndpoint = await bench.Configs.ChangeAsync(endpoint.Id, endpoint with { Address = ["10.8.0.250/24", "fd00::cafe:1/112"] }, default)
            .ConfigureAwait(false);

        Assert.Equal(OutboundOutcome.AddressTaken, badLink.Outcome);
        Assert.Equal(ClientOutcome.AddressTaken, badClient.Outcome);
        Assert.Equal(ConfigOutcome.AddressTaken, badEndpoint.Outcome);
        Assert.Equal(client.Address, (await bench.Clients.FindAsync(client.Id, default).ConfigureAwait(false))!.Address);
        Assert.Equal(link.Address, Assert.IsType<AwgOutboundConfig>(await bench.Outbounds.FindAsync(link.Id, default).ConfigureAwait(false)).Address);
        Assert.Equal(endpoint.Address, (await bench.Configs.FindAsync(endpoint.Id, default).ConfigureAwait(false))!.Address);
    }

    [Fact]
    public async Task EnablingAnInterfaceChecksItsEnabledClients()
    {
        using var bench = new Bench();
        var endpoint = await InterfaceAsync(bench, enabled: false).ConfigureAwait(false);
        var client = await bench.Clients.AddAsync(Milena(endpoint.Id), default).ConfigureAwait(false);
        var link = await bench.Outbounds.AddAsync(Linked("fd00::cafe:5/128"), default).ConfigureAwait(false);
        Assert.True(client.IsOk, client.Message);
        Assert.True(link.IsOk, link.Message);

        var refused = await bench.Configs.SwitchAsync(endpoint.Id, true, default).ConfigureAwait(false);

        Assert.Equal(ConfigOutcome.AddressTaken, refused.Outcome);
        Assert.Equal("milena-pc", refused.AddressConflict!.Name);
        Assert.False((await bench.Configs.FindAsync(endpoint.Id, default).ConfigureAwait(false))!.IsEnabled);
    }

    [Fact]
    public async Task EnablingADisabledTunnelOrClientValidatesBeforeWriting()
    {
        using var bench = new Bench();
        var endpoint = await InterfaceAsync(bench).ConfigureAwait(false);
        var client = (await bench.Clients.AddAsync(Milena(endpoint.Id), default).ConfigureAwait(false)).Record!;
        var link = (await bench.Outbounds.AddAsync(Linked("10.8.0.5/32") with { IsEnabled = false }, default)
            .ConfigureAwait(false)).Record!;

        var linkedRefusal = await bench.Outbounds.SwitchAsync(link.Id, true, default).ConfigureAwait(false);
        Assert.Equal(OutboundOutcome.AddressTaken, linkedRefusal.Outcome);
        Assert.False(Assert.IsType<AwgOutboundConfig>(await bench.Outbounds.FindAsync(link.Id, default).ConfigureAwait(false)).IsEnabled);

        Assert.True((await bench.Clients.SwitchAsync(client.Id, false, default).ConfigureAwait(false)).IsOk);
        Assert.True((await bench.Outbounds.SwitchAsync(link.Id, true, default).ConfigureAwait(false)).IsOk);
        var clientRefusal = await bench.Clients.SwitchAsync(client.Id, true, default).ConfigureAwait(false);

        Assert.Equal(ClientOutcome.AddressTaken, clientRefusal.Outcome);
        Assert.False((await bench.Clients.FindAsync(client.Id, default).ConfigureAwait(false))!.IsEnabled);
    }

    [Fact]
    public async Task ReportsLegacyCollisionsAndAllowsTheirRepair()
    {
        using var bench = new Bench();
        var endpoint = await InterfaceAsync(bench).ConfigureAwait(false);
        var client = (await bench.Clients.AddAsync(Milena(endpoint.Id), default).ConfigureAwait(false)).Record!;
        var link = Assert.IsType<AwgOutboundConfig>((await bench.Outbounds.AddAsync(Linked("10.8.0.250/32"), default).ConfigureAwait(false)).Record);
        await bench.Db.Outbounds.OfType<AwgOutboundEntity>().Where(one => one.Id == link.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(one => one.Address, "10.8.0.5/32")).ConfigureAwait(false);
        bench.Db.ChangeTracker.Clear();

        var conflict = Assert.Single(await TunnelAddressConflicts.ListAsync(bench.Db, default).ConfigureAwait(false));
        Assert.Equal(new TunnelAddressConflict("panel.sytes.net", "10.8.0.5/32", "milena-pc", "10.8.0.5/32"), conflict);
        var held = Assert.IsType<AwgOutboundConfig>(await bench.Outbounds.FindAsync(link.Id, default).ConfigureAwait(false));
        var edit = await bench.Outbounds.ChangeAsync(link.Id, held with { Keepalive = 20 }, default).ConfigureAwait(false);
        Assert.True(edit.IsOk, edit.Message);
        var repaired = await bench.Outbounds.ChangeAsync(link.Id, held with { Address = ["10.8.0.250/32"] }, default).ConfigureAwait(false);
        Assert.True(repaired.IsOk, repaired.Message);
        Assert.Empty(await TunnelAddressConflicts.ListAsync(bench.Db, default).ConfigureAwait(false));
        Assert.Equal(client.Address, (await bench.Clients.FindAsync(client.Id, default).ConfigureAwait(false))!.Address);
    }

    [Fact]
    public async Task AutomaticallyAllocatedIpv4AndIpv6SkipAddressesHeldByOutbound()
    {
        using var bench = new Bench();
        var endpoint = await InterfaceAsync(bench).ConfigureAwait(false);
        var linked = await bench.Outbounds.AddAsync(Linked("10.8.0.2/32") with { Address = ["10.8.0.2/32", "fd00::cafe:3/128"] }, default)
            .ConfigureAwait(false);
        Assert.True(linked.IsOk, linked.Message);

        var added = await bench.Clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "free"), default).ConfigureAwait(false);

        Assert.True(added.IsOk, added.Message);
        Assert.Equal(2, added.Record!.Address.Count);
        Assert.DoesNotContain("10.8.0.2/32", added.Record.Address);
        Assert.DoesNotContain("fd00::cafe:3/128", added.Record.Address);
        Assert.Empty(await TunnelAddressConflicts.ListAsync(bench.Db, default).ConfigureAwait(false));
    }

    [Fact]
    public async Task ConcurrentClientAndOutboundWritersCannotBothClaimTheAddress()
    {
        using var bench = new Bench();
        var endpoint = await InterfaceAsync(bench).ConfigureAwait(false);
        using var clientScope = bench.Scopes.CreateScope();
        using var outboundScope = bench.Scopes.CreateScope();
        var clients = clientScope.ServiceProvider.GetRequiredService<ClientStore>();
        var outbounds = outboundScope.ServiceProvider.GetRequiredService<OutboundStore>();
        using var barrier = new Barrier(2);
        var client = Task.Run(async () =>
        {
            barrier.SignalAndWait();
            return await clients.AddAsync(Milena(endpoint.Id), default).ConfigureAwait(false);
        });
        var outbound = Task.Run(async () =>
        {
            barrier.SignalAndWait();
            return await outbounds.AddAsync(Linked("10.8.0.5/32"), default).ConfigureAwait(false);
        });
        await Task.WhenAll(client, outbound).ConfigureAwait(false);

        var clientResult = await client.ConfigureAwait(false);
        var outboundResult = await outbound.ConfigureAwait(false);
        Assert.NotEqual(clientResult.IsOk, outboundResult.IsOk);
        Assert.Equal(TunnelAddressConflict.Error, clientResult.IsOk ? outboundResult.Code : clientResult.Code);
    }

    private static async Task<ServerConfig> InterfaceAsync(Bench bench, bool enabled = true)
    {
        var result = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg3") with
        {
            IsEnabled = enabled,
            Address = ["10.8.0.1/24", "fd00::cafe:1/112"],
        }, default).ConfigureAwait(false);
        Assert.True(result.IsOk, result.Message);
        return result.Record!;
    }

    private static TunnelClient Milena(long interfaceId) =>
        ClientDefaults.Fresh(interfaceId, "milena-pc") with { Address = ["10.8.0.5/32", "fd00::cafe:5/128"] };

    private static AwgOutboundConfig Linked(string address) => AwgOutboundDefaults.Fresh("panel.sytes.net", OutboundKind.Wg) with
    {
        IsEnabled = true,
        Host = "panel.sytes.net",
        Port = 51820,
        Address = [address],
        PeerKey = Curve25519.Create().PublicKey,
    };
}
