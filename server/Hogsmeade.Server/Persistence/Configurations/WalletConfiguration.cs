using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hogsmeade.Server.Persistence.Configurations;

public sealed class WalletConfiguration : IEntityTypeConfiguration<Wallet>
{
    public void Configure(EntityTypeBuilder<Wallet> builder)
    {
        builder.ToTable("wallets", table =>
        {
            table.HasCheckConstraint("ck_wallets_galleons_non_negative", "galleons >= 0");
            table.HasCheckConstraint("ck_wallets_tickets_non_negative", "tickets >= 0");
        });
        builder.HasKey(x => x.PlayerId);
        builder.Property(x => x.Galleons).IsRequired();
        builder.Property(x => x.Tickets).IsRequired();
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.Property(x => x.CurrentMana).IsRequired().HasDefaultValue(ManaDomain.BaseMaxMana);
        builder.Property(x => x.ManaUpdatedAtUtc).IsRequired().HasDefaultValueSql("now()");
    }
}
