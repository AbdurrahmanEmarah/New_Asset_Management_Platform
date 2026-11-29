using Inventra.BuildingBlocks.Data;
using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventra.WorkOrders.Data.Migrations
{
    /// <inheritdoc />
    public partial class OverdueNotices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "overdue_notices",
                columns: table => new
                {
                    work_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    on_date = table.Column<DateOnly>(type: "date", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_overdue_notices", x => new { x.work_order_id, x.on_date });
                });

            migrationBuilder.EnableTenantRowSecurity("overdue_notices");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "overdue_notices");
        }
    }
}
