using Hogsmeade.Server.Modules.Duels;
using Hogsmeade.Server.Persistence;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hogsmeade.Tests.Integration;

public sealed class PostgresDuelRatingPersistenceTests : IAsyncLifetime
{
    private const string AdminConnectionString =
        "Host=localhost;Port=5432;Database=hogsmeade;Username=hogsmeade;Password=hogsmeade_dev_password;Timeout=3";

    private readonly string _databaseName = $"hogsmeade_duel_test_{Guid.NewGuid():N}";
    private string _adminConnectionString = AdminConnectionString;
    private bool _databaseCreated;
    private bool _available;
    private DbContextOptions<HogsmeadeDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
        var adminBuilder = new NpgsqlConnectionStringBuilder(configured ?? AdminConnectionString)
        {
            Database = "hogsmeade",
            Timeout = 3,
        };
        _adminConnectionString = adminBuilder.ConnectionString;

        try
        {
            await using var admin = new NpgsqlConnection(adminBuilder.ConnectionString);
            await admin.OpenAsync();
            await using var create = admin.CreateCommand();
            create.CommandText = $"CREATE DATABASE \"{_databaseName}\"";
            await create.ExecuteNonQueryAsync();
            _databaseCreated = true;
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

        _available = true;
    }

    public async Task DisposeAsync()
    {
        if (!_databaseCreated) return;
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        await using var drop = admin.CreateCommand();
        drop.CommandText = $"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)";
        await drop.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task DuelRatings_AgainstPostgreSql_PersistAcrossServiceAndStoreInstances()
    {
        if (!_available) return;

        var firstFactory = new TestDbContextFactory(_options);
        var firstStore = new EfDuelRatingStore(firstFactory);
        var firstService = new DuelService(firstStore);

        Assert.True(firstService.TryCreateChallenge(
            "p_a", "Alice", "p_b", "Bob", "d_0_0:i0", string.Empty, 1000L, out var challenge, out var error), error);
        var accepted = firstService.Respond(challenge.ChallengeId, "p_b", accept: true, nowMs: 1001L);
        Assert.Equal(DuelResponseStatus.Accepted, accepted.Status);
        var duel = Assert.IsType<DuelState>(accepted.Duel);

        var completion = await firstService.CompleteDuelAsync(duel.DuelId, "p_a");
        Assert.NotNull(completion);
        Assert.Equal(1025, completion.WinnerRating);
        Assert.Equal(1000, completion.LoserRating);

        // Fresh store and service instances over the same database must observe the persisted duel result.
        var secondFactory = new TestDbContextFactory(_options);
        var secondStore = new EfDuelRatingStore(secondFactory);
        var secondService = new DuelService(secondStore);

        Assert.Equal(1025, await secondService.GetRatingAsync("p_a"));
        Assert.Equal(1000, await secondService.GetRatingAsync("p_b"));

        var board = await secondService.BuildLeaderboardAsync("p_b", "Bob");
        Assert.Equal(2, board.Top.Count);

        var winner = Assert.Single(board.Top, entry => entry.PlayerId == "p_a");
        Assert.Equal(1, winner.Rank);
        Assert.Equal("Alice", winner.DisplayName);
        Assert.Equal(1025, winner.Rating);
        Assert.Equal(1, winner.Wins);
        Assert.Equal(0, winner.Losses);

        Assert.Equal("p_b", board.Self.PlayerId);
        Assert.Equal(2, board.Self.Rank);
        Assert.Equal("Bob", board.Self.DisplayName);
        Assert.Equal(1000, board.Self.Rating);
        Assert.Equal(0, board.Self.Wins);
        Assert.Equal(1, board.Self.Losses);

        // EnsureAsync updates non-empty names without resetting stats, and ignores empty names.
        var renamed = await secondStore.EnsureAsync("p_a", "AliceRenamed");
        Assert.Equal("AliceRenamed", renamed.DisplayName);
        Assert.Equal(1025, renamed.Rating);
        Assert.Equal(1, renamed.Wins);
        Assert.Equal(0, renamed.Losses);

        var unchanged = await secondStore.EnsureAsync("p_a", string.Empty);
        Assert.Equal("AliceRenamed", unchanged.DisplayName);

        // A third store instance confirms the rename and both rows are durable.
        var thirdStore = new EfDuelRatingStore(new TestDbContextFactory(_options));
        var persistedWinner = await thirdStore.GetAsync("p_a");
        Assert.NotNull(persistedWinner);
        Assert.Equal("AliceRenamed", persistedWinner!.DisplayName);
        Assert.Equal(1025, persistedWinner.Rating);
        Assert.Equal(1, persistedWinner.Wins);

        var all = await thirdStore.GetAllAsync();
        Assert.Equal(2, all.Count);
        Assert.Contains(all, r => r.PlayerId == "p_b" && r.DisplayName == "Bob" && r.Losses == 1);
    }

    [Fact]
    public async Task DuelRatingStore_AgainstPostgreSql_ConcurrentUpdatesAndNameClamping_AreAtomic()
    {
        if (!_available) return;

        var factory = new TestDbContextFactory(_options);
        var store = new EfDuelRatingStore(factory);

        var longName = new string('А', 80);
        var ensured = await store.EnsureAsync("p_clamp", longName);
        Assert.Equal(64, ensured.DisplayName.Length);

        // Concurrent EnsureAsync calls for the same new player must not fail on the primary key.
        var concurrentEnsured = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => store.EnsureAsync("p_shared", "Shared"))));
        Assert.All(concurrentEnsured, record => Assert.Equal(1000, record.Rating));

        await store.EnsureAsync("p_x", "X");
        await store.EnsureAsync("p_y", "Y");

        // Row locks are acquired in deterministic player_id order and retried on conflicts.
        var duels = Enumerable.Range(0, 4)
            .SelectMany(_ => new[]
            {
                Task.Run(() => store.RecordResultAsync("p_x", "X", "p_y", "Y", DuelService.WinnerRatingDelta)),
                Task.Run(() => store.RecordResultAsync("p_y", "Y", "p_x", "X", DuelService.WinnerRatingDelta)),
            })
            .ToArray();
        await Task.WhenAll(duels);

        var reloaded = new EfDuelRatingStore(new TestDbContextFactory(_options));
        var x = await reloaded.GetAsync("p_x");
        var y = await reloaded.GetAsync("p_y");
        Assert.NotNull(x);
        Assert.NotNull(y);
        Assert.Equal(1100, x!.Rating);
        Assert.Equal(4, x.Wins);
        Assert.Equal(4, x.Losses);
        Assert.Equal(1100, y!.Rating);
        Assert.Equal(4, y.Wins);
        Assert.Equal(4, y.Losses);
    }

    private sealed class TestDbContextFactory(DbContextOptions<HogsmeadeDbContext> options) : IDbContextFactory<HogsmeadeDbContext>
    {
        public HogsmeadeDbContext CreateDbContext() => new(options);
        public Task<HogsmeadeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new HogsmeadeDbContext(options));
    }
}
