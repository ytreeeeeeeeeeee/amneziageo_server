using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Auth;

namespace AmneziaGeo.Server.Api.Updates;

/// <summary>
/// The routes the releases of the panel are looked for and put on through.
/// </summary>
public static class UpdateEndpoints
{
    /// <summary>
    /// Registers the look for releases, its schedule and the tools that put a release on.
    /// </summary>
    public static IServiceCollection AddUpdates(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new UpdateOptions();
        configuration.GetSection("Update").Bind(options);

        services.AddSingleton(options);
        services.AddHttpClient(UpdateCenter.Client, http =>
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AmneziaGeo-Server");
            http.Timeout = Timeout.InfiniteTimeSpan;
        });
        services.AddHttpClient(UpdateCenter.TestClient, http =>
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AmneziaGeo-Server");
            http.Timeout = Timeout.InfiniteTimeSpan;
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<UpdateCenter>();
        services.AddHostedService<UpdateSchedule>();

        return services;
    }

    /// <summary>
    /// Maps the routes of the releases.
    /// </summary>
    public static IEndpointRouteBuilder MapUpdates(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var reading = routes.MapGroup("/api/update").RequireCaller();
        reading.MapGet("/", Read);
        reading.MapGet("/backups", BackupsAsync);

        var writing = routes.MapGroup("/api/update").RequireScope(Scopes.ManageUpdates);
        writing.MapPost("/check", CheckAsync);
        writing.MapPut("/channel", SelectAsync);
        writing.MapPost("/apply", ApplyAsync);
        writing.MapPost("/seen", See);
        writing.MapPost("/backups/{id}/rollback", RollbackAsync);
        writing.MapDelete("/backups/{id}", DeleteBackup);

        return routes;
    }

    private static IResult Read(HttpContext context, UpdateCenter center)
    {
        var caller = context.Caller();
        return caller is not null && (caller.Holds(Scopes.ReadState) || caller.Holds(Scopes.ManageUpdates))
            ? Results.Ok(center.Status()) : Forbidden();
    }

    private static async Task<IResult> BackupsAsync(
        HttpContext context, UpdateCenter center, ILoggerFactory loggers, CancellationToken ct)
    {
        var caller = context.Caller();
        if (caller is null || !(caller.Holds(Scopes.ReadBackup) || caller.Holds(Scopes.ManageAccess) || caller.Holds(Scopes.ManageUpdates)))
        {
            return Forbidden();
        }

        try
        {
            return Results.Ok(await center.BackupsAsync(ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            loggers.CreateLogger(typeof(UpdateEndpoints)).LogWarning(ex, "the update backups could not be listed");
            return BackupFailure(new Failure("backup-list-failed", "the update backups could not be listed"));
        }
    }

    private static async Task<IResult> RollbackAsync(string id, UpdateCenter center, CancellationToken ct)
    {
        var refusal = await center.RollbackAsync(id, ct).ConfigureAwait(false);
        return refusal is null ? Results.Accepted(value: center.Status()) : BackupFailure(refusal);
    }

    private static IResult DeleteBackup(string id, UpdateCenter center)
    {
        var refusal = center.DeleteBackup(id);
        return refusal is null ? Results.NoContent() : BackupFailure(refusal);
    }

    private static IResult Forbidden() =>
        Results.Json(new Failure("forbidden", "the account does not hold a required scope"), statusCode: StatusCodes.Status403Forbidden);

    private static IResult BackupFailure(Failure failure)
    {
        var status = failure.Error switch
        {
            "backup-not-found" => StatusCodes.Status404NotFound,
            "backup-unavailable" or "update-busy" => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError,
        };

        return Results.Json(failure, statusCode: status);
    }

    private static async Task<IResult> CheckAsync(UpdateCenter center, CancellationToken ct) =>
        Results.Ok(await center.CheckAsync(ct).ConfigureAwait(false));

    private static async Task<IResult> SelectAsync(UpdateChannelRequest request, UpdateCenter center, CancellationToken ct)
    {
        var refusal = await center.SelectAsync(request.Channel, ct).ConfigureAwait(false);

        return refusal is null ? Results.Ok(center.Status()) : Results.BadRequest(refusal);
    }

    private static async Task<IResult> ApplyAsync(
        UpdateApplyRequest request,
        UpdateCenter center,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        var version = request.Version?.Trim() ?? string.Empty;
        await center.RefreshAsync(ct).ConfigureAwait(false);
        var refusal = center.Apply(version);
        if (refusal is not null)
        {
            var status = refusal.Error == "update-busy" ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest;

            return Results.Json(refusal, statusCode: status);
        }

        var moving = center.Status();
        loggers.CreateLogger(typeof(UpdateEndpoints))
            .LogInformation("the panel was told to move to {Version} and moves to {Newest}", version, moving.Latest?.Version);

        return Results.Accepted(value: moving);
    }

    private static IResult See(UpdateCenter center)
    {
        var refusal = center.See();

        return refusal is null ? Results.Ok(center.Status()) : Results.Json(refusal, statusCode: StatusCodes.Status409Conflict);
    }
}
