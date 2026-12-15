using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hogsmeade.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountSettingsAndEquippedCosmetics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "equipped_cosmetics_json",
                table: "accounts",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<string>(
                name: "settings_json",
                table: "accounts",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddCheckConstraint(
                name: "ck_accounts_equipped_cosmetics_json_size",
                table: "accounts",
                sql: "octet_length(equipped_cosmetics_json::text) <= 2048");

            migrationBuilder.AddCheckConstraint(
                name: "ck_accounts_settings_json_size",
                table: "accounts",
                sql: "octet_length(settings_json::text) <= 4096");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_accounts_equipped_cosmetics_json_size",
                table: "accounts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_accounts_settings_json_size",
                table: "accounts");

            migrationBuilder.DropColumn(
                name: "equipped_cosmetics_json",
                table: "accounts");

            migrationBuilder.DropColumn(
                name: "settings_json",
                table: "accounts");
        }
    }
}
