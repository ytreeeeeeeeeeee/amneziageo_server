using System.Security.Cryptography;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Dal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public sealed class FederationExchangeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 20, 1, 0, TimeSpan.Zero);

    private const string Address = "https://peer.example.net/";

    private const string Roles = """[{"role":"updates","direction":"both"}]""";

    [Fact]
    public void SignaturesBindCatalogToSenderRecipientLinkAndTime()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var identity = new FederationSigningIdentity(Guid.NewGuid(), key.ExportPkcs8PrivateKey());
        var recipient = Guid.NewGuid();
        var credentials = new FederationCredentials("test-link", key.ExportSubjectPublicKeyInfo());
        var peer = new FederationExchangeState(new FederationPeer(identity.ServerId, Address, Roles, Now),
            credentials, null, null, null, null);
        var auth = new FederationSignatures(NullLogger<FederationSignatures>.Instance);
        var nonce = FederationSignatures.NewNonce();
        var message = FederationSignatures.Sign(identity, recipient, credentials.LinkId, 17, Now,
            [new FederationCatalog("updates", true, [])], replyTo: nonce);
        var read = auth.Verify(message, peer, recipient, Now);

        Assert.NotNull(read);
        Assert.Equal(17, read.Revision);
        Assert.Equal(nonce, read.ReplyTo);
        Assert.Equal("updates", Assert.Single(read.Catalogs).Role);
        Assert.True(FederationSync.MatchesRoles(read.Catalogs, ["updates"]));
        Assert.False(FederationSync.MatchesRoles(read.Catalogs, ["subscriptions"]));
        Assert.False(FederationSync.MatchesRoles(read.Catalogs, []));
        Assert.Equal(credentials.PeerKey, auth.ReadPublicKey(FederationSignatures.PublicKey(identity)));
        Assert.Null(auth.Verify(message, peer, Guid.NewGuid(), Now));
        Assert.Null(auth.Verify(message, peer, recipient, Now + FederationSignatures.MessageLifetime + TimeSpan.FromSeconds(1)));
        Assert.Null(auth.Verify(message, peer with { Credentials = credentials with { LinkId = "other-link" } }, recipient, Now));
        Assert.Null(auth.Verify(message with { SenderId = Guid.NewGuid() }, peer, recipient, Now));
        var forged = message with { Payload = (message.Payload[0] == 'A' ? "B" : "A") + message.Payload[1..] };
        Assert.Null(auth.Verify(forged, peer, recipient, Now));

        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var wrongKey = credentials with { PeerKey = otherKey.ExportSubjectPublicKeyInfo() };
        Assert.Null(auth.Verify(message, peer with { Credentials = wrongKey }, recipient, Now));
    }

    [Fact]
    public async Task LegacyPairSurvivesUpgradeAndNewInviteEnablesExchange()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync().ConfigureAwait(false);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        using var db = new AppDbContext(options);
        var migrations = db.GetService<IMigrator>();
        var ct = TestContext.Current.CancellationToken;
        var localId = Guid.NewGuid();
        var peerId = Guid.NewGuid();
        var pairedAt = Now.AddDays(-1).UtcDateTime;
        const string previous = "20261205195000_FederationPairing";

        await migrations.MigrateAsync(previous, ct).ConfigureAwait(false);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO FederationIdentity (Id, ServerId) VALUES (1, {localId})", ct).ConfigureAwait(false);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO FederationPeers (Id, HttpsAddress, RolesJson, PairedUtc) VALUES ({peerId}, {Address}, {Roles}, {pairedAt})",
            ct).ConfigureAwait(false);
        await migrations.MigrateAsync(cancellationToken: ct).ConfigureAwait(false);
        Assert.False(db.Database.HasPendingModelChanges());
        var store = new FederationStore(db);
        var old = await store.FindExchangeAsync(peerId, ct).ConfigureAwait(false);
        Assert.NotNull(old);
        Assert.Null(old.Credentials);
        Assert.Equal(pairedAt, old.Peer.PairedUtc.UtcDateTime);

        var signer = await store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        Assert.Equal(localId, signer.ServerId);
        Assert.Equal(signer.SigningKey, (await store.GetSigningIdentityAsync(ct).ConfigureAwait(false)).SigningKey);
        var invite = await store.CreateInvitationAsync(Roles, Now.AddDays(1), ct).ConfigureAwait(false);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var link = new FederationCredentials(FederationSignatures.LinkId(invite), key.ExportSubjectPublicKeyInfo());
        Assert.Equal(FederationAcceptResult.Accepted,
            await store.AcceptInvitationAsync(invite, peerId, Address, Roles, Now, ct, link).ConfigureAwait(false));
        Assert.Equal(FederationAcceptResult.Accepted,
            await store.AcceptInvitationAsync(invite, peerId, Address, Roles, Now, ct, link).ConfigureAwait(false));
        Assert.Equal(FederationAcceptResult.InvalidInvitation,
            await store.AcceptInvitationAsync(invite, peerId, Address, Roles, Now, ct, link with { PeerKey = [1] }).ConfigureAwait(false));
        var upgraded = await store.FindExchangeAsync(peerId, ct).ConfigureAwait(false);
        Assert.NotNull(upgraded?.Credentials);
        Assert.Equal(old.Peer, upgraded.Peer);
        Assert.Equal(link.PeerKey, upgraded.Credentials.PeerKey);

        await migrations.MigrateAsync(previous, ct).ConfigureAwait(false);
        var peers = await db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM FederationPeers").SingleAsync(ct)
            .ConfigureAwait(false);
        Assert.Equal(1, peers);
    }

    [Fact]
    public async Task ReplayAndRevocationDoNotRestoreAnOldCatalog()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync().ConfigureAwait(false);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        using var db = new AppDbContext(options);
        var ct = TestContext.Current.CancellationToken;
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var peerId = Guid.NewGuid();
        var oldLink = new FederationCredentials("old-link", [1]);
        var newLink = new FederationCredentials("new-link", [2]);
        Assert.True(await store.AddPeerAsync(peerId, Address, Roles, Now, ct, oldLink).ConfigureAwait(false));
        Assert.Single(await store.DueExchangesAsync(Now, 16, ct).ConfigureAwait(false));
        Assert.Equal(1, await store.ReserveExchangeRevisionAsync(peerId, oldLink.LinkId, ct).ConfigureAwait(false));
        Assert.Equal(2, await store.ReserveExchangeRevisionAsync(peerId, oldLink.LinkId, ct).ConfigureAwait(false));
        Assert.True(await store.ReceiveExchangeAsync(peerId, oldLink.LinkId, 5, """["current"]""", Now, ct).ConfigureAwait(false));
        Assert.False(await store.ReceiveExchangeAsync(peerId, oldLink.LinkId, 5, """["repeat"]""", Now, ct).ConfigureAwait(false));
        Assert.False(await store.ReceiveExchangeAsync(peerId, oldLink.LinkId, 4, """["stale"]""", Now, ct).ConfigureAwait(false));
        await store.RecordExchangeAttemptAsync(peerId, oldLink.LinkId, Now.AddSeconds(1), "unreachable", ct).ConfigureAwait(false);
        var state = await store.FindExchangeAsync(peerId, ct).ConfigureAwait(false);
        Assert.Equal("""["current"]""", state?.ReceivedJson);
        Assert.Equal(Now, state?.LastSuccessAt);
        Assert.Empty(await store.DueExchangesAsync(Now, 16, ct).ConfigureAwait(false));

        await store.RecordExchangeAttemptAsync(peerId, oldLink.LinkId, Now.AddSeconds(2), "unauthorized", ct).ConfigureAwait(false);
        Assert.Null((await store.FindExchangeAsync(peerId, ct).ConfigureAwait(false))?.ReceivedJson);
        Assert.True(await store.RevokePeerAsync(peerId, ct).ConfigureAwait(false));
        Assert.True(await store.AddPeerAsync(peerId, Address, Roles, Now, ct, newLink).ConfigureAwait(false));
        Assert.Equal(0, await store.ReserveExchangeRevisionAsync(peerId, oldLink.LinkId, ct).ConfigureAwait(false));
        Assert.False(await store.ReceiveExchangeAsync(peerId, oldLink.LinkId, 6, "[]", Now, ct).ConfigureAwait(false));
        Assert.True(await store.ReceiveExchangeAsync(peerId, newLink.LinkId, 1, "[]", Now, ct).ConfigureAwait(false));
    }
}
