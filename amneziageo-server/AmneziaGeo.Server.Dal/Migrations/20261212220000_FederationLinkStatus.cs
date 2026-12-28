using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261212220000_FederationLinkStatus")]
public sealed class FederationLinkStatus : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE FederationPeers ADD COLUMN Disabled INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE FederationPeers ADD COLUMN RemoteBlock TEXT NULL;
            ALTER TABLE FederationPeers ADD COLUMN CheckResult TEXT NULL;
            ALTER TABLE FederationPeers ADD COLUMN CheckedUtc TEXT NULL;
            CREATE TABLE FederationRevocations (
                PeerId TEXT NOT NULL, LinkId TEXT NOT NULL, PeerKey BLOB NOT NULL,
                PRIMARY KEY (PeerId, LinkId)
            );
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DELETE FROM FederationPeers WHERE Disabled OR RemoteBlock IS NOT NULL;
            DROP TABLE FederationRevocations;
            ALTER TABLE FederationPeers DROP COLUMN CheckedUtc;
            ALTER TABLE FederationPeers DROP COLUMN CheckResult;
            ALTER TABLE FederationPeers DROP COLUMN RemoteBlock;
            ALTER TABLE FederationPeers DROP COLUMN Disabled;
            """);
    }
}
