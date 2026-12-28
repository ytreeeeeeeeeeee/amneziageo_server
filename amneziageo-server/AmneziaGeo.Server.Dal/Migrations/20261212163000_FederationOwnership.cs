using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261212163000_FederationOwnership")]
public sealed class FederationOwnership : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DELETE FROM FederationRecoveryTickets;
            DELETE FROM FederationReplicas;
            DELETE FROM FederationReplicaGrants;
            DELETE FROM FederationReplicaSelections WHERE Role IN ('subscriptions', 'configs');
            UPDATE FederationPeers SET PolicyRevision = PolicyRevision + 1
                WHERE PolicyRevision < 9223372036854775807;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DELETE FROM FederationRecoveryTickets;
            DELETE FROM FederationReplicas;
            DELETE FROM FederationReplicaGrants;
            DELETE FROM FederationReplicaSelections WHERE Role IN ('subscriptions', 'amnezia');
            UPDATE FederationPeers SET PolicyJson = (
                SELECT json_group_array(json_set(value, '$.trusted', json('false'), '$.allowRecovery', json('false'),
                    '$.own', json('false'), '$.publishToClients', json('false')))
                FROM json_each(FederationPeers.PolicyJson)
            ) WHERE PolicyJson IS NOT NULL;
            """);
    }
}
