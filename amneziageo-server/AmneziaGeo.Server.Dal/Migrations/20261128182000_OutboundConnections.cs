using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

/// <inheritdoc />
[DbContext(typeof(AppDbContext))]
[Migration("20261128182000_OutboundConnections")]
public sealed class OutboundConnections : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>("ParentId", "Outbounds", nullable: true);
        migrationBuilder.AddColumn<long>("ProxyId", "Outbounds", nullable: true);
        migrationBuilder.AddColumn<string>("ProxyToken", "Outbounds", nullable: false, defaultValue: string.Empty);
        migrationBuilder.CreateIndex("IX_Outbounds_ParentId", "Outbounds", "ParentId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_Outbounds_ParentId", "Outbounds");
        migrationBuilder.Sql("""
            ALTER TABLE "Outbounds" DROP COLUMN "ParentId";
            ALTER TABLE "Outbounds" DROP COLUMN "ProxyId";
            ALTER TABLE "Outbounds" DROP COLUMN "ProxyToken";
            """);
    }
}
