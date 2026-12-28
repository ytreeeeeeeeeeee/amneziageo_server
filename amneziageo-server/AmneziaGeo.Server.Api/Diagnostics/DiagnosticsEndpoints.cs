using System.Runtime.InteropServices;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Components;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Core.Diagnostics;
using AmneziaGeo.Server.Dal;
using Microsoft.Data.Sqlite;

namespace AmneziaGeo.Server.Api.Diagnostics;

/// <summary>
/// The versions of what the panel runs on.
/// </summary>
public sealed record DiagnosticsResponse(string Runtime, string Distribution, string Kernel, string Wstunnel)
{
    public IReadOnlyList<TunnelAddressConflict> AddressConflicts { get; init; } = [];
}

public sealed record JournalLevelRequest(string? MinimumLevel);

/// <summary>
/// The routes the panel reports on itself through.
/// </summary>
public static class DiagnosticsEndpoints
{
    /// <summary>
    /// Maps the routes of the diagnostics.
    /// </summary>
    public static IEndpointRouteBuilder MapDiagnostics(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var reading = routes.MapGroup("/api/diagnostics").RequireScope(Scopes.ManageAccess);
        reading.MapGet("/", ReadAsync);
        reading.MapGet("/log", Log);
        reading.MapGet("/log/level", (PanelJournal journal) => new JournalLevelRequest(journal.MinimumLevel.ToString()));
        reading.MapPut("/log/level", SetLevel);

        return routes;
    }

    private static IResult SetLevel(JournalLevelRequest request, JournalHost host, ILogger<JournalHost> logger)
    {
        if (PanelJournal.Level(request.MinimumLevel) is not { } level)
        {
            return BadLevel();
        }

        try
        {
            host.SetMinimumLevel(level);
            return Results.Ok(new JournalLevelRequest(level.ToString()));
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "The journal minimum level could not be saved");
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static IResult BadLevel() => Results.BadRequest(new Failure("bad-log-level", "Unknown journal level"));

    private static IResult Log(Guid? reference, string? level, PanelJournal journal, JournalRecords records,
        ILogger<JournalHost> logger, bool orHigher = false)
    {
        if (reference is null && string.IsNullOrEmpty(level))
        {
            return Results.Ok(journal.Latest());
        }

        var selected = PanelJournal.Level(level);
        try
        {
            if (reference is { } id)
            {
                var entry = journal.Find(id) ?? records.Find(id);
                return Results.Ok(entry is null ? Array.Empty<JournalEntry>() : new[] { entry });
            }

            return selected is { } requested
                ? Results.Ok(journal.Filter(records, requested, orHigher))
                : BadLevel();
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "The journal file could not be read");
            return Results.Ok(reference is null && selected is { } requested
                ? journal.Filter(null, requested, orHigher)
                : Array.Empty<JournalEntry>());
        }
    }

    private static async Task<IResult> ReadAsync(AppDbContext db, HttpContext http, CancellationToken ct)
    {
        var roles = http.RequestServices.GetService<LocalComponents>()?.Roles;
        var wstunnel = roles is { Amnezia: false, Proxy: false }
            ? string.Empty
            : await HostVersions.WstunnelAsync(ct).ConfigureAwait(false);

        return Results.Ok(new DiagnosticsResponse(
            RuntimeInformation.FrameworkDescription,
            HostVersions.Distribution(),
            HostVersions.Kernel(),
            wstunnel)
        {
            AddressConflicts = roles?.Amnezia == false
                ? []
                : await TunnelAddressConflicts.ListAsync(db, ct).ConfigureAwait(false),
        });
    }
}
