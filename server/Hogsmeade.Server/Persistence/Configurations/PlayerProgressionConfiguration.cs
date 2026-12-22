using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hogsmeade.Server.Persistence.Configurations;

public sealed class PlayerProgressionConfiguration : IEntityTypeConfiguration<PlayerProgression>
{
    public void Configure(EntityTypeBuilder<PlayerProgression> builder)
    {
        builder.ToTable("player_progressions", table =>
        {
            table.HasCheckConstraint("ck_player_progressions_level_non_negative", "level >= 0");
            table.HasCheckConstraint("ck_player_progressions_experience_non_negative", "experience >= 0");
            table.HasCheckConstraint("ck_player_progressions_total_experience_non_negative", "total_experience >= 0");
        });
        builder.HasKey(x => x.PlayerId);
        builder.Property(x => x.Level).IsRequired();
        builder.Property(x => x.Experience).IsRequired();
        builder.Property(x => x.TotalExperience).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();

        builder.HasOne(x => x.Player)
            .WithMany()
            .HasForeignKey(x => x.PlayerId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
