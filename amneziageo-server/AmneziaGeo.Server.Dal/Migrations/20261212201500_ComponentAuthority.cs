using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261212201500_ComponentAuthority")]
public sealed class ComponentAuthority : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE FederationPeers SET
                ReceivedJson = NULL, LastSuccessUtc = NULL,
                PolicyRevision = CASE WHEN PolicyRevision < 9223372036854775807 THEN PolicyRevision + 1 ELSE PolicyRevision END,
                PolicyJson = CASE WHEN PolicyJson IS NULL THEN NULL ELSE (
                    SELECT json_group_array(json_remove(
                        CASE WHEN json_type(value, '$.trusted') IS NOT NULL THEN
                            json_set(value, '$.own', json('false'), '$.allowRecovery', json('false'))
                        ELSE value END, '$.trusted'))
                    FROM json_each(FederationPeers.PolicyJson)
                    WHERE json_extract(value, '$.role') <> 'configs'
                ) END
            WHERE EXISTS (SELECT 1 FROM json_each(FederationPeers.RolesJson)
                          WHERE json_extract(value, '$.role') = 'configs')
               OR EXISTS (SELECT 1 FROM json_each(FederationPeers.PolicyJson)
                          WHERE json_type(value, '$.trusted') IS NOT NULL);
            DELETE FROM FederationReplicaGrants AS g WHERE NOT EXISTS (
                SELECT 1 FROM FederationPeers AS p, json_each(p.PolicyJson) AS policy
                WHERE p.Id = g.PeerId AND p.LinkId = g.LinkId
                  AND json_extract(policy.value, '$.role') = 'subscriptions'
                  AND json_extract(policy.value, '$.own') = 1);
            DELETE FROM FederationReplicaSelections AS s
            WHERE s.Role = 'configs' OR (s.Role IN ('amnezia','subscriptions') AND NOT EXISTS (
                SELECT 1 FROM FederationPeers AS p, json_each(p.PolicyJson) AS policy
                WHERE p.Id = s.PeerId AND p.LinkId = s.LinkId
                  AND json_extract(policy.value, '$.role') = s.Role AND json_extract(policy.value, '$.own') = 1));
            DELETE FROM FederationRecoveryTickets AS t
            WHERE NOT EXISTS (
                SELECT 1 FROM FederationPeers AS p, json_each(p.PolicyJson) AS policy
                WHERE p.Id = t.PeerId AND p.LinkId = t.LinkId AND t.PolicyRevision = p.PolicyRevision
                  AND json_extract(policy.value, '$.role') = t.Role AND json_extract(policy.value, '$.own') = 1
                  AND json_extract(policy.value, '$.allowRecovery') = 1);
            DELETE FROM FederationReplicas AS r
            WHERE r.Role NOT IN ('amnezia','subscriptions') OR NOT EXISTS (
                SELECT 1 FROM FederationPeers AS p, json_each(p.PolicyJson) AS policy
                WHERE p.Id = r.PeerId AND p.LinkId = r.LinkId
                  AND json_extract(policy.value, '$.role') = r.Role AND json_extract(policy.value, '$.own') = 1
                  AND json_extract(policy.value, '$.receiveReplicas') = 1);
            DELETE FROM FederationPublicReplicas WHERE Role = 'configs';
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
