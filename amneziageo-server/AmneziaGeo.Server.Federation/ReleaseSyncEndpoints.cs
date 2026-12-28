using AmneziaGeo.Server.Updates;

namespace AmneziaGeo.Server.Api.Federation;

internal static class ReleaseSyncEndpoints
{
    internal static void MapStandaloneReleaseSync(
        this WebApplication app,
        string prefix,
        string token)
    {
        var store = app.Services.GetRequiredService<ReleaseStore>();
        if (store.MatchesDownloadToken(token))
        {
            throw new InvalidOperationException("Set a different management token in the update server configuration or token file before starting the service.");
        }

        var path = prefix.Trim('/');
        var route = path.Length == 0 ? "/sync" : $"/{path}/sync";
        var group = app.MapGroup(route);
        group.AddEndpointFilter(async (request, next) =>
        {
            if (!UpdateToken.Holds(request.HttpContext, token))
            {
                return Results.Unauthorized();
            }

            if (request.Arguments.OfType<ReleaseSyncSetting>().Any(input => input.DownloadToken == token))
            {
                return ReleaseSyncConfiguration.InvalidDownloadToken();
            }

            return await next(request).ConfigureAwait(false);
        });
        group.MapReleaseSync();
    }

    internal static void MapReleaseSync(this RouteGroupBuilder group)
    {
        group.MapGet("", StatusAsync);
        group.MapPut("", ChangeAsync);
        group.MapPost("", RunAsync);
        group.MapPut("/linked", ChangeLinkedAsync);
        group.MapPost("/{id}/run", RunSourceAsync);
        group.MapPost("/{id}/cancel", CancelAsync);
        group.MapPost("/cancel", CancelAsync);
        group.MapPost("/defaults", AddDefaultAsync);
    }

    private static Task<IResult> AddDefaultAsync(
        ReleasePreset? confirmed,
        ReleaseSyncConfiguration configuration,
        FederationReleaseRunner runner,
        CancellationToken ct) =>
        ConfigureAsync(configuration, runner, null, confirmed, ct);

    private static async Task<IResult> StatusAsync(FederationReleaseRunner runner, CancellationToken ct)
    {
        var status = await runner.StatusAsync(ct).ConfigureAwait(false);
        return Results.Ok(status);
    }

    private static async Task<IResult> RunAsync(FederationReleaseRunner runner, CancellationToken ct)
    {
        await runner.RunAsync(false, ct).ConfigureAwait(false);
        return await StatusAsync(runner, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> ChangeLinkedAsync(
        ReleaseLinkedSetting update,
        ReleaseLinkedSources links,
        ReleaseSyncConfiguration configuration,
        FederationReleaseRunner runner,
        CancellationToken ct)
    {
        var problem = await configuration.ChangeLinkedAsync(update, links, ct).ConfigureAwait(false);
        return problem ?? await StatusAsync(runner, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> RunSourceAsync(
        string id,
        FederationReleaseRunner runner,
        CancellationToken ct)
    {
        if (!await runner.RunAsync(false, ct, id).ConfigureAwait(false))
        {
            var failure = new UpdateFailure("updates-source-disabled", "Check the source status and direction before synchronizing.");
            return Results.Conflict(failure);
        }

        return await StatusAsync(runner, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> CancelAsync(
        string? id,
        ReleaseSyncState state,
        FederationReleaseRunner runner,
        CancellationToken ct)
    {
        if (state.CancelAsync(id) is not { } cancellation)
        {
            var failure = new UpdateFailure("updates-sync-inactive", "No release synchronization is running.");
            return Results.Conflict(failure);
        }

        await cancellation.WaitAsync(ct).ConfigureAwait(false);
        return await StatusAsync(runner, ct).ConfigureAwait(false);
    }

    private static Task<IResult> ChangeAsync(
        ReleaseSyncSetting update,
        ReleaseSyncConfiguration configuration,
        FederationReleaseRunner runner,
        CancellationToken ct) =>
        ConfigureAsync(configuration, runner, update, null, ct);

    private static async Task<IResult> ConfigureAsync(
        ReleaseSyncConfiguration configuration,
        FederationReleaseRunner runner,
        ReleaseSyncSetting? update,
        ReleasePreset? confirmed,
        CancellationToken ct)
    {
        var problem = await configuration.ChangeAsync(update, confirmed, ct).ConfigureAwait(false);
        return problem ?? await StatusAsync(runner, ct).ConfigureAwait(false);
    }
}
