using System.Text.Json;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Api.Proxies;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Routing.Host;

namespace AmneziaGeo.Server.Api.Components;

internal static class ComponentEndpoints
{
    public static void UseInstalledComponents(this WebApplication app) =>
        app.Use(async (http, next) =>
        {
            if (http.Request.Path.StartsWithSegments("/api")
                && !http.RequestServices.GetRequiredService<LocalComponents>().Roles.Allows(http.Request.Path))
            {
                await Results.Json(new Failure("component-missing", "the component is not installed"),
                    statusCode: StatusCodes.Status404NotFound).ExecuteAsync(http).ConfigureAwait(false);
                return;
            }

            await next(http).ConfigureAwait(false);
        });

    public static IEndpointRouteBuilder MapComponents(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/components/installed", (LocalComponents local) => Results.Ok(Embedded(local.Roles)))
            .RequireScope(Scopes.ManageAccess);
        var group = routes.MapGroup("/api/components").RequireScope(Scopes.ReadState).NotifyPeers();
        group.MapGet("", ReadAsync);
        group.MapGet("/peers", ServerInventory.PeersAsync);
        group.MapGet("/tunnels", ServerInventory.TunnelsAsync);
        group.MapPut("/{role}/installation", InstallAsync)
            .RequireScope(Scopes.ManageAccess).RequireScope(Scopes.ManageUpdates)
            .AddEndpointFilter<UdpChangesFilter>().Recheck(ServiceChanges.Installation);
        group.MapPost("/{role}/{action}", ChangeAsync).RequireScope(Scopes.ManageAccess)
            .AddEndpointFilter<UdpChangesFilter>().Recheck(ServiceChanges.Components);

        return routes;
    }

    private static string[] Embedded(LocalRoles roles) =>
    [
        .. roles.Amnezia ? new[] { "amnezia" } : [],
        .. roles.Proxy ? new[] { "proxy" } : [],
        .. roles.Subscriptions ? new[] { "subscriptions" } : [],
        .. roles.Updates ? new[] { "updates" } : [],
    ];

    private static async Task<IResult> ReadAsync(
        ComponentRuntime runtime, LocalComponents local, ILogger<ComponentRuntime> logger, CancellationToken ct)
    {
        try
        {
            var catalog = await runtime.ReadAsync(ct).ConfigureAwait(false);
            return Results.Ok(new
            {
                catalog.Amnezia,
                catalog.Proxy,
                catalog.Subscriptions,
                catalog.Updates,
                catalog.Configs,
                Embedded = Embedded(local.Roles),
            });
        }
        catch (Exception ex) when (Unavailable(ex, ct))
        {
            logger.LogWarning(ex, "Component status is unavailable");

            return Refuse("components-unavailable", "component status is unavailable", StatusCodes.Status503ServiceUnavailable);
        }
    }

    internal sealed record Installation(bool? Installed);

    internal static string[]? RequiredScopes(string role) => role switch
    {
        "amnezia" => [Scopes.ManageInterfaces, Scopes.ManageClients, Scopes.ManageRouting],
        "proxy" => [Scopes.ManageProxies],
        "subscriptions" => [],
        "updates" => [Scopes.ManageClientUpdates],
        _ => null,
    };

    private static async Task<IResult> InstallAsync(
        string role, Installation request, HttpContext http, ComponentRuntime runtime, ILogger<ComponentRuntime> logger, CancellationToken ct)
    {
        if (RequiredScopes(role) is not { } required || request.Installed is not { } installed)
        {
            return Refuse("component-missing", "invalid component or installation state", StatusCodes.Status400BadRequest);
        }

        var caller = http.Caller()!;
        if (!required.All(scope => caller.Holds(scope)))
        {
            return Refuse("forbidden", "insufficient component permissions", StatusCodes.Status403Forbidden);
        }

        try
        {
            var status = await runtime.InstallAsync(role, installed, http.RequestServices, ct).ConfigureAwait(false);
            logger.LogInformation("Local component {Role} installed={Installed} by {User}", role, installed, caller.Name);
            return Results.Ok(status);
        }
        catch (ComponentChangeException ex)
        {
            logger.LogWarning(ex, "Component installation failed for {Role}", role);
            return Refuse("component-change-failed", "the installation could not be changed", StatusCodes.Status409Conflict);
        }
        catch (Exception ex) when (Unavailable(ex, ct) || ex is UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Component installation is unavailable for {Role}", role);
            return Refuse("components-unavailable", "component control is unavailable", StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> ChangeAsync(
        string role, string action, HttpContext http, ComponentRuntime runtime, ILogger<ComponentRuntime> logger, CancellationToken ct)
    {
        if (!ComponentCatalog.Known(role) || action is not ("start" or "stop"))
        {
            return Refuse("component-missing", "there is no such component or action", StatusCodes.Status404NotFound);
        }

        var caller = http.Caller()!;
        if (role == "proxy" && !caller.Holds(Scopes.ManageProxies))
        {
            return Refuse("forbidden", "the account does not hold " + Scopes.ManageProxies, StatusCodes.Status403Forbidden);
        }

        if (role == "updates" && !caller.Holds(Scopes.ManageClientUpdates))
        {
            return Refuse("forbidden", "the account does not hold " + Scopes.ManageClientUpdates, StatusCodes.Status403Forbidden);
        }

        try
        {
            var run = action == "start";
            var status = await runtime.ChangeAsync(role, run, ct, http.RequestServices).ConfigureAwait(false);
            if (!status.Installed)
            {
                return Refuse("component-missing", "the component is not installed", StatusCodes.Status404NotFound);
            }

            if (status.Kind == "local" && role != "proxy")
            {
                return Refuse("component-managed-by-panel", "the component is managed by the panel", StatusCodes.Status409Conflict);
            }

            if (status.State != ComponentRuntime.Desired(run))
            {
                return Refuse("component-change-failed", "the component did not reach the requested state", StatusCodes.Status409Conflict);
            }

            logger.LogInformation("Component {Role}: {Action} by {User}", role, action, caller.Name);

            return Results.Ok(status);
        }
        catch (ComponentChangeException ex)
        {
            logger.LogWarning(ex, "Component {Role} could not {Action}", role, action);

            return Refuse("component-change-failed", "the component did not reach the requested state", StatusCodes.Status409Conflict);
        }
        catch (Exception ex) when (Unavailable(ex, ct))
        {
            logger.LogWarning(ex, "Component {Role} control is unavailable", role);

            return Refuse("components-unavailable", "component control is unavailable", StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static bool Unavailable(Exception error, CancellationToken ct) =>
        error is HostNetworkException or JsonException or IOException or HttpRequestException or InvalidOperationException
        || error is OperationCanceledException && !ct.IsCancellationRequested;

    private static IResult Refuse(string code, string message, int status) =>
        Results.Json(new Failure(code, message), statusCode: status);
}
