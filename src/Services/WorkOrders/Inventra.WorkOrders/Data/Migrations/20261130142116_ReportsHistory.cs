using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventra.WorkOrders.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReportsHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "history",
                table: "work_orders",
                type: "jsonb",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "type_name",
                table: "assets",
                type: "character varying(120)",
                maxLength: 120,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "history",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "type_name",
                table: "assets");
        }
    }
}
