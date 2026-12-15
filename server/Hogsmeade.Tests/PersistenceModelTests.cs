using Hogsmeade.Server.Persistence;
using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Hogsmeade.Tests;

public sealed class PersistenceModelTests
{
    private static HogsmeadeDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<HogsmeadeDbContext>()
            .UseNpgsql("Host=localhost;Port=5432;Database=hogsmeade;Username=hogsmeade;Password=hogsmeade_dev_password")
            .UseSnakeCaseNamingConvention()
            .Options;
        return new HogsmeadeDbContext(options);
    }

    [Fact]
    public void Model_ContainsAllRequiredEntitiesWithSnakeCaseTables()
    {
        using var db = CreateContext();

        var expected = new Dictionary<Type, string>
        {
            [typeof(Account)] = "accounts",
            [typeof(Session)] = "sessions",
            [typeof(Wallet)] = "wallets",
            [typeof(LedgerEntry)] = "ledger_entries",
            [typeof(InventoryItem)] = "inventory_items",
            [typeof(PaymentOrder)] = "payment_orders",
            [typeof(SnowDelta)] = "snow_deltas",
            [typeof(PlayerCheckpoint)] = "player_checkpoints",
        };

        foreach (var (entityType, tableName) in expected)
        {
            var entity = db.Model.FindEntityType(entityType);
            Assert.NotNull(entity);
            Assert.Equal(tableName, entity.GetTableName());
        }
    }

    [Fact]
    public void LedgerEntry_EnforcesUniquePlayerIdempotencyKey()
    {
        using var db = CreateContext();
        var entity = db.Model.FindEntityType(typeof(LedgerEntry))!;

        var index = Assert.Single(entity.GetIndexes(), i => i.IsUnique && i.Properties.Count == 2);
        Assert.Equal(["player_id", "idempotency_key"], index.Properties.Select(p => p.GetColumnName()));
    }

    [Fact]
    public void Wallet_HasNonNegativeCheckConstraints_AndConcurrencyToken()
    {
        using var db = CreateContext();
        var entity = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Wallet))!;

        var constraints = entity.GetCheckConstraints().Select(c => c.Sql).ToArray();
        Assert.Contains("galleons >= 0", constraints);
        Assert.Contains("tickets >= 0", constraints);
        Assert.True(entity.FindProperty(nameof(Wallet.Version))!.IsConcurrencyToken);
    }

    [Fact]
    public void PaymentOrder_HasFilteredUniqueProviderPaymentIdIndex()
    {
        using var db = CreateContext();
        var entity = db.Model.FindEntityType(typeof(PaymentOrder))!;

        var index = Assert.Single(entity.GetIndexes(), i => i.Properties.Count == 1 && i.Properties[0].Name == nameof(PaymentOrder.ProviderPaymentId));
        Assert.True(index.IsUnique);
        Assert.Equal("\"provider_payment_id\" IS NOT NULL", index.GetFilter());
    }

    [Fact]
    public void SnowDelta_HasUniqueChunkTileIndex()
    {
        using var db = CreateContext();
        var entity = db.Model.FindEntityType(typeof(SnowDelta))!;

        var index = Assert.Single(entity.GetIndexes(), i => i.IsUnique);
        Assert.Equal(
            ["world_seed", "chunk_x", "chunk_y", "tile_x", "tile_y"],
            index.Properties.Select(p => p.GetColumnName()));
    }

    [Fact]
    public void GenerateCreateScript_ProducesPostgreSqlDdl()
    {
        using var db = CreateContext();
        var ddl = db.Database.GenerateCreateScript();

        Assert.Contains("CREATE TABLE accounts", ddl);
        Assert.Contains("CREATE TABLE snow_deltas", ddl);
        Assert.Contains("ck_wallets_galleons_non_negative", ddl);
        Assert.Contains("ix_ledger_entries_player_id_idempotency_key", ddl);
    }
}
