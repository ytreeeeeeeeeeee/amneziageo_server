using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261206210000_FederationRecoveryTickets")]
public sealed class FederationRecoveryTickets : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "FederationRecoveryTickets",
            columns: table => new
            {
                CodeHash = table.Column<byte[]>(type: "BLOB", nullable: false),
                Challenge = table.Column<byte[]>(type: "BLOB", nullable: false),
                Digest = table.Column<byte[]>(type: "BLOB", nullable: false),
                ExpiresUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                LinkId = table.Column<string>(type: "TEXT", nullable: false),
                MemberId = table.Column<long>(type: "INTEGER", nullable: true),
                PeerId = table.Column<Guid>(type: "TEXT", nullable: false),
                PolicyRevision = table.Column<long>(type: "INTEGER", nullable: false),
                Role = table.Column<string>(type: "TEXT", nullable: false),
                TokenHash = table.Column<byte[]>(type: "BLOB", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FederationRecoveryTickets", row => row.CodeHash);
                table.ForeignKey("FK_FederationRecoveryTickets_FederationPeers_PeerId", row => row.PeerId,
                    principalTable: "FederationPeers", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex("IX_FederationRecoveryTickets_ExpiresUtc", "FederationRecoveryTickets", "ExpiresUtc");
        migrationBuilder.CreateIndex("IX_FederationRecoveryTickets_PeerId", "FederationRecoveryTickets", "PeerId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("FederationRecoveryTickets");
}
