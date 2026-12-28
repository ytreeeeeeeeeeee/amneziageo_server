using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Dal;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Api.Diagnostics;

internal sealed record BootRepair(string Target, string[] Plan);

internal static class BootEndpoints
{
    internal static void MapBoot(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/host/boot").RequireScope(Scopes.ManageAccess);
        group.MapGet("", ReadAsync);
        group.MapPost("/repair", RepairAsync).RequireScope(Scopes.ManageUpdates);
    }

    private static async Task<IResult> ReadAsync(bool? refresh, HttpContext http, BootHealth boot,
        AccountManager accounts, AppDbContext db, TimeProvider time, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var status = await boot.ReadAsync(refresh == true, ct).ConfigureAwait(false);
        var caller = http.Caller()!;
        var allowed = status.CanRepair && caller.Holds(Scopes.ManageUpdates)
            && await IsAdministratorAsync(caller, accounts, db, time, ct).ConfigureAwait(false);
        return Results.Ok(status with { CanRepair = allowed });
    }

    private static async Task<IResult> RepairAsync(BootRepair request, HttpContext http, BootHealth boot,
        AccountManager accounts, AppDbContext db, TimeProvider time, CancellationToken ct)
    {
        var caller = http.Caller()!;
        if (!await IsAdministratorAsync(caller, accounts, db, time, ct).ConfigureAwait(false))
        {
            return Results.Json(new Failure("forbidden", "an administrator session is required"),
                statusCode: StatusCodes.Status403Forbidden);
        }

        var (status, error) = await boot.StartAsync(request, caller.Name, ct).ConfigureAwait(false);
        return status is null
            ? Results.Conflict(new Failure(error, "check the boot status and confirm the current plan"))
            : Results.Accepted(value: status);
    }

    private static async Task<bool> IsAdministratorAsync(Principal caller, AccountManager accounts, AppDbContext db,
        TimeProvider time, CancellationToken ct)
    {
        if (caller.Scheme == AuthScheme.ApiToken || caller.SessionId <= 0)
        {
            return false;
        }

        var session = await db.Sessions.AsNoTracking().FirstOrDefaultAsync(row => row.Id == caller.SessionId, ct)
            .ConfigureAwait(false);
        if (session is null || session.UserId != caller.Id || session.EndedUtc is not null
            || session.Scheme != caller.Scheme || session.AbsoluteEndUtc <= time.GetUtcNow())
        {
            return false;
        }

        var user = await accounts.FindAsync(caller.Name, ct).ConfigureAwait(false);
        return user is { Record.IsEnabled: true, Record.MustChangePassword: false }
            && user.Record.Id == caller.Id && Roles.IsBuiltin(user.Role);
    }
}
