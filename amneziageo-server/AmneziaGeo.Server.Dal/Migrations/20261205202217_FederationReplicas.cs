using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261205202217_FederationReplicas")]
public sealed class FederationReplicas : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>("ReplicaReceiveRevision", "FederationPeers", type: "INTEGER", nullable: false, defaultValue: 0L);
        migrationBuilder.AddColumn<long>("ReplicaSendRevision", "FederationPeers", type: "INTEGER", nullable: false, defaultValue: 0L);

        migrationBuilder.CreateTable(
            name: "FederationReplicaGrants",
            columns: table => new
            {
                PeerId = table.Column<Guid>(type: "TEXT", nullable: false),
                ClientId = table.Column<long>(type: "INTEGER", nullable: false),
                LinkId = table.Column<string>(type: "TEXT", nullable: false),
                SourceTokenHash = table.Column<byte[]>(type: "BLOB", nullable: false),
                TokenHash = table.Column<byte[]>(type: "BLOB", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FederationReplicaGrants", row => new { row.PeerId, row.ClientId });
                table.ForeignKey("FK_FederationReplicaGrants_Clients_ClientId", row => row.ClientId,
                    principalTable: "Clients", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
                table.ForeignKey("FK_FederationReplicaGrants_FederationPeers_PeerId", row => row.PeerId,
                    principalTable: "FederationPeers", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "FederationReplicas",
            columns: table => new
            {
                PeerId = table.Column<Guid>(type: "TEXT", nullable: false),
                TokenHash = table.Column<byte[]>(type: "BLOB", nullable: false),
                LinkId = table.Column<string>(type: "TEXT", nullable: false),
                Body = table.Column<string>(type: "TEXT", nullable: false),
                ReceivedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FederationReplicas", row => new { row.PeerId, row.TokenHash });
                table.ForeignKey("FK_FederationReplicas_FederationPeers_PeerId", row => row.PeerId,
                    principalTable: "FederationPeers", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex("IX_FederationReplicaGrants_ClientId", "FederationReplicaGrants", "ClientId");
        migrationBuilder.CreateIndex("IX_FederationReplicaGrants_TokenHash", "FederationReplicaGrants", "TokenHash", unique: true);
        migrationBuilder.CreateIndex("IX_FederationReplicas_ReceivedUtc", "FederationReplicas", "ReceivedUtc");
        migrationBuilder.CreateIndex("IX_FederationReplicas_TokenHash", "FederationReplicas", "TokenHash");
        migrationBuilder.Sql("""
            CREATE TRIGGER FederationReplicaGrantRevokeOnRenewal
            AFTER UPDATE OF SubscriptionId ON Clients
            WHEN OLD.SubscriptionId <> NEW.SubscriptionId
            BEGIN
                DELETE FROM FederationReplicaGrants WHERE ClientId = NEW.Id;
            END;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TRIGGER FederationReplicaGrantRevokeOnRenewal;");
        migrationBuilder.DropTable("FederationReplicas");
        migrationBuilder.DropTable("FederationReplicaGrants");
        migrationBuilder.Sql("""
            ALTER TABLE FederationPeers DROP COLUMN ReplicaReceiveRevision;
            ALTER TABLE FederationPeers DROP COLUMN ReplicaSendRevision;
            """);
    }
}
