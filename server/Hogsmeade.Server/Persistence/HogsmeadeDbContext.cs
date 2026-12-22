using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Hogsmeade.Server.Persistence;

public sealed class HogsmeadeDbContext(DbContextOptions<HogsmeadeDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<Wallet> Wallets => Set<Wallet>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<InventoryItem> InventoryItems => Set<InventoryItem>();
    public DbSet<PaymentOrder> PaymentOrders => Set<PaymentOrder>();
    public DbSet<SnowDelta> SnowDeltas => Set<SnowDelta>();
    public DbSet<PlayerCheckpoint> PlayerCheckpoints => Set<PlayerCheckpoint>();
    public DbSet<DuelRating> DuelRatings => Set<DuelRating>();
    public DbSet<PlayerProgression> PlayerProgressions => Set<PlayerProgression>();
    public DbSet<SpellChoiceOffer> SpellChoiceOffers => Set<SpellChoiceOffer>();
    public DbSet<ExperienceAward> ExperienceAwards => Set<ExperienceAward>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(HogsmeadeDbContext).Assembly);
    }
}
