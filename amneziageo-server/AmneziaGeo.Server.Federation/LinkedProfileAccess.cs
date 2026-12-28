using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.Mvc;

namespace AmneziaGeo.Server.Api.Federation;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProfilePass(string Purpose, Guid Issuer, Guid Recipient, string Link, string Role, string Grant,
    string Subscription, long Member, long Vpn, string ClientKey, string ServerKey, long Expires, string Address);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProfileStamp(string Purpose, Guid Issuer, string Subscription, long Member, long Vpn,
    long Revision, string Role, string Digest, string Binding);

internal static class LinkedProfileAccess
{
    internal const string Path = "api/federation/public/member";
    internal const string ChangesPath = "/" + Path + "/changes";
    internal const string CurrentPath = "/" + Path + "/current";
    internal const string Purpose = "profile-read-v1";

    internal static string Subscription(Guid issuer, string subscription) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"subscription-v1:{issuer:D}:{subscription}")));

    internal static string Digest(FederationPublicProfile profile) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(profile, FederationProtocol.Json)));

    internal static FederationPublicProfile Sign(
        FederationSigningIdentity identity,
        string role,
        ServerConfig endpoint,
        TunnelClient client,
        FederationPublicProfile profile,
        long revision,
        List<FederationSignedMessage>? transport = null)
    {
        var bind = transport is not null;
        var (stamp, bound) = Stamps(identity.ServerId, role, endpoint, client, profile, revision, bind);
        if (bound is not null)
        {
            var signed = FederationSignatures.SignDocument(identity, bound);
            transport!.Add(signed);
        }

        return profile with { Proof = FederationSignatures.SignDocument(identity, stamp) };
    }

    internal static ProfileStamp Stamp(
        Guid issuer,
        string role,
        ServerConfig endpoint,
        TunnelClient client,
        FederationPublicProfile profile,
        long revision) =>
        Stamps(issuer, role, endpoint, client, profile, revision, false).Stamp;

    private static (ProfileStamp Stamp, ProfileStamp? Bound) Stamps(
        Guid issuer,
        string role,
        ServerConfig endpoint,
        TunnelClient client,
        FederationPublicProfile profile,
        long revision,
        bool bind)
    {
        var digest = Digest(profile);
        var subscription = Subscription(issuer, client.SubscriptionId);
        var psk = ClientText.Preshared(endpoint, client);
        var shared = PeerToken.Shared(endpoint.PrivateKey, client.PublicKey);
        try
        {
            var keys = "profile-keys-v1:" + psk;
            var binding = Binding(shared, keys);
            var stamp = new ProfileStamp("profile-v1", issuer, subscription, client.Id, endpoint.Id, revision, role, digest, binding);
            if (!bind)
            {
                return (stamp, null);
            }

            var fields = ClientText.ObfuscationFields(endpoint.Obfuscation);
            var entries = fields.Select(pair => pair.Key.ToLowerInvariant() + "=" + pair.Value.Trim()).Order(StringComparer.Ordinal);
            var parameters = string.Join("\n", entries);
            var transport = "profile-keys-v2:" + psk + "\n" + parameters;
            var bound = stamp with { Purpose = "profile-v2", Binding = Binding(shared, transport) };
            return (stamp, bound);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
        }
    }

    private static string Binding(byte[] shared, string text)
    {
        var payload = Encoding.UTF8.GetBytes(text);
        try
        {
            var hash = HMACSHA256.HashData(shared, payload);
            return Convert.ToHexStringLower(hash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
        }
    }

    internal static ProfileStamp? VerifiedBinding(
        FederationSignedMessage proof,
        ProfileStamp stamp,
        FederationExchangeState state,
        FederationSignatures signatures)
    {
        var bound = signatures.VerifyDocument<ProfileStamp>(proof, state, 2048);
        return bound is { Purpose: "profile-v2", Role: "subscriptions" }
            && FederationCatalogContract.FileDigest(bound.Binding)
            && bound == stamp with { Purpose = "profile-v2", Binding = bound.Binding } ? bound : null;
    }

    internal static bool ValidProof(FederationPublicProfile profile, string role, FederationExchangeState state,
        FederationSignatures signatures, DateTimeOffset now) =>
        VerifiedStamp(profile, role, state, signatures, now) is not null;

    internal static ProfileStamp? VerifiedStamp(FederationPublicProfile profile, string role, FederationExchangeState state,
        FederationSignatures signatures, DateTimeOffset now) =>
        signatures.VerifyDocument<ProfileStamp>(profile.Proof, state, 2048) is { Purpose: "profile-v1", Vpn: > 0 } stamp
        && stamp.Issuer == state.Peer.Id && stamp.Role == role && stamp.Member == profile.MemberId
        && stamp.Revision >= (now - FederationSync.CacheLifetime).UtcTicks
        && stamp.Revision <= (now + FederationSignatures.MessageLifetime).UtcTicks
        && FederationCatalogContract.FileDigest(stamp.Subscription) && FederationCatalogContract.FileDigest(stamp.Binding)
        && stamp.Digest == Digest(profile with { Proof = null }) ? stamp : null;

    internal static void MapLinkedProfiles(this IEndpointRouteBuilder routes)
    {
        var limit = new RequestSizeLimitAttribute(4096);
        var path = "/" + Path;
        routes.MapPost(path, ReadAsync).WithMetadata(limit);
        routes.MapPost(CurrentPath, CurrentAsync).WithMetadata(limit);
        routes.MapPost(ChangesPath, LinkedProfileChanges.WatchAsync).WithMetadata(limit);
    }

    private static async Task<IResult> CurrentAsync(
        FederationSignedMessage request,
        HttpContext http,
        IServiceScopeFactory scopes,
        TimeProvider time,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!http.Request.IsHttps)
        {
            return Results.NotFound();
        }

        var current = await CurrentMemberAsync(request, scopes, time, ct).ConfigureAwait(false);
        return current is { } member ? Results.Json(member.Profile, FederationProtocol.Json) : Results.NotFound();
    }

    internal static async Task<IResult> ReadAsync(
        FederationSignedMessage request,
        HttpContext http,
        FederationStore store,
        FederationSignatures signatures,
        FederationReplicaProtection protection,
        IFederationAvailability available,
        ILoggerFactory logs,
        TimeProvider time,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!http.Request.IsHttps)
        {
            return Results.NotFound();
        }

        var logger = logs.CreateLogger("LinkedProfiles");
        var result = await AuthorizeAsync(request, store, signatures, protection, available, logger, time, false, ct)
            .ConfigureAwait(false);
        return result is { } member ? Results.Json(member.Profile, FederationProtocol.Json) : Results.NotFound();
    }

    internal static async Task<(FederationPublicProfile Profile, ProfileStamp Stamp, long Expires)?> CurrentMemberAsync(
        FederationSignedMessage request,
        IServiceScopeFactory scopes,
        TimeProvider time,
        CancellationToken ct)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;
            var store = services.GetRequiredService<FederationStore>();
            var signatures = services.GetRequiredService<FederationSignatures>();
            var protection = services.GetRequiredService<FederationReplicaProtection>();
            var available = services.GetRequiredService<IFederationAvailability>();
            var logger = services.GetRequiredService<ILogger<LinkedProfileChanges>>();
            return await AuthorizeAsync(request, store, signatures, protection, available, logger, time, true, ct)
                .ConfigureAwait(false);
        }
    }

    private static async Task<(FederationPublicProfile Profile, ProfileStamp Stamp, long Expires)?> AuthorizeAsync(
        FederationSignedMessage request,
        FederationStore store,
        FederationSignatures signatures,
        FederationReplicaProtection protection,
        IFederationAvailability available,
        ILogger logger,
        TimeProvider time,
        bool currentSubscription,
        CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var cutoff = now - FederationReplicaSync.CacheLifetime;
        var state = await store.FindExchangeAsync(request.SenderId, ct).ConfigureAwait(false);
        if (state?.Credentials is not { } link || state.Error == "unauthorized"
            || signatures.VerifyDocument<ProfilePass>(request, state, 2048) is not { Purpose: Purpose } pass
            || pass.Issuer != request.SenderId || pass.Link != link.LinkId || pass.Vpn <= 0
            || !Curve25519.IsKey(pass.ServerKey)
            || pass.Expires <= now.UtcTicks || pass.Expires > (now + FederationSync.CacheLifetime + FederationSignatures.MessageLifetime).UtcTicks
            || pass.Role is not ("subscriptions" or "amnezia") || currentSubscription && pass.Role != "subscriptions"
            || !FederationProtocol.ValidToken(pass.Grant) || !Base64Url.IsValid(pass.Grant)
            || FederationReplicaSync.Direction(state, pass.Role) is not ("receive" or "both")
            || !state.Policy.Roles.Any(item => item.Role == pass.Role && item.ReceiveReplicas && item.ServeReplicas)
            || pass.Role == "subscriptions" && !Published(state, logger, cutoff)
            || pass.Recipient != await store.GetIdentityAsync(ct).ConfigureAwait(false)
            || !await available.HasAsync(pass.Role, ct).ConfigureAwait(false))
        {
            return null;
        }

        var grant = Base64Url.DecodeFromChars(pass.Grant);
        var replica = await store.FindReplicaAsync(grant, cutoff, ct, pass.Role, publicOnly: true,
            source: pass.Issuer, linkId: pass.Link).ConfigureAwait(false);
        now = time.GetUtcNow();
        if (replica is null || pass.Expires <= now.UtcTicks
            || FederationReplicaDelivery.ReadCached(replica, protection, logger) is not { } document
            || !FederationReplicaSync.ValidPublicDocument(document)
            || document.PublicProfiles!.SingleOrDefault(item => item.MemberId == pass.Member) is not { Proof: not null } profile
            || profile.ClientPublicKey != pass.ClientKey
            || VerifiedStamp(profile, pass.Role, state, signatures, now) is not { } stamp
            || stamp.Subscription != pass.Subscription)
        {
            return null;
        }

        if (currentSubscription && replica.TransportProofs is { } stored)
        {
            var profiles = document.PublicProfiles!;
            var index = Array.IndexOf(profiles, profile);
            if (protection.Read(document.TokenHash, stored) is not { } json
                || ReadProofs(json, logger) is not { } proofs || proofs.Length != profiles.Length
                || proofs[index] is not { } proof || VerifiedBinding(proof, stamp, state, signatures) is not { } bound)
            {
                return null;
            }

            return (profile with { Proof = proof }, bound, pass.Expires);
        }

        return profile.ServerPublicKey == pass.ServerKey && stamp.Vpn == pass.Vpn
            ? (profile, stamp, pass.Expires) : null;
    }

    private static FederationSignedMessage[]? ReadProofs(string json, ILogger logger)
    {
        try
        {
            return JsonSerializer.Deserialize<FederationSignedMessage[]>(json, FederationProtocol.Json);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Invalid stored federation transport proofs");
            return null;
        }
    }

    private static bool Published(FederationExchangeState state, ILogger logger, DateTimeOffset cutoff)
    {
        if (state.LastSuccessAt is not { } checkedAt || checkedAt < cutoff || state.ReceivedJson is not { } json)
        {
            return false;
        }

        var catalogs = FederationSync.ReadCatalogs(json, logger);
        return catalogs.Any(item => item.Role == "subscriptions" && item.Available && item.PublishToClients);
    }
}
