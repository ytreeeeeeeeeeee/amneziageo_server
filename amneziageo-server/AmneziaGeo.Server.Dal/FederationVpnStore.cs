using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

public sealed partial class FederationStore
{
    public async Task<FederationReplica[]> PublicVpnReplicasAsync(
        Guid peerId, string linkId, long policyRevision, DateTimeOffset cutoff, CancellationToken ct)
    {
        var peers = Link(peerId, linkId, policyRevision).Where(row => row.ExchangeError != "unauthorized");
        var rows = await PublicReplicaRows(peerId, linkId).AsNoTracking()
            .Where(row => row.ReceivedUtc >= cutoff.UtcDateTime && row.Role == "amnezia")
            .Join(peers, row => row.PeerId, peer => peer.Id,
                (row, peer) => new { row.TokenHash, row.Body, peer.RolesJson, peer.PolicyJson })
            .Take(MaxReplicaGrants).ToArrayAsync(ct).ConfigureAwait(false);
        if (rows.Length == 0 || !ReadRolePolicies(rows[0].RolesJson, rows[0].PolicyJson)
            .Any(role => role is { Role: "amnezia", ReceiveCatalog: true, ReceiveReplicas: true, ServeReplicas: true }))
        {
            return [];
        }

        return [.. rows.Select(row => new FederationReplica(row.TokenHash, row.Body, "amnezia", Extended: true, PublicOnly: true))];
    }
}
