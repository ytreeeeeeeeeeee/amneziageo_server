using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;

namespace AmneziaGeo.Server.Api.Federation;

internal static class FederationRecoveryEndpoints
{
    private static readonly ConcurrencyLimiter Redemptions = new(new ConcurrencyLimiterOptions { PermitLimit = 8 });

    internal static void MapFederationRecovery(this IEndpointRouteBuilder routes, Func<HttpContext, string?> role)
    {
        var group = routes.MapGroup("/api/federation/recovery");
        group.MapGet("", FederationRecoveryPage.Write);
        group.MapPost("/redeem", (HttpContext http, FederationRecoveryRequest request, FederationRecovery recovery, CancellationToken ct) =>
                RedeemAsync(http, request, recovery, role(http), ct))
            .WithMetadata(new RequestSizeLimitAttribute(1024));
    }

    private static async Task<IResult> RedeemAsync(HttpContext http, FederationRecoveryRequest request,
        FederationRecovery recovery, string? role, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        if (!http.Request.IsHttps)
        {
            return Results.NotFound();
        }

        using var permit = Redemptions.AttemptAcquire(1);
        if (!permit.IsAcquired)
        {
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }

        var link = await recovery.RedeemAsync(request, ct, role).ConfigureAwait(false);
        return link is null ? Results.NotFound() : Results.Ok(new { link });
    }
}
