using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hogsmeade.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProgression : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "experience_awards",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    player_id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    amount = table.Column<long>(type: "bigint", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_experience_awards", x => x.id);
                    table.CheckConstraint("ck_experience_awards_amount_positive", "amount > 0");
                    table.ForeignKey(
                        name: "fk_experience_awards_accounts_player_id",
                        column: x => x.player_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "player_progressions",
                columns: table => new
                {
                    player_id = table.Column<Guid>(type: "uuid", nullable: false),
                    level = table.Column<int>(type: "integer", nullable: false),
                    experience = table.Column<long>(type: "bigint", nullable: false),
                    total_experience = table.Column<long>(type: "bigint", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_player_progressions", x => x.player_id);
                    table.CheckConstraint("ck_player_progressions_experience_non_negative", "experience >= 0");
                    table.CheckConstraint("ck_player_progressions_level_non_negative", "level >= 0");
                    table.CheckConstraint("ck_player_progressions_total_experience_non_negative", "total_experience >= 0");
                    table.ForeignKey(
                        name: "fk_player_progressions_accounts_player_id",
                        column: x => x.player_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "spell_choice_offers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    player_id = table.Column<Guid>(type: "uuid", nullable: false),
                    level = table.Column<int>(type: "integer", nullable: false),
                    spell_ids_json = table.Column<string>(type: "jsonb", nullable: false),
                    selected_spell_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    consumed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_spell_choice_offers", x => x.id);
                    table.CheckConstraint("ck_spell_choice_offers_level_non_negative", "level >= 0");
                    table.CheckConstraint("ck_spell_choice_offers_spell_ids_json_size", "octet_length(spell_ids_json::text) <= 2048");
                    table.ForeignKey(
                        name: "fk_spell_choice_offers_accounts_player_id",
                        column: x => x.player_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_experience_awards_player_id_created_at_utc",
                table: "experience_awards",
                columns: new[] { "player_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_experience_awards_player_id_idempotency_key",
                table: "experience_awards",
                columns: new[] { "player_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_spell_choice_offers_player_id_consumed_at_utc",
                table: "spell_choice_offers",
                columns: new[] { "player_id", "consumed_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_spell_choice_offers_player_id_level",
                table: "spell_choice_offers",
                columns: new[] { "player_id", "level" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "experience_awards");

            migrationBuilder.DropTable(
                name: "player_progressions");

            migrationBuilder.DropTable(
                name: "spell_choice_offers");
        }
    }
}
