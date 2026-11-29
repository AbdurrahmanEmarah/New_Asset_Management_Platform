using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventra.Access.Data.Migrations
{
    /// <inheritdoc />
    public partial class WorkOrderPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Milestone 04 splits work order permissions: "workorders.create" becomes "workorders.request",
            // and "workorders.approve" and "workorders.close" are new. Existing roles keep what they could do,
            // and the built-in roles get what new clients' built-in roles have. Row-level security is forced
            // on roles, so the migrator (the table's owner) lifts FORCE for this update only.
            migrationBuilder.Sql("""
                ALTER TABLE roles NO FORCE ROW LEVEL SECURITY;

                UPDATE roles SET permissions = array_replace(permissions, 'workorders.create', 'workorders.request')
                WHERE 'workorders.create' = ANY(permissions);

                UPDATE roles SET permissions = permissions || ARRAY(
                    SELECT p FROM unnest(CASE built_in_key
                        WHEN 'admin' THEN ARRAY['workorders.request', 'workorders.approve', 'workorders.close']
                        WHEN 'maintenance_planner' THEN ARRAY['workorders.request', 'workorders.approve', 'workorders.close']
                        WHEN 'technician' THEN ARRAY['workorders.request']
                        WHEN 'requester' THEN ARRAY['workorders.read']
                    END) AS p
                    WHERE NOT p = ANY(permissions))
                WHERE built_in_key IN ('admin', 'maintenance_planner', 'technician', 'requester');

                ALTER TABLE roles FORCE ROW LEVEL SECURITY;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE roles NO FORCE ROW LEVEL SECURITY;
                UPDATE roles SET permissions = array_remove(array_remove(array_replace(permissions, 'workorders.request', 'workorders.create'),
                    'workorders.approve'), 'workorders.close');
                ALTER TABLE roles FORCE ROW LEVEL SECURITY;
                """);
        }
    }
}
