using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.Mvc;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record FederationFault(string Error, string Message);

internal sealed record FederationAction<T>(int Status, T? Data = null, FederationFault? Fault = null) where T : class
{
    internal static FederationAction<T> Ok(T data) => new(200, data);

    internal static FederationAction<T> Refuse(int status, string error, string message) =>
        new(status, Fault: new FederationFault(error, message));

    internal IResult Answer() => Data is not null ? Results.Ok(Data) : Results.Json(Fault, statusCode: Status);
}

internal sealed record FederationInvitationAnswer(string Invitation, DateTimeOffset ExpiresAt);

internal sealed record FederationInspectAnswer(string Address, Guid ServerId, DateTimeOffset ExpiresAt, FederationRole[] Roles);

internal sealed class FederationPairing(FederationStore store, IFederationAvailability available,
    IFederationTransport transport, FederationOperations operations, FederationSignatures signatures, FederationSync sync, TimeProvider time)
{
    private sealed record InvitationRole(string Role, string Direction, bool? Profiles = null, bool PublishToClients = false);

    internal async Task<FederationAction<FederationInvitationAnswer>> InviteAsync(FederationInvitationRequest request,
        CancellationToken ct, bool publishToClients = true)
    {
        if (FederationProtocol.Address(request.Address) is not { } address
            || FederationProtocol.Normalize(request.Roles) is not { } roles)
        {
            return Invalid<FederationInvitationAnswer>();
        }

        if (!await available.SupportsAsync(roles, ct).ConfigureAwait(false))
        {
            return UnavailableRole<FederationInvitationAnswer>();
        }

        var issuerId = await store.GetIdentityAsync(ct).ConfigureAwait(false);
        var expiresAt = time.GetUtcNow().AddMinutes(15);
        var scope = roles.Select(role => new InvitationRole(role.Role, role.Direction, role.Profiles, publishToClients));
        var token = await store.CreateInvitationAsync(JsonSerializer.Serialize(scope, FederationProtocol.Json), expiresAt, ct)
            .ConfigureAwait(false);
        var invitation = FederationProtocol.Encode(new FederationInvitationLink(1, issuerId, address.AbsoluteUri, token));
        return FederationAction<FederationInvitationAnswer>.Ok(new FederationInvitationAnswer(invitation, expiresAt));
    }

    internal async Task<FederationAction<FederationInspectAnswer>> InspectAsync(FederationInspectRequest request, CancellationToken ct)
    {
        if (FederationProtocol.Decode(request.Invitation) is not { } link
            || link.ServerId == await store.GetIdentityAsync(ct).ConfigureAwait(false))
        {
            return InvalidInvitation<FederationInspectAnswer>();
        }

        var address = new Uri(link.Address);
        var reply = await transport.CallAsync<FederationOffer>(address, "inspect", link.Token, null, ct).ConfigureAwait(false);
        if (ReadOffer(link, reply, time.GetUtcNow()) is not { } offer)
        {
            return RemoteFailure<FederationInspectAnswer>(reply?.Status);
        }

        var installed = await available.ReadAsync(ct).ConfigureAwait(false);
        var roles = FederationProtocol.Offered(offer.Roles, installed);
        return roles.Length == 0 ? UnavailableRole<FederationInspectAnswer>()
            : FederationAction<FederationInspectAnswer>.Ok(new FederationInspectAnswer(
                address.AbsoluteUri, offer.ServerId, offer.ExpiresAt, roles));
    }

    internal async Task<FederationAction<FederationPeerAnswer>> PairAsync(FederationPairRequest request, CancellationToken ct,
        bool requireSigning = false, bool publishToClients = true)
    {
        if (FederationProtocol.Decode(request.Invitation) is not { } link
            || link.ServerId == await store.GetIdentityAsync(ct).ConfigureAwait(false))
        {
            return InvalidInvitation<FederationPeerAnswer>();
        }

        if (FederationProtocol.Address(request.Address) is not { } ownAddress
            || FederationProtocol.Normalize(request.Roles) is not { } roles)
        {
            return Invalid<FederationPeerAnswer>();
        }

        var installed = await available.ReadAsync(ct).ConfigureAwait(false);
        if (!FederationProtocol.Fits(roles, FederationProtocol.Offered(roles, installed)))
        {
            return UnavailableRole<FederationPeerAnswer>();
        }

        using var hold = operations.TryHold(link.ServerId);
        if (hold is null)
        {
            return Busy<FederationPeerAnswer>();
        }

        var address = new Uri(link.Address);
        var rolesJson = Write(FederationProtocol.Negotiate(roles, installed));
        if (await store.FindPeerAsync(link.ServerId, ct).ConfigureAwait(false) is { } existing
            && (existing.HttpsAddress != address.AbsoluteUri || existing.RolesJson != rolesJson))
        {
            return AlreadyPaired<FederationPeerAnswer>();
        }

        var reply = await transport.CallAsync<FederationOffer>(address, "inspect", link.Token, null, ct).ConfigureAwait(false);
        if (ReadOffer(link, reply, time.GetUtcNow()) is not { } offer)
        {
            return RemoteFailure<FederationPeerAnswer>(reply?.Status);
        }

        if (!FederationProtocol.Fits(roles, offer.Roles))
        {
            return FederationAction<FederationPeerAnswer>.Refuse(400, "federation-direction", "the requested roles exceed the invitation");
        }

        var identity = await store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        var accept = new FederationAcceptRequest(identity.ServerId, link.ServerId, ownAddress.AbsoluteUri,
            FederationProtocol.Invert(roles), FederationSignatures.PublicKey(identity),
            [.. installed.Intersect(roles.Select(role => role.Role), StringComparer.Ordinal)]);
        var receipt = await transport.CallAsync<FederationReceipt>(address, "accept", link.Token, accept, ct).ConfigureAwait(false);
        if (receipt?.Data?.ServerId != link.ServerId)
        {
            return RemoteFailure<FederationPeerAnswer>(receipt?.Status);
        }

        var credentials = ReadCredentials(receipt.Data.PublicKey, link.Token);
        if ((requireSigning || receipt.Data.PublicKey is not null) && credentials is null)
        {
            return RemoteFailure<FederationPeerAnswer>(null);
        }

        if (!await store.AddPeerAsync(link.ServerId, address.AbsoluteUri, rolesJson, time.GetUtcNow(), ct, credentials, publishToClients)
            .ConfigureAwait(false))
        {
            return AlreadyPaired<FederationPeerAnswer>();
        }

        var peer = await store.FindExchangeAsync(link.ServerId, ct).ConfigureAwait(false);
        return peer is null ? AlreadyPaired<FederationPeerAnswer>() : FederationAction<FederationPeerAnswer>.Ok(sync.Answer(peer));
    }

    internal async Task<FederationAction<FederationOffer>> OfferAsync(string? token, CancellationToken ct)
    {
        if (token is null
            || await store.GetInvitationAsync(token, time.GetUtcNow(), ct).ConfigureAwait(false) is not { } invitation)
        {
            return InvalidInvitation<FederationOffer>(403);
        }

        var serverId = await store.GetIdentityAsync(ct).ConfigureAwait(false);
        var installed = await available.ReadAsync(ct).ConfigureAwait(false);
        var offered = Read(invitation.RoleScopeJson).Roles.Where(role => FederationProtocol.Known(role.Role)
            && installed.Contains(role.Role, StringComparer.Ordinal)).ToArray();
        return offered.Length == 0 ? UnavailableRole<FederationOffer>()
            : FederationAction<FederationOffer>.Ok(new FederationOffer(
                serverId, invitation.ExpiresUtc, FederationProtocol.Invert(offered)));
    }

    internal async Task<FederationAction<FederationReceipt>> AcceptAsync(FederationAcceptRequest request, string? token,
        bool requireSigning, CancellationToken ct)
    {
        if (token is null
            || await store.GetInvitationAsync(token, time.GetUtcNow(), ct).ConfigureAwait(false) is not { } invitation)
        {
            return InvalidInvitation<FederationReceipt>(403);
        }

        var serverId = await store.GetIdentityAsync(ct).ConfigureAwait(false);
        if (request.IssuerId != serverId || request.ServerId == Guid.Empty || request.ServerId == serverId
            || FederationProtocol.Address(request.Address) is not { } address
            || FederationProtocol.Normalize(request.Roles) is not { } roles)
        {
            return FederationAction<FederationReceipt>.Refuse(400, "federation-invalid", "invalid server identity, address, or roles");
        }

        var scope = Read(invitation.RoleScopeJson);
        if (!FederationProtocol.Fits(roles, scope.Roles))
        {
            return FederationAction<FederationReceipt>.Refuse(403, "federation-direction", "the requested roles exceed the invitation");
        }

        if (request.Installed is not { Length: <= 4 } installed
            || installed.Any(role => !FederationProtocol.Known(role))
            || roles.Any(role => role.Direction != "send" && !installed.Contains(role.Role, StringComparer.Ordinal))
            || !await available.SupportsAsync(roles, ct).ConfigureAwait(false))
        {
            return UnavailableRole<FederationReceipt>();
        }

        using var hold = operations.TryHold(request.ServerId);
        if (hold is null)
        {
            return Busy<FederationReceipt>();
        }

        var credentials = ReadCredentials(request.PublicKey, token);
        if ((requireSigning || request.PublicKey is not null) && credentials is null)
        {
            return FederationAction<FederationReceipt>.Refuse(400, "federation-invalid", "a valid server public key is required");
        }

        var localKey = credentials is null ? null
            : FederationSignatures.PublicKey(await store.GetSigningIdentityAsync(ct).ConfigureAwait(false));
        var result = await store.AcceptInvitationAsync(
            token, request.ServerId, address.AbsoluteUri, Write(FederationProtocol.Negotiate(roles, installed)), time.GetUtcNow(), ct,
            credentials, scope.PublishToClients).ConfigureAwait(false);
        return result switch
        {
            FederationAcceptResult.Accepted => FederationAction<FederationReceipt>.Ok(new FederationReceipt(serverId, localKey)),
            FederationAcceptResult.PeerExists => AlreadyPaired<FederationReceipt>(),
            _ => InvalidInvitation<FederationReceipt>(403),
        };
    }

    private FederationCredentials? ReadCredentials(string? value, string token) =>
        value is not null && signatures.ReadPublicKey(value) is { } key
            ? new FederationCredentials(FederationSignatures.LinkId(token), key) : null;

    private static FederationOffer? ReadOffer(
        FederationInvitationLink link, FederationReply<FederationOffer>? reply, DateTimeOffset now) =>
        reply?.Data is { } remote && remote.ServerId == link.ServerId && remote.ExpiresAt > now
        && FederationProtocol.Normalize(remote.Roles) is { } roles ? remote with { Roles = roles } : null;

    private static (FederationRole[] Roles, bool PublishToClients) Read(string value)
    {
        var scope = JsonSerializer.Deserialize<InvitationRole[]>(value, FederationProtocol.Json) ?? [];
        return ([.. scope.Select(role => new FederationRole(role.Role, role.Direction, role.Profiles))],
            scope.Length > 0 && scope.All(role => role.PublishToClients));
    }

    private static string Write(FederationRole[] roles) => JsonSerializer.Serialize(roles, FederationProtocol.Json);

    private static FederationAction<T> Invalid<T>() where T : class =>
        FederationAction<T>.Refuse(400, "federation-invalid", "enter an HTTPS address and select the roles");

    private static FederationAction<T> InvalidInvitation<T>(int status = 400) where T : class =>
        FederationAction<T>.Refuse(status, "federation-invitation", "the invitation is invalid, expired, or used by another server");

    private static FederationAction<T> AlreadyPaired<T>() where T : class =>
        FederationAction<T>.Refuse(409, "federation-exists", "a different link to this server already exists");

    private static FederationAction<T> Busy<T>() where T : class =>
        FederationAction<T>.Refuse(409, "federation-busy", "another operation for this server is in progress");

    private static FederationAction<T> UnavailableRole<T>() where T : class =>
        FederationAction<T>.Refuse(409, "federation-role-unavailable", "one of the selected components is not installed");

    private static FederationAction<T> RemoteFailure<T>(HttpStatusCode? status) where T : class => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest => InvalidInvitation<T>(),
        HttpStatusCode.Conflict => FederationAction<T>.Refuse(409, "federation-peer-conflict", "the remote server could not accept this link"),
        _ => FederationAction<T>.Refuse(502, "federation-unreachable", "the remote server did not confirm the invitation"),
    };
}

internal static class FederationExchangeEndpoints
{
    internal static void MapFederationExchange(this IEndpointRouteBuilder routes, bool requireSigning = false)
    {
        var exchange = routes.MapGroup("/api/federation/exchange");
        exchange.MapPost("/inspect", OfferAsync);
        exchange.MapPost("/accept", async (
            FederationAcceptRequest request, HttpContext http, FederationPairing pairing, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return (await pairing.AcceptAsync(request, Token(http), requireSigning, ct).ConfigureAwait(false)).Answer();
        }).WithMetadata(new RequestSizeLimitAttribute(FederationProtocol.MaxBodyBytes));
        exchange.MapPost("/check", CheckAsync).WithMetadata(new RequestSizeLimitAttribute(FederationProtocol.MaxBodyBytes));
        if (routes.ServiceProvider.GetService<IServiceProviderIsService>()?.IsService(typeof(FederationNotifications)) == true)
        {
            exchange.MapPost("/changed", FederationNotifications.ChangedAsync)
                .WithMetadata(new RequestSizeLimitAttribute(2048));
        }

        exchange.MapPost("/sync", SyncAsync).WithMetadata(new RequestSizeLimitAttribute(FederationProtocol.MaxSyncBytes));
        if (routes.ServiceProvider.GetService<IServiceProviderIsService>()?.IsService(typeof(FederationUpdateTransfer)) == true)
        {
            exchange.MapPost("/update-file", FederationUpdateTransfer.SendAsync)
                .WithMetadata(new RequestSizeLimitAttribute(FederationProtocol.MaxBodyBytes));
        }
    }

    private static async Task<IResult> OfferAsync(HttpContext http, FederationPairing pairing, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        return (await pairing.OfferAsync(Token(http), ct).ConfigureAwait(false)).Answer();
    }

    private static async Task<IResult> CheckAsync(
        FederationProbe request, HttpContext http, [FromServices] FederationLinkCheck check, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        return http.Request.IsHttps && await check.ReplyAsync(request, ct).ConfigureAwait(false) is { } reply
            ? Results.Ok(reply) : Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    private static async Task<IResult> SyncAsync(
        FederationSignedMessage request, HttpContext http, FederationSync sync, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!http.Request.IsHttps)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var reply = await sync.AcceptAsync(request, ct).ConfigureAwait(false);
        if (reply.Data is not null && http.Request.Headers[FederationReplicaSync.VersionHeader] == "4")
        {
            http.Response.Headers[FederationReplicaSync.VersionHeader] = "4";
        }

        return reply.Data is { } data ? Results.Ok(data) : Results.StatusCode(reply.Status);
    }

    private static string? Token(HttpContext http) =>
        http.Request.IsHttps
        && AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization, out var header)
        && "Bearer".Equals(header.Scheme, StringComparison.OrdinalIgnoreCase)
        && FederationProtocol.ValidToken(header.Parameter)
            ? header.Parameter
            : null;
}
