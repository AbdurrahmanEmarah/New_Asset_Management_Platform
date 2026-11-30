using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventra.Access.Data.Migrations
{
    /// <inheritdoc />
    public partial class InventoryPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Milestone 05: "inventory.write" becomes "inventory.manage" (catalogue, stores, stock) and
            // "purchasing.approve" is new. Existing roles keep what they could do; Admin gets the new
            // permission like new clients' Admin. FORCE is lifted for this update only (see WorkOrderPermissions).
            migrationBuilder.Sql("""
                ALTER TABLE roles NO FORCE ROW LEVEL SECURITY;

                UPDATE roles SET permissions = array_replace(permissions, 'inventory.write', 'inventory.manage')
                WHERE 'inventory.write' = ANY(permissions);

                UPDATE roles SET permissions = permissions || ARRAY['purchasing.approve']
                WHERE built_in_key = 'admin' AND NOT 'purchasing.approve' = ANY(permissions);

                ALTER TABLE roles FORCE ROW LEVEL SECURITY;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE roles NO FORCE ROW LEVEL SECURITY;
                UPDATE roles SET permissions = array_remove(array_replace(permissions, 'inventory.manage', 'inventory.write'), 'purchasing.approve');
                ALTER TABLE roles FORCE ROW LEVEL SECURITY;
                """);
        }
    }
}
