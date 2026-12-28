using System.Text.Json;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.ClientUpdates;

internal sealed class ReleaseLinkedAccess : IReleaseLinkedAccess
{
    private readonly IHttpContextAccessor _context;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _time;

    /// <summary>
    /// ctor
    /// </summary>
    public ReleaseLinkedAccess(
        IHttpContextAccessor context,
        IAuditLog audit,
        TimeProvider time)
    {
        _context = context;
        _audit = audit;
        _time = time;
    }

    public IResult? Check(bool changesPublication)
    {
        var http = _context.HttpContext;
        if (http is null || http.Caller() is not { } caller)
        {
            return Results.Unauthorized();
        }

        if (!caller.Holds(Scopes.ManageClientUpdates) || !caller.Holds(Scopes.ManageAccess)
            || !caller.Holds(Scopes.ManageRouting) || changesPublication && !caller.Holds(Scopes.ManageClients))
        {
            var forbidden = new Failure("forbidden", "The account cannot change these link permissions.");
            return Results.Json(forbidden, statusCode: StatusCodes.Status403Forbidden);
        }

        if (changesPublication && !http.Request.IsHttps)
        {
            var insecure = new Failure("federation-replica-https", "Manage publication using HTTPS.");
            return Results.Json(insecure, statusCode: StatusCodes.Status403Forbidden);
        }

        return null;
    }

    public Task AuditAsync(Guid id, FederationPeerPolicy policy, CancellationToken ct)
    {
        var http = _context.HttpContext!;
        var caller = http.Caller()!;
        var now = _time.GetUtcNow();
        var target = id.ToString();
        var detail = JsonSerializer.Serialize(policy, FederationProtocol.Json);
        var address = http.Address();
        return _audit.WriteAsync(now, caller.Id, caller.Scheme, "federation.policy", target, detail, address, ct);
    }
}
