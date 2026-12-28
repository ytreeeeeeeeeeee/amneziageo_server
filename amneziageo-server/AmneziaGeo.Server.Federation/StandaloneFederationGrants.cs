using System.Buffers.Text;
using System.Security.Cryptography;
using AmneziaGeo.Server.Dal;
using Microsoft.Data.Sqlite;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record StandaloneFederationGrant(string TokenHash, string PublicationId, bool PublicOnly);

internal sealed class StandaloneFederationGrants(StandaloneFederationOptions options, FederationReplicaProtection protection)
{
    private const string FullGrants = "FederationPublicationGrants";
    private const string PublicGrants = "FederationPublicPublicationGrants";

    internal async Task PrepareAsync(CancellationToken ct)
    {
        using var connection = Connection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await PrepareAsync(connection, FullGrants, ct).ConfigureAwait(false);
        await PrepareAsync(connection, PublicGrants, ct).ConfigureAwait(false);
        using var cleanup = connection.CreateCommand();
        cleanup.CommandText = $"""
            DELETE FROM {FullGrants} AS g WHERE NOT EXISTS (
                SELECT 1 FROM FederationPeers AS p, json_each(p.PolicyJson) AS policy
                WHERE p.Id = g.PeerId AND p.LinkId = g.LinkId
                    AND json_extract(policy.value, '$.role') = $role
                    AND json_extract(policy.value, '$.own') = 1)
            """;
        cleanup.Parameters.AddWithValue("$role", options.Role);
        await cleanup.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task PrepareAsync(SqliteConnection connection, string table, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE IF NOT EXISTS {table} (
                PeerId TEXT NOT NULL REFERENCES FederationPeers(Id) ON DELETE CASCADE,
                LinkId TEXT NOT NULL,
                SourceHash BLOB NOT NULL,
                TokenHash TEXT NOT NULL UNIQUE,
                PublicationId TEXT NOT NULL,
                PRIMARY KEY (PeerId, LinkId, SourceHash)
            ) WITHOUT ROWID;
            """;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    internal async Task<string?> MintAsync(Guid peerId, string linkId, string publicationId, CancellationToken ct, bool publicOnly = false)
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var hash = Base64Url.EncodeToString(RefreshTokenStore.Fingerprint(token));
        using var connection = Connection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            INSERT INTO {Table(publicOnly)} (PeerId, LinkId, SourceHash, TokenHash, PublicationId)
                SELECT $peer, $link, $source, $hash, $id
                WHERE EXISTS (
                    SELECT 1 FROM FederationPeers AS p, json_each(p.RolesJson) AS r
                    WHERE p.Id = $peer AND p.LinkId = $link AND p.PeerKey IS NOT NULL
                        AND json_extract(r.value, '$.role') = $role
                        AND json_extract(r.value, '$.direction') IN ('send', 'both')
                        AND $role = 'subscriptions' AND COALESCE(json_extract(r.value, '$.profiles'), 1) = 1
                        AND p.Disabled = 0 AND p.RemoteBlock IS NULL
                        AND (($public = 1 AND p.PolicyJson IS NULL) OR EXISTS (
                            SELECT 1 FROM json_each(p.PolicyJson) AS policy
                            WHERE json_extract(policy.value, '$.role') = $role
                                AND json_extract(policy.value, '$.sendCatalog') = 1
                                AND ($public = 1 OR json_extract(policy.value, '$.own') = 1))))
                    AND (SELECT COUNT(*) FROM {FullGrants} WHERE PeerId = $peer AND LinkId = $link)
                        + (SELECT COUNT(*) FROM {PublicGrants} WHERE PeerId = $peer AND LinkId = $link) < $limit
                    AND NOT EXISTS (SELECT 1 FROM {Table(!publicOnly)} WHERE TokenHash = $hash)
                ON CONFLICT(PeerId, LinkId, SourceHash) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$peer", peerId);
        command.Parameters.AddWithValue("$link", linkId);
        command.Parameters.AddWithValue("$source", RefreshTokenStore.Fingerprint(publicationId));
        command.Parameters.AddWithValue("$hash", hash);
        command.Parameters.AddWithValue("$id", protection.Protect(Purpose(hash, publicOnly), publicationId));
        command.Parameters.AddWithValue("$role", options.Role);
        command.Parameters.AddWithValue("$public", publicOnly);
        command.Parameters.AddWithValue("$limit", FederationStore.MaxReplicaGrants);
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1 ? token : null;
    }

    internal async Task<bool> RevokeAsync(Guid peerId, string linkId, string publicationId, CancellationToken ct, bool publicOnly = false)
    {
        using var connection = Connection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            DELETE FROM {Table(publicOnly)}
            WHERE PeerId = $peer AND LinkId = $link AND SourceHash = $source;
            """;
        command.Parameters.AddWithValue("$peer", peerId);
        command.Parameters.AddWithValue("$link", linkId);
        command.Parameters.AddWithValue("$source", RefreshTokenStore.Fingerprint(publicationId));
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    internal async Task<StandaloneFederationGrant[]> ReadAsync(Guid peerId, string linkId, CancellationToken ct, bool publicOnly = false)
    {
        using var connection = Connection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT TokenHash, PublicationId FROM {Table(publicOnly)}
            WHERE PeerId = $peer AND LinkId = $link ORDER BY SourceHash;
            """;
        command.Parameters.AddWithValue("$peer", peerId);
        command.Parameters.AddWithValue("$link", linkId);
        using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var grants = new List<StandaloneFederationGrant>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var hash = reader.GetString(0);
            var id = protection.Read(Purpose(hash, publicOnly), reader.GetString(1))
                ?? throw new InvalidDataException("A federated publication grant cannot be read.");
            grants.Add(new StandaloneFederationGrant(hash, id, publicOnly));
        }

        return [.. grants];
    }

    private static string Table(bool publicOnly) => publicOnly ? PublicGrants : FullGrants;

    private SqliteConnection Connection() => new(options.ConnectionString);

    private static string Purpose(string tokenHash, bool publicOnly) =>
        (publicOnly ? "public-publication:" : "publication:") + tokenHash;
}
