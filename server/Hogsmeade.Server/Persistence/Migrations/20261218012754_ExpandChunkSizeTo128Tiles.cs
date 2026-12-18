using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Hogsmeade.Server.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExpandChunkSizeTo128Tiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_snow_deltas_tile_x_range",
                table: "snow_deltas");

            migrationBuilder.DropCheckConstraint(
                name: "ck_snow_deltas_tile_y_range",
                table: "snow_deltas");

            migrationBuilder.AddCheckConstraint(
                name: "ck_snow_deltas_tile_x_range",
                table: "snow_deltas",
                sql: "tile_x >= 0 AND tile_x < 128");

            migrationBuilder.AddCheckConstraint(
                name: "ck_snow_deltas_tile_y_range",
                table: "snow_deltas",
                sql: "tile_y >= 0 AND tile_y < 128");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_snow_deltas_tile_x_range",
                table: "snow_deltas");

            migrationBuilder.DropCheckConstraint(
                name: "ck_snow_deltas_tile_y_range",
                table: "snow_deltas");

            migrationBuilder.AddCheckConstraint(
                name: "ck_snow_deltas_tile_x_range",
                table: "snow_deltas",
                sql: "tile_x >= 0 AND tile_x < 64");

            migrationBuilder.AddCheckConstraint(
                name: "ck_snow_deltas_tile_y_range",
                table: "snow_deltas",
                sql: "tile_y >= 0 AND tile_y < 64");
        }
    }
}
