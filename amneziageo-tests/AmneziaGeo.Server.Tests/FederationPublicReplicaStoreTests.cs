using AmneziaGeo.Server.Dal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Tests;

public sealed class FederationPublicReplicaStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 20, 0, 0, TimeSpan.Zero);

    private const string Link = "signed-link";
    private const string Address = "https://peer.example.net/";
    private const string PreviousMigration = "20261206180000_FederationPeerPolicies";
    private const string SubscriptionsBoth = """[{"role":"subscriptions","direction":"both"}]""";

    [Fact]
    public async Task PublicGrantsRequireSendingRoleAndKeepTheirOwnTokensAfterTrustChanges()
    {
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        var ct = TestContext.Current.CancellationToken;
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var db = CreateContext(connection);
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var sender = await AddPeerAsync(store, SubscriptionsBoth, ct).ConfigureAwait(false);
        var receiver = await AddPeerAsync(store, """[{"role":"subscriptions","direction":"receive"}]""", ct).ConfigureAwait(false);
        var updater = await AddPeerAsync(store, """[{"role":"updates","direction":"send"}]""", ct).ConfigureAwait(false);
        var clients = await AddClientsAsync(db, 3, ct).ConfigureAwait(false);
        var id = clients[0].Id;

        Assert.Null(await store.SetReplicaGrantsAsync(receiver, Link, [id], [], ct, publicOnly: true).ConfigureAwait(false));
        Assert.Null(await store.SetReplicaGrantsAsync(updater, Link, [id], [], ct, publicOnly: true).ConfigureAwait(false));
        Assert.Null(await store.SetReplicaGrantsAsync(sender, "wrong-link", [id], [], ct, publicOnly: true).ConfigureAwait(false));
        Assert.Null(await store.SetReplicaGrantsAsync(sender, Link, [id], [], ct).ConfigureAwait(false));

        var publicToken = Assert.Single((await store.SetReplicaGrantsAsync(sender, Link, [id], [], ct, publicOnly: true)
            .ConfigureAwait(false))!).Token;
        Assert.Empty(await store.GetReplicaGrantsAsync(sender, Link, ct).ConfigureAwait(false));
        var publicGrant = Assert.Single(await store.GetReplicaGrantsAsync(sender, Link, ct, publicOnly: true).ConfigureAwait(false));
        Assert.True(publicGrant.PublicOnly);
        Assert.Equal(RefreshTokenStore.Fingerprint(publicToken), publicGrant.TokenHash);
        Assert.Null(await store.SetReplicaGrantsAsync(sender, Link, [id], [], ct, publicOnly: true).ConfigureAwait(false));

        await SetOwnershipAsync(store, sender, true, ct).ConfigureAwait(false);
        var fullToken = Assert.Single((await store.SetReplicaGrantsAsync(sender, Link, [id], [], ct).ConfigureAwait(false))!).Token;
        Assert.NotEqual(publicToken, fullToken);
        var fullGrant = Assert.Single(await store.GetReplicaGrantsAsync(sender, Link, ct).ConfigureAwait(false));
        Assert.False(fullGrant.PublicOnly);
        await SetOwnershipAsync(store, sender, false, ct).ConfigureAwait(false);
        Assert.Empty(await store.GetReplicaGrantsAsync(sender, Link, ct).ConfigureAwait(false));
        Assert.Equal(publicGrant.TokenHash,
            Assert.Single(await store.GetReplicaGrantsAsync(sender, Link, ct, publicOnly: true).ConfigureAwait(false)).TokenHash);

        await db.Clients.Where(row => row.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SubscriptionId, "rotated"), ct).ConfigureAwait(false);
        Assert.Empty(await store.GetReplicaGrantsAsync(sender, Link, ct, publicOnly: true).ConfigureAwait(false));
    }

    [Fact]
    public async Task PublicAndFullSelectionsShareThePerRoleLimit()
    {
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        var ct = TestContext.Current.CancellationToken;
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var db = CreateContext(connection);
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var sender = await AddPeerAsync(store, SubscriptionsBoth, ct).ConfigureAwait(false);
        var clients = await AddClientsAsync(db, FederationStore.MaxReplicaGrants, ct).ConfigureAwait(false);
        await SetOwnershipAsync(store, sender, true, ct).ConfigureAwait(false);

        var full = clients.Take(8).Select(client => client.Id).ToArray();
        var publicIds = clients.Skip(8).Select(client => client.Id).ToArray();
        var group = Group(clients[0], clients);
        Assert.NotNull(await store.SetReplicaSelectionsAsync(sender, Link, full, [], [], [], ct).ConfigureAwait(false));
        Assert.Null(await store.SetReplicaSelectionsAsync(sender, Link, publicIds, [], [group], [], ct, publicOnly: true)
            .ConfigureAwait(false));
        var saved = await store.SetReplicaSelectionsAsync(sender, Link, publicIds[..7], [], [group], [], ct, publicOnly: true)
            .ConfigureAwait(false);

        Assert.Single(saved!.Groups);
        Assert.Equal(7, saved.Clients.Length);
        Assert.Null(await store.SetReplicaGrantsAsync(sender, Link, publicIds, publicIds[..7], ct, publicOnly: true)
            .ConfigureAwait(false));
        Assert.Single(await store.GetReplicaGroupGrantsAsync(sender, Link, ct, publicOnly: true).ConfigureAwait(false));
        Assert.Empty(await store.GetReplicaGroupGrantsAsync(sender, Link, ct).ConfigureAwait(false));
        Assert.Equal(8, (await store.GetReplicaGrantsAsync(sender, Link, ct).ConfigureAwait(false)).Length);
    }

    [Fact]
    public async Task CacheSeparatesViewsAndOlderSnapshotsCannotOverwritePublicCopies()
    {
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        var ct = TestContext.Current.CancellationToken;
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var db = CreateContext(connection);
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var peer = await AddPeerAsync(store, SubscriptionsBoth, ct).ConfigureAwait(false);
        var wrongDirection = await AddPeerAsync(store, """[{"role":"subscriptions","direction":"send"}]""", ct).ConfigureAwait(false);
        var publicHash = RefreshTokenStore.Fingerprint("public");
        var privateHash = RefreshTokenStore.Fingerprint("full");
        var publicReplica = new FederationReplica(publicHash, "public-body", Extended: true, PublicOnly: true);
        var fullReplica = new FederationReplica(privateHash, "full-body", Extended: true);

        Assert.False(await store.ReceiveReplicasAsync(wrongDirection, Link, 1, Now, [publicReplica], ct, publicVersion: true)
            .ConfigureAwait(false));
        Assert.False(await store.ReceiveReplicasAsync(peer, Link, 1, Now, [publicReplica with { Role = "configs" }], ct, publicVersion: true)
            .ConfigureAwait(false));
        Assert.False(await store.ReceiveReplicasAsync(peer, Link, 1, Now, [publicReplica], ct, extended: true).ConfigureAwait(false));
        await SetOwnershipAsync(store, peer, true, ct).ConfigureAwait(false);
        Assert.True(await store.ReceiveReplicasAsync(peer, Link, 1, Now, [publicReplica, fullReplica], ct, publicVersion: true)
            .ConfigureAwait(false));
        Assert.Equal(publicReplica, await store.FindReplicaAsync(publicHash, Now, ct, publicOnly: true).ConfigureAwait(false));
        Assert.Null(await store.FindReplicaAsync(publicHash, Now, ct).ConfigureAwait(false));
        Assert.Null(await store.FindReplicaAsync(privateHash, Now, ct, publicOnly: true).ConfigureAwait(false));
        Assert.Null(await store.FindReplicaAsync(publicHash, Now, ct, "configs", publicOnly: true).ConfigureAwait(false));

        var duplicate = fullReplica with { TokenHash = publicHash };
        Assert.True(await store.ReceiveReplicasAsync(peer, Link, 2, Now, [duplicate], ct, extended: true).ConfigureAwait(false));
        Assert.Null(await store.FindReplicaAsync(publicHash, Now, ct).ConfigureAwait(false));
        Assert.NotNull(await store.FindReplicaAsync(publicHash, Now, ct, publicOnly: true).ConfigureAwait(false));
        Assert.Null(await store.FindReplicaAsync(privateHash, Now, ct).ConfigureAwait(false));
        Assert.True(await store.ReceiveReplicasAsync(peer, Link, 3, Now, [], ct).ConfigureAwait(false));
        Assert.NotNull(await store.FindReplicaAsync(publicHash, Now, ct, publicOnly: true).ConfigureAwait(false));

        Assert.True(await store.ReceiveReplicasAsync(peer, Link, 4, Now, [publicReplica], ct, publicVersion: true)
            .ConfigureAwait(false));
        var state = (await store.FindExchangeAsync(peer, ct).ConfigureAwait(false))!.Policy;
        Assert.True(await store.SetPeerPolicyAsync(peer, Link,
            state with { Roles = [state.Roles[0] with { ReceiveReplicas = false, ServeReplicas = false }] }, ct).ConfigureAwait(false));
        Assert.True(await store.ReceiveReplicasAsync(peer, Link, 5, Now, [publicReplica], ct, publicVersion: true)
            .ConfigureAwait(false));
        Assert.Equal(publicReplica, await store.FindReplicaAsync(publicHash, Now, ct, publicOnly: true).ConfigureAwait(false));
        Assert.True(await store.SetEnabledAsync(peer, Now, false, ct).ConfigureAwait(false));
        Assert.Null(await store.FindReplicaAsync(publicHash, Now, ct, publicOnly: true).ConfigureAwait(false));
        Assert.Equal(0, await db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM FederationPublicReplicas")
            .SingleAsync(ct).ConfigureAwait(false));
    }

    [Fact]
    public async Task UpgradeAndRollbackRetireLegacyGrantsAndReanchorPublicGroups()
    {
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        var ct = TestContext.Current.CancellationToken;
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var db = CreateContext(connection);
        var migrations = db.GetService<IMigrator>();
        await migrations.MigrateAsync(PreviousMigration, ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var sender = await FederationLegacyData.PeerAsync(db, SubscriptionsBoth, Link, ct).ConfigureAwait(false);
        const string previousPolicy = """[{"role":"subscriptions","sendCatalog":true,"receiveCatalog":true,"trusted":true,"receiveReplicas":true,"serveReplicas":true}]""";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE FederationPeers SET PolicyJson = {previousPolicy} WHERE Id = {sender}", ct).ConfigureAwait(false);
        var clients = await AddClientsAsync(db, 3, ct).ConfigureAwait(false);
        var id = clients[2].Id;

        await migrations.MigrateAsync(cancellationToken: ct).ConfigureAwait(false);
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Null(await store.SetReplicaGrantsAsync(sender, Link, [id], [], ct).ConfigureAwait(false));
        var group = Group(clients[0], clients);
        Assert.Single((await store.SetReplicaSelectionsAsync(sender, Link, [id], [], [group], [], ct, publicOnly: true)
            .ConfigureAwait(false))!.Groups);
        var original = Assert.Single(await store.GetReplicaGroupGrantsAsync(sender, Link, ct, publicOnly: true).ConfigureAwait(false));
        await db.Clients.Where(row => row.Id == clients[0].Id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        var retained = Assert.Single(await store.GetReplicaGroupGrantsAsync(sender, Link, ct, publicOnly: true).ConfigureAwait(false));
        Assert.True(retained.PublicOnly);
        Assert.Equal(clients[1].Id, retained.AnchorClientId);
        Assert.Equal(original.TokenHash, retained.TokenHash);
        Assert.Empty(await store.GetReplicaGroupGrantsAsync(sender, Link, ct).ConfigureAwait(false));

        await migrations.MigrateAsync(PreviousMigration, ct).ConfigureAwait(false);
        Assert.Equal(0, await db.Database.SqlQueryRaw<long>(
            "SELECT COUNT(*) AS Value FROM FederationReplicaGrants").SingleAsync(ct).ConfigureAwait(false));
        Assert.Equal(0, await db.Database.SqlQueryRaw<long>(
            "SELECT COUNT(*) AS Value FROM FederationReplicaSelections").SingleAsync(ct).ConfigureAwait(false));
    }

    [Fact]
    public async Task TransportProofMigrationPreservesTheOriginalReplicaThroughUpgradeAndRollback()
    {
        const string previous = "20261218110000_ReleaseSynchronization";
        var ct = TestContext.Current.CancellationToken;
        using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var db = CreateContext(connection);
        var migrations = db.GetService<IMigrator>();
        await migrations.MigrateAsync(previous, ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var peer = await AddPeerAsync(store, SubscriptionsBoth, ct).ConfigureAwait(false);
        var token = RefreshTokenStore.Fingerprint("profile-grant");
        var received = Now.UtcDateTime;
        const string original = "protected-profile-v1";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO FederationPublicReplicas(PeerId, TokenHash, LinkId, Body, Role, ReceivedUtc)
            VALUES ({peer}, {token}, {Link}, {original}, 'subscriptions', {received})
            """, ct).ConfigureAwait(false);
        await migrations.MigrateAsync(cancellationToken: ct).ConfigureAwait(false);
        var migrated = await store.FindReplicaAsync(token, Now, ct, publicOnly: true).ConfigureAwait(false);
        Assert.NotNull(migrated);
        Assert.Null(migrated.TransportProofs);
        Assert.Equal(original, migrated.Body);
        var next = migrated with { Body = "next-profile-v1", TransportProofs = "protected-profile-v2" };
        var accepted = await store.ReceiveReplicasAsync(peer, Link, 1, Now, [next], ct, publicVersion: true)
            .ConfigureAwait(false);
        Assert.True(accepted);
        var replica = await store.FindReplicaAsync(token, Now, ct, publicOnly: true).ConfigureAwait(false);
        Assert.Equal(next, replica);
        await migrations.MigrateAsync(previous, ct).ConfigureAwait(false);
        var retained = await db.Database.SqlQueryRaw<string>("SELECT Body AS Value FROM FederationPublicReplicas")
            .SingleAsync(ct).ConfigureAwait(false);
        Assert.Equal(next.Body, retained);
        await migrations.MigrateAsync(cancellationToken: ct).ConfigureAwait(false);
        var upgrade = await store.FindReplicaAsync(token, Now, ct, publicOnly: true).ConfigureAwait(false);
        Assert.NotNull(upgrade);
        Assert.Equal(next.Body, upgrade.Body);
        Assert.Null(upgrade.TransportProofs);
    }

    private static AppDbContext CreateContext(SqliteConnection connection) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);

    private static async Task<Guid> AddPeerAsync(FederationStore store, string roles, CancellationToken ct)
    {
        var peer = Guid.NewGuid();
        Assert.True(await store.AddPeerAsync(peer, Address, roles, Now, ct, new FederationCredentials(Link, [1]))
            .ConfigureAwait(false));
        return peer;
    }

    private static async Task SetOwnershipAsync(FederationStore store, Guid peer, bool trusted, CancellationToken ct)
    {
        var state = (await store.FindExchangeAsync(peer, ct).ConfigureAwait(false))!.Policy;
        Assert.True(await store.SetPeerPolicyAsync(peer, Link, state with { Roles = [state.Roles[0] with { Own = trusted }] }, ct)
            .ConfigureAwait(false));
    }

    private static async Task<ClientEntity[]> AddClientsAsync(AppDbContext db, int count, CancellationToken ct)
    {
        var config = new ConfigEntity { Name = "vpn" };
        db.Configs.Add(config);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var clients = Enumerable.Range(1, count).Select(number => new ClientEntity
        {
            ConfigId = config.Id,
            Name = "profile-" + number,
            PublicKey = "public-key-" + number,
            SubscriptionId = "source-subscription",
        }).ToArray();
        db.Clients.AddRange(clients);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return clients;
    }

    private static FederationReplicaGroupSelection Group(ClientEntity anchor, ClientEntity[] clients) =>
        new(anchor.Id, null, FederationStore.ReplicaGroupVersion(anchor.SubscriptionId, clients.Select(client => client.Id)));
}
