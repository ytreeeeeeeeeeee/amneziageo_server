using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

/// <inheritdoc />
[DbContext(typeof(AppDbContext))]
[Migration("20261128182500_ProxyFailover")]
public sealed class ProxyFailover : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>("ProxyFailover", "Templates", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<string>("UpstreamCredential", "TransportProxies", nullable: false, defaultValue: string.Empty);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE Templates DROP COLUMN ProxyFailover;");
        migrationBuilder.Sql("ALTER TABLE TransportProxies DROP COLUMN UpstreamCredential;");
    }
}
