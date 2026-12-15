using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hogsmeade.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "accounts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    external_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    display_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_login_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_accounts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "snow_deltas",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    world_seed = table.Column<long>(type: "bigint", nullable: false),
                    generator_version = table.Column<int>(type: "integer", nullable: false),
                    chunk_x = table.Column<int>(type: "integer", nullable: false),
                    chunk_y = table.Column<int>(type: "integer", nullable: false),
                    tile_x = table.Column<int>(type: "integer", nullable: false),
                    tile_y = table.Column<int>(type: "integer", nullable: false),
                    state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    cleared_permyriad = table.Column<int>(type: "integer", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    restore_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_snow_deltas", x => x.id);
                    table.CheckConstraint("ck_snow_deltas_cleared_permyriad_range", "cleared_permyriad BETWEEN 0 AND 10000");
                    table.CheckConstraint("ck_snow_deltas_tile_x_range", "tile_x >= 0 AND tile_x < 64");
                    table.CheckConstraint("ck_snow_deltas_tile_y_range", "tile_y >= 0 AND tile_y < 64");
                });

            migrationBuilder.CreateTable(
                name: "inventory_items",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    player_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    acquired_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inventory_items", x => x.id);
                    table.CheckConstraint("ck_inventory_items_quantity_non_negative", "quantity >= 0");
                    table.ForeignKey(
                        name: "fk_inventory_items_accounts_player_id",
                        column: x => x.player_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ledger_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    player_id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    galleons_delta = table.Column<long>(type: "bigint", nullable: false),
                    tickets_delta = table.Column<long>(type: "bigint", nullable: false),
                    reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    reference_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ledger_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_ledger_entries_accounts_player_id",
                        column: x => x.player_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "payment_orders",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    player_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    provider_payment_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    galleons_amount = table.Column<long>(type: "bigint", nullable: false),
                    amount_minor_units = table.Column<long>(type: "bigint", nullable: false),
                    currency = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payment_orders", x => x.id);
                    table.CheckConstraint("ck_payment_orders_amount_minor_units_positive", "amount_minor_units > 0");
                    table.CheckConstraint("ck_payment_orders_galleons_amount_positive", "galleons_amount > 0");
                    table.ForeignKey(
                        name: "fk_payment_orders_accounts_player_id",
                        column: x => x.player_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "player_checkpoints",
                columns: table => new
                {
                    player_id = table.Column<Guid>(type: "uuid", nullable: false),
                    district_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    instance_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    chunk_x = table.Column<int>(type: "integer", nullable: false),
                    chunk_y = table.Column<int>(type: "integer", nullable: false),
                    pos_x = table.Column<double>(type: "double precision", nullable: false),
                    pos_y = table.Column<double>(type: "double precision", nullable: false),
                    interior_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    fencing_session_id = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_player_checkpoints", x => x.player_id);
                    table.CheckConstraint("ck_player_checkpoints_fencing_session_id_non_negative", "fencing_session_id >= 0");
                    table.ForeignKey(
                        name: "fk_player_checkpoints_accounts_player_id",
                        column: x => x.player_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    fencing_session_id = table.Column<long>(type: "bigint", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sessions", x => x.id);
                    table.CheckConstraint("ck_sessions_fencing_session_id_non_negative", "fencing_session_id >= 0");
                    table.ForeignKey(
                        name: "fk_sessions_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "wallets",
                columns: table => new
                {
                    player_id = table.Column<Guid>(type: "uuid", nullable: false),
                    galleons = table.Column<long>(type: "bigint", nullable: false),
                    tickets = table.Column<long>(type: "bigint", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_wallets", x => x.player_id);
                    table.CheckConstraint("ck_wallets_galleons_non_negative", "galleons >= 0");
                    table.CheckConstraint("ck_wallets_tickets_non_negative", "tickets >= 0");
                    table.ForeignKey(
                        name: "fk_wallets_accounts_player_id",
                        column: x => x.player_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_accounts_provider_external_id",
                table: "accounts",
                columns: new[] { "provider", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_inventory_items_player_id_item_id",
                table: "inventory_items",
                columns: new[] { "player_id", "item_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_ledger_entries_player_id_created_at_utc",
                table: "ledger_entries",
                columns: new[] { "player_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_ledger_entries_player_id_idempotency_key",
                table: "ledger_entries",
                columns: new[] { "player_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_payment_orders_player_id_idempotency_key",
                table: "payment_orders",
                columns: new[] { "player_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_payment_orders_provider_payment_id",
                table: "payment_orders",
                column: "provider_payment_id",
                unique: true,
                filter: "\"provider_payment_id\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_sessions_account_id_fencing_session_id",
                table: "sessions",
                columns: new[] { "account_id", "fencing_session_id" });

            migrationBuilder.CreateIndex(
                name: "ix_sessions_token_hash",
                table: "sessions",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_snow_deltas_world_seed_chunk_x_chunk_y",
                table: "snow_deltas",
                columns: new[] { "world_seed", "chunk_x", "chunk_y" });

            migrationBuilder.CreateIndex(
                name: "ix_snow_deltas_world_seed_chunk_x_chunk_y_tile_x_tile_y",
                table: "snow_deltas",
                columns: new[] { "world_seed", "chunk_x", "chunk_y", "tile_x", "tile_y" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "inventory_items");

            migrationBuilder.DropTable(
                name: "ledger_entries");

            migrationBuilder.DropTable(
                name: "payment_orders");

            migrationBuilder.DropTable(
                name: "player_checkpoints");

            migrationBuilder.DropTable(
                name: "sessions");

            migrationBuilder.DropTable(
                name: "snow_deltas");

            migrationBuilder.DropTable(
                name: "wallets");

            migrationBuilder.DropTable(
                name: "accounts");
        }
    }
}
