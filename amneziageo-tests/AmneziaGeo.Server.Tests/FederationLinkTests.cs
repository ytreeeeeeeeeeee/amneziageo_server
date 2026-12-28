using System.Net;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Dal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public sealed class FederationLinkTests
{
    private sealed class Wire : IFederationTransport
    {
        public FederationLinkCheck? Other { get; set; }
        public FederationSignedMessage? Prior { get; set; }
        public bool Replay { get; set; }

        public async Task<FederationReply<T>?> CallAsync<T>(Uri panel, string action, string? token, object? body,
            CancellationToken ct, int maxResponseBytes = FederationProtocol.MaxBodyBytes)
        {
            Assert.Equal("check", action);
            Assert.Null(token);
            if (Other is null)
            {
                return null;
            }

            var request = Assert.IsType<FederationProbe>(body);
            var answer = Replay ? Prior : await Other.ReplyAsync(request, ct).ConfigureAwait(false);
            Prior = answer;
            return answer is T value ? new(HttpStatusCode.OK, value) : new(HttpStatusCode.Forbidden, default);
        }
    }

    [Theory]
    [InlineData("send", "receive")]
    [InlineData("receive", "send")]
    [InlineData("both", "both")]
    public async Task OnlyConsumersPollButEitherSideCanCheckTheLink(string first, string second)
    {
        var ct = TestContext.Current.CancellationToken;
        using var a = new SqliteConnection("Data Source=:memory:");
        using var b = new SqliteConnection("Data Source=:memory:");
        await a.OpenAsync(ct).ConfigureAwait(false);
        await b.OpenAsync(ct).ConfigureAwait(false);
        using var left = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(a).Options);
        using var right = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(b).Options);
        await left.Database.MigrateAsync(ct).ConfigureAwait(false);
        await right.Database.MigrateAsync(ct).ConfigureAwait(false);
        Assert.False(left.Database.HasPendingModelChanges());
        var one = new FederationStore(left);
        var two = new FederationStore(right);
        var sig = new FederationSignatures(NullLogger<FederationSignatures>.Instance);
        var x = await one.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        var y = await two.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        var link = FederationSignatures.LinkId("pair");
        var now = DateTimeOffset.UtcNow;
        var atOne = new FederationCredentials(link, sig.ReadPublicKey(FederationSignatures.PublicKey(y))!);
        var atTwo = new FederationCredentials(link, sig.ReadPublicKey(FederationSignatures.PublicKey(x))!);
        static string Roles(string dir) => $$"""[{"role":"updates","direction":"{{dir}}"},{"role":"subscriptions","direction":"{{dir}}"}]""";
        Assert.True(await one.AddPeerAsync(y.ServerId, "https://two.example/", Roles(first), now, ct, atOne).ConfigureAwait(false));
        Assert.True(await two.AddPeerAsync(x.ServerId, "https://one.example/", Roles(second), now, ct, atTwo).ConfigureAwait(false));
        var ab = new Wire();
        var ba = new Wire();
        var leftCheck = new FederationLinkCheck(one, ab, sig, TimeProvider.System);
        var rightCheck = new FederationLinkCheck(two, ba, sig, TimeProvider.System);
        ba.Other = leftCheck;
        var policy = (await one.FindExchangeAsync(y.ServerId, ct).ConfigureAwait(false))!.Policy with { AutomaticRefresh = false };
        Assert.True(await one.SetPeerPolicyAsync(y.ServerId, link, policy, ct).ConfigureAwait(false));
        Assert.Equal(first != "send", (await one.DueExchangesAsync(now, 10, ct).ConfigureAwait(false)).Contains(y.ServerId));
        Assert.Equal(first != "send", (await one.DueChecksAsync(now, 10, ct).ConfigureAwait(false)).Contains(y.ServerId));
        Assert.Equal(second != "send", (await two.DueExchangesAsync(now, 10, ct).ConfigureAwait(false)).Contains(x.ServerId));
        Assert.Equal(second != "send", (await two.DueChecksAsync(now, 10, ct).ConfigureAwait(false)).Contains(x.ServerId));
        await Check("offline").ConfigureAwait(false);
        ab.Other = rightCheck;
        await Check("online").ConfigureAwait(false);
        await rightCheck.CheckAsync(x.ServerId, ct).ConfigureAwait(false);
        Assert.Equal("online", (await two.FindExchangeAsync(x.ServerId, ct).ConfigureAwait(false))!.Link.Status);
        ab.Replay = true;
        await Check("offline").ConfigureAwait(false);
        ab.Replay = false;
        await Check("online").ConfigureAwait(false);
        var stale = await one.ProbeTargetAsync(y.ServerId, ct).ConfigureAwait(false);
        Assert.False(await two.SetEnabledAsync(x.ServerId, now.AddMinutes(-1), false, ct).ConfigureAwait(false));
        Assert.True(await two.SetEnabledAsync(x.ServerId, now, false, ct).ConfigureAwait(false));
        Assert.Equal("disabled", (await two.FindExchangeAsync(x.ServerId, ct).ConfigureAwait(false))!.Link.Status);
        Assert.Empty(await two.DueChecksAsync(now.AddMinutes(2), 10, ct).ConfigureAwait(false));
        Assert.Null(await two.ProbeTargetAsync(x.ServerId, ct).ConfigureAwait(false));
        await Check("remote-disabled").ConfigureAwait(false);
        Assert.Equal(0, await one.ReserveExchangeRevisionAsync(y.ServerId, link, ct).ConfigureAwait(false));
        Assert.False(await two.ReceiveExchangeAsync(x.ServerId, link, 3, "[]", now, ct).ConfigureAwait(false));
        Assert.False(await one.SaveCheckAsync(stale!, "online", DateTimeOffset.UtcNow, ct).ConfigureAwait(false));
        Assert.True(await two.SetEnabledAsync(x.ServerId, now, true, ct).ConfigureAwait(false));
        await Check("online").ConfigureAwait(false);
        var back = await one.FindExchangeAsync(y.ServerId, ct).ConfigureAwait(false);
        Assert.Equal(policy.Roles.OrderBy(role => role.Role, StringComparer.Ordinal), back!.Policy.Roles);
        Assert.Equal(first != "send", back.Policy.AutomaticRefresh);
        Assert.NotNull(back.Credentials);
        Assert.True(await one.ReceiveExchangeAsync(y.ServerId, link, 7, "[]", now, ct).ConfigureAwait(false));
        ab.Other = null;
        Assert.False(await two.RevokePeerAsync(x.ServerId, ct, now.AddSeconds(-1)).ConfigureAwait(false));
        Assert.True(await two.RevokePeerAsync(x.ServerId, ct, now).ConfigureAwait(false));
        Assert.Empty(await two.ListPeersAsync(ct).ConfigureAwait(false));
        await Check("offline").ConfigureAwait(false);
        ab.Other = rightCheck;
        await Check("revoked").ConfigureAwait(false);
        var retired = await one.FindExchangeAsync(y.ServerId, ct).ConfigureAwait(false);
        Assert.Null(retired!.Credentials);
        Assert.Null(retired.ReceivedJson);
        Assert.False(await one.SetEnabledAsync(y.ServerId, now, true, ct).ConfigureAwait(false));
        Assert.False(await one.ReceiveExchangeAsync(y.ServerId, link, 8, "[]", now, ct).ConfigureAwait(false));
        Assert.True(await one.RevokePeerAsync(y.ServerId, ct).ConfigureAwait(false));
        Assert.False(await one.AddPeerAsync(y.ServerId, "https://two.example/", Roles(first), now, ct, atOne).ConfigureAwait(false));
        var invite = await one.CreateInvitationAsync(Roles(first), now.AddMinutes(10), ct).ConfigureAwait(false);
        Assert.Equal(FederationAcceptResult.InvalidInvitation, await one.AcceptInvitationAsync(invite, y.ServerId,
            "https://two.example/", Roles(first), now, ct, atOne).ConfigureAwait(false));
        Assert.Empty(await one.ListPeersAsync(ct).ConfigureAwait(false));
        Assert.True(await one.AddPeerAsync(y.ServerId, "https://two.example/", Roles(first), now.AddMinutes(1), ct,
            atOne with { LinkId = FederationSignatures.LinkId("next") }).ConfigureAwait(false));
        Assert.False(await one.SaveCheckAsync(stale!, "revoked", DateTimeOffset.UtcNow, ct).ConfigureAwait(false));

        async Task Check(string expected)
        {
            await leftCheck.CheckAsync(y.ServerId, ct).ConfigureAwait(false);
            var snapshot = await one.FindExchangeAsync(y.ServerId, ct).ConfigureAwait(false);
            Assert.Equal(expected, snapshot!.Link.Status);
            Assert.NotNull(snapshot.Link.CheckedAt);
        }
    }
}
