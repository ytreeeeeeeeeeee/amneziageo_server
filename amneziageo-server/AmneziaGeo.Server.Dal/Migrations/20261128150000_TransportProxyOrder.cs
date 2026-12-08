using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

/// <inheritdoc />
[DbContext(typeof(AppDbContext))]
[Migration("20261128150000_TransportProxyOrder")]
public sealed class TransportProxyOrder : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>("Position", "TransportProxies", nullable: false, defaultValue: 0L);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE TransportProxies DROP COLUMN Position;");
    }
}
