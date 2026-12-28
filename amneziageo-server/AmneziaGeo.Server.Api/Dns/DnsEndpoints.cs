using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Api.Firewall;
using AmneziaGeo.Server.Api.Names;
using AmneziaGeo.Server.Api.Rules;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Dns;

namespace AmneziaGeo.Server.Api.Dns;

/// <summary>
/// The routes the resolver is managed through.
/// </summary>
public static class DnsEndpoints
{
    /// <summary>
    /// Maps the resolver routes.
    /// </summary>
    public static IEndpointRouteBuilder MapResolver(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var reading = routes.MapGroup("/api/dns").RequireScope(Scopes.ReadState);
        reading.MapGet("/", ReadAsync);
        reading.MapGet("/conflicts", DnsChecks.ConflictsAsync);
        reading.MapPost("/check", DnsChecks.CheckAsync);

        var writing = routes.MapGroup("/api/dns").RequireScope(Scopes.ManageRouting).Recheck(ServiceChanges.Routing);
        writing.MapPut("/", SaveAsync).NotifyPeers("amnezia", "subscriptions");
        writing.MapPost("/restart", RestartAsync);

        return routes;
    }

    private static async Task<IResult> ReadAsync(
        DnsStore store,
        DnsState state,
        DnsSets sets,
        RoutePlans plans,
        NameState names,
        ConfigStore configs,
        ResolverDoors doors,
        CancellationToken ct)
    {
        var settings = await store.ReadAsync(ct).ConfigureAwait(false);
        var running = state.Settings ?? settings with { IsEnabled = false };
        var shut = await doors.KeptOutAsync(running, await configs.ListAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);

        return Results.Ok(DnsAnswers.Resolver(settings, state, sets, plans.Held, names.Fault, names.Counts, shut));
    }

    private static async Task<IResult> SaveAsync(
        DnsRequest request,
        DnsStore store,
        DnsState state,
        DnsSets sets,
        RoutePlans plans,
        NameState names,
        DnsHolders holders,
        HttpContext context,
        CancellationToken ct)
    {
        var draft = DnsAnswers.Draft(request, await store.ReadAsync(ct).ConfigureAwait(false));
        var result = await store.SaveAsync(draft, ct).ConfigureAwait(false);
        if (!result.IsOk || result.Record is null)
        {
            return Results.Json(new Failure(result.Code, result.Message), statusCode: StatusCodes.Status400BadRequest);
        }

        // The choice of the files may bring the clients to the resolver or take them off it at once.
        await holders.RefreshAsync(context.RequestServices, ct).ConfigureAwait(false);

        return Results.Ok(DnsAnswers.Resolver(result.Record, state, sets, plans.Held, names.Fault, names.Counts));
    }

    private static async Task<IResult> RestartAsync(
        DnsStore store,
        DnsHost host,
        RouteApplier applier,
        FirewallApplier firewall,
        DnsState state,
        DnsSets sets,
        NameState names,
        CancellationToken ct)
    {
        await host.RestartAsync(ct).ConfigureAwait(false);
        var plan = await applier.SettleAsync(ct).ConfigureAwait(false);
        await firewall.SettleAsync(ct).ConfigureAwait(false);
        var settings = await store.ReadAsync(ct).ConfigureAwait(false);

        return Results.Ok(DnsAnswers.Resolver(settings, state, sets, plan, names.Fault, names.Counts));
    }
}
