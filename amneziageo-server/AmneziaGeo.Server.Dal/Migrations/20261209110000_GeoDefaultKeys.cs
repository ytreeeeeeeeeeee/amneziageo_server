using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261209110000_GeoDefaultKeys")]
public sealed class GeoDefaultKeys : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "DefaultKey",
            table: "GeoSources",
            type: "TEXT",
            nullable: false,
            defaultValue: string.Empty);
        migrationBuilder.Sql(
            """
            UPDATE GeoSources SET DefaultKey = 'zkeenip' WHERE Name = 'zkeenip' AND Kind = 'geoip' AND Url = 'https://github.com/jameszeroX/zkeen-ip/releases/latest/download/zkeenip.dat';
            UPDATE GeoSources SET DefaultKey = 'geosite' WHERE Name = 'geosite' AND Kind = 'geosite' AND Url = 'https://github.com/Loyalsoldier/v2ray-rules-dat/releases/latest/download/geosite.dat';
            UPDATE GeoSources SET DefaultKey = 'geoip' WHERE Name = 'geoip' AND Kind = 'geoip' AND Url = 'https://github.com/Loyalsoldier/v2ray-rules-dat/releases/latest/download/geoip.dat';
            UPDATE GeoSources SET DefaultKey = 'geosite-ru-only' WHERE Name = 'geosite-ru-only' AND Kind = 'geosite' AND Url = 'https://github.com/runetfreedom/russia-blocked-geosite/releases/latest/download/geosite-ru-only.dat';
            UPDATE GeoSources SET DefaultKey = 'geoip-ru-only' WHERE Name = 'geoip-ru-only' AND Kind = 'geoip' AND Url = 'https://github.com/runetfreedom/russia-blocked-geoip/releases/latest/download/geoip-ru-only.dat';
            UPDATE GeoSources SET DefaultKey = 'amneziageo' WHERE Name = 'amneziageo' AND Kind = 'geoip' AND Url = 'https://raw.githubusercontent.com/bor-project/amneziageo-geo/release/geoip.dat';
            UPDATE GeoSources SET DefaultKey = 'amneziageo-geosite' WHERE Name = 'amneziageo-geosite' AND Kind = 'geosite' AND Url = 'https://raw.githubusercontent.com/bor-project/amneziageo-geo/release/geosite.dat';
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE GeoSources DROP COLUMN DefaultKey;");
    }
}
