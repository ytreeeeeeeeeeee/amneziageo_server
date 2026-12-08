using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Dal.Migrations;

/// <inheritdoc />
[DbContext(typeof(AppDbContext))]
[Migration("20261128151000_BalanceStrategies")]
public sealed class BalanceStrategies : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("UPDATE Balancers SET Strategy = 'priority' WHERE Strategy IN ('round', 'sticky')");

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("UPDATE Balancers SET Strategy = 'priority' WHERE Strategy IN ('random', 'best')");
}
