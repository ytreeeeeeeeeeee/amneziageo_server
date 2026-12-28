using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

public sealed record FederationReplicaGrant(long ClientId, byte[] TokenHash, byte[] SourceTokenHash, bool PublicOnly = false);

public sealed record FederationReplicaMintedGrant(long ClientId, string Token);

public sealed record FederationReplica(
    byte[] TokenHash, string Body, string Role = "subscriptions", bool Extended = false, bool PublicOnly = false, int ProfileCount = 1,
    string? TransportProofs = null);

public sealed partial class FederationStore
{
    public const int MaxReplicaGrants = 16;

    public async Task<FederationReplicaGrant[]> GetReplicaGrantsAsync(
        Guid peerId, string linkId, CancellationToken ct, string role = "subscriptions", bool publicOnly = false)
    {
        if (role == "amnezia" || (role == "subscriptions" && publicOnly))
        {
            var selectionRole = role == "amnezia" ? role : SubscriptionClientsRole;
            var selections = await GetReplicaSelectionsAsync(peerId, linkId, selectionRole, ct, publicOnly).ConfigureAwait(false);
            return [.. selections.Select(item => new FederationReplicaGrant(
                item.AnchorClientId, item.TokenHash, item.SourceTokenHash, item.PublicOnly))];
        }

        if (role != "subscriptions")
        {
            return [];
        }

        var grants = await ReplicaGrants(peerId, linkId).AsNoTracking()
            .Join(_db.Clients, grant => grant.ClientId, client => client.Id,
                (grant, client) => new { Grant = grant, client.SubscriptionId })
            .Join(Link(peerId, linkId), item => item.Grant.PeerId, peer => peer.Id,
                (item, peer) => new { item.Grant, item.SubscriptionId, peer.RolesJson, peer.PolicyJson })
            .OrderBy(item => item.Grant.ClientId)
            .ToArrayAsync(ct).ConfigureAwait(false);
        return [.. grants
            .Where(item => CanGrantReplicas(item.RolesJson, item.PolicyJson, "subscriptions", publicOnly: false) && MatchesSource(item.Grant, item.SubscriptionId))
            .Select(item => new FederationReplicaGrant(item.Grant.ClientId, item.Grant.TokenHash, item.Grant.SourceTokenHash))];
    }

    public Task<FederationReplicaMintedGrant[]?> SetReplicaGrantsAsync(
        Guid peerId, string linkId, IReadOnlyCollection<long> clientIds, IReadOnlyCollection<long> expectedClientIds,
        CancellationToken ct, bool publicOnly = false) =>
        _db.AloneAsync(
            async () =>
            {
                if (clientIds.Count > MaxReplicaGrants || clientIds.Distinct().Count() != clientIds.Count
                    || !await CanGrantReplicasAsync(peerId, linkId, "subscriptions", ct, publicOnly).ConfigureAwait(false))
                {
                    return null;
                }

                var groups = await GetReplicaGroupGrantsAsync(peerId, linkId, ct, publicOnly).ConfigureAwait(false);
                var opposite = await CountReplicaSelectionsAsync(peerId, linkId, "subscriptions", ct, !publicOnly).ConfigureAwait(false);
                return clientIds.Count + groups.Length + opposite > MaxReplicaGrants ? null
                    : await SaveSubscriptionClientsAsync(peerId, linkId, clientIds, expectedClientIds, ct, publicOnly).ConfigureAwait(false);
            },
            ct);

    private Task<FederationReplicaMintedGrant[]?> SaveSubscriptionClientsAsync(
        Guid peerId, string linkId, IReadOnlyCollection<long> clientIds, IReadOnlyCollection<long> expectedClientIds,
        CancellationToken ct, bool publicOnly) =>
        publicOnly
            ? SaveClientSelectionsAsync(peerId, linkId, SubscriptionClientsRole, clientIds, expectedClientIds, ct, publicOnly)
            : SaveLegacyGrantsAsync(peerId, linkId, clientIds, expectedClientIds, ct);

    private async Task<FederationReplicaMintedGrant[]?> SaveLegacyGrantsAsync(
        Guid peerId, string linkId, IReadOnlyCollection<long> clientIds, IReadOnlyCollection<long> expectedClientIds, CancellationToken ct)
    {
        var current = await GetReplicaGrantsAsync(peerId, linkId, ct).ConfigureAwait(false);
        var existing = current.Select(grant => grant.ClientId).ToHashSet();
        if (existing.Count != expectedClientIds.Count || !existing.SetEquals(expectedClientIds))
        {
            return null;
        }

        var sources = await _db.Clients.AsNoTracking()
            .Where(client => clientIds.Contains(client.Id) && client.SubscriptionId != "")
            .Select(client => new { client.Id, client.SubscriptionId })
            .OrderBy(client => client.Id)
            .ToArrayAsync(ct).ConfigureAwait(false);
        if (sources.Length != clientIds.Count)
        {
            return null;
        }

        var grants = ReplicaGrants(peerId, linkId);
        var kept = clientIds.Where(existing.Contains).ToArray();
        await grants.Where(grant => !kept.Contains(grant.ClientId))
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);

        var minted = new List<FederationReplicaMintedGrant>();
        var added = new List<FederationReplicaGrantEntity>();
        foreach (var source in sources.Where(source => !kept.Contains(source.Id)))
        {
            var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));
            minted.Add(new FederationReplicaMintedGrant(source.Id, token));
            added.Add(new FederationReplicaGrantEntity
            {
                PeerId = peerId,
                LinkId = linkId,
                ClientId = source.Id,
                SourceTokenHash = RefreshTokenStore.Fingerprint(source.SubscriptionId),
                TokenHash = RefreshTokenStore.Fingerprint(token),
            });
        }

        await AddReplicaRowsAsync(added, ct).ConfigureAwait(false);
        return [.. minted];
    }

    public Task<long> ReserveReplicaRevisionAsync(Guid peerId, string linkId, CancellationToken ct, long? policyRevision = null) =>
        _db.AloneAsync(
            async () =>
            {
                var link = Link(peerId, linkId, policyRevision).Where(row => row.ReplicaSendRevision < long.MaxValue);
                var changed = await link.ExecuteUpdateAsync(
                    setters => setters.SetProperty(row => row.ReplicaSendRevision, row => row.ReplicaSendRevision + 1), ct)
                    .ConfigureAwait(false);
                return changed == 0 ? 0 : await link.Select(row => row.ReplicaSendRevision).SingleAsync(ct).ConfigureAwait(false);
            },
            ct);

    public Task<bool> ReceiveReplicasAsync(Guid peerId, string linkId, long revision, DateTimeOffset now,
        IReadOnlyList<FederationReplica>? replicas, CancellationToken ct, bool extended = false,
        long? policyRevision = null, bool publicVersion = false, string[]? receivedRoles = null) =>
        _db.AloneAsync(
            async () =>
            {
                var link = Link(peerId, linkId, policyRevision).Where(row => row.ReplicaReceiveRevision < revision);
                var peer = await link.AsNoTracking().SingleOrDefaultAsync(ct).ConfigureAwait(false);
                if (peer is null)
                {
                    return false;
                }

                var negotiated = ReadRolePolicies(peer.RolesJson, null);
                if (replicas is { Count: > 0 } && (!ValidReplicaSet(replicas)
                    || (!publicVersion && replicas.Any(replica => replica.PublicOnly))
                    || (!extended && !publicVersion && replicas.Any(replica => replica.Extended))
                    || replicas.Any(replica => !negotiated.Any(role => role.Role == replica.Role && role.ReceiveReplicas))))
                {
                    return false;
                }

                var roles = ReadPolicy(peer).Roles;
                if (replicas is not null && replicas.Any(replica => !replica.PublicOnly
                    && !roles.Any(role => role.Role == replica.Role && role.Own && role.ReceiveReplicas)))
                {
                    return false;
                }

                var incoming = roles.Where(role => role.ReceiveReplicas).Select(role => role.Role)
                    .ToHashSet(StringComparer.Ordinal);
                var rows = ReplicaRows(peerId, linkId);
                var publicRows = PublicReplicaRows(peerId, linkId);
                var preserve = extended || publicVersion ? [] : await rows.Where(row => row.Extended).Select(row => row.TokenHash)
                    .ToArrayAsync(ct).ConfigureAwait(false);
                var preservedPublic = publicVersion ? [] : await publicRows.Select(row => row.TokenHash).ToArrayAsync(ct).ConfigureAwait(false);
                var protectedHashes = preserve.Concat(preservedPublic).Select(Convert.ToHexString).ToHashSet(StringComparer.Ordinal);

                var changed = await link.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ReplicaReceiveRevision, revision), ct)
                    .ConfigureAwait(false);
                if (changed != 1)
                {
                    return false;
                }

                var accepted = (replicas ?? [])
                    .Where(replica => incoming.Contains(replica.Role) && !protectedHashes.Contains(Convert.ToHexString(replica.TokenHash)))
                    .ToArray();
                await rows.Where(row => extended || publicVersion || !row.Extended).ExecuteDeleteAsync(ct).ConfigureAwait(false);
                await AddReplicaRowsAsync(accepted.Where(replica => !replica.PublicOnly).Select(replica => new FederationReplicaEntity
                {
                    PeerId = peerId,
                    LinkId = linkId,
                    TokenHash = replica.TokenHash,
                    Body = replica.Body,
                    Role = replica.Role,
                    Extended = replica.Extended,
                    ReceivedUtc = now.UtcDateTime,
                }).ToArray(), ct).ConfigureAwait(false);

                if (publicVersion)
                {
                    await publicRows.ExecuteDeleteAsync(ct).ConfigureAwait(false);
                    await AddReplicaRowsAsync(accepted.Where(replica => replica.PublicOnly).Select(replica => new FederationPublicReplicaEntity
                    {
                        PeerId = peerId,
                        LinkId = linkId,
                        TokenHash = replica.TokenHash,
                        Body = replica.Body,
                        TransportProofs = replica.TransportProofs,
                        Role = replica.Role,
                        ReceivedUtc = now.UtcDateTime,
                    }).ToArray(), ct).ConfigureAwait(false);
                }

                if (publicVersion && receivedRoles is { Length: > 0 })
                {
                    var delivered = receivedRoles.Where(incoming.Contains).ToArray();
                    await RecordReceivedCopiesAsync(peer, linkId, delivered, accepted, now, ct).ConfigureAwait(false);
                }

                return true;
            },
            ct);

    public Task ClearReplicasAsync(Guid peerId, string linkId, DateTimeOffset started, CancellationToken ct, long? policyRevision = null) =>
        _db.AloneAsync(
            async () =>
            {
                var current = Link(peerId, linkId, policyRevision);
                var cutoff = started.UtcDateTime;
                await ReplicaRows(peerId, linkId).Where(row => row.ReceivedUtc <= cutoff && current.Any())
                    .ExecuteDeleteAsync(ct).ConfigureAwait(false);
                await PublicReplicaRows(peerId, linkId).Where(row => row.ReceivedUtc <= cutoff && current.Any())
                    .ExecuteDeleteAsync(ct).ConfigureAwait(false);
            },
            ct);

    public async Task PruneReplicasAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        await _db.Set<FederationReplicaEntity>().Where(row => row.ReceivedUtc < cutoff.UtcDateTime)
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await _db.Set<FederationPublicReplicaEntity>().Where(row => row.ReceivedUtc < cutoff.UtcDateTime)
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }

    public async Task<FederationReplica?> FindReplicaAsync(
        byte[] tokenHash, DateTimeOffset cutoff, CancellationToken ct, string? role = null, bool publicOnly = false,
        Guid? source = null, string? linkId = null)
    {
        var peers = _db.Set<FederationPeerEntity>().Where(peer => !peer.Disabled && peer.RemoteBlock == null
            && peer.LinkId != null && peer.PeerKey != null
            && peer.ExchangeError != "unauthorized"
            && (!source.HasValue || peer.Id == source) && (linkId == null || peer.LinkId == linkId));
        var rows = publicOnly
            ? await _db.Set<FederationPublicReplicaEntity>().AsNoTracking()
                .Where(row => row.TokenHash == tokenHash && row.ReceivedUtc >= cutoff.UtcDateTime)
                .Join(peers, row => new { Id = row.PeerId, LinkId = (string?)row.LinkId }, peer => new { peer.Id, peer.LinkId },
                    (row, peer) => new ReplicaCacheMatch(row.Body, row.Role, true, peer.RolesJson, peer.PolicyJson, row.TransportProofs))
                .ToArrayAsync(ct).ConfigureAwait(false)
            : await _db.Set<FederationReplicaEntity>().AsNoTracking()
                .Where(row => row.TokenHash == tokenHash && row.ReceivedUtc >= cutoff.UtcDateTime)
                .Join(peers, row => new { Id = row.PeerId, LinkId = (string?)row.LinkId }, peer => new { peer.Id, peer.LinkId },
                    (row, peer) => new ReplicaCacheMatch(row.Body, row.Role, row.Extended, peer.RolesJson, peer.PolicyJson, null))
                .ToArrayAsync(ct).ConfigureAwait(false);

        var allowed = rows.Where(row => ReadRolePolicies(row.RolesJson, row.PolicyJson)
            .Any(policy => policy.Role == row.Role && (publicOnly || policy.Own) && policy is { ReceiveReplicas: true, ServeReplicas: true })).Take(2).ToArray();
        return allowed is [var match] && (role is null || match.Role == role)
            ? new FederationReplica(tokenHash, match.Body, match.Role, match.Extended, publicOnly, TransportProofs: match.TransportProofs) : null;
    }

    private sealed record ReplicaCacheMatch(
        string Body, string Role, bool Extended, string RolesJson, string? PolicyJson, string? TransportProofs);

    private IQueryable<FederationPublicReplicaEntity> PublicReplicaRows(Guid peerId, string linkId) =>
        _db.Set<FederationPublicReplicaEntity>().Where(row => row.PeerId == peerId && row.LinkId == linkId);

    private IQueryable<FederationReplicaEntity> ReplicaRows(Guid peerId, string linkId) =>
        _db.Set<FederationReplicaEntity>().Where(row => row.PeerId == peerId && row.LinkId == linkId);

    private IQueryable<FederationReplicaGrantEntity> ReplicaGrants(Guid peerId, string linkId) =>
        _db.Set<FederationReplicaGrantEntity>().Where(row => row.PeerId == peerId && row.LinkId == linkId);

    private async Task<bool> CanGrantReplicasAsync(Guid peerId, string linkId, string role, CancellationToken ct, bool publicOnly)
    {
        var peer = await Link(peerId, linkId).Select(row => new { row.RolesJson, row.PolicyJson })
            .SingleOrDefaultAsync(ct).ConfigureAwait(false);
        return peer is not null && CanGrantReplicas(peer.RolesJson, peer.PolicyJson, role, publicOnly);
    }

    private static bool CanGrantReplicas(string rolesJson, string? policyJson, string role, bool publicOnly) =>
        FederationPeerPolicy.SupportsProfiles(rolesJson, role) && ReadRolePolicies(rolesJson, policyJson)
            .Any(policy => policy.Role == role && policy.SendCatalog && (publicOnly || policy.Own));

    private static FederationRolePolicy[] ReadRolePolicies(string rolesJson, string? policyJson) =>
        FederationPeerPolicy.Read(rolesJson, policyJson, 0).Roles;

    private static bool MatchesSource(FederationReplicaGrantEntity grant, string sourceToken) =>
        sourceToken.Length != 0 && CryptographicOperations.FixedTimeEquals(grant.SourceTokenHash, RefreshTokenStore.Fingerprint(sourceToken));

    private static bool ValidReplicaSet(IReadOnlyList<FederationReplica> replicas) =>
        replicas.Count <= MaxReplicaGrants * 2
        && replicas.All(replica => replica.TokenHash.Length == TokenBytes && replica.Body.Length > 0
            && (!replica.PublicOnly || replica.Extended)
            && (replica.Role == "subscriptions" || replica is { Role: "amnezia", Extended: true }))
        && replicas.GroupBy(replica => replica.Role).All(role => role.Count() <= MaxReplicaGrants)
        && replicas.Select(replica => Convert.ToHexString(replica.TokenHash)).Distinct(StringComparer.Ordinal).Count() == replicas.Count;

    private async Task AddReplicaRowsAsync<T>(IReadOnlyList<T> rows, CancellationToken ct) where T : class
    {
        if (rows.Count == 0)
        {
            return;
        }

        _db.Set<T>().AddRange(rows);
        try
        {
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            foreach (var row in rows)
            {
                _db.Entry(row).State = EntityState.Detached;
            }
        }
    }
}
