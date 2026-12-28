using AmneziaGeo.Server.Dal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Tests;

public sealed class FederationStoreTests : IDisposable
{
    private const string Address = "https://peer.example.net/";

    private const string Role = """{"updates":"outgoing"}""";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("amneziageo-pairing-");

    private readonly DateTimeOffset _now = new(2026, 12, 4, 17, 0, 0, TimeSpan.FromHours(3));

    public void Dispose()
    {
        Pools.ClearUnder(_folder.FullName);
        _folder.Delete(recursive: true);
    }

    [Fact]
    public async Task StoreKeepsOneServerIdentityAcrossContextsAfterUpgrade()
    {
        var db = OpenDatabase();
        await using (db.ConfigureAwait(false))
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261204172000_LocalComponents").ConfigureAwait(false);
            db.Seeds.Add(new SeedEntity { Name = "old-state", Version = 1, UpdatedUtc = _now });
            await db.SaveChangesAsync().ConfigureAwait(false);

            await migrator.MigrateAsync().ConfigureAwait(false);
            var identity = await new FederationStore(db).GetIdentityAsync(CancellationToken.None).ConfigureAwait(false);

            Assert.NotEqual(Guid.Empty, identity);
            Assert.True(await db.Seeds.AnyAsync(seed => seed.Name == "old-state").ConfigureAwait(false));

            var next = OpenDatabase();
            await using (next.ConfigureAwait(false))
            {
                Assert.Equal(identity, await new FederationStore(next).GetIdentityAsync(CancellationToken.None).ConfigureAwait(false));
            }

            await migrator.MigrateAsync("20261204172000_LocalComponents").ConfigureAwait(false);
            Assert.True(await db.Seeds.AnyAsync(seed => seed.Name == "old-state").ConfigureAwait(false));
        }
    }

    [Fact]
    public async Task InviteAllowsIdenticalRetryUntilExpiryOrRevocation()
    {
        var db = OpenDatabase();
        await using (db.ConfigureAwait(false))
        {
            await db.Database.MigrateAsync().ConfigureAwait(false);
            var store = new FederationStore(db);
            var peer = Guid.NewGuid();
            var expires = _now.AddMinutes(2);
            var token = await store.CreateInvitationAsync(Role, expires, CancellationToken.None).ConfigureAwait(false);

            Assert.Equal(43, token.Length);
            var hash = await db.Database.SqlQueryRaw<string>("SELECT hex(TokenHash) AS Value FROM FederationInvitations")
                .SingleAsync().ConfigureAwait(false);
            Assert.Equal(Convert.ToHexString(RefreshTokenStore.Fingerprint(token)), hash);
            Assert.Equal(new FederationInvitation(Role, expires.ToUniversalTime()),
                await store.GetInvitationAsync(token, _now, CancellationToken.None).ConfigureAwait(false));

            Assert.Equal(FederationAcceptResult.Accepted, await AcceptAsync(store, token, peer).ConfigureAwait(false));
            Assert.Equal(FederationAcceptResult.Accepted, await AcceptAsync(store, token, peer).ConfigureAwait(false));
            Assert.Equal(FederationAcceptResult.InvalidInvitation, await AcceptAsync(store, token, Guid.NewGuid()).ConfigureAwait(false));
            Assert.Equal(FederationAcceptResult.InvalidInvitation,
                await store.AcceptInvitationAsync(token, peer, "https://other.example.net/", Role, _now, CancellationToken.None).ConfigureAwait(false));
            Assert.Equal(FederationAcceptResult.InvalidInvitation,
                await store.AcceptInvitationAsync(token, peer, Address, "{}", _now, CancellationToken.None).ConfigureAwait(false));
            Assert.Equal(FederationAcceptResult.InvalidInvitation,
                await store.AcceptInvitationAsync(token, peer, Address, Role, expires, CancellationToken.None).ConfigureAwait(false));

            var view = Assert.Single(await store.ListPeersAsync(CancellationToken.None).ConfigureAwait(false));
            Assert.Equal(new FederationPeer(peer, Address, Role, _now.ToUniversalTime()), view);
            Assert.True(await store.RevokePeerAsync(peer, CancellationToken.None).ConfigureAwait(false));
            Assert.Null(await store.FindPeerAsync(peer, CancellationToken.None).ConfigureAwait(false));

            Assert.True(await store.AddPeerAsync(peer, Address, Role, _now, CancellationToken.None).ConfigureAwait(false));
            Assert.Null(await store.GetInvitationAsync(token, _now, CancellationToken.None).ConfigureAwait(false));
            Assert.Equal(FederationAcceptResult.InvalidInvitation, await AcceptAsync(store, token, peer).ConfigureAwait(false));
        }
    }

    [Fact]
    public async Task ConcurrentRedemptionCreatesOnePeer()
    {
        var db = OpenDatabase();
        await using (db.ConfigureAwait(false))
        {
            await db.Database.MigrateAsync().ConfigureAwait(false);
            var store = new FederationStore(db);
            var token = await store.CreateInvitationAsync(Role, _now.AddMinutes(2), CancellationToken.None).ConfigureAwait(false);
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempts = new[] { first, second }.Select(peer => Task.Run(async () =>
            {
                var other = OpenDatabase();
                await using (other.ConfigureAwait(false))
                {
                    await start.Task.ConfigureAwait(false);
                    return await AcceptAsync(new FederationStore(other), token, peer).ConfigureAwait(false);
                }
            })).ToArray();
            start.SetResult();

            Assert.Equal(
                new[] { FederationAcceptResult.Accepted, FederationAcceptResult.InvalidInvitation },
                (await Task.WhenAll(attempts).ConfigureAwait(false)).Order());
            Assert.Single(await store.ListPeersAsync(CancellationToken.None).ConfigureAwait(false));
        }
    }

    [Fact]
    public async Task ConflictingPeerDoesNotConsumeNewInvite()
    {
        var db = OpenDatabase();
        await using (db.ConfigureAwait(false))
        {
            await db.Database.MigrateAsync().ConfigureAwait(false);
            var store = new FederationStore(db);
            var peer = Guid.NewGuid();
            var token = await store.CreateInvitationAsync(Role, _now.AddMinutes(2), CancellationToken.None).ConfigureAwait(false);

            Assert.True(await store.AddPeerAsync(peer, "https://other.example.net/", Role, _now, CancellationToken.None).ConfigureAwait(false));
            Assert.Equal(FederationAcceptResult.PeerExists, await AcceptAsync(store, token, peer).ConfigureAwait(false));
            Assert.True(await store.RevokePeerAsync(peer, CancellationToken.None).ConfigureAwait(false));
            Assert.Equal(FederationAcceptResult.Accepted, await AcceptAsync(store, token, peer).ConfigureAwait(false));
        }
    }

    [Fact]
    public async Task FreshInviteRecoversAnExistingPairAfterTheFirstInviteExpires()
    {
        var db = OpenDatabase();
        await using (db.ConfigureAwait(false))
        {
            await db.Database.MigrateAsync().ConfigureAwait(false);
            var store = new FederationStore(db);
            var peer = Guid.NewGuid();
            var expires = _now.AddMinutes(2);
            var first = await store.CreateInvitationAsync(Role, expires, CancellationToken.None).ConfigureAwait(false);
            Assert.Equal(FederationAcceptResult.Accepted, await AcceptAsync(store, first, peer).ConfigureAwait(false));

            Assert.Equal(FederationAcceptResult.InvalidInvitation,
                await store.AcceptInvitationAsync(first, peer, Address, Role, expires, CancellationToken.None).ConfigureAwait(false));
            var fresh = await store.CreateInvitationAsync(Role, expires.AddMinutes(2), CancellationToken.None).ConfigureAwait(false);
            Assert.Equal(FederationAcceptResult.Accepted,
                await store.AcceptInvitationAsync(fresh, peer, Address, Role, expires, CancellationToken.None).ConfigureAwait(false));
            Assert.Equal(FederationAcceptResult.InvalidInvitation,
                await store.AcceptInvitationAsync(fresh, Guid.NewGuid(), Address, Role, expires, CancellationToken.None).ConfigureAwait(false));
            var view = Assert.Single(await store.ListPeersAsync(CancellationToken.None).ConfigureAwait(false));
            Assert.Equal(_now.ToUniversalTime(), view.PairedUtc);

            Assert.True(await store.RevokePeerAsync(peer, CancellationToken.None).ConfigureAwait(false));
            Assert.Equal(FederationAcceptResult.InvalidInvitation,
                await store.AcceptInvitationAsync(fresh, peer, Address, Role, expires, CancellationToken.None).ConfigureAwait(false));
            Assert.Empty(await store.ListPeersAsync(CancellationToken.None).ConfigureAwait(false));
        }
    }

    private AppDbContext OpenDatabase()
    {
        var file = Path.Combine(_folder.FullName, "server.db");
        return new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={file}").Options);
    }

    private Task<FederationAcceptResult> AcceptAsync(FederationStore store, string token, Guid peer) =>
        store.AcceptInvitationAsync(token, peer, Address, Role, _now, CancellationToken.None);
}
