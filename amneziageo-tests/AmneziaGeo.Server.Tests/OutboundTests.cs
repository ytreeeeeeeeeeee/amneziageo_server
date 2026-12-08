using AmneziaGeo.Server.Api.Outbounds;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Outbound;

namespace AmneziaGeo.Server.Tests;

public class OutboundTests
{
    private const string Sample = """
                                  [Interface]
                                  PrivateKey = OMMbTfBGZmzVOenkLmL2hFRuMbAG9pOZzTZ4L1H+wF0=
                                  Address = 10.8.1.5/32, fd00::5/128
                                  DNS = 1.1.1.1, 8.8.8.8
                                  MTU = 1380
                                  Jc = 4
                                  Jmin = 50
                                  Jmax = 1000
                                  S1 = 76
                                  S2 = 45
                                  H1 = 1234567
                                  H2 = 2234567
                                  H3 = 3234567
                                  H4 = 4234567

                                  [Peer]
                                  PublicKey = eOWG0GXBLrpZOZ+FCwCJTvZ5rBEKHZ8NPvxNM3nJPl4=
                                  PresharedKey = mDrTJlNmwLJvJHm1TQKHKKFAF0eRDhOOP4nHDXBVOgo=
                                  AllowedIPs = 0.0.0.0/0, ::/0
                                  Endpoint = bor.sytes.net:51821
                                  PersistentKeepalive = 25
                                  """;

    [Fact]
    public void ATunnelIsReadOutOfAClientConfiguration()
    {
        var read = AwgOutboundImport.Read(Sample, "awgbor");

        Assert.Null(read.Fault);
        var outbound = read.Outbound!;
        Assert.Equal("awgbor", outbound.Name);
        Assert.Equal(OutboundKind.Wg, outbound.Kind);
        Assert.Equal("bor.sytes.net", outbound.Host);
        Assert.Equal(51821, outbound.Port);
        Assert.Equal(["10.8.1.5/32", "fd00::5/128"], outbound.Address);
        Assert.Equal(["1.1.1.1", "8.8.8.8"], outbound.Dns);
        Assert.Equal(outbound.Dns, read.SuggestedDns);
        Assert.Equal(1380, outbound.Mtu);
        Assert.Equal(25, outbound.Keepalive);
        Assert.Equal(4, outbound.Obfuscation.Jc);
        Assert.Equal(76, outbound.Obfuscation.S1);
        Assert.Equal("4234567", outbound.Obfuscation.H4);
        Assert.Equal(Curve25519.PublicOf(outbound.PrivateKey), outbound.PublicKey);
        Assert.NotEmpty(outbound.PresharedKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[Interface]\nAddress = 10.8.1.5/32")]
    [InlineData("[Interface]\nPrivateKey = OMMbTfBGZmzVOenkLmL2hFRuMbAG9pOZzTZ4L1H+wF0=")]
    public void AConfigurationWithoutAKeyOrAServerIsRefused(string text)
    {
        var read = AwgOutboundImport.Read(text, "awgbor");

        Assert.Null(read.Outbound);
        Assert.Equal("bad-import", read.Fault!.Code);
    }

    [Fact]
    public void AnEndpointWrittenAsAnAddressWithBracketsIsRead()
    {
        var text = Sample.Replace("bor.sytes.net:51821", "[fd00::1]:51821", StringComparison.Ordinal);

        var read = AwgOutboundImport.Read(text, "awgbor");

        Assert.Equal("fd00::1", read.Outbound!.Host);
        Assert.Equal(51821, read.Outbound.Port);
    }

    [Fact]
    public void ATunnelTurnsIntoOnePeerCarryingEverything()
    {
        var outbound = Tunnel() with { Mark = OutboundRules.FirstMark };

        var update = AwgOutboundDevice.Update(outbound,
            new System.Net.IPEndPoint(System.Net.IPAddress.Parse("46.8.237.222"), outbound.Port));

        Assert.Equal(outbound.Name, update.Name);
        Assert.Equal(outbound.PrivateKey, update.PrivateKey);
        Assert.Null(update.Fwmark);
        Assert.True(update.ReplacePeers);
        var peer = Assert.Single(update.Peers);
        Assert.Equal(outbound.PeerKey, peer.PublicKey);
        Assert.Equal("46.8.237.222:51821", peer.Endpoint!.ToString());
        Assert.Equal(25u, peer.PersistentKeepalive!.Value.Low);
        Assert.True(peer.ReplaceAllowedIps);
        Assert.Equal(["0.0.0.0/0", "::/0"], peer.AllowedIps.Select(range => range.ToString()));
    }

    [Fact]
    public void AMarkCarriesItsOwnTableAndItsPlaceInTheRuleList()
    {
        Assert.Equal(OutboundRules.FirstTable, OutboundRules.TableOf(OutboundRules.FirstMark, true));
        Assert.Equal(OutboundRules.FirstTable + 3, OutboundRules.TableOf(OutboundRules.FirstMark + 3, true));
        Assert.Equal(OutboundRules.MainTable, OutboundRules.TableOf(OutboundRules.FirstMark + 3, false));
        Assert.Equal(OutboundRules.FirstPriority, OutboundRules.PriorityOf(OutboundRules.FirstMark));
    }

    [Fact]
    public void ATunnelWithEverythingInPlaceHolds()
    {
        Assert.Null(OutboundRules.Check(Tunnel()));
        Assert.Null(OutboundRules.Check(LocalOutboundDefaults.Direct()));
    }

    [Fact]
    public void AnOutboundAliasIsIndependentOfItsNetworkInterface()
    {
        var outbound = new InterfaceOutbound { Name = "exit-ams", Link = "tt-ams", Kind = "test",
            Mark = OutboundRules.FirstMark, Table = OutboundRules.FirstTable };

        Assert.Null(OutboundRules.Check(outbound));
        Assert.Equal("tt-ams", Assert.Single(OutboundRuleset.Links([outbound], "eth0")));
        Assert.Equal("tt-ams", Assert.Single(OutboundRuleset.Tunnels([outbound])));
        var text = OutboundRuleset.Text([outbound], "eth0");

        Assert.Contains("oifname \"tt-ams\" masquerade", text, StringComparison.Ordinal);
        Assert.Contains("oifname \"tt-ams\" " + OutboundRuleset.Clamp, text, StringComparison.Ordinal);
        Assert.Contains("oifname \"tt-ams\" ct state new ip daddr", text, StringComparison.Ordinal);
        Assert.Contains("iifname { \"tt-ams\" }", text, StringComparison.Ordinal);
        Assert.DoesNotContain("exit-ams", text, StringComparison.Ordinal);
        Assert.Equal("bad-interface-name", OutboundRules.Check(outbound with { Link = "bad\"link" })?.Code);
        Assert.Equal("tt-ams", Assert.Single(OutboundRuleset.Links([outbound, outbound with { Name = "alias" }], "eth0")));
    }

    [Fact]
    public void AwgKeepsItsInterfaceNameAndLocalHasNoInterfaceOfItsOwn()
    {
        var awg = Tunnel();
        Assert.Equal(awg.Name, awg.InterfaceName);
        Assert.True(awg.UsesInterface);
        Assert.Empty(LocalOutboundDefaults.Direct().InterfaceName);
        Assert.False(LocalOutboundDefaults.Direct().UsesInterface);
    }

    private sealed record InterfaceOutbound : OutboundConfig
    {
        public required string Link { get; init; }

        public override string InterfaceName => Link;

        public override OutboundFault? CheckSettings() => null;
    }

    [Theory]
    [InlineData("Name", "bad-interface-name")]
    [InlineData("Kind", "bad-kind")]
    [InlineData("Host", "bad-host")]
    [InlineData("Port", "bad-port")]
    [InlineData("PrivateKey", "bad-key")]
    [InlineData("PeerKey", "bad-peer-key")]
    [InlineData("PresharedKey", "bad-preshared")]
    [InlineData("Address", "bad-address")]
    [InlineData("Dns", "bad-dns")]
    [InlineData("Mtu", "bad-mtu")]
    [InlineData("Keepalive", "bad-keepalive")]
    [InlineData("Mark", "bad-mark")]
    public void ASettingOutOfShapeNamesItself(string setting, string code)
    {
        var outbound = Break(Tunnel(), setting);

        Assert.Equal(code, OutboundRules.Check(outbound)!.Code);
    }

    [Theory]
    [InlineData(false, 1200, null)]
    [InlineData(true, 0, null)]
    [InlineData(true, 1200, "bad-ipv6-mtu")]
    [InlineData(true, 1280, null)]
    public void ALinkedTunnelMtuRespectsItsAddressFamily(bool ipv6, int mtu, string? fault)
    {
        var outbound = Tunnel() with
        {
            Address = ipv6 ? ["10.8.1.5/32", "fd00:891::5/128"] : ["10.8.1.5/32"],
            Mtu = mtu,
        };

        Assert.Equal(fault, OutboundRules.Check(outbound)?.Code);
    }

    [Fact]
    public void AnOutboundWithAHeaderKeyTheKernelWouldRefuseIsNotTaken()
    {
        var tunnel = Tunnel();
        var outbound = tunnel with
        {
            Obfuscation = tunnel.Obfuscation with
            {
                HeaderProtectionKey = Curve25519.Create().PrivateKey, S1 = 15, S2 = 30, S3 = 0, S4 = 0
            },
        };

        Assert.Equal("bad-header-junk", OutboundRules.Check(outbound)!.Code);
    }

    [Fact]
    public void ATableThatDoesNotGoWithTheMarkIsRefused()
    {
        var outbound = Tunnel() with { Table = OutboundRules.FirstTable + 7 };

        Assert.Equal("bad-table", OutboundRules.Check(outbound)!.Code);
    }

    [Fact]
    public void AHandshakeOlderThanTheLimitLeavesTheTunnelDead()
    {
        var now = new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);

        Assert.True(AwgOutboundDevice.Alive(now.AddMinutes(-1), now));
        Assert.False(AwgOutboundDevice.Alive(now.AddMinutes(-5), now));
        Assert.False(AwgOutboundDevice.Alive(null, now));
    }

    [Fact]
    public void TheRulesetMasqueradesAndClampsEveryWayOut()
    {
        var outbounds = (OutboundConfig[])[LocalOutboundDefaults.Direct(), Tunnel()];

        var text = OutboundRuleset.Text(outbounds, "eth0");

        Assert.Contains("table inet " + OutboundRuleset.TableName, text, StringComparison.Ordinal);
        Assert.Contains("delete table inet " + OutboundRuleset.TableName, text, StringComparison.Ordinal);
        Assert.Contains("oifname \"eth0\" masquerade", text, StringComparison.Ordinal);
        Assert.Contains("oifname \"awgbor\" masquerade", text, StringComparison.Ordinal);
        Assert.Contains("oifname \"awgbor\" " + OutboundRuleset.Clamp, text, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRulesetLeavesOutWhatIsTurnedOff()
    {
        var outbounds = (OutboundConfig[])[LocalOutboundDefaults.Direct(), Tunnel() with { IsEnabled = false }];

        Assert.Equal(["eth0"], OutboundRuleset.Links(outbounds, "eth0"));
    }

    [Fact]
    public void TwoOutboundsThroughTheHostItselfNameTheUplinkOnce()
    {
        var outbounds = (OutboundConfig[])
        [
            LocalOutboundDefaults.Direct(),
            LocalOutboundDefaults.Direct() with { Name = "second" },
        ];

        Assert.Equal(["eth0"], OutboundRuleset.Links(outbounds, "eth0"));
    }

    [Fact]
    public void ATunnelToAPlainWireGuardServerCarriesNoObfuscation()
    {
        var outbound = Tunnel() with { Obfuscation = new ObfuscationSettings() };

        Assert.Null(OutboundRules.Check(outbound));
        Assert.Null(AwgOutboundDevice
            .Update(outbound, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, outbound.Port)).Obfuscation);
    }

    [Fact]
    public void ATunnelLetsBackOnlyWhatAnswersTheHost()
    {
        var text = OutboundRuleset.Text([LocalOutboundDefaults.Direct(), Tunnel()], "eth0");

        Assert.Equal(2, Times(text, "iifname { \"awgbor\" } ct state established,related accept"));
        Assert.Equal(2, Times(text, "iifname { \"awgbor\" } drop"));
        Assert.True(
            text.IndexOf("iifname { \"awgbor\" } ct state", StringComparison.Ordinal)
            < text.IndexOf("iifname { \"awgbor\" } drop", StringComparison.Ordinal));
        Assert.DoesNotContain("iifname { \"eth0\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void NothingGoesBackOutTheUplinkItCameIn()
    {
        var text = OutboundRuleset.Text([LocalOutboundDefaults.Direct(), Tunnel() with { IsEnabled = false }], "eth0");

        Assert.Contains("iifname \"eth0\" oifname \"eth0\" drop", text, StringComparison.Ordinal);
        Assert.DoesNotContain("iifname {", text, StringComparison.Ordinal);
        Assert.DoesNotContain("reject", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ATunnelClosesThePrivateNetworksBehindItUnlessToldOtherwise()
    {
        var closed = OutboundRuleset.Text([Tunnel()], "eth0");
        var open = OutboundRuleset.Text([Tunnel() with { ClosePrivate = false }], "eth0");

        Assert.Contains(
            "oifname \"awgbor\" ct state new ip daddr { 10.0.0.0/8, 100.64.0.0/10, 169.254.0.0/16, 172.16.0.0/12, 192.168.0.0/16 } reject",
            closed,
            StringComparison.Ordinal);
        Assert.Contains("oifname \"awgbor\" ct state new ip6 daddr { fc00::/7, fe80::/10 } reject", closed,
            StringComparison.Ordinal);
        Assert.DoesNotContain("reject", open, StringComparison.Ordinal);
        Assert.Contains("iifname { \"awgbor\" } drop", open, StringComparison.Ordinal);
    }

    [Fact]
    public void ANewTunnelClosesThePrivateNetworks()
    {
        Assert.True(AwgOutboundDefaults.Fresh("awgbor").ClosePrivate);
        Assert.True(AwgOutboundImport.Read(Sample, "awgbor").Outbound!.ClosePrivate);
    }

    [Fact]
    public void TheInterfaceTakesEachAddressAlone()
    {
        Assert.Equal(["10.9.0.2/32", "fd00::2/128"], AwgOutboundDevice.Hosts(["10.9.0.2/24", "fd00::2/64"]));
        Assert.Equal(["10.8.1.5/32"], AwgOutboundDevice.Hosts(["10.8.1.5/32"]));
    }

    [Fact]
    public void AnOutboundSentWithoutTheFlagClosesThePrivateNetworks()
    {
        Assert.True(OutboundAnswers.Draft(Asked(null)).ClosePrivate);
        Assert.False(OutboundAnswers.Draft(Asked(false)).ClosePrivate);
    }

    [Fact]
    public void ALocalDraftHasOnlyCommonSettings()
    {
        var request = new LocalOutboundRequest
            { Name = "direct", IsEnabled = true, Dns = ["1.1.1.1"], ClosePrivate = false };
        var outbound = Assert.IsType<LocalOutboundConfig>(OutboundAnswers.Draft(request));
        var response = Answers.Outbound(outbound, null, true);
        Assert.IsType<LocalOutboundResponse>(response);
        Assert.Equal(request.Dns, response.Dns);
        Assert.False(response.ClosePrivate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AwgSettingsKeepTheirOwnContractAndSecretVisibility(bool websocket)
    {
        var tunnel = Tunnel();
        var request = (websocket ? new WsOutboundRequest() : new AwgOutboundRequest()) with
        {
            Name = tunnel.Name, IsEnabled = true, Host = tunnel.Host, Port = tunnel.Port,
            Proxy = websocket ? "wss://proxy.example.net:443" : string.Empty,
            PrivateKey = tunnel.PrivateKey, PeerKey = tunnel.PeerKey,
            PresharedKey = "mDrTJlNmwLJvJHm1TQKHKKFAF0eRDhOOP4nHDXBVOgo=",
            Address = [.. tunnel.Address], Mtu = tunnel.Mtu, Keepalive = tunnel.Keepalive,
            Obfuscation = AmneziaGeo.Server.Api.Configs.ConfigAnswers.Obfuscation(tunnel.Obfuscation, true),
        };
        var outbound = Assert.IsType<AwgOutboundConfig>(OutboundAnswers.Draft(request));
        var response = Assert.IsType<AwgOutboundResponse>(Answers.Outbound(outbound, null, true));
        var hidden = Assert.IsType<AwgOutboundResponse>(Answers.Outbound(outbound, null, false));
        Assert.Equal(request.Kind, response.Kind);
        Assert.Equal(request.Host, response.Host);
        Assert.Equal(request.PrivateKey, response.PrivateKey);
        Assert.Equal(request.PeerKey, response.PeerKey);
        Assert.Equal(request.PresharedKey, response.PresharedKey);
        Assert.Equal(request.Address, response.Address);
        Assert.Equal(request.Obfuscation, response.Obfuscation);
        Assert.Null(hidden.PrivateKey);
        Assert.Null(hidden.PresharedKey);
    }

    private static readonly OutboundAnswers Answers = new([new LocalOutboundResponses(), new AwgOutboundResponses()]);

    private static AwgOutboundRequest Asked(bool? closePrivate) => new()
    {
        Name = "awgbor", IsEnabled = true, Host = "bor.sytes.net", Port = 51821,
        Address = ["10.8.1.5/32"], Mtu = 1380, Keepalive = 25, ProbeEvery = 30, ClosePrivate = closePrivate,
    };

    private static int Times(string text, string part) => text.Split(part).Length - 1;

    private static AwgOutboundConfig Tunnel() => new AwgOutboundConfig()
    {
        Name = "awgbor",
        Kind = OutboundKind.Wg,
        IsEnabled = true,
        Host = "bor.sytes.net",
        Port = 51821,
        PrivateKey = "OMMbTfBGZmzVOenkLmL2hFRuMbAG9pOZzTZ4L1H+wF0=",
        PeerKey = "eOWG0GXBLrpZOZ+FCwCJTvZ5rBEKHZ8NPvxNM3nJPl4=",
        Address = ["10.8.1.5/32"],
        Dns = ["1.1.1.1"],
        Mtu = 1380,
        Keepalive = 25,
        Mark = OutboundRules.FirstMark,
        Table = OutboundRules.FirstTable,
        Obfuscation = new ObfuscationSettings
            { Jc = 4, Jmin = 50, Jmax = 1000, S1 = 76, S2 = 45, H1 = "5", H2 = "6", H3 = "7", H4 = "8" },
    };

    private static OutboundConfig Break(AwgOutboundConfig outbound, string setting) => setting switch
    {
        "Name" => outbound with { Name = "Awg Bor" },
        "Kind" => outbound with { Kind = "socks" },
        "Host" => outbound with { Host = "not a host" },
        "Port" => outbound with { Port = 0 },
        "PrivateKey" => outbound with { PrivateKey = "short" },
        "PeerKey" => outbound with { PeerKey = "short" },
        "PresharedKey" => outbound with { PresharedKey = "short" },
        "Address" => outbound with { Address = ["10.8.1.5/64"] },
        "Dns" => outbound with { Dns = ["nameserver"] },
        "Mtu" => outbound with { Mtu = 60 },
        "Keepalive" => outbound with { Keepalive = -1 },
        _ => outbound with { Mark = 1, Table = OutboundRules.TableOf(1, true) },
    };
}
