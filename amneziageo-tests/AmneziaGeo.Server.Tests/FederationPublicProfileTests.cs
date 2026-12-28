using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public sealed class FederationPublicProfileTests
{
    [Fact]
    public void StandaloneProjectionIncludesOnlyTypedPublicFields()
    {
        var server = Curve25519.Create();
        var client = Curve25519.Create();
        var psk = Curve25519.Create().PrivateKey;
        var headerKey = Curve25519.Create().PrivateKey;
        var wire = new ServerConfig
        {
            Id = 1, Name = "vpn", Host = "vpn.example.test", PublicKey = server.PublicKey, PrivateKey = server.PrivateKey,
            ListenPort = 443, AllowedIps = ["0.0.0.0/0", "::/0"], Dns = ["9.9.9.9", "2001:4860:4860::8888"],
            Obfuscation = new ObfuscationSettings { HeaderProtectionKey = headerKey, I1 = "fixture-obfuscation" },
            Mtu = 1320, Keepalive = 25,
        };
        var member = new TunnelClient
        {
            Id = 42, ConfigId = wire.Id, Name = "fixture-user-name", PublicKey = client.PublicKey, PrivateKey = client.PrivateKey,
            Address = ["10.0.0.2/32", "fd00::2/128"], PresharedKey = psk, Note = "fixture-note", SubscriptionId = "fixture-subscription",
        };
        var link = ClientLink.Link(wire, member, proxyList: "fixture-proxy-token", updateSources: "fixture-update-source");
        var profile = FederationPublicProfile.FromLink(member.Id, link);
        Assert.NotNull(profile);
        Assert.Equal(member.Id, profile.MemberId);
        Assert.Equal(client.PublicKey, profile.ClientPublicKey);
        Assert.Equal(server.PublicKey, profile.ServerPublicKey);
        Assert.Equal(wire.Host, profile.Host);
        Assert.Equal(wire.ListenPort, profile.Port);
        Assert.Equal(member.Address, profile.Addresses);
        Assert.Equal(wire.AllowedIps, profile.AllowedIps);
        Assert.Equal(wire.Dns, profile.Dns);
        Assert.Equal(wire.Mtu, profile.Mtu);
        Assert.Equal(wire.Keepalive, profile.Keepalive);
        var text = JsonSerializer.Serialize(profile, FederationProtocol.Json);
        foreach (var secret in new[] { client.PrivateKey, server.PrivateKey, psk, headerKey, member.Name, member.Note,
            member.SubscriptionId, "fixture-obfuscation", "fixture-proxy-token", "fixture-update-source", "vpn://" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SignedPublicFieldsAreBoundToOneMemberRoleAndServer()
    {
        var now = DateTimeOffset.UtcNow;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var issuer = new FederationSigningIdentity(Guid.NewGuid(), key.ExportPkcs8PrivateKey());
        var state = new FederationExchangeState(new FederationPeer(issuer.ServerId, "https://issuer.example/", "[]", now),
            new FederationCredentials("link", key.ExportSubjectPublicKeyInfo()), null, null, null, null);
        var endpoint = ConfigDefaults.Fresh("awg0") with { Id = 21, Host = "vpn.example", Address = ["10.0.0.1/24"] };
        var client = ClientDefaults.Fresh(endpoint.Id, "first") with { Id = 7, Address = ["10.0.0.2/32"] };
        var profile = FederationPublicProfile.FromLink(client.Id, ClientLink.Link(endpoint, client))!;
        var signed = LinkedProfileAccess.Sign(issuer, "subscriptions", endpoint, client, profile, now.UtcTicks);
        var signatures = new FederationSignatures(NullLogger<FederationSignatures>.Instance);
        Assert.True(LinkedProfileAccess.ValidProof(signed, "subscriptions", state, signatures, now));
        Assert.False(LinkedProfileAccess.ValidProof(signed, "amnezia", state, signatures, now));
        Assert.False(LinkedProfileAccess.ValidProof(signed with { MemberId = 8 }, "subscriptions", state, signatures, now));
        Assert.False(LinkedProfileAccess.ValidProof(signed with { Host = "other.example" }, "subscriptions", state, signatures, now));
        Assert.False(LinkedProfileAccess.ValidProof(signed, "subscriptions", state, signatures, now.AddDays(2)));
    }

    [Fact]
    public void PublicViewCannotContainAnOriginalOrExpandPairedDirections()
    {
        var now = new DateTimeOffset(2026, 12, 6, 19, 0, 0, TimeSpan.Zero);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var identity = new FederationSigningIdentity(Guid.NewGuid(), key.ExportPkcs8PrivateKey());
        var recipient = Guid.NewGuid();
        var link = new FederationCredentials("test-link", key.ExportSubjectPublicKeyInfo());
        var sync = new FederationReplicaSync(null!, null!, new FederationSignatures(NullLogger<FederationSignatures>.Instance),
            null!, null!, TimeProvider.System, NullLogger<FederationReplicaSync>.Instance, null!);
        var hash = Base64Url.EncodeToString(RefreshTokenStore.Fingerprint("test-public-grant"));
        var profile = new FederationPublicProfile(123, Curve25519.Create().PublicKey,
            Curve25519.Create().PublicKey, "vpn.example.test", 443, ["10.0.0.2/32"], ["0.0.0.0/0"], ["1.1.1.1"], 1300, 25);
        var doc = new FederationReplicaDocument(hash, Role: "amnezia", PublicProfiles: [profile]);
        var wire = new FederationReplicaMessage(3, identity.ServerId, recipient, link.LinkId, 17,
            now, FederationSignatures.NewNonce(), null, [doc]);
        var signed = FederationSignatures.SignDocument(identity, wire);
        var receive = State("""[{"role":"amnezia","profiles":true,"direction":"receive"}]""");
        var send = State("""[{"role":"amnezia","profiles":true,"direction":"send"}]""");
        var updates = State("""[{"role":"updates","direction":"both"}]""");

        Assert.True(FederationReplicaSync.CanSendPublic(send, "amnezia"));
        Assert.False(FederationReplicaSync.CanSendOriginals(send, "amnezia"));
        Assert.False(FederationReplicaSync.CanSendPublic(receive, "amnezia"));
        Assert.False(FederationReplicaSync.CanSendPublic(updates, "updates"));
        Assert.NotNull(sync.Verify(signed, receive, link, 3, recipient, null, now));
        Assert.Null(sync.Verify(signed, send, link, 3, recipient, null, now));
        Assert.Null(sync.Verify(signed, updates, link, 3, recipient, null, now));
        Assert.Null(sync.Verify(signed, receive, link, 2, recipient, null, now));
        Assert.False(FederationReplicaSync.ValidDocuments([doc], 2));
        Assert.False(FederationReplicaSync.ValidDocuments([doc with { Body = "fixture-original" }], 3));
        Assert.False(FederationReplicaSync.ValidDocuments([doc with { MemberIds = [profile.MemberId] }], 3));
        Assert.False(FederationReplicaSync.ValidDocuments([doc with { PublicProfiles = [profile, profile] }], 3));
        Assert.False(FederationReplicaSync.ValidDocuments([doc with { PublicProfiles = [profile with { Dns = ["https://example.test/secret"] }] }], 3));

        var json = JsonSerializer.Serialize(profile, FederationProtocol.Json);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<FederationPublicProfile>(
            json[..^1] + ",\"privateKey\":\"fixture-private\"}", FederationProtocol.Json));

        FederationExchangeState State(string roles) =>
            new(new FederationPeer(identity.ServerId, "https://peer.example.test/", roles, now), link, null, null, null, null);
    }
}
