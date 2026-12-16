using Hogsmeade.Server.Persistence;
using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Hogsmeade.Tests.Economy;

public sealed class ManaPersistenceTests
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
    public void Wallet_MapsManaColumns_WithDefaults()
    {
        using var db = CreateContext();
        var entity = db.Model.FindEntityType(typeof(Wallet))!;

        var currentMana = entity.FindProperty(nameof(Wallet.CurrentMana))!;
        Assert.False(currentMana.IsNullable);
        Assert.Equal("current_mana", currentMana.GetColumnName());
        Assert.Equal(100.0, currentMana.GetDefaultValue());

        var updatedAt = entity.FindProperty(nameof(Wallet.ManaUpdatedAtUtc))!;
        Assert.False(updatedAt.IsNullable);
        Assert.Equal("mana_updated_at_utc", updatedAt.GetColumnName());
        Assert.Equal("now()", updatedAt.GetDefaultValueSql());
    }

    [Fact]
    public void GenerateCreateScript_IncludesManaColumns()
    {
        using var db = CreateContext();
        var ddl = db.Database.GenerateCreateScript();

        Assert.Contains("current_mana", ddl);
        Assert.Contains("mana_updated_at_utc", ddl);
    }

    [Fact]
    public void WalletMigrations_AddAndRemoveManaColumns()
    {
        var migrationsAssembly = typeof(HogsmeadeDbContext).Assembly;
        var addWalletMana = migrationsAssembly.GetType("Hogsmeade.Server.Persistence.Migrations.AddWalletMana");
        Assert.NotNull(addWalletMana);

        var up = addWalletMana!.GetMethod("Up", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.NotNull(up);
        var down = addWalletMana.GetMethod("Down", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.NotNull(down);
    }
}
