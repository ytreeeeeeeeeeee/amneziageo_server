using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Proxies;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Configs;

/// <summary>
/// Serves the operating state of the VPN interfaces.
/// </summary>
public static class AwgEndpoints
{
    public static IEndpointRouteBuilder MapAwg(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/panel/awg", ReadAsync).RequireScope(Scopes.ReadState);
        routes.MapPut("/api/panel/awg", SetAsync)
            .RequireScope(Scopes.ManageInterfaces)
            .AddEndpointFilter<UdpChangesFilter>().NotifyPeers("amnezia");

        return routes;
    }

    private static async Task<IResult> ReadAsync(AwgLifecycle lifecycle, ConfigStore configs, CancellationToken ct) =>
        Results.Ok(await lifecycle.ReadAsync(configs, ct).ConfigureAwait(false));

    private static async Task<IResult> SetAsync(
        AwgRunRequest request,
        AwgLifecycle lifecycle,
        ConfigStore configs,
        ClientStore clients,
        HttpContext context,
        IHostApplicationLifetime lifetime,
        ILogger<AwgLifecycle> logger,
        CancellationToken ct)
    {
        if (request.Running is not { } running)
        {
            return Results.BadRequest(new Failure("awg-state-required", "the requested VPN state is required"));
        }

        try
        {
            return Results.Ok(await lifecycle.SetAsync(running, configs, clients, context.RequestServices, ct,
                lifetime.ApplicationStopping).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The VPN state could not be changed");

            return Results.Json(new Failure("awg-state-failed", "the VPN state could not be changed"),
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    public sealed record AwgRunRequest(bool? Running);
}
