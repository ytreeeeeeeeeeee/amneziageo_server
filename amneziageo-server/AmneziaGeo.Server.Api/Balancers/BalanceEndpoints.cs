using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Api.Configs;
using AmneziaGeo.Server.Api.Dns;
using AmneziaGeo.Server.Api.Rules;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Balance;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Outbound;

namespace AmneziaGeo.Server.Api.Balancers;

/// <summary>
/// The routes the balancers are managed through.
/// </summary>
public static class BalanceEndpoints
{
    /// <summary>
    /// Maps the balancer management routes.
    /// </summary>
    public static IEndpointRouteBuilder MapBalancers(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var reading = routes.MapGroup("/api/balancers").RequireScope(Scopes.ReadState);
        reading.MapGet("/", ListAsync);
        reading.MapGet("/{id:long}", FindAsync);

        var writing = routes.MapGroup("/api/balancers").RequireScope(Scopes.ManageRouting).Recheck(ServiceChanges.Routing);
        writing.MapGet("/draft", Draft);
        writing.MapPost("/", AddAsync);
        writing.MapPut("/{id:long}", ChangeAsync);
        writing.MapPost("/{id:long}/switch", SwitchAsync);
        writing.MapPost("/{id:long}/move", async (long id, MoveBalanceRequest request, BalanceStore store, CancellationToken ct) =>
        {
            var result = await store.MoveAsync(id, request.Up, ct, request.TargetId).ConfigureAwait(false);
            return result.IsOk ? Results.NoContent() : Explain(result);
        });
        writing.MapDelete("/{id:long}", (long id, BalanceStore store, RouteApplier applier, CancellationToken ct) =>
            RemoveAsync(id, store, applier, ct));
        writing.MapPost("/{id:long}/remove", (long id, RemoveBalanceRequest request, BalanceStore store, RouteApplier applier, CancellationToken ct) =>
            RemoveAsync(id, store, applier, ct, request.RuleLinks));

        return routes;
    }

    private static async Task<IResult> ListAsync(
        BalanceStore store,
        OutboundStore outbounds,
        OutboundHost host,
        CancellationToken ct)
    {
        var found = await store.ListAsync(ct).ConfigureAwait(false);
        var ways = await outbounds.ListAsync(ct).ConfigureAwait(false);
        var states = host.States(ways);

        return Results.Ok(found.Select(one => BalanceAnswers.Balancer(one, ways, states)).ToArray());
    }

    private static async Task<IResult> FindAsync(
        long id,
        BalanceStore store,
        OutboundStore outbounds,
        OutboundHost host,
        CancellationToken ct)
    {
        var found = await store.FindAsync(id, ct).ConfigureAwait(false);
        if (found is null)
        {
            return Missing(id);
        }

        var ways = await outbounds.ListAsync(ct).ConfigureAwait(false);

        return Results.Ok(BalanceAnswers.Balancer(found, ways, host.States(ways)));
    }

    private static IResult Draft(string? name) =>
        Results.Ok(BalanceAnswers.Balancer(
            BalanceDefaults.Fresh(string.IsNullOrWhiteSpace(name) ? "balancer" : name.Trim()),
            [],
            []));

    private static async Task<IResult> AddAsync(
        BalanceRequest request,
        BalanceStore store,
        OutboundStore outbounds,
        OutboundHost host,
        RouteApplier applier,
        CancellationToken ct)
    {
        var result = await store.AddAsync(BalanceAnswers.Draft(request), ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        var body = await AnswerAsync(result.Record!, outbounds, host, applier, ct).ConfigureAwait(false);

        return Results.Created($"/api/balancers/{result.Record!.Id}", body);
    }

    private static async Task<IResult> ChangeAsync(
        long id,
        BalanceRequest request,
        BalanceStore store,
        AppDbContext db,
        OutboundStore outbounds,
        RouteStore rules,
        OutboundHost host,
        RouteApplier applier,
        CancellationToken ct)
    {
        var (saved, failure) = await db.AloneAsync(SaveAsync, ct).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var body = await AnswerAsync(saved!, outbounds, host, applier, ct).ConfigureAwait(false);
        return Results.Ok(body);

        async Task<(Balancer? Saved, IResult? Failure)> SaveAsync()
        {
            var held = await store.FindAsync(id, ct).ConfigureAwait(false);
            if (held is not null
                && request.Rules is { } leaving
                && await rules.RefuseLeavingAsync(held.Name, leaving, ct).ConfigureAwait(false) is { } refused)
            {
                return (null, Refuse(StatusCodes.Status400BadRequest, refused.Code, refused.Message));
            }

            if (held is not null && request.RuleLinks is { Count: > 0 } links)
            {
                if (request.Rules is not null)
                {
                    return (null, Refuse(StatusCodes.Status400BadRequest, "incomplete", "send one set of rule changes"));
                }

                if (await rules.CheckLinksAsync(held.Name, links, ct).ConfigureAwait(false) is { } invalid)
                {
                    return (null, Refuse(StatusCodes.Status400BadRequest, invalid.Code, invalid.Message));
                }
            }

            var result = await store.ChangeAsync(id, BalanceAnswers.Draft(request, held), ct).ConfigureAwait(false);
            if (!result.IsOk)
            {
                return (null, Explain(result));
            }

            if (request.Rules is not null)
            {
                await rules.LeaveThroughAsync(result.Record!.Name, request.Rules, ct).ConfigureAwait(false);
            }

            if (held is not null && request.RuleLinks is { Count: > 0 } changes)
            {
                await rules.ChangeLinksAsync(held.Name, result.Record!.Name, changes, ct).ConfigureAwait(false);
            }

            return (result.Record, null);
        }
    }

    private static async Task<IResult> SwitchAsync(
        long id,
        BalanceSwitchRequest request,
        BalanceStore store,
        OutboundStore outbounds,
        OutboundHost host,
        RouteApplier applier,
        CancellationToken ct)
    {
        if (request.On is not { } on)
        {
            return Refuse(StatusCodes.Status400BadRequest, "incomplete", "a switch needs the on field");
        }

        var result = await store.SwitchAsync(id, on, ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        return Results.Ok(await AnswerAsync(result.Record!, outbounds, host, applier, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> RemoveAsync(
        long id,
        BalanceStore store,
        RouteApplier applier,
        CancellationToken ct,
        IReadOnlyList<RouteLink>? links = null)
    {
        var result = await store.RemoveAsync(id, ct, links).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        await applier.SettlePathsAsync(ct).ConfigureAwait(false);

        return Results.NoContent();
    }

    private static async Task<BalanceResponse> AnswerAsync(
        Balancer balancer,
        OutboundStore outbounds,
        OutboundHost host,
        RouteApplier applier,
        CancellationToken ct)
    {
        await applier.SettlePathsAsync(ct).ConfigureAwait(false);
        var ways = await outbounds.ListAsync(ct).ConfigureAwait(false);

        return BalanceAnswers.Balancer(balancer, ways, host.States(ways));
    }

    private static IResult Missing(long id) =>
        Refuse(StatusCodes.Status404NotFound, "unknown-balancer", $"there is no balancer under the number {id}");

    private static IResult Explain(BalanceResult result) =>
        Refuse(Status(result.Outcome), result.Code, result.Message);

    private static int Status(BalanceOutcome outcome) => outcome switch
    {
        BalanceOutcome.Unknown => StatusCodes.Status404NotFound,
        BalanceOutcome.NameTaken => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status400BadRequest,
    };

    private static IResult Refuse(int status, string error, string message) =>
        Results.Json(new Failure(error, message), statusCode: status);
}

internal sealed record MoveBalanceRequest(bool Up, long? TargetId = null);

internal sealed record RemoveBalanceRequest(IReadOnlyList<RouteLink> RuleLinks);
