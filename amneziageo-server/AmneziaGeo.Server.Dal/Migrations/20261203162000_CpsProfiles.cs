using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261203162000_CpsProfiles")]
public sealed class CpsProfiles : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("CpsProfile", "Configs", nullable: true);
        migrationBuilder.AddColumn<string>("CpsProfile", "Outbounds", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE Outbounds DROP COLUMN CpsProfile;");
        migrationBuilder.Sql("ALTER TABLE Configs DROP COLUMN CpsProfile;");
    }
}
