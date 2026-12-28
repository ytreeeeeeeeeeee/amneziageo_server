using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Route;
using AmneziaGeo.Server.Subscriptions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

#pragma warning disable xUnit1030

namespace AmneziaGeo.Server.Tests;

public sealed partial class FederationNodesTests
{
    private static readonly TimeSpan WatchDeadline = TimeSpan.FromSeconds(8);

    private static ServiceProvider WatchServices(Node receiver)
    {
        var connection = receiver.Database.Database.GetConnectionString();
        return new ServiceCollection().AddLogging().AddSingleton(receiver.Protection)
            .AddSingleton<IFederationAvailability>(receiver).AddSingleton<FederationSignatures>()
            .AddDbContext<AppDbContext>(options => options.UseSqlite(connection))
            .AddScoped<FederationStore>().BuildServiceProvider(validateScopes: true);
    }

    private static async Task<LinkedAccess> ProfileTicketAsync(
        SharedSubscription share,
        TunnelClient client,
        CancellationToken ct)
    {
        var factory = share.Services.GetRequiredService<IServiceScopeFactory>();
        var feature = new LinkedNodesOffer(factory, TimeProvider.System, NullLogger<LinkedNodesOffer>.Instance);
        var http = new DefaultHttpContext();
        var peer = new HelloPeer(client, share.Endpoint, null, http);
        var offer = await feature.OfferAsync(peer, ct).ConfigureAwait(false);
        var result = Assert.IsType<LinkedOffers>(offer);
        return Assert.Single(result.Access.Entries);
    }

    private static DefaultHttpContext ProfileRequest(string digest)
    {
        var http = new DefaultHttpContext();
        http.Request.Scheme = "https";
        http.Request.Headers.IfNoneMatch = $"\"{digest}\"";
        return http;
    }

    [Fact]
    public void ProfileChangeReservesExtraSpaceOnlyForTransportProofs()
    {
        var issuerId = Guid.NewGuid();
        var target = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var nonce = FederationSignatures.NewNonce();
        var content = new string('a', 94 * 1024);
        var signature = new string('s', 86);
        var payload = new string('p', 600);
        var proof = new FederationSignedMessage(issuerId, payload, signature);
        var signatures = Enumerable.Repeat(proof, FederationStore.MaxReplicaMembers).ToArray();
        var document = new FederationReplicaDocument("hash", content, TransportProofs: signatures);
        var documents = Enumerable.Repeat(document, FederationStore.MaxReplicaGrants).ToArray();
        var message = new FederationReplicaMessage(FederationReplicaSync.BoundVersion, issuerId, target, "link",
            17, now, nonce, null, documents);
        var encoded = JsonSerializer.SerializeToUtf8Bytes(message, FederationProtocol.Json);
        var allowed = FederationReplicaSync.FitsSnapshot(message, encoded.Length);
        Assert.True(allowed);
        var legacy = message with { ReplicaVersion = FederationReplicaSync.PublicVersion };
        var refused = FederationReplicaSync.FitsSnapshot(legacy, encoded.Length);
        Assert.False(refused);
        var excess = new string('a', 100 * 1024);
        var large = document with { Body = excess };
        var oversized = message with { Replicas = [.. Enumerable.Repeat(large, FederationStore.MaxReplicaGrants)] };
        var data = JsonSerializer.SerializeToUtf8Bytes(oversized, FederationProtocol.Json);
        var rejected = FederationReplicaSync.FitsSnapshot(oversized, data.Length);
        Assert.False(rejected);
    }

    [Fact]
    public void ProfileChangeValidatesTheSignedTransportBindingAndRejectsCrossVersionProofs()
    {
        var now = DateTimeOffset.UtcNow;
        var issuerId = Guid.NewGuid();
        var target = Guid.NewGuid();
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = signing.ExportPkcs8PrivateKey();
        var publicKey = signing.ExportSubjectPublicKeyInfo();
        var identity = new FederationSigningIdentity(issuerId, key);
        var peer = new FederationPeer(issuerId, "https://sender.example.test/",
            """[{"role":"subscriptions","direction":"receive"}]""", now);
        var link = new FederationCredentials("profile-test", publicKey);
        var state = new FederationExchangeState(peer, link, null, null, null, null);
        var signatures = new FederationSignatures(NullLogger<FederationSignatures>.Instance);
        var sync = new FederationReplicaSync(null!, null!, signatures, null!, null!, TimeProvider.System,
            NullLogger<FederationReplicaSync>.Instance, null!);
        var psk = Curve25519.Create().PrivateKey;
        var settings = new ObfuscationSettings
        {
            H2 = "3456", H1 = " 1234 ", Jc = 2, S1 = 44, I1 = "  <r 10> ", RandomTrailers = true,
        };
        var endpoint = ConfigDefaults.Fresh("awg0") with
        {
            Id = 21, Host = "vpn.example", Address = ["10.0.0.1/24"], Obfuscation = settings, PresharedKey = psk,
        };
        var client = ClientDefaults.Fresh(endpoint.Id, "first") with { Id = 7, Address = ["10.0.0.2/32"], PresharedKey = "" };
        var text = ClientLink.Link(endpoint, client);
        var profile = FederationPublicProfile.FromLink(client.Id, text);
        Assert.NotNull(profile);
        var proofs = new List<FederationSignedMessage>();
        var signed = LinkedProfileAccess.Sign(identity, "subscriptions", endpoint, client, profile, now.UtcTicks, proofs);
        var proof = Assert.Single(proofs);
        var stamp = signatures.VerifyDocument<ProfileStamp>(proof, state, 2048);
        Assert.NotNull(stamp);
        var transport = $"profile-keys-v2:{psk}\nh1=1234\nh2=3456\ni1=<r 10>\njc=2\nrandomtrailers=on\ns1=44";
        var bytes = Encoding.UTF8.GetBytes(transport);
        var secret = PeerToken.Shared(client.PrivateKey, endpoint.PublicKey);
        var hmac = HMACSHA256.HashData(secret, bytes);
        var expected = Convert.ToHexStringLower(hmac);
        Assert.Equal(expected, stamp.Binding);
        var fingerprint = RefreshTokenStore.Fingerprint("bound-profile-test");
        var hash = Base64Url.EncodeToString(fingerprint);
        var document = new FederationReplicaDocument(hash, PublicProfiles: [signed], TransportProofs: [proof]);
        const int version = FederationReplicaSync.BoundVersion;
        var accepted = Verify(document, version);
        Assert.NotNull(accepted);
        var old = Verify(document, FederationReplicaSync.PublicVersion);
        Assert.Null(old);
        var unsigned = document with { TransportProofs = null };
        var missing = Verify(unsigned, version);
        Assert.Null(missing);
        var invalid = proof with { Signature = "wrong" };
        var forged = document with { TransportProofs = [invalid] };
        var rejected = Verify(forged, version);
        Assert.Null(rejected);
        var wrong = stamp with { Vpn = 30 };
        var mismatch = FederationSignatures.SignDocument(identity, wrong);
        var mixed = document with { TransportProofs = [mismatch] };
        var foreign = Verify(mixed, version);
        Assert.Null(foreign);

        FederationReplicaMessage? Verify(FederationReplicaDocument replica, int protocol)
        {
            var nonce = FederationSignatures.NewNonce();
            var message = new FederationReplicaMessage(protocol, issuerId, target, link.LinkId, 17, now, nonce, null, [replica]);
            var envelope = FederationSignatures.SignDocument(identity, message);
            return sync.Verify(envelope, state, link, protocol, target, null, now);
        }
    }

    [Fact]
    public async Task ProfileChangeNotifiesOnlyTheMovedMemberAndCatchesUpAfterDisconnect()
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", "subscriptions");
        using var receiver = new Node("receiver", "subscriptions");
        var share = await ShareSubscriptionAsync(source, receiver, ct).ConfigureAwait(false);
        using var services = share.Services;
        using var watches = WatchServices(receiver);
        var scopes = watches.GetRequiredService<IServiceScopeFactory>();
        var first = await ProfileTicketAsync(share, share.First, ct).ConfigureAwait(false);
        var other = await ProfileTicketAsync(share, share.Second, ct).ConfigureAwait(false);
        var http = ProfileRequest(first.Baseline);
        var sibling = ProfileRequest(other.Baseline);
        var changes = receiver.ProfileChanges;
        var clock = TimeProvider.System;
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var slots = new AnswerSlots(1);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = default(IResult);
        var listening = slots.AnswerAsync(async () =>
        {
            result = await LinkedProfileChanges.WatchAsync(first.Pass, http, changes, scopes, clock, ct).ConfigureAwait(false);
        }, ct, http.Response);
        Assert.Equal(0, slots.Taken);
        Assert.False(listening.IsCompleted);
        sibling.Features.Set<ReleaseProfileSlot>(() => released.TrySetResult());
        var unaffected = LinkedProfileChanges.WatchAsync(other.Pass, sibling, changes, scopes, clock, pending.Token);
        await released.Task.WaitAsync(WatchDeadline, ct).ConfigureAwait(false);

        var configs = services.GetRequiredService<ConfigStore>();
        var clients = services.GetRequiredService<ClientStore>();
        var destination = ConfigDefaults.Fresh("awg1") with
        {
            Host = "replacement.example.test",
            Obfuscation = share.Endpoint.Obfuscation,
            PresharedKey = share.Endpoint.PresharedKey,
            ListenPort = 51821,
            Address = ["10.18.0.1/24"],
        };
        var created = await configs.AddAsync(destination, ct).ConfigureAwait(false);
        Assert.True(created.IsOk, created.Message);
        var moved = share.First with { ConfigId = created.Record!.Id };
        var saved = await clients.ChangeAsync(moved.Id, moved, ct).ConfigureAwait(false);
        Assert.True(saved.IsOk, saved.Message);
        var before = DateTimeOffset.UtcNow;
        source.Changes.Publish("subscriptions");
        await DispatchAsync(source, ct).ConfigureAwait(false);
        Assert.False(listening.IsCompleted);
        await DispatchAsync(receiver, ct).ConfigureAwait(false);
        await listening.WaitAsync(WatchDeadline, ct).ConfigureAwait(false);
        var signed = Assert.IsAssignableFrom<IValueHttpResult>(result);
        var proof = Assert.IsType<FederationSignedMessage>(signed.Value);
        Assert.Equal("no-store", http.Response.Headers.CacheControl);
        var exchange = await receiver.Store.FindExchangeAsync(source.Id, ct).ConfigureAwait(false);
        var signer = watches.GetRequiredService<FederationSignatures>();
        var stamp = signer.VerifyDocument<ProfileStamp>(proof, exchange!, 2048);
        Assert.NotNull(stamp);
        Assert.Equal("profile-v2", stamp.Purpose);
        Assert.NotEqual(first.Baseline, stamp.Digest);
        Assert.Equal(share.First.Id, stamp.Member);
        Assert.Equal(created.Record.Id, stamp.Vpn);
        Assert.InRange(stamp.Revision, before.UtcTicks, DateTimeOffset.UtcNow.UtcTicks);

        source.Online = false;
        var current = await LinkedProfileAccess.CurrentMemberAsync(first.Pass, scopes, clock, ct).ConfigureAwait(false);
        Assert.NotNull(current);
        Assert.Equal(proof, current.Value.Profile.Proof);
        Assert.Equal(created.Record.PublicKey, current.Value.Profile.ServerPublicKey);
        Assert.Equal(share.First.PublicKey, current.Value.Profile.ClientPublicKey);
        var old = await LinkedProfileAccess.ReadAsync(first.Pass, http, receiver.Store, signer, receiver.Protection,
            receiver, NullLoggerFactory.Instance, clock, ct).ConfigureAwait(false);
        Assert.IsType<NotFound>(old);
        var late = await LinkedProfileChanges.WatchAsync(first.Pass, http, changes, scopes, clock, ct).ConfigureAwait(false);
        var caughtUp = Assert.IsAssignableFrom<IValueHttpResult>(late);
        Assert.Equal(proof, caughtUp.Value);
        Assert.False(unaffected.IsCompleted);
        await pending.CancelAsync().ConfigureAwait(false);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => unaffected).ConfigureAwait(false);
        var received = receiver.Changes.Take();
        var published = source.Changes.Take();
        Assert.Empty(received);
        Assert.Empty(published);
    }

    [Theory]
    [InlineData("issuer")]
    [InlineData("receiver")]
    [InlineData("missing-route")]
    public async Task ProfileChangeFallsBackToVersionThreeWithoutPermittingTransfer(string legacy)
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", "subscriptions")
        {
            LegacyPublicOnly = legacy == "issuer",
            MissingBoundRoute = legacy == "missing-route",
        };
        using var receiver = new Node("receiver", "subscriptions") { LegacyPublicOnly = legacy == "receiver" };
        var share = await ShareSubscriptionAsync(source, receiver, ct).ConfigureAwait(false);
        using var services = share.Services;
        using var watches = WatchServices(receiver);
        var scopes = watches.GetRequiredService<IServiceScopeFactory>();
        var signer = watches.GetRequiredService<FederationSignatures>();
        var first = await ProfileTicketAsync(share, share.First, ct).ConfigureAwait(false);
        var clock = TimeProvider.System;
        var http = ProfileRequest(first.Baseline);
        var original = await LinkedProfileAccess.CurrentMemberAsync(first.Pass, scopes, clock, ct).ConfigureAwait(false);
        Assert.NotNull(original);
        Assert.Equal("profile-v1", original.Value.Stamp.Purpose);
        var calls = legacy == "missing-route" ? new[] { "check", "sync", "replicate-v4", "replicate-v3" }
            : ["check", "sync", "replicate-v3"];
        Assert.Equal(calls, receiver.Calls);
        var configs = services.GetRequiredService<ConfigStore>();
        var clients = services.GetRequiredService<ClientStore>();
        var changed = share.Endpoint with { Host = "changed.example.test" };
        var saved = await configs.ChangeAsync(changed.Id, changed, ct).ConfigureAwait(false);
        Assert.True(saved.IsOk, saved.Message);
        await receiver.RefreshAsync(ct).ConfigureAwait(false);
        var changes = receiver.ProfileChanges;
        var notice = await LinkedProfileChanges.WatchAsync(first.Pass, http, changes, scopes, clock, ct).ConfigureAwait(false);
        var signed = Assert.IsAssignableFrom<IValueHttpResult>(notice);
        var proof = Assert.IsType<FederationSignedMessage>(signed.Value);
        var updated = await LinkedProfileAccess.CurrentMemberAsync(first.Pass, scopes, clock, ct).ConfigureAwait(false);
        Assert.NotNull(updated);
        Assert.Equal("profile-v1", updated.Value.Stamp.Purpose);
        Assert.Equal(proof, updated.Value.Profile.Proof);
        var destination = ConfigDefaults.Fresh("awg1") with
        {
            Host = "replacement.example.test",
            ListenPort = 51821,
            Address = ["10.18.0.1/24"],
        };
        var created = await configs.AddAsync(destination, ct).ConfigureAwait(false);
        Assert.True(created.IsOk, created.Message);
        var moved = share.First with { ConfigId = created.Record!.Id };
        var relocated = await clients.ChangeAsync(moved.Id, moved, ct).ConfigureAwait(false);
        Assert.True(relocated.IsOk, relocated.Message);
        await receiver.RefreshAsync(ct).ConfigureAwait(false);
        var blocked = await LinkedProfileAccess.CurrentMemberAsync(first.Pass, scopes, clock, ct).ConfigureAwait(false);
        Assert.Null(blocked);
        var rejected = await LinkedProfileChanges.WatchAsync(first.Pass, http, changes, scopes, clock, ct).ConfigureAwait(false);
        Assert.IsType<NotFound>(rejected);
        source.LegacyPublicOnly = false;
        receiver.LegacyPublicOnly = false;
        source.MissingBoundRoute = false;
        await receiver.RefreshAsync(ct).ConfigureAwait(false);
        var current = await LinkedProfileAccess.CurrentMemberAsync(first.Pass, scopes, clock, ct).ConfigureAwait(false);
        Assert.NotNull(current);
        Assert.Equal("profile-v2", current.Value.Stamp.Purpose);
        Assert.Equal(moved.ConfigId, current.Value.Stamp.Vpn);
        var legacyRead = await LinkedProfileAccess.ReadAsync(first.Pass, http, receiver.Store, signer, receiver.Protection,
            receiver, NullLoggerFactory.Instance, clock, ct).ConfigureAwait(false);
        Assert.IsType<NotFound>(legacyRead);
        source.LegacyPublicOnly = true;
        await receiver.RefreshAsync(ct).ConfigureAwait(false);
        var downgraded = await LinkedProfileAccess.CurrentMemberAsync(first.Pass, scopes, clock, ct).ConfigureAwait(false);
        Assert.Null(downgraded);
    }

    [Fact]
    public async Task ProfileChangeKeepsOriginalResponseAndRejectsMismatchedTransportProofs()
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", "subscriptions");
        using var receiver = new Node("receiver", "subscriptions");
        var share = await ShareSubscriptionAsync(source, receiver, ct).ConfigureAwait(false);
        using var services = share.Services;
        using var watches = WatchServices(receiver);
        var scopes = watches.GetRequiredService<IServiceScopeFactory>();
        var first = await ProfileTicketAsync(share, share.First, ct).ConfigureAwait(false);
        var signer = watches.GetRequiredService<FederationSignatures>();
        var http = ProfileRequest(first.Baseline);
        var clock = TimeProvider.System;
        var current = await LinkedProfileAccess.CurrentMemberAsync(first.Pass, scopes, clock, ct).ConfigureAwait(false);
        Assert.NotNull(current);
        Assert.Equal("profile-v2", current.Value.Stamp.Purpose);
        var original = await LinkedProfileAccess.ReadAsync(first.Pass, http, receiver.Store, signer, receiver.Protection,
            receiver, NullLoggerFactory.Instance, clock, ct).ConfigureAwait(false);
        var response = Assert.IsAssignableFrom<IValueHttpResult>(original);
        var profile = Assert.IsType<FederationPublicProfile>(response.Value);
        var state = await receiver.Store.FindExchangeAsync(source.Id, ct).ConfigureAwait(false);
        var stamp = signer.VerifyDocument<ProfileStamp>(profile.Proof, state!, 2048);
        Assert.NotNull(stamp);
        Assert.Equal("profile-v1", stamp.Purpose);
        Assert.Equal(stamp.Digest, current.Value.Stamp.Digest);
        var hash = RefreshTokenStore.Fingerprint(share.Group.Token);
        var cutoff = DateTimeOffset.UtcNow - FederationSync.CacheLifetime;
        var row = await receiver.Store.FindReplicaAsync(hash, cutoff, ct, publicOnly: true).ConfigureAwait(false);
        Assert.NotNull(row);
        Assert.NotNull(row.TransportProofs);
        var encoded = Base64Url.EncodeToString(hash);
        var body = receiver.Protection.Read(encoded, row.Body);
        Assert.NotNull(body);
        Assert.DoesNotContain("transportProofs", body, StringComparison.OrdinalIgnoreCase);
        var proofs = receiver.Protection.Read(encoded, row.TransportProofs);
        var items = JsonSerializer.Deserialize<FederationSignedMessage[]>(proofs!, FederationProtocol.Json);
        Assert.NotNull(items);
        Array.Reverse(items);
        var malformed = JsonSerializer.Serialize(items, FederationProtocol.Json);
        var protectedProofs = receiver.Protection.Protect(encoded, malformed);
        await receiver.Database.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE FederationPublicReplicas SET TransportProofs = {protectedProofs}", ct).ConfigureAwait(false);
        var rejected = await LinkedProfileAccess.CurrentMemberAsync(first.Pass, scopes, clock, ct).ConfigureAwait(false);
        Assert.Null(rejected);
        var unchanged = await LinkedProfileAccess.ReadAsync(first.Pass, http, receiver.Store, signer, receiver.Protection,
            receiver, NullLoggerFactory.Instance, clock, ct).ConfigureAwait(false);
        Assert.IsAssignableFrom<IValueHttpResult>(unchanged);
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("disabled")]
    [InlineData("withdrawn")]
    [InlineData("sending")]
    [InlineData("sending-paused")]
    [InlineData("component")]
    [InlineData("direction")]
    public async Task ProfileChangeChecksPermissionsAgainWhenWoken(string cause)
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", "subscriptions");
        using var receiver = new Node("receiver", "subscriptions");
        var direction = cause == "sending-paused" ? "both" : "send";
        var share = await ShareSubscriptionInDirectionAsync(source, receiver, direction, ct).ConfigureAwait(false);
        using var services = share.Services;
        using var watches = WatchServices(receiver);
        var scopes = watches.GetRequiredService<IServiceScopeFactory>();
        var first = await ProfileTicketAsync(share, share.First, ct).ConfigureAwait(false);
        var http = ProfileRequest(first.Baseline);
        var current = DateTimeOffset.UtcNow;
        var clock = new Clock(current);
        var changes = receiver.ProfileChanges;
        var firstWait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondWait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        http.Features.Set<ReleaseProfileSlot>(() =>
        {
            if (!firstWait.TrySetResult())
            {
                secondWait.TrySetResult();
            }
        });
        var listening = LinkedProfileChanges.WatchAsync(first.Pass, http, changes, scopes, clock, ct);
        await firstWait.Task.WaitAsync(WatchDeadline, ct).ConfigureAwait(false);
        await receiver.RefreshAsync(ct).ConfigureAwait(false);
        await secondWait.Task.WaitAsync(WatchDeadline, ct).ConfigureAwait(false);
        Assert.False(listening.IsCompleted);

        if (cause == "expired")
        {
            clock.Pass(FederationSync.CacheLifetime);
        }
        else if (cause == "disabled")
        {
            var state = await receiver.Store.FindExchangeAsync(source.Id, ct).ConfigureAwait(false);
            var disabled = await receiver.Store.SetEnabledAsync(source.Id, state!.Peer.PairedUtc, false, ct).ConfigureAwait(false);
            Assert.True(disabled);
        }
        else if (cause is "withdrawn" or "sending" or "sending-paused")
        {
            var changed = await source.UpdateAsync(role => cause == "withdrawn"
                ? role with { PublishToClients = false }
                : role with { SendCatalog = false }, ct).ConfigureAwait(false);
            Assert.True(changed);
            receiver.FailReplicas = true;
            await receiver.RefreshAsync(ct).ConfigureAwait(false);
            var fingerprint = RefreshTokenStore.Fingerprint(share.Group.Token);
            var cutoff = current - FederationSync.CacheLifetime;
            var stored = await receiver.Store.FindReplicaAsync(fingerprint, cutoff, ct, "subscriptions",
                publicOnly: true, source: source.Id).ConfigureAwait(false);
            if (cause != "sending")
            {
                Assert.NotNull(stored);
            }
            else
            {
                Assert.Null(stored);
            }

            var signer = watches.GetRequiredService<FederationSignatures>();
            var refused = await LinkedProfileAccess.ReadAsync(first.Pass, http, receiver.Store, signer, receiver.Protection,
                receiver, NullLoggerFactory.Instance, clock, ct).ConfigureAwait(false);
            Assert.IsType<NotFound>(refused);
        }
        else if (cause == "component")
        {
            receiver.Installed = [];
        }
        else
        {
            var changed = await receiver.UpdateAsync(role => role with { ReceiveEnabled = false }, ct).ConfigureAwait(false);
            Assert.True(changed);
        }

        if (cause is not ("withdrawn" or "sending" or "sending-paused"))
        {
            changes.Received(source.Id);
        }

        var result = await listening.WaitAsync(WatchDeadline, ct).ConfigureAwait(false);
        Assert.IsType<NotFound>(result);
        Assert.Equal(0, changes.Waiting);
        var forbidden = await LinkedProfileAccess.CurrentMemberAsync(first.Pass, scopes, clock, ct).ConfigureAwait(false);
        Assert.Null(forbidden);
    }

    [Fact]
    public async Task ProfileChangeRejectsForeignTicketsAndMalformedWatchRequests()
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", "subscriptions");
        using var receiver = new Node("receiver", "subscriptions");
        var share = await ShareSubscriptionAsync(source, receiver, ct).ConfigureAwait(false);
        using var services = share.Services;
        using var watches = WatchServices(receiver);
        var scopes = watches.GetRequiredService<IServiceScopeFactory>();
        var first = await ProfileTicketAsync(share, share.First, ct).ConfigureAwait(false);
        var bytes = Base64Url.DecodeFromChars(first.Pass.Payload);
        var pass = JsonSerializer.Deserialize<ProfilePass>(bytes, FederationProtocol.Json)!;
        var identity = await source.Store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        var zero = new string('0', 64);
        var http = ProfileRequest(zero);
        var changes = receiver.ProfileChanges;
        var clock = TimeProvider.System;
        var other = Guid.NewGuid();
        var tickets = new[]
        {
            pass with { Recipient = other },
            pass with { Vpn = 0 },
            pass with { ServerKey = "invalid" },
            pass with { Issuer = other },
            pass with { Member = share.Second.Id },
            pass with { Role = "amnezia" },
            pass with { Link = "other" },
            pass with { Subscription = zero },
            pass with { ClientKey = share.Second.PublicKey },
        };
        foreach (var ticket in tickets)
        {
            var invalid = FederationSignatures.SignDocument(identity, ticket);
            var response = await LinkedProfileChanges.WatchAsync(invalid, http, changes, scopes, clock, ct).ConfigureAwait(false);
            Assert.IsType<NotFound>(response);
            var rejected = await LinkedProfileAccess.CurrentMemberAsync(invalid, scopes, clock, ct).ConfigureAwait(false);
            Assert.Null(rejected);
        }

        var forged = first.Pass with { Signature = "forged" };
        var refused = await LinkedProfileChanges.WatchAsync(forged, http, changes, scopes, clock, ct).ConfigureAwait(false);
        Assert.IsType<NotFound>(refused);
        http.Request.Scheme = "http";
        var insecure = await LinkedProfileChanges.WatchAsync(first.Pass, http, changes, scopes, clock, ct).ConfigureAwait(false);
        Assert.IsType<NotFound>(insecure);
        http.Request.Scheme = "https";
        foreach (var tag in new[] { "", "*", "digest", zero, "W/\"digest\"" })
        {
            http.Request.Headers.IfNoneMatch = tag;
            var result = await LinkedProfileChanges.WatchAsync(first.Pass, http, changes, scopes, clock, ct).ConfigureAwait(false);
            Assert.IsType<NotFound>(result);
        }
    }

    [Fact]
    public async Task ProfileChangeIgnoresLocalRoutingAndFreshSignaturesUntilTimeout()
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", "subscriptions");
        using var receiver = new Node("receiver", "subscriptions");
        var share = await ShareSubscriptionAsync(source, receiver, ct).ConfigureAwait(false);
        using var services = share.Services;
        using var watches = WatchServices(receiver);
        var scopes = watches.GetRequiredService<IServiceScopeFactory>();
        var first = await ProfileTicketAsync(share, share.First, ct).ConfigureAwait(false);
        var clock = new WatchClock();
        var original = await LinkedProfileAccess.CurrentMemberAsync(first.Pass, scopes, clock, ct).ConfigureAwait(false);
        Assert.NotNull(original);
        var store = new RouteStore(source.Database);
        var route = new RouteRule { Name = "local", Clients = [share.First.Name], Action = RouteAction.Direct };
        var hosts = new TrafficRule { Name = "one-address", Targets = ["192.0.2.246/32"] };
        var added = await store.AddAsync(route, ct, hosts).ConfigureAwait(false);
        Assert.True(added.IsOk, added.Message);
        source.Changes.Publish("amnezia", "subscriptions");
        await DispatchAsync(source, ct).ConfigureAwait(false);
        await DispatchAsync(receiver, ct).ConfigureAwait(false);
        var read = await LinkedProfileAccess.CurrentMemberAsync(first.Pass, scopes, clock, ct).ConfigureAwait(false);
        Assert.NotNull(read);
        Assert.True(read.Value.Stamp.Revision > original.Value.Stamp.Revision);
        Assert.Equal(first.Baseline, read.Value.Stamp.Digest);
        var http = ProfileRequest(first.Baseline);
        var changes = receiver.ProfileChanges;
        var result = await LinkedProfileChanges.WatchAsync(first.Pass, http, changes, scopes, clock, ct).ConfigureAwait(false);
        Assert.IsType<NoContent>(result);
        var limit = TimeSpan.FromSeconds(25);
        var minimum = TimeSpan.FromSeconds(1);
        Assert.InRange(clock.Delay, minimum, limit);
    }

    [Fact]
    public async Task ProfileChangeCancellationReturnsBothSlots()
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new Node("source", "subscriptions");
        using var receiver = new Node("receiver", "subscriptions");
        var share = await ShareSubscriptionAsync(source, receiver, ct).ConfigureAwait(false);
        using var services = share.Services;
        using var watches = WatchServices(receiver);
        var scopes = watches.GetRequiredService<IServiceScopeFactory>();
        var first = await ProfileTicketAsync(share, share.First, ct).ConfigureAwait(false);
        var http = ProfileRequest(first.Baseline);
        var changes = receiver.ProfileChanges;
        var clock = TimeProvider.System;
        using var slots = new AnswerSlots(1);
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var listening = slots.AnswerAsync(() => LinkedProfileChanges.WatchAsync(first.Pass, http, changes, scopes, clock,
            pending.Token), pending.Token, http.Response);
        Assert.Equal(0, slots.Taken);
        Assert.Equal(1, changes.Waiting);
        var other = slots.AnswerAsync(() => Task.CompletedTask, ct);
        await other.WaitAsync(WatchDeadline, ct).ConfigureAwait(false);
        await pending.CancelAsync().ConfigureAwait(false);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => listening).ConfigureAwait(false);
        Assert.Equal(0, changes.Waiting);
        Assert.Equal(0, slots.Taken);
    }

    private sealed class WatchClock : TimeProvider
    {
        internal TimeSpan Delay { get; private set; }

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            Delay = dueTime;
            return base.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }
}
