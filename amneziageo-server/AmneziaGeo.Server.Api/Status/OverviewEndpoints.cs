using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Core.Status;

namespace AmneziaGeo.Server.Api.Status;

/// <summary>
/// The route the overview of the host is read through.
/// </summary>
public static class OverviewEndpoints
{
    /// <summary>
    /// Registers the monitor of the host.
    /// </summary>
    public static IServiceCollection AddOverview(this IServiceCollection services) =>
        services.AddSingleton<SystemMonitor>().AddSingleton<OverviewPanelAddresses>();

    /// <summary>
    /// Registers the watch of the services the server runs for its clients.
    /// </summary>
    public static IServiceCollection AddServiceWatch(this IServiceCollection services)
    {
        services.AddSingleton<ServiceWatch>();
        services.AddSingleton(provider => provider.GetRequiredService<ServiceWatch>().Changes);
        services.AddHostedService(provider => provider.GetRequiredService<ServiceWatch>());

        return services;
    }

    /// <summary>
    /// Starts the beat that fills the window of the overview.
    /// </summary>
    public static WebApplication StartOverview(this WebApplication app)
    {
        app.Services.GetRequiredService<SystemMonitor>().Start();

        return app;
    }

    /// <summary>
    /// Maps the overview route.
    /// </summary>
    public static IEndpointRouteBuilder MapOverview(this IEndpointRouteBuilder routes)
    {
        routes
            .MapGet("/api/overview", async (SystemMonitor monitor, OverviewPanelAddresses addresses, HttpContext context, CancellationToken ct) =>
                Results.Ok(monitor.Report(await addresses.ReadAsync(context, ct).ConfigureAwait(false))))
            .RequireScope(Scopes.ReadState);
        routes
            .MapGet("/api/overview/services", (ServiceWatch watch) => Results.Ok(watch.Report))
            .RequireScope(Scopes.ReadState);
        routes
            .MapPost("/api/overview/services", async (ServiceWatch watch, CancellationToken ct) =>
                await watch.Changes.Request("manual").WaitAsync(ct).ConfigureAwait(false)
                    ? Results.Ok(watch.Report)
                    : Results.StatusCode(StatusCodes.Status503ServiceUnavailable))
            .RequireScope(Scopes.ReadState);
        routes
            .MapGet("/api/overview/services/events", (ServiceWatch watch, HttpContext context) =>
            {
                context.Response.Headers["X-Accel-Buffering"] = "no";
                return Results.ServerSentEvents(watch.Changes.Events(context.RequestAborted));
            })
            .RequireScope(Scopes.ReadState);

        return routes;
    }
}
