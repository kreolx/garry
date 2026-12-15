using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Payments;
using Hogsmeade.Server.Modules.Payments.Providers;
using Hogsmeade.Server.Persistence;
using Hogsmeade.Server.Persistence.Entities;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Hogsmeade.Tests.Economy;

public sealed class PostgresEconomyPaymentTests : IAsyncLifetime
{
    private const string AdminConnectionString =
        "Host=localhost;Port=5432;Database=hogsmeade;Username=hogsmeade;Password=hogsmeade_dev_password;Timeout=3";

    private readonly string _databaseName = $"hogsmeade_econ_test_{Guid.NewGuid():N}";
    private bool _available;
    private DbContextOptions<HogsmeadeDbContext> _options = null!;
    private EconomyService _economy = null!;
    private PaymentService _payments = null!;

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

        _economy = new EconomyService(new EfEconomyStore(factory), new ServerShopCatalog());
        var env = new TestHostEnvironment();
        var mock = new MockPaymentProvider(env, Microsoft.Extensions.Options.Options.Create(new PaymentsOptions { MockEnabled = true }));
        var vk = new VkVotesPaymentProvider(
            Microsoft.Extensions.Options.Options.Create(new VkVotesOptions()),
            new ServiceCollection().BuildServiceProvider());
        _payments = new PaymentService(
            new EfPaymentStore(factory),
            new ServerPaymentCatalog(),
            new PaymentProviderResolver([mock, vk]));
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
    public async Task ConcurrentPurchases_AgainstPostgreSql_NeverOverdraw_AndCommitAtomically()
    {
        if (!_available) return;
        var playerId = Guid.NewGuid();
        await _economy.GrantAsync(playerId, new GrantRequestDto(50, 0, "grant", "grant-1"));

        var results = await Task.WhenAll(Enumerable.Range(0, 30)
            .Select(i => Task.Run(() => _economy.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 1, $"buy-{i}")))));

        Assert.Equal(10, results.Count(x => x.Success));
        Assert.Equal(20, results.Count(x => x.ErrorCode == ErrorCode.InsufficientFunds));

        await using var db = new HogsmeadeDbContext(_options);
        var wallet = await db.Wallets.SingleAsync(x => x.PlayerId == playerId);
        Assert.Equal(0L, wallet.Galleons);
        Assert.True(wallet.Galleons >= 0);
        var inventory = await db.InventoryItems.SingleAsync(x => x.PlayerId == playerId && x.ItemId == "butterbeer");
        Assert.Equal(10, inventory.Quantity);
        Assert.Equal(10, await db.LedgerEntries.CountAsync(x => x.PlayerId == playerId && x.Reason == "purchase"));
    }

    [Fact]
    public async Task ConcurrentSameKeyPurchase_AgainstPostgreSql_ChargesOnce()
    {
        if (!_available) return;
        var playerId = Guid.NewGuid();
        await _economy.GrantAsync(playerId, new GrantRequestDto(100, 0, "grant", "grant-1"));
        var request = new PurchaseRequestDto("butterbeer", 2, "same-key");

        var results = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => Task.Run(() => _economy.PurchaseAsync(playerId, request))));

        Assert.All(results, x => Assert.True(x.Success));
        Assert.Single(results.Select(x => x.LedgerEntryId).Distinct());
        Assert.Equal(11, results.Count(x => x.IsReplay));

        await using var db = new HogsmeadeDbContext(_options);
        Assert.Equal(90L, (await db.Wallets.SingleAsync(x => x.PlayerId == playerId)).Galleons);
        Assert.Equal(2, (await db.InventoryItems.SingleAsync(x => x.PlayerId == playerId)).Quantity);
        Assert.Equal(1, await db.LedgerEntries.CountAsync(x => x.PlayerId == playerId && x.Reason == "purchase"));
    }

    [Fact]
    public async Task PurchaseReplayConflictConsumeAndTickets_AgainstPostgreSql_AreIdempotent()
    {
        if (!_available) return;
        var playerId = Guid.NewGuid();
        await _economy.GrantAsync(playerId, new GrantRequestDto(20, 0, "grant", "grant-1"));

        var buyRequest = new PurchaseRequestDto("butterbeer", 2, "buy-1");
        var first = await _economy.PurchaseAsync(playerId, buyRequest);
        var replay = await _economy.PurchaseAsync(playerId, buyRequest);
        var conflict = await _economy.PurchaseAsync(playerId, buyRequest with { Quantity = 1 });
        var poor = await _economy.PurchaseAsync(playerId, new PurchaseRequestDto("festive_robe", 1, "buy-robe"));

        Assert.True(first.Success);
        Assert.True(replay.IsReplay);
        Assert.Equal(first.LedgerEntryId, replay.LedgerEntryId);
        Assert.Equal(first.Wallet, replay.Wallet);
        Assert.Equal(ErrorCode.IdempotencyConflict, conflict.ErrorCode);
        Assert.Equal(ErrorCode.InsufficientFunds, poor.ErrorCode);

        var consume = await _economy.ConsumeAsync(playerId, new ConsumeRequestDto("butterbeer", "consume-1"));
        var consumeReplay = await _economy.ConsumeAsync(playerId, new ConsumeRequestDto("butterbeer", "consume-1"));
        Assert.True(consume.Success);
        Assert.True(consume.Effect!.CosmeticOnly);
        Assert.True(consumeReplay.IsReplay);
        Assert.Equal(consume.LedgerEntryId, consumeReplay.LedgerEntryId);

        var tickets = await _economy.AwardTicketsAsync(playerId, new AwardTicketsRequestDto(7, "minigame_reward", "tickets-1", "match-1"));
        var ticketsReplay = await _economy.AwardTicketsAsync(playerId, new AwardTicketsRequestDto(7, "minigame_reward", "tickets-1", "match-1"));
        var ticketsConflict = await _economy.AwardTicketsAsync(playerId, new AwardTicketsRequestDto(8, "minigame_reward", "tickets-1", "match-1"));
        Assert.True(tickets.Success);
        Assert.True(ticketsReplay.IsReplay);
        Assert.Equal(tickets.LedgerEntryId, ticketsReplay.LedgerEntryId);
        Assert.Equal(ErrorCode.IdempotencyConflict, ticketsConflict.ErrorCode);

        var wallet = await _economy.GetWalletAsync(playerId);
        Assert.Equal(10L, wallet.Galleons);
        Assert.Equal(7L, wallet.Tickets);
        Assert.Equal(1, Assert.Single(await _economy.GetInventoryAsync(playerId)).Quantity);
    }

    [Fact]
    public async Task ConcurrentEnsureWallet_AgainstPostgreSql_CreatesSingleZeroWallet()
    {
        if (!_available) return;
        var playerId = Guid.NewGuid();

        var wallets = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => Task.Run(() => _economy.GetWalletAsync(playerId))));

        Assert.All(wallets, w => Assert.Equal(0L, w.Galleons));
        await using var db = new HogsmeadeDbContext(_options);
        Assert.Equal(1, await db.Accounts.CountAsync(x => x.Id == playerId));
        Assert.Equal(1, await db.Wallets.CountAsync(x => x.PlayerId == playerId));
    }

    [Fact]
    public async Task ConcurrentPaymentCallbacks_AgainstPostgreSql_CreditOnce_AndValidateCallbacks()
    {
        if (!_available) return;
        var playerId = Guid.NewGuid();
        var order = (await _payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_300", "order-1"))).Order!;
        var callback = new VerifiedPaymentCallback(order.OrderId, order.ProviderPaymentId!, order.AmountMinorUnits, order.Currency, playerId);

        var results = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => Task.Run(() => _payments.ProcessVerifiedCallbackAsync("mock", callback))));

        Assert.All(results, x => Assert.True(x.Success));
        Assert.Single(results, x => !x.AlreadyProcessed);
        Assert.Equal(300L, (await _economy.GetWalletAsync(playerId)).Galleons);

        await using (var db = new HogsmeadeDbContext(_options))
        {
            Assert.Equal(1, await db.LedgerEntries.CountAsync(x => x.PlayerId == playerId));
            Assert.Equal(1, await db.PaymentOrders.CountAsync(x => x.PlayerId == playerId && x.Status == PaymentOrderStatus.Completed));
        }

        var secondOrder = (await _payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_100", "order-2"))).Order!;
        var badAmount = await _payments.ProcessVerifiedCallbackAsync(
            "mock", new VerifiedPaymentCallback(secondOrder.OrderId, secondOrder.ProviderPaymentId!, 1, "RUB", playerId));
        var badUser = await _payments.ProcessVerifiedCallbackAsync(
            "mock", new VerifiedPaymentCallback(secondOrder.OrderId, secondOrder.ProviderPaymentId!, secondOrder.AmountMinorUnits, "RUB", Guid.NewGuid()));
        var badProvider = await _payments.ProcessVerifiedCallbackAsync(
            "vk_votes", new VerifiedPaymentCallback(secondOrder.OrderId, secondOrder.ProviderPaymentId!, secondOrder.AmountMinorUnits, "RUB", playerId));

        Assert.Equal(PaymentErrorCode.InvalidAmount, badAmount.ErrorCode);
        Assert.Equal(PaymentErrorCode.InvalidUser, badUser.ErrorCode);
        Assert.Equal(PaymentErrorCode.ProviderMismatch, badProvider.ErrorCode);
        Assert.Equal(300L, (await _economy.GetWalletAsync(playerId)).Galleons);

        var otherPlayer = Guid.NewGuid();
        var otherOrder = (await _payments.CreateOrderAsync(otherPlayer, new CreatePaymentOrderRequestDto("galleons_300", "order-3"))).Order!;
        var reusedProviderId = await _payments.ProcessVerifiedCallbackAsync(
            "mock", new VerifiedPaymentCallback(otherOrder.OrderId, callback.ProviderPaymentId, otherOrder.AmountMinorUnits, "RUB", otherPlayer));

        Assert.False(reusedProviderId.Success);
        Assert.Equal(PaymentErrorCode.InvalidProviderPaymentId, reusedProviderId.ErrorCode);
        Assert.Equal(0L, (await _economy.GetWalletAsync(otherPlayer)).Galleons);
    }

    private sealed class TestDbContextFactory(DbContextOptions<HogsmeadeDbContext> options) : IDbContextFactory<HogsmeadeDbContext>
    {
        public HogsmeadeDbContext CreateDbContext() => new(options);
        public Task<HogsmeadeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new HogsmeadeDbContext(options));
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
