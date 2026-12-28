using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Clients;

/// <summary>
/// The routes the routing presets are managed through.
/// </summary>
public static class PresetEndpoints
{
    /// <summary>
    /// The address the routing presets sit under.
    /// </summary>
    public const string Prefix = "/api/templates/routing";

    /// <summary>
    /// Maps the routing preset routes.
    /// </summary>
    public static IEndpointRouteBuilder MapPresets(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var reading = routes.MapGroup(Prefix).RequireScope(Scopes.ReadState);
        reading.MapGet("/", ListAsync);
        reading.MapGet("/{id:long}", FindAsync);

        var writing = routes.MapGroup(Prefix).RequireScope(Scopes.ManageClients).NotifyPeers("amnezia", "subscriptions");
        writing.MapPost("/", AddAsync);
        writing.MapPost("/defaults", async (RoutingDefaultsStore store, HttpContext context, CancellationToken ct) =>
        {
            var result = await store.RestorePresetsAsync(ct).ConfigureAwait(false);
            context.RequestServices.GetService<ClientRoutingUpdates>()?.Refresh();
            return Results.Ok(result);
        });
        writing.MapPut("/{id:long}", ChangeAsync);
        writing.MapDelete("/{id:long}", RemoveAsync);

        return routes;
    }

    private static async Task<IResult> ListAsync(PresetStore store, CancellationToken ct)
    {
        var found = await store.ListAsync(ct).ConfigureAwait(false);
        var holders = await store.HoldersAsync(ct).ConfigureAwait(false);

        return Results.Ok(found.Select(one => PresetAnswers.Preset(one, Of(holders, one.Id))).ToArray());
    }

    private static async Task<IResult> FindAsync(long id, PresetStore store, CancellationToken ct)
    {
        var found = await store.FindAsync(id, ct).ConfigureAwait(false);
        if (found is null)
        {
            return Missing(id);
        }

        var holders = await store.HoldersAsync(ct).ConfigureAwait(false);

        return Results.Ok(PresetAnswers.Preset(found, Of(holders, found.Id)));
    }

    private static async Task<IResult> AddAsync(PresetRequest request, PresetStore store, HttpContext context, CancellationToken ct)
    {
        var result = await store.AddAsync(PresetAnswers.Draft(request), PresetAnswers.Holders(request), ct)
            .ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        var holders = await store.HoldersAsync(ct).ConfigureAwait(false);

        context.RequestServices.GetService<ClientRoutingUpdates>()?.Refresh();
        return Results.Created(
            $"{Prefix}/{result.Record!.Id}",
            PresetAnswers.Preset(result.Record, Of(holders, result.Record.Id)));
    }

    private static async Task<IResult> ChangeAsync(long id, PresetRequest request, PresetStore store, HttpContext context, CancellationToken ct)
    {
        var held = request.IsDefault is null || request.ReadOnly is null ? await store.FindAsync(id, ct).ConfigureAwait(false) : null;
        var result = await store.ChangeAsync(id, PresetAnswers.Draft(request, held), PresetAnswers.Holders(request), ct)
            .ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        var holders = await store.HoldersAsync(ct).ConfigureAwait(false);

        context.RequestServices.GetService<ClientRoutingUpdates>()?.Refresh();
        return Results.Ok(PresetAnswers.Preset(result.Record!, Of(holders, id)));
    }

    private static async Task<IResult> RemoveAsync(long id, PresetStore store, HttpContext context, CancellationToken ct)
    {
        var result = await store.RemoveAsync(id, ct).ConfigureAwait(false);

        if (!result.IsOk)
        {
            return Explain(result);
        }

        context.RequestServices.GetService<ClientRoutingUpdates>()?.Refresh();
        return Results.NoContent();
    }

    private static IReadOnlyList<long> Of(IReadOnlyDictionary<long, IReadOnlyList<long>> holders, long id) =>
        holders.GetValueOrDefault(id) ?? [];

    private static IResult Missing(long id) =>
        Refuse(StatusCodes.Status404NotFound, "unknown-preset", $"there is no routing preset under the number {id}");

    private static IResult Explain(PresetResult result) => Refuse(Status(result.Outcome), result.Code, result.Message);

    private static int Status(PresetOutcome outcome) => outcome switch
    {
        PresetOutcome.Unknown => StatusCodes.Status404NotFound,
        PresetOutcome.NameTaken or PresetOutcome.InUse => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status400BadRequest,
    };

    private static IResult Refuse(int status, string error, string message) =>
        Results.Json(new Failure(error, message), statusCode: status);
}
