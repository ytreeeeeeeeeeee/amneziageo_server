using System.Net;
using System.Text.Json;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record FederationExchangeAnswer(
    bool Enabled, DateTimeOffset? LastAttemptAt, DateTimeOffset? LastSuccessAt, string? Error, FederationCatalog[] Catalogs);

internal sealed record FederationSyncReply(int Status, FederationSignedMessage? Data = null);

internal sealed class FederationSync(
    FederationStore store, IFederationTransport transport, FederationSignatures signatures, IFederationCatalogSource catalogs,
    IFederationAvailability availability, TimeProvider time, ILogger<FederationSync> logger, FederationReplicaSync? replicas = null)
{
    internal static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(24);

    internal FederationPeerAnswer Answer(FederationExchangeState state)
    {
        var roles = Roles(state);
        var received = state.Credentials is not null && state.Error != "unauthorized"
            && state.ReceivedJson is { } json && state.LastSuccessAt >= time.GetUtcNow() - CacheLifetime
                ? ReadCatalogs(json, logger) : [];
        return new FederationPeerAnswer(state.Peer.Id, state.Peer.HttpsAddress, state.Peer.PairedUtc, roles,
            new FederationExchangeAnswer(state.Credentials is not null || state.Link.Status is "disabled" or "remote-disabled" or "revoked", state.LastAttemptAt, state.LastSuccessAt, state.Error,
                FilterReceived(state, received)), state.Policy)
        {
            Link = state.Link,
            Services = [.. roles.Select(role => ServiceResult(state, role.Role))],
        };
    }

    private static FederationServiceResult ServiceResult(FederationExchangeState state, string role)
    {
        var result = state.Services.SingleOrDefault(item => item.Role == role) ?? new FederationServiceResult(role);
        if (state.Policy.Roles.Any(item => item.Role == role && !item.SendCatalog && !item.ReceiveCatalog))
        {
            return result with { Error = null };
        }

        return state.Error is null ? result : result with { Error = state.Error };
    }

    internal async Task<FederationExchangeState?> CheckAndRefreshAsync(
        Guid serverId, FederationLinkCheck check, CancellationToken ct)
    {
        await check.CheckAsync(serverId, ct).ConfigureAwait(false);
        var state = await store.FindExchangeAsync(serverId, ct).ConfigureAwait(false);
        return state is { Credentials: not null, Link.Status: "online" or "unsupported" }
            ? await RefreshAsync(state, ct).ConfigureAwait(false) : state;
    }

    internal async Task<FederationExchangeState?> RefreshAsync(
        FederationExchangeState state, CancellationToken ct, bool scheduled = false)
    {
        if (state.Credentials is not { } link || scheduled && !state.Policy.AutomaticRefresh)
        {
            return state;
        }

        var started = time.GetUtcNow();
        var (error, consent, bound) = await ExchangeAsync(state, link, ct).ConfigureAwait(false);
        await store.RecordExchangeAttemptAsync(state.Peer.Id, link.LinkId, started, error, ct, state.Policy.Revision)
            .ConfigureAwait(false);
        if (error == "unauthorized" && replicas is not null)
        {
            await replicas.ClearAsync(state.Peer.Id, link.LinkId, started, ct, state.Policy.Revision).ConfigureAwait(false);
        }
        else if (error is null)
        {
            var incoming = state.Policy.Roles.Where(role => role.ReceiveReplicas).ToArray();
            var replicaAttempt = time.GetUtcNow();
            var manualSend = !scheduled && state.Policy.Roles.Any(role =>
                role.SendCatalog && FederationPeerPolicy.SupportsProfiles(state.Peer.RolesJson, role.Role));
            if ((incoming.Length > 0 || manualSend)
                && !await RefreshCopiesAsync(state, consent, bound, ct).ConfigureAwait(false) && incoming.Length > 0)
            {
                await store.RecordServicesAsync(state.Peer.Id, link.LinkId, state.Policy.Revision, null,
                    [.. incoming.Select(role => new FederationServiceResult(role.Role, Error: "replica-failed"))], ct, replicaAttempt)
                    .ConfigureAwait(false);
            }
        }

        return await store.FindExchangeAsync(state.Peer.Id, ct).ConfigureAwait(false);
    }

    private async Task<bool> RefreshCopiesAsync(
        FederationExchangeState state,
        string[]? consent,
        bool bound,
        CancellationToken ct)
    {
        try
        {
            return replicas is not null && await replicas.RefreshAsync(state, ct, consent, bound).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Replica exchange failed for {ServerId}", state.Peer.Id);
            return false;
        }
    }

    internal async Task<FederationSyncReply> AcceptAsync(FederationSignedMessage request, CancellationToken ct)
    {
        if (request.SenderId == Guid.Empty
            || await store.FindExchangeAsync(request.SenderId, ct).ConfigureAwait(false) is not { Credentials: { } link } state)
        {
            return new FederationSyncReply(StatusCodes.Status403Forbidden);
        }

        var localId = await store.GetIdentityAsync(ct).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var message = signatures.Verify(request, state, localId, now);
        var roles = Roles(state);
        if (message is not { ReplyTo: null } || !MatchesRoles(message.Catalogs, Incoming(roles)))
        {
            return new FederationSyncReply(StatusCodes.Status403Forbidden);
        }

        if (!await SaveAsync(state, link, message, now, ct).ConfigureAwait(false))
        {
            return new FederationSyncReply(StatusCodes.Status409Conflict);
        }

        var sent = await ReadOutgoingAsync(state, roles, ct).ConfigureAwait(false);
        var identity = await store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        var revision = await store.ReserveExchangeRevisionAsync(state.Peer.Id, link.LinkId, ct, state.Policy.Revision)
            .ConfigureAwait(false);
        if (revision == 0)
        {
            return new FederationSyncReply(StatusCodes.Status409Conflict);
        }

        await RecordCatalogsAsync(state, link, message, sent, now, ct).ConfigureAwait(false);
        var consent = replicas is null ? null : await replicas.AcceptOriginalsAsync(state, ct).ConfigureAwait(false);
        return new FederationSyncReply(StatusCodes.Status200OK,
            FederationSignatures.Sign(identity, state.Peer.Id, link.LinkId, revision, time.GetUtcNow(), sent,
                replyTo: message.Nonce, acceptOriginals: consent));
    }

    private async Task<(string? Error, string[]? Consent, bool Bound)> ExchangeAsync(
        FederationExchangeState state,
        FederationCredentials link,
        CancellationToken ct)
    {
        if (FederationProtocol.Address(state.Peer.HttpsAddress) is not { } address)
        {
            return ("invalid", null, false);
        }

        var roles = Roles(state);
        var sent = await ReadOutgoingAsync(state, roles, ct).ConfigureAwait(false);
        var identity = await store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        var revision = await store.ReserveExchangeRevisionAsync(state.Peer.Id, link.LinkId, ct, state.Policy.Revision)
            .ConfigureAwait(false);
        if (revision == 0)
        {
            return ("invalid", null, false);
        }

        var nonce = FederationSignatures.NewNonce();
        var request = FederationSignatures.Sign(identity, state.Peer.Id, link.LinkId, revision, time.GetUtcNow(), sent, nonce: nonce);
        var response = await transport.CallAsync<FederationSignedMessage>(address, "sync", null, request, ct,
            FederationProtocol.MaxSyncBytes).ConfigureAwait(false);
        if (response?.Status != HttpStatusCode.OK)
        {
            return (response?.Status switch
            {
                HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => "unauthorized",
                HttpStatusCode.Conflict or HttpStatusCode.BadRequest => "invalid",
                HttpStatusCode.NotFound or HttpStatusCode.ServiceUnavailable => "unavailable",
                _ => "unreachable",
            }, null, false);
        }

        var now = time.GetUtcNow();
        var received = signatures.Verify(response.Data, state, identity.ServerId, now);
        if (received is null || received.ReplyTo != nonce || !MatchesRoles(received.Catalogs, Incoming(roles)))
        {
            return ("invalid", null, false);
        }

        if (!await SaveAsync(state, link, received, now, ct).ConfigureAwait(false))
        {
            return ("invalid", null, false);
        }

        await RecordCatalogsAsync(state, link, received, sent, now, ct).ConfigureAwait(false);
        return (null, received.AcceptOriginals, response.TransportProofs);
    }

    private async Task RecordCatalogsAsync(FederationExchangeState state, FederationCredentials link,
        FederationMessage received, FederationCatalog[] sent, DateTimeOffset now, CancellationToken ct)
    {
        var installed = state.Policy.Roles.Any(role => role.ReceiveReplicas)
            ? await availability.ReadAsync(ct).ConfigureAwait(false) : [];
        var results = new List<FederationServiceResult>();
        foreach (var role in state.Policy.Roles)
        {
            var catalog = role.ReceiveCatalog ? received.Catalogs.SingleOrDefault(item => item.Role == role.Role)
                : sent.SingleOrDefault(item => item.Role == role.Role);
            if (!role.ReceiveCatalog && !role.SendCatalog)
            {
                results.Add(new FederationServiceResult(role.Role));
            }
            else if (catalog is not { Available: true } || role.ReceiveReplicas && !installed.Contains(role.Role, StringComparer.Ordinal))
            {
                results.Add(new FederationServiceResult(role.Role, Error: "service-unavailable"));
            }
            else
            {
                results.Add(new FederationServiceResult(role.Role, role.ReceiveReplicas ? null : now));
            }
        }

        await store.RecordServicesAsync(state.Peer.Id, link.LinkId, state.Policy.Revision, received.Revision, [.. results], ct)
            .ConfigureAwait(false);
    }

    private async Task<FederationCatalog[]> ReadOutgoingAsync(
        FederationExchangeState state, FederationRole[] roles, CancellationToken ct)
    {
        var installed = await availability.ReadAsync(ct).ConfigureAwait(false);
        var allowed = state.Policy.Roles.Where(role => role.SendCatalog && installed.Contains(role.Role, StringComparer.Ordinal))
            .ToDictionary(role => role.Role, StringComparer.Ordinal);
        var result = new List<FederationCatalog>();
        foreach (var role in Outgoing(roles))
        {
            try
            {
                if (allowed.TryGetValue(role, out var permission)
                    && await catalogs.ReadAsync([role], ct).ConfigureAwait(false) is [var catalog] && catalog.Role == role)
                {
                    result.Add(catalog with { PublishToClients = permission.PublishToClients && catalog.Available });
                    continue;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Could not read federation catalog for {Role}", role);
            }

            result.Add(new FederationCatalog(role, false, []));
        }

        return ForExchange([.. result]);
    }

    internal static FederationCatalog[] ForExchange(FederationCatalog[] catalogs)
    {
        var index = Array.FindIndex(catalogs, item => item.Role == "proxy");
        if (index >= 0)
        {
            var proxy = catalogs[index];
            var remaining = FederationSignatures.MaxPayloadBytes - 1024;
            if (proxy.PublishToClients)
            {
                remaining -= JsonSerializer.SerializeToUtf8Bytes(catalogs, FederationProtocol.Json).Length;
            }

            var items = proxy.Items.ToArray();
            for (var i = items.Length - 1; i >= 0; i--)
            {
                if (items[i].TargetHashes is { } targets && (!proxy.PublishToClients || remaining < 0))
                {
                    items[i] = items[i] with { TargetHashes = null };
                    remaining += JsonSerializer.SerializeToUtf8Bytes(targets, FederationProtocol.Json).Length;
                }
            }

            catalogs[index] = proxy with { Items = items };
        }

        return [.. catalogs.Select(item => item.PublishToClients && !item.LinkedOnly
            ? item : item with { PublishToClients = false, ServicePort = null, ServicePath = null })];
    }

    private static FederationCatalog[] FilterReceived(FederationExchangeState state, FederationCatalog[] received)
    {
        var allowed = state.Policy.Roles.Where(role => role.ReceiveCatalog).Select(role => role.Role).ToHashSet(StringComparer.Ordinal);
        return [.. received.Where(item => allowed.Contains(item.Role))];
    }

    internal static FederationCatalog[] ReadCatalogs(string json, ILogger logger)
    {
        try
        {
            var stored = JsonSerializer.Deserialize<FederationCatalog[]>(json, FederationProtocol.Json);
            return FederationCatalogContract.Valid(stored) ? stored! : [];
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Invalid stored federation catalog");
            return [];
        }
    }

    private async Task<bool> SaveAsync(
        FederationExchangeState state,
        FederationCredentials link,
        FederationMessage message,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var received = FilterReceived(state, message.Catalogs);
        var json = JsonSerializer.Serialize(received, FederationProtocol.Json);
        var saved = await store.ReceiveExchangeAsync(state.Peer.Id, link.LinkId, message.Revision,
            json, now, ct, state.Policy.Revision).ConfigureAwait(false);
        if (saved && received.Any(item => item.Role == "subscriptions" && (!item.Available || !item.PublishToClients)))
        {
            replicas?.PublicationWithdrawn(state.Peer.Id);
        }

        return saved;
    }

    internal static FederationRole[] Roles(FederationExchangeState state) =>
        [.. (JsonSerializer.Deserialize<FederationRole[]>(state.Peer.RolesJson, FederationProtocol.Json) ?? [])
            .Where(role => FederationProtocol.Known(role.Role))];

    private static IEnumerable<string> Outgoing(FederationRole[] roles) =>
        roles.Where(role => role.Direction is "send" or "both").Select(role => role.Role);

    private static IEnumerable<string> Incoming(FederationRole[] roles) =>
        roles.Where(role => role.Direction is "receive" or "both").Select(role => role.Role);

    internal static bool MatchesRoles(FederationCatalog[] sent, IEnumerable<string> expected) =>
        sent.Select(item => item.Role).Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal));
}
