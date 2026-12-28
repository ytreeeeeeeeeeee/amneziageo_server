using System.Net;
using System.Net.Sockets;
using AmneziaGeo.Server.Api.Proxies;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Udp;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public sealed class SharedUdpHostTests
{
    [Fact]
    public async Task APanelRestartPreservesThePublicAddressesOfExistingPeers()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ag793-restart-" + Guid.NewGuid().ToString("N"));
        var config = ConfigDefaults.Fresh("awg1") with { ListenPort = Free() };
        var client = new IPEndPoint(IPAddress.Parse("203.0.113.7"), 41234);
        var kernel = new Devices();
        kernel.Hold(new AwgDevice { Name = config.Name, ListenPort = (ushort)config.ListenPort,
            Peers = [new AwgPeer { PublicKey = Curve25519.Create().PublicKey, Endpoint = client }] });
        try
        {
            await using (var first = new SharedUdpHost(new UdpPorts(), new Ledger(), kernel, NullLogger<SharedUdpHost>.Instance, directory))
            {
                await first.PrepareAsync([config], new HashSet<int> { config.ListenPort }, default).ConfigureAwait(false);
                var relay = kernel.Find(config.Name)!.Peers[0].Endpoint!;
                Assert.True(IPAddress.IsLoopback(relay.Address));
                Assert.Equal(client, first.Resolve(relay));
                Assert.Equal(relay, first.KernelEndpoint(config.Name, client));
                Assert.Equal(relay, first.KernelEndpoint(config.Name, relay));
                var fronts = Fronts(first);
                var front = fronts[config.ListenPort];
                var expiredAt = Environment.TickCount64 + 300_001;
                front.Sweep(expiredAt);
                var flow = front.Client(relay);
                var known = first.Resolve(relay, config.Name);
                var foreign = first.Resolve(relay, "other");
                Assert.Null(flow);
                Assert.Equal(client, known);
                Assert.Null(foreign);
            }

            var file = Path.Combine(directory, "peers.json");
            Assert.True(File.Exists(file));
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
            }

            await using var second = new SharedUdpHost(new UdpPorts(), new Ledger(), kernel, NullLogger<SharedUdpHost>.Instance, directory);
            await second.PrepareAsync([config], new HashSet<int> { config.ListenPort }, default).ConfigureAwait(false);
            var restored = kernel.Find(config.Name)!.Peers[0].Endpoint!;
            var publicEndpoint = second.Resolve(restored, config.Name);
            Assert.Equal(client, publicEndpoint);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [Fact]
    public void RetiredRelayPortsCannotBeReusedWhileTheInterfaceHoldsThem()
    {
        var time = new RelayTime();
        var relays = new SharedUdpRelays(time);
        var relay = new IPEndPoint(IPAddress.Loopback, 41025);
        var oldAddress = IPAddress.Parse("2001:db8::7");
        var oldPeer = new IPEndPoint(oldAddress, 42025);
        var nextAddress = IPAddress.Parse("203.0.113.8");
        var nextPeer = new IPEndPoint(nextAddress, 42025);
        var first = relays.Reserve("vpn:awg1", relay, oldPeer);
        Assert.True(first);

        relays.Retire(relay);
        time.Now += TimeSpan.FromMinutes(1);
        relays.Prune(_ => null);
        var whileUnknown = relays.Client(relay, "vpn:awg1");
        Assert.Equal(oldPeer, whileUnknown);
        relays.Prune(_ => [relay]);
        var whileHeld = relays.Client(relay, "vpn:awg1");
        var foreign = relays.Client(relay, "vpn:awg2");
        var reused = relays.Reserve("vpn:awg1", relay, nextPeer);
        var reserved = relays.Reserve("vpn:awg2", relay, nextPeer);
        Assert.Equal(oldPeer, whileHeld);
        Assert.Null(foreign);
        Assert.False(reused);
        Assert.False(reserved);

        relays.Prune(_ => []);
        var next = relays.Reserve("vpn:awg2", relay, nextPeer);
        var former = relays.Client(relay, "vpn:awg1");
        var current = relays.Client(relay, "vpn:awg2");
        Assert.True(next);
        Assert.Null(former);
        Assert.Equal(nextPeer, current);
    }

    [Fact]
    public async Task RemovingABackendForgetsItsRelayAddress()
    {
        await using var front = new UdpFront(0, NullLogger<UdpFront>.Instance);
        var port = Free();
        var backend = new UdpBackend("proxy", port);
        var address = IPAddress.Parse("2001:db8::7");
        var client = new IPEndPoint(address, 41234);
        front.Configure([backend]);
        var relay = front.Relay(backend.Id, client);
        var resolved = front.Client(relay);
        Assert.Equal(client, resolved);

        front.Configure([]);
        resolved = front.Client(relay);
        Assert.Null(resolved);

        front.Configure([backend]);
        var nextClient = new IPEndPoint(IPAddress.Loopback, 41235);
        var nextRelay = front.Relay(backend.Id, nextClient);
        resolved = front.Client(nextRelay);
        Assert.Equal(nextClient, resolved);
    }

    [Fact]
    public async Task StoppingVpnKeepsTheQuicBackendOfTheSharedPort()
    {
        var port = Free();
        var config = ConfigDefaults.Fresh("awg914") with { ListenPort = port };
        var runtime = new EndpointRuntime();
        var map = new UdpPorts();
        await using var shared = new SharedUdpHost(map, new Ledger(), new Kernel(),
            NullLogger<SharedUdpHost>.Instance, runtime: runtime);
        var quic = new HashSet<int> { port };
        await shared.PrepareAsync([config], quic, default).ConfigureAwait(false);
        var quicBackend = map.Quic[port];
        Assert.Contains(config.Name, map.Vpn.Keys);

        runtime.Begin(false);
        await shared.PrepareAsync([config], quic, default).ConfigureAwait(false);
        Assert.Empty(map.Vpn);
        Assert.Equal(quicBackend, map.Quic[port]);
        Assert.Equal(port, Assert.Single(shared.Snapshot()).Port);

        runtime.Begin(true);
        await shared.PrepareAsync([config], quic, default).ConfigureAwait(false);
        Assert.Contains(config.Name, map.Vpn.Keys);
        Assert.Equal(quicBackend, map.Quic[port]);
    }

    [Fact]
    public async Task InterfacesAndQuicReceiveDistinctPrivatePortsWithoutChangingPublicSettings()
    {
        var port = Free();
        var first = ConfigDefaults.Fresh("quic") with { ListenPort = port };
        var second = ConfigDefaults.Fresh("awg2") with { ListenPort = port };
        var kernel = new Devices();
        kernel.Hold(first.Name, port);
        kernel.Hold(second.Name, port);
        var map = new UdpPorts();
        var network = new Ledger();
        await using var host = new SharedUdpHost(map, network, kernel, NullLogger<SharedUdpHost>.Instance);
        await host.PrepareAsync([first, second], new HashSet<int> { port }, default).ConfigureAwait(false);
        Assert.Equal(3, map.Vpn.Values.Concat(map.Quic.Values).Distinct().Count());
        Assert.DoesNotContain(port, map.Vpn.Values);
        Assert.DoesNotContain(port, map.Quic.Values);
        Assert.Equal(port, first.ListenPort);
        Assert.True(map.Runtime(first).UdpPrivate);
        Assert.Equal(first.PrivateKey, map.Runtime(first).PrivateKey);
        Assert.Equal(map.Vpn[first.Name], kernel.Find(first.Name)!.ListenPort);
        var before = map.Vpn[first.Name];
        await host.PrepareAsync([first, second], new HashSet<int> { port }, default).ConfigureAwait(false);
        Assert.Equal(before, map.Vpn[first.Name]);
    }

    [Fact]
    public async Task AnExternalListenerRefusalRestoresTheKernelPortAndMap()
    {
        using var occupied = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp) { DualMode = true };
        occupied.Bind(new IPEndPoint(IPAddress.IPv6Any, 0));
        var port = ((IPEndPoint)occupied.LocalEndPoint!).Port;
        var config = ConfigDefaults.Fresh("awg1") with { ListenPort = port };
        var kernel = new Devices();
        kernel.Hold(config.Name, port);
        var map = new UdpPorts();
        var network = new Ledger();
        await using var host = new SharedUdpHost(map, network, kernel, NullLogger<SharedUdpHost>.Instance);
        await Assert.ThrowsAsync<SocketException>(() => host.PrepareAsync([config], new HashSet<int> { port }, default)).ConfigureAwait(false);
        Assert.Empty(map.Vpn);
        Assert.Empty(map.Quic);
        Assert.Equal(port, kernel.Find(config.Name)!.ListenPort);
        Assert.DoesNotContain("counter drop", network.Ruleset);
    }

    [Fact]
    public async Task AmbiguousKeysAreRejectedBeforeMovingAnInterface()
    {
        var first = ConfigDefaults.Fresh("awg1") with { ListenPort = Free() };
        var second = first with { Name = "awg2" };
        var kernel = new Devices();
        var map = new UdpPorts();
        await using var host = new SharedUdpHost(map, new Ledger(), kernel, NullLogger<SharedUdpHost>.Instance);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.PrepareAsync([first, second], new HashSet<int>(), default)).ConfigureAwait(false);
        Assert.Equal("udp-identity-taken", error.Message);
        Assert.Empty(map.Vpn);
        Assert.Empty(kernel.Updates);
    }

    [Fact]
    public async Task RestoringAProxyPreservesItsTokensSecretAndAccessVersion()
    {
        using var bench = new Bench();
        var store = new AmneziaGeo.Server.Dal.TransportProxyStore(bench.Db);
        var saved = await store.SaveAsync(0, new()
        {
            Name = "first", Host = "example.net", Port = 443, Path = "first", AllowAnonymous = true,
        }, default).ConfigureAwait(false);
        await store.MintAsync(saved.Id, "phone", default).ConfigureAwait(false);
        var previous = (await store.FindAsync(saved.Id, default).ConfigureAwait(false))!;
        await store.SaveAsync(saved.Id, new() { Name = "changed", Host = "example.net", Port = 443, Path = "second", AllowAnonymous = false }, default).ConfigureAwait(false);
        await store.RestoreAsync(saved.Id, previous, null, null, default).ConfigureAwait(false);
        var restored = (await store.FindAsync(saved.Id, default).ConfigureAwait(false))!;
        Assert.Equal(previous.Name, restored.Name);
        Assert.Equal(previous.Secret, restored.Secret);
        Assert.Equal(previous.TokensJson, restored.TokensJson);
        Assert.Equal(previous.AccessVersion, restored.AccessVersion);
        Assert.True(restored.AllowAnonymous);
    }

    [Fact]
    public async Task AFailedListenerIsRecreatedWithTheExistingPublicPeer()
    {
        var config = ConfigDefaults.Fresh("vpn") with { ListenPort = Free() };
        var client = new IPEndPoint(IPAddress.Parse("203.0.113.18"), 42345);
        var kernel = new Devices();
        kernel.Hold(new AwgDevice { Name = config.Name, ListenPort = (ushort)config.ListenPort,
            Peers = [new AwgPeer { PublicKey = Curve25519.Create().PublicKey, Endpoint = client }] });
        await using var host = new SharedUdpHost(new UdpPorts(), new Ledger(), kernel, NullLogger<SharedUdpHost>.Instance);
        var quic = new HashSet<int> { config.ListenPort };
        await host.PrepareAsync([config], quic, default).ConfigureAwait(false);
        var fronts = Fronts(host);
        var failed = fronts[config.ListenPort];
        var socket = (Socket)typeof(UdpFront).GetField("_socket", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(failed)!;
        socket.Dispose();
        for (var attempt = 0; attempt < 100 && failed.IsRunning; attempt++)
        {
            await Task.Delay(10).ConfigureAwait(false);
        }

        Assert.False(failed.IsRunning);
        await host.PrepareAsync([config], quic, default).ConfigureAwait(false);
        Assert.NotSame(failed, fronts[config.ListenPort]);
        Assert.True(fronts[config.ListenPort].IsRunning);
        Assert.Equal(client, host.Resolve(kernel.Find(config.Name)!.Peers[0].Endpoint!));
    }

    [Fact]
    public void QuicCertificateSharingComparesTheIdentityAcrossFilePaths()
    {
        using var first = new ProxyTlsFixture("proxy.example.net");
        using var second = new ProxyTlsFixture("proxy.example.net");
        var alias = first.Chain + ".copy";
        var key = first.Key + ".copy";
        try
        {
            File.Copy(first.Chain, alias);
            File.Copy(first.Key, key);
            Assert.True(QuicHost.SameCertificate(first.Chain, first.Key, alias, key));
            Assert.False(QuicHost.SameCertificate(first.Chain, first.Key, second.Chain, second.Key));
            Assert.False(QuicHost.SameCertificate(first.Chain, second.Key, alias, key));
        }
        finally
        {
            File.Delete(alias);
            File.Delete(key);
        }
    }

    [Fact]
    public async Task AssignedQuicNamesPermitDistinctCertificatesOnTheSharedPort()
    {
        using var bench = new Bench();
        using var first = new ProxyTlsFixture("first.example.test");
        using var second = new ProxyTlsFixture("second.example.test");
        var port = Free();
        var existing = first.Proxy("quic");
        existing.Port = port;
        existing.Path = "first";
        existing.IsEnabled = true;
        existing.Hosted = true;
        var store = new AmneziaGeo.Server.Dal.TransportProxyStore(bench.Db);
        var saved = await store.SaveAsync(0, existing, default).ConfigureAwait(false);
        var draft = second.Proxy("quic");
        draft.Port = port;
        draft.Path = "second";
        draft.IsEnabled = true;
        draft.Hosted = true;

        Assert.NotNull(await new ProxyRules(bench.Db).QuicConflictAsync(draft, 0, default).ConfigureAwait(false));

        var catalog = new CertificateSelection();
        catalog.Update([
            new(1, TlsTransport.Udp, "*", port, existing.Host),
            new(2, TlsTransport.Udp, "*", port, draft.Host),
        ], new Dictionary<long, CertificateFiles>
        {
            [1] = new(first.Chain, first.Key),
            [2] = new(second.Chain, second.Key),
        });
        Assert.Null(await new ProxyRules(bench.Db, catalog).QuicConflictAsync(draft, 0, default).ConfigureAwait(false));

        draft.ServerName = "unassigned.example.test";
        existing.ServerName = draft.ServerName;
        await store.SaveAsync(saved.Id, existing, default).ConfigureAwait(false);
        Assert.NotNull(await new ProxyRules(bench.Db, catalog).QuicConflictAsync(draft, 0, default).ConfigureAwait(false));
    }

    private static Dictionary<int, UdpFront> Fronts(SharedUdpHost host)
    {
        var field = typeof(SharedUdpHost).GetField("_fronts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return (Dictionary<int, UdpFront>)field.GetValue(host)!;
    }

    private sealed class RelayTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static int Free()
    {
        using var socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp) { DualMode = true };
        socket.Bind(new IPEndPoint(IPAddress.IPv6Any, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    private sealed class Devices : IAwgDevices
    {
        private readonly Dictionary<string, AwgDevice> _held = [];
        public List<AwgUpdate> Updates { get; } = [];
        public void Hold(string name, int port) => _held[name] = new() { Name = name, ListenPort = (ushort)port };
        public void Hold(AwgDevice device) => _held[device.Name] = device;
        public IReadOnlyList<string> Names() => [.. _held.Keys];
        public AwgDevice? Find(string name) => _held.GetValueOrDefault(name);
        public IReadOnlyList<AwgDevice> List() => [.. _held.Values];
        public void Apply(AwgUpdate update)
        {
            Updates.Add(update);
            var held = _held[update.Name];
            _held[update.Name] = held with { ListenPort = update.ListenPort ?? held.ListenPort,
                Peers = held.Peers.Select(one => update.Peers.FirstOrDefault(change => change.PublicKey == one.PublicKey)?.Endpoint is { } endpoint
                    ? one with { Endpoint = endpoint } : one).ToArray() };
        }
    }
}
