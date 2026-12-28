using System.Text.Json;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Components;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Host;
using Microsoft.AspNetCore.Mvc;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record FederationPolicyRequest(
    long? Revision, DateTimeOffset? PairedAt, bool? AutomaticRefresh, FederationRolePolicyRequest?[]? Roles)
{
    internal FederationPeerPolicy? Read(FederationPeerPolicy current)
    {
        if (Revision is not { } revision
            || Roles is not { Length: > 0 and <= 4 })
        {
            return null;
        }

        var roles = new List<FederationRolePolicy>(Roles.Length);
        foreach (var role in Roles)
        {
            if (role is not { Role: { } name, SendCatalog: { } send, Own: { } own }
                || current.Roles.SingleOrDefault(item => item.Role == name) is not { } existing)
            {
                return null;
            }

            roles.Add(existing with
            {
                SendCatalog = send,
                ReceiveEnabled = role.ReceiveEnabled ?? existing.ReceiveEnabled,
                Own = own,
                AllowRecovery = role.AllowRecovery ?? (own && role.ReceiveEnabled != false && existing.AllowRecovery),
                PublishToClients = role.PublishToClients ?? existing.PublishToClients,
            });
        }

        return new FederationPeerPolicy(revision, current.AutomaticRefresh, [.. roles]);
    }
}

internal sealed record FederationRolePolicyRequest(
    string? Role, bool? SendCatalog, bool? ReceiveCatalog, bool? Own, bool? ReceiveReplicas, bool? ServeReplicas,
    bool? AllowRecovery = null, bool? PublishToClients = null, bool? ReceiveEnabled = null);

internal sealed record FederationEnabledRequest(bool? Enabled, DateTimeOffset? PairedAt);

internal static class FederationEndpoints
{
    internal static void MapFederation(this IEndpointRouteBuilder routes)
    {
        var admin = routes.MapGroup("/api/federation").RequireScope(Scopes.ManageAccess).RequireScope(Scopes.ManageRouting);
        admin.MapGet("/roles", RolesAsync);
        admin.MapGet("/peers", ListAsync);
        admin.MapPost("/invitations", InviteAsync).WithMetadata(new RequestSizeLimitAttribute(FederationProtocol.MaxBodyBytes));
        admin.MapPost("/inspect", InspectAsync).WithMetadata(new RequestSizeLimitAttribute(FederationProtocol.MaxBodyBytes));
        admin.MapPost("/peers", PairAsync).WithMetadata(new RequestSizeLimitAttribute(FederationProtocol.MaxBodyBytes));
        admin.MapPut("/peers/{serverId:guid}/policy", UpdatePolicyAsync)
            .WithMetadata(new RequestSizeLimitAttribute(FederationProtocol.MaxBodyBytes));
        admin.MapPut("/peers/{serverId:guid}/enabled", SetEnabledAsync);
        admin.MapPost("/peers/{serverId:guid}/check", CheckAsync);
        admin.MapDelete("/peers/{serverId:guid}", RemoveAsync);
        admin.MapPost("/peers/{serverId:guid}/refresh", RefreshAsync);

        routes.MapFederationExchange(requireSigning: true);
    }

    private static async Task<IResult> RolesAsync(IFederationAvailability roles, CancellationToken ct) =>
        Results.Ok(await roles.ReadAsync(ct).ConfigureAwait(false));

    private static async Task<IResult> ListAsync(FederationStore store, FederationSync sync, CancellationToken ct) =>
        Results.Ok((await store.ListExchangeAsync(ct).ConfigureAwait(false)).Select(sync.Answer).ToArray());

    private static bool CanPublish(HttpContext http) =>
        http.Request.IsHttps && http.Caller()?.Holds(Scopes.ManageClients) == true;

    private static async Task<IResult> InviteAsync(
        FederationInvitationRequest request, HttpContext http, FederationPairing pairing, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        return (await pairing.InviteAsync(request, ct, publishToClients: CanPublish(http)).ConfigureAwait(false)).Answer();
    }

    private static async Task<IResult> InspectAsync(
        FederationInspectRequest request, HttpContext http, FederationPairing pairing, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        return (await pairing.InspectAsync(request, ct).ConfigureAwait(false)).Answer();
    }

    private static async Task<IResult> PairAsync(
        FederationPairRequest request, HttpContext http, FederationPairing pairing, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        return (await pairing.PairAsync(request, ct, requireSigning: true, publishToClients: CanPublish(http)).ConfigureAwait(false)).Answer();
    }

    internal static async Task<IResult> UpdatePolicyAsync(
        Guid serverId,
        FederationPolicyRequest request,
        HttpContext http,
        FederationStore store,
        IFederationAvailability available,
        FederationOperations operations,
        FederationSync sync,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (http.Caller() is not { } caller)
        {
            return Results.Unauthorized();
        }

        if (request.Revision is null || request.PairedAt is null)
        {
            return InvalidPolicy();
        }

        using var hold = operations.TryHold(serverId);
        if (hold is null)
        {
            return Busy();
        }

        if (await store.FindExchangeAsync(serverId, ct).ConfigureAwait(false) is not { PolicyLinkId: { } linkId } state)
        {
            return Results.NotFound();
        }

        if (state.Peer.PairedUtc != request.PairedAt || state.Policy.Revision != request.Revision)
        {
            return PolicyChanged();
        }

        if (request.Read(state.Policy)?.ForDirections(state.Peer.RolesJson) is not { } requested
            || !await available.AllowsEditAsync(state.Policy, requested, ct).ConfigureAwait(false))
        {
            return InvalidPolicy();
        }

        if (ReplicaPermissionsChanged(state.Policy, requested))
        {
            if (!caller.Holds(Scopes.ManageClients))
            {
                return Refuse(403, "forbidden", "the account does not hold " + Scopes.ManageClients);
            }

            if (!http.Request.IsHttps)
            {
                return Refuse(403, "federation-replica-https", "manage replication using HTTPS");
            }
        }

        if (!await store.SetPeerPolicyAsync(serverId, linkId, requested, ct).ConfigureAwait(false))
        {
            return PolicyChanged();
        }

        var detail = JsonSerializer.Serialize(requested with { Revision = requested.Revision + 1 }, FederationProtocol.Json);
        await audit.WriteAsync(time.GetUtcNow(), caller.Id, caller.Scheme, "federation.policy", serverId.ToString(),
            detail, http.Address(), ct).ConfigureAwait(false);

        var updated = await store.FindExchangeAsync(serverId, ct).ConfigureAwait(false);
        if (updated is not null)
        {
            http.RequestServices.GetService<FederationChanges>()?.PolicyChanged(state, updated);
        }

        return updated is null ? Results.NotFound() : Results.Ok(sync.Answer(updated));
    }

    private static bool ReplicaPermissionsChanged(FederationPeerPolicy current, FederationPeerPolicy requested) =>
        requested.Roles.Any(role =>
        {
            var existing = current.Roles.SingleOrDefault(item => item.Role == role.Role);
            return existing is null || existing.Own != role.Own || existing.PublishToClients != role.PublishToClients
                || role.PublishToClients && existing.SendCatalog != role.SendCatalog
                || existing.ReceiveReplicas != role.ReceiveReplicas
                || existing.ServeReplicas != role.ServeReplicas || existing.AllowRecovery != role.AllowRecovery;
        });

    private static IResult InvalidPolicy() =>
        Refuse(400, "federation-policy-invalid", "settings must match the paired roles and directions");

    private static IResult PolicyChanged() =>
        Refuse(409, "federation-policy-changed", "reload the server settings before applying changes");

    private static async Task<IResult> SetEnabledAsync(
        Guid serverId, FederationEnabledRequest request, HttpContext http, FederationStore store, FederationSync sync, CancellationToken ct)
    {
        if (request.Enabled is not { } enabled || request.PairedAt is not { } pairedAt)
        {
            return InvalidPolicy();
        }

        var before = await store.FindExchangeAsync(serverId, ct).ConfigureAwait(false);
        if (!await store.SetEnabledAsync(serverId, pairedAt, enabled, ct).ConfigureAwait(false))
        {
            return PolicyChanged();
        }

        var state = await store.FindExchangeAsync(serverId, ct).ConfigureAwait(false);
        if (before is not null && state is not null)
        {
            http.RequestServices.GetService<FederationChanges>()?.PolicyChanged(before, state);
        }

        return state is null ? Results.NotFound() : Results.Ok(sync.Answer(state));
    }

    private static async Task<IResult> CheckAsync(Guid serverId,
        FederationOperations operations, FederationLinkCheck check, FederationSync sync, CancellationToken ct)
    {
        using var hold = operations.TryHold(serverId);
        if (hold is null)
        {
            return Busy();
        }

        var state = await sync.CheckAndRefreshAsync(serverId, check, ct).ConfigureAwait(false);
        return state is null ? Results.NotFound() : Results.Ok(sync.Answer(state));
    }

    private static async Task<IResult> RemoveAsync(
        Guid serverId, DateTimeOffset? pairedAt, FederationStore store, CancellationToken ct)
    {
        var deleted = await store.RevokePeerAsync(serverId, ct, pairedAt).ConfigureAwait(false);
        return !deleted && pairedAt.HasValue ? PolicyChanged() : Results.NoContent();
    }

    private static async Task<IResult> RefreshAsync(
        Guid serverId, FederationStore store, FederationOperations operations, FederationSync sync, CancellationToken ct)
    {
        using var hold = operations.TryHold(serverId);
        if (hold is null)
        {
            return Busy();
        }

        var state = await store.FindExchangeAsync(serverId, ct).ConfigureAwait(false);
        if (state is null)
        {
            return Results.NotFound();
        }

        if (state.Link.Status is "disabled" or "remote-disabled" or "revoked")
        {
            return PolicyChanged();
        }

        if (state.Credentials is null)
        {
            return Refuse(409, "federation-link-upgrade", "pair the servers again with a fresh invitation");
        }

        var refreshed = await sync.RefreshAsync(state, ct).ConfigureAwait(false);
        return refreshed is null ? Results.NotFound() : Results.Ok(sync.Answer(refreshed));
    }

    private static IResult Busy() =>
        Refuse(409, "federation-busy", "another operation for this server is in progress");

    private static IResult Refuse(int status, string error, string message) =>
        Results.Json(new Failure(error, message), statusCode: status);
}

internal sealed class FederationAvailability(ComponentRuntime components, LocalComponents local,
    ILogger<FederationAvailability> logger) : IFederationAvailability
{
    public async Task<bool> HasAsync(string role, CancellationToken ct) =>
        role == "amnezia" && local.Roles.Amnezia || role == "subscriptions" && local.Catalog.Subscriptions.Installed
        || role == "updates" && local.Catalog.Updates.Installed
        || (await ReadAsync(ct).ConfigureAwait(false)).Contains(role, StringComparer.Ordinal);

    public async Task<string[]> ReadAsync(CancellationToken ct)
    {
        try
        {
            var catalog = local.Catalog;
            if (!catalog.Updates.Installed || !catalog.Subscriptions.Installed || !catalog.Proxy.Installed)
            {
                catalog = await components.ReadAsync(ct).ConfigureAwait(false);
            }

            return Roles(catalog);
        }
        catch (Exception ex) when (ex is HostNetworkException or JsonException or IOException or HttpRequestException
            || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Federation component status is unavailable");
            return Roles(local.Catalog);
        }
    }

    internal static string[] Roles(ComponentCatalog catalog) =>
    [
        .. catalog.Amnezia.Installed ? new[] { "amnezia" } : [],
        .. catalog.Updates.Installed ? new[] { "updates" } : [],
        .. catalog.Subscriptions.Installed ? new[] { "subscriptions" } : [],
        .. catalog.Proxy.Installed ? new[] { "proxy" } : [],
    ];
}
