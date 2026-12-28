using AmneziaGeo.Server.Dal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Tests;

public sealed class FederationRecoveryStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 21, 0, 0, TimeSpan.Zero);

    private const string Link = "signed-link";
    private const string Address = "https://peer.example.net/";
    private const string SubscriptionReceive = """[{"role":"subscriptions","direction":"receive"}]""";

    [Fact]
    public async Task EarlierReplicaPolicyUpgradesWithRecoveryDisabled()
    {
        var connectionString = ConnectionString();
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var db = CreateContext(connectionString);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261206200000_FederationPublicReplicas", ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var peer = await FederationLegacyData.PeerAsync(db, SubscriptionReceive, Link, ct).ConfigureAwait(false);
        var previousPolicy = """
            [{"role":"subscriptions","sendCatalog":false,"receiveCatalog":true,"trusted":false,"receiveReplicas":true,"serveReplicas":true}]
            """;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE FederationPeers SET PolicyJson = {previousPolicy} WHERE Id = {peer}", ct).ConfigureAwait(false);
        await migrator.MigrateAsync(cancellationToken: ct).ConfigureAwait(false);

        Assert.False(db.Database.HasPendingModelChanges());
        var state = await store.FindExchangeAsync(peer, ct).ConfigureAwait(false);
        Assert.True(state!.Policy.Roles[0].ServeReplicas);
        Assert.False(state.Policy.Roles[0].AllowRecovery);

        var full = Replica("earlier subscription");
        Assert.False(await store.ReceiveReplicasAsync(peer, Link, 1, Now, [full], ct).ConfigureAwait(false));
        Assert.Null(await store.FindReplicaAsync(full.TokenHash, Now.AddDays(-1), ct).ConfigureAwait(false));
        Assert.Null(await store.FindRecoverySourceAsync(peer, full.TokenHash, Now.AddDays(-1), ct).ConfigureAwait(false));
    }

    [Fact]
    public async Task RecoveryIsLimitedToAnEnabledReceivingRoleAndFullCache()
    {
        var connectionString = ConnectionString();
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var db = CreateContext(connectionString);
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var receive = await AddPeerAsync(store, SubscriptionReceive, ct).ConfigureAwait(false);
        var another = await AddPeerAsync(store, SubscriptionReceive, ct).ConfigureAwait(false);
        var send = await AddPeerAsync(store, """[{"role":"subscriptions","direction":"send"}]""", ct).ConfigureAwait(false);

        var invalidSend = (await store.FindExchangeAsync(send, ct).ConfigureAwait(false))!.Policy;
        Assert.False(await store.SetPeerPolicyAsync(send, Link,
            invalidSend with { Roles = [invalidSend.Roles[0] with { AllowRecovery = true }] }, ct).ConfigureAwait(false));
        var receivePolicy = (await store.FindExchangeAsync(receive, ct).ConfigureAwait(false))!.Policy;
        Assert.False(await store.SetPeerPolicyAsync(receive, Link,
            receivePolicy with { Roles = [receivePolicy.Roles[0] with { ServeReplicas = false, AllowRecovery = true }] }, ct)
            .ConfigureAwait(false));
        await SetAccessAsync(store, receive, true, ct).ConfigureAwait(false);

        var full = Replica("full fixture");
        var brief = Replica("public fixture") with { Extended = true, PublicOnly = true };
        Assert.True(await store.ReceiveReplicasAsync(receive, Link, 1, Now, [full, brief], ct, extended: true, publicVersion: true)
            .ConfigureAwait(false));
        Assert.Equal(full.TokenHash,
            Assert.Single(await store.ListRecoverySourcesAsync(receive, Now.AddDays(-1), ct).ConfigureAwait(false)).TokenHash);
        Assert.Empty(await store.ListRecoverySourcesAsync(another, Now.AddDays(-1), ct).ConfigureAwait(false));
        Assert.Null(await store.FindRecoverySourceAsync(receive, brief.TokenHash, Now.AddDays(-1), ct).ConfigureAwait(false));
        Assert.Null(await store.FindRecoverySourceAsync(receive, full.TokenHash, Now.AddDays(-1), ct, "configs").ConfigureAwait(false));
        Assert.Empty(await store.ListRecoverySourcesAsync(receive, Now.AddSeconds(1), ct).ConfigureAwait(false));
    }

    [Fact]
    public async Task WrongDeviceAndWrongScopeDoNotConsumeTicketAndOnlyOneConcurrentRequestSucceeds()
    {
        var connectionString = ConnectionString();
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var db = CreateContext(connectionString);
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var peer = await AddPeerAsync(store, SubscriptionReceive, ct).ConfigureAwait(false);
        var another = await AddPeerAsync(store, SubscriptionReceive, ct).ConfigureAwait(false);
        await SetAccessAsync(store, peer, true, ct).ConfigureAwait(false);
        await SetAccessAsync(store, another, true, ct).ConfigureAwait(false);

        var full = Replica("full fixture");
        var cutoff = Now.AddDays(-1);
        Assert.True(await store.ReceiveReplicasAsync(peer, Link, 1, Now, [full], ct).ConfigureAwait(false));
        Assert.True(await store.ReceiveReplicasAsync(another, Link, 1, Now, [full], ct).ConfigureAwait(false));

        var source = (await store.FindRecoverySourceAsync(peer, full.TokenHash, cutoff, ct).ConfigureAwait(false))!;
        var foreign = (await store.FindRecoverySourceAsync(another, full.TokenHash, cutoff, ct).ConfigureAwait(false))!;
        var code = Fingerprint("known recovery code");
        var challenge = Fingerprint("right device");
        var wrong = Fingerprint("other device");
        var digest = Fingerprint("profile revision");
        Assert.True(await store.AddRecoveryTicketAsync(source, 25, digest, challenge, code, Now, cutoff, ct).ConfigureAwait(false));
        Assert.Null(await store.FindRecoveryTicketAsync(code, wrong, Now, ct).ConfigureAwait(false));

        var ticket = (await store.FindRecoveryTicketAsync(code, challenge, Now, ct).ConfigureAwait(false))!;
        Assert.Equal(25, ticket.MemberId);
        Assert.Equal("subscriptions", ticket.Role);
        Assert.Equal(digest, ticket.Digest);
        Assert.Equal(Now + FederationStore.RecoveryTicketLifetime, ticket.ExpiresAt);
        Assert.False(await store.ConsumeRecoveryTicketAsync(ticket, foreign, challenge, Now, cutoff, ct).ConfigureAwait(false));
        Assert.False(await store.ConsumeRecoveryTicketAsync(ticket, source, wrong, Now, cutoff, ct).ConfigureAwait(false));
        Assert.False(await store.ConsumeRecoveryTicketAsync(ticket with { MemberId = 26 }, source, challenge, Now, cutoff, ct)
            .ConfigureAwait(false));

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = ConsumeAsync();
        var second = ConsumeAsync();
        start.SetResult();

        var attempts = await Task.WhenAll(first, second).ConfigureAwait(false);
        Assert.Single(attempts, result => result);
        Assert.Null(await store.FindRecoveryTicketAsync(code, challenge, Now, ct).ConfigureAwait(false));

        async Task<bool> ConsumeAsync()
        {
            await start.Task.ConfigureAwait(false);
            await using var otherDb = CreateContext(connectionString);
            var otherStore = new FederationStore(otherDb);
            return await otherStore.ConsumeRecoveryTicketAsync(ticket, source, challenge, Now, cutoff, ct).ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task StaleSnapshotsRevocationAndExpiryCancelRecovery()
    {
        var connectionString = ConnectionString();
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var db = CreateContext(connectionString);
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var peer = await AddPeerAsync(store, SubscriptionReceive, ct).ConfigureAwait(false);
        await SetAccessAsync(store, peer, true, ct).ConfigureAwait(false);

        var cutoff = Now.AddDays(-1);
        var full = Replica("full fixture");
        Assert.True(await store.ReceiveReplicasAsync(peer, Link, 1, Now, [full], ct).ConfigureAwait(false));
        var source = (await store.FindRecoverySourceAsync(peer, full.TokenHash, cutoff, ct).ConfigureAwait(false))!;
        var challenge = Fingerprint("device fixture");
        var digest = Fingerprint("profile fixture");
        var code = Fingerprint("restore fixture");

        Assert.True(await store.AddRecoveryTicketAsync(source, null, digest, challenge, code, Now, cutoff, ct).ConfigureAwait(false));
        var ticket = (await store.FindRecoveryTicketAsync(code, challenge, Now, ct).ConfigureAwait(false))!;
        Assert.Null(await store.FindRecoveryTicketAsync(code, challenge, ticket.ExpiresAt, ct).ConfigureAwait(false));
        Assert.False(await store.ConsumeRecoveryTicketAsync(ticket, source, challenge, ticket.ExpiresAt, cutoff, ct).ConfigureAwait(false));

        var refreshedAt = Now.AddSeconds(1);
        Assert.True(await store.ReceiveReplicasAsync(peer, Link, 2, refreshedAt, [full], ct).ConfigureAwait(false));
        Assert.False(await store.ConsumeRecoveryTicketAsync(ticket, source, challenge, refreshedAt, cutoff, ct).ConfigureAwait(false));
        Assert.False(await store.AddRecoveryTicketAsync(source, null, digest, challenge, Fingerprint("stale issue"), refreshedAt, cutoff, ct)
            .ConfigureAwait(false));

        await SetAccessAsync(store, peer, false, ct).ConfigureAwait(false);
        await SetAccessAsync(store, peer, true, ct).ConfigureAwait(false);
        Assert.Null(await store.FindRecoveryTicketAsync(code, challenge, refreshedAt, ct).ConfigureAwait(false));
        var current = (await store.FindRecoverySourceAsync(peer, full.TokenHash, cutoff, ct).ConfigureAwait(false))!;
        Assert.True(await store.AddRecoveryTicketAsync(current, null, digest, challenge, code, refreshedAt, cutoff, ct).ConfigureAwait(false));

        var issued = (await store.FindRecoveryTicketAsync(code, challenge, refreshedAt, ct).ConfigureAwait(false))!;
        Assert.True(await store.ReceiveReplicasAsync(peer, Link, 3, refreshedAt.AddSeconds(1), [], ct).ConfigureAwait(false));
        Assert.False(await store.ConsumeRecoveryTicketAsync(issued, current, challenge, refreshedAt.AddSeconds(1), cutoff, ct)
            .ConfigureAwait(false));
    }

    private static async Task<Guid> AddPeerAsync(FederationStore store, string roles, CancellationToken ct)
    {
        var peer = Guid.NewGuid();
        Assert.True(await store.AddPeerAsync(peer, Address, roles, Now, ct, new FederationCredentials(Link, [1]))
            .ConfigureAwait(false));
        return peer;
    }

    private static async Task SetAccessAsync(FederationStore store, Guid peer, bool allowed, CancellationToken ct)
    {
        var policy = (await store.FindExchangeAsync(peer, ct).ConfigureAwait(false))!.Policy;
        Assert.True(await store.SetPeerPolicyAsync(peer, Link,
            policy with { Roles = [policy.Roles[0] with { Own = true, AllowRecovery = allowed }] }, ct).ConfigureAwait(false));
    }

    private static FederationReplica Replica(string fixture) => new(Fingerprint(fixture), fixture);

    private static byte[] Fingerprint(string value) => RefreshTokenStore.Fingerprint(value);

    private static string ConnectionString() => $"Data Source=recovery-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Foreign Keys=True";

    private static AppDbContext CreateContext(string connectionString) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options);
}
