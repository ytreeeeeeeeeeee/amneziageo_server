using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

public sealed partial class FederationStore
{
    public Task<bool> SetPeerPolicyAsync(Guid peerId, string linkId, FederationPeerPolicy requested, CancellationToken ct) =>
        _db.AloneAsync(
            async () =>
            {
                var link = _db.Set<FederationPeerEntity>().Where(row => row.Id == peerId && row.LinkId == linkId
                    && row.PeerKey != null && row.RemoteBlock != "revoked"
                    && row.PolicyRevision == requested.Revision && row.PolicyRevision < long.MaxValue);
                var peer = await link.AsNoTracking().SingleOrDefaultAsync(ct).ConfigureAwait(false);
                if (peer is null || requested.ForDirections(peer.RolesJson) is not { } policy)
                {
                    return false;
                }

                if (peer.Disabled && policy.Roles.Any(role => role.ReceiveCatalog && role.ReceiveEnabled is null))
                {
                    return false;
                }

                var original = ReadPolicy(peer);
                var disabled = !policy.Roles.Any(role => role.ReceiveCatalog || role.SendCatalog);
                var reset = peer.Disabled != disabled;
                var changedRoles = policy.Roles.Where(role => !original.Roles.Any(item => item.Role == role.Role
                    && item.ReceiveCatalog == role.ReceiveCatalog && (role.ReceiveCatalog || item.SendCatalog == role.SendCatalog)))
                    .Select(role => role.Role).ToHashSet(StringComparer.Ordinal);
                var received = disabled ? null : peer.ReceivedJson;
                var services = disabled ? null : peer.ServicesJson;
                if (!disabled && changedRoles.Count > 0)
                {
                    received = KeepIncoming(received, policy);
                    services = JsonSerializer.Serialize(ReadServices(peer).Where(item => !changedRoles.Contains(item.Role)),
                        FederationPeerPolicy.Json);
                }

                var refresh = reset || changedRoles.Count > 0;
                var json = JsonSerializer.Serialize(policy.Roles.OrderBy(role => role.Role, StringComparer.Ordinal), FederationPeerPolicy.Json);
                var changed = await link.ExecuteUpdateAsync(setters => setters
                    .SetProperty(row => row.Disabled, disabled)
                    .SetProperty(row => row.ServicesJson, services)
                    .SetProperty(row => row.ReceivedJson, received)
                    .SetProperty(row => row.CheckResult, row => reset ? null : row.CheckResult)
                    .SetProperty(row => row.CheckedUtc, row => refresh ? null : row.CheckedUtc)
                    .SetProperty(row => row.LastAttemptUtc, row => refresh ? null : row.LastAttemptUtc)
                    .SetProperty(row => row.LastSuccessUtc, row => reset ? null : row.LastSuccessUtc)
                    .SetProperty(row => row.ExchangeError, row => reset ? null : row.ExchangeError)
                    .SetProperty(row => row.PolicyJson, json)
                    .SetProperty(row => row.AutomaticRefresh, policy.AutomaticRefresh)
                    .SetProperty(row => row.PolicyRevision, row => row.PolicyRevision + 1), ct).ConfigureAwait(false);
                if (changed != 1)
                {
                    return false;
                }

                await RecoveryTickets(peerId, linkId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
                var incoming = policy.Roles.Where(role => role.ReceiveReplicas).Select(role => role.Role).ToArray();
                var originals = policy.Roles.Where(role => role.ReceiveReplicas && role.Own).Select(role => role.Role).ToArray();
                await ReplicaRows(peerId, linkId).Where(row => !originals.Contains(row.Role)).ExecuteDeleteAsync(ct).ConfigureAwait(false);
                await PublicReplicaRows(peerId, linkId).Where(row => !incoming.Contains(row.Role)).ExecuteDeleteAsync(ct).ConfigureAwait(false);
                await RetireGrantsAsync(peerId, linkId, original, policy, ct).ConfigureAwait(false);
                return true;
            },
            ct);

    private static string? KeepIncoming(string? received, FederationPeerPolicy policy)
    {
        if (received is null)
        {
            return null;
        }

        var catalogs = JsonSerializer.Deserialize<JsonElement[]>(received) ?? [];
        var kept = catalogs.Where(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("role", out var name)
            && name.ValueKind == JsonValueKind.String && policy.Roles.Any(role => role.ReceiveCatalog && name.ValueEquals(role.Role))).ToArray();
        return kept.Length == catalogs.Length ? received : JsonSerializer.Serialize(kept);
    }

    private async Task RetireGrantsAsync(Guid peerId, string linkId, FederationPeerPolicy original, FederationPeerPolicy policy,
        CancellationToken ct)
    {
        var own = policy.Roles.Where(role => role.Own).Select(role => role.Role).ToArray();
        if (!own.Contains("subscriptions", StringComparer.Ordinal))
        {
            await ReplicaGrants(peerId, linkId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        }

        await _db.Set<FederationReplicaSelectionEntity>()
            .Where(item => item.PeerId == peerId && item.LinkId == linkId
                && (item.Role == "amnezia" || item.Role == "subscriptions") && !own.Contains(item.Role))
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);

        if (!own.Contains("subscriptions", StringComparer.Ordinal) && original.Roles.Any(role => role.Role == "subscriptions" && role.Own)
            && await _db.Database.SqlQueryRaw<int>(
                "SELECT 1 AS Value FROM sqlite_master WHERE type = 'table' AND name = 'FederationPublicationGrants'")
                .AnyAsync(ct).ConfigureAwait(false))
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM FederationPublicationGrants WHERE PeerId = {peerId} AND LinkId = {linkId}", ct).ConfigureAwait(false);
        }
    }

    private static FederationPeerPolicy ReadPolicy(FederationPeerEntity peer) =>
        FederationPeerPolicy.Read(peer.RolesJson, peer.PolicyJson, peer.PolicyRevision);
}
