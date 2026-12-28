using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

public sealed partial class FederationStore
{
    /// <summary>
    /// Changes only the update role of an enabled link.
    /// </summary>
    public Task<bool> SetUpdateRoleAsync(
        Guid peerId,
        string linkId,
        long revision,
        FederationRolePolicy updates,
        CancellationToken ct) =>
        _db.AloneAsync(
            async () =>
            {
                var link = _db.Set<FederationPeerEntity>().Where(row =>
                    row.Id == peerId && row.LinkId == linkId && row.PeerKey != null && !row.Disabled
                    && row.RemoteBlock != "revoked" && row.PolicyRevision == revision && row.PolicyRevision < long.MaxValue);
                var peer = await link.AsNoTracking().SingleOrDefaultAsync(ct).ConfigureAwait(false);
                if (peer is null || updates.Role != "updates")
                {
                    return false;
                }

                var current = ReadPolicy(peer);
                var previous = current.Roles.SingleOrDefault(role => role.Role == "updates");
                if (previous is null || previous.PublishToClients != updates.PublishToClients)
                {
                    return false;
                }

                var proposed = current with
                {
                    Roles = [.. current.Roles.Select(role => role.Role == "updates" ? updates : role)],
                };
                if (proposed.ForDirections(peer.RolesJson) is not { } policy)
                {
                    return false;
                }

                var json = JsonSerializer.Serialize(policy.Roles, FederationPeerPolicy.Json);
                var catalogs = WithoutUpdates(peer.ReceivedJson);
                var services = WithoutUpdates(peer.ServicesJson);
                var changed = await link.ExecuteUpdateAsync(setters => setters
                    .SetProperty(row => row.ServicesJson, services)
                    .SetProperty(row => row.ReceivedJson, catalogs)
                    .SetProperty(row => row.PolicyJson, json)
                    .SetProperty(row => row.AutomaticRefresh, policy.AutomaticRefresh)
                    .SetProperty(row => row.PolicyRevision, row => row.PolicyRevision + 1), ct).ConfigureAwait(false);
                return changed == 1;
            },
            ct);

    private static string? WithoutUpdates(string? json)
    {
        if (json is null)
        {
            return null;
        }

        var rows = JsonSerializer.Deserialize<JsonElement[]>(json) ?? [];
        var kept = rows.Where(row => row.ValueKind != JsonValueKind.Object
            || !row.TryGetProperty("role", out var name) || name.ValueKind != JsonValueKind.String
            || !name.ValueEquals("updates")).ToArray();
        return rows.Length == kept.Length ? json : JsonSerializer.Serialize(kept);
    }
}
