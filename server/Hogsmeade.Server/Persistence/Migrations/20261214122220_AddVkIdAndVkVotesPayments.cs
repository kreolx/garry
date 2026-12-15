using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hogsmeade.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddVkIdAndVkVotesPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("CREATE SEQUENCE vk_votes_app_order_id_seq AS bigint START WITH 1 INCREMENT BY 1;");

            migrationBuilder.AddColumn<long>(
                name: "app_order_id",
                table: "payment_orders",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_item_id",
                table: "payment_orders",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_user_id",
                table: "payment_orders",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_test_mode",
                table: "payment_orders",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "provider_item_id",
                table: "payment_orders",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "refunded_at_utc",
                table: "payment_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "votes_amount",
                table: "payment_orders",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_payment_orders_app_order_id",
                table: "payment_orders",
                column: "app_order_id",
                unique: true,
                filter: "\"app_order_id\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_payment_orders_provider_external_item_id",
                table: "payment_orders",
                columns: new[] { "provider", "external_item_id" },
                unique: true,
                filter: "\"external_item_id\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_payment_orders_app_order_id_positive",
                table: "payment_orders",
                sql: "app_order_id IS NULL OR app_order_id > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_payment_orders_votes_amount_positive",
                table: "payment_orders",
                sql: "votes_amount IS NULL OR votes_amount > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_payment_orders_app_order_id",
                table: "payment_orders");

            migrationBuilder.DropIndex(
                name: "ix_payment_orders_provider_external_item_id",
                table: "payment_orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_payment_orders_app_order_id_positive",
                table: "payment_orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_payment_orders_votes_amount_positive",
                table: "payment_orders");

            migrationBuilder.DropColumn(
                name: "app_order_id",
                table: "payment_orders");

            migrationBuilder.DropColumn(
                name: "external_item_id",
                table: "payment_orders");

            migrationBuilder.DropColumn(
                name: "external_user_id",
                table: "payment_orders");

            migrationBuilder.DropColumn(
                name: "is_test_mode",
                table: "payment_orders");

            migrationBuilder.DropColumn(
                name: "provider_item_id",
                table: "payment_orders");

            migrationBuilder.DropColumn(
                name: "refunded_at_utc",
                table: "payment_orders");

            migrationBuilder.DropColumn(
                name: "votes_amount",
                table: "payment_orders");

            migrationBuilder.Sql("DROP SEQUENCE IF EXISTS vk_votes_app_order_id_seq;");
        }
    }
}
