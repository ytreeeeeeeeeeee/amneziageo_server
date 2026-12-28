using System.Buffers.Text;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.Mvc;

namespace AmneziaGeo.Server.Api.Federation;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FederationReplicaDocument(
    string TokenHash,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Body = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long[]? MemberIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Role = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FederationPublicProfile[]? PublicProfiles = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FederationSignedMessage[]? TransportProofs = null)
{
    [JsonIgnore]
    internal string DeliveryRole => Role ?? "subscriptions";

    [JsonIgnore]
    internal bool IsPublic => PublicProfiles is not null;

    [JsonIgnore]
    internal bool Extended => Role is not null || MemberIds is not null || IsPublic;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FederationReplicaMessage(
    int ReplicaVersion, Guid SenderId, Guid RecipientId, string LinkId, long Revision,
    DateTimeOffset SentAt, string Nonce, string? ReplyTo, FederationReplicaDocument[] Replicas,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? AcceptOriginals = null);

internal interface IFederationReplicaSource
{
    Task<FederationReplicaDocument[]> BuildAsync(FederationExchangeState state, int version, CancellationToken ct);
}

internal sealed class FederationReplicaSync
{
    private readonly FederationStore _store;
    private readonly IFederationTransport _transport;
    private readonly FederationSignatures _signatures;
    private readonly IFederationReplicaSource _source;
    private readonly FederationReplicaProtection _protection;
    private readonly TimeProvider _time;
    private readonly ILogger<FederationReplicaSync> _logger;
    private readonly IFederationAvailability _availability;
    private readonly LinkedProfileChanges? _changes;

    /// <summary>
    /// ctor
    /// </summary>
    public FederationReplicaSync(
        FederationStore store,
        IFederationTransport transport,
        FederationSignatures signatures,
        IFederationReplicaSource source,
        FederationReplicaProtection protection,
        TimeProvider time,
        ILogger<FederationReplicaSync> logger,
        IFederationAvailability availability,
        LinkedProfileChanges? changes = null)
    {
        _store = store;
        _transport = transport;
        _signatures = signatures;
        _source = source;
        _protection = protection;
        _time = time;
        _logger = logger;
        _availability = availability;
        _changes = changes;
    }

    internal static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(24);
    internal const int LegacyVersion = 1;
    internal const int ExpandedVersion = 2;
    internal const int PublicVersion = 3;
    internal const int BoundVersion = 4;
    internal const string VersionHeader = "AmneziaGeo-Replica-Version";
    internal const int MaxBodyBytes = 2 * 1024 * 1024;
    internal const int MaxBoundBodyBytes = 4 * 1024 * 1024;
    internal const int MaxDocumentBytes = 128 * 1024;
    private const int MaxPayloadBytes = (MaxBodyBytes - 512) / 4 * 3;
    private const int MaxBoundPayloadBytes = (MaxBoundBodyBytes - 512) / 4 * 3;

    internal static bool SupportsPublic(int version) => version is PublicVersion or BoundVersion;

    internal async Task<string[]?> AcceptOriginalsAsync(FederationExchangeState state, CancellationToken ct)
    {
        var own = state.Policy.Roles.Where(role => role.Own && role.ReceiveReplicas).Select(role => role.Role).ToArray();
        if (own.Length == 0)
        {
            return null;
        }

        var installed = await _availability.ReadAsync(ct).ConfigureAwait(false);
        var roles = own.Intersect(installed, StringComparer.Ordinal).ToArray();
        return roles.Length == 0 ? null : roles;
    }

    internal async Task<bool> RefreshAsync(
        FederationExchangeState state,
        CancellationToken ct,
        string[]? consent,
        bool bound = false)
    {
        if (state.Credentials is not { } link || !Supports(state, PublicVersion)
            || FederationProtocol.Address(state.Peer.HttpsAddress) is not { } address)
        {
            return false;
        }

        var version = bound && FederationPeerPolicy.SupportsProfiles(state.Peer.RolesJson, "subscriptions")
            ? BoundVersion : PublicVersion;
        var status = await RefreshAsync(state, link, address, version, ct, consent).ConfigureAwait(false);
        if (version == BoundVersion && status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            status = await RefreshAsync(state, link, address, PublicVersion, ct, consent).ConfigureAwait(false);
        }

        if (status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
        {
            status = await RefreshAsync(state, link, address, ExpandedVersion, ct).ConfigureAwait(false);
            if (status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed && Supports(state, LegacyVersion))
            {
                status = await RefreshAsync(state, link, address, LegacyVersion, ct).ConfigureAwait(false);
            }
        }

        return status == HttpStatusCode.OK;
    }

    private async Task<HttpStatusCode?> RefreshAsync(
        FederationExchangeState state, FederationCredentials link, Uri address, int version, CancellationToken ct, string[]? consent = null)
    {
        var started = _time.GetUtcNow();
        var nonce = FederationSignatures.NewNonce();
        var request = await PrepareAsync(state, link, version, nonce, null, ct, consent).ConfigureAwait(false);
        if (request is null)
        {
            return null;
        }

        var endpoint = version switch
        {
            LegacyVersion => "replicate",
            ExpandedVersion => "replicate-v2",
            BoundVersion => "replicate-v4",
            _ => "replicate-v3",
        };
        var limit = version == BoundVersion ? MaxBoundBodyBytes : MaxBodyBytes;
        var reply = await _transport.CallAsync<FederationSignedMessage>(address, endpoint, null, request, ct, limit)
            .ConfigureAwait(false);
        if (reply?.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            await ClearAsync(state.Peer.Id, link.LinkId, started, ct, state.Policy.Revision).ConfigureAwait(false);
        }

        if (reply?.Status == HttpStatusCode.OK)
        {
            var localId = await _store.GetIdentityAsync(ct).ConfigureAwait(false);
            var now = _time.GetUtcNow();
            var message = Verify(reply.Data, state, link, version, localId, nonce, now);
            if (message is null || !await SaveAsync(state, link, message, ct).ConfigureAwait(false))
            {
                return HttpStatusCode.Conflict;
            }
        }

        return reply?.Status;
    }

    internal async Task<FederationSyncReply> AcceptAsync(
        FederationSignedMessage request, CancellationToken ct, int version = LegacyVersion)
    {
        if (request.SenderId == Guid.Empty
            || await _store.FindExchangeAsync(request.SenderId, ct).ConfigureAwait(false) is not { Credentials: { } link } state
            || !Supports(state, version))
        {
            return new FederationSyncReply(StatusCodes.Status403Forbidden);
        }

        var localId = await _store.GetIdentityAsync(ct).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        if (Verify(request, state, link, version, localId, null, now) is not { } message)
        {
            return new FederationSyncReply(StatusCodes.Status403Forbidden);
        }

        if (!await SaveAsync(state, link, message, ct).ConfigureAwait(false))
        {
            return new FederationSyncReply(StatusCodes.Status409Conflict);
        }

        var nonce = FederationSignatures.NewNonce();
        var reply = await PrepareAsync(state, link, version, nonce, message.Nonce, ct, message.AcceptOriginals)
            .ConfigureAwait(false);
        return reply is null
            ? new FederationSyncReply(StatusCodes.Status503ServiceUnavailable)
            : new FederationSyncReply(StatusCodes.Status200OK, reply);
    }

    internal Task PruneAsync(CancellationToken ct)
    {
        var cutoff = _time.GetUtcNow() - CacheLifetime;
        return _store.PruneReplicasAsync(cutoff, ct);
    }

    internal void PublicationWithdrawn(Guid peerId) => _changes?.Recheck(peerId);

    internal async Task ClearAsync(
        Guid peerId,
        string linkId,
        DateTimeOffset attempt,
        CancellationToken ct,
        long policyRevision)
    {
        await _store.ClearReplicasAsync(peerId, linkId, attempt, ct, policyRevision).ConfigureAwait(false);
        _changes?.Recheck(peerId);
    }

    private async Task<FederationSignedMessage?> PrepareAsync(FederationExchangeState state, FederationCredentials link,
        int version, string nonce, string? replyTo, CancellationToken ct, string[]? consent)
    {
        var revision = await _store.ReserveReplicaRevisionAsync(state.Peer.Id, link.LinkId, ct, state.Policy.Revision)
            .ConfigureAwait(false);
        if (revision == 0)
        {
            return null;
        }

        var installed = await _availability.ReadAsync(ct).ConfigureAwait(false);
        var accepted = SupportsPublic(version) ? consent : null;
        var outgoing = ForDelivery(state, installed, accepted);
        var documents = outgoing.Policy.Roles.Length == 0 ? [] : await BuildAsync(outgoing, version, ct).ConfigureAwait(false);
        if (documents is null)
        {
            return null;
        }

        var identity = await _store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        var currentLink = await _store.FindExchangeAsync(state.Peer.Id, ct).ConfigureAwait(false);
        if (currentLink?.Credentials?.LinkId != link.LinkId || currentLink.Policy.Revision != state.Policy.Revision)
        {
            return null;
        }

        if (!ValidDocuments(documents, version)
            || documents.Any(item => item.IsPublic
                ? !CanSendPublic(outgoing, item.DeliveryRole)
                : !CanSendOriginals(outgoing, item.DeliveryRole)))
        {
            _logger.LogWarning("Invalid federation replica snapshot for {ServerId}", state.Peer.Id);
            return null;
        }

        var accept = SupportsPublic(version) && replyTo is null
            ? await AcceptOriginalsAsync(state, ct).ConfigureAwait(false) : null;
        var sentAt = _time.GetUtcNow();
        var message = new FederationReplicaMessage(version, identity.ServerId, state.Peer.Id, link.LinkId, revision,
            sentAt, nonce, replyTo, documents, accept);
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, FederationProtocol.Json);
        if (FitsSnapshot(message, payload.Length))
        {
            return FederationSignatures.SignBytes(identity, payload);
        }

        _logger.LogWarning("Federation replica snapshot exceeds the exchange limit for {ServerId}", state.Peer.Id);
        return null;
    }

    private async Task<FederationReplicaDocument[]?> BuildAsync(
        FederationExchangeState state, int version, CancellationToken ct)
    {
        try
        {
            return await _source.BuildAsync(state, version, ct).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            _logger.LogWarning(ex, "Could not prepare federation replica snapshot for {ServerId}", state.Peer.Id);
            return null;
        }
    }

    internal static bool FitsSnapshot(FederationReplicaMessage message, int bytes)
    {
        if (bytes <= MaxPayloadBytes)
        {
            return true;
        }

        if (message.ReplicaVersion != BoundVersion || bytes > MaxBoundPayloadBytes
            || !message.Replicas.Any(replica => replica.TransportProofs is not null))
        {
            return false;
        }

        var original = message with
        {
            Replicas = [.. message.Replicas.Select(replica => replica with { TransportProofs = null })],
        };
        var body = JsonSerializer.SerializeToUtf8Bytes(original, FederationProtocol.Json);
        return body.Length <= MaxPayloadBytes;
    }

    internal FederationReplicaMessage? Verify(
        FederationSignedMessage? signed,
        FederationExchangeState state,
        FederationCredentials link,
        int version,
        Guid localId,
        string? replyTo,
        DateTimeOffset now)
    {
        var limit = version == BoundVersion ? MaxBoundPayloadBytes : MaxPayloadBytes;
        var message = _signatures.VerifyDocument<FederationReplicaMessage>(signed, state, limit);
        var bytes = (signed?.Payload?.Length ?? 0) * 3 / 4;
        return message is { Revision: > 0 } && message.ReplicaVersion == version && message.SenderId == state.Peer.Id
            && message.RecipientId == localId && message.LinkId == link.LinkId && message.ReplyTo == replyTo
            && FederationSignatures.Fresh(message.SentAt, now) && FederationSignatures.ValidNonce(message.Nonce)
            && ValidDocuments(message.Replicas, version) && FitsSnapshot(message, bytes)
            && FederationSignatures.ValidAcceptance(message.AcceptOriginals)
            && message.Replicas.All(item => Direction(state, item.DeliveryRole) is ("receive" or "both")
                && FederationPeerPolicy.SupportsProfiles(state.Peer.RolesJson, item.DeliveryRole)
                && (item.IsPublic ? ValidProofs(item, state, now)
                    : SupportsPublic(version) && state.Policy.Roles.Any(role =>
                        role.Role == item.DeliveryRole && role.Own && role.ReceiveReplicas))) ? message : null;
    }

    private bool ValidProofs(
        FederationReplicaDocument item,
        FederationExchangeState state,
        DateTimeOffset now)
    {
        var profiles = item.PublicProfiles!;
        for (var index = 0; index < profiles.Length; index++)
        {
            var profile = profiles[index];
            if (profile.Proof is null)
            {
                continue;
            }

            var stamp = LinkedProfileAccess.VerifiedStamp(profile, item.DeliveryRole, state, _signatures, now);
            if (stamp is null || item.TransportProofs is { } proofs
                && LinkedProfileAccess.VerifiedBinding(proofs[index], stamp, state, _signatures) is null)
            {
                return false;
            }
        }

        return true;
    }

    private FederationReplica Protect(FederationReplicaDocument item)
    {
        var hash = Base64Url.DecodeFromChars(item.TokenHash);
        var bindings = default(string);
        if (item.TransportProofs is { } proofs)
        {
            var value = JsonSerializer.Serialize(proofs, FederationProtocol.Json);
            bindings = _protection.Protect(item.TokenHash, value);
            item = item with { TransportProofs = null };
        }

        var text = item.Extended ? JsonSerializer.Serialize(item, FederationProtocol.Json) : item.Body!;
        var body = _protection.Protect(item.TokenHash, text);
        var count = item.PublicProfiles?.Length ?? item.MemberIds?.Length ?? 1;
        return new FederationReplica(hash, body, item.DeliveryRole, item.Extended, item.IsPublic, count, bindings);
    }

    private async Task<bool> SaveAsync(
        FederationExchangeState state,
        FederationCredentials link,
        FederationReplicaMessage message,
        CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var installed = await _availability.ReadAsync(ct).ConfigureAwait(false);
        var allowed = state.Policy.Roles.Where(role => role.ReceiveReplicas && installed.Contains(role.Role, StringComparer.Ordinal))
            .Select(role => role.Role).ToHashSet(StringComparer.Ordinal);
        var replicas = message.Replicas.Where(item => allowed.Contains(item.DeliveryRole)).Select(Protect).ToArray();
        var current = SupportsPublic(message.ReplicaVersion);
        var extended = message.ReplicaVersion >= ExpandedVersion;
        var roles = allowed.ToArray();
        var received = await _store.ReceiveReplicasAsync(state.Peer.Id, link.LinkId, message.Revision, now, replicas, ct,
            extended: extended, policyRevision: state.Policy.Revision, publicVersion: current, receivedRoles: roles)
            .ConfigureAwait(false);
        if (received && current && allowed.Contains("subscriptions"))
        {
            _changes?.Received(state.Peer.Id);
        }

        return received;
    }

    internal static string? Direction(FederationExchangeState state, string role = "subscriptions") =>
        (JsonSerializer.Deserialize<FederationRole[]>(state.Peer.RolesJson, FederationProtocol.Json) ?? [])
            .FirstOrDefault(item => item.Role == role)?.Direction;

    internal static FederationExchangeState ForDelivery(FederationExchangeState state, string[] installed, string[]? consent) =>
        state with
        {
            Policy = state.Policy with
            {
                Roles = [.. state.Policy.Roles.Where(role => role.SendCatalog && installed.Contains(role.Role, StringComparer.Ordinal)
                    && FederationPeerPolicy.SupportsProfiles(state.Peer.RolesJson, role.Role))
                    .Select(role => role with { Own = role.Own && consent?.Contains(role.Role, StringComparer.Ordinal) == true })],
            },
        };

    internal static bool CanSendPublic(FederationExchangeState state, string role) =>
        FederationPeerPolicy.SupportsProfiles(state.Peer.RolesJson, role) && Direction(state, role) is ("send" or "both")
        && state.Policy.Roles.Any(item => item.Role == role && item.SendCatalog);

    internal static bool CanSendOriginals(FederationExchangeState state, string role) =>
        CanSendPublic(state, role) && state.Policy.Roles.Any(item => item.Role == role && item.Own);

    private static bool Supports(FederationExchangeState state, int version) =>
        FederationPeerPolicy.SupportsProfiles(state.Peer.RolesJson, "subscriptions")
        || SupportsPublic(version) && FederationPeerPolicy.SupportsProfiles(state.Peer.RolesJson, "amnezia");

    internal static bool ValidDocuments(FederationReplicaDocument[]? documents, int version = LegacyVersion) =>
        documents is { Length: <= FederationStore.MaxReplicaGrants * 2 }
        && documents.All(item => item is not null && ValidHash(item.TokenHash) && ValidDocument(item, version))
        && documents.GroupBy(item => item.DeliveryRole).All(role => role.Count() <= FederationStore.MaxReplicaGrants)
        && documents.Select(item => item.TokenHash).Distinct(StringComparer.Ordinal).Count() == documents.Length;

    private static bool ValidDocument(FederationReplicaDocument document, int version) =>
        document.IsPublic ? SupportsPublic(version) && ValidPublicDocument(document) && ValidBindings(document, version)
        : document.TransportProofs is null && (!document.Extended || version >= ExpandedVersion)
            && (document.Role is null || (document.Role == "amnezia" && document.MemberIds is not null))
            && FederationReplicaFormat.Links(document.Body, document.MemberIds) is not null;

    private static bool ValidBindings(FederationReplicaDocument document, int version)
    {
        var profiles = document.PublicProfiles!;
        if (version != BoundVersion || document.DeliveryRole != "subscriptions" || profiles.All(profile => profile.Proof is null))
        {
            return document.TransportProofs is null;
        }

        return document.TransportProofs is { } proofs && proofs.Length == profiles.Length
            && proofs.All(proof => proof is not null) && profiles.All(profile => profile.Proof is not null);
    }

    internal static bool ValidPublicDocument(FederationReplicaDocument document) =>
        document is { Body: null, MemberIds: null, Role: null or "amnezia",
            PublicProfiles: { Length: > 0 and <= FederationStore.MaxReplicaMembers } profiles }
        && profiles.All(profile => profile is not null && profile.Valid())
        && profiles.Select(profile => profile.MemberId).Distinct().Count() == profiles.Length
        && JsonSerializer.SerializeToUtf8Bytes(profiles, FederationProtocol.Json).Length <= MaxDocumentBytes;

    private static bool ValidHash(string input) =>
        FederationProtocol.ValidToken(input) && Base64Url.IsValid(input)
        && Base64Url.EncodeToString(Base64Url.DecodeFromChars(input)) == input;
}

internal static class FederationReplicaEndpoints
{
    internal static void MapFederationReplicas(this IEndpointRouteBuilder routes)
    {
        routes.MapLinkedProfiles();
        routes.MapPost("/api/federation/exchange/replicate", AcceptLegacyAsync)
            .WithMetadata(new RequestSizeLimitAttribute(FederationReplicaSync.MaxBodyBytes));
        routes.MapPost("/api/federation/exchange/replicate-v2", AcceptExpandedAsync)
            .WithMetadata(new RequestSizeLimitAttribute(FederationReplicaSync.MaxBodyBytes));
        var boundLimit = new RequestSizeLimitAttribute(FederationReplicaSync.MaxBoundBodyBytes);
        routes.MapPost("/api/federation/exchange/replicate-v4", AcceptBoundAsync).WithMetadata(boundLimit);
        routes.MapPost("/api/federation/exchange/replicate-v3", AcceptPublicAsync)
            .WithMetadata(new RequestSizeLimitAttribute(FederationReplicaSync.MaxBodyBytes));
    }

    private static Task<IResult> AcceptLegacyAsync(
        FederationSignedMessage request, HttpContext http, FederationReplicaSync sync, CancellationToken ct) =>
        AcceptAsync(request, http, sync, FederationReplicaSync.LegacyVersion, ct);

    private static Task<IResult> AcceptExpandedAsync(
        FederationSignedMessage request, HttpContext http, FederationReplicaSync sync, CancellationToken ct) =>
        AcceptAsync(request, http, sync, FederationReplicaSync.ExpandedVersion, ct);

    private static Task<IResult> AcceptBoundAsync(
        FederationSignedMessage request,
        HttpContext http,
        FederationReplicaSync sync,
        CancellationToken ct) =>
        AcceptAsync(request, http, sync, FederationReplicaSync.BoundVersion, ct);

    private static Task<IResult> AcceptPublicAsync(
        FederationSignedMessage request, HttpContext http, FederationReplicaSync sync, CancellationToken ct) =>
        AcceptAsync(request, http, sync, FederationReplicaSync.PublicVersion, ct);

    private static async Task<IResult> AcceptAsync(
        FederationSignedMessage request, HttpContext http, FederationReplicaSync sync, int version, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!http.Request.IsHttps)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var reply = await sync.AcceptAsync(request, ct, version).ConfigureAwait(false);
        return reply.Data is { } data ? Results.Ok(data) : Results.StatusCode(reply.Status);
    }
}
