using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

public sealed record FederationCredentials(string LinkId, byte[] PeerKey);

public sealed record FederationSigningIdentity(Guid ServerId, byte[] SigningKey);

public sealed record FederationExchangeState(
    FederationPeer Peer, FederationCredentials? Credentials, DateTimeOffset? LastAttemptAt,
    DateTimeOffset? LastSuccessAt, string? Error, string? ReceivedJson)
{
    public FederationLinkState Link { get; init; } = new(true, "pending", null);

    public string? PolicyLinkId { get; init; }

    public FederationServiceResult[] Services { get; init; } = [];

    private readonly FederationPeerPolicy? _policy;

    public FederationPeerPolicy Policy
    {
        get => _policy ?? FederationPeerPolicy.Read(Peer.RolesJson, null, 0);
        init => _policy = value;
    }
}

public sealed partial class FederationStore
{
    public async Task<FederationSigningIdentity> GetSigningIdentityAsync(CancellationToken ct)
    {
        await GetIdentityAsync(ct).ConfigureAwait(false);
        var identity = await SigningIdentityAsync(ct).ConfigureAwait(false);
        if (identity.SigningKey is { } existing)
        {
            return new FederationSigningIdentity(identity.ServerId, existing);
        }

        return await _db.AloneAsync(
            async () =>
            {
                var current = await SigningIdentityAsync(ct).ConfigureAwait(false);
                if (current.SigningKey is { } held)
                {
                    return new FederationSigningIdentity(current.ServerId, held);
                }

                using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var key = signer.ExportPkcs8PrivateKey();
                await _db.Set<FederationIdentityEntity>().Where(row => row.Id == IdentityRowId)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SigningKey, key), ct).ConfigureAwait(false);
                return new FederationSigningIdentity(current.ServerId, key);
            },
            ct).ConfigureAwait(false);
    }

    public async Task<FederationExchangeState?> FindExchangeAsync(Guid peerId, CancellationToken ct)
    {
        var row = await FindPeerRowAsync(peerId, ct).ConfigureAwait(false);
        return row is null ? null : ExchangeView(row);
    }

    public async Task<FederationExchangeState[]> ListExchangeAsync(CancellationToken ct)
    {
        var peers = await _db.Set<FederationPeerEntity>().AsNoTracking()
            .OrderBy(row => row.PairedUtc).ThenBy(row => row.Id).ToArrayAsync(ct).ConfigureAwait(false);
        return [.. peers.Select(ExchangeView)];
    }

    public Task<Guid[]> DueExchangesAsync(DateTimeOffset cutoff, int limit, CancellationToken ct) =>
        ConsumerLinks()
            .Where(row => row.RemoteBlock == null && (row.LastAttemptUtc == null || row.LastAttemptUtc <= cutoff.UtcDateTime))
            .OrderBy(row => row.LastAttemptUtc).ThenBy(row => row.Id)
            .Select(row => row.Id).Take(limit).ToArrayAsync(ct);

    public Task<long> ReserveExchangeRevisionAsync(Guid peerId, string linkId, CancellationToken ct, long? policyRevision = null) =>
        _db.AloneAsync(
            async () =>
            {
                var link = Link(peerId, linkId, policyRevision).Where(row => row.SendRevision < long.MaxValue);
                var changed = await link.ExecuteUpdateAsync(
                    setters => setters.SetProperty(row => row.SendRevision, row => row.SendRevision + 1), ct).ConfigureAwait(false);
                return changed == 0 ? 0 : await link.Select(row => row.SendRevision).SingleAsync(ct).ConfigureAwait(false);
            },
            ct);

    public async Task<bool> ReceiveExchangeAsync(
        Guid peerId, string linkId, long revision, string receivedJson, DateTimeOffset now, CancellationToken ct, long? policyRevision = null)
    {
        var changed = await Link(peerId, linkId, policyRevision).Where(row => row.ReceiveRevision < revision)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ReceiveRevision, revision)
                .SetProperty(row => row.ReceivedJson, receivedJson)
                .SetProperty(row => row.LastSuccessUtc, now.UtcDateTime)
                .SetProperty(row => row.ExchangeError, (string?)null), ct).ConfigureAwait(false);
        return changed == 1;
    }

    public Task RecordExchangeAttemptAsync(
        Guid peerId, string linkId, DateTimeOffset attempt, string? error, CancellationToken ct, long? policyRevision = null) =>
        Link(peerId, linkId, policyRevision).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.LastAttemptUtc, attempt.UtcDateTime)
            .SetProperty(row => row.ExchangeError, row => error == "invalid" && row.LastSuccessUtc > attempt.UtcDateTime
                ? row.ExchangeError : error)
            .SetProperty(row => row.ReceivedJson, row => error == "unauthorized" && row.LastSuccessUtc <= attempt.UtcDateTime
                ? null : row.ReceivedJson), ct);

    private Task<FederationIdentityEntity> SigningIdentityAsync(CancellationToken ct) =>
        _db.Set<FederationIdentityEntity>().AsNoTracking().SingleAsync(row => row.Id == IdentityRowId, ct);

    private IQueryable<FederationPeerEntity> Link(Guid peerId, string linkId, long? policyRevision = null) =>
        _db.Set<FederationPeerEntity>().Where(row => !row.Disabled && row.RemoteBlock == null && row.Id == peerId && row.LinkId == linkId && row.PeerKey != null
            && (!policyRevision.HasValue || row.PolicyRevision == policyRevision));

    private FederationExchangeState ExchangeView(FederationPeerEntity row)
    {
        var policy = ReadPolicy(row);
        var link = LinkState(row);
        if (!policy.AutomaticRefresh && link.Status == "online" && link.CheckedAt < _time.GetUtcNow().AddMinutes(-2))
        {
            link = link with { Status = "stale" };
        }

        return new FederationExchangeState(View(row), !row.Disabled && row.RemoteBlock is null && row.LinkId is { } id && row.PeerKey is { } key ? new FederationCredentials(id, key) : null,
            row.LastAttemptUtc is { } attempt ? Utc(attempt) : null, row.LastSuccessUtc is { } success ? Utc(success) : null,
            row.ExchangeError, row.ReceivedJson)
        {
            PolicyLinkId = row.PeerKey is not null && row.RemoteBlock != "revoked" ? row.LinkId : null,
            Services = ReadServices(row),
            Policy = row.Disabled ? policy.WithoutDirections() : policy,
            Link = link,
        };
    }
}
