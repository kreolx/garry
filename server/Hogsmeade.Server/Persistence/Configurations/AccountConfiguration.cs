using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hogsmeade.Server.Persistence.Configurations;

public sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> builder)
    {
        builder.ToTable("accounts", table =>
        {
            table.HasCheckConstraint("ck_accounts_settings_json_size", "octet_length(settings_json::text) <= 4096");
            table.HasCheckConstraint("ck_accounts_equipped_cosmetics_json_size", "octet_length(equipped_cosmetics_json::text) <= 2048");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Provider).HasMaxLength(32).IsRequired();
        builder.Property(x => x.ExternalId).HasMaxLength(128).IsRequired();
        builder.Property(x => x.DisplayName).HasMaxLength(64).IsRequired();
        builder.Property(x => x.Gender).HasMaxLength(16);
        builder.Property(x => x.Faculty).HasMaxLength(32);
        builder.Property(x => x.PasswordHash).HasMaxLength(512);
        builder.Property(x => x.SettingsJson).HasColumnType("jsonb").IsRequired().HasDefaultValue("{}");
        builder.Property(x => x.EquippedCosmeticsJson).HasColumnType("jsonb").IsRequired().HasDefaultValue("{}");
        builder.HasIndex(x => new { x.Provider, x.ExternalId }).IsUnique();

        builder.HasOne(x => x.Wallet)
            .WithOne(x => x.Player)
            .HasForeignKey<Wallet>(x => x.PlayerId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Sessions)
            .WithOne(x => x.Account)
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
