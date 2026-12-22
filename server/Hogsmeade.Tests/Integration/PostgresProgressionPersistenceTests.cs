using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Progression;
using Hogsmeade.Server.Persistence;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hogsmeade.Tests.Integration;

public sealed class PostgresProgressionPersistenceTests : IAsyncLifetime
{
    private const string AdminConnectionString =
        "Host=localhost;Port=5432;Database=hogsmeade;Username=hogsmeade;Password=hogsmeade_dev_password;Timeout=3";

    private readonly string _databaseName = $"hogsmeade_progression_test_{Guid.NewGuid():N}";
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
    public async Task Progression_AgainstPostgreSql_PersistsLevelOfferAndSelectionAcrossInstances()
    {
        if (!_available) return;

        var playerId = Guid.NewGuid();
        var firstService = CreateService();

        var award = await firstService.AwardExperienceAsync(playerId, 260, "award-260");
        Assert.True(award.Success);
        Assert.Equal(2, award.State.Level);
        Assert.Equal(10L, award.State.Experience);
        Assert.Equal(260L, award.State.TotalExperience);
        Assert.NotNull(award.State.PendingOffer);
        var offer = award.State.PendingOffer!;
        Assert.Equal(3, offer.SpellChoices.Count);
        var offerId = offer.OfferId;
        var choiceIds = offer.SpellChoices.Select(c => c.SpellId).ToArray();

        // Fresh store/service instances over the same database see identical state and offer.
        var reloaded = CreateService();
        var state = await reloaded.GetOrCreateAsync(playerId);
        Assert.Equal(2, state.Level);
        Assert.Equal(10L, state.Experience);
        Assert.Equal(260L, state.TotalExperience);
        Assert.Equal(200L, state.ExperienceRequired);
        Assert.NotNull(state.PendingOffer);
        var persistedOffer = state.PendingOffer!;
        Assert.Equal(offerId, persistedOffer.OfferId);
        Assert.Equal(choiceIds, persistedOffer.SpellChoices.Select(c => c.SpellId).ToArray());

        // Selection consumes the offer and grants exactly one inventory row; replay does not duplicate.
        var selection = await reloaded.SelectSpellAsync(playerId, offerId, choiceIds[0]);
        Assert.True(selection.Success);
        Assert.False(selection.IsReplay);
        Assert.Null(selection.State.PendingOffer);

        var replay = await reloaded.SelectSpellAsync(playerId, offerId, choiceIds[0]);
        Assert.True(replay.Success);
        Assert.True(replay.IsReplay);

        await using (var db = new HogsmeadeDbContext(_options))
        {
            var offerRow = await db.SpellChoiceOffers.SingleAsync(x => x.Id == Guid.Parse(offerId));
            Assert.NotNull(offerRow.ConsumedAtUtc);
            Assert.Equal(choiceIds[0], offerRow.SelectedSpellId);

            var item = await db.InventoryItems.SingleAsync(x => x.PlayerId == playerId && x.ItemId == $"spell_{choiceIds[0]}");
            Assert.Equal(1, item.Quantity);
            Assert.Equal(1, await db.InventoryItems.CountAsync(x => x.PlayerId == playerId));
        }

        // A third instance confirms the consumed offer stays consumed.
        var third = CreateService();
        var conflict = await third.SelectSpellAsync(playerId, offerId, choiceIds[1]);
        Assert.False(conflict.Success);
        Assert.Equal(ErrorCode.Conflict, conflict.ErrorCode);
    }

    [Fact]
    public async Task Progression_AgainstPostgreSql_ConcurrentDuplicateAwardsAreExactlyOnce_AndKeyConflictsAreSafe()
    {
        if (!_available) return;

        var playerId = Guid.NewGuid();
        var service = CreateService();

        var results = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => service.AwardExperienceAsync(playerId, 100, "concurrent-key"))));

        Assert.All(results, r => Assert.True(r.Success));
        Assert.Single(results, r => r is { Success: true, IsReplay: false });
        Assert.Equal(7, results.Count(r => r.IsReplay));

        var state = await CreateService().GetOrCreateAsync(playerId);
        Assert.Equal(1, state.Level);
        Assert.Equal(0L, state.Experience);
        Assert.Equal(100L, state.TotalExperience);
        Assert.NotNull(state.PendingOffer);

        // Same key with a different amount conflicts and leaves persisted state untouched.
        var conflict = await service.AwardExperienceAsync(playerId, 101, "concurrent-key");
        Assert.False(conflict.Success);
        Assert.False(conflict.IsReplay);
        Assert.Equal(ErrorCode.IdempotencyConflict, conflict.ErrorCode);

        var after = await CreateService().GetOrCreateAsync(playerId);
        Assert.Equal(1, after.Level);
        Assert.Equal(0L, after.Experience);
        Assert.Equal(100L, after.TotalExperience);
    }

    private ProgressionService CreateService() =>
        new(new EfProgressionStore(new TestDbContextFactory(_options)));

    private sealed class TestDbContextFactory(DbContextOptions<HogsmeadeDbContext> options) : IDbContextFactory<HogsmeadeDbContext>
    {
        public HogsmeadeDbContext CreateDbContext() => new(options);
        public Task<HogsmeadeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new HogsmeadeDbContext(options));
    }
}
