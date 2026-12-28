using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Subscriptions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

#pragma warning disable xUnit1030

public sealed class FederationSubscriptionDeliveryTests
{
    private const string Link = "subscriptions-link";
    private const string Token = "abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG";
    private static readonly string Hash = Base64Url.EncodeToString(RefreshTokenStore.Fingerprint(Token));

    [Theory]
    [InlineData(true, false, 3)]
    [InlineData(true, true, 3)]
    [InlineData(false, false, 3)]
    [InlineData(false, true, 3)]
    [InlineData(true, false, 4)]
    [InlineData(true, true, 4)]
    [InlineData(false, false, 4)]
    [InlineData(false, true, 4)]
    public async Task OnlyOwnersReceiveNativeFeedsAndMembersStayBoundAcrossSnapshots(
        bool publicOnly,
        bool group,
        int version)
    {
        var ct = TestContext.Current.CancellationToken;
        var endpoint = ConfigDefaults.Fresh("awg0") with { Id = 7, Host = "vpn.example", Address = ["10.0.0.1/24"] };
        var first = Sheet(81, "10.0.0.8/32");
        var second = Sheet(22, "10.0.0.9/32");
        var original = new SubscriptionPublication
        {
            Id = "Family_f1", Version = 1, Configs = group ? [first, second] : [first],
        };
        var view = StandaloneFederationSource.Document(Hash, original, publicOnly)!;
        var now = DateTimeOffset.UtcNow;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var issuer = new FederationSigningIdentity(Guid.NewGuid(), key.ExportPkcs8PrivateKey());
        var database = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=false;Foreign Keys=True";
        using var connection = new SqliteConnection(database);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        var store = new FederationStore(db);
        var receiver = await store.GetIdentityAsync(ct).ConfigureAwait(false);
        Assert.True(await store.AddPeerAsync(issuer.ServerId, "https://issuer.example/",
            """[{"role":"subscriptions","direction":"receive"}]""", now, ct,
            new FederationCredentials(Link, key.ExportSubjectPublicKeyInfo())).ConfigureAwait(false));
        var protection = new FederationReplicaProtection(new EphemeralDataProtectionProvider(),
            NullLogger<FederationReplicaProtection>.Instance);
        var local = new Receiver();
        var changes = new LinkedProfileChanges();
        using var services = new ServiceCollection().AddLogging().AddSingleton<IFederationAvailability>(local)
            .AddDbContext<AppDbContext>(options => options.UseSqlite(database)).AddScoped<FederationStore>()
            .AddSingleton(protection).AddSingleton(TimeProvider.System).BuildServiceProvider();
        var sync = new FederationReplicaSync(store, null!, new FederationSignatures(NullLogger<FederationSignatures>.Instance),
            local, protection, TimeProvider.System, NullLogger<FederationReplicaSync>.Instance, local, changes);
        var settings = new SubscriptionSettings { IsEnabled = true };

        var full = StandaloneFederationSource.Document(Hash, original, publicOnly: false)!;
        Assert.Equal(403, await ApplyAsync(1, [full]).ConfigureAwait(false));
        if (!publicOnly)
        {
            await OwnershipAsync(true).ConfigureAwait(false);
        }
        else
        {
            var profile = view.PublicProfiles![0];
            var malformed = profile with { Proof = FederationSignatures.SignDocument(issuer, new { original = first.Link }) };
            Assert.Equal(403, await ApplyAsync(1, [view with { PublicProfiles = [malformed] }]).ConfigureAwait(false));
        }

        Assert.Equal(200, await ApplyAsync(1, [view]).ConfigureAwait(false));
        await store.RecordExchangeAttemptAsync(issuer.ServerId, Link, now, "unavailable", ct).ConfigureAwait(false);
        var answer = await ReadAsync(publicOnly).ConfigureAwait(false);
        Assert.Equal(200, answer.Status);
        Assert.NotEmpty(answer.Revision);
        Assert.Equal(404, (await ReadAsync(!publicOnly).ConfigureAwait(false)).Status);
        Assert.Equal(404, (await ReadAsync(publicOnly, 999).ConfigureAwait(false)).Status);
        var one = await ReadAsync(publicOnly, first.MemberId).ConfigureAwait(false);
        Assert.Equal(200, one.Status);
        if (publicOnly)
        {
            Assert.Equal(group ? new long[] { 81, 22 } : [81], Ids(answer.Body));
            Assert.Equal([81L], Ids(one.Body));
            Assert.DoesNotContain("private", answer.Body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("vpn://", answer.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(original.Id, answer.Body, StringComparison.Ordinal);
            Assert.Equal(404, (await ReadAsync(false, first.MemberId).ConfigureAwait(false)).Status);
            Assert.Equal(0, await db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM FederationReplicas")
                .SingleAsync(ct).ConfigureAwait(false));
        }
        else
        {
            Assert.Equal(first.Link, one.Body);
            Assert.Equal(string.Join('\n', original.Configs.Select(item => item.Link)),
                Encoding.UTF8.GetString(Convert.FromBase64String(answer.Body)));
        }

        var head = new DefaultHttpContext { RequestServices = services, RequestAborted = ct };
        head.Request.Scheme = "https";
        head.Request.Method = HttpMethods.Head;
        head.Request.Headers.IfNoneMatch = answer.Revision;
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var pending = FederationReplicaDelivery.WatchSubscriptionAsync(head, Token, scopes, changes, () => settings);
        if (!publicOnly)
        {
            Assert.False(pending.IsCompleted);
        }

        var next = original with { Version = 2, Configs = group ? [second, first] : [second] };
        Assert.Equal(200, await ApplyAsync(2, [StandaloneFederationSource.Document(Hash, next, publicOnly)!]).ConfigureAwait(false));
        var timeout = TimeSpan.FromSeconds(5);
        await pending.WaitAsync(timeout, ct).ConfigureAwait(false);
        var expectedStatus = publicOnly ? 404 : 200;
        Assert.Equal(expectedStatus, head.Response.StatusCode);
        Assert.Equal(409, await ApplyAsync(1, [view]).ConfigureAwait(false));
        var updated = await ReadAsync(publicOnly).ConfigureAwait(false);
        var expectedRevision = publicOnly ? string.Empty : updated.Revision;
        Assert.Equal(expectedRevision, head.Response.Headers.ETag.ToString());
        Assert.NotEqual(answer.Revision, updated.Revision);
        Assert.Equal(group ? 200 : 404, (await ReadAsync(publicOnly, first.MemberId).ConfigureAwait(false)).Status);
        await store.RecordExchangeAttemptAsync(issuer.ServerId, Link, now, "unauthorized", ct).ConfigureAwait(false);
        Assert.Equal(404, (await ReadAsync(publicOnly).ConfigureAwait(false)).Status);
        Assert.Equal(404, (await ReadAsync(publicOnly, second.MemberId).ConfigureAwait(false)).Status);
        Assert.True(await store.ReceiveExchangeAsync(issuer.ServerId, Link, 1, "[]", now, ct).ConfigureAwait(false));
        if (publicOnly)
        {
            Assert.Equal(group ? new long[] { 22, 81 } : [22], Ids(updated.Body));
        }
        else
        {
            Assert.Equal(second.Link, (await ReadAsync(false, second.MemberId).ConfigureAwait(false)).Body);
            await OwnershipAsync(false).ConfigureAwait(false);
            Assert.Equal(404, (await ReadAsync(false).ConfigureAwait(false)).Status);
        }

        Assert.Equal(200, await ApplyAsync(3, []).ConfigureAwait(false));
        Assert.Equal(404, (await ReadAsync(publicOnly).ConfigureAwait(false)).Status);
        Assert.Equal(404, (await ReadAsync(publicOnly, second.MemberId).ConfigureAwait(false)).Status);

        ClientSheet Sheet(long id, string address)
        {
            var client = ClientDefaults.Fresh(endpoint.Id, "client") with { Id = id, Address = [address] };
            return new ClientSheet(client.Name, endpoint.Name, ClientText.Endpoint(endpoint), "test.conf",
                ClientText.Text(endpoint, client), ClientLink.Link(endpoint, client), client.Id, endpoint.Id);
        }

        static long[] Ids(string json)
        {
            var body = JsonSerializer.Deserialize<FederationPublicAnswer>(json, FederationProtocol.Json)!;
            Assert.Equal("public", body.View);
            Assert.Equal("subscriptions", body.Role);
            return [.. body.Profiles.Select(item => item.MemberId)];
        }

        async Task OwnershipAsync(bool own)
        {
            var policy = (await store.FindExchangeAsync(issuer.ServerId, ct).ConfigureAwait(false))!.Policy;
            Assert.True(await store.SetPeerPolicyAsync(issuer.ServerId, Link,
                policy with { Roles = [policy.Roles[0] with { Own = own }] }, ct).ConfigureAwait(false));
        }

        async Task<int> ApplyAsync(long revision, FederationReplicaDocument[] copies)
        {
            var nonce = FederationSignatures.NewNonce();
            var message = new FederationReplicaMessage(version, issuer.ServerId, receiver, Link, revision, now, nonce, null, copies);
            var signed = FederationSignatures.SignDocument(issuer, message);
            var result = await sync.AcceptAsync(signed, ct, version).ConfigureAwait(false);
            return result.Status;
        }

        async Task<(int Status, string Body, string Revision)> ReadAsync(bool partial, long? id = null)
        {
            using var output = new MemoryStream();
            var http = new DefaultHttpContext { RequestServices = services };
            http.Request.Scheme = "https";
            http.Request.Method = "GET";
            http.Response.Body = output;
            if (partial)
            {
                await FederationReplicaDelivery.WritePublicAsync(http, Token, store, protection, settings,
                    TimeProvider.System, "subscriptions", ct, id).ConfigureAwait(false);
            }
            else if (id is null)
            {
                await FederationReplicaDelivery.WriteSubscriptionAsync(http, Token, store, protection, settings,
                    TimeProvider.System, ct).ConfigureAwait(false);
            }
            else
            {
                await FederationReplicaDelivery.WriteConfigAsync(http, Token, id, store, protection, settings,
                    TimeProvider.System, ct).ConfigureAwait(false);
            }

            return (http.Response.StatusCode, Encoding.UTF8.GetString(output.ToArray()), http.Response.Headers.ETag.ToString());
        }
    }

    private sealed class Receiver : IFederationAvailability, IFederationReplicaSource
    {
        public Task<string[]> ReadAsync(CancellationToken ct) => Task.FromResult<string[]>(["subscriptions"]);

        public Task<FederationReplicaDocument[]> BuildAsync(FederationExchangeState state, int version, CancellationToken ct) =>
            Task.FromResult<FederationReplicaDocument[]>([]);
    }
}
