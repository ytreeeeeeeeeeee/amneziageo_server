using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261206090000_FederationReplicaSelections")]
public sealed class FederationReplicaSelections : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("Role", "FederationReplicas", type: "TEXT", nullable: false, defaultValue: "subscriptions");
        migrationBuilder.AddColumn<bool>("Extended", "FederationReplicas", type: "INTEGER", nullable: false, defaultValue: false);

        migrationBuilder.CreateTable(
            name: "FederationReplicaSelections",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                PeerId = table.Column<Guid>(type: "TEXT", nullable: false),
                LinkId = table.Column<string>(type: "TEXT", nullable: false),
                Role = table.Column<string>(type: "TEXT", nullable: false),
                AnchorClientId = table.Column<long>(type: "INTEGER", nullable: false),
                SourceTokenHash = table.Column<byte[]>(type: "BLOB", nullable: false),
                TokenHash = table.Column<byte[]>(type: "BLOB", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FederationReplicaSelections", row => row.Id);
                table.ForeignKey("FK_FederationReplicaSelections_Clients_AnchorClientId", row => row.AnchorClientId,
                    principalTable: "Clients", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
                table.ForeignKey("FK_FederationReplicaSelections_FederationPeers_PeerId", row => row.PeerId,
                    principalTable: "FederationPeers", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
            });
        migrationBuilder.CreateIndex("IX_FederationReplicaSelections_AnchorClientId", "FederationReplicaSelections", "AnchorClientId");
        migrationBuilder.CreateIndex("IX_FederationReplicaSelections_PeerId_Role_AnchorClientId",
            "FederationReplicaSelections", new[] { "PeerId", "Role", "AnchorClientId" }, unique: true);
        migrationBuilder.CreateIndex("IX_FederationReplicaSelections_TokenHash", "FederationReplicaSelections", "TokenHash", unique: true);
        migrationBuilder.Sql("""
            CREATE TRIGGER FederationReplicaSelectionOnClientUpdate
            AFTER UPDATE OF SubscriptionId ON Clients
            WHEN OLD.SubscriptionId <> NEW.SubscriptionId
            BEGIN
                UPDATE FederationReplicaSelections
                SET AnchorClientId = (SELECT MIN(Id) FROM Clients WHERE SubscriptionId = OLD.SubscriptionId AND Id <> OLD.Id)
                WHERE AnchorClientId = OLD.Id AND Role = 'subscriptions'
                    AND EXISTS (SELECT 1 FROM Clients WHERE SubscriptionId = OLD.SubscriptionId AND Id <> OLD.Id);
                DELETE FROM FederationReplicaSelections WHERE AnchorClientId = OLD.Id;
            END;
            CREATE TRIGGER FederationReplicaSelectionOnClientDelete
            BEFORE DELETE ON Clients
            BEGIN
                UPDATE FederationReplicaSelections
                SET AnchorClientId = (SELECT MIN(Id) FROM Clients WHERE SubscriptionId = OLD.SubscriptionId AND Id <> OLD.Id)
                WHERE AnchorClientId = OLD.Id AND Role = 'subscriptions'
                    AND EXISTS (SELECT 1 FROM Clients WHERE SubscriptionId = OLD.SubscriptionId AND Id <> OLD.Id);
            END;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER FederationReplicaSelectionOnClientDelete;
            DROP TRIGGER FederationReplicaSelectionOnClientUpdate;
            DELETE FROM FederationReplicas WHERE Extended = 1 OR Role <> 'subscriptions';
            ALTER TABLE FederationReplicas DROP COLUMN Extended;
            ALTER TABLE FederationReplicas DROP COLUMN Role;
            """);
        migrationBuilder.DropTable("FederationReplicaSelections");
    }
}
