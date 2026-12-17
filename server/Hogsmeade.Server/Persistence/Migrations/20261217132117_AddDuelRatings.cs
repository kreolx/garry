using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hogsmeade.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDuelRatings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "duel_ratings",
                columns: table => new
                {
                    player_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    display_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    rating = table.Column<int>(type: "integer", nullable: false),
                    wins = table.Column<int>(type: "integer", nullable: false),
                    losses = table.Column<int>(type: "integer", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_duel_ratings", x => x.player_id);
                    table.CheckConstraint("ck_duel_ratings_losses_non_negative", "losses >= 0");
                    table.CheckConstraint("ck_duel_ratings_rating_non_negative", "rating >= 0");
                    table.CheckConstraint("ck_duel_ratings_wins_non_negative", "wins >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "ix_duel_ratings_rating_wins",
                table: "duel_ratings",
                columns: new[] { "rating", "wins" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "duel_ratings");
        }
    }
}
