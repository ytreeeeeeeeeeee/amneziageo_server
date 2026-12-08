using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261129193000_OutboundDiscovery")]
public sealed class OutboundDiscovery : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("DiscoveryJson", "Outbounds", nullable: false, defaultValue: "");
        migrationBuilder.AddColumn<int>("LinkedRefreshMinutes", "Subscription", nullable: false, defaultValue: 15);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE Outbounds DROP COLUMN DiscoveryJson;");
        migrationBuilder.Sql("ALTER TABLE Subscription DROP COLUMN LinkedRefreshMinutes;");
    }
}
