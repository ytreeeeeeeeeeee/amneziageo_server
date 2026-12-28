using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AmneziaGeo.Server.Dal.Migrations
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20261204133000_InboundAccess")]
    public sealed class InboundAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "InboundAccessJson",
                table: "Configs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InboundAccessJson",
                table: "Clients",
                type: "TEXT",
                nullable: true);
            migrationBuilder.Sql("UPDATE Configs SET InboundAccessJson = CASE Inbound WHEN 0 THEN '{\"inherit\":false,\"all\":false,\"interface\":false,\"server\":false,\"clients\":[]}' WHEN 1 THEN '{\"inherit\":false,\"all\":false,\"interface\":false,\"server\":true,\"clients\":[]}' ELSE NULL END;");
            migrationBuilder.Sql("UPDATE Clients SET InboundAccessJson = CASE Inbound WHEN 0 THEN '{\"inherit\":false,\"all\":false,\"interface\":false,\"server\":false,\"clients\":[]}' WHEN 1 THEN '{\"inherit\":false,\"all\":false,\"interface\":false,\"server\":true,\"clients\":[]}' WHEN 3 THEN '{\"inherit\":true,\"all\":false,\"interface\":false,\"server\":false,\"clients\":[]}' ELSE NULL END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE Configs DROP COLUMN InboundAccessJson;");

            migrationBuilder.Sql("ALTER TABLE Clients DROP COLUMN InboundAccessJson;");
        }
    }
}
