using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Payments;
using Hogsmeade.Server.Modules.Payments.Providers;
using Hogsmeade.Server.Persistence.Entities;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.Payments;

public sealed class PaymentServiceTests
{
    private static (PaymentService Payments, EconomyService Economy) CreateServices(
        bool isDevelopment = true,
        bool mockEnabled = true,
        Action<IServiceCollection>? configure = null)
    {
        var db = new InMemoryEconomyDatabase();
        var economy = new EconomyService(new InMemoryEconomyStore(db), new ServerShopCatalog());
        var services = new ServiceCollection();
        services.AddSingleton<IVkVotesCallbackVerifier>(new StubVkVerifier());
        configure?.Invoke(services);
        var providerServices = services.BuildServiceProvider();

        var env = new StubHostEnvironment(isDevelopment ? "Development" : "Production");
        var mockProvider = new MockPaymentProvider(env, Options.Create(new PaymentsOptions { MockEnabled = mockEnabled }));
        var vkProvider = new VkVotesPaymentProvider(
            Options.Create(new VkVotesOptions()),
            providerServices);
        var resolver = new PaymentProviderResolver([mockProvider, vkProvider]);
        var payments = new PaymentService(new InMemoryPaymentStore(db), new ServerPaymentCatalog(), resolver);
        return (payments, economy);
    }

    [Fact]
    public async Task CreateOrder_UsesServerCatalog_AndRepeatReturnsSameOrder()
    {
        var (payments, _) = CreateServices();
        var playerId = Guid.NewGuid();
        var request = new CreatePaymentOrderRequestDto("galleons_100", "order-1");

        var first = await payments.CreateOrderAsync(playerId, request);
        var replay = await payments.CreateOrderAsync(playerId, request);

        Assert.True(first.Success);
        Assert.NotNull(first.Order);
        Assert.Equal(100L, first.Order.GalleonsAmount);
        Assert.Equal(9_900L, first.Order.AmountMinorUnits);
        Assert.Equal("RUB", first.Order.Currency);
        Assert.Equal(PaymentOrderStatus.Pending, first.Order.Status);
        Assert.False(string.IsNullOrWhiteSpace(first.Order.ProviderPaymentId));

        Assert.True(replay.Success);
        Assert.True(replay.Order!.IsReplay);
        Assert.Equal(first.Order.OrderId, replay.Order.OrderId);
        Assert.Equal(first.Order.ProviderPaymentId, replay.Order.ProviderPaymentId);
    }

    [Fact]
    public async Task CreateOrder_SameKeyWithDifferentPackage_ReturnsConflict()
    {
        var (payments, _) = CreateServices();
        var playerId = Guid.NewGuid();
        await payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_100", "order-1"));

        var conflict = await payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_300", "order-1"));

        Assert.False(conflict.Success);
        Assert.Equal(PaymentErrorCode.IdempotencyConflict, conflict.ErrorCode);
    }

    [Fact]
    public async Task CreateOrder_RejectsUnknownPackageAndInvalidKey()
    {
        var (payments, _) = CreateServices();
        var playerId = Guid.NewGuid();

        var unknown = await payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_999999", "order-1"));
        var badKey = await payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_100", ""));

        Assert.False(unknown.Success);
        Assert.Equal(PaymentErrorCode.InvalidPayload, unknown.ErrorCode);
        Assert.False(badKey.Success);
        Assert.Equal(PaymentErrorCode.InvalidPayload, badKey.ErrorCode);
    }

    [Fact]
    public async Task MockCallback_CreditsGalleons_AndRepeatCallbackDoesNotDoubleCredit()
    {
        var (payments, economy) = CreateServices();
        var playerId = Guid.NewGuid();
        var order = (await payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_300", "order-1"))).Order!;
        var callback = new VerifiedPaymentCallback(order.OrderId, order.ProviderPaymentId!, order.AmountMinorUnits, order.Currency, playerId);

        var first = await payments.ProcessVerifiedCallbackAsync("mock", callback);
        var repeat = await payments.ProcessVerifiedCallbackAsync("mock", callback);

        Assert.True(first.Success);
        Assert.False(first.AlreadyProcessed);
        Assert.Equal(300L, first.Wallet!.Galleons);

        Assert.True(repeat.Success);
        Assert.True(repeat.AlreadyProcessed);
        Assert.Equal(first.Wallet, repeat.Wallet);

        Assert.Equal(300L, (await economy.GetWalletAsync(playerId)).Galleons);
        var ledger = await economy.GetLedgerAsync(playerId);
        var entry = Assert.Single(ledger);
        Assert.Equal(300L, entry.GalleonsDelta);
        Assert.Equal(order.OrderId.ToString("D"), entry.ReferenceId);
        Assert.Equal(PaymentOrderStatus.Completed, (await payments.GetOrderAsync(playerId, order.OrderId))!.Status);
    }

    [Fact]
    public async Task MockCallback_ConcurrentCallbacks_CreditExactlyOnce()
    {
        var (payments, economy) = CreateServices();
        var playerId = Guid.NewGuid();
        var order = (await payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_700", "order-1"))).Order!;
        var callback = new VerifiedPaymentCallback(order.OrderId, order.ProviderPaymentId!, order.AmountMinorUnits, order.Currency, playerId);

        var results = await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => payments.ProcessVerifiedCallbackAsync("mock", callback))));

        Assert.All(results, x => Assert.True(x.Success));
        Assert.Single(results, x => !x.AlreadyProcessed);
        Assert.Equal(15, results.Count(x => x.AlreadyProcessed));
        Assert.Equal(700L, (await economy.GetWalletAsync(playerId)).Galleons);
        Assert.Single(await economy.GetLedgerAsync(playerId));
    }

    [Fact]
    public async Task Callback_RejectsInvalidAmountCurrencyUserAndProvider()
    {
        var (payments, economy) = CreateServices();
        var playerId = Guid.NewGuid();
        var order = (await payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_100", "order-1"))).Order!;

        var badAmount = await payments.ProcessVerifiedCallbackAsync(
            "mock", new VerifiedPaymentCallback(order.OrderId, order.ProviderPaymentId!, order.AmountMinorUnits + 1, order.Currency, playerId));
        var badCurrency = await payments.ProcessVerifiedCallbackAsync(
            "mock", new VerifiedPaymentCallback(order.OrderId, order.ProviderPaymentId!, order.AmountMinorUnits, "USD", playerId));
        var badUser = await payments.ProcessVerifiedCallbackAsync(
            "mock", new VerifiedPaymentCallback(order.OrderId, order.ProviderPaymentId!, order.AmountMinorUnits, order.Currency, Guid.NewGuid()));
        var badProvider = await payments.ProcessVerifiedCallbackAsync(
            "vk_votes", new VerifiedPaymentCallback(order.OrderId, order.ProviderPaymentId!, order.AmountMinorUnits, order.Currency, playerId));

        Assert.Equal(PaymentErrorCode.InvalidAmount, badAmount.ErrorCode);
        Assert.Equal(PaymentErrorCode.InvalidAmount, badCurrency.ErrorCode);
        Assert.Equal(PaymentErrorCode.InvalidUser, badUser.ErrorCode);
        Assert.Equal(PaymentErrorCode.ProviderMismatch, badProvider.ErrorCode);
        Assert.Equal(0L, (await economy.GetWalletAsync(playerId)).Galleons);
        Assert.Equal(PaymentOrderStatus.Pending, (await payments.GetOrderAsync(playerId, order.OrderId))!.Status);
    }

    [Fact]
    public async Task Callback_RejectsProviderPaymentIdReuseAcrossDifferentOrders()
    {
        var (payments, economy) = CreateServices();
        var playerA = Guid.NewGuid();
        var playerB = Guid.NewGuid();
        var orderA = (await payments.CreateOrderAsync(playerA, new CreatePaymentOrderRequestDto("galleons_100", "order-a"))).Order!;
        var orderB = (await payments.CreateOrderAsync(playerB, new CreatePaymentOrderRequestDto("galleons_100", "order-b"))).Order!;

        var first = await payments.ProcessVerifiedCallbackAsync(
            "mock", new VerifiedPaymentCallback(orderA.OrderId, orderA.ProviderPaymentId!, orderA.AmountMinorUnits, orderA.Currency, playerA));
        var stolen = await payments.ProcessVerifiedCallbackAsync(
            "mock", new VerifiedPaymentCallback(orderB.OrderId, orderA.ProviderPaymentId!, orderB.AmountMinorUnits, orderB.Currency, playerB));

        Assert.True(first.Success);
        Assert.False(stolen.Success);
        Assert.Equal(PaymentErrorCode.InvalidProviderPaymentId, stolen.ErrorCode);
        Assert.Equal(100L, (await economy.GetWalletAsync(playerA)).Galleons);
        Assert.Equal(0L, (await economy.GetWalletAsync(playerB)).Galleons);
        Assert.Equal(PaymentOrderStatus.Pending, (await payments.GetOrderAsync(playerB, orderB.OrderId))!.Status);
    }

    [Fact]
    public async Task Callback_RejectsDifferentProviderPaymentIdForCompletedOrder()
    {
        var (payments, economy) = CreateServices();
        var playerId = Guid.NewGuid();
        var order = (await payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_100", "order-1"))).Order!;
        await payments.ProcessVerifiedCallbackAsync(
            "mock", new VerifiedPaymentCallback(order.OrderId, order.ProviderPaymentId!, order.AmountMinorUnits, order.Currency, playerId));

        var second = await payments.ProcessVerifiedCallbackAsync(
            "mock", new VerifiedPaymentCallback(order.OrderId, "pay-other", order.AmountMinorUnits, order.Currency, playerId));

        Assert.False(second.Success);
        Assert.Equal(PaymentErrorCode.InvalidProviderPaymentId, second.ErrorCode);
        Assert.Equal(100L, (await economy.GetWalletAsync(playerId)).Galleons);
    }

    [Fact]
    public async Task MockProvider_IsDisabledOutsideDevelopmentOrWithoutFlag()
    {
        var (prodPayments, _) = CreateServices(isDevelopment: false, mockEnabled: true);
        var (flagOffPayments, _) = CreateServices(isDevelopment: true, mockEnabled: false);

        var prodResult = await prodPayments.CreateOrderAsync(Guid.NewGuid(), new CreatePaymentOrderRequestDto("galleons_100", "k1"));
        var flagOffResult = await flagOffPayments.CreateOrderAsync(Guid.NewGuid(), new CreatePaymentOrderRequestDto("galleons_100", "k1"));

        Assert.False(prodResult.Success);
        Assert.Equal(PaymentErrorCode.ProviderNotConfigured, prodResult.ErrorCode);
        Assert.False(flagOffResult.Success);
        Assert.Equal(PaymentErrorCode.ProviderNotConfigured, flagOffResult.ErrorCode);
    }

    [Fact]
    public async Task VkVotesProvider_ReturnsNotConfigured_WithoutOfficialOptionsAndVerifier()
    {
        var (payments, economy) = CreateServices();

        var create = await payments.CreateOrderAsync(Guid.NewGuid(), new CreatePaymentOrderRequestDto("galleons_100", "vk-1", "vk_votes"));
        var callback = await payments.ProcessVerifiedCallbackAsync(
            "vk_votes", new VerifiedPaymentCallback(Guid.NewGuid(), "vk-pay-1", 9_900, "RUB"));

        Assert.False(create.Success);
        Assert.Equal(PaymentErrorCode.ProviderNotConfigured, create.ErrorCode);
        Assert.False(callback.Success);
        Assert.Equal(0L, (await economy.GetWalletAsync(Guid.NewGuid())).Galleons);
    }

    [Fact]
    public async Task VkVotesProvider_WithoutVerifier_IsNotEnabledEvenWithOptions()
    {
        var provider = new VkVotesPaymentProvider(
            Options.Create(new VkVotesOptions { Enabled = true, AppId = "123", Secret = "secret" }),
            new ServiceCollection().BuildServiceProvider());

        var result = await provider.VerifyCallbackAsync(new DefaultHttpContext(), CancellationToken.None);

        Assert.False(provider.IsEnabled);
        Assert.Equal(PaymentProviderStatus.NotConfigured, result.Status);
    }

    [Fact]
    public async Task VkVotesProvider_DelegatesVerificationToRegisteredVerifier()
    {
        var verifier = new StubVkVerifier();
        var services = new ServiceCollection();
        services.AddSingleton<IVkVotesCallbackVerifier>(verifier);
        var provider = new VkVotesPaymentProvider(
            Options.Create(new VkVotesOptions { Enabled = true, AppId = "123", Secret = "secret" }),
            services.BuildServiceProvider());

        var orderId = Guid.NewGuid();
        verifier.NextResult = new VkVotesVerificationResult(true, new VerifiedPaymentCallback(orderId, "vk-pay-9", 9_900, "RUB"));
        var result = await provider.VerifyCallbackAsync(new DefaultHttpContext(), CancellationToken.None);

        Assert.True(provider.IsEnabled);
        Assert.Equal(PaymentProviderStatus.Available, result.Status);
        Assert.Equal("vk-pay-9", result.Callback!.ProviderPaymentId);
    }

    private sealed class StubVkVerifier : IVkVotesCallbackVerifier
    {
        public VkVotesVerificationResult NextResult { get; set; } = new(false, ErrorMessage: "Not configured");

        public Task<VkVotesVerificationResult> VerifyAsync(HttpContext context, CancellationToken cancellationToken) =>
            Task.FromResult(NextResult);
    }

    private sealed class StubHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
