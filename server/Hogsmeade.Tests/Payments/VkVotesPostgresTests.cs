using System.Security.Claims;
using Hogsmeade.Server.Modules.Auth;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Payments;
using Hogsmeade.Server.Modules.Payments.Providers;
using Hogsmeade.Server.Persistence;
using Hogsmeade.Server.Persistence.Entities;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Hogsmeade.Tests.Payments;

public sealed class VkVotesPostgresTests : IAsyncLifetime
{
    private const string AdminConnectionString =
        "Host=localhost;Port=5432;Database=hogsmeade;Username=hogsmeade;Password=hogsmeade_dev_password;Timeout=3";

    private readonly string _databaseName = $"hogsmeade_vk_test_{Guid.NewGuid():N}";
    private bool _available;
    private DbContextOptions<HogsmeadeDbContext> _options = null!;
    private TestDbContextFactory _factory = null!;
    private PaymentService _payments = null!;
    private EconomyService _economy = null!;
    private IAccountStore _accounts = null!;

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

        _options = new DbContextOptionsBuilder<HogsmeadeDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(adminBuilder.ConnectionString) { Database = _databaseName }.ConnectionString)
            .UseSnakeCaseNamingConvention()
            .Options;

        _factory = new TestDbContextFactory(_options);
        await using (var db = await _factory.CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();
        }

        var vkOptions = Options.Create(new VkVotesOptions
        {
            Enabled = true,
            AppId = "6736218",
            Secret = "abcdEFGHji12345",
        });
        var httpContext = new DefaultHttpContext();
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(AuthModule.ProviderClaim, "vk_mini_app"),
            new Claim(AuthModule.VkAppIdClaim, "6736218"),
            new Claim(AuthModule.VkUserIdClaim, "494075"),
        ], "test"));
        var accessor = new FixedHttpContextAccessor(httpContext);

        var catalog = new ServerPaymentCatalog();
        var store = new EfPaymentStore(_factory);
        var verifier = new VkVotesCallbackVerifier(vkOptions, store, catalog);
        var orderClient = new VkVotesOrderClient(vkOptions, store, accessor);
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddSingleton<IVkVotesCallbackVerifier>(verifier);
        services.AddSingleton<IVkVotesOrderClient>(orderClient);

        _accounts = new EfAccountStore(_factory);
        _economy = new EconomyService(new EfEconomyStore(_factory), new ServerShopCatalog());
        _payments = new PaymentService(
            store,
            catalog,
            new PaymentProviderResolver([new VkVotesPaymentProvider(vkOptions, services.BuildServiceProvider())]));
        _available = true;
    }

    public async Task DisposeAsync()
    {
        if (!_available)
        {
            return;
        }

        NpgsqlConnection.ClearAllPools();
        var configured = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
        await using var admin = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(configured ?? AdminConnectionString) { Database = "hogsmeade" }.ConnectionString);
        await admin.OpenAsync();
        await using var drop = admin.CreateCommand();
        drop.CommandText = $"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)";
        await drop.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Postgres_VkVotes_Sequence_Mapping_ExactlyOnceChargeAndRefund()
    {
        if (!_available) return;

        var accounts = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => _accounts.ResolveExternalAccountAsync("vk_mini_app", "494075", null))));
        Assert.Single(accounts.Select(x => x.Id).Distinct());
        var playerId = accounts[0].Id;

        await using (var db = new HogsmeadeDbContext(_options))
        {
            Assert.Equal(1, await db.Accounts.CountAsync(x => x.Provider == "vk_mini_app" && x.ExternalId == "494075"));
        }

        var firstResult = await _payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_100", "pg-vk-1", "vk_votes"));
        var secondResult = await _payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_100", "pg-vk-2", "vk_votes"));
        Assert.True(firstResult.Success, firstResult.Message);
        Assert.True(secondResult.Success, secondResult.Message);
        var first = firstResult.Order!;
        var second = secondResult.Order!;
        Assert.NotNull(first.AppOrderId);
        Assert.NotNull(second.AppOrderId);
        Assert.NotEqual(first.AppOrderId, second.AppOrderId);
        Assert.Equal(14L, first.VotesAmount);
        Assert.Equal(9_900L, first.AmountMinorUnits);

        var store = new EfPaymentStore(_factory);
        var bound = await store.BindVkVotesPlatformOrderAsync(first.OrderId, "vk_votes:live:2044594", "vk-item-1", false);
        Assert.NotNull(bound);
        Assert.Equal("494075", bound.ExternalUserId);
        Assert.Equal(playerId, bound.PlayerId);

        var callback = new VerifiedPaymentCallback(
            first.OrderId,
            "vk_votes:live:2044594",
            first.AmountMinorUnits,
            first.Currency,
            playerId,
            VotesAmount: 14,
            IsTestMode: false,
            ExternalUserId: "494075",
            ProviderItemId: "vk-item-1");

        var chargeResults = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => Task.Run(() => _payments.ProcessVerifiedCallbackAsync("vk_votes", callback))));

        Assert.All(chargeResults, x => Assert.True(x.Success));
        Assert.Single(chargeResults, x => !x.AlreadyProcessed);
        Assert.Equal(100L, (await _economy.GetWalletAsync(playerId)).Galleons);

        var refundResults = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => Task.Run(() => _payments.ProcessRefundAsync("vk_votes", callback))));

        Assert.All(refundResults, x => Assert.True(x.Success));
        Assert.Single(refundResults, x => !x.AlreadyProcessed);
        Assert.Equal(0L, (await _economy.GetWalletAsync(playerId)).Galleons);

        await using var verifyDb = new HogsmeadeDbContext(_options);
        Assert.Equal(1, await verifyDb.LedgerEntries.CountAsync(x => x.PlayerId == playerId && x.Reason == "payment"));
        Assert.Equal(1, await verifyDb.LedgerEntries.CountAsync(x => x.PlayerId == playerId && x.Reason == "payment_refund"));
        Assert.Equal(PaymentOrderStatus.Refunded, (await verifyDb.PaymentOrders.SingleAsync(x => x.Id == first.OrderId)).Status);
    }

    private sealed class FixedHttpContextAccessor(HttpContext context) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get => context; set { } }
    }

    private sealed class TestDbContextFactory(DbContextOptions<HogsmeadeDbContext> options) : IDbContextFactory<HogsmeadeDbContext>
    {
        public HogsmeadeDbContext CreateDbContext() => new(options);
        public Task<HogsmeadeDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new HogsmeadeDbContext(options));
    }
}
