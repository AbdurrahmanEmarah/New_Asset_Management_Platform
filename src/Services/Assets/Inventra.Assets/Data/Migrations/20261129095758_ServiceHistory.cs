using Inventra.BuildingBlocks.Data;
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventra.Assets.Data.Migrations
{
    /// <inheritdoc />
    public partial class ServiceHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_serviced_at",
                table: "assets",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "asset_history",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    work_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    by_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    details = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_asset_history", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_asset_history_tenant_id_asset_id_at",
                table: "asset_history",
                columns: new[] { "tenant_id", "asset_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_asset_history_tenant_id_work_order_id",
                table: "asset_history",
                columns: new[] { "tenant_id", "work_order_id" },
                unique: true,
                filter: "work_order_id IS NOT NULL");

            migrationBuilder.EnableTenantRowSecurity("asset_history");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "asset_history");

            migrationBuilder.DropColumn(
                name: "last_serviced_at",
                table: "assets");
        }
    }
}
