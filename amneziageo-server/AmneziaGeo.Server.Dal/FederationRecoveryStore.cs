using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

public sealed record FederationRecoverySource(Guid PeerId, string LinkId, long PolicyRevision, byte[] TokenHash,
    string Body, string Role, bool Extended, DateTimeOffset ReceivedAt);

public sealed record FederationRecoveryTicket(byte[] CodeHash, Guid PeerId, string LinkId, long PolicyRevision,
    byte[] TokenHash, long? MemberId, byte[] Digest, DateTimeOffset ExpiresAt, string Role);

public sealed partial class FederationStore
{
    public static readonly TimeSpan RecoveryTicketLifetime = TimeSpan.FromMinutes(10);

    private const int MaxRecoveryTickets = 128;

    public Task<FederationRecoverySource[]> ListRecoverySourcesAsync(
        Guid peerId, DateTimeOffset cutoff, CancellationToken ct, string? role = null) =>
        ReadRecoverySourcesAsync(RecoverySources(peerId, cutoff, role), ct);

    public async Task<FederationRecoverySource?> FindRecoverySourceAsync(
        Guid peerId, byte[] tokenHash, DateTimeOffset cutoff, CancellationToken ct, string? role = null)
    {
        if (tokenHash.Length != TokenBytes)
        {
            return null;
        }

        var rows = await ReadRecoverySourcesAsync(RecoverySources(peerId, cutoff, role)
            .Where(row => row.TokenHash == tokenHash), ct).ConfigureAwait(false);
        return rows is [var source] ? source : null;
    }

    public Task<bool> AddRecoveryTicketAsync(FederationRecoverySource source, long? memberId, byte[] digest,
        byte[] challenge, byte[] codeHash, DateTimeOffset now, DateTimeOffset cutoff, CancellationToken ct) =>
        _db.AloneAsync(async () =>
        {
            if (cutoff > now || memberId is <= 0 || !ValidRecoveryHashes(digest, challenge, codeHash)
                || !await RecoverySourceIsCurrentAsync(source, cutoff, ct).ConfigureAwait(false))
            {
                return false;
            }

            var tickets = _db.Set<FederationRecoveryTicketEntity>();
            await tickets.Where(row => row.ExpiresUtc <= now.UtcDateTime).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            if (await tickets.CountAsync(ct).ConfigureAwait(false) >= MaxRecoveryTickets
                || await tickets.AnyAsync(row => row.CodeHash == codeHash, ct).ConfigureAwait(false))
            {
                return false;
            }

            var ticket = new FederationRecoveryTicketEntity
            {
                CodeHash = codeHash,
                Challenge = challenge,
                Digest = digest,
                PeerId = source.PeerId,
                LinkId = source.LinkId,
                PolicyRevision = source.PolicyRevision,
                TokenHash = source.TokenHash,
                Role = source.Role,
                MemberId = memberId,
                ExpiresUtc = (now + RecoveryTicketLifetime).UtcDateTime,
            };
            await AddReplicaRowsAsync([ticket], ct).ConfigureAwait(false);
            return true;
        }, ct);

    public async Task<FederationRecoveryTicket?> FindRecoveryTicketAsync(
        byte[] codeHash, byte[] challenge, DateTimeOffset now, CancellationToken ct)
    {
        if (codeHash.Length != TokenBytes || challenge.Length != TokenBytes)
        {
            return null;
        }

        var ticket = await ActiveRecoveryTicket(codeHash, now).AsNoTracking().SingleOrDefaultAsync(ct).ConfigureAwait(false);
        return ticket is not null && CryptographicOperations.FixedTimeEquals(ticket.Challenge, challenge)
            ? new FederationRecoveryTicket(ticket.CodeHash, ticket.PeerId, ticket.LinkId, ticket.PolicyRevision,
                ticket.TokenHash, ticket.MemberId, ticket.Digest, Utc(ticket.ExpiresUtc), ticket.Role)
            : null;
    }

    public Task<bool> ConsumeRecoveryTicketAsync(FederationRecoveryTicket ticket, FederationRecoverySource source,
        byte[] challenge, DateTimeOffset now, DateTimeOffset cutoff, CancellationToken ct) =>
        _db.AloneAsync(async () =>
        {
            if (cutoff > now || ticket.ExpiresAt <= now || !ValidRecoveryHashes(ticket.Digest, challenge, ticket.CodeHash)
                || ticket.PeerId != source.PeerId || ticket.LinkId != source.LinkId || ticket.PolicyRevision != source.PolicyRevision
                || ticket.Role != source.Role || !CryptographicOperations.FixedTimeEquals(ticket.TokenHash, source.TokenHash)
                || !await RecoverySourceIsCurrentAsync(source, cutoff, ct).ConfigureAwait(false))
            {
                return false;
            }

            var removed = await ActiveRecoveryTicket(ticket.CodeHash, now)
                .Where(row => row.Challenge == challenge && row.Digest == ticket.Digest && row.TokenHash == ticket.TokenHash
                    && row.PeerId == ticket.PeerId && row.LinkId == ticket.LinkId && row.PolicyRevision == ticket.PolicyRevision
                    && row.Role == ticket.Role && row.MemberId == ticket.MemberId && row.ExpiresUtc == ticket.ExpiresAt.UtcDateTime)
                .ExecuteDeleteAsync(ct).ConfigureAwait(false);
            return removed == 1;
        }, ct);

    private async Task<bool> RecoverySourceIsCurrentAsync(FederationRecoverySource source, DateTimeOffset cutoff, CancellationToken ct)
    {
        var current = await FindRecoverySourceAsync(source.PeerId, source.TokenHash, cutoff, ct, source.Role).ConfigureAwait(false);
        return current is not null && current.LinkId == source.LinkId && current.PolicyRevision == source.PolicyRevision
            && current.Extended == source.Extended && current.ReceivedAt == source.ReceivedAt && current.Body == source.Body;
    }

    private IQueryable<FederationReplicaEntity> RecoverySources(Guid peerId, DateTimeOffset cutoff, string? role) =>
        _db.Set<FederationReplicaEntity>().Where(row => row.PeerId == peerId && row.ReceivedUtc >= cutoff.UtcDateTime
            && (role == null || row.Role == role));

    private async Task<FederationRecoverySource[]> ReadRecoverySourcesAsync(
        IQueryable<FederationReplicaEntity> sources, CancellationToken ct)
    {
        var peers = _db.Set<FederationPeerEntity>().Where(row => !row.Disabled && row.RemoteBlock == null
            && row.LinkId != null && row.PeerKey != null
            && row.ExchangeError != "unauthorized");
        var rows = await sources.AsNoTracking().Join(peers,
                row => new { Id = row.PeerId, LinkId = (string?)row.LinkId }, peer => new { peer.Id, peer.LinkId },
                (row, peer) => new { Replica = row, peer.PolicyRevision, peer.RolesJson, peer.PolicyJson })
            .OrderBy(row => row.Replica.Role).ThenBy(row => row.Replica.TokenHash)
            .ToArrayAsync(ct).ConfigureAwait(false);
        return [.. rows.Where(row => ReadRolePolicies(row.RolesJson, row.PolicyJson)
                .Any(role => role.Role == row.Replica.Role
                    && role is { Own: true, ReceiveReplicas: true, ServeReplicas: true, AllowRecovery: true }))
            .Select(row => new FederationRecoverySource(row.Replica.PeerId, row.Replica.LinkId, row.PolicyRevision,
                row.Replica.TokenHash, row.Replica.Body, row.Replica.Role, row.Replica.Extended, Utc(row.Replica.ReceivedUtc)))];
    }

    private IQueryable<FederationRecoveryTicketEntity> ActiveRecoveryTicket(byte[] codeHash, DateTimeOffset now) =>
        _db.Set<FederationRecoveryTicketEntity>().Where(row => row.CodeHash == codeHash && row.ExpiresUtc > now.UtcDateTime);

    private IQueryable<FederationRecoveryTicketEntity> RecoveryTickets(Guid peerId, string linkId) =>
        _db.Set<FederationRecoveryTicketEntity>().Where(row => row.PeerId == peerId && row.LinkId == linkId);

    private static bool ValidRecoveryHashes(byte[] digest, byte[] challenge, byte[] codeHash) =>
        digest.Length == TokenBytes && challenge.Length == TokenBytes && codeHash.Length == TokenBytes;
}
