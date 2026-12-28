using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261206200000_FederationPublicReplicas")]
public sealed class FederationPublicReplicas : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "FederationPublicReplicas",
            columns: table => new
            {
                PeerId = table.Column<Guid>(type: "TEXT", nullable: false),
                TokenHash = table.Column<byte[]>(type: "BLOB", nullable: false),
                LinkId = table.Column<string>(type: "TEXT", nullable: false),
                Body = table.Column<string>(type: "TEXT", nullable: false),
                Role = table.Column<string>(type: "TEXT", nullable: false),
                ReceivedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FederationPublicReplicas", row => new { row.PeerId, row.TokenHash });
                table.ForeignKey("FK_FederationPublicReplicas_FederationPeers_PeerId", row => row.PeerId,
                    principalTable: "FederationPeers", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex("IX_FederationPublicReplicas_ReceivedUtc", "FederationPublicReplicas", "ReceivedUtc");
        migrationBuilder.CreateIndex("IX_FederationPublicReplicas_TokenHash", "FederationPublicReplicas", "TokenHash");
        ReplaceSelectionTriggers(migrationBuilder, "'subscriptions', 'subscriptions-public'");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ReplaceSelectionTriggers(migrationBuilder, "'subscriptions'");
        migrationBuilder.Sql("""
            DELETE FROM FederationReplicaSelections
            WHERE Role IN ('subscriptions-public', 'subscription-clients-public', 'configs-public');
            """);
        migrationBuilder.DropTable("FederationPublicReplicas");
    }

    private static void ReplaceSelectionTriggers(MigrationBuilder migrationBuilder, string roles) =>
        migrationBuilder.Sql($"""
            DROP TRIGGER FederationReplicaSelectionOnClientUpdate;
            DROP TRIGGER FederationReplicaSelectionOnClientDelete;
            CREATE TRIGGER FederationReplicaSelectionOnClientUpdate
            AFTER UPDATE OF SubscriptionId ON Clients
            WHEN OLD.SubscriptionId <> NEW.SubscriptionId
            BEGIN
                UPDATE FederationReplicaSelections
                SET AnchorClientId = (SELECT MIN(Id) FROM Clients WHERE SubscriptionId = OLD.SubscriptionId AND Id <> OLD.Id)
                WHERE AnchorClientId = OLD.Id AND Role IN ({roles})
                    AND EXISTS (SELECT 1 FROM Clients WHERE SubscriptionId = OLD.SubscriptionId AND Id <> OLD.Id);
                DELETE FROM FederationReplicaSelections WHERE AnchorClientId = OLD.Id;
            END;
            CREATE TRIGGER FederationReplicaSelectionOnClientDelete
            BEFORE DELETE ON Clients
            BEGIN
                UPDATE FederationReplicaSelections
                SET AnchorClientId = (SELECT MIN(Id) FROM Clients WHERE SubscriptionId = OLD.SubscriptionId AND Id <> OLD.Id)
                WHERE AnchorClientId = OLD.Id AND Role IN ({roles})
                    AND EXISTS (SELECT 1 FROM Clients WHERE SubscriptionId = OLD.SubscriptionId AND Id <> OLD.Id);
            END;
            """);
}
