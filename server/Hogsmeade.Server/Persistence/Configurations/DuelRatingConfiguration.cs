using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hogsmeade.Server.Persistence.Configurations;

public sealed class DuelRatingConfiguration : IEntityTypeConfiguration<DuelRating>
{
    public void Configure(EntityTypeBuilder<DuelRating> builder)
    {
        builder.ToTable("duel_ratings", table =>
        {
            table.HasCheckConstraint("ck_duel_ratings_rating_non_negative", "rating >= 0");
            table.HasCheckConstraint("ck_duel_ratings_wins_non_negative", "wins >= 0");
            table.HasCheckConstraint("ck_duel_ratings_losses_non_negative", "losses >= 0");
        });
        builder.HasKey(x => x.PlayerId);
        builder.Property(x => x.PlayerId).HasMaxLength(64).IsRequired();
        builder.Property(x => x.DisplayName).HasMaxLength(64).IsRequired();
        builder.Property(x => x.Rating).IsRequired();
        builder.Property(x => x.Wins).IsRequired();
        builder.Property(x => x.Losses).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired();
        builder.HasIndex(x => new { x.Rating, x.Wins });
    }
}
