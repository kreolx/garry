using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hogsmeade.Server.Persistence.Configurations;

public sealed class ExperienceAwardConfiguration : IEntityTypeConfiguration<ExperienceAward>
{
    public void Configure(EntityTypeBuilder<ExperienceAward> builder)
    {
        builder.ToTable("experience_awards", table =>
        {
            table.HasCheckConstraint("ck_experience_awards_amount_positive", "amount > 0");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(128).IsRequired();
        builder.Property(x => x.Amount).IsRequired();
        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.HasIndex(x => new { x.PlayerId, x.IdempotencyKey }).IsUnique();
        builder.HasIndex(x => new { x.PlayerId, x.CreatedAtUtc });

        builder.HasOne(x => x.Player)
            .WithMany()
            .HasForeignKey(x => x.PlayerId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
