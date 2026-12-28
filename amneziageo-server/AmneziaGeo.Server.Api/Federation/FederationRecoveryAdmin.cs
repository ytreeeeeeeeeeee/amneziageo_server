using System.Globalization;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Auth;
using Microsoft.AspNetCore.Mvc;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record FederationRecoveryIssueRequest(string? ReplicaId, long? MemberId, string? Revision, string? Challenge);

internal static class FederationRecoveryAdmin
{
    internal static void MapFederationRecoveryAdmin(this IEndpointRouteBuilder routes)
    {
        var admin = routes.MapGroup("/api/federation/peers/{serverId:guid}/recovery")
            .RequireScope(Scopes.ManageAccess)
            .RequireScope(Scopes.ManageRouting)
            .RequireScope(Scopes.ManageClients)
            .AddEndpointFilter(RequireHttpsAsync);

        admin.MapGet("/options", ListAsync);
        admin.MapPost("", IssueAsync).WithMetadata(new RequestSizeLimitAttribute(2048));
    }

    private static ValueTask<object?> RequireHttpsAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        return http.Request.IsHttps
            ? next(context)
            : ValueTask.FromResult<object?>(Refuse(403, "federation-recovery-https", "manage recovery using HTTPS"));
    }

    private static async Task<IResult> ListAsync(Guid serverId,
        FederationRecovery recovery, SubscriptionState subscriptions, CancellationToken ct) =>
        Results.Ok(await recovery.ListAsync(serverId, ct, AllowedRole(subscriptions)).ConfigureAwait(false));

    private static async Task<IResult> IssueAsync(Guid serverId, FederationRecoveryIssueRequest request, HttpContext http,
        FederationRecovery recovery, SubscriptionState subscriptions, IAuditLog audit, TimeProvider time, CancellationToken ct)
    {
        if (http.Caller() is not { } caller)
        {
            return Results.Unauthorized();
        }

        if (!FederationProtocol.ValidToken(request.ReplicaId) || !FederationProtocol.ValidToken(request.Revision)
            || !FederationProtocol.ValidToken(request.Challenge)
            || request.MemberId is <= 0)
        {
            return Refuse(400, "federation-recovery-invalid", "select a replicated profile and enter the device request");
        }

        var issued = await recovery.IssueAsync(serverId, request.ReplicaId, request.MemberId,
            request.Revision, request.Challenge, ct, AllowedRole(subscriptions)).ConfigureAwait(false);
        if (issued is null)
        {
            return Refuse(409, "federation-recovery-unavailable", "recovery is unavailable for this replica or challenge");
        }

        await audit.WriteAsync(time.GetUtcNow(), caller.Id, caller.Scheme, "federation.recovery.issue", serverId.ToString(),
            request.MemberId?.ToString(CultureInfo.InvariantCulture), http.Address(), ct).ConfigureAwait(false);

        return Results.Ok(new { issued.Code, issued.ExpiresAt, RecoveryPath = http.Request.PathBase.Add("/api/federation/recovery").Value });
    }

    private static string? AllowedRole(SubscriptionState subscriptions) => subscriptions.Current.IsEnabled ? null : "amnezia";

    private static IResult Refuse(int status, string error, string message) =>
        Results.Json(new Failure(error, message), statusCode: status);
}
