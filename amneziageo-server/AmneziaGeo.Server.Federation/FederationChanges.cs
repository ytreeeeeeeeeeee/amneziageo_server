using System.Text.Json.Serialization;
using System.Threading.Channels;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.Mvc;

namespace AmneziaGeo.Server.Api.Federation;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FederationChangeNotice(string Purpose, Guid SenderId, Guid RecipientId, string LinkId,
    DateTimeOffset SentAt, string[] Roles);

internal sealed record FederationChange(Guid PeerId, string? LinkId, string Role, bool Pull = false, bool Withdraw = false);

internal sealed class FederationChanges
{
    private readonly Lock _gate = new();
    private readonly Channel<bool> _ready = Channel.CreateBounded<bool>(1);
    private readonly HashSet<FederationChange> _pending = [];
    private readonly Dictionary<(Guid Sender, string Link), DateTimeOffset> _latest = [];

    internal void Publish(params string[] roles)
    {
        foreach (var role in roles)
        {
            Enqueue(new FederationChange(Guid.Empty, null, role));
        }
    }

    internal void Selected(Guid id, string link, string role) => Enqueue(new FederationChange(id, link, role));

    internal void PolicyChanged(FederationExchangeState before, FederationExchangeState after)
    {
        if (after.PolicyLinkId is not { } link || before.PolicyLinkId != link)
        {
            return;
        }

        foreach (var role in after.Policy.Roles)
        {
            var previous = before.Policy.Roles.SingleOrDefault(item => item.Role == role.Role);
            if (previous == role)
            {
                continue;
            }

            if (role.SendCatalog || previous?.SendCatalog == true)
            {
                Enqueue(new FederationChange(after.Peer.Id, link, role.Role, Withdraw: !role.SendCatalog));
            }

            if (role.ReceiveCatalog)
            {
                Enqueue(new FederationChange(after.Peer.Id, link, role.Role, Pull: true));
            }
        }
    }

    internal void Received(FederationChangeNotice notice, DateTimeOffset now)
    {
        lock (_gate)
        {
            var key = (notice.SenderId, notice.LinkId);
            if (_latest.TryGetValue(key, out var previous) && previous >= notice.SentAt)
            {
                return;
            }

            foreach (var stale in _latest.Where(entry => entry.Value < now - FederationSignatures.MessageLifetime).ToArray())
            {
                _latest.Remove(stale.Key);
            }

            _latest[key] = notice.SentAt;
            foreach (var role in notice.Roles)
            {
                Enqueue(new FederationChange(notice.SenderId, notice.LinkId, role, Pull: true));
            }
        }
    }

    private void Enqueue(FederationChange change)
    {
        lock (_gate)
        {
            if (_pending.Add(change))
            {
                _ready.Writer.TryWrite(true);
            }
        }
    }

    internal ValueTask<bool> WaitAsync(CancellationToken ct) => _ready.Reader.WaitToReadAsync(ct);

    internal FederationChange[] Take()
    {
        lock (_gate)
        {
            _ready.Reader.TryRead(out _);
            var batch = _pending.ToArray();
            _pending.Clear();
            return batch;
        }
    }
}

internal sealed class FederationNotifications(FederationStore store, FederationChanges changes, FederationSignatures signatures,
    IFederationTransport transport, TimeProvider time, ILogger<FederationNotifications> logger)
{
    private const string Purpose = "settings-changed-v1";

    internal async Task<bool> AcceptAsync(FederationSignedMessage request, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (request.SenderId == Guid.Empty
            || await store.ProbeTargetAsync(request.SenderId, ct).ConfigureAwait(false) is not { Consumer: true } target
            || signatures.VerifyDocument<FederationChangeNotice>(request, target.Credentials.PeerKey, 1024) is not
                { Purpose: Purpose, Roles.Length: > 0 and <= 4 } notice
            || !notice.Roles.All(FederationProtocol.Known)
            || notice.SenderId != target.PeerId || notice.LinkId != target.Credentials.LinkId
            || !FederationSignatures.Fresh(notice.SentAt, now)
            || notice.RecipientId != await store.GetIdentityAsync(ct).ConfigureAwait(false)
            || await store.FindExchangeAsync(target.PeerId, ct).ConfigureAwait(false) is not { } peer
            || peer.PolicyLinkId != notice.LinkId)
        {
            return false;
        }

        var incoming = peer.Policy.Roles.Where(role => role.ReceiveCatalog && notice.Roles.Contains(role.Role))
            .Select(role => role.Role).ToArray();
        if (incoming.Length == 0)
        {
            return false;
        }

        changes.Received(notice with { Roles = incoming }, now);
        return true;
    }

    internal async Task SendAsync(FederationExchangeState peer, string[] roles, CancellationToken ct)
    {
        if (peer.PolicyLinkId is not { } link || !FederationProtocol.ValidToken(link)
            || FederationProtocol.Address(peer.Peer.HttpsAddress) is not { } address)
        {
            return;
        }

        var identity = await store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        var notice = new FederationChangeNotice(Purpose, identity.ServerId, peer.Peer.Id, link, time.GetUtcNow(), roles);
        var result = await transport.CallAsync<bool>(address, "changed", null,
            FederationSignatures.SignDocument(identity, notice), ct).ConfigureAwait(false);
        if (result?.Data != true)
        {
            logger.LogDebug("Linked server {PeerId} did not acknowledge a change, status {Status}", peer.Peer.Id, result?.Status);
        }
    }

    internal static async Task<IResult> ChangedAsync(HttpContext http, FederationSignedMessage request,
        [FromServices] FederationNotifications notifications, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        return http.Request.IsHttps && await notifications.AcceptAsync(request, ct).ConfigureAwait(false)
            ? Results.Ok(true) : Results.StatusCode(StatusCodes.Status403Forbidden);
    }
}
