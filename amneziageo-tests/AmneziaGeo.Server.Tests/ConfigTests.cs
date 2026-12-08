using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Tests;

public class ConfigTests
{
    [Fact]
    public void AFreshEndpointHoldsTogether()
    {
        var config = ConfigDefaults.Fresh("awg1");

        Assert.Null(ConfigRules.Check(config));
        Assert.Equal(config.PublicKey, Curve25519.PublicOf(config.PrivateKey));
        Assert.Equal(ConfigDefaults.ListenPort, config.ListenPort);
        Assert.Equal([ConfigDefaults.Subnet], config.Address);
        Assert.Equal(1, config.Obfuscation.Jc);
    }

    [Fact]
    public void AFreshEndpointCarriesObfuscationOfItsOwn()
    {
        var one = ConfigDefaults.Obfuscation();
        var other = ConfigDefaults.Obfuscation();

        var types = new[] { one.H1, one.H2, one.H3, one.H4 };
        Assert.Equal(4, types.Distinct(StringComparer.Ordinal).Count());
        Assert.All(types, type => Assert.True(AwgRange.TryParse(type, out var span) && !span.IsOne));
        Assert.All(types, type => { _ = AwgRange.TryParse(type, out var span); Assert.InRange((long)span.High, (long)ConfigRules.LowestType, (long)ConfigDefaults.HighestFreshType); });
        Assert.NotEqual(types, [other.H1, other.H2, other.H3, other.H4]);
        Assert.NotEqual(one.S1 + ConfigRules.HandshakeGap, one.S2);
    }

    [Fact]
    public void AFreshEndpointHidesItsHeaders()
    {
        var one = ConfigDefaults.Fresh("awg1");
        var other = ConfigDefaults.Fresh("awg2");

        Assert.True(Curve25519.IsKey(one.Obfuscation.HeaderProtectionKey));
        Assert.NotEqual(one.Obfuscation.HeaderProtectionKey, other.Obfuscation.HeaderProtectionKey);
        Assert.All(new[] { one, other }, config =>
        {
            Assert.Null(ConfigRules.Check(config));
            Assert.Equal(ConfigDefaults.ProtectedMtu, config.Mtu);
            Assert.InRange(config.Obfuscation.S4, ConfigRules.HeaderNonce, ConfigDefaults.MaxTransportJunk);
            Assert.All(new[] { config.Obfuscation.S1, config.Obfuscation.S2, config.Obfuscation.S3 },
                size => Assert.True(size >= ConfigRules.HeaderNonce));
        });
    }

    [Fact]
    public void AFreshEndpointIncludesTheEngineTimings()
    {
        var config = ConfigDefaults.Fresh("awg1");
        var shape = config.Obfuscation;

        Assert.Null(ConfigRules.Check(config));
        Assert.Equal("0", shape.ContentPaddingAddition);
        Assert.Equal("120", shape.RekeyAfterTime);
        Assert.Equal("5", shape.RekeyTimeout);
        Assert.Equal("180", shape.RejectAfterTime);
        Assert.Equal("10", shape.KeepaliveTimeout);
        Assert.Equal("18", shape.MaxHandshakeAttempts);
        Assert.NotNull(shape.I1);
        Assert.All(new[] { shape.I2, shape.I3, shape.I4, shape.I5 }, value => Assert.True(string.IsNullOrEmpty(value)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public async Task AnExistingEndpointKeepsItsObfuscationOverrides(int junkCount)
    {
        using var bench = new Bench();
        var fresh = ConfigDefaults.Fresh("awg1");
        var original = fresh.Obfuscation with
        {
            Jc = junkCount,
            I1 = null,
            HeaderProtectionKey = string.Empty,
            S3 = 0,
            S4 = 0,
            ContentPaddingAddition = string.Empty,
            RekeyAfterTime = string.Empty,
            RekeyTimeout = string.Empty,
            RejectAfterTime = string.Empty,
            KeepaliveTimeout = string.Empty,
            MaxHandshakeAttempts = string.Empty,
        };

        var added = await bench.Configs.AddAsync(fresh with { Obfuscation = original }, default).ConfigureAwait(false);
        Assert.True(added.IsOk);
        var found = await bench.Configs.FindAsync(added.Record!.Id, default).ConfigureAwait(false);

        Assert.Equal(original, found!.Obfuscation);
    }

    [Theory]
    [InlineData("", "the name is empty")]
    [InlineData("awg1234567890123", "longer than")]
    public void ANameOutsideTheShapeIsRefused(string name, string part)
    {
        Assert.Contains(part, ConfigRules.CheckName(name)!.Message);
    }

    [Fact]
    public void APortOutsideTheRangeIsRefused()
    {
        Assert.Contains("port", Check(config => config with { ListenPort = 0 }));
        Assert.Contains("port", Check(config => config with { ListenPort = 70000 }));
        Assert.Null(Check(config => config with { ListenPort = 65535 }));
    }

    [Fact]
    public void AnAddressThatIsNotARangeIsRefused()
    {
        Assert.Contains("not an address range", Check(config => config with { Address = ["10.8.0.1/64"] }));
        Assert.Contains("carries no address range", Check(config => config with { Address = [] }));
        Assert.Contains("not a name server", Check(config => config with { Dns = ["1.1.1.1/24"] }));
        Assert.Null(Check(config => config with { Address = ["10.8.0.1/24", "fd00::1/64"], Dns = [] }));
    }

    [Fact]
    public void APacketSizeOutsideTheRangeIsRefused()
    {
        Assert.Contains("packet size", Check(config => config with { Mtu = 100 }));
        Assert.Contains("packet size", Check(config => config with { Mtu = 20000 }));
        Assert.Null(Check(config => config with { Mtu = 0 }));
    }

    [Theory]
    [InlineData(false, 576, null)]
    [InlineData(false, 1200, null)]
    [InlineData(true, 0, null)]
    [InlineData(true, 1279, "bad-ipv6-mtu")]
    [InlineData(true, 1280, null)]
    public void AnInterfaceMtuRespectsItsAddressFamily(bool ipv6, int mtu, string? fault)
    {
        var config = ConfigDefaults.Fresh("awg891") with
        {
            Address = ipv6 ? ["10.89.1.1/24", "fd00:891::1/64"] : ["10.89.1.1/24"],
            Mtu = mtu,
        };

        Assert.Equal(fault, ConfigRules.Check(config)?.Code);
    }

    [Fact]
    public void AKeyThatIsNotThirtyTwoBytesIsRefused()
    {
        Assert.Contains("private key", Check(config => config with { PrivateKey = "short" }));
        Assert.Contains("private key", Check(config => config with { PrivateKey = string.Empty }));
    }

    [Fact]
    public void APacketTypeAboveTheSignedRangeIsTaken()
    {
        Assert.Equal(string.Empty, Obfuscation(one => one with { H1 = "3000000000-3000065536", H4 = "4294967295" }));
        Assert.Contains("neither a number nor a span", Obfuscation(one => one with { H1 = "4294967296" }));
    }

    [Fact]
    public void ObfuscationThatMakesPacketsAlikeIsRefused()
    {
        Assert.Contains("makes the two alike", Obfuscation(one => one with { S1 = 50, S2 = 50 + ConfigRules.HandshakeGap }));
        Assert.Contains("two packet types are the same", Obfuscation(one => one with { H1 = "100", H2 = "90-110" }));
        Assert.Contains("packet type is outside", Obfuscation(one => one with { H3 = "4" }));
        Assert.Contains("neither a number nor a span", Obfuscation(one => one with { H4 = "many" }));
        Assert.Contains("a timing is neither", Obfuscation(one => one with { RekeyTimeout = "5-" }));
        Assert.Contains("header protection key", Obfuscation(one => one with { HeaderProtectionKey = "short" }));
        Assert.Contains("junk packet count", Obfuscation(one => one with { Jc = 500 }));
        Assert.Contains("junk packet size", Obfuscation(one => one with { Jmin = 900, Jmax = 100 }));
        Assert.Contains("junk prepended", Obfuscation(one => one with { S3 = 5000 }));
    }

    [Fact]
    public void AHeaderKeyWantsTheJunkOfEveryPacketTheKernelDoes()
    {
        var key = Curve25519.Create().PrivateKey;

        Assert.Equal("bad-header-junk", ObfuscationCode(one => one with { HeaderProtectionKey = key, S1 = 15, S2 = 30, S3 = 13, S4 = 0 }));
        Assert.Equal("bad-header-junk", ObfuscationCode(one => one with { HeaderProtectionKey = key, S1 = 11, S2 = 30, S3 = 13, S4 = 12 }));
        Assert.Null(ObfuscationCode(one => one with { HeaderProtectionKey = key, S1 = 15, S2 = 30, S3 = 13, S4 = ConfigRules.HeaderNonce }));
        Assert.Null(ObfuscationCode(one => one with { HeaderProtectionKey = string.Empty, S3 = 0, S4 = 0 }));
    }

    [Fact]
    public async Task AnEndpointWithAHeaderKeyTheKernelWouldRefuseIsNotTaken()
    {
        using var bench = new Bench();
        var fresh = ConfigDefaults.Fresh("awg1");

        var refused = await bench.Configs.AddAsync(
            fresh with { Obfuscation = fresh.Obfuscation with { HeaderProtectionKey = Curve25519.Create().PrivateKey, S3 = 0, S4 = 0 } },
            default);

        Assert.Equal("bad-header-junk", refused.Code);
    }

    [Fact]
    public async Task AnEndpointIsHeldAndGivenBack()
    {
        using var bench = new Bench();

        var added = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default);

        Assert.True(added.IsOk);
        var found = await bench.Configs.FindAsync(added.Record!.Id, default);
        Assert.Equal("awg1", found!.Name);
        Assert.Equal(added.Record.PrivateKey, found.PrivateKey);
        Assert.Equal([.. ConfigDefaults.AllowedIps], found.AllowedIps);
        Assert.Single(await bench.Configs.ListAsync(default));
    }

    [Fact]
    public async Task TheFirstEndpointIsTheDefaultAndTheNextIsNot()
    {
        using var bench = new Bench();

        var first = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg0"), default)).Record!;
        var second = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with { ListenPort = 443, Address = ["10.0.1.1/24"] }, default)).Record!;

        Assert.True(first.IsDefault);
        Assert.False(second.IsDefault);
        Assert.Equal(["awg0"], Defaults(await bench.Configs.ListAsync(default)));
    }

    [Fact]
    public async Task MakingAnEndpointTheDefaultTakesTheMarkFromTheOther()
    {
        using var bench = new Bench();
        await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg0"), default);
        var second = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with { ListenPort = 443, Address = ["10.0.1.1/24"] }, default)).Record!;

        var made = await bench.Configs.DefaultAsync(second.Id, default);
        var missing = await bench.Configs.DefaultAsync(99, default);

        Assert.True(made.IsOk);
        Assert.True(made.Record!.IsDefault);
        Assert.Equal(["awg1"], Defaults(await bench.Configs.ListAsync(default)));
        Assert.Equal("unknown-config", missing.Code);
    }

    [Fact]
    public async Task AnEndpointAddedOrChangedAsTheDefaultTakesTheMarkAndAChangeDoesNotDropIt()
    {
        using var bench = new Bench();
        var first = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg0"), default)).Record!;

        var second = (await bench.Configs.AddAsync(
            ConfigDefaults.Fresh("awg1") with { ListenPort = 443, Address = ["10.0.1.1/24"], IsDefault = true },
            default)).Record!;
        var after = Defaults(await bench.Configs.ListAsync(default));
        await bench.Configs.ChangeAsync(first.Id, first with { IsDefault = true }, default);
        var back = Defaults(await bench.Configs.ListAsync(default));
        await bench.Configs.ChangeAsync(first.Id, first with { IsDefault = false, Mtu = 1300 }, default);

        Assert.True(second.IsDefault);
        Assert.Equal(["awg1"], after);
        Assert.Equal(["awg0"], back);
        Assert.Equal(["awg0"], Defaults(await bench.Configs.ListAsync(default)));
    }

    [Fact]
    public async Task RemovingTheDefaultEndpointHandsTheMarkToTheNextInOrder()
    {
        using var bench = new Bench();
        var first = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg0"), default)).Record!;
        await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg2") with { ListenPort = 443, Address = ["10.0.2.1/24"] }, default);
        await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with { ListenPort = 444, Address = ["10.0.1.1/24"] }, default);

        await bench.Configs.RemoveAsync(first.Id, default);

        Assert.Equal(["awg2"], Defaults(await bench.Configs.ListAsync(default)));
    }

    [Fact]
    public async Task AnEndpointIsTurnedOffAndOnWithoutItsOtherSettingsMoving()
    {
        using var bench = new Bench();
        var added = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default);

        var off = await bench.Configs.SwitchAsync(added.Record!.Id, false, default);
        var on = await bench.Configs.SwitchAsync(added.Record.Id, true, default);

        Assert.False(off.Record!.IsEnabled);
        Assert.True(on.Record!.IsEnabled);
        Assert.Equal(added.Record.PrivateKey, on.Record.PrivateKey);
        Assert.Equal(added.Record.ListenPort, on.Record.ListenPort);
        Assert.Equal(ConfigOutcome.Unknown, (await bench.Configs.SwitchAsync(added.Record.Id + 100, true, default)).Outcome);
    }

    [Fact]
    public async Task TheWebSocketOfAnEndpointIsTurnedOffWithoutItsOtherSettingsMoving()
    {
        using var bench = new Bench();
        var added = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with { WebSocket = true, ServicesPort = 8446 }, default);

        var off = await bench.Configs.WebSocketAsync(added.Record!.Id, false, default);

        Assert.False(off.Record!.WebSocket);
        Assert.False((await bench.Configs.FindAsync(added.Record.Id, default))!.WebSocket);
        Assert.True(off.Record.IsEnabled);
        Assert.Equal(8446, off.Record.ServicesPort);
        Assert.Equal(added.Record.PrivateKey, off.Record.PrivateKey);
        Assert.Equal(ConfigOutcome.Unknown, (await bench.Configs.WebSocketAsync(added.Record.Id + 100, false, default)).Outcome);
    }

    [Fact]
    public async Task AnEndpointIsHeldOpenWithoutItsOtherSettingsMoving()
    {
        using var bench = new Bench();
        var added = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with { ServicesPort = 8446 }, default);

        var opened = await bench.Configs.OpenedAsync(added.Record!.Id, true, default);

        Assert.True(opened.Record!.Opened);
        Assert.True((await bench.Configs.FindAsync(added.Record.Id, default))!.Opened);
        Assert.Equal(8446, opened.Record.ServicesPort);
        Assert.Equal(added.Record.ListenPort, opened.Record.ListenPort);
        Assert.Equal(added.Record.PrivateKey, opened.Record.PrivateKey);
        Assert.Equal(ConfigOutcome.Unknown, (await bench.Configs.OpenedAsync(added.Record.Id + 100, true, default)).Outcome);
    }

    [Fact]
    public async Task AnEndpointTakesTheNameOfAnotherOnlyOnce()
    {
        using var bench = new Bench();
        await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default);

        var again = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default);

        Assert.Equal(ConfigOutcome.NameTaken, again.Outcome);
    }

    [Fact]
    public async Task SettingsOutsideTheRulesDoNotReachTheDatabase()
    {
        using var bench = new Bench();

        var refused = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with { ListenPort = 0 }, default);

        Assert.Equal(ConfigOutcome.Invalid, refused.Outcome);
        Assert.Empty(await bench.Configs.ListAsync(default));
    }

    [Fact]
    public async Task AChangedEndpointCarriesTheKeyThatBelongsToIt()
    {
        using var bench = new Bench();
        var added = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default);
        var pair = Curve25519.Create();

        var changed = await bench.Configs.ChangeAsync(
            added.Record!.Id,
            added.Record with { Name = "awg2", ListenPort = 51821, PrivateKey = pair.PrivateKey, PublicKey = string.Empty },
            default);

        Assert.True(changed.IsOk);
        Assert.Equal("awg2", changed.Record!.Name);
        Assert.Equal(51821, changed.Record.ListenPort);
        Assert.Equal(pair.PublicKey, changed.Record.PublicKey);
        Assert.True(changed.Record.UpdatedUtc >= changed.Record.CreatedUtc);
    }

    [Fact]
    public async Task ARenamedEndpointCarriesItsNameIntoTheRules()
    {
        using var bench = new Bench();
        var added = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default);
        var rule = await bench.Rules.AddAsync(
            RouteDefaults.Fresh("home") with { Action = RouteAction.Direct, Inbounds = ["awg1", "awg9"] },
            default);

        var changed = await bench.Configs.ChangeAsync(added.Record!.Id, added.Record with { Name = "awg2" }, default);

        Assert.True(changed.IsOk, changed.Message);
        Assert.Equal(["awg2", "awg9"], (await bench.Rules.FindAsync(rule.Record!.Id, default))!.Inbounds);
    }

    [Fact]
    public async Task AnEndpointThatIsGoneIsRefused()
    {
        using var bench = new Bench();

        Assert.Equal(ConfigOutcome.Unknown, (await bench.Configs.RemoveAsync(7, default)).Outcome);
        Assert.Equal(ConfigOutcome.Unknown, (await bench.Configs.ChangeAsync(7, ConfigDefaults.Fresh("awg1"), default)).Outcome);

        var added = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default);
        Assert.True((await bench.Configs.RemoveAsync(added.Record!.Id, default)).IsOk);
        Assert.Empty(await bench.Configs.ListAsync(default));
    }


    [Fact]
    public async Task DistinctKeysShareOnePublicUdpPort()
    {
        using var bench = new Bench();
        var first = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default)).Record!;
        var again = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg2") with { ListenPort = first.ListenPort, Address = ["10.8.1.1/24"] }, default);
        Assert.True(again.IsOk, again.Message);
        Assert.Equal(first.ListenPort, again.Record!.ListenPort);
        Assert.NotEqual(first.PublicKey, again.Record.PublicKey);
        var duplicate = await bench.Configs.AddAsync(first with { Name = "awg3" }, default);
        Assert.Equal("udp-identity-taken", duplicate.Code);
        Assert.Equal(2, (await bench.Configs.ListAsync(default)).Count);
    }

    [Fact]
    public async Task TwoEndpointsServeOnOneServicesPort()
    {
        using var bench = new Bench();
        var first = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default);

        var second = await bench.Configs.AddAsync(
            ConfigDefaults.Fresh("awg2") with { ListenPort = 51821, ServicesPort = first.Record!.ListenPort, Address = ["10.8.1.1/24"] },
            default);

        Assert.True(second.IsOk);
        Assert.Equal(first.Record.ListenPort, second.Record!.ServicesPort);
    }

    [Fact]
    public async Task AnEndpointSharesThePortOfAPanelThatSitsAtTheRoot()
    {
        using var bench = new Bench();
        await bench.Panel.SaveAsync(PanelDefaults.Settings with { Port = 8443, Path = string.Empty }, default);

        var shared = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with { ServicesPort = 8443, WebSocket = true }, default);

        Assert.True(shared.IsOk);
        Assert.True(await bench.Configs.ServesAsync(8443, default));
        Assert.False(await bench.Configs.ServesAsync(8444, default));
    }

    [Fact]
    public async Task AWebSocketUnderThePathOfThePanelIsRefusedOnItsPortAlone()
    {
        using var bench = new Bench();
        await bench.Panel.SaveAsync(PanelDefaults.Settings with { Port = 8443, Path = "q1w2e3r4t5y6u7i8" }, default);
        var draft = ConfigDefaults.Fresh("awg1") with { ServicesPort = 8443, WebSocket = true, WebSocketPath = "Q1W2E3R4T5Y6U7I8" };

        var taken = await bench.Configs.AddAsync(draft, default);
        var elsewhere = await bench.Configs.AddAsync(draft with { ServicesPort = 9443 }, default);
        var off = await bench.Configs.AddAsync(draft with { Name = "awg2", ListenPort = 51821, WebSocket = false, Address = ["10.8.1.1/24"] }, default);
        await bench.Panel.SaveAsync(PanelDefaults.Settings with { Port = 8443, Path = "q1w2e3r4t5y6u7i8/panel" }, default);
        var deeper = await bench.Configs.ChangeAsync(off.Record!.Id, off.Record with { WebSocket = true }, default);

        Assert.Equal(ConfigOutcome.PortTaken, taken.Outcome);
        Assert.Equal("websocket-path-taken", taken.Code);
        Assert.Contains("the panel", taken.Message, StringComparison.Ordinal);
        Assert.True(elsewhere.IsOk);
        Assert.True(off.IsOk);
        Assert.True(deeper.IsOk);
    }

    [Fact]
    public async Task AWebSocketUnderThePathOfTheSubscriptionsIsRefusedWhereTheyAnswer()
    {
        using var bench = new Bench();
        var feed = new SubscriptionStore(bench.Db, bench.Clock);
        await feed.SaveAsync(SubscriptionDefaults.Settings with { IsEnabled = true, Separate = false, Path = "feed" }, default);
        var draft = ConfigDefaults.Fresh("awg1") with { WebSocket = true, WebSocketPath = "feed" };

        var taken = await bench.Configs.AddAsync(draft, default);
        await feed.SaveAsync(SubscriptionDefaults.Settings with { IsEnabled = true, Separate = true, Port = 2096, Path = "feed" }, default);
        var apart = await bench.Configs.AddAsync(draft, default);

        Assert.Equal("websocket-path-taken", taken.Code);
        Assert.Contains("the subscriptions", taken.Message, StringComparison.Ordinal);
        Assert.True(apart.IsOk);
    }

    [Fact]
    public async Task AWebSocketUnderThePathOfAnotherEndpointIsRefusedOnItsPortAlone()
    {
        using var bench = new Bench();
        var first = (await bench.Configs.AddAsync(
            ConfigDefaults.Fresh("awg1") with { ServicesPort = 8443, WebSocket = true, WebSocketPath = "front1" },
            default)).Record!;
        var draft = ConfigDefaults.Fresh("awg2") with { ListenPort = 51821, ServicesPort = 8443, WebSocket = true, WebSocketPath = "FRONT1", Address = ["10.8.1.1/24"] };

        var taken = await bench.Configs.AddAsync(draft, default);
        var elsewhere = await bench.Configs.AddAsync(draft with { ServicesPort = 9443 }, default);
        var moved = await bench.Configs.ChangeAsync(elsewhere.Record!.Id, elsewhere.Record with { ServicesPort = 8443 }, default);
        var apart = await bench.Configs.ChangeAsync(elsewhere.Record.Id, elsewhere.Record with { ServicesPort = 8443, WebSocketPath = "front2" }, default);
        var off = await bench.Configs.AddAsync(draft with { Name = "awg3", ListenPort = 51822, WebSocket = false, Address = ["10.8.2.1/24"] }, default);
        var kept = await bench.Configs.ChangeAsync(first.Id, first, default);

        Assert.Equal(ConfigOutcome.PortTaken, taken.Outcome);
        Assert.Equal("websocket-path-taken", taken.Code);
        Assert.Contains("the websocket of awg1", taken.Message, StringComparison.Ordinal);
        Assert.True(elsewhere.IsOk);
        Assert.Equal("websocket-path-taken", moved.Code);
        Assert.True(apart.IsOk);
        Assert.True(off.IsOk);
        Assert.True(kept.IsOk);
    }

    [Fact]
    public async Task AnEndpointTakesAPathOfItsOwnForItsWebSocket()
    {
        using var bench = new Bench();

        var added = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with { WebSocketPath = string.Empty }, default);
        var kept = await bench.Configs.ChangeAsync(added.Record!.Id, added.Record with { WebSocketPath = string.Empty }, default);
        var moved = await bench.Configs.ChangeAsync(added.Record.Id, added.Record with { WebSocketPath = "my-front_1" }, default);
        var broken = await bench.Configs.ChangeAsync(added.Record.Id, added.Record with { WebSocketPath = "a/b" }, default);

        Assert.Matches("^[a-z0-9]{16}$", added.Record.WebSocketPath);
        Assert.Equal(added.Record.WebSocketPath, kept.Record!.WebSocketPath);
        Assert.Equal("my-front_1", moved.Record!.WebSocketPath);
        Assert.Equal("bad-websocket-path", broken.Code);
        Assert.Matches("^[a-z0-9]{16}$", ConfigDefaults.Fresh("awg2").WebSocketPath);
        Assert.Equal(0, ConfigDefaults.Fresh("awg2").ServicesPort);
        Assert.Equal(ConfigServices.OldPath, ConfigServices.WebSocketPath(ConfigDefaults.Fresh("awg3") with { WebSocketPath = string.Empty }));
    }

    [Fact]
    public async Task TheWebSocketOfAPathIsFoundOnItsPortOrOnAny()
    {
        using var bench = new Bench();
        var added = (await bench.Configs.AddAsync(
            ConfigDefaults.Fresh("awg1") with { WebSocket = true, WebSocketPath = "front1", ServicesPort = 8443 },
            default)).Record!;

        Assert.Equal(added.Id, (await bench.Configs.SocketUnderAsync(8443, "/FRONT1/", default))?.Id);
        Assert.Equal(added.Id, (await bench.Configs.SocketUnderAsync(null, "front1", default))?.Id);
        Assert.Null(await bench.Configs.SocketUnderAsync(9443, "front1", default));
        Assert.Null(await bench.Configs.SocketUnderAsync(8443, "front1/panel", default));
        Assert.Null(await bench.Configs.SocketUnderAsync(8443, "/", default));
    }

    [Fact]
    public async Task AnEndpointKeepsItsOwnPortThroughAChange()
    {
        using var bench = new Bench();
        var added = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default);

        var changed = await bench.Configs.ChangeAsync(added.Record!.Id, added.Record with { Host = "bor.sytes.net" }, default);

        Assert.True(changed.IsOk);
        Assert.Equal("bor.sytes.net", changed.Record!.Host);
    }

    [Fact]
    public async Task AFreshEndpointGetsAPortNobodyListensOn()
    {
        using var bench = new Bench();
        await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), default);

        var port = await bench.Configs.FreePortAsync(ConfigDefaults.ListenPort, default);

        Assert.Equal(ConfigDefaults.ListenPort + 1, port);
    }

    [Fact]
    public async Task ARefusalNamesTheSettingBehindIt()
    {
        using var bench = new Bench();

        var refused = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with { Mtu = 100 }, default);

        Assert.Equal("bad-mtu", refused.Code);
    }

    [Fact]
    public void APresharedKeyOutsideBase64IsRefused()
    {
        Assert.Null(Check(config => config with { PresharedKey = string.Empty }));
        Assert.Equal("bad-preshared", Fault(config => config with { PresharedKey = "short" }).Code);
    }

    [Fact]
    public async Task AnEndpointCarriesThePresharedKeyItWasGiven()
    {
        using var bench = new Bench();
        var key = Curve25519.Create().PrivateKey;

        var added = await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with { PresharedKey = key }, default);

        Assert.Equal(key, (await bench.Configs.FindAsync(added.Record!.Id, default))!.PresharedKey);
    }

    private static string? Check(Func<ServerConfig, ServerConfig> change) =>
        ConfigRules.Check(change(ConfigDefaults.Fresh("awg1")))?.Message;

    private static ConfigFault Fault(Func<ServerConfig, ServerConfig> change) =>
        ConfigRules.Check(change(ConfigDefaults.Fresh("awg1")))!;

    private static string Obfuscation(Func<ObfuscationSettings, ObfuscationSettings> change) =>
        ConfigRules.CheckObfuscation(change(ConfigDefaults.Obfuscation()))?.Message ?? string.Empty;

    private static string? ObfuscationCode(Func<ObfuscationSettings, ObfuscationSettings> change) =>
        ConfigRules.CheckObfuscation(change(ConfigDefaults.Obfuscation()))?.Code;

    private static string[] Defaults(IReadOnlyList<ServerConfig> configs) =>
        [.. configs.Where(config => config.IsDefault).Select(config => config.Name)];
}
