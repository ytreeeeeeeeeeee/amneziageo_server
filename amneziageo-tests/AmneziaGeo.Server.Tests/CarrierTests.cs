using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AmneziaGeo.Server.Routing.Carrier;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Outbound;

namespace AmneziaGeo.Server.Tests;

public class CarrierTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 9, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ABareNameTakesThePortOfTheServer()
    {
        var proxy = WsEndpoint.Parse("proxy.example.net", 443, "46.8.237.222");

        Assert.Equal("proxy.example.net", proxy.Host);
        Assert.Equal(443, proxy.Port);
        Assert.Equal(string.Empty, proxy.PathPrefix);
        Assert.Equal(string.Empty, proxy.Credentials);
    }

    [Fact]
    public void AnAddressCarriesPortPathAndCredentials()
    {
        var proxy = WsEndpoint.Parse("wss://user:secret@proxy.example.net:8443/token", 443, "46.8.237.222");

        Assert.Equal("proxy.example.net", proxy.Host);
        Assert.Equal(8443, proxy.Port);
        Assert.Equal("token", proxy.PathPrefix);
        Assert.Equal("user:secret", proxy.Credentials);
    }

    [Fact]
    public void AnUpgradeProvesTheKeysUnlessTheProxyTakesCredentials()
    {
        var plain = WsCarrier.Handshake(WsEndpoint.Parse("proxy.example.net", 443, "46.8.237.222"), 51820, "key",
            "AmneziaGeo token");
        var basic = WsCarrier.Handshake(
            WsEndpoint.Parse("wss://user:secret@proxy.example.net:8443/path", 443, "46.8.237.222"), 51820, "key",
            "AmneziaGeo token");
        var bare = WsCarrier.Handshake(WsEndpoint.Parse("proxy.example.net", 443, "46.8.237.222"), 51820, "key", null);

        Assert.StartsWith("GET /v1/events HTTP/1.1\r\n", plain, StringComparison.Ordinal);
        Assert.Contains("Authorization: AmneziaGeo token\r\n", plain, StringComparison.Ordinal);
        Assert.Contains("Authorization: Basic ", basic, StringComparison.Ordinal);
        Assert.DoesNotContain("AmneziaGeo", basic, StringComparison.Ordinal);
        Assert.DoesNotContain("Authorization", bare, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyProxyFallsBackToTheServerItself()
    {
        var proxy = WsEndpoint.Parse(string.Empty, 51820, "46.8.237.222");

        Assert.Equal("46.8.237.222", proxy.Host);
        Assert.Equal(51820, proxy.Port);
    }

    [Fact]
    public void AWebsocketOutboundCarriesAnInterfaceAndAProxy()
    {
        Assert.True(OutboundKind.IsAwg(OutboundKind.Ws));
        Assert.True(new AwgOutboundConfig { Name = "ws", Kind = OutboundKind.Ws }.UsesInterface);
        Assert.True(OutboundKind.HasProxy(OutboundKind.Ws));
        Assert.False(OutboundKind.HasProxy(OutboundKind.Wg));
    }

    [Fact]
    public void AWebsocketOutboundWithoutAProxyIsRefused()
    {
        var fault = OutboundRules.Check(Carried() with { Proxy = string.Empty });

        Assert.Equal("bad-proxy", fault?.Code);
    }

    [Fact]
    public void AWebsocketOutboundWithAProxyHolds()
    {
        Assert.Null(OutboundRules.Check(Carried()));
    }

    [Fact]
    public void AProxyOnAnotherKindIsRefused()
    {
        var tunnel = Carried() with { Kind = OutboundKind.Wg };

        Assert.Equal("bad-proxy", OutboundRules.Check(tunnel)?.Code);
    }

    [Fact]
    public void AProxyOnTheHostItselfIsRefused()
    {
        var direct = new AwgOutboundConfig
        {
            Name = LocalOutboundDefaults.DirectName,
            Kind = OutboundKind.Local,
            Mark = OutboundRules.FirstMark,
            Table = OutboundRules.FirstTable,
            Proxy = "wss://proxy.example.net",
        };

        Assert.Equal("bad-kind", OutboundRules.Check(direct)?.Code);
    }

    [Fact]
    public void AProxyWithoutAPortIsRefused()
    {
        var fault = OutboundRules.Check(Carried() with { Proxy = "wss://proxy.example.net:0/token" });

        Assert.Equal("bad-proxy", fault?.Code);
    }

    [Fact]
    public void AFreshOutboundTakesTheKindItIsAskedFor()
    {
        Assert.Equal(OutboundKind.Ws, AwgOutboundDefaults.Fresh("out1", OutboundKind.Ws).Kind);
        Assert.Equal(OutboundKind.Wg, AwgOutboundDefaults.Fresh("out1", "nonsense").Kind);
    }

    [Fact]
    public void AWebsocketInterfaceMasqueradesLikeATunnel()
    {
        var links = OutboundRuleset.Links([Carried()], "eth0");

        Assert.Equal(["awgws"], links);
    }

    [Fact]
    public async Task TheSameProxyKeepsTheSameCarrier()
    {
        using var carriers = new CarrierHost();

        var first = await carriers.RaiseAsync(Carried(), CancellationToken.None);
        var again = await carriers.RaiseAsync(Carried(), CancellationToken.None);

        Assert.True(first > 0);
        Assert.Equal(first, again);
        Assert.Equal(first, carriers.PortOf("awgws"));
    }

    [Fact]
    public async Task ACarrierTriesIPv6WhenIPv4RefusesAndKeepsTheDomainForTlsAndHttp()
    {
        const string host = "proxy.example.net";
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var cert = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), null);
        using var listener = new TcpListener(IPAddress.IPv6Loopback, 0);
        listener.Server.DualMode = false;
        listener.Start();
        var frontPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        var addresses = new[] { IPAddress.Loopback, IPAddress.IPv6Loopback };
        using var carriers = new CarrierHost(resolve: (_, _) => Task.FromResult(addresses));
        var port = await carriers.RaiseAsync(Carried() with
        {
            ProxyId = 1,
            ProxyLink = new OutboundProxyLink($"wss://{host}:{frontPort}/relay", host, cert.GetCertHashString(HashAlgorithmName.SHA256)),
        }, limit.Token);
        using var engine = new UdpClient();
        engine.Connect(IPAddress.Loopback, port);
        await engine.SendAsync("packet"u8.ToArray(), limit.Token);

        using var connection = await listener.AcceptTcpClientAsync(limit.Token);
        using var tls = new SslStream(connection.GetStream());
        var sni = string.Empty;
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificateSelectionCallback = (_, name) =>
            {
                sni = name ?? string.Empty;
                return cert;
            },
        }, limit.Token);
        using var reader = new StreamReader(tls, Encoding.ASCII, leaveOpen: true);
        var headers = new List<string>();
        while (await reader.ReadLineAsync(limit.Token) is { Length: > 0 } line)
        {
            headers.Add(line);
        }
        Assert.Equal(host, sni);
        Assert.Equal("GET /relay/events HTTP/1.1", headers[0]);
        Assert.Contains($"Host: {host}:{frontPort}", headers);
        var nonce = Assert.Single(headers, one => one.StartsWith("Sec-WebSocket-Key: ", StringComparison.Ordinal));
        var proof = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(nonce["Sec-WebSocket-Key: ".Length..]
            + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nSec-WebSocket-Accept: {proof}\r\n\r\n"),
            limit.Token);
        var frame = new byte[8];
        await tls.ReadExactlyAsync(frame, limit.Token);
        Assert.Equal(new byte[] { 0x82, 6, 112, 97, 99, 107, 101, 116 }, frame);
    }

    [Fact]
    public async Task AnotherProxyOpensAnotherCarrier()
    {
        using var carriers = new CarrierHost();

        var first = await carriers.RaiseAsync(Carried(), CancellationToken.None);
        var moved = await carriers.RaiseAsync(Carried() with { Proxy = "wss://127.0.0.2:8443/token" },
            CancellationToken.None);

        Assert.NotEqual(first, moved);
        Assert.Equal(moved, carriers.PortOf("awgws"));
    }

    [Fact]
    public async Task ACarrierTakenDownLeavesNoPort()
    {
        using var carriers = new CarrierHost();
        await carriers.RaiseAsync(Carried(), CancellationToken.None);

        carriers.Withdraw("awgws");

        Assert.Equal(0, carriers.PortOf("awgws"));
    }

    [Fact]
    public async Task AWebsocketOutboundPointsItsPeerAtTheCarrier()
    {
        var ledger = new Ledger();
        var kernel = new Kernel();
        using var carriers = new CarrierHost();
        var host = new OutboundHost(ledger, [new AwgOutboundDriver(ledger, kernel, new Clock(Now), carriers)]);

        await host.ApplyAsync(Carried(), CancellationToken.None);

        var peer = Assert.Single(Assert.Single(kernel.Updates).Peers);
        Assert.Equal(System.Net.IPAddress.Loopback, peer.Endpoint?.Address);
        Assert.Equal(carriers.PortOf("awgws"), peer.Endpoint?.Port);
    }

    [Fact]
    public async Task AWebsocketOutboundTurnedOffTakesItsCarrierDown()
    {
        var ledger = new Ledger();
        ledger.Links.Add("awgws");
        using var carriers = new CarrierHost();
        var host = new OutboundHost(ledger, [new AwgOutboundDriver(ledger, new Kernel(), new Clock(Now), carriers)]);
        await host.ApplyAsync(Carried(), CancellationToken.None);

        await host.ApplyAsync(Carried() with { IsEnabled = false }, CancellationToken.None);

        Assert.Equal(0, carriers.PortOf("awgws"));
    }

    [Fact]
    public async Task AWebsocketOutboundWithoutCarriersSaysSo()
    {
        var ledger = new Ledger();
        var host = new OutboundHost(ledger, [new AwgOutboundDriver(ledger, new Kernel(), new Clock(Now))]);

        var state = await host.ApplyAsync(Carried(), CancellationToken.None);

        Assert.False(state.HasLink);
        Assert.Contains("websocket", state.Fault, StringComparison.Ordinal);
    }

    private static AwgOutboundConfig Carried() => new AwgOutboundConfig()
    {
        Name = "awgws",
        Kind = OutboundKind.Ws,
        IsEnabled = true,
        Host = "46.8.237.222",
        Port = 51821,
        Proxy = "wss://127.0.0.1:8443/token",
        PrivateKey = "OMMbTfBGZmzVOenkLmL2hFRuMbAG9pOZzTZ4L1H+wF0=",
        PeerKey = "eOWG0GXBLrpZOZ+FCwCJTvZ5rBEKHZ8NPvxNM3nJPl4=",
        Address = ["10.8.1.5/32"],
        Mtu = 1380,
        Keepalive = 25,
        Mark = OutboundRules.FirstMark,
        Table = OutboundRules.FirstTable,
    };
}
