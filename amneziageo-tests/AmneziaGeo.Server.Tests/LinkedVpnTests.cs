using System.Buffers.Text;
using System.Globalization;
using System.Text.Json;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace AmneziaGeo.Server.Tests;

public partial class ServiceTests
{
    [Fact]
    public async Task HelloRejectsAnImportedKeyWithNoSharedSecret()
    {
        var ct = TestContext.Current.CancellationToken;
        using var bench = new Bench();
        var endpoint = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg0"), ct).ConfigureAwait(false)).Record!;
        var bytes = new byte[Curve25519.KeySize];
        bytes[0] = 1;
        var key = Convert.ToBase64String(bytes);
        var peer = await bench.Clients.AddAsync(new TunnelClient
        {
            Name = "import", ConfigId = endpoint.Id, Address = ["10.8.0.7/32"], PublicKey = key,
        }, ct).ConfigureAwait(false);
        Assert.True(peer.IsOk);
        var now = bench.Clock.GetUtcNow().ToUnixTimeSeconds();
        var nonce = PeerToken.Nonce();
        var shared = PeerToken.Shared(endpoint.PrivateKey, key);
        Assert.Equal(new byte[Curve25519.KeySize], shared);
        var token = new HelloRequest(key, now, nonce, PeerToken.Proof(shared, key, now, nonce));
        var answer = await AskAsync(Desk(bench, new SpeedTickets(bench.Clock)), Point(endpoint), token).ConfigureAwait(false);
        Assert.Equal(403, answer.Status);
        Assert.Equal("bad-proof", Error(answer));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LinkedVpnRequiresAnActivePublicPeerAndEncryptedTransportRequest(bool withPsk)
    {
        var ct = TestContext.Current.CancellationToken;
        var catalog = new VpnCatalog();
        using var a = new Bench(configure: catalog.Register);
        using var b = new Bench(configure: catalog.Register);
        var main = (await a.Configs.AddAsync(ConfigDefaults.Fresh("awg0") with { Host = "main.example" }, ct)
            .ConfigureAwait(false)).Record!;
        var endpoint = (await b.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with
        {
            Host = "backup.example", Address = ["10.17.0.1/24"], ListenPort = 51666, ServicesPort = 51888,
        }, ct).ConfigureAwait(false)).Record!;
        var current = (await a.Clients.AddAsync(ClientDefaults.Fresh(main.Id, "first") with { Address = ["10.8.0.2/32"] }, ct)
            .ConfigureAwait(false)).Record!;
        var local = (await b.Clients.AddAsync(new TunnelClient
        {
            Name = "reserve", ConfigId = endpoint.Id, Address = ["10.17.0.7/32"], PublicKey = current.PublicKey,
            PresharedKey = withPsk ? Curve25519.Create().PrivateKey : "",
        }, ct).ConfigureAwait(false)).Record!;
        Assert.Empty(local.PrivateKey);
        Assert.Equal(current.PublicKey, local.PublicKey);
        Assert.NotEqual(main.PublicKey, endpoint.PublicKey);
        var stranger = (await b.Clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "second") with { Address = ["10.17.0.8/32"] }, ct)
            .ConfigureAwait(false)).Record!;
        var receiver = a.Services.GetRequiredService<FederationStore>();
        var source = b.Services.GetRequiredService<FederationStore>();
        var issuer = await receiver.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        var backup = await source.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        var link = FederationSignatures.LinkId(PeerToken.Nonce());
        var now = b.Clock.GetUtcNow();
        Assert.True(await receiver.AddPeerAsync(backup.ServerId, "https://backup.example/",
            """[{"role":"amnezia","direction":"receive","profiles":true}]""", now, ct,
            new FederationCredentials(link, Base64Url.DecodeFromChars(FederationSignatures.PublicKey(backup)))).ConfigureAwait(false));
        Assert.True(await source.AddPeerAsync(issuer.ServerId, "https://main.example/",
            """[{"role":"amnezia","direction":"send","profiles":true}]""", now, ct,
            new FederationCredentials(link, Base64Url.DecodeFromChars(FederationSignatures.PublicKey(issuer)))).ConfigureAwait(false));
        var policy = (await source.FindExchangeAsync(issuer.ServerId, ct).ConfigureAwait(false))!.Policy;
        Assert.True(await source.SetPeerPolicyAsync(issuer.ServerId, link,
            policy with { Roles = [policy.Roles[0] with { PublishToClients = true }] }, ct).ConfigureAwait(false));
        Assert.NotNull(await source.SetReplicaSelectionsAsync(issuer.ServerId, link, [local.Id], [], [], [], ct, "amnezia",
            publicOnly: true).ConfigureAwait(false));
        var state = (await source.FindExchangeAsync(issuer.ServerId, ct).ConfigureAwait(false))!;
        var docs = await b.Services.GetRequiredService<IFederationReplicaSource>()
            .BuildAsync(state, FederationReplicaSync.PublicVersion, ct).ConfigureAwait(false);
        var profile = Assert.Single(Assert.Single(docs).PublicProfiles!);
        Assert.Equal(local.PublicKey, profile.ClientPublicKey);
        var stamp = JsonSerializer.Deserialize<ProfileStamp>(Base64Url.DecodeFromChars(profile.Proof!.Payload), FederationProtocol.Json)!;
        var id = endpoint.Id.ToString(CultureInfo.InvariantCulture);
        catalog.Item = new FederationCatalogItem(id, endpoint.Host, endpoint.ListenPort);
        var sync = new FederationReplicaMessage(3, backup.ServerId, issuer.ServerId, link, 1, now,
            FederationSignatures.NewNonce(), null, docs);
        var accepted = await a.Services.GetRequiredService<FederationReplicaSync>()
            .AcceptAsync(FederationSignatures.SignDocument(backup, sync), ct, 3).ConfigureAwait(false);
        Assert.Equal(200, accepted.Status);

        var firstDesk = VpnDesk(a);
        var secondDesk = VpnDesk(b);
        var port = ServicePoints.Of([endpoint], "", "").Single(point => point.Port == endpoint.ListenPort);
        var normalToken = Token(current.PrivateKey, endpoint.PublicKey, now);
        var normal = await AskAsync(secondDesk, port, normalToken).ConfigureAwait(false);
        Assert.False(OpenHello(normal.Body, current.PrivateKey, endpoint.PublicKey, normalToken.Nonce!).TryGetProperty("vpnTransport", out _));
        await PublishAsync(1, false).ConfigureAwait(false);
        Assert.False((await FeaturesAsync().ConfigureAwait(false)).TryGetProperty("linkedVpn", out _));
        await PublishAsync(2, true).ConfigureAwait(false);
        var features = await FeaturesAsync().ConfigureAwait(false);
        var vpn = features.GetProperty("linkedVpn").Deserialize<LinkedVpnList>(Web)!;
        var linked = features.GetProperty("linkedNodes").Deserialize<LinkedNodes>(Web)!;
        Assert.Equal(linked.Revision, vpn.Revision);
        var entry = Assert.Single(vpn.Entries);
        Assert.Equal(backup.ServerId, entry.Server);
        Assert.Equal(id, entry.Id);
        Assert.Equal(profile.Proof, entry.Profile.Proof);
        Assert.Equal(endpoint.PublicKey, entry.Profile.ServerPublicKey);
        Assert.Equal(local.Address, entry.Profile.Addresses);
        Assert.Contains(linked.Nodes, node => node.Server == entry.Server && node.Id == entry.Id && node.Role == "amnezia");
        var json = features.GetRawText();
        foreach (var secret in new[] { current.PrivateKey, main.PrivateKey, endpoint.PrivateKey, local.PresharedKey,
            endpoint.Obfuscation.HeaderProtectionKey, stranger.PublicKey }.Where(value => value.Length > 0))
        {
            Assert.DoesNotContain(JsonSerializer.Serialize(secret, Web), json, StringComparison.Ordinal);
        }

        var request = new VpnTransportRequest(issuer.ServerId, id, local.Id, stamp.Revision, stamp.Digest, profile.Proof);
        var available = await AskVpnAsync(request).ConfigureAwait(false);
        var transport = available!.Value.GetProperty("vpnTransport").Deserialize<VpnTransportAnswer>(Web)!;
        Assert.Single(available.Value.EnumerateObject());
        Assert.Equal(stamp.Digest, transport.Digest);
        Assert.Equal(local.PresharedKey, transport.PresharedKey);
        Assert.Equal(endpoint.Obfuscation.HeaderProtectionKey, transport.Obfuscation["HeaderProtectionKey"]);
        Assert.Equal(endpoint.Obfuscation.I1, transport.Obfuscation["I1"]);
        Assert.False(transport.Obfuscation.ContainsKey("PrivateKey"));
        Assert.Null(await AskVpnAsync(request, stranger.PrivateKey).ConfigureAwait(false));
        Assert.Null(await AskVpnAsync(request with { Member = stranger.Id }).ConfigureAwait(false));
        Assert.Null(await AskVpnAsync(request with { Id = "1234" }).ConfigureAwait(false));
        Assert.Null(await AskVpnAsync(request with { Revision = stamp.Revision + 1 }).ConfigureAwait(false));
        Assert.Null(await AskVpnAsync(request with { Digest = new string('0', 64) }).ConfigureAwait(false));
        Assert.Null(await AskVpnAsync(request with { Issuer = Guid.NewGuid() }).ConfigureAwait(false));
        Assert.Null(await AskVpnAsync(request with { Proof = FederationSignatures.SignDocument(issuer, stamp) }).ConfigureAwait(false));
        b.Clock.Pass(TimeSpan.FromHours(25));
        Assert.Null(await AskVpnAsync(request).ConfigureAwait(false));
        b.Clock.Now = now;
        a.Clock.Pass(TimeSpan.FromHours(25));
        Assert.False((await FeaturesAsync().ConfigureAwait(false)).TryGetProperty("linkedVpn", out _));
        a.Clock.Now = now;
        catalog.Running = false;
        Assert.Null(await AskVpnAsync(request).ConfigureAwait(false));
        catalog.Running = true;
        await source.RecordExchangeAttemptAsync(issuer.ServerId, link, now, "unreachable", ct).ConfigureAwait(false);
        Assert.NotNull(await AskVpnAsync(request).ConfigureAwait(false));
        var moved = local with { Address = ["10.17.0.10/32"] };
        Assert.True((await b.Clients.ChangeAsync(local.Id, moved, ct).ConfigureAwait(false)).IsOk);
        Assert.Null(await AskVpnAsync(request).ConfigureAwait(false));
        var replaced = local with { PresharedKey = Curve25519.Create().PrivateKey };
        Assert.True((await b.Clients.ChangeAsync(local.Id, replaced, ct).ConfigureAwait(false)).IsOk);
        Assert.Null(await AskVpnAsync(request).ConfigureAwait(false));
        Assert.True((await b.Clients.ChangeAsync(local.Id, local, ct).ConfigureAwait(false)).IsOk);
        Assert.NotNull(await AskVpnAsync(request).ConfigureAwait(false));
        Assert.NotNull(await source.SetReplicaSelectionsAsync(issuer.ServerId, link, [], [local.Id], [], [], ct, "amnezia",
            publicOnly: true).ConfigureAwait(false));
        Assert.Null(await AskVpnAsync(request).ConfigureAwait(false));
        var duplicate = docs[0] with { TokenHash = FederationSignatures.LinkId(PeerToken.Nonce()) };
        var repeated = sync with { Revision = 2, Nonce = FederationSignatures.NewNonce(), Replicas = [docs[0], duplicate] };
        var copies = a.Services.GetRequiredService<FederationReplicaSync>();
        Assert.Equal(200, (await copies.AcceptAsync(FederationSignatures.SignDocument(backup, repeated), ct, 3)
            .ConfigureAwait(false)).Status);
        Assert.False((await FeaturesAsync().ConfigureAwait(false)).TryGetProperty("linkedVpn", out _));
        var restored = sync with { Revision = 3, Nonce = FederationSignatures.NewNonce() };
        Assert.Equal(200, (await copies.AcceptAsync(FederationSignatures.SignDocument(backup, restored), ct, 3)
            .ConfigureAwait(false)).Status);
        Assert.True((await FeaturesAsync().ConfigureAwait(false)).TryGetProperty("linkedVpn", out _));
        Assert.True(await receiver.SetEnabledAsync(backup.ServerId, now, false, ct).ConfigureAwait(false));
        Assert.False((await FeaturesAsync().ConfigureAwait(false)).TryGetProperty("linkedVpn", out _));

        async Task PublishAsync(long revision, bool publish)
        {
            var catalogs = new[] { new FederationCatalog("amnezia", true, [catalog.Item!], publish) };
            Assert.True(await receiver.ReceiveExchangeAsync(backup.ServerId, link, revision,
                JsonSerializer.Serialize(catalogs, FederationProtocol.Json), now, ct).ConfigureAwait(false));
        }

        async Task<JsonElement> FeaturesAsync()
        {
            var token = Token(current.PrivateKey, main.PublicKey, a.Clock.GetUtcNow());
            var reply = await AskAsync(firstDesk, Point(main), token).ConfigureAwait(false);
            Assert.Equal(200, reply.Status);
            return OpenHello(reply.Body, current.PrivateKey, main.PublicKey, token.Nonce!);
        }

        async Task<JsonElement?> AskVpnAsync(VpnTransportRequest ask, string? privateKey = null)
        {
            var secret = privateKey ?? current.PrivateKey;
            var token = Token(secret, endpoint.PublicKey, b.Clock.GetUtcNow());
            var shared = PeerToken.Shared(secret, endpoint.PublicKey);
            var body = JsonSerializer.SerializeToUtf8Bytes(new { vpnTransport = ask }, Web);
            var requestToken = token with { Says = PeerToken.Seal(shared, token.Nonce!, body, PeerToken.SaysContext) };
            var reply = await AskAsync(secondDesk, port, requestToken).ConfigureAwait(false);
            if (reply.Status == 403)
            {
                return null;
            }

            Assert.Equal(200, reply.Status);
            return OpenHello(reply.Body, secret, endpoint.PublicKey, token.Nonce!);
        }
    }

    private static JsonElement OpenHello(byte[] body, string privateKey, string publicKey, string nonce)
    {
        var answer = JsonSerializer.Deserialize<SealedAnswer>(body, Web)!;
        var plain = PeerToken.Open(PeerToken.Shared(privateKey, publicKey), nonce, answer);
        Assert.NotNull(plain);
        using var document = JsonDocument.Parse(plain);
        return document.RootElement.GetProperty("features").Clone();
    }

    private static ServiceDesk VpnDesk(Bench bench) => new(bench.Scopes, new SpeedTickets(bench.Clock),
        [new LinkedNodesOffer(bench.Scopes, bench.Clock, NullLogger<LinkedNodesOffer>.Instance)],
        new SubscriptionState(), Life(), Options.Create(new JsonOptions()), NullLogger<ServiceDesk>.Instance);

    private sealed class VpnCatalog : IFederationCatalogSource, IFederationAvailability, IFederationTransport
    {
        public FederationCatalogItem? Item { get; set; }
        public bool Running { get; set; } = true;

        public void Register(IServiceCollection services)
        {
            services.AddSingleton<IFederationCatalogSource>(this);
            services.AddSingleton<IFederationAvailability>(this);
            services.AddSingleton<IFederationTransport>(this);
            services.AddSingleton<FederationSignatures>();
            services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
            services.AddSingleton<FederationReplicaProtection>();
            services.AddSingleton<SubscriptionState>();
            services.AddScoped<IFederationReplicaSource, FederationReplicaFeeds>();
            services.AddScoped<FederationReplicaSync>();
            services.AddScoped<FederationSync>();
            services.AddScoped<LinkedVpnTransport>();
        }

        public Task<string[]> ReadAsync(CancellationToken ct) => Task.FromResult(new[] { "amnezia" });

        public Task<FederationCatalog[]> ReadAsync(IEnumerable<string> roles, CancellationToken ct) =>
            Task.FromResult(new[] { new FederationCatalog("amnezia", Running, Running ? [Item!] : []) });

        public Task<FederationReply<T>?> CallAsync<T>(Uri panel, string action, string? token, object? body,
            CancellationToken ct, int maxResponseBytes) => throw new InvalidOperationException(action);
    }
}
