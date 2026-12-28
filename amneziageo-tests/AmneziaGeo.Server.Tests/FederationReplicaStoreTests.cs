using AmneziaGeo.Server.Dal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Tests;

public sealed class FederationReplicaStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 20, 1, 0, TimeSpan.Zero);

    private const string Address = "https://peer.example.net/";
    private const string PreviousMigration = "20261205200000_FederationExchange";
    private const string Send = """[{"role":"subscriptions","direction":"send"}]""";
    private const string Receive = """[{"role":"subscriptions","direction":"receive"}]""";
    private const string Both = """[{"role":"subscriptions","direction":"both"}]""";
    private const string Token = "source-subscription";

    [Fact]
    public async Task GrantsAreExplicitBoundToTheLinkAndRevokedBySourceRotation()
    {
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        var ct = TestContext.Current.CancellationToken;
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var db = CreateContext(connection);
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var sender = await AddPeerAsync(store, Send, "send", ct).ConfigureAwait(false);
        var receiver = await AddPeerAsync(store, Receive, "receive", ct).ConfigureAwait(false);
        var other = await AddPeerAsync(store, Both, "both", ct).ConfigureAwait(false);
        var config = new ConfigEntity { Name = "vpn" };
        db.Configs.Add(config);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var client = new ClientEntity { ConfigId = config.Id, Name = "test-client", SubscriptionId = Token, PublicKey = "public-key" };
        db.Clients.Add(client);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        Assert.Empty(await store.GetReplicaGrantsAsync(sender, "send", ct).ConfigureAwait(false));
        Assert.Null(await store.SetReplicaGrantsAsync(receiver, "receive", [client.Id], [], ct).ConfigureAwait(false));
        Assert.Null(await store.SetReplicaGrantsAsync(sender, "wrong", [client.Id], [], ct).ConfigureAwait(false));

        Assert.Null(await store.SetReplicaGrantsAsync(sender, "send", [client.Id], [], ct).ConfigureAwait(false));
        await OwnershipAsync(store, sender, "send", "subscriptions", ct).ConfigureAwait(false);
        var created = Assert.Single((await store.SetReplicaGrantsAsync(sender, "send", [client.Id], [], ct).ConfigureAwait(false))!);
        var granted = Assert.Single(await store.GetReplicaGrantsAsync(sender, "send", ct).ConfigureAwait(false));
        Assert.Equal(client.Id, created.ClientId);
        Assert.Equal(43, created.Token.Length);
        Assert.NotEqual(Token, created.Token);
        Assert.Equal(RefreshTokenStore.Fingerprint(created.Token), granted.TokenHash);
        Assert.Empty((await store.SetReplicaGrantsAsync(sender, "send", [client.Id], [client.Id], ct).ConfigureAwait(false))!);
        Assert.Null(await store.SetReplicaGrantsAsync(sender, "send", [client.Id + 1], [client.Id], ct).ConfigureAwait(false));
        Assert.Empty(await store.GetReplicaGrantsAsync(other, "both", ct).ConfigureAwait(false));
        Assert.Equal(granted.TokenHash, Assert.Single(await store.GetReplicaGrantsAsync(sender, "send", ct).ConfigureAwait(false)).TokenHash);

        await OwnershipAsync(store, other, "both", "subscriptions", ct).ConfigureAwait(false);
        var distinct = Assert.Single((await store.SetReplicaGrantsAsync(other, "both", [client.Id], [], ct).ConfigureAwait(false))!);
        Assert.NotEqual(created.Token, distinct.Token);
        Assert.True(await store.RevokePeerAsync(other, ct).ConfigureAwait(false));
        var rePaired = new FederationCredentials("both-new", [4]);
        Assert.True(await store.AddPeerAsync(other, Address, Both, Now, ct, rePaired).ConfigureAwait(false));
        Assert.Empty(await store.GetReplicaGrantsAsync(other, rePaired.LinkId, ct).ConfigureAwait(false));

        await db.Clients.Where(row => row.Id == client.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SubscriptionId, "changed"), ct).ConfigureAwait(false);
        await db.Clients.Where(row => row.Id == client.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SubscriptionId, Token), ct).ConfigureAwait(false);
        Assert.Empty(await store.GetReplicaGrantsAsync(sender, "send", ct).ConfigureAwait(false));
        Assert.Null(await store.SetReplicaGrantsAsync(sender, "send", [client.Id], [client.Id], ct).ConfigureAwait(false));
        Assert.Empty(await store.GetReplicaGrantsAsync(sender, "send", ct).ConfigureAwait(false));
        var renewed = Assert.Single((await store.SetReplicaGrantsAsync(sender, "send", [client.Id], [], ct).ConfigureAwait(false))!);
        Assert.NotEqual(created.Token, renewed.Token);

        var trusted = (await store.FindExchangeAsync(sender, ct).ConfigureAwait(false))!.Policy;
        var untrusted = trusted with { Roles = [trusted.Roles.Single() with { Own = false }] };
        Assert.True(await store.SetPeerPolicyAsync(sender, "send", untrusted, ct).ConfigureAwait(false));
        Assert.Empty(await store.GetReplicaGrantsAsync(sender, "send", ct).ConfigureAwait(false));
        await OwnershipAsync(store, sender, "send", "subscriptions", ct).ConfigureAwait(false);
        var regranted = Assert.Single((await store.SetReplicaGrantsAsync(sender, "send", [client.Id], [], ct).ConfigureAwait(false))!);
        Assert.NotEqual(renewed.Token, regranted.Token);

        await db.Clients.Where(row => row.Id == client.Id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        Assert.Equal(0, await db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM FederationReplicaGrants").SingleAsync(ct)
            .ConfigureAwait(false));
    }

    [Fact]
    public async Task RevisionAndRoleGateWholeSnapshotsAcrossRePairAndMigration()
    {
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        var ct = TestContext.Current.CancellationToken;
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var db = CreateContext(connection);
        var migrations = db.GetService<IMigrator>();
        await migrations.MigrateAsync(PreviousMigration, ct).ConfigureAwait(false);
        var peerId = Guid.NewGuid();
        var key = new byte[] { 1 };
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO FederationPeers (Id, HttpsAddress, RolesJson, PairedUtc, LinkId, PeerKey, ReceiveRevision)
            VALUES ({peerId}, {Address}, {Receive}, {Now.UtcDateTime}, 'original', {key}, 7)
            """, ct).ConfigureAwait(false);
        await migrations.MigrateAsync(cancellationToken: ct).ConfigureAwait(false);
        Assert.False(db.Database.HasPendingModelChanges());
        var store = new FederationStore(db);
        var sendPeer = await AddPeerAsync(store, Send, "outgoing", ct).ConfigureAwait(false);
        var other = await AddPeerAsync(store, Both, "other", ct).ConfigureAwait(false);
        var hash = RefreshTokenStore.Fingerprint("mirror");
        var first = new FederationReplica(hash, "encrypted-profile-a");
        var replacement = first with { Body = "encrypted-profile-b" };

        Assert.Equal(1, await store.ReserveReplicaRevisionAsync(peerId, "original", ct).ConfigureAwait(false));
        Assert.Equal(0, await store.ReserveReplicaRevisionAsync(peerId, "wrong", ct).ConfigureAwait(false));
        Assert.False(await store.ReceiveReplicasAsync(sendPeer, "outgoing", 1, Now, [first], ct).ConfigureAwait(false));
        Assert.False(await store.ReceiveReplicasAsync(peerId, "original", 1, Now, [first, replacement], ct).ConfigureAwait(false));
        Assert.False(await store.ReceiveReplicasAsync(peerId, "original", 1, Now, [first], ct).ConfigureAwait(false));
        await OwnershipAsync(store, peerId, "original", "subscriptions", ct).ConfigureAwait(false);
        await OwnershipAsync(store, other, "other", "subscriptions", ct).ConfigureAwait(false);
        Assert.True(await store.ReceiveReplicasAsync(peerId, "original", 1, Now, [first], ct).ConfigureAwait(false));
        Assert.Equal(first.Body, (await store.FindReplicaAsync(hash, Now, ct).ConfigureAwait(false))?.Body);
        Assert.Null(await store.FindReplicaAsync(hash, Now.AddSeconds(1), ct).ConfigureAwait(false));
        Assert.False(await store.ReceiveReplicasAsync(peerId, "original", 1, Now, [], ct).ConfigureAwait(false));

        Assert.True(await store.ReceiveReplicasAsync(other, "other", 1, Now, [replacement], ct).ConfigureAwait(false));
        Assert.Null(await store.FindReplicaAsync(hash, Now, ct).ConfigureAwait(false));
        Assert.True(await store.ReceiveReplicasAsync(other, "other", 2, Now, [], ct).ConfigureAwait(false));
        Assert.Equal(first.Body, (await store.FindReplicaAsync(hash, Now, ct).ConfigureAwait(false))?.Body);

        Assert.True(await store.ReceiveReplicasAsync(peerId, "original", 2, Now.AddSeconds(1), [replacement], ct).ConfigureAwait(false));
        await store.ClearReplicasAsync(peerId, "original", Now, ct).ConfigureAwait(false);
        Assert.Equal(replacement.Body, (await store.FindReplicaAsync(hash, Now, ct).ConfigureAwait(false))?.Body);
        await store.ClearReplicasAsync(peerId, "original", Now.AddSeconds(1), ct).ConfigureAwait(false);
        Assert.Null(await store.FindReplicaAsync(hash, Now, ct).ConfigureAwait(false));
        Assert.False(await store.ReceiveReplicasAsync(peerId, "original", 2, Now, [first], ct).ConfigureAwait(false));

        Assert.True(await store.ReceiveReplicasAsync(peerId, "original", 3, Now, [first], ct).ConfigureAwait(false));
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE FederationPeers SET RolesJson = {Send} WHERE Id = {peerId}", ct)
            .ConfigureAwait(false);
        Assert.Null(await store.FindReplicaAsync(hash, Now, ct).ConfigureAwait(false));
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE FederationPeers SET RolesJson = {Receive} WHERE Id = {peerId}", ct)
            .ConfigureAwait(false);
        Assert.True(await store.RevokePeerAsync(peerId, ct).ConfigureAwait(false));
        Assert.True(await store.AddPeerAsync(peerId, Address, Receive, Now, ct, new FederationCredentials("new-link", [2]))
            .ConfigureAwait(false));
        Assert.False(await store.ReceiveReplicasAsync(peerId, "original", 4, Now, [first], ct).ConfigureAwait(false));
        Assert.Null(await store.FindReplicaAsync(hash, Now, ct).ConfigureAwait(false));
        await OwnershipAsync(store, peerId, "new-link", "subscriptions", ct).ConfigureAwait(false);
        Assert.True(await store.ReceiveReplicasAsync(peerId, "new-link", 1, Now, [replacement], ct).ConfigureAwait(false));
        await store.PruneReplicasAsync(Now.AddSeconds(1), ct).ConfigureAwait(false);
        Assert.Null(await store.FindReplicaAsync(hash, Now, ct).ConfigureAwait(false));

        await migrations.MigrateAsync(PreviousMigration, ct).ConfigureAwait(false);
        var migratedPeers = await db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM FederationPeers").SingleAsync(ct)
            .ConfigureAwait(false);
        Assert.Equal(3, migratedPeers);
    }

    [Fact]
    public async Task MigrationDropsLegacyFullCopiesAndGrantsButKeepsOriginalProfiles()
    {
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        var ct = TestContext.Current.CancellationToken;
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var db = CreateContext(connection);
        var migrations = db.GetService<IMigrator>();
        const string previous = "20261205202217_FederationReplicas";
        await migrations.MigrateAsync(previous, ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var peer = Guid.NewGuid();
        var key = new byte[] { 1 };
        const string paired = """[{"role":"subscriptions","direction":"both"},{"role":"configs","direction":"send"}]""";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO FederationPeers (Id, HttpsAddress, RolesJson, PairedUtc, LinkId, PeerKey)
            VALUES ({peer}, {Address}, {paired}, {Now.UtcDateTime}, 'previous', {key})
            """, ct).ConfigureAwait(false);
        var config = new ConfigEntity { Name = "vpn" };
        db.Configs.Add(config);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var member = new ClientEntity { ConfigId = config.Id, Name = "previous", PublicKey = "public-key", SubscriptionId = Token };
        db.Clients.Add(member);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var original = RefreshTokenStore.Fingerprint("mirror-grant");
        var source = RefreshTokenStore.Fingerprint(Token);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO FederationReplicaGrants (PeerId, LinkId, ClientId, SourceTokenHash, TokenHash)
            VALUES ({peer}, 'previous', {member.Id}, {source}, {original})
            """, ct).ConfigureAwait(false);
        var hash = RefreshTokenStore.Fingerprint("source-feed");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO FederationReplicas (PeerId, TokenHash, LinkId, Body, ReceivedUtc)
            VALUES ({peer}, {hash}, 'previous', 'legacy-protected-feed', {Now.UtcDateTime})
            """, ct).ConfigureAwait(false);

        await migrations.MigrateAsync(cancellationToken: ct).ConfigureAwait(false);
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await store.GetReplicaGrantsAsync(peer, "previous", ct).ConfigureAwait(false));
        var policy = (await store.FindExchangeAsync(peer, ct).ConfigureAwait(false))!.Policy;
        Assert.False(Assert.Single(policy.Roles).Own);
        Assert.Null(await store.FindReplicaAsync(hash, Now, ct).ConfigureAwait(false));
        Assert.Equal(0, await db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM FederationReplicas")
            .SingleAsync(ct).ConfigureAwait(false));
        Assert.Equal(member.SubscriptionId, (await db.Clients.AsNoTracking().SingleAsync(ct).ConfigureAwait(false)).SubscriptionId);
    }

    [Fact]
    public async Task WholeSubscriptionGrantKeepsItsTokenAcrossAnchorChangesAndRejectsStaleMembership()
    {
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        var ct = TestContext.Current.CancellationToken;
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var db = CreateContext(connection);
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var sender = await AddPeerAsync(store, Send, "send-group", ct).ConfigureAwait(false);
        var receiver = await AddPeerAsync(store, Receive, "receive-group", ct).ConfigureAwait(false);
        var config = new ConfigEntity { Name = "vpn" };
        db.Configs.Add(config);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var first = new ClientEntity { ConfigId = config.Id, Name = "first", SubscriptionId = Token, PublicKey = "public-key-a" };
        var second = new ClientEntity { ConfigId = config.Id, Name = "second", SubscriptionId = Token, PublicKey = "public-key-b" };
        var third = new ClientEntity { ConfigId = config.Id, Name = "third", SubscriptionId = Token, PublicKey = "public-key-c" };
        var outside = new ClientEntity { ConfigId = config.Id, Name = "external", SubscriptionId = "other", PublicKey = "external" };
        db.Clients.AddRange(first, second, third, outside);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        await OwnershipAsync(store, sender, "send-group", "subscriptions", ct).ConfigureAwait(false);
        var stale = new FederationReplicaGroupSelection(first.Id, null,
            FederationStore.ReplicaGroupVersion(Token, [first.Id, second.Id]));
        Assert.Null(await store.SetReplicaSelectionsAsync(sender, "send-group", [outside.Id], [], [stale], [], ct).ConfigureAwait(false));
        Assert.Empty(await store.GetReplicaGrantsAsync(sender, "send-group", ct).ConfigureAwait(false));

        var group = stale with { Version = FederationStore.ReplicaGroupVersion(Token, [first.Id, second.Id, third.Id]) };
        Assert.Null(await store.SetReplicaSelectionsAsync(receiver, "receive-group", [], [], [group], [], ct).ConfigureAwait(false));
        Assert.Null(await store.SetReplicaSelectionsAsync(sender, "send-group", [], [], [group, group], [], ct).ConfigureAwait(false));
        var saved = await store.SetReplicaSelectionsAsync(sender, "send-group", [outside.Id], [], [group], [], ct).ConfigureAwait(false);
        Assert.NotNull(saved);
        var minted = Assert.Single(saved.Groups);
        var single = Assert.Single(saved.Clients);
        var fingerprint = RefreshTokenStore.Fingerprint(minted.Token);
        Assert.NotEqual(single.Token, minted.Token);
        Assert.NotEqual(Token, minted.Token);
        Assert.Equal(fingerprint, Assert.Single(await store.GetReplicaGroupGrantsAsync(sender, "send-group", ct).ConfigureAwait(false)).TokenHash);

        await db.Clients.Where(row => row.Id == first.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SubscriptionId, "changed"), ct).ConfigureAwait(false);
        Assert.Equal(second.Id, Assert.Single(await store.GetReplicaGroupGrantsAsync(sender, "send-group", ct).ConfigureAwait(false)).AnchorClientId);
        await db.Clients.Where(row => row.Id == second.Id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        var moved = Assert.Single(await store.GetReplicaGroupGrantsAsync(sender, "send-group", ct).ConfigureAwait(false));
        Assert.Equal(third.Id, moved.AnchorClientId);
        Assert.Equal(fingerprint, moved.TokenHash);
        Assert.Equal(minted.Id, moved.Id);

        var retained = group with { GrantId = moved.Id };
        var refreshed = await store.SetReplicaSelectionsAsync(sender, "send-group", [outside.Id], [outside.Id],
            [retained], [moved.Id], ct).ConfigureAwait(false);
        Assert.NotNull(refreshed);
        Assert.Empty(refreshed.Groups);
        Assert.Empty(refreshed.Clients);

        await db.Clients.Where(row => row.Id == third.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SubscriptionId, "changed"), ct).ConfigureAwait(false);
        await db.Clients.Where(row => row.Id == third.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SubscriptionId, Token), ct).ConfigureAwait(false);
        Assert.Empty(await store.GetReplicaGroupGrantsAsync(sender, "send-group", ct).ConfigureAwait(false));
        Assert.Single(await store.GetReplicaGrantsAsync(sender, "send-group", ct).ConfigureAwait(false));
    }

    [Fact]
    public async Task ConfigGrantWorksWithoutSubscriptionAndLegacyExchangeCannotReplaceExpandedReplica()
    {
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        var ct = TestContext.Current.CancellationToken;
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var db = CreateContext(connection);
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var sender = await AddPeerAsync(store, """[{"role":"amnezia","profiles":true,"direction":"send"}]""", "send-config", ct).ConfigureAwait(false);
        var receiver = await AddPeerAsync(store, """
            [{"role":"amnezia","profiles":true,"direction":"receive"},{"role":"subscriptions","direction":"receive"}]
            """, "receive-mixed", ct).ConfigureAwait(false);
        var subscriptions = await AddPeerAsync(store, Receive, "receive-subscriptions", ct).ConfigureAwait(false);
        var config = new ConfigEntity { Name = "vpn" };
        db.Configs.Add(config);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var member = new ClientEntity { ConfigId = config.Id, Name = "config", PublicKey = "public-key" };
        db.Clients.Add(member);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        Assert.Null(await store.SetReplicaSelectionsAsync(sender, "send-config", [member.Id], [], [], [], ct).ConfigureAwait(false));
        await OwnershipAsync(store, sender, "send-config", "amnezia", ct).ConfigureAwait(false);
        var made = await store.SetReplicaSelectionsAsync(sender, "send-config", [member.Id], [], [], [], ct, "amnezia").ConfigureAwait(false);
        Assert.NotNull(made);
        var token = Assert.Single(made.Clients).Token;
        var hash = RefreshTokenStore.Fingerprint(token);
        Assert.Equal(hash, Assert.Single(await store.GetReplicaGrantsAsync(sender, "send-config", ct, "amnezia").ConfigureAwait(false)).TokenHash);
        Assert.Empty(await store.GetReplicaGrantsAsync(sender, "send-config", ct).ConfigureAwait(false));

        await OwnershipAsync(store, receiver, "receive-mixed", "subscriptions", ct).ConfigureAwait(false);
        await OwnershipAsync(store, receiver, "receive-mixed", "amnezia", ct).ConfigureAwait(false);
        var direct = new FederationReplica(hash, "encrypted-index", "amnezia", Extended: true);
        var groupHash = RefreshTokenStore.Fingerprint("group");
        var group = new FederationReplica(groupHash, "encrypted-group", Extended: true);
        Assert.False(await store.ReceiveReplicasAsync(subscriptions, "receive-subscriptions", 1, Now, [direct], ct, extended: true)
            .ConfigureAwait(false));
        Assert.True(await store.ReceiveReplicasAsync(receiver, "receive-mixed", 1, Now, [direct, group], ct, extended: true)
            .ConfigureAwait(false));
        Assert.Null(await store.FindReplicaAsync(hash, Now, ct, "subscriptions").ConfigureAwait(false));
        Assert.Equal(direct.Body, (await store.FindReplicaAsync(hash, Now, ct, "amnezia").ConfigureAwait(false))?.Body);
        Assert.True(await store.ReceiveReplicasAsync(receiver, "receive-mixed", 2, Now, [new FederationReplica(groupHash, "legacy")], ct)
            .ConfigureAwait(false));
        Assert.Equal(group.Body, (await store.FindReplicaAsync(groupHash, Now, ct).ConfigureAwait(false))?.Body);
        Assert.NotNull(await store.FindReplicaAsync(hash, Now, ct, "amnezia").ConfigureAwait(false));
        Assert.True(await store.ReceiveReplicasAsync(receiver, "receive-mixed", 3, Now, [], ct, extended: true).ConfigureAwait(false));
        Assert.Null(await store.FindReplicaAsync(hash, Now, ct).ConfigureAwait(false));
        Assert.Null(await store.FindReplicaAsync(groupHash, Now, ct).ConfigureAwait(false));
    }

    private static async Task OwnershipAsync(FederationStore store, Guid peer, string linkId, string role, CancellationToken ct)
    {
        var state = await store.FindExchangeAsync(peer, ct).ConfigureAwait(false);
        var policy = state!.Policy;
        var trusted = policy with { Roles = [.. policy.Roles.Select(item => item.Role == role ? item with { Own = true } : item)] };
        Assert.True(await store.SetPeerPolicyAsync(peer, linkId, trusted, ct).ConfigureAwait(false));
    }

    private static AppDbContext CreateContext(SqliteConnection connection) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);

    private static async Task<Guid> AddPeerAsync(FederationStore store, string roles, string linkId, CancellationToken ct)
    {
        var peer = Guid.NewGuid();
        Assert.True(await store.AddPeerAsync(peer, Address, roles, Now, ct, new FederationCredentials(linkId, [1]))
            .ConfigureAwait(false));
        return peer;
    }
}
