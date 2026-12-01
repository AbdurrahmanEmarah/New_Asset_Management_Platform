using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventra.Access.Data.Migrations
{
    /// <inheritdoc />
    public partial class ClientBranding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "default_theme",
                table: "client_accounts",
                type: "character varying(8)",
                maxLength: 8,
                nullable: false,
                defaultValue: "System"); // existing clients: people's own theme decides, as before

            migrationBuilder.AddColumn<string>(
                name: "display_name",
                table: "client_accounts",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "logo_changed_at",
                table: "client_accounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "logo_revision",
                table: "client_accounts",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "default_theme",
                table: "client_accounts");

            migrationBuilder.DropColumn(
                name: "display_name",
                table: "client_accounts");

            migrationBuilder.DropColumn(
                name: "logo_changed_at",
                table: "client_accounts");

            migrationBuilder.DropColumn(
                name: "logo_revision",
                table: "client_accounts");
        }
    }
}
