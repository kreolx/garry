using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hogsmeade.Tests.Economy;

public sealed class PostgresRedeemAndSettingsTests : IAsyncLifetime
{
    private const string AdminConnectionString =
        "Host=localhost;Port=5432;Database=hogsmeade;Username=hogsmeade;Password=hogsmeade_dev_password;Timeout=3";

    private readonly string _databaseName = $"hogsmeade_settings_test_{Guid.NewGuid():N}";
    private bool _available;
    private DbContextOptions<HogsmeadeDbContext> _options = null!;
    private EconomyService _economy = null!;
    private AccountSettingsService _settings = null!;

    public async Task InitializeAsync()
    {
        var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
        var adminBuilder = new NpgsqlConnectionStringBuilder(configured ?? AdminConnectionString)
        {
            Database = "hogsmeade",
            Timeout = 3,
        };

        try
        {
            await using var admin = new NpgsqlConnection(adminBuilder.ConnectionString);
            await admin.OpenAsync();
            await using var create = admin.CreateCommand();
            create.CommandText = $"CREATE DATABASE \"{_databaseName}\"";
            await create.ExecuteNonQueryAsync();
            _available = true;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            _available = false;
            return;
        }

        var testConnection = new NpgsqlConnectionStringBuilder(adminBuilder.ConnectionString)
        {
            Database = _databaseName,
        }.ConnectionString;

        _options = new DbContextOptionsBuilder<HogsmeadeDbContext>()
            .UseNpgsql(testConnection)
            .UseSnakeCaseNamingConvention()
            .Options;

        var factory = new TestDbContextFactory(_options);
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();
        }

        var catalog = new ServerShopCatalog();
        _economy = new EconomyService(new EfEconomyStore(factory), catalog);
        _settings = new AccountSettingsService(new EfAccountSettingsStore(factory), catalog);
    }

    public async Task DisposeAsync()
    {
        if (!_available)
        {
            return;
        }

        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(AdminConnectionString);
        await admin.OpenAsync();
        await using var drop = admin.CreateCommand();
        drop.CommandText = $"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)";
        await drop.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Postgres_ConcurrentRedeem_NeverOverdrawsTickets_AndPersistsAtomically()
    {
        if (!_available) return;
        var playerId = Guid.NewGuid();
        await _economy.GrantAsync(playerId, new GrantRequestDto(25, 9, "grant", "g1"));

        var results = await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(i => Task.Run(() => _economy.RedeemAsync(playerId, new RedeemRequestDto("scarf_frost_knit", $"redeem-{i}")))));

        Assert.Equal(3, results.Count(x => x.Success));
        Assert.Equal(13, results.Count(x => x.ErrorCode == ErrorCode.InsufficientFunds));

        await using var db = new HogsmeadeDbContext(_options);
        var wallet = await db.Wallets.SingleAsync(x => x.PlayerId == playerId);
        Assert.Equal(0L, wallet.Tickets);
        Assert.Equal(25L, wallet.Galleons);
        Assert.Equal(3, (await db.InventoryItems.SingleAsync(x => x.PlayerId == playerId && x.ItemId == "scarf_frost_knit")).Quantity);
        Assert.Equal(3, await db.LedgerEntries.CountAsync(x => x.PlayerId == playerId && x.Reason == "redeem" && x.TicketsDelta == -3));
    }

    [Fact]
    public async Task Postgres_RedeemReplayAndKeyConflict_AreIdempotent()
    {
        if (!_available) return;
        var playerId = Guid.NewGuid();
        await _economy.GrantAsync(playerId, new GrantRequestDto(0, 10, "grant", "g1"));
        var request = new RedeemRequestDto("robe_midnight_snow", "redeem-1");

        var first = await _economy.RedeemAsync(playerId, request);
        var replay = await _economy.RedeemAsync(playerId, request);
        var conflict = await _economy.RedeemAsync(playerId, new RedeemRequestDto("scarf_frost_knit", "redeem-1"));

        Assert.True(first.Success);
        Assert.True(replay.IsReplay);
        Assert.Equal(first.LedgerEntryId, replay.LedgerEntryId);
        Assert.Equal(first.Wallet, replay.Wallet);
        Assert.Equal(ErrorCode.IdempotencyConflict, conflict.ErrorCode);
        Assert.Equal(5L, (await _economy.GetWalletAsync(playerId)).Tickets);
        Assert.Equal(1, Assert.Single(await _economy.GetInventoryAsync(playerId)).Quantity);
    }

    [Fact]
    public async Task Postgres_AccountSettings_PersistAsJsonb_AndEnforceOwnership()
    {
        if (!_available) return;
        var playerId = Guid.NewGuid();
        await _economy.GetWalletAsync(playerId);

        await using (var db = new HogsmeadeDbContext(_options))
        {
            var accountEntity = db.Model.FindEntityType(typeof(Hogsmeade.Server.Persistence.Entities.Account))!;
            Assert.Equal("jsonb", accountEntity.FindProperty(nameof(Hogsmeade.Server.Persistence.Entities.Account.SettingsJson))!.GetColumnType());
            Assert.Equal("jsonb", accountEntity.FindProperty(nameof(Hogsmeade.Server.Persistence.Entities.Account.EquippedCosmeticsJson))!.GetColumnType());

            var stored = await db.Accounts.SingleAsync(x => x.Id == playerId);
            Assert.Equal("{}", stored.SettingsJson);
            Assert.Equal("{}", stored.EquippedCosmeticsJson);
        }

        var unowned = await _settings.UpdateAsync(playerId, new UpdateAccountSettingsRequestDto(
            "high", false, false, null, 0.7, new() { ["robe_color"] = "festive_robe" }));
        Assert.False(unowned.Success);
        Assert.Equal(ErrorCode.PermissionDenied, unowned.ErrorCode);

        await _economy.GrantAsync(playerId, new GrantRequestDto(100, 5, "grant", "g1"));
        await _economy.PurchaseAsync(playerId, new PurchaseRequestDto("festive_robe", 1, "buy-robe"));
        await _economy.RedeemAsync(playerId, new RedeemRequestDto("scarf_frost_knit", "redeem-scarf"));

        var updated = await _settings.UpdateAsync(playerId, new UpdateAccountSettingsRequestDto(
            "low", true, true, null, 0.35,
            new() { ["robe_color"] = "festive_robe", ["accessory_id"] = "scarf_frost_knit" }));

        Assert.True(updated.Success);
        await using (var db = new HogsmeadeDbContext(_options))
        {
            var stored = await db.Accounts.AsNoTracking().SingleAsync(x => x.Id == playerId);
            using var settingsDoc = System.Text.Json.JsonDocument.Parse(stored.SettingsJson);
            Assert.Equal("low", settingsDoc.RootElement.GetProperty("quality").GetString());
            using var equippedDoc = System.Text.Json.JsonDocument.Parse(stored.EquippedCosmeticsJson);
            Assert.Equal("festive_robe", equippedDoc.RootElement.GetProperty("robe_color").GetString());
        }

        var reloaded = await _settings.GetAsync(playerId);
        Assert.Equal("low", reloaded.Settings!.Quality);
        Assert.True(reloaded.Settings.ReducedMotion);
        Assert.True(reloaded.Settings.Mute);
        Assert.Equal(0.35, reloaded.Settings.Volume);
        Assert.Equal("scarf_frost_knit", reloaded.Settings.EquippedCosmetics["accessory_id"]);
    }

    [Fact]
    public async Task Postgres_ConcurrentSettingsAndRedeem_SerializeWithoutErrors()
    {
        if (!_available) return;
        var playerId = Guid.NewGuid();
        await _economy.GrantAsync(playerId, new GrantRequestDto(0, 30, "grant", "g1"));

        var redeems = Enumerable.Range(0, 6)
            .Select(i => Task.Run(() => _economy.RedeemAsync(playerId, new RedeemRequestDto("scarf_frost_knit", $"r-{i}"))));
        var writes = Enumerable.Range(0, 6)
            .Select(i => Task.Run(() => _settings.UpdateAsync(playerId, new UpdateAccountSettingsRequestDto(
                i % 2 == 0 ? "low" : "high", i % 2 == 1, false, null, 0.5, null))));

        await Task.WhenAll(redeems.Cast<Task>().Concat(writes));

        Assert.Equal(12L, (await _economy.GetWalletAsync(playerId)).Tickets);
        Assert.Equal(6, Assert.Single(await _economy.GetInventoryAsync(playerId)).Quantity);
        var finalSettings = await _settings.GetAsync(playerId);
        Assert.True(finalSettings.Success);
        Assert.Contains(finalSettings.Settings!.Quality, new[] { "high", "low" });
    }

    private sealed class TestDbContextFactory(DbContextOptions<HogsmeadeDbContext> options) : IDbContextFactory<HogsmeadeDbContext>
    {
        public HogsmeadeDbContext CreateDbContext() => new(options);
        public Task<HogsmeadeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new HogsmeadeDbContext(options));
    }
}
