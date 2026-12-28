using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261205195000_FederationPairing")]
public sealed class FederationPairing : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "FederationIdentity",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false),
                ServerId = table.Column<Guid>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FederationIdentity", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "FederationInvitations",
            columns: table => new
            {
                TokenHash = table.Column<byte[]>(type: "BLOB", nullable: false),
                RoleScopeJson = table.Column<string>(type: "TEXT", nullable: false),
                ExpiresUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                AcceptedPeerId = table.Column<Guid>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FederationInvitations", x => x.TokenHash);
            });

        migrationBuilder.CreateTable(
            name: "FederationPeers",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                HttpsAddress = table.Column<string>(type: "TEXT", nullable: false),
                RolesJson = table.Column<string>(type: "TEXT", nullable: false),
                PairedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FederationPeers", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_FederationInvitations_AcceptedPeerId",
            table: "FederationInvitations",
            column: "AcceptedPeerId");

        migrationBuilder.CreateIndex(
            name: "IX_FederationInvitations_ExpiresUtc",
            table: "FederationInvitations",
            column: "ExpiresUtc");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "FederationIdentity");

        migrationBuilder.DropTable(
            name: "FederationInvitations");

        migrationBuilder.DropTable(
            name: "FederationPeers");
    }
}
