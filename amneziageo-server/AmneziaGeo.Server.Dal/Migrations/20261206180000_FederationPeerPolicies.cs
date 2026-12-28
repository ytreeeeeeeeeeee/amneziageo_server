using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261206180000_FederationPeerPolicies")]
public sealed class FederationPeerPolicies : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("PolicyJson", "FederationPeers", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<long>("PolicyRevision", "FederationPeers", type: "INTEGER", nullable: false, defaultValue: 0L);
        migrationBuilder.AddColumn<bool>("AutomaticRefresh", "FederationPeers", type: "INTEGER", nullable: false, defaultValue: true);
        migrationBuilder.Sql("""
            WITH paired AS (
                SELECT peer.Id, peer.LinkId,
                    json_extract(role.value, '$.role') AS Role,
                    json_extract(role.value, '$.direction') IN ('send', 'both') AS Send,
                    json_extract(role.value, '$.direction') IN ('receive', 'both') AS Receive
                FROM FederationPeers AS peer,
                    json_each(CASE WHEN json_type(peer.RolesJson) = 'array' THEN peer.RolesJson ELSE '[]' END) AS role
                WHERE peer.PeerKey IS NOT NULL AND role.type = 'object'
            ), permissions AS (
                SELECT Id, Role, Send, Receive,
                    Receive AND Role IN ('subscriptions', 'configs') AS Replicas,
                    Send AND (
                        EXISTS (SELECT 1 FROM FederationReplicaSelections AS grant
                            WHERE grant.PeerId = paired.Id AND grant.LinkId = paired.LinkId AND grant.Role = paired.Role)
                        OR (Role = 'subscriptions' AND EXISTS (SELECT 1 FROM FederationReplicaGrants AS grant
                            WHERE grant.PeerId = paired.Id AND grant.LinkId = paired.LinkId))
                    ) AS Trusted
                FROM paired
            )
            UPDATE FederationPeers AS peer
            SET PolicyJson = (
                SELECT json_group_array(json_object('role', Role,
                    'sendCatalog', json(CASE WHEN Send THEN 'true' ELSE 'false' END),
                    'receiveCatalog', json(CASE WHEN Receive THEN 'true' ELSE 'false' END),
                    'trusted', json(CASE WHEN Trusted THEN 'true' ELSE 'false' END),
                    'receiveReplicas', json(CASE WHEN Replicas THEN 'true' ELSE 'false' END),
                    'serveReplicas', json(CASE WHEN Replicas THEN 'true' ELSE 'false' END)))
                FROM permissions WHERE Id = peer.Id
            )
            WHERE EXISTS (SELECT 1 FROM permissions WHERE Id = peer.Id AND Trusted);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE FederationPeers DROP COLUMN AutomaticRefresh;
        ALTER TABLE FederationPeers DROP COLUMN PolicyRevision;
        ALTER TABLE FederationPeers DROP COLUMN PolicyJson;
        """);
}
