using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using AmneziaGeo.Server.Api.Outbounds;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Routing.Outbound;
using AmneziaGeo.Server.Routing.Balance;
using AmneziaGeo.Server.Routing.Route;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public sealed class LinkedHelloTests
{
    [Fact]
    public async Task AuthenticatedSnapshotsReplaceOffersAndFailedRepliesKeepThem()
    {
        var client = Curve25519.Create();
        var server = Curve25519.Create();
        using var rsa = RSA.Create(2048);
        var certificate = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var tls = certificate.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        var pin = tls.GetCertHashString(HashAlgorithmName.SHA256);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(tls)));
        await using var app = builder.Build();
        var now = "offer";
        var port = 0;
        var checkedProxy = false;
        app.UseWebSockets();
        app.MapGet("/fixture/events", async (HttpContext context) =>
        {
            checkedProxy = context.Request.Headers.Authorization == "Bearer fixture-token"
                && context.Request.Headers["X-AmneziaGeo-Target"] == "127.0.0.1:51820";
            using var socket = await context.WebSockets.AcceptWebSocketAsync("v1").ConfigureAwait(false);
        });
        app.MapPost("/api/hello", (HelloRequest request) =>
        {
            var shared = PeerToken.Shared(server.PrivateKey, client.PublicKey);
            Assert.Equal(client.PublicKey, request.Key);
            Assert.True(PeerToken.Holds(shared, request.Key!, request.Time, request.Nonce!, request.Proof));
            var proxy = new ProxyItemV2("1", "fixture", "websocket", "127.0.0.1", port, "fixture",
                new ProxyTlsV2(true, "localhost", pin), new ProxyAuth("bearer", "fixture-token"),
                DateTimeOffset.UtcNow, null, null, null);
            var features = new { proxiesV2 = new ProxiesFeatureV2(2, "fixture", now == "offer" ? [proxy] : [], null) };
            var reply = JsonSerializer.SerializeToUtf8Bytes(new { features }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var nonce = now == "bad" ? PeerToken.Nonce() : request.Nonce!;
            return Results.Ok(PeerToken.Seal(shared, nonce, reply));
        });
        await app.StartAsync().ConfigureAwait(false);
        port = new Uri(Assert.Single(app.Urls)).Port;
        var configuration = new AwgOutboundConfig
        {
            Name = "fixture", Kind = OutboundKind.Wg, Host = "127.0.0.1", Port = 51820,
            PrivateKey = client.PrivateKey, PeerKey = server.PublicKey,
            Discovery = new OutboundDiscovery { Service = new OutboundService(port, "localhost", pin) },
        };
        var hello = new LinkedHello(NullLogger<LinkedHello>.Instance, TimeProvider.System);
        var offered = await hello.AskAsync(configuration, default).ConfigureAwait(false);
        Assert.Empty(offered.Fault);
        var selected = Assert.Single(offered.Offers);
        Assert.True(selected.Compatible);
        Assert.True(selected.Reached);
        Assert.True(checkedProxy);
        configuration = configuration with { Discovery = offered with { Active = selected.Id } };
        Assert.True(configuration.UsesProxy);
        Assert.Equal(selected.WebSocket, configuration.CarrierLink);

        now = "bad";
        var failed = await hello.AskAsync(configuration, default).ConfigureAwait(false);
        Assert.Equal("hello-bad-answer", failed.Fault);
        Assert.Equal(selected, failed.Chosen);
        now = "empty";
        var removed = await hello.AskAsync(configuration, default).ConfigureAwait(false);
        Assert.Empty(removed.Fault);
        Assert.Empty(removed.Offers);
        Assert.Null(removed.Chosen);
        Assert.Equal(selected.Id, removed.Active);
        await app.StopAsync().ConfigureAwait(false);
    }

    [Fact]
    public async Task AStaleCatalogCannotReplaceASelectedPath()
    {
        using var bench = new Bench();
        var route = new AwgOutboundConfig
        {
            Name = "fixture", Kind = OutboundKind.Wg, Host = "example.test", Port = 51820,
            PrivateKey = Curve25519.Create().PrivateKey, PeerKey = Curve25519.Create().PublicKey,
            Address = ["10.8.0.2/32"],
        };
        var added = await bench.Outbounds.AddAsync(route, default).ConfigureAwait(false);
        Assert.True(added.IsOk, added.Message);
        var saved = added.Record!;
        var observed = saved.Discovery with { CheckedUtc = DateTimeOffset.UtcNow, Fault = "hello-unavailable" };
        Assert.True(await bench.Outbounds.DiscoverAsync(saved, observed, default).ConfigureAwait(false));
        Assert.False(await bench.Outbounds.DiscoverAsync(saved, new OutboundDiscovery(), default).ConfigureAwait(false));
        Assert.Equal(observed.Fault, (await bench.Outbounds.FindAsync(saved.Id, default).ConfigureAwait(false))!.Discovery.Fault);
    }

    [Fact]
    public async Task RuleAndBalancerChoicesAreStoredAndAgreeForTheSamePeer()
    {
        using var bench = new Bench();
        var ct = CancellationToken.None;
        var outbound = new AwgOutboundConfig
        {
            Name = "shared", Kind = OutboundKind.Wg, Host = "example.test", Port = 51820,
            PrivateKey = Curve25519.Create().PrivateKey, PeerKey = Curve25519.Create().PublicKey,
            Address = ["10.8.0.2/32"],
        };
        var added = await bench.Outbounds.AddAsync(outbound, ct).ConfigureAwait(false);
        Assert.True(added.IsOk, added.Message);
        var saved = added.Record!;
        var offer = new OutboundOffer("proxy-a", "A", "websocket", "proxy.example.test", 443, "path",
            "proxy.example.test", string.Empty, "fixture-token", true, true);
        Assert.True(await bench.Outbounds.DiscoverAsync(saved, new OutboundDiscovery { Offers = [offer] }, ct).ConfigureAwait(false));
        var rule = RouteDefaults.Fresh("shared-rule") with { Outbound = saved.Name };
        var madeRule = await bench.Rules.AddAsync(rule, ct,
            new TrafficRule { Name = rule.Name, Targets = ["example.test"], DnsMode = TrafficDnsMode.Default }).ConfigureAwait(false);
        Assert.True(madeRule.IsOk, madeRule.Message);
        Assert.False((await bench.Outbounds.FindAsync(saved.Id, ct).ConfigureAwait(false))!.UsesProxy);

        var group = BalanceDefaults.Fresh("pool") with { Members = [saved.Name] };
        var madeGroup = await bench.Balancers.AddAsync(group, ct).ConfigureAwait(false);
        Assert.True(madeGroup.IsOk, madeGroup.Message);
        var groupId = madeGroup.Record!.Id;
        var throughProxy = group with { ProxyChoices = new Dictionary<string, string> { [saved.Name] = offer.Id } };

        Assert.True((await bench.Balancers.ChangeAsync(groupId, throughProxy, ct).ConfigureAwait(false)).IsOk);
        Assert.Equal(offer.Id, (await bench.Balancers.FindAsync(groupId, ct).ConfigureAwait(false))!.ProxyChoices[saved.Name]);
        Assert.Equal(offer.WebSocket, (await bench.Outbounds.FindAsync(saved.Id, ct).ConfigureAwait(false))!.CarrierLink);
        var savedRule = (await bench.Rules.FindAsync(madeRule.Record!.Id, ct).ConfigureAwait(false))!;
        Assert.Null(savedRule.ProxyChoice);
        var direct = await bench.Rules.ChangeAsync(savedRule.Id, savedRule with { ProxyChoice = "" }, ct).ConfigureAwait(false);
        Assert.Equal("outbound-proxy-conflict", direct.Code);

        Assert.True((await bench.Balancers.ChangeAsync(groupId, group, ct).ConfigureAwait(false)).IsOk);
        Assert.False((await bench.Outbounds.FindAsync(saved.Id, ct).ConfigureAwait(false))!.UsesProxy);
        Assert.True((await bench.Rules.ChangeAsync(savedRule.Id, savedRule with { ProxyChoice = offer.Id }, ct).ConfigureAwait(false)).IsOk);
        Assert.True((await bench.Balancers.ChangeAsync(groupId, group, ct).ConfigureAwait(false)).IsOk);
        Assert.Equal(offer.Id, (await bench.Outbounds.FindAsync(saved.Id, ct).ConfigureAwait(false))!.ActiveProxy);
        var blockedGroup = await bench.Balancers.ChangeAsync(groupId, group with
        {
            ProxyChoices = new Dictionary<string, string> { [saved.Name] = "" },
        }, ct).ConfigureAwait(false);
        Assert.Equal("outbound-proxy-conflict", blockedGroup.Code);
        Assert.Empty((await bench.Balancers.FindAsync(groupId, ct).ConfigureAwait(false))!.ProxyChoices);
    }
}
