using System.Buffers.Text;
using System.Security.Cryptography;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public sealed class FederationReplicaProtocolTests
{
    [Fact]
    public void ReplicaMessagesAreBoundToRecipientLinkRequestAndTime()
    {
        var now = new DateTimeOffset(2026, 12, 5, 20, 30, 0, TimeSpan.Zero);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var identity = new FederationSigningIdentity(Guid.NewGuid(), key.ExportPkcs8PrivateKey());
        var credentials = new FederationCredentials("test-link", key.ExportSubjectPublicKeyInfo());
        var peer = new FederationExchangeState(new FederationPeer(identity.ServerId, "https://peer.example.net/",
            """[{"role":"subscriptions","direction":"receive"}]""", now), credentials, null, null, null, null);
        var signer = new FederationSignatures(NullLogger<FederationSignatures>.Instance);
        var sync = new FederationReplicaSync(null!, null!, signer, null!, null!, TimeProvider.System,
            NullLogger<FederationReplicaSync>.Instance, null!);
        var recipient = Guid.NewGuid();
        var requestNonce = FederationSignatures.NewNonce();
        var message = new FederationReplicaMessage(1, identity.ServerId, recipient, credentials.LinkId, 17,
            now, FederationSignatures.NewNonce(), requestNonce, []);
        var signed = FederationSignatures.SignDocument(identity, message);

        Assert.Equal("receive", FederationReplicaSync.Direction(peer));
        Assert.NotNull(sync.Verify(signed, peer, credentials, FederationReplicaSync.LegacyVersion, recipient, requestNonce, now));
        Assert.Null(sync.Verify(signed, peer, credentials, FederationReplicaSync.LegacyVersion, Guid.NewGuid(), requestNonce, now));
        Assert.Null(sync.Verify(signed, peer, credentials with { LinkId = "other" }, FederationReplicaSync.LegacyVersion, recipient, requestNonce, now));
        Assert.Null(sync.Verify(signed, peer, credentials, FederationReplicaSync.LegacyVersion, recipient, null, now));
        Assert.Null(sync.Verify(signed, peer, credentials, FederationReplicaSync.LegacyVersion, recipient, requestNonce, now.AddMinutes(4)));
        Assert.Null(sync.Verify(signed with { SenderId = Guid.NewGuid() }, peer, credentials, FederationReplicaSync.LegacyVersion, recipient, requestNonce, now));

        var catalog = FederationSignatures.Sign(identity, recipient, credentials.LinkId, 17, now,
            [new FederationCatalog("subscriptions", true, [])], replyTo: requestNonce);
        Assert.Null(sync.Verify(catalog, peer, credentials, FederationReplicaSync.LegacyVersion, recipient, requestNonce, now));
        Assert.Null(signer.Verify(signed, peer, recipient, now));
        var forged = signed with { Payload = (signed.Payload[0] == 'A' ? "B" : "A") + signed.Payload[1..] };
        Assert.Null(sync.Verify(forged, peer, credentials, FederationReplicaSync.LegacyVersion, recipient, requestNonce, now));
    }

    [Fact]
    public void FullSnapshotRequiresOwnershipForEveryRole()
    {
        var now = new DateTimeOffset(2026, 12, 6, 0, 30, 0, TimeSpan.Zero);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var identity = new FederationSigningIdentity(Guid.NewGuid(), key.ExportPkcs8PrivateKey());
        var credentials = new FederationCredentials("test-link", key.ExportSubjectPublicKeyInfo());
        var signer = new FederationSignatures(NullLogger<FederationSignatures>.Instance);
        var sync = new FederationReplicaSync(null!, null!, signer, null!, null!, TimeProvider.System,
            NullLogger<FederationReplicaSync>.Instance, null!);
        var recipient = Guid.NewGuid();
        var publicKey = Curve25519.Create().PublicKey;
        var endpoint = new ServerConfig { Id = 1, Name = "vpn", Host = "vpn.example.test", PublicKey = publicKey, ListenPort = 443 };
        var client = ClientDefaults.Fresh(endpoint.Id, "first") with { Address = ["10.0.0.2/32"] };
        var body = new ClientFeed([ClientLink.Link(endpoint, client)], 0, 0, 0).Body;
        var configHash = Base64Url.EncodeToString(RefreshTokenStore.Fingerprint("configuration"));
        var subscriptionHash = Base64Url.EncodeToString(RefreshTokenStore.Fingerprint("subscription"));
        var config = new FederationReplicaDocument(configHash, body, [12L], "amnezia");
        var subscription = new FederationReplicaDocument(subscriptionHash, body);
        var message = new FederationReplicaMessage(3, identity.ServerId, recipient, credentials.LinkId, 17,
            now, FederationSignatures.NewNonce(), null, [subscription, config]);
        var signed = FederationSignatures.SignDocument(identity, message);
        var peer = Peer("""[{"role":"subscriptions","direction":"receive"},{"role":"amnezia","profiles":true,"direction":"both"}]""");

        Assert.Null(sync.Verify(signed, peer, credentials, FederationReplicaSync.PublicVersion, recipient, null, now));
        var own = peer with { Policy = peer.Policy with { Roles = [.. peer.Policy.Roles.Select(role => role with { Own = true })] } };
        Assert.NotNull(sync.Verify(signed, own, credentials, FederationReplicaSync.PublicVersion, recipient, null, now));
        var partial = own with { Policy = own.Policy with { Roles = [.. own.Policy.Roles.Select(role => role with { Own = role.Role == "subscriptions" })] } };
        Assert.Null(sync.Verify(signed, partial, credentials, FederationReplicaSync.PublicVersion, recipient, null, now));
        Assert.Null(sync.Verify(signed, peer, credentials, FederationReplicaSync.LegacyVersion, recipient, null, now));
        Assert.Null(sync.Verify(signed, Peer("""[{"role":"subscriptions","direction":"receive"},{"role":"amnezia","profiles":true,"direction":"send"}]"""),
            credentials, FederationReplicaSync.PublicVersion, recipient, null, now));
        Assert.Null(sync.Verify(signed, Peer("""[{"role":"amnezia","profiles":true,"direction":"receive"}]"""),
            credentials, FederationReplicaSync.PublicVersion, recipient, null, now));

        FederationExchangeState Peer(string roles) =>
            new(new FederationPeer(identity.ServerId, "https://peer.example.net/", roles, now), credentials, null, null, null, null);
    }

    [Fact]
    public void ProtectedReplicasAreBoundToTheirMirrorCredentials()
    {
        var protection = new FederationReplicaProtection(new EphemeralDataProtectionProvider(),
            NullLogger<FederationReplicaProtection>.Instance);
        const string body = "private config for test";

        var stored = protection.Protect("mirror-one", body);

        Assert.DoesNotContain(body, stored);
        Assert.Equal(body, protection.Read("mirror-one", stored));
        Assert.Null(protection.Read("mirror-two", stored));
        Assert.Null(protection.Read("mirror-one", body));
    }
}
