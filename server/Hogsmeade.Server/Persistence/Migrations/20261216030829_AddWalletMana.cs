using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hogsmeade.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWalletMana : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "current_mana",
                table: "wallets",
                type: "double precision",
                nullable: false,
                defaultValue: 100.0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "mana_updated_at_utc",
                table: "wallets",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "current_mana",
                table: "wallets");

            migrationBuilder.DropColumn(
                name: "mana_updated_at_utc",
                table: "wallets");
        }
    }
}
