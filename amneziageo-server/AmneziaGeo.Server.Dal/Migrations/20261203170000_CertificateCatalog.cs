using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AmneziaGeo.Server.Dal.Migrations
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20261203170000_CertificateCatalog")]
    public sealed class CertificateCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CertificateCatalog",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ChainPath = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false),
                    KeyPath = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CertificateCatalog", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CertificateBindings",
                columns: table => new
                {
                    Transport = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    Address = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Port = table.Column<int>(type: "INTEGER", nullable: false),
                    ServerName = table.Column<string>(type: "TEXT", maxLength: 253, nullable: false),
                    CertificateId = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CertificateBindings", x => new { x.Transport, x.Address, x.Port, x.ServerName });
                    table.ForeignKey(
                        name: "FK_CertificateBindings_CertificateCatalog_CertificateId",
                        column: x => x.CertificateId,
                        principalTable: "CertificateCatalog",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CertificateBindings_CertificateId",
                table: "CertificateBindings",
                column: "CertificateId");

            migrationBuilder.Sql(
                """
                WITH sources(source, id, name, chainPath, keyPath) AS (
                    SELECT 0, Id, 'Panel', Certificate, CertificateKey FROM Panel
                    UNION ALL
                    SELECT 1, Id, 'Subscriptions', Certificate, CertificateKey FROM Subscription
                    UNION ALL
                    SELECT 2, Id, 'Proxy ' || Id, Certificate, CertificateKey FROM TransportProxies
                ),
                collected AS (
                    SELECT source, id, name, chainPath,
                        CASE WHEN length(trim(keyPath)) = 0 THEN chainPath ELSE keyPath END AS keyPath
                    FROM sources WHERE length(trim(chainPath)) > 0
                ),
                uniquePaths AS (
                    SELECT source, id, name, chainPath, keyPath,
                        row_number() OVER (PARTITION BY chainPath, keyPath ORDER BY source, id) AS entry
                    FROM collected
                )
                INSERT INTO CertificateCatalog (Name, ChainPath, KeyPath)
                SELECT name, chainPath, keyPath FROM uniquePaths WHERE entry = 1 ORDER BY source, id;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CertificateBindings");

            migrationBuilder.DropTable(
                name: "CertificateCatalog");
        }
    }
}
