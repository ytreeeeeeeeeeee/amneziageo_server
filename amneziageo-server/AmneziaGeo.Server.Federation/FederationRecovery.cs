using System.Buffers.Text;
using System.Security.Cryptography;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record FederationRecoveryOption(string ReplicaId, long? MemberId, string Revision, string Role, string? Host,
    string? ClientPublicKey, DateTimeOffset ReceivedAt);

internal sealed record FederationRecoveryIssued(string Code, DateTimeOffset ExpiresAt);

internal sealed record FederationRecoveryRequest(string? Code, string? DeviceSecret);

internal sealed class FederationRecovery(
    FederationStore store, FederationReplicaProtection protection, TimeProvider time, ILogger<FederationRecovery> logger,
    IFederationAvailability availability)
{
    internal async Task<FederationRecoveryOption[]> ListAsync(Guid peerId, CancellationToken ct, string? role = null)
    {
        var sources = await store.ListRecoverySourcesAsync(peerId, time.GetUtcNow() - FederationReplicaSync.CacheLifetime, ct, role)
            .ConfigureAwait(false);
        var installed = await availability.ReadAsync(ct).ConfigureAwait(false);
        var options = new List<FederationRecoveryOption>();
        foreach (var source in sources)
        {
            if (!installed.Contains(source.Role, StringComparer.Ordinal) || ReadLinks(source) is not { } copy)
            {
                continue;
            }

            var replicaId = Base64Url.EncodeToString(source.TokenHash);
            for (var index = 0; index < copy.Links.Length; index++)
            {
                var memberId = copy.MemberIds?[index];
                var profile = FederationPublicProfile.FromLink(memberId ?? 1, copy.Links[index]);
                var revision = Base64Url.EncodeToString(RefreshTokenStore.Fingerprint(copy.Links[index]));
                options.Add(new FederationRecoveryOption(replicaId, memberId, revision, source.Role, profile?.Host,
                    profile?.ClientPublicKey, source.ReceivedAt));
            }
        }

        return [.. options];
    }

    internal async Task<FederationRecoveryIssued?> IssueAsync(
        Guid peerId, string? replicaId, long? memberId, string? revision, string? challenge, CancellationToken ct, string? role = null)
    {
        if (peerId == Guid.Empty || memberId <= 0 || Decode(replicaId) is not { } fingerprint
            || Decode(revision) is not { } digest || Decode(challenge) is not { } proof)
        {
            return null;
        }

        var cutoff = time.GetUtcNow() - FederationReplicaSync.CacheLifetime;
        var source = await store.FindRecoverySourceAsync(peerId, fingerprint, cutoff, ct, role).ConfigureAwait(false);
        if (source is null || !await availability.HasAsync(source.Role, ct).ConfigureAwait(false)
            || ReadSelected(source, memberId) is not { } original
            || !CryptographicOperations.FixedTimeEquals(RefreshTokenStore.Fingerprint(original), digest))
        {
            return null;
        }

        var code = NewCode();
        var now = time.GetUtcNow();
        var added = await store.AddRecoveryTicketAsync(source, memberId, digest,
            proof, RefreshTokenStore.Fingerprint(code), now, now - FederationReplicaSync.CacheLifetime, ct).ConfigureAwait(false);
        return added ? new FederationRecoveryIssued(code, now + FederationStore.RecoveryTicketLifetime) : null;
    }

    internal async Task<string?> RedeemAsync(FederationRecoveryRequest request, CancellationToken ct, string? role = null)
    {
        if (HashToken(request.Code) is not { } code || HashToken(request.DeviceSecret) is not { } challenge)
        {
            return null;
        }

        var now = time.GetUtcNow();
        var ticket = await store.FindRecoveryTicketAsync(code, challenge, now, ct).ConfigureAwait(false);
        if (ticket is null || (role is not null && role != ticket.Role)
            || !await availability.HasAsync(ticket.Role, ct).ConfigureAwait(false))
        {
            return null;
        }

        var source = await store.FindRecoverySourceAsync(ticket.PeerId, ticket.TokenHash,
            now - FederationReplicaSync.CacheLifetime, ct, ticket.Role).ConfigureAwait(false);
        if (source is null || !string.Equals(source.LinkId, ticket.LinkId, StringComparison.Ordinal)
            || source.PolicyRevision != ticket.PolicyRevision || ReadSelected(source, ticket.MemberId) is not { } original
            || !CryptographicOperations.FixedTimeEquals(RefreshTokenStore.Fingerprint(original), ticket.Digest))
        {
            return null;
        }

        now = time.GetUtcNow();
        if (!await store.ConsumeRecoveryTicketAsync(ticket, source, challenge, now, now - FederationReplicaSync.CacheLifetime, ct)
            .ConfigureAwait(false))
        {
            return null;
        }

        logger.LogInformation("Federation recovery completed for {PeerId}, {Role}, member {MemberId}",
            source.PeerId, source.Role, ticket.MemberId);
        return original;
    }

    private string? ReadSelected(FederationRecoverySource source, long? memberId)
    {
        if (ReadLinks(source) is not { } copy)
        {
            return null;
        }

        var index = memberId is { } id && copy.MemberIds is { } ids ? Array.IndexOf(ids, id)
            : memberId is null && copy.MemberIds is null && copy.Links.Length == 1 ? 0 : -1;
        return index >= 0 ? copy.Links[index] : null;
    }

    private RecoveryLinks? ReadLinks(FederationRecoverySource source)
    {
        var replica = new FederationReplica(source.TokenHash, source.Body, source.Role, source.Extended);
        var document = FederationReplicaDelivery.ReadCached(replica, protection, logger);
        if (document is null || document.IsPublic || FederationReplicaFormat.Links(document.Body, document.MemberIds) is not { } links)
        {
            return null;
        }

        return new RecoveryLinks(links, document.MemberIds);
    }

    private static byte[]? Decode(string? input)
    {
        if (input is null || !FederationProtocol.ValidToken(input) || !Base64Url.IsValid(input))
        {
            return null;
        }

        var bytes = Base64Url.DecodeFromChars(input);
        if (Base64Url.EncodeToString(bytes) == input)
        {
            return bytes;
        }

        CryptographicOperations.ZeroMemory(bytes);
        return null;
    }

    private static byte[]? HashToken(string? input)
    {
        if (input is null || Decode(input) is not { } bytes)
        {
            return null;
        }

        CryptographicOperations.ZeroMemory(bytes);
        return RefreshTokenStore.Fingerprint(input);
    }

    private static string NewCode()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        var code = Base64Url.EncodeToString(bytes);
        CryptographicOperations.ZeroMemory(bytes);
        return code;
    }

    private sealed record RecoveryLinks(string[] Links, long[]? MemberIds);
}
