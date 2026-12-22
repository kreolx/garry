using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hogsmeade.Server.Persistence.Configurations;

public sealed class SpellChoiceOfferConfiguration : IEntityTypeConfiguration<SpellChoiceOffer>
{
    public void Configure(EntityTypeBuilder<SpellChoiceOffer> builder)
    {
        builder.ToTable("spell_choice_offers", table =>
        {
            table.HasCheckConstraint("ck_spell_choice_offers_level_non_negative", "level >= 0");
            table.HasCheckConstraint("ck_spell_choice_offers_spell_ids_json_size", "octet_length(spell_ids_json::text) <= 2048");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Level).IsRequired();
        builder.Property(x => x.SpellIdsJson).HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.SelectedSpellId).HasMaxLength(64);
        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.HasIndex(x => new { x.PlayerId, x.Level }).IsUnique();
        builder.HasIndex(x => new { x.PlayerId, x.ConsumedAtUtc });

        builder.HasOne(x => x.Player)
            .WithMany()
            .HasForeignKey(x => x.PlayerId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
