using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261215120000_DnsExpiry")]
public sealed class DnsExpiry : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>("ExpiresUtc", "Standings", nullable: true);
        migrationBuilder.AddColumn<DateTimeOffset>("ExpiresUtc", "StandIns", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE StandIns DROP COLUMN ExpiresUtc;");
        migrationBuilder.Sql("ALTER TABLE Standings DROP COLUMN ExpiresUtc;");
    }
}
