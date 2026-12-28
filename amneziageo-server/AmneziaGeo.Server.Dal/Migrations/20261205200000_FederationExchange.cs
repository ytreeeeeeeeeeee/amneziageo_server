using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261205200000_FederationExchange")]
public sealed class FederationExchange : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<byte[]>("SigningKey", "FederationIdentity", type: "BLOB", nullable: true);
        migrationBuilder.AddColumn<string>("LinkId", "FederationPeers", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<byte[]>("PeerKey", "FederationPeers", type: "BLOB", nullable: true);
        migrationBuilder.AddColumn<long>("SendRevision", "FederationPeers", type: "INTEGER", nullable: false, defaultValue: 0L);
        migrationBuilder.AddColumn<long>("ReceiveRevision", "FederationPeers", type: "INTEGER", nullable: false, defaultValue: 0L);
        migrationBuilder.AddColumn<string>("ReceivedJson", "FederationPeers", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<DateTime>("LastAttemptUtc", "FederationPeers", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<DateTime>("LastSuccessUtc", "FederationPeers", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>("ExchangeError", "FederationPeers", type: "TEXT", nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE FederationPeers DROP COLUMN ExchangeError;
            ALTER TABLE FederationPeers DROP COLUMN LastSuccessUtc;
            ALTER TABLE FederationPeers DROP COLUMN LastAttemptUtc;
            ALTER TABLE FederationPeers DROP COLUMN ReceivedJson;
            ALTER TABLE FederationPeers DROP COLUMN ReceiveRevision;
            ALTER TABLE FederationPeers DROP COLUMN SendRevision;
            ALTER TABLE FederationPeers DROP COLUMN PeerKey;
            ALTER TABLE FederationPeers DROP COLUMN LinkId;
            ALTER TABLE FederationIdentity DROP COLUMN SigningKey;
            """);
    }
}
