using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AmneziaGeo.Server.Dal;

internal sealed class OutboundMigrationsSqlGenerator(
    MigrationsSqlGeneratorDependencies dependencies,
    IRelationalAnnotationProvider annotations) : SqliteMigrationsSqlGenerator(dependencies, annotations)
{
    public override IReadOnlyList<MigrationCommand> Generate(
        IReadOnlyList<MigrationOperation> operations,
        IModel? model = null,
        MigrationsSqlGenerationOptions options = MigrationsSqlGenerationOptions.Default)
    {
        if (operations.OfType<CreateTableOperation>().Any(table => table.Name == "AwgOutbounds"))
        {
            // Rebuilding from the fork's snapshot would drop columns already applied by upstream.
            operations = [.. operations.Select<MigrationOperation, MigrationOperation>(operation =>
                operation is DropColumnOperation { Table: "Outbounds" } column
                    ? new SqlOperation { Sql = $"ALTER TABLE \"Outbounds\" DROP COLUMN {Dependencies.SqlGenerationHelper.DelimitIdentifier(column.Name)};" }
                    : operation)];
        }

        return base.Generate(operations, model, options);
    }
}
