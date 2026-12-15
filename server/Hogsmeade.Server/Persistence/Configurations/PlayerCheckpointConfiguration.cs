using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hogsmeade.Server.Persistence.Configurations;

public sealed class PlayerCheckpointConfiguration : IEntityTypeConfiguration<PlayerCheckpoint>
{
    public void Configure(EntityTypeBuilder<PlayerCheckpoint> builder)
    {
        builder.ToTable("player_checkpoints", table =>
        {
            table.HasCheckConstraint("ck_player_checkpoints_fencing_session_id_non_negative", "fencing_session_id >= 0");
        });
        builder.HasKey(x => x.PlayerId);
        builder.Property(x => x.DistrictId).HasMaxLength(64).IsRequired();
        builder.Property(x => x.InstanceId).HasMaxLength(64);
        builder.Property(x => x.InteriorId).HasMaxLength(128);

        builder.HasOne(x => x.Player)
            .WithMany()
            .HasForeignKey(x => x.PlayerId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
