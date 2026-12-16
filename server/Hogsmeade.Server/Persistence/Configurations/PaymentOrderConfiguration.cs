using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hogsmeade.Server.Persistence.Configurations;

public sealed class PaymentOrderConfiguration : IEntityTypeConfiguration<PaymentOrder>
{
    public void Configure(EntityTypeBuilder<PaymentOrder> builder)
    {
        builder.ToTable("payment_orders", table =>
        {
            table.HasCheckConstraint("ck_payment_orders_galleons_amount_positive", "galleons_amount > 0");
            table.HasCheckConstraint("ck_payment_orders_amount_minor_units_positive", "amount_minor_units > 0");
            table.HasCheckConstraint("ck_payment_orders_votes_amount_positive", "votes_amount IS NULL OR votes_amount > 0");
            table.HasCheckConstraint("ck_payment_orders_app_order_id_positive", "app_order_id IS NULL OR app_order_id > 0");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Provider).HasMaxLength(32).IsRequired();
        builder.Property(x => x.ProviderPaymentId).HasMaxLength(128);
        builder.Property(x => x.ConfirmationUrl).HasMaxLength(2048);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(128).IsRequired();
        builder.Property(x => x.Currency).HasMaxLength(8).IsRequired();
        builder.Property(x => x.ExternalItemId).HasMaxLength(64);
        builder.Property(x => x.ExternalUserId).HasMaxLength(128);
        builder.Property(x => x.ProviderItemId).HasMaxLength(128);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.HasIndex(x => new { x.PlayerId, x.IdempotencyKey }).IsUnique();
        builder.HasIndex(x => x.ProviderPaymentId)
            .IsUnique()
            .HasFilter("\"provider_payment_id\" IS NOT NULL");
        builder.HasIndex(x => x.AppOrderId)
            .IsUnique()
            .HasFilter("\"app_order_id\" IS NOT NULL");
        builder.HasIndex(x => new { x.Provider, x.ExternalItemId })
            .IsUnique()
            .HasFilter("\"external_item_id\" IS NOT NULL");

        builder.HasOne(x => x.Player)
            .WithMany()
            .HasForeignKey(x => x.PlayerId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
