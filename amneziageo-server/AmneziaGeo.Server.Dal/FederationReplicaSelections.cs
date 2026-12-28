using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

public sealed record FederationReplicaGroupSelection(long AnchorClientId, Guid? GrantId, string? Version);

public sealed record FederationReplicaGroupGrant(
    Guid Id, long AnchorClientId, byte[] TokenHash, byte[] SourceTokenHash, bool PublicOnly = false);

public sealed record FederationReplicaMintedGroup(Guid Id, long AnchorClientId, string Token);

public sealed record FederationReplicaSavedGrants(FederationReplicaMintedGrant[] Clients, FederationReplicaMintedGroup[] Groups);

public sealed partial class FederationStore
{
    public const int MaxReplicaMembers = 64;

    private const string SubscriptionClientsRole = "subscription-clients";

    public Task<FederationReplicaGroupGrant[]> GetReplicaGroupGrantsAsync(
        Guid peerId, string linkId, CancellationToken ct, bool publicOnly = false) =>
        GetReplicaSelectionsAsync(peerId, linkId, "subscriptions", ct, publicOnly);

    public Task<FederationReplicaSavedGrants?> SetReplicaSelectionsAsync(
        Guid peerId, string linkId, IReadOnlyCollection<long> clientIds, IReadOnlyCollection<long> expectedClientIds,
        IReadOnlyCollection<FederationReplicaGroupSelection> groups, IReadOnlyCollection<Guid> expectedGroupIds,
        CancellationToken ct, string role = "subscriptions", bool publicOnly = false) =>
        _db.AloneAsync(
            async () =>
            {
                if (clientIds.Count + groups.Count > MaxReplicaGrants
                    || clientIds.Distinct().Count() != clientIds.Count
                    || !await CanGrantReplicasAsync(peerId, linkId, role, ct, publicOnly).ConfigureAwait(false))
                {
                    return null;
                }

                var opposite = await CountReplicaSelectionsAsync(peerId, linkId, role, ct, !publicOnly).ConfigureAwait(false);
                if (clientIds.Count + groups.Count + opposite > MaxReplicaGrants)
                {
                    return null;
                }

                return role switch
                {
                    "subscriptions" => await SetSubscriptionsAsync(peerId, linkId, clientIds, expectedClientIds,
                        groups, expectedGroupIds, ct, publicOnly).ConfigureAwait(false),
                    "amnezia" when groups.Count == 0 && expectedGroupIds.Count == 0 =>
                        await SaveClientSelectionsAsync(peerId, linkId, role, clientIds, expectedClientIds, ct, publicOnly)
                            .ConfigureAwait(false) is { } saved ? new FederationReplicaSavedGrants(saved, []) : null,
                    _ => null,
                };
            },
            ct);

    public static string ReplicaGroupVersion(string subscriptionId, IEnumerable<long> memberIds)
    {
        var ids = memberIds.Order().ToArray();
        var input = new byte[TokenBytes + sizeof(long) * ids.Length];
        RefreshTokenStore.Fingerprint(subscriptionId).CopyTo(input, 0);
        for (var index = 0; index < ids.Length; index++)
        {
            BinaryPrimitives.WriteInt64BigEndian(input.AsSpan(TokenBytes + sizeof(long) * index), ids[index]);
        }

        return Convert.ToHexStringLower(SHA256.HashData(input));
    }

    private async Task<int> CountReplicaSelectionsAsync(Guid peerId, string linkId, string role, CancellationToken ct, bool publicOnly)
    {
        var clients = await GetReplicaGrantsAsync(peerId, linkId, ct, role, publicOnly).ConfigureAwait(false);
        var groups = role == "subscriptions"
            ? await GetReplicaGroupGrantsAsync(peerId, linkId, ct, publicOnly).ConfigureAwait(false) : [];
        return clients.Length + groups.Length;
    }

    private async Task<FederationReplicaGroupGrant[]> GetReplicaSelectionsAsync(
        Guid peerId, string linkId, string role, CancellationToken ct, bool publicOnly)
    {
        var grants = await ReplicaSelections(peerId, linkId, SelectionRole(role, publicOnly)).AsNoTracking()
            .Join(_db.Clients, grant => grant.AnchorClientId, client => client.Id,
                (grant, client) => new { Grant = grant, client.SubscriptionId })
            .Join(Link(peerId, linkId), item => item.Grant.PeerId, peer => peer.Id,
                (item, peer) => new { item.Grant, item.SubscriptionId, peer.RolesJson, peer.PolicyJson })
            .OrderBy(item => item.Grant.AnchorClientId)
            .ToArrayAsync(ct).ConfigureAwait(false);

        var pairedRole = role == SubscriptionClientsRole ? "subscriptions" : role;
        return [.. grants
            .Where(item => CanGrantReplicas(item.RolesJson, item.PolicyJson, pairedRole, publicOnly)
                && (role == "amnezia" || item.SubscriptionId.Length > 0)
                && CryptographicOperations.FixedTimeEquals(item.Grant.SourceTokenHash, RefreshTokenStore.Fingerprint(item.SubscriptionId)))
            .Select(item => new FederationReplicaGroupGrant(
                item.Grant.Id, item.Grant.AnchorClientId, item.Grant.TokenHash, item.Grant.SourceTokenHash, publicOnly))];
    }

    private async Task<FederationReplicaSavedGrants?> SetSubscriptionsAsync(
        Guid peerId, string linkId, IReadOnlyCollection<long> clientIds, IReadOnlyCollection<long> expectedClientIds,
        IReadOnlyCollection<FederationReplicaGroupSelection> groups, IReadOnlyCollection<Guid> expectedGroupIds,
        CancellationToken ct, bool publicOnly)
    {
        var role = SelectionRole("subscriptions", publicOnly);
        var current = await GetReplicaGroupGrantsAsync(peerId, linkId, ct, publicOnly).ConfigureAwait(false);
        var existing = current.Select(item => item.Id).ToHashSet();
        var kept = groups.Select(item => item.GrantId).OfType<Guid>().ToHashSet();
        if (existing.Count != expectedGroupIds.Count || !existing.SetEquals(expectedGroupIds)
            || kept.Count != groups.Count(item => item.GrantId.HasValue) || !kept.IsSubsetOf(existing))
        {
            return null;
        }

        var sourceHashes = current.Where(item => kept.Contains(item.Id))
            .Select(item => Convert.ToHexString(item.SourceTokenHash)).ToHashSet(StringComparer.Ordinal);
        var added = new List<FederationReplicaSelectionEntity>();
        var minted = new List<FederationReplicaMintedGroup>();
        foreach (var selection in groups.Where(item => !item.GrantId.HasValue))
        {
            var source = await _db.Clients.AsNoTracking().Where(item => item.Id == selection.AnchorClientId)
                .Select(item => item.SubscriptionId).SingleOrDefaultAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(source))
            {
                return null;
            }

            var memberIds = await _db.Clients.AsNoTracking().Where(item => item.SubscriptionId == source)
                .OrderBy(item => item.Id).Select(item => item.Id).Take(MaxReplicaMembers + 1).ToArrayAsync(ct).ConfigureAwait(false);
            var fingerprint = RefreshTokenStore.Fingerprint(source);
            if (memberIds.Length is < 2 or > MaxReplicaMembers
                || !string.Equals(selection.Version, ReplicaGroupVersion(source, memberIds), StringComparison.Ordinal)
                || !sourceHashes.Add(Convert.ToHexString(fingerprint)))
            {
                return null;
            }

            var grant = NewSelection(peerId, linkId, role, memberIds[0], fingerprint, out var token);
            added.Add(grant);
            minted.Add(new FederationReplicaMintedGroup(grant.Id, selection.AnchorClientId, token));
        }

        var singles = await SaveSubscriptionClientsAsync(peerId, linkId, clientIds, expectedClientIds, ct, publicOnly).ConfigureAwait(false);
        if (singles is null)
        {
            return null;
        }

        await ReplicaSelections(peerId, linkId, role).Where(item => !kept.Contains(item.Id))
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await AddReplicaRowsAsync(added, ct).ConfigureAwait(false);
        return new FederationReplicaSavedGrants(singles, [.. minted]);
    }

    private async Task<FederationReplicaMintedGrant[]?> SaveClientSelectionsAsync(
        Guid peerId, string linkId, string role, IReadOnlyCollection<long> clientIds, IReadOnlyCollection<long> expectedClientIds,
        CancellationToken ct, bool publicOnly)
    {
        var storedRole = SelectionRole(role, publicOnly);
        var current = await GetReplicaSelectionsAsync(peerId, linkId, role, ct, publicOnly).ConfigureAwait(false);
        var existing = current.Select(item => item.AnchorClientId).ToHashSet();
        if (existing.Count != expectedClientIds.Count || !existing.SetEquals(expectedClientIds))
        {
            return null;
        }

        var addedIds = clientIds.Where(id => !existing.Contains(id)).ToArray();
        var sources = await _db.Clients.AsNoTracking()
            .Where(item => addedIds.Contains(item.Id) && (role == "amnezia" || item.SubscriptionId != ""))
            .OrderBy(item => item.Id).Select(item => new { item.Id, item.SubscriptionId }).ToArrayAsync(ct).ConfigureAwait(false);
        if (sources.Length != addedIds.Length)
        {
            return null;
        }

        var added = new List<FederationReplicaSelectionEntity>();
        var minted = new List<FederationReplicaMintedGrant>();
        foreach (var source in sources)
        {
            var grant = NewSelection(peerId, linkId, storedRole, source.Id,
                RefreshTokenStore.Fingerprint(source.SubscriptionId), out var token);
            added.Add(grant);
            minted.Add(new FederationReplicaMintedGrant(source.Id, token));
        }

        await ReplicaSelections(peerId, linkId, storedRole).Where(item => !clientIds.Contains(item.AnchorClientId))
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await AddReplicaRowsAsync(added, ct).ConfigureAwait(false);
        return [.. minted];
    }

    private static string SelectionRole(string role, bool publicOnly) => publicOnly ? role + "-public" : role;

    private IQueryable<FederationReplicaSelectionEntity> ReplicaSelections(Guid peerId, string linkId, string role) =>
        _db.Set<FederationReplicaSelectionEntity>()
            .Where(item => item.PeerId == peerId && item.LinkId == linkId && item.Role == role);

    private static FederationReplicaSelectionEntity NewSelection(
        Guid peerId, string linkId, string role, long anchorClientId, byte[] sourceTokenHash, out string token)
    {
        token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));
        return new FederationReplicaSelectionEntity
        {
            Id = Guid.NewGuid(),
            PeerId = peerId,
            LinkId = linkId,
            Role = role,
            AnchorClientId = anchorClientId,
            SourceTokenHash = sourceTokenHash,
            TokenHash = RefreshTokenStore.Fingerprint(token),
        };
    }
}
