using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Updates;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record ReleaseLinkedSource(Guid Id, string Url, bool Receive, bool Send, bool Enabled);

internal interface IReleaseLinkedAccess
{
    IResult? Check(bool changesPublication);

    Task AuditAsync(Guid id, FederationPeerPolicy policy, CancellationToken ct);
}

internal sealed class ReleaseLinkedSources
{
    private readonly FederationStore _store;
    private readonly FederationOperations _operations;
    private readonly IFederationAvailability _availability;
    private readonly FederationChanges? _changes;
    private readonly IReleaseLinkedAccess? _access;
    private readonly bool _standalone;

    /// <summary>
    /// ctor
    /// </summary>
    public ReleaseLinkedSources(
        FederationStore store,
        FederationOperations operations,
        IFederationAvailability availability,
        FederationChanges? changes = null,
        IReleaseLinkedAccess? access = null,
        StandaloneFederationOptions? standalone = null)
    {
        _store = store;
        _operations = operations;
        _availability = availability;
        _changes = changes;
        _access = access;
        _standalone = standalone is { Role: "updates", IsEnabled: true };
    }

    internal async Task<ReleaseLinkedSource[]> ListAsync(CancellationToken ct)
    {
        var peers = await _store.ListExchangeAsync(ct).ConfigureAwait(false);
        var sources = new List<ReleaseLinkedSource>();
        foreach (var state in peers)
        {
            if (Source(state) is { } source)
            {
                sources.Add(source);
            }
        }

        return [.. sources];
    }

    internal async Task<IResult?> ChangeAsync(
        Guid id,
        bool? enabled,
        bool remove,
        CancellationToken ct)
    {
        if (_access is null && !_standalone)
        {
            return Results.Unauthorized();
        }

        if (_access?.Check(false) is { } denied)
        {
            return denied;
        }

        if (id == Guid.Empty || !remove && enabled is null || remove && enabled == true)
        {
            return Results.BadRequest();
        }

        using var hold = _operations.TryHold(id);
        if (hold is null)
        {
            var busy = new UpdateFailure("federation-busy", "Another operation for this server is in progress.");
            return Results.Conflict(busy);
        }

        var state = await _store.FindExchangeAsync(id, ct).ConfigureAwait(false);
        if (state is null || Source(state) is not { } source)
        {
            return Results.NotFound();
        }

        if (!state.Link.Enabled || state.PolicyLinkId is not { } link)
        {
            return Unavailable();
        }

        if (!remove && enabled == source.Enabled)
        {
            return null;
        }

        var current = state.Policy.Roles.Single(role => role.Role == "updates");
        var resume = enabled == true;
        var pause = resume ? null : new FederationUpdatePause(source.Receive, source.Send, remove);
        var updated = current with
        {
            SendCatalog = resume && source.Send,
            ReceiveEnabled = resume && source.Receive,
            ReceiveCatalog = resume && source.Receive,
            UpdatePause = pause,
        };
        if (current.PublishToClients && current.SendCatalog != updated.SendCatalog && _access?.Check(true) is { } forbidden)
        {
            return forbidden;
        }

        var proposed = state.Policy with
        {
            Roles = [.. state.Policy.Roles.Select(role => role.Role == "updates" ? updated : role)],
        };
        var requested = proposed.ForDirections(state.Peer.RolesJson);
        if (requested is null || !await _availability.AllowsEditAsync(state.Policy, requested, ct).ConfigureAwait(false))
        {
            return Unavailable();
        }

        if (!await _store.SetUpdateRoleAsync(id, link, state.Policy.Revision, updated, ct).ConfigureAwait(false))
        {
            return Unavailable();
        }

        if (_access is not null)
        {
            var written = requested with { Revision = state.Policy.Revision + 1 };
            await _access.AuditAsync(id, written, CancellationToken.None).ConfigureAwait(false);
        }

        var after = await _store.FindExchangeAsync(id, CancellationToken.None).ConfigureAwait(false);
        if (after is not null)
        {
            _changes?.PolicyChanged(state, after);
        }

        return null;
    }

    private static ReleaseLinkedSource? Source(FederationExchangeState state)
    {
        var roles = FederationSync.Roles(state);
        var paired = roles.SingleOrDefault(role => role.Role == "updates");
        var policy = state.Policy.Roles.SingleOrDefault(role => role.Role == "updates");
        var address = FederationProtocol.Address(state.Peer.HttpsAddress);
        if (paired is null || policy is null || policy.UpdatePause?.Removed == true || address is null)
        {
            return null;
        }

        var active = policy.ReceiveCatalog || policy.SendCatalog;
        var receive = active ? policy.ReceiveCatalog : policy.UpdatePause?.Receive ?? paired.Direction is "receive" or "both";
        var send = active ? policy.SendCatalog : policy.UpdatePause?.Send ?? paired.Direction is "send" or "both";
        var enabled = active && state.Link.Enabled && state.PolicyLinkId is not null;
        var url = address.GetLeftPart(UriPartial.Authority);
        return new ReleaseLinkedSource(state.Peer.Id, url, receive, send, enabled);
    }

    private static IResult Unavailable()
    {
        var fault = new UpdateFailure("federation-policy-changed", "Check the link and its permissions in Linked servers.");
        return Results.Conflict(fault);
    }
}
