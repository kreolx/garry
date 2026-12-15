using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence;
using Hogsmeade.Server.Persistence.Entities;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hogsmeade.Tests.Integration;

public sealed class PostgresRealtimePersistenceTests : IAsyncLifetime
{
    private const string AdminConnectionString =
        "Host=localhost;Port=5432;Database=hogsmeade;Username=hogsmeade;Password=hogsmeade_dev_password;Timeout=3";

    private readonly string _databaseName = $"hogsmeade_rt_test_{Guid.NewGuid():N}";
    private bool _available;
    private DbContextOptions<HogsmeadeDbContext> _options = null!;
    private EconomyService _economy = null!;
    private EfWorldPersistenceStore _worldStore = null!;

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

        _economy = new EconomyService(new EfEconomyStore(factory), new ServerShopCatalog());
        _worldStore = new EfWorldPersistenceStore(factory);
        _available = true;
    }

    public async Task DisposeAsync()
    {
        if (!_available) return;
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(AdminConnectionString);
        await admin.OpenAsync();
        await using var drop = admin.CreateCommand();
        drop.CommandText = $"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)";
        await drop.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task SpendAsync_AgainstPostgreSql_IsIdempotent_AndRejectsOverdrawAndKeyReuse()
    {
        if (!_available) return;
        var playerId = Guid.NewGuid();
        await _economy.GrantAsync(playerId, new GrantRequestDto(20, 0, "grant", "grant-1"));

        var request = new SpendRequestDto(5, "minigame_entry", "entry-1", "Gobstones");
        var results = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => _economy.SpendAsync(playerId, request))));

        Assert.All(results, r => Assert.True(r.Success));
        Assert.Single(results.Select(r => r.LedgerEntryId).Distinct());
        Assert.Equal(7, results.Count(r => r.IsReplay));
        Assert.Equal(15L, (await _economy.GetWalletAsync(playerId)).Galleons);

        var conflict = await _economy.SpendAsync(playerId, request with { AmountGalleons = 3 });
        Assert.False(conflict.Success);
        Assert.Equal(ErrorCode.IdempotencyConflict, conflict.ErrorCode);

        var overdraw = await _economy.SpendAsync(playerId, new SpendRequestDto(50, "minigame_entry", "entry-2", "Gobstones"));
        Assert.False(overdraw.Success);
        Assert.Equal(ErrorCode.InsufficientFunds, overdraw.ErrorCode);
        Assert.Equal(15L, (await _economy.GetWalletAsync(playerId)).Galleons);
    }

    [Fact]
    public async Task WorldPersistenceStore_AgainstPostgreSql_UpsertsSnowDeltasAndCheckpoints()
    {
        if (!_available) return;
        var playerId = Guid.NewGuid();
        await _economy.EnsureWalletAsync(playerId, "PersistWizard");
        var now = DateTimeOffset.UtcNow;

        var delta = new SnowDeltaRecord(77L, 1, 0, 0, 10, 12, SnowCoverState.Cleared, 10000, now, now.AddMinutes(5));
        await _worldStore.SaveSnowDeltasAsync([delta]);
        await _worldStore.SaveSnowDeltasAsync([delta with { State = SnowCoverState.Deep, ClearedPermyriad = 0, RestoreAtUtc = null }]);

        var loadedSnow = await _worldStore.LoadSnowDeltasAsync(77L, 0, 0);
        var single = Assert.Single(loadedSnow);
        Assert.Equal(SnowCoverState.Deep, single.State);
        Assert.Null(single.RestoreAtUtc);

        var checkpoint = new PlayerCheckpointRecord(playerId, "d_0_0", "d_0_0:i0", 0, 0, 848.5, 1040.25, null, 3, now);
        await _worldStore.SavePlayerCheckpointAsync(checkpoint);
        await _worldStore.SavePlayerCheckpointAsync(checkpoint with { PosX = 900, FencingSessionId = 4 });

        var loadedCheckpoint = await _worldStore.LoadPlayerCheckpointAsync(playerId);
        Assert.NotNull(loadedCheckpoint);
        Assert.Equal(900, loadedCheckpoint!.PosX);
        Assert.Equal(4, loadedCheckpoint.FencingSessionId);
    }

    private sealed class TestDbContextFactory(DbContextOptions<HogsmeadeDbContext> options) : IDbContextFactory<HogsmeadeDbContext>
    {
        public HogsmeadeDbContext CreateDbContext() => new(options);
        public Task<HogsmeadeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new HogsmeadeDbContext(options));
    }
}
