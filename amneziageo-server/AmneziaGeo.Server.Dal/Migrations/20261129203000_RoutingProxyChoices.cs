using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261129203000_RoutingProxyChoices")]
public sealed class RoutingProxyChoices : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("ProxyChoice", "RoutingEntries", nullable: true);
        migrationBuilder.AddColumn<string>("ProxyChoices", "Balancers", nullable: false, defaultValue: "{}");
        migrationBuilder.Sql("""
            CREATE TEMP TABLE _RoutingProxyChoices AS
                SELECT Name, json_extract(DiscoveryJson, '$.active') AS Choice
                FROM Outbounds
                WHERE CASE WHEN json_valid(DiscoveryJson) THEN json_type(DiscoveryJson, '$.active') = 'text' ELSE 0 END;
            UPDATE RoutingEntries
                SET ProxyChoice = (SELECT Choice FROM _RoutingProxyChoices WHERE Name = RoutingEntries.Outbound)
                WHERE Action = 'out' AND Outbound IN (SELECT Name FROM _RoutingProxyChoices);
            UPDATE Balancers
                SET ProxyChoices = (SELECT json_group_object(Name, Choice) FROM _RoutingProxyChoices
                    WHERE instr(',' || replace(Balancers.Members, ' ', '') || ',', ',' || Name || ',') > 0);
            UPDATE Outbounds SET DiscoveryJson = json_set(DiscoveryJson, '$.active', NULL)
                WHERE Name IN (SELECT Name FROM _RoutingProxyChoices);
            DROP TABLE _RoutingProxyChoices;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE Balancers DROP COLUMN ProxyChoices;");
        migrationBuilder.Sql("ALTER TABLE RoutingEntries DROP COLUMN ProxyChoice;");
    }
}
