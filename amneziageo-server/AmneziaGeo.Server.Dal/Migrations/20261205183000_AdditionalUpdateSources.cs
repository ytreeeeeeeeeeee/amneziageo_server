using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261205183000_AdditionalUpdateSources")]
public sealed class AdditionalUpdateSources : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(
            name: "AdditionalSourcesJson",
            table: "ClientUpdates",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE ClientUpdates DROP COLUMN AdditionalSourcesJson;");
}
