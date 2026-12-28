using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public sealed partial class FederationNodesTests
{
    [Theory]
    [InlineData("amnezia")]
    [InlineData("updates")]
    [InlineData("subscriptions")]
    [InlineData("proxy")]
    public async Task OnlyTheProviderCanOfferAnInstalledComponent(string role)
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new Node("a", role);
        using var consumer = new Node("b");
        await ConnectAsync(provider, consumer, ct).ConfigureAwait(false);
        var both = new FederationRole(role, "both");
        Assert.Equal(409, (await consumer.Pairing.InviteAsync(new(consumer.Address, [both]), ct).ConfigureAwait(false)).Status);
        Assert.Equal(400, (await provider.Pairing.InviteAsync(new(provider.Address, [new("configs", "send")]), ct)
            .ConfigureAwait(false)).Status);
        var invite = await provider.InviteAsync(both, ct).ConfigureAwait(false);
        var preview = await consumer.Pairing.InspectAsync(new(invite), ct).ConfigureAwait(false);
        Assert.Equal("receive", Assert.Single(preview.Data!.Roles).Direction);
        foreach (var direction in new[] { "both", "send" })
        {
            var rejected = await consumer.Pairing.PairAsync(new(invite, consumer.Address, [new(role, direction)]), ct)
                .ConfigureAwait(false);
            Assert.Equal(409, rejected.Status);
        }

        var paired = await consumer.Pairing.PairAsync(new(invite, consumer.Address, preview.Data.Roles), ct).ConfigureAwait(false);
        Assert.Equal(200, paired.Status);
        var received = Assert.Single(paired.Data!.Policy.Roles);
        Assert.False(received.SendCatalog);
        Assert.False(received.PublishToClients);
        Assert.False(received.ReceiveReplicas);
        Assert.True(received.ReceiveCatalog);
        Assert.False(await consumer.UpdateAsync(item => item with { Own = true }, ct).ConfigureAwait(false));
        Assert.False(await consumer.UpdateAsync(item => item with { SendCatalog = true }, ct).ConfigureAwait(false));
        var catalog = Assert.Single((await consumer.RefreshAsync(ct).ConfigureAwait(false)).Catalogs);
        Assert.True(catalog.Available);
        Assert.True(catalog.PublishToClients);
        Assert.True(await provider.UpdateAsync(item => item with { PublishToClients = false }, ct).ConfigureAwait(false));
        Assert.False(Assert.Single((await consumer.RefreshAsync(ct).ConfigureAwait(false)).Catalogs).PublishToClients);
        consumer.Installed = [role];
        Assert.False(await consumer.UpdateAsync(item => item with { SendCatalog = true }, ct).ConfigureAwait(false));
        provider.Running = false;
        Assert.False(Assert.Single((await consumer.RefreshAsync(ct).ConfigureAwait(false)).Catalogs).Available);
        provider.Running = true;
        provider.Installed = [];
        Assert.False(Assert.Single((await consumer.RefreshAsync(ct).ConfigureAwait(false)).Catalogs).Available);
        Assert.Empty((await provider.RefreshAsync(ct).ConfigureAwait(false)).Catalogs);
        Assert.True(await consumer.Store.RevokePeerAsync(provider.Id, ct).ConfigureAwait(false));
        Assert.Equal("unauthorized", (await provider.RefreshAsync(ct).ConfigureAwait(false)).Error);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task PublicationUsesLocalPermissionOnlyOnFirstPairing(bool issuer, bool receiver)
    {
        var ct = TestContext.Current.CancellationToken;
        using var first = new Node("a", "subscriptions");
        using var second = new Node("b", "subscriptions");
        await ConnectAsync(first, second, ct).ConfigureAwait(false);
        var roles = new FederationRole[] { new("subscriptions", "both") };
        var invitation = await first.Pairing.InviteAsync(new(first.Address, roles), ct, publishToClients: issuer)
            .ConfigureAwait(false);
        var request = new FederationPairRequest(invitation.Data!.Invitation, second.Address, roles);
        var linked = await second.Pairing.PairAsync(request, ct, publishToClients: receiver).ConfigureAwait(false);
        Assert.Equal(200, linked.Status);
        Assert.Equal(receiver, Assert.Single(linked.Data!.Policy.Roles).PublishToClients);
        var original = (await first.Store.FindExchangeAsync(second.Id, ct).ConfigureAwait(false))!;
        Assert.Equal(issuer, Assert.Single(original.Policy.Roles).PublishToClients);
        Assert.False(Assert.Single(original.Policy.Roles).Own);
        Assert.Empty(await first.Store.GetReplicaGrantsAsync(second.Id, original.Credentials!.LinkId, ct,
            "subscriptions", publicOnly: true).ConfigureAwait(false));
        Assert.True(await first.UpdateAsync(role => role with { PublishToClients = false }, ct).ConfigureAwait(false));
        Assert.True(await second.UpdateAsync(role => role with { PublishToClients = false }, ct).ConfigureAwait(false));

        var repeated = await second.Pairing.PairAsync(request, ct).ConfigureAwait(false);
        Assert.Equal(200, repeated.Status);
        Assert.False(Assert.Single(repeated.Data!.Policy.Roles).PublishToClients);
        var saved = (await first.Store.FindExchangeAsync(second.Id, ct).ConfigureAwait(false))!;
        Assert.False(Assert.Single(saved.Policy.Roles).PublishToClients);
    }

    [Fact]
    public async Task BothDirectionsRequireMutualConsentAndDoNotImplyOwnership()
    {
        var ct = TestContext.Current.CancellationToken;
        using var first = new Node("a", "proxy", "updates");
        using var second = new Node("b", "proxy", "updates");
        await ConnectAsync(first, second, ct).ConfigureAwait(false);
        var invite = await first.InviteAsync(new("proxy", "send"), ct).ConfigureAwait(false);
        var denied = await second.Pairing.PairAsync(new(invite, second.Address, [new("proxy", "both")]), ct).ConfigureAwait(false);
        Assert.Equal(400, denied.Status);
        var roles = new FederationRole[] { new("proxy", "both"), new("updates", "send") };
        var invitation = await first.Pairing.InviteAsync(new(first.Address, roles), ct).ConfigureAwait(false);
        var request = new FederationPairRequest(invitation.Data!.Invitation, second.Address, FederationProtocol.Invert(roles));
        var linked = await second.Pairing.PairAsync(request, ct).ConfigureAwait(false);
        Assert.Equal(200, linked.Status);
        Assert.All(linked.Data!.Policy.Roles, item => Assert.False(item.Own));
        Assert.Equal(["proxy", "updates"], (await second.RefreshAsync(ct).ConfigureAwait(false)).Catalogs.Select(item => item.Role));
        Assert.Equal("proxy", Assert.Single((await first.RefreshAsync(ct).ConfigureAwait(false)).Catalogs).Role);
        first.Online = false;
        var cached = await second.RefreshAsync(ct).ConfigureAwait(false);
        Assert.Equal("unreachable", cached.Error);
        Assert.Equal(2, cached.Catalogs.Length);
        first.Online = true;
        Assert.Null((await second.RefreshAsync(ct).ConfigureAwait(false)).Error);
        Assert.True(await first.Store.RevokePeerAsync(second.Id, ct).ConfigureAwait(false));
        Assert.Empty((await second.RefreshAsync(ct).ConfigureAwait(false)).Catalogs);
    }

    [Theory]
    [InlineData("subscriptions")]
    [InlineData("amnezia")]
    public async Task OnlyExplicitlyOwnedMirrorsCanStoreServeAndRecoverOriginals(string role)
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", role);
        using var mirror = new Node("mirror", role);
        await ConnectAsync(source, mirror, ct).ConfigureAwait(false);
        var invite = await source.InviteAsync(new(role, "send"), ct).ConfigureAwait(false);
        var paired = await mirror.Pairing.PairAsync(new(invite, mirror.Address, [new(role, "receive")]), ct).ConfigureAwait(false);
        Assert.Equal(200, paired.Status);
        Assert.True(await source.UpdateAsync(item => item with { Own = true }, ct).ConfigureAwait(false));
        Assert.False(await mirror.UpdateAsync(item => item with { AllowRecovery = true }, ct).ConfigureAwait(false));
        var origin = new ServerConfig { Id = 1, Name = "vpn", Host = "vpn.example.test", PublicKey = Curve25519.Create().PublicKey, ListenPort = 443 };
        var member = ClientDefaults.Fresh(origin.Id, "first") with { Id = 7, Address = ["10.0.0.2/32"] };
        var link = ClientLink.Link(origin, member);
        var body = new ClientFeed([link], 0, 0, 0).Body;
        var full = RefreshTokenStore.Fingerprint("full");
        var brief = RefreshTokenStore.Fingerprint("public");
        var delivery = role == "amnezia" ? role : null;
        source.Documents = [
            new(Base64Url.EncodeToString(full), body, [member.Id], delivery),
            new(Base64Url.EncodeToString(brief), Role: delivery, PublicProfiles: [FederationPublicProfile.FromLink(member.Id, link)!]),
        ];
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-1);
        await source.RefreshAsync(ct).ConfigureAwait(false);
        await mirror.RefreshAsync(ct).ConfigureAwait(false);
        Assert.Equal(0, source.SentOriginals);
        Assert.Null(await mirror.Store.FindReplicaAsync(full, cutoff, ct).ConfigureAwait(false));
        Assert.NotNull(await mirror.Store.FindReplicaAsync(brief, cutoff, ct, role, publicOnly: true).ConfigureAwait(false));
        Assert.Empty(await mirror.Recovery.ListAsync(source.Id, ct).ConfigureAwait(false));
        Assert.True(await mirror.UpdateAsync(item => item with { Own = true, AllowRecovery = true }, ct).ConfigureAwait(false));
        await source.RefreshAsync(ct).ConfigureAwait(false);
        Assert.Equal(1, source.SentOriginals);
        Assert.NotNull(await mirror.Store.FindReplicaAsync(full, cutoff, ct).ConfigureAwait(false));
        await mirror.RefreshAsync(ct).ConfigureAwait(false);
        Assert.Equal(2, source.SentOriginals);
        source.Online = false;
        var option = Assert.Single(await mirror.Recovery.ListAsync(source.Id, ct).ConfigureAwait(false));
        var secret = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url.EncodeToString(RefreshTokenStore.Fingerprint(secret));
        var issued = await mirror.Recovery.IssueAsync(source.Id, option.ReplicaId, member.Id, option.Revision, challenge, ct)
            .ConfigureAwait(false);
        Assert.NotNull(issued);
        Assert.Null(await mirror.Recovery.RedeemAsync(new(issued.Code, challenge), ct).ConfigureAwait(false));
        mirror.Installed = [];
        Assert.Empty(await mirror.Recovery.ListAsync(source.Id, ct).ConfigureAwait(false));
        Assert.Null(await mirror.Recovery.IssueAsync(source.Id, option.ReplicaId, member.Id, option.Revision, challenge, ct)
            .ConfigureAwait(false));
        Assert.Null(await mirror.Recovery.RedeemAsync(new(issued.Code, secret), ct).ConfigureAwait(false));
        mirror.Installed = [role];
        Assert.Equal(link, await mirror.Recovery.RedeemAsync(new(issued.Code, secret), ct, role).ConfigureAwait(false));
        var stale = await mirror.Recovery.IssueAsync(source.Id, option.ReplicaId, member.Id, option.Revision, challenge, ct)
            .ConfigureAwait(false);
        Assert.NotNull(stale);
        Assert.True(await mirror.UpdateAsync(item => item with { Own = false, AllowRecovery = false }, ct).ConfigureAwait(false));
        Assert.Null(await mirror.Recovery.RedeemAsync(new(stale.Code, secret), ct).ConfigureAwait(false));
        Assert.Null(await mirror.Recovery.IssueAsync(source.Id, option.ReplicaId, member.Id, option.Revision, challenge, ct)
            .ConfigureAwait(false));
        Assert.Null(await mirror.Store.FindReplicaAsync(full, cutoff, ct).ConfigureAwait(false));
        Assert.NotNull(await mirror.Store.FindReplicaAsync(brief, cutoff, ct, role, publicOnly: true).ConfigureAwait(false));
        source.Online = true;
        await source.RefreshAsync(ct).ConfigureAwait(false);
        Assert.Equal(2, source.SentOriginals);
        Assert.True(await source.Store.RevokePeerAsync(mirror.Id, ct).ConfigureAwait(false));
        await mirror.RefreshAsync(ct).ConfigureAwait(false);
        Assert.Null(await mirror.Store.FindReplicaAsync(brief, cutoff, ct, role, publicOnly: true).ConfigureAwait(false));
    }

    private static async Task ConnectAsync(Node first, Node second, CancellationToken ct)
    {
        await first.StartAsync(second, ct).ConfigureAwait(false);
        await second.StartAsync(first, ct).ConfigureAwait(false);
    }

    private sealed class Node : IFederationAvailability, IFederationCatalogSource, IFederationReplicaSource,
        IFederationTransport, IDisposable
    {
        private readonly AppDbContext _db;
        public FederationReplicaProtection Protection { get; }
        public FederationSync Sync => _sync;
        public FederationLinkCheck Check { get; }
        public FederationChanges Changes { get; } = new();
        public LinkedProfileChanges ProfileChanges { get; } = new();
        public FederationNotifications Notifications { get; }
        public List<string> Calls { get; } = [];
        public bool FailReplicas { get; set; }
        public bool LegacyPublicOnly { get; set; }
        public bool MissingBoundRoute { get; set; }
        public IFederationReplicaSource? ReplicaSource { get; set; }
        public AppDbContext Database => _db;
        private readonly FederationSync _sync;
        private readonly FederationReplicaSync _replicas;
        private Node _remote = null!;
        public FederationPairing Pairing { get; }
        public FederationStore Store { get; }
        public FederationRecovery Recovery { get; }
        public Guid Id { get; private set; }
        public string Address { get; }
        public string[] Installed { get; set; }
        public bool Running { get; set; } = true;
        public bool Online { get; set; } = true;
        public FederationReplicaDocument[] Documents { get; set; } = [];
        public int SentOriginals { get; private set; }

        /// <summary>
        /// ctor
        /// </summary>
        public Node(string host, params string[] roles)
        {
            var connection = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            _db = new AppDbContext(options);
            Address = $"https://{host}.example.test/";
            Installed = roles;
            Store = new FederationStore(_db);
            var signatures = new FederationSignatures(NullLogger<FederationSignatures>.Instance);
            Notifications = new FederationNotifications(Store, Changes, signatures, this, TimeProvider.System,
                NullLogger<FederationNotifications>.Instance);
            Check = new FederationLinkCheck(Store, this, signatures, TimeProvider.System);
            var protection = new FederationReplicaProtection(new EphemeralDataProtectionProvider(),
                NullLogger<FederationReplicaProtection>.Instance);
            Protection = protection;
            Recovery = new FederationRecovery(Store, protection, TimeProvider.System, NullLogger<FederationRecovery>.Instance, this);
            _replicas = new FederationReplicaSync(Store, this, signatures, this, protection, TimeProvider.System,
                NullLogger<FederationReplicaSync>.Instance, this, ProfileChanges);
            _sync = new FederationSync(Store, this, signatures, this, this, TimeProvider.System, NullLogger<FederationSync>.Instance, _replicas);
            Pairing = new FederationPairing(Store, this, this, new FederationOperations(), signatures, _sync, TimeProvider.System);
        }

        public void Dispose() => _db.Dispose();

        public async Task StartAsync(Node remote, CancellationToken ct)
        {
            _remote = remote;
            await _db.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
            await _db.Database.EnsureCreatedAsync(ct).ConfigureAwait(false);
            Id = await Store.GetIdentityAsync(ct).ConfigureAwait(false);
        }

        public async Task<string> InviteAsync(FederationRole role, CancellationToken ct) =>
            (await Pairing.InviteAsync(new(Address, [role]), ct).ConfigureAwait(false)).Data!.Invitation;

        public async Task<bool> UpdateAsync(Func<FederationRolePolicy, FederationRolePolicy> edit, CancellationToken ct)
        {
            var state = (await Store.FindExchangeAsync(_remote.Id, ct).ConfigureAwait(false))!;
            var policy = state.Policy with { Roles = [.. state.Policy.Roles.Select(edit)] };
            return await Store.SetPeerPolicyAsync(_remote.Id, state.PolicyLinkId!, policy, ct).ConfigureAwait(false);
        }

        public async Task<FederationExchangeAnswer> RefreshAsync(CancellationToken ct)
        {
            var state = (await Store.FindExchangeAsync(_remote.Id, ct).ConfigureAwait(false))!;
            return _sync.Answer((await _sync.RefreshAsync(state, ct).ConfigureAwait(false))!).Exchange;
        }

        public Task<string[]> ReadAsync(CancellationToken ct) => Task.FromResult(Installed);

        public Task<FederationCatalog[]> ReadAsync(IEnumerable<string> roles, CancellationToken ct) =>
            Task.FromResult(roles.Select(role => new FederationCatalog(role, Running, [])).ToArray());

        public Task<FederationReplicaDocument[]> BuildAsync(FederationExchangeState state, int version, CancellationToken ct)
        {
            if (ReplicaSource is { } source)
            {
                return source.BuildAsync(state, version, ct);
            }

            var items = Documents.Where(item => item.IsPublic
                ? FederationReplicaSync.CanSendPublic(state, item.DeliveryRole)
                : FederationReplicaSync.CanSendOriginals(state, item.DeliveryRole)).ToArray();
            SentOriginals += items.Count(item => !item.IsPublic);
            return Task.FromResult(items);
        }

        public async Task<FederationReply<T>?> CallAsync<T>(Uri panel, string action, string? token, object? body,
            CancellationToken ct, int maxResponseBytes)
        {
            Assert.Equal(_remote.Address, panel.AbsoluteUri);
            Calls.Add(action);
            if (!_remote.Online)
            {
                return null;
            }

            if (action == "inspect")
            {
                var offer = await _remote.Pairing.OfferAsync(token, ct).ConfigureAwait(false);
                return Response(offer.Status, offer.Data);
            }

            if (action == "accept")
            {
                var accepted = await _remote.Pairing.AcceptAsync(Transfer<FederationAcceptRequest>(body), token, true, ct)
                    .ConfigureAwait(false);
                return Response(accepted.Status, accepted.Data);
            }

            if (action == "changed")
            {
                var ready = await _remote.Notifications.AcceptAsync(Transfer<FederationSignedMessage>(body), ct).ConfigureAwait(false);
                return Response(ready ? 200 : 403, ready);
            }

            if (action == "check")
            {
                var pulse = await _remote.Check.ReplyAsync(Transfer<FederationProbe>(body), ct).ConfigureAwait(false);
                return Response(pulse is null ? 403 : 200, pulse);
            }

            if (action == "replicate-v4" && _remote.MissingBoundRoute)
            {
                return Response(404, null);
            }

            if (action is "replicate-v3" or "replicate-v4" && FailReplicas)
            {
                return Response(503, null);
            }

            var request = Transfer<FederationSignedMessage>(body);
            var reply = action switch
            {
                "sync" => await _remote._sync.AcceptAsync(request, ct).ConfigureAwait(false),
                "replicate-v4" => await _remote._replicas.AcceptAsync(request, ct, FederationReplicaSync.BoundVersion).ConfigureAwait(false),
                "replicate-v3" => await _remote._replicas.AcceptAsync(request, ct, FederationReplicaSync.PublicVersion).ConfigureAwait(false),
                _ => throw new InvalidOperationException(action),
            };
            return Response(reply.Status, reply.Data);

            FederationReply<T> Response(int status, object? data)
            {
                var bound = action == "sync" && !LegacyPublicOnly && !_remote.LegacyPublicOnly;
                var result = data is null ? default : Transfer<T>(data);
                var code = (HttpStatusCode)status;
                return new FederationReply<T>(code, result, bound);
            }
        }

        private static T Transfer<T>(object? value) => JsonSerializer.Deserialize<T>(
            JsonSerializer.SerializeToUtf8Bytes(value, FederationProtocol.Json), FederationProtocol.Json)!;
    }
}
