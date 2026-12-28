using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

public sealed record FederationLinkState(bool Enabled, string Status, DateTimeOffset? CheckedAt);

public sealed record FederationProbeTarget(Guid PeerId, string Address, FederationCredentials Credentials, long Revision, bool Consumer);

public sealed partial class FederationStore
{
    private static FederationLinkState LinkState(FederationPeerEntity row) =>
        new(!row.Disabled, row.RemoteBlock == "revoked" ? "revoked" : row.Disabled ? "disabled"
            : row.RemoteBlock ?? row.CheckResult ?? (row.LinkId is null || row.PeerKey is null ? "unsupported" : "pending"),
            row.CheckedUtc is { } at ? Utc(at) : null);

    private IQueryable<FederationPeerEntity> ConsumerLinks() =>
        _db.Set<FederationPeerEntity>().FromSqlRaw("""
            SELECT p.* FROM FederationPeers AS p
            WHERE p.Disabled = 0 AND p.PeerKey IS NOT NULL AND p.LinkId IS NOT NULL
              AND EXISTS (
                  SELECT 1 FROM json_each(p.RolesJson) AS r
                  WHERE json_extract(r.value, '$.role') IN ('amnezia', 'subscriptions', 'updates', 'proxy')
                    AND json_extract(r.value, '$.direction') IN ('receive', 'both')
                    AND NOT EXISTS (
                        SELECT 1 FROM json_each(p.PolicyJson) AS settings
                        WHERE json_extract(settings.value, '$.role') = json_extract(r.value, '$.role')
                          AND json_extract(settings.value, '$.receiveEnabled') = 0))
            """);

    public Task<Guid[]> DueChecksAsync(DateTimeOffset cutoff, int limit, CancellationToken ct) =>
        ConsumerLinks()
            .Where(row => row.RemoteBlock != "revoked" && (row.CheckedUtc == null || row.CheckedUtc <= cutoff.UtcDateTime))
            .OrderBy(row => row.CheckedUtc).ThenBy(row => row.Id).Take(limit).Select(row => row.Id).ToArrayAsync(ct);

    public async Task<FederationProbeTarget?> ProbeTargetAsync(Guid peerId, CancellationToken ct)
    {
        var peer = await FindPeerRowAsync(peerId, ct).ConfigureAwait(false);
        return peer is { Disabled: false, RemoteBlock: not "revoked", LinkId: { } id, PeerKey: { } key }
            ? new FederationProbeTarget(peerId, peer.HttpsAddress, new FederationCredentials(id, key), peer.PolicyRevision,
                ReadPolicy(peer).AutomaticRefresh) : null;
    }

    public async Task<(byte[] Key, string Status)?> ProbeReplyAsync(Guid peerId, string linkId, CancellationToken ct)
    {
        var row = await FindPeerRowAsync(peerId, ct).ConfigureAwait(false);
        if (row?.LinkId == linkId && row.PeerKey is { } key)
        {
            return (key, row.RemoteBlock == "revoked" ? "revoked" : row.Disabled ? "disabled" : "online");
        }

        var retired = await _db.Set<FederationRevocationEntity>().AsNoTracking()
            .SingleOrDefaultAsync(item => item.PeerId == peerId && item.LinkId == linkId, ct).ConfigureAwait(false);
        return retired is null ? null : (retired.PeerKey, "revoked");
    }

    public Task<bool> SetEnabledAsync(Guid peerId, DateTimeOffset pairedAt, bool enabled, CancellationToken ct) =>
        _db.AloneAsync(async () =>
        {
            var peer = await FindPeerRowAsync(peerId, ct).ConfigureAwait(false);
            if (peer is null || peer.PairedUtc != pairedAt.UtcDateTime || peer.RemoteBlock == "revoked")
            {
                return false;
            }

            if (enabled && !ReadPolicy(peer).Roles.Any(role => role.ReceiveCatalog || role.SendCatalog))
            {
                return false;
            }

            if (peer.Disabled != enabled)
            {
                return true;
            }

            await _db.Set<FederationPeerEntity>().Where(row => row.Id == peerId).ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.Disabled, !enabled)
                .SetProperty(row => row.CheckResult, (string?)null)
                .SetProperty(row => row.CheckedUtc, (DateTime?)null), ct).ConfigureAwait(false);
            await ResetLinkDataAsync(peerId, peer.LinkId, ct).ConfigureAwait(false);
            return true;
        }, ct);

    public Task<bool> SaveCheckAsync(FederationProbeTarget target, string result, DateTimeOffset started, CancellationToken ct) =>
        _db.AloneAsync(async () =>
        {
            var peer = await FindPeerRowAsync(target.PeerId, ct).ConfigureAwait(false);
            if (peer is null || peer.Disabled || peer.RemoteBlock == "revoked" || peer.LinkId != target.Credentials.LinkId
                || peer.PolicyRevision != target.Revision || peer.CheckedUtc > started.UtcDateTime)
            {
                return false;
            }

            var block = result switch
            {
                "revoked" => "revoked",
                "disabled" => "remote-disabled",
                "online" => null,
                "offline" or "unsupported" => peer.RemoteBlock,
                _ => throw new ArgumentOutOfRangeException(nameof(result)),
            };
            await _db.Set<FederationPeerEntity>().Where(row => row.Id == target.PeerId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.CheckResult, result)
                    .SetProperty(row => row.CheckedUtc, started.UtcDateTime)
                    .SetProperty(row => row.RemoteBlock, block), ct).ConfigureAwait(false);
            if (block != peer.RemoteBlock)
            {
                await ResetLinkDataAsync(peer.Id, peer.LinkId, ct).ConfigureAwait(false);
            }

            return true;
        }, ct);

    private async Task ResetLinkDataAsync(Guid peerId, string? linkId, CancellationToken ct)
    {
        await _db.Set<FederationPeerEntity>().Where(row => row.Id == peerId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.PolicyRevision, row => row.PolicyRevision + 1)
                .SetProperty(row => row.ServicesJson, (string?)null)
                .SetProperty(row => row.LastAttemptUtc, (DateTime?)null)
                .SetProperty(row => row.LastSuccessUtc, (DateTime?)null)
                .SetProperty(row => row.ExchangeError, (string?)null)
                .SetProperty(row => row.ReceivedJson, (string?)null), ct).ConfigureAwait(false);
        if (linkId is not null)
        {
            await RecoveryTickets(peerId, linkId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            await ReplicaRows(peerId, linkId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            await PublicReplicaRows(peerId, linkId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        }
    }
}
