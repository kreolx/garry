using Hogsmeade.Contracts;
using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hogsmeade.Server.Persistence.Configurations;

public sealed class SnowDeltaConfiguration : IEntityTypeConfiguration<SnowDelta>
{
    public void Configure(EntityTypeBuilder<SnowDelta> builder)
    {
        builder.ToTable("snow_deltas", table =>
        {
            table.HasCheckConstraint("ck_snow_deltas_cleared_permyriad_range", "cleared_permyriad BETWEEN 0 AND 10000");
            table.HasCheckConstraint("ck_snow_deltas_tile_x_range", $"tile_x >= 0 AND tile_x < {ProtocolConstants.ChunkSizeTiles}");
            table.HasCheckConstraint("ck_snow_deltas_tile_y_range", $"tile_y >= 0 AND tile_y < {ProtocolConstants.ChunkSizeTiles}");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.HasIndex(x => new { x.WorldSeed, x.ChunkX, x.ChunkY, x.TileX, x.TileY }).IsUnique();
        builder.HasIndex(x => new { x.WorldSeed, x.ChunkX, x.ChunkY });
    }
}
