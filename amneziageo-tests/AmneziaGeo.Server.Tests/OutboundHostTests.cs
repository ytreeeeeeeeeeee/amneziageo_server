using System.Net;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Outbound;

namespace AmneziaGeo.Server.Tests;

public class OutboundHostTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ATunnelIsRaisedInterfaceKeysAddressRouteAndRule()
    {
        var ledger = new Ledger();
        var kernel = new Kernel();
        var host = Host(ledger, kernel);

        await host.ApplyAsync(Tunnel(), CancellationToken.None);

        Assert.Equal(
            [
                "seal", "add awgbor", "address awgbor 10.8.1.5/32", "up awgbor 1380", "route awgbor 42601",
                "rule 42497 42601 10000 True"
            ],
            ledger.Steps);
        Assert.Equal("awgbor", Assert.Single(kernel.Updates).Name);
    }

    [Fact]
    public async Task ASecondServerAddressReplacesOnlyTheEndpointAndStaysWhileItAnswers()
    {
        var ipv4 = IPAddress.Parse("192.0.2.1");
        var ipv6 = IPAddress.Parse("2001:db8::1");
        var ledger = new Ledger();
        var kernel = new Kernel();
        var clock = new Clock(Now);
        var host = new OutboundHost(ledger, [new AwgOutboundDriver(ledger, kernel, clock, resolve: (_, _) => Task.FromResult<IPAddress[]>([ipv4, ipv6]), hasRoute: _ => true)]);
        var outbound = Tunnel() with { Host = "vpn.example.net" };
        await host.ApplyAsync(outbound, CancellationToken.None);
        var first = Assert.Single(Assert.Single(kernel.Updates).Peers).Endpoint;
        Assert.Equal(new IPEndPoint(ipv4, outbound.Port), first);
        Put(first, null);
        var steps = ledger.Steps.ToArray();

        Assert.False(await host.TryAlternateAddressAsync(outbound, CancellationToken.None));
        clock.Now += TimeSpan.FromSeconds(10);
        Assert.False(await host.TryAlternateAddressAsync(outbound, CancellationToken.None));
        clock.Now += TimeSpan.FromSeconds(10);
        Assert.True(await host.TryAlternateAddressAsync(outbound, CancellationToken.None));

        var update = kernel.Updates[1];
        var peer = Assert.Single(update.Peers);
        var second = new IPEndPoint(ipv6, outbound.Port);
        Assert.Equal(second, peer.Endpoint);
        Assert.Equal(outbound.PeerKey, peer.PublicKey);
        Assert.True(peer.UpdateOnly);
        Assert.False(update.ReplacePeers);
        Assert.False(peer.ReplaceAllowedIps);
        Assert.Null(update.PrivateKey);
        Assert.Equal(steps, ledger.Steps);
        Assert.Equal("vpn.example.net", outbound.Host);

        Put(second, clock.Now);
        clock.Now += TimeSpan.FromSeconds(45);
        Assert.False(await host.TryAlternateAddressAsync(outbound, CancellationToken.None));
        await host.ApplyAsync(outbound, CancellationToken.None);
        Assert.Equal(second, Assert.Single(kernel.Updates[2].Peers).Endpoint);

        var roaming = new IPEndPoint(IPAddress.Parse("2001:db8::2"), outbound.Port + 1);
        Put(roaming, clock.Now);
        await host.ApplyAsync(outbound, CancellationToken.None);
        Assert.Equal(roaming, Assert.Single(kernel.Updates[3].Peers).Endpoint);

        void Put(IPEndPoint? point, DateTimeOffset? handshake)
        {
            kernel.Hold(new AwgDevice
            {
                Name = outbound.Name,
                Peers = [new AwgPeer { PublicKey = outbound.PeerKey, Endpoint = point, LastHandshake = handshake }],
            });
        }
    }

    [Fact]
    public async Task ASingleAddressCanLearnAReachableIPv6AddressOnFailure()
    {
        var ipv4 = IPAddress.Parse("192.0.2.1");
        var ipv6 = IPAddress.Parse("2001:db8::1");
        var answers = new[] { ipv4 };
        var routeToIpv6 = false;
        var kernel = new Kernel();
        var clock = new Clock(Now);
        var host = MakeHost(kernel, clock,
            resolve: (_, _) => Task.FromResult(answers), hasRoute: point => point.Address.Equals(ipv4) || routeToIpv6);
        var outbound = Tunnel() with { Host = "vpn.example.net" };
        await host.ApplyAsync(outbound, CancellationToken.None);
        kernel.Hold(new AwgDevice
        {
            Name = outbound.Name,
            Peers = [new AwgPeer { PublicKey = outbound.PeerKey, Endpoint = new IPEndPoint(ipv4, outbound.Port) }],
        });

        Assert.False(await host.TryAlternateAddressAsync(outbound, CancellationToken.None));
        clock.Pass(TimeSpan.FromSeconds(16));
        answers = [ipv4, ipv6];
        Assert.False(await host.TryAlternateAddressAsync(outbound, CancellationToken.None));
        Assert.Single(kernel.Updates);

        routeToIpv6 = true;
        clock.Pass(TimeSpan.FromSeconds(16));
        Assert.True(await host.TryAlternateAddressAsync(outbound, CancellationToken.None));
        Assert.Equal(new IPEndPoint(ipv6, outbound.Port), Assert.Single(kernel.Updates[1].Peers).Endpoint);
    }

    [Fact]
    public async Task ARecentHandshakeKeepsThePrimaryAddress()
    {
        var ipv4 = IPAddress.Parse("192.0.2.1");
        var ipv6 = IPAddress.Parse("2001:db8::1");
        var kernel = new Kernel();
        var clock = new Clock(Now);
        var host = MakeHost(kernel, clock, resolve: (_, _) => Task.FromResult<IPAddress[]>([ipv4, ipv6]), hasRoute: _ => true);
        var outbound = Tunnel() with { Host = "vpn.example.net" };
        await host.ApplyAsync(outbound, CancellationToken.None);
        kernel.Hold(new AwgDevice
        {
            Name = outbound.Name,
            Peers = [new AwgPeer { PublicKey = outbound.PeerKey, Endpoint = new IPEndPoint(ipv4, outbound.Port), LastHandshake = Now }],
        });

        Assert.False(await host.TryAlternateAddressAsync(outbound, CancellationToken.None));
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.False(await host.TryAlternateAddressAsync(outbound, CancellationToken.None));
        Assert.Single(kernel.Updates);
    }

    [Fact]
    public async Task ATunnelTakesItsAddressAloneWhateverTheMaskItCameWith()
    {
        var ledger = new Ledger();
        var host = Host(ledger, new Kernel());

        await host.ApplyAsync(Tunnel() with { Address = ["10.9.0.2/24", "fd00::2/64"] }, CancellationToken.None);

        Assert.Contains("address awgbor 10.9.0.2/32 fd00::2/128", ledger.Steps);
    }

    [Fact]
    public async Task AnInterfaceTheHostAlreadyCarriesIsNotAddedTwice()
    {
        var ledger = new Ledger();
        ledger.Links.Add("awgbor");
        var host = Host(ledger, new Kernel());

        await host.ApplyAsync(Tunnel(), CancellationToken.None);

        Assert.False(ledger.Did("add awgbor"));
        Assert.True(ledger.Did("route"));
    }

    [Fact]
    public async Task AnUpTunnelRepairsItsRouteWithoutReapplyingTheInterface()
    {
        var ledger = new Ledger { RouteChanged = true };
        ledger.Links.Add("awgbor");
        var kernel = new Kernel();
        var driver = new AwgOutboundDriver(ledger, kernel);

        Assert.True(await driver.MendAsync(Tunnel(), CancellationToken.None));

        Assert.Equal(["route awgbor 42601"], ledger.Steps);
        Assert.Empty(kernel.Updates);
    }

    [Fact]
    public async Task AnOutboundThatIsTurnedOffIsTakenOffTheHost()
    {
        var ledger = new Ledger();
        ledger.Links.Add("awgbor");
        var host = Host(ledger, new Kernel());

        var state = await host.ApplyAsync(Tunnel() with { IsEnabled = false }, CancellationToken.None);

        Assert.Equal(["seal", "rule 42497 42601 10000 False", "clear 42601", "remove awgbor"], ledger.Steps);
        Assert.False(state.HasLink);
    }

    [Fact]
    public async Task TakingAnOutboundOffPutsTheSealInPlaceFirst()
    {
        var ledger = new Ledger();
        ledger.Links.Add("awgbor");
        var host = Host(ledger, new Kernel());

        await host.WithdrawAsync(Tunnel(), CancellationToken.None);

        Assert.Equal(["seal", "rule 42497 42601 10000 False", "clear 42601", "remove awgbor"], ledger.Steps);
    }

    [Fact]
    public void ATunnelWhoseInterfaceIsDownCarriesNothing()
    {
        var kernel = new Kernel();
        kernel.Hold(new AwgDevice
        {
            Name = "awgbor",
            Peers =
            [
                new AwgPeer
                {
                    PublicKey = "eOWG0GXBLrpZOZ+FCwCJTvZ5rBEKHZ8NPvxNM3nJPl4=", LastHandshake = Now.AddMinutes(-1)
                }
            ],
        });
        var ledger = new Ledger();
        ledger.Links.Add("awgbor");
        ledger.Down.Add("awgbor");
        var host = Host(ledger, kernel);

        var state = host.State(Tunnel());

        Assert.True(state.HasLink);
        Assert.False(state.IsAlive);
        Assert.False(state.Carries);
        Assert.Equal("the interface 'awgbor' is down", state.Fault);
    }

    [Fact]
    public async Task AnInterfaceThatIsDownIsBroughtUpWithItsAddressAndRoute()
    {
        var ledger = new Ledger();
        ledger.Links.Add("awgbor");
        var host = Host(ledger, new Kernel());

        await host.ApplyAsync(Tunnel(), CancellationToken.None);
        ledger.Steps.Clear();
        ledger.Down.Add("awgbor");

        var mended = await host.MendAsync(Tunnel(), CancellationToken.None);

        Assert.True(mended);
        Assert.Equal(["address awgbor 10.8.1.5/32", "up awgbor 1380", "route awgbor 42601"], ledger.Steps);
        Assert.True(ledger.IsUp("awgbor"));
    }

    [Fact]
    public async Task AnUpInterfaceChecksItsRoutesAndADisabledInterfaceIsLeftAlone()
    {
        var up = new Ledger();
        up.Links.Add("awgbor");
        var off = new Ledger();
        off.Links.Add("awgbor");
        off.Down.Add("awgbor");

        var upHost = Host(up, new Kernel());
        await upHost.ApplyAsync(Tunnel(), CancellationToken.None);
        up.Steps.Clear();
        var upMended = await upHost.MendAsync(Tunnel(), CancellationToken.None);
        var offMended = await Host(off, new Kernel())
            .MendAsync(Tunnel() with { IsEnabled = false }, CancellationToken.None);

        Assert.False(upMended);
        Assert.Equal(["route awgbor 42601"], up.Steps);
        Assert.False(offMended);
        Assert.Empty(off.Steps);
    }

    [Fact]
    public async Task AnInterfaceThatIsGoneIsLaidAgainWithItsKeys()
    {
        var ledger = new Ledger();
        var kernel = new Kernel();
        var host = Host(ledger, kernel);

        await host.ApplyAsync(Tunnel(), CancellationToken.None);
        ledger.Links.Clear();
        ledger.Steps.Clear();
        kernel.Updates.Clear();

        var mended = await host.MendAsync(Tunnel(), CancellationToken.None);

        Assert.True(mended);
        Assert.Equal(
            ["add awgbor", "address awgbor 10.8.1.5/32", "up awgbor 1380", "route awgbor 42601"],
            ledger.Steps);
        Assert.Equal("awgbor", Assert.Single(kernel.Updates).Name);
        Assert.True(ledger.IsUp("awgbor"));
    }

    [Fact]
    public async Task ARuleTheHostLostIsLaidAgainAndSoIsTheSeal()
    {
        var ledger = new Ledger();
        var host = Host(ledger, new Kernel());
        await host.ApplyAsync(Tunnel(), CancellationToken.None);
        var held = await host.KeepRuleAsync(Tunnel(), CancellationToken.None);
        var kept = await host.KeepSealAsync(CancellationToken.None);
        ledger.Rules.Clear();
        ledger.Sealed = false;

        var ruled = await host.KeepRuleAsync(Tunnel(), CancellationToken.None);
        var closed = await host.KeepSealAsync(CancellationToken.None);
        var again = await host.KeepRuleAsync(Tunnel(), CancellationToken.None);
        var twice = await host.KeepSealAsync(CancellationToken.None);

        Assert.False(held || kept);
        Assert.True(ruled && closed);
        Assert.False(again || twice);
        Assert.Equal(OutboundRules.FirstMark, Assert.Single(ledger.Rules));
        Assert.True(ledger.Sealed);
    }

    [Fact]
    public async Task ARuleThePanelDidNotLayIsLeftToTheOneWhoDoes()
    {
        var ledger = new Ledger();
        var host = Host(ledger, new Kernel());

        var early = await host.KeepRuleAsync(Tunnel(), CancellationToken.None);
        var open = await host.KeepSealAsync(CancellationToken.None);
        await host.ApplyAsync(Tunnel(), CancellationToken.None);
        await host.ApplyAsync(Tunnel() with { IsEnabled = false }, CancellationToken.None);
        ledger.Steps.Clear();
        var off = await host.KeepRuleAsync(Tunnel(), CancellationToken.None);

        Assert.False(early || open || off);
        Assert.Empty(ledger.Steps);
        Assert.Empty(ledger.Rules);
    }

    [Fact]
    public async Task AnOutboundThroughTheHostItselfIsNotMended()
    {
        var ledger = new Ledger();
        var host = Host(ledger, new Kernel());
        var local = LocalOutboundDefaults.Direct();
        await host.ApplyAsync(local, CancellationToken.None);
        ledger.Steps.Clear();

        var mended = await host.MendAsync(local, CancellationToken.None);

        Assert.False(mended);
        Assert.Empty(ledger.Steps);
    }

    [Fact]
    public async Task AnOutboundThroughTheHostItselfOnlyTakesTheRule()
    {
        var ledger = new Ledger();
        var host = Host(ledger, new Kernel());

        var state = await host.ApplyAsync(LocalOutboundDefaults.Direct(), CancellationToken.None);

        Assert.Equal(["seal", "rule 42497 254 10000 True"], ledger.Steps);
        Assert.True(state.IsAlive);
    }

    [Fact]
    public async Task AHostThatRefusesAStepLeavesTheReasonOnTheOutbound()
    {
        var ledger = new Ledger { Refuses = "route" };
        var host = Host(ledger, new Kernel());

        var state = await host.ApplyAsync(Tunnel(), CancellationToken.None);

        Assert.False(state.HasLink);
        Assert.Contains("route awgbor", state.Fault, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PuttingEveryOutboundOnTheHostEndsWithTheFirewall()
    {
        var ledger = new Ledger();
        var host = Host(ledger, new Kernel());

        var states = await host.SyncAsync([LocalOutboundDefaults.Direct(), Tunnel()], CancellationToken.None);

        Assert.Equal(2, states.Count);
        Assert.Equal("firewall", ledger.Steps[^1]);
        Assert.Contains("oifname \"awgbor\" masquerade", ledger.Ruleset, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStateOfATunnelIsReadOffTheInterface()
    {
        var kernel = new Kernel();
        kernel.Hold(new AwgDevice
        {
            Name = "awgbor",
            Peers =
            [
                new AwgPeer
                {
                    PublicKey = "eOWG0GXBLrpZOZ+FCwCJTvZ5rBEKHZ8NPvxNM3nJPl4=",
                    Endpoint = new System.Net.IPEndPoint(System.Net.IPAddress.Parse("46.8.237.222"), 51821),
                    LastHandshake = Now.AddMinutes(-1),
                    RxBytes = 4096,
                    TxBytes = 2048,
                },
            ],
        });
        var ledger = new Ledger();
        ledger.Links.Add("awgbor");
        var host = Host(ledger, kernel);

        var state = host.State(Tunnel());

        Assert.True(state.HasLink);
        Assert.True(state.IsAlive);
        Assert.Equal("46.8.237.222:51821", Assert.IsType<AwgOutboundState>(state).Endpoint);
        Assert.Equal(4096ul, state.RxBytes);
        Assert.Equal(2048ul, state.TxBytes);
    }

    [Fact]
    public void TheHostNamesTheOutboundsItCarries()
    {
        var kernel = new Kernel();
        kernel.Hold(new AwgDevice
        {
            Name = "awgbor",
            Peers =
            [
                new AwgPeer
                {
                    PublicKey = "eOWG0GXBLrpZOZ+FCwCJTvZ5rBEKHZ8NPvxNM3nJPl4=",
                    Endpoint = new System.Net.IPEndPoint(System.Net.IPAddress.Parse("46.8.237.222"), 51821),
                    LastHandshake = Now.AddMinutes(-1),
                },
            ],
        });
        var ledger = new Ledger();
        ledger.Links.Add("awgbor");
        var host = Host(ledger, kernel);

        var carrying = host.Carrying([Tunnel(), Tunnel() with { Name = "awgfar" }, LocalOutboundDefaults.Direct()]);

        Assert.Contains("awgbor", carrying);
        Assert.Contains(LocalOutboundDefaults.Direct().Name, carrying);
        Assert.DoesNotContain("awgfar", carrying);
    }

    [Fact]
    public void AnOutboundThroughTheHostCountsNoBytes()
    {
        var host = Host(new Ledger(), new Kernel());

        var state = host.State(Tunnel() with { Name = "direct", Kind = OutboundKind.Local });

        Assert.True(state.HasLink);
        Assert.True(state.IsAlive);
        Assert.Null(state.RxBytes);
    }

    [Fact]
    public void ATunnelCountsItsBytes()
    {
        var host = Host(new Ledger(), new Kernel());

        Assert.NotNull(host.State(Tunnel()).RxBytes);
    }

    [Fact]
    public void AnInterfaceTheHostDoesNotCarryReadsAsMissing()
    {
        var host = Host(new Ledger(), new Kernel());

        var state = host.State(Tunnel());

        Assert.False(state.HasLink);
        Assert.False(state.IsAlive);
        Assert.False(state.Carries);
        Assert.Null(Assert.IsType<AwgOutboundState>(state).LastHandshake);
        Assert.Equal("the interface 'awgbor' is gone", state.Fault);
    }

    [Fact]
    public void AnOutboundThatIsTurnedOffIsNotFaulted()
    {
        var host = Host(new Ledger(), new Kernel());

        var state = host.State(Tunnel() with { IsEnabled = false });

        Assert.False(state.HasLink);
        Assert.Equal(string.Empty, state.Fault);
    }

    [Fact]
    public async Task AnInterfaceCarryingTheServerAloneKeepsItsPeer()
    {
        var ledger = new Ledger();
        ledger.Links.Add("awgbor");
        var kernel = new Kernel();
        kernel.Hold(new AwgDevice { Name = "awgbor", Peers = [new AwgPeer { PublicKey = Tunnel().PeerKey }] });
        var host = Host(ledger, kernel);

        await host.ApplyAsync(Tunnel(), CancellationToken.None);

        Assert.False(Assert.Single(kernel.Updates).ReplacePeers);
    }

    [Fact]
    public async Task AnInterfaceCarryingAnotherPeerHasItsPeersReplaced()
    {
        var ledger = new Ledger();
        ledger.Links.Add("awgbor");
        var kernel = new Kernel();
        kernel.Hold(new AwgDevice
        {
            Name = "awgbor",
            Peers =
            [
                new AwgPeer { PublicKey = Tunnel().PeerKey },
                new AwgPeer { PublicKey = "IVOnjpSCrj9ctUFhwHTlp9GJo0ixYj8f+4KFqzt9n2Q=" }
            ],
        });
        var host = Host(ledger, kernel);

        await host.ApplyAsync(Tunnel(), CancellationToken.None);

        Assert.True(Assert.Single(kernel.Updates).ReplacePeers);
    }

    [Fact]
    public async Task AnInterfaceThatCarriesAnotherObfuscationIsLaidAnewWithTheNewServer()
    {
        var ledger = new Ledger();
        ledger.Links.Add("awgbor");
        var kernel = new Kernel();
        kernel.Hold(new AwgDevice
        {
            Name = "awgbor",
            Obfuscation = new AwgObfuscation
            {
                Jc = 7,
                S3 = 13,
                S4 = 12,
                HeaderProtectionKey = "wHS9TkIlE61wUO3AglOpnvrCIWDQ5vmoa20cbOEW56k=",
            },
            Peers = [new AwgPeer { PublicKey = "IVOnjpSCrj9ctUFhwHTlp9GJo0ixYj8f+4KFqzt9n2Q=" }],
        });
        var host = Host(ledger, kernel);

        await host.ApplyAsync(Profiled(), CancellationToken.None);

        var removed = ledger.Steps.IndexOf("remove awgbor");
        Assert.True(removed >= 0);
        Assert.True(ledger.Steps.IndexOf("add awgbor") > removed);
        var update = Assert.Single(kernel.Updates);
        Assert.Equal(Profiled().PeerKey, Assert.Single(update.Peers).PublicKey);
        Assert.Equal(4, update.Obfuscation!.Jc);
        Assert.Null(update.Obfuscation.HeaderProtectionKey);
    }

    [Fact]
    public async Task AnInterfaceThatCarriesTheObfuscationAndTheServerStays()
    {
        var ledger = new Ledger();
        ledger.Links.Add("awgbor");
        var kernel = new Kernel();
        kernel.Hold(new AwgDevice
        {
            Name = "awgbor",
            Obfuscation = ConfigDevice.Obfuscation(Profiled().Obfuscation),
            Peers = [new AwgPeer { PublicKey = Profiled().PeerKey }],
        });
        var host = Host(ledger, kernel);

        await host.ApplyAsync(Profiled(), CancellationToken.None);

        Assert.False(ledger.Did("remove awgbor"));
        Assert.False(ledger.Did("add awgbor"));
        Assert.False(Assert.Single(kernel.Updates).ReplacePeers);
    }

    [Fact]
    public async Task ASecondHoldOfTheOutboundsWaitsUntilTheFirstIsLetGo()
    {
        var host = Host(new Ledger(), new Kernel());

        var first = await host.HoldAsync(CancellationToken.None);
        var second = host.HoldAsync(CancellationToken.None);
        await Task.Delay(50);
        var waited = !second.IsCompleted;
        first.Dispose();
        using var held = await second.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(waited);
    }

    private static OutboundHost Host(IHostNetwork network, IAwgDevices devices) =>
        new(network, [new LocalOutboundDriver(), new AwgOutboundDriver(network, devices, new Clock(Now))]);

    private static AwgOutboundConfig Profiled() => Tunnel() with
    {
        Obfuscation = new ObfuscationSettings
        {
            Jc = 4,
            Jmin = 40,
            Jmax = 70,
            S1 = 15,
            S2 = 20,
            H1 = "1111",
            H2 = "2222",
            H3 = "3333",
            H4 = "4444",
        },
    };

    private static AwgOutboundConfig Tunnel() => new AwgOutboundConfig()
    {
        Name = "awgbor",
        Kind = OutboundKind.Wg,
        IsEnabled = true,
        Host = "46.8.237.222",
        Port = 51821,
        PrivateKey = "OMMbTfBGZmzVOenkLmL2hFRuMbAG9pOZzTZ4L1H+wF0=",
        PeerKey = "eOWG0GXBLrpZOZ+FCwCJTvZ5rBEKHZ8NPvxNM3nJPl4=",
        Address = ["10.8.1.5/32"],
        Mtu = 1380,
        Keepalive = 25,
        Mark = OutboundRules.FirstMark,
        Table = OutboundRules.FirstTable,
    };
    private static OutboundHost MakeHost(Kernel kernel, TimeProvider clock,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve, Func<IPEndPoint, bool> hasRoute)
    {
        var ledger = new Ledger();
        return new OutboundHost(ledger, [new AwgOutboundDriver(ledger, kernel, clock, resolve: resolve, hasRoute: hasRoute)]);
    }
}
