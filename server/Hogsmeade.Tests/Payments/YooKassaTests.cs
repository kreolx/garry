using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Hogsmeade.Server.Modules.Auth;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Payments;
using Hogsmeade.Server.Modules.Payments.Providers;
using Hogsmeade.Server.Persistence.Entities;
using Hogsmeade.Server.Persistence.Stores;
using Hogsmeade.Tests.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.Payments;

public sealed class YooKassaTests
{
    private const string TestShopId = "shop-1";
    private const string TestSecretKey = "secret-key";
    private const string TestReturnUrl = "https://game.example.com/payments/return";
    private const string TestCheckoutUrl = "https://yookassa.example/checkout/pay-1";
    private const string TestAppId = "6736218";
    private const string TestLaunchSecret = "wvl68m4dR1UpLrVRli";

    [Fact]
    public async Task Capabilities_ReturnYooKassaFlags_BasedOnConfiguration()
    {
        using (var disabledServer = CreateServer(yooKassaEnabled: false))
        using (var client = await SignInDevAsync(disabledServer))
        {
            var capabilities = await client.GetFromJsonAsync<CapabilitiesDto>("/api/payments/capabilities");
            Assert.NotNull(capabilities);
            Assert.False(capabilities.VkVotesEnabled);
            Assert.True(capabilities.VkVotesRequiresMiniApp);
            Assert.False(capabilities.YooKassaEnabled);
            Assert.True(capabilities.YooKassaRequiresStandalone);
        }

        using (var incompleteServer = CreateServer(yooKassaEnabled: true, returnUrl: null))
        using (var client = await SignInDevAsync(incompleteServer))
        {
            var capabilities = await client.GetFromJsonAsync<CapabilitiesDto>("/api/payments/capabilities");
            Assert.NotNull(capabilities);
            Assert.False(capabilities.YooKassaEnabled);
            Assert.True(capabilities.YooKassaRequiresStandalone);
        }

        using (var enabledServer = CreateServerWithFake(new FakeYooKassaApiClient()))
        using (var client = await SignInDevAsync(enabledServer))
        {
            var capabilities = await client.GetFromJsonAsync<CapabilitiesDto>("/api/payments/capabilities");
            Assert.NotNull(capabilities);
            Assert.False(capabilities.VkVotesEnabled);
            Assert.True(capabilities.VkVotesRequiresMiniApp);
            Assert.True(capabilities.YooKassaEnabled);
            Assert.True(capabilities.YooKassaRequiresStandalone);
        }
    }

    [Fact]
    public async Task CreateOrder_WhenDisabledOrUnconfigured_Returns503()
    {
        using var disabledServer = CreateServer(yooKassaEnabled: false);
        using var disabledClient = await SignInDevAsync(disabledServer);
        await AssertOrderNotConfiguredAsync(disabledClient, "yk-off");

        using var missingShopServer = CreateServer(shopId: " ");
        using var missingShopClient = await SignInDevAsync(missingShopServer);
        await AssertOrderNotConfiguredAsync(missingShopClient, "yk-no-shop");

        using var missingSecretServer = CreateServer(secretKey: null);
        using var missingSecretClient = await SignInDevAsync(missingSecretServer);
        await AssertOrderNotConfiguredAsync(missingSecretClient, "yk-no-secret");

        using var invalidReturnUrlServer = CreateServer(returnUrl: "not-a-url");
        using var invalidReturnUrlClient = await SignInDevAsync(invalidReturnUrlServer);
        await AssertOrderNotConfiguredAsync(invalidReturnUrlClient, "yk-bad-return");
    }

    [Fact]
    public async Task CreateOrder_StandaloneSession_Returns201_ReplayReturns200_AndGetOrderReturnsConfirmationUrl()
    {
        var fake = new FakeYooKassaApiClient
        {
            CreateHandler = (_, _) => new ProviderCreateOrderResult(
                PaymentProviderStatus.Available,
                "pay-1",
                TestCheckoutUrl),
        };
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);

        var create = await client.PostAsJsonAsync(
            "/api/payments/orders",
            new { packageId = "galleons_100", idempotencyKey = "yk-standalone-1", provider = "yookassa" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<PaymentOrderResultDto>();
        Assert.True(created!.Success, created.Message);
        var order = created.Order!;
        Assert.Equal("yookassa", order.Provider);
        Assert.Equal(PaymentOrderStatus.Pending, order.Status);
        Assert.Equal("pay-1", order.ProviderPaymentId);
        Assert.Equal(TestCheckoutUrl, order.ConfirmationUrl);
        Assert.False(order.IsReplay);
        Assert.Equal(9_900L, order.AmountMinorUnits);
        Assert.Equal("RUB", order.Currency);
        Assert.Equal(100L, order.GalleonsAmount);

        var replay = await client.PostAsJsonAsync(
            "/api/payments/orders",
            new { packageId = "galleons_100", idempotencyKey = "yk-standalone-1", provider = "yookassa" });
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var replayed = await replay.Content.ReadFromJsonAsync<PaymentOrderResultDto>();
        Assert.True(replayed!.Success, replayed.Message);
        Assert.True(replayed.Order!.IsReplay);
        Assert.Equal(order.OrderId, replayed.Order.OrderId);
        Assert.Equal("pay-1", replayed.Order.ProviderPaymentId);
        Assert.Equal(TestCheckoutUrl, replayed.Order.ConfirmationUrl);
        Assert.Equal(1, fake.CreateCallCount);

        var fetched = await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}");
        Assert.NotNull(fetched);
        Assert.Equal("yookassa", fetched.Provider);
        Assert.Equal(PaymentOrderStatus.Pending, fetched.Status);
        Assert.Equal("pay-1", fetched.ProviderPaymentId);
        Assert.Equal(TestCheckoutUrl, fetched.ConfirmationUrl);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
    }

    [Fact]
    public async Task CreateOrder_VkMiniAppSession_Returns403ProviderRestricted_WithoutCreatingOrderOrCredit()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInMiniAppAsync(server);

        var session = await client.GetFromJsonAsync<SessionInfoDto>("/api/auth/session");
        Assert.Equal("vk_mini_app", session!.Provider);

        var response = await client.PostAsJsonAsync(
            "/api/payments/orders",
            new { packageId = "galleons_100", idempotencyKey = "yk-vk-restricted", provider = "yookassa" });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<PaymentOrderResultDto>();
        Assert.False(body!.Success);
        Assert.Equal(PaymentErrorCode.ProviderRestricted, body.ErrorCode);
        Assert.Equal(12, (int)body.ErrorCode);
        Assert.Null(body.Order);
        Assert.Contains("VK", body.Message);

        Assert.Equal(0, fake.CreateCallCount);
        Assert.Empty(server.Services.GetRequiredService<InMemoryEconomyDatabase>().PaymentOrders);
        Assert.Empty(server.Services.GetRequiredService<InMemoryEconomyDatabase>().LedgerEntries);
        Assert.Equal(25L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var ledger = await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger");
        var welcomeBonus = Assert.Single(ledger!);
        Assert.Equal("welcome_bonus", welcomeBonus.Reason);
        Assert.Equal(25L, welcomeBonus.GalleonsDelta);
        Assert.DoesNotContain(ledger!, x => x.Reason == "payment");
    }

    [Fact]
    public async Task CreateOrder_StandaloneSession_WhenProviderReturnsInvalidRequest_Returns502ProviderUnavailable_WithoutProviderOrderOrCredit()
    {
        const string providerMessage = "ЮKassa отклонила платёж: Invalid parameter value (параметр: confirmation.return_url)";
        var fake = new FakeYooKassaApiClient
        {
            CreateHandler = (_, _) => new ProviderCreateOrderResult(
                PaymentProviderStatus.InvalidRequest,
                Message: providerMessage),
        };
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);

        var session = await client.GetFromJsonAsync<SessionInfoDto>("/api/auth/session");
        Assert.Equal("dev", session!.Provider);

        var response = await client.PostAsJsonAsync(
            "/api/payments/orders",
            new { packageId = "galleons_100", idempotencyKey = "yk-provider-invalid", provider = "yookassa" });
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<PaymentOrderResultDto>();
        Assert.NotNull(body);
        Assert.False(body.Success);
        Assert.Equal(PaymentErrorCode.ProviderUnavailable, body.ErrorCode);
        Assert.Equal(13, (int)body.ErrorCode);
        Assert.Equal(providerMessage, body.Message);
        Assert.Equal(1, fake.CreateCallCount);

        if (body.Order is not null)
        {
            Assert.Equal(PaymentOrderStatus.Pending, body.Order.Status);
            Assert.Null(body.Order.ProviderPaymentId);
            Assert.Null(body.Order.ConfirmationUrl);
        }

        var db = server.Services.GetRequiredService<InMemoryEconomyDatabase>();
        Assert.DoesNotContain(db.PaymentOrders.Values, x => x.ProviderPaymentId is not null || x.Status != PaymentOrderStatus.Pending);
        Assert.Empty(db.LedgerEntries);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        Assert.Empty((await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger"))!);
    }

    [Fact]
    public async Task Callback_WhenNotConfigured_Returns503()
    {
        var notification = new
        {
            type = "notification",
            @event = "payment.succeeded",
            @object = new { id = "pay-1" },
        };

        using var disabledServer = CreateServer(yooKassaEnabled: false);
        await AssertErrorAsync(
            await PostNotificationAsync(disabledServer, notification),
            HttpStatusCode.ServiceUnavailable,
            "yookassa_not_configured");

        using var unconfiguredServer = CreateServer(returnUrl: null);
        await AssertErrorAsync(
            await PostNotificationAsync(unconfiguredServer, notification),
            HttpStatusCode.ServiceUnavailable,
            "yookassa_not_configured");
    }

    [Fact]
    public async Task Callback_MalformedJsonOrMissingOrderId_Returns400()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-invalid-payload");
        var paymentId = order.ProviderPaymentId!;

        await AssertErrorAsync(
            await PostRawNotificationAsync(server, "{not-valid-json"),
            HttpStatusCode.BadRequest,
            "invalid_notification");
        await AssertErrorAsync(
            await PostRawNotificationAsync(server, ""),
            HttpStatusCode.BadRequest,
            "invalid_notification");
        await AssertErrorAsync(
            await PostRawNotificationAsync(server, "[]"),
            HttpStatusCode.BadRequest,
            "invalid_notification");
        await AssertErrorAsync(
            await PostNotificationAsync(server, new
            {
                type = "other",
                @event = "payment.succeeded",
                @object = new { id = paymentId, metadata = new { order_id = order.OrderId.ToString("D") } },
            }),
            HttpStatusCode.BadRequest,
            "invalid_notification");
        await AssertErrorAsync(
            await PostNotificationAsync(server, new
            {
                type = "notification",
                @event = "payment.succeeded",
                @object = new { id = paymentId },
            }),
            HttpStatusCode.BadRequest,
            "invalid_notification");
        await AssertErrorAsync(
            await PostNotificationAsync(server, new
            {
                type = "notification",
                @event = "payment.succeeded",
                @object = new { id = paymentId, metadata = new { order_id = "not-a-guid" } },
            }),
            HttpStatusCode.BadRequest,
            "invalid_notification");
        await AssertErrorAsync(
            await PostNotificationAsync(server, new
            {
                type = "notification",
                @event = "payment.succeeded",
                @object = new { id = paymentId, metadata = new { order_id = Guid.Empty.ToString("D") } },
            }),
            HttpStatusCode.BadRequest,
            "invalid_notification");

        fake.SetPayment(paymentId, SucceededPayment(order) with { OrderId = null });
        await AssertErrorAsync(
            await PostPaymentEventAsync(server, "payment.succeeded", paymentId, order.OrderId),
            HttpStatusCode.BadRequest,
            "payment_verification_failed");

        fake.SetPayment(paymentId, null);
        await AssertErrorAsync(
            await PostPaymentEventAsync(server, "payment.succeeded", paymentId, order.OrderId),
            HttpStatusCode.BadRequest,
            "payment_verification_failed");

        Assert.Equal(PaymentOrderStatus.Pending, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}"))!.Status);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
    }

    [Fact]
    public async Task Callback_PaymentSucceeded_VerifiesWithApiAndCreditsExactlyOnce()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-succeeded-1");
        var paymentId = order.ProviderPaymentId!;

        var response = await PostPaymentEventAsync(server, "payment.succeeded", paymentId, order.OrderId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(string.IsNullOrEmpty(await response.Content.ReadAsStringAsync()));
        Assert.Equal([paymentId], fake.RequestedPaymentIds);

        var completed = await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}");
        Assert.Equal(PaymentOrderStatus.Completed, completed!.Status);
        Assert.NotNull(completed.CompletedAtUtc);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var ledger = await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger");
        var entry = Assert.Single(ledger!);
        Assert.Equal("payment", entry.Reason);
        Assert.Equal(100L, entry.GalleonsDelta);
        Assert.Equal(order.OrderId.ToString("D"), entry.ReferenceId);

        var replay = await PostPaymentEventAsync(server, "payment.succeeded", paymentId, order.OrderId);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var ledgerAfterReplay = await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger");
        Assert.Single(ledgerAfterReplay!, x => x.Reason == "payment");
    }

    [Fact]
    public async Task Callback_PaymentSucceeded_NotificationOrderIdMismatch_Returns400()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-order-mismatch");

        var response = await PostPaymentEventAsync(
            server,
            "payment.succeeded",
            order.ProviderPaymentId!,
            Guid.NewGuid());
        await AssertErrorAsync(response, HttpStatusCode.BadRequest, "payment_verification_failed");

        fake.SetPayment(order.ProviderPaymentId!, null);
        Assert.Equal(PaymentOrderStatus.Pending, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}"))!.Status);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        Assert.Empty((await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger"))!);
    }

    [Fact]
    public async Task Callback_PaymentSucceeded_FailedApiVerification_Returns400()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);

        var tamperedPayments = new (string Suffix, Func<PaymentOrderDto, YooKassaPaymentInfo> Mutate)[]
        {
            ("different-id", order => SucceededPayment(order) with { Id = "pay-other" }),
            ("canceled", order => SucceededPayment(order) with { Status = "canceled", Paid = false }),
            ("unpaid", order => SucceededPayment(order) with { Paid = false }),
            ("pending", order => SucceededPayment(order) with { Status = "pending", Paid = false }),
        };

        foreach (var (suffix, mutate) in tamperedPayments)
        {
            var order = await CreateOrderAsync(client, fake, $"yk-verify-{suffix}");
            fake.SetPayment(order.ProviderPaymentId!, mutate(order));

            var response = await PostPaymentEventAsync(server, "payment.succeeded", order.ProviderPaymentId!, order.OrderId);
            await AssertErrorAsync(response, HttpStatusCode.BadRequest, "payment_verification_failed");

            Assert.Equal(PaymentOrderStatus.Pending, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}"))!.Status);
        }

        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        Assert.Empty((await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger"))!);
    }

    [Fact]
    public async Task Callback_PaymentSucceeded_AmountOrCurrencyMismatch_Returns400InvalidAmount()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);

        var amountOrder = await CreateOrderAsync(client, fake, "yk-amount-mismatch");
        fake.SetPayment(amountOrder.ProviderPaymentId!, SucceededPayment(amountOrder) with { AmountMinorUnits = 9_999 });
        await AssertErrorAsync(
            await PostPaymentEventAsync(server, "payment.succeeded", amountOrder.ProviderPaymentId!, amountOrder.OrderId),
            HttpStatusCode.BadRequest,
            "invalid_amount");

        var currencyOrder = await CreateOrderAsync(client, fake, "yk-currency-mismatch");
        fake.SetPayment(currencyOrder.ProviderPaymentId!, SucceededPayment(currencyOrder) with { Currency = "USD" });
        await AssertErrorAsync(
            await PostPaymentEventAsync(server, "payment.succeeded", currencyOrder.ProviderPaymentId!, currencyOrder.OrderId),
            HttpStatusCode.BadRequest,
            "invalid_amount");

        foreach (var orderId in new[] { amountOrder.OrderId, currencyOrder.OrderId })
        {
            Assert.Equal(PaymentOrderStatus.Pending, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{orderId:D}"))!.Status);
        }

        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        Assert.Empty((await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger"))!);
    }

    [Fact]
    public async Task Callback_PaymentSucceeded_UnknownOrder_Returns400()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-unknown-order");
        var unknownOrderId = Guid.NewGuid();
        fake.SetPayment(order.ProviderPaymentId!, SucceededPayment(order) with { OrderId = unknownOrderId });

        var response = await PostPaymentEventAsync(server, "payment.succeeded", order.ProviderPaymentId!, unknownOrderId);
        await AssertErrorAsync(response, HttpStatusCode.BadRequest, "order_not_found");
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
    }

    [Fact]
    public async Task GetOrder_PendingYooKassaPaymentSucceeded_ReconcilesAndCreditsExactlyOnce()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-get-reconcile-succeeded");
        var paymentId = order.ProviderPaymentId!;
        fake.SetPayment(paymentId, SucceededPayment(order));

        var response = await client.GetAsync($"/api/payments/orders/{order.OrderId:D}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var completed = await response.Content.ReadFromJsonAsync<PaymentOrderDto>();
        Assert.NotNull(completed);
        Assert.Equal(PaymentOrderStatus.Completed, completed.Status);
        Assert.NotNull(completed.CompletedAtUtc);
        Assert.Equal([paymentId], fake.RequestedPaymentIds);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var ledger = await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger");
        var entry = Assert.Single(ledger!);
        Assert.Equal("payment", entry.Reason);
        Assert.Equal(100L, entry.GalleonsDelta);
        Assert.Equal(order.OrderId.ToString("D"), entry.ReferenceId);

        var refetched = await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}");
        Assert.Equal(PaymentOrderStatus.Completed, refetched!.Status);
        Assert.NotNull(refetched.CompletedAtUtc);
        Assert.Equal([paymentId], fake.RequestedPaymentIds);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var ledgerAfterRefetch = await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger");
        Assert.Single(ledgerAfterRefetch!, x => x.Reason == "payment");
    }

    [Fact]
    public async Task GetOrder_PendingYooKassaPaymentStillPending_StaysPendingWithoutCredit()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-get-reconcile-pending");
        var paymentId = order.ProviderPaymentId!;
        fake.SetPayment(paymentId, SucceededPayment(order) with { Status = "pending", Paid = false });

        var response = await client.GetAsync($"/api/payments/orders/{order.OrderId:D}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var fetched = await response.Content.ReadFromJsonAsync<PaymentOrderDto>();
        Assert.NotNull(fetched);
        Assert.Equal(PaymentOrderStatus.Pending, fetched.Status);
        Assert.Null(fetched.CompletedAtUtc);
        Assert.Equal([paymentId], fake.RequestedPaymentIds);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        Assert.Empty((await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger"))!);
    }

    [Fact]
    public async Task GetOrder_PendingYooKassaReconcileApiFailure_ReturnsPendingGracefully()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-get-reconcile-api-failure");
        var paymentId = order.ProviderPaymentId!;
        fake.SetPaymentException(paymentId, new HttpRequestException("boom"));

        var response = await client.GetAsync($"/api/payments/orders/{order.OrderId:D}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var fetched = await response.Content.ReadFromJsonAsync<PaymentOrderDto>();
        Assert.NotNull(fetched);
        Assert.Equal(PaymentOrderStatus.Pending, fetched.Status);
        Assert.Equal([paymentId], fake.RequestedPaymentIds);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        Assert.Empty((await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger"))!);
    }

    [Fact]
    public async Task GetOrder_PendingYooKassaReconcileMismatch_DoesNotCredit()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);

        var tamperedPayments = new (string Suffix, Func<PaymentOrderDto, YooKassaPaymentInfo> Mutate)[]
        {
            ("different-id", order => SucceededPayment(order) with { Id = "pay-other" }),
            ("different-order", order => SucceededPayment(order) with { OrderId = Guid.NewGuid() }),
            ("missing-order", order => SucceededPayment(order) with { OrderId = null }),
            ("amount-mismatch", order => SucceededPayment(order) with { AmountMinorUnits = 9_999 }),
            ("currency-mismatch", order => SucceededPayment(order) with { Currency = "USD" }),
            ("canceled", order => SucceededPayment(order) with { Status = "canceled", Paid = false }),
            ("unpaid", order => SucceededPayment(order) with { Status = "succeeded", Paid = false }),
        };

        foreach (var (suffix, mutate) in tamperedPayments)
        {
            var order = await CreateOrderAsync(client, fake, $"yk-get-mismatch-{suffix}");
            fake.SetPayment(order.ProviderPaymentId!, mutate(order));

            var fetched = await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}");
            Assert.Equal(PaymentOrderStatus.Pending, fetched!.Status);
        }

        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        Assert.Empty((await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger"))!);
    }

    [Fact]
    public async Task ReconcilePendingOrders_CompletesStalePendingYooKassaOrders_AndSkipsFreshOnes()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var staleOrder = await CreateOrderAsync(client, fake, "yk-bg-stale");
        var freshOrder = await CreateOrderAsync(client, fake, "yk-bg-fresh");
        fake.SetPayment(staleOrder.ProviderPaymentId!, SucceededPayment(staleOrder));
        fake.SetPayment(freshOrder.ProviderPaymentId!, SucceededPayment(freshOrder));

        var db = server.Services.GetRequiredService<InMemoryEconomyDatabase>();
        db.PaymentOrders[staleOrder.OrderId].CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5);

        var service = server.Services.GetRequiredService<IPaymentService>();
        var completed = await service.ReconcilePendingOrdersAsync();

        Assert.Equal(1, completed);
        Assert.Equal(PaymentOrderStatus.Pending, db.PaymentOrders[freshOrder.OrderId].Status);
        Assert.DoesNotContain(freshOrder.ProviderPaymentId!, fake.RequestedPaymentIds);

        var staleFetched = await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{staleOrder.OrderId:D}");
        Assert.Equal(PaymentOrderStatus.Completed, staleFetched!.Status);
        Assert.NotNull(staleFetched.CompletedAtUtc);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var ledger = await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger");
        var entry = Assert.Single(ledger!);
        Assert.Equal("payment", entry.Reason);
        Assert.Equal(100L, entry.GalleonsDelta);
        Assert.Equal(staleOrder.OrderId.ToString("D"), entry.ReferenceId);

        var secondPass = await service.ReconcilePendingOrdersAsync();
        Assert.Equal(0, secondPass);
        Assert.Equal(PaymentOrderStatus.Pending, db.PaymentOrders[freshOrder.OrderId].Status);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        Assert.Single((await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger"))!, x => x.Reason == "payment");
    }

    [Fact]
    public async Task ReconcilePendingOrders_WhenProviderDisabled_ReturnsZero()
    {
        using var server = CreateServer(yooKassaEnabled: false);
        var service = server.Services.GetRequiredService<IPaymentService>();

        Assert.Equal(0, await service.ReconcilePendingOrdersAsync());
    }

    [Fact]
    public async Task ReconcilePendingOrders_WhenApiFails_ContinuesWithOtherOrders()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var failingOrder = await CreateOrderAsync(client, fake, "yk-bg-api-fail");
        var healthyOrder = await CreateOrderAsync(client, fake, "yk-bg-api-healthy");
        var db = server.Services.GetRequiredService<InMemoryEconomyDatabase>();
        db.PaymentOrders[failingOrder.OrderId].CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-6);
        db.PaymentOrders[healthyOrder.OrderId].CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5);

        fake.SetPaymentException(failingOrder.ProviderPaymentId!, new HttpRequestException("boom"));
        fake.SetPayment(healthyOrder.ProviderPaymentId!, SucceededPayment(healthyOrder));

        var service = server.Services.GetRequiredService<IPaymentService>();
        var completed = await service.ReconcilePendingOrdersAsync();

        Assert.Equal(1, completed);
        Assert.Equal(PaymentOrderStatus.Pending, db.PaymentOrders[failingOrder.OrderId].Status);
        var healthyFetched = await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{healthyOrder.OrderId:D}");
        Assert.Equal(PaymentOrderStatus.Completed, healthyFetched!.Status);
        Assert.NotNull(healthyFetched.CompletedAtUtc);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var ledger = await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger");
        var entry = Assert.Single(ledger!);
        Assert.Equal("payment", entry.Reason);
        Assert.Equal(healthyOrder.OrderId.ToString("D"), entry.ReferenceId);

        fake.SetPayment(failingOrder.ProviderPaymentId!, SucceededPayment(failingOrder));
        var recovered = await service.ReconcilePendingOrdersAsync();

        Assert.Equal(1, recovered);
        Assert.Equal(PaymentOrderStatus.Completed, db.PaymentOrders[failingOrder.OrderId].Status);
        Assert.Equal(200L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var ledgerAfterRecovery = await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger");
        Assert.Equal(2, ledgerAfterRecovery!.Count(x => x.Reason == "payment"));
        Assert.Single(ledgerAfterRecovery!, x => x.ReferenceId == failingOrder.OrderId.ToString("D"));
        Assert.Single(ledgerAfterRecovery!, x => x.ReferenceId == healthyOrder.OrderId.ToString("D"));
    }

    [Fact]
    public async Task Callback_PaymentCanceled_CancelsPendingOrder_Idempotently()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-cancel-1");
        var paymentId = order.ProviderPaymentId!;
        fake.SetPayment(paymentId, SucceededPayment(order) with { Status = "canceled", Paid = false });

        var response = await PostPaymentEventAsync(server, "payment.canceled", paymentId, order.OrderId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([paymentId], fake.RequestedPaymentIds);
        Assert.Equal(PaymentOrderStatus.Cancelled, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}"))!.Status);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        var replay = await PostPaymentEventAsync(server, "payment.canceled", paymentId, order.OrderId);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(PaymentOrderStatus.Cancelled, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}"))!.Status);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        Assert.Empty((await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger"))!);
    }

    [Fact]
    public async Task Callback_PaymentCanceled_WhenApiStatusNotCanceled_Returns400()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-cancel-bad-status");
        fake.SetPayment(order.ProviderPaymentId!, SucceededPayment(order) with { Status = "pending", Paid = false });

        var response = await PostPaymentEventAsync(server, "payment.canceled", order.ProviderPaymentId!, order.OrderId);
        await AssertErrorAsync(response, HttpStatusCode.BadRequest, "payment_verification_failed");
        Assert.Equal(PaymentOrderStatus.Pending, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}"))!.Status);
    }

    [Fact]
    public async Task Callback_RefundSucceeded_FullRefund_MarksRefundedAndDebitsWallet_Idempotently()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-refund-full");
        await PostPaymentEventAsync(server, "payment.succeeded", order.ProviderPaymentId!, order.OrderId);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        fake.SetRefund("ref-1", new YooKassaRefundInfo("ref-1", "succeeded", order.ProviderPaymentId!, order.AmountMinorUnits, order.Currency));
        var response = await PostRefundEventAsync(server, "ref-1", order.ProviderPaymentId!);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["ref-1"], fake.RequestedRefundIds);

        var refunded = await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}");
        Assert.Equal(PaymentOrderStatus.Refunded, refunded!.Status);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var ledger = await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger");
        Assert.Single(ledger!, x => x.Reason == "payment");
        var refundEntry = Assert.Single(ledger!, x => x.Reason == "payment_refund");
        Assert.Equal(-100L, refundEntry.GalleonsDelta);
        Assert.Equal(order.OrderId.ToString("D"), refundEntry.ReferenceId);

        var replay = await PostRefundEventAsync(server, "ref-1", order.ProviderPaymentId!);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var ledgerAfterReplay = await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger");
        Assert.Single(ledgerAfterReplay!, x => x.Reason == "payment_refund");
    }

    [Fact]
    public async Task Callback_RefundSucceeded_ClampsWalletAtZero_WhenGalleonsSpent()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);

        var partialSpendOrder = await CreateOrderAsync(client, fake, "yk-refund-spend-partial");
        await PostPaymentEventAsync(server, "payment.succeeded", partialSpendOrder.ProviderPaymentId!, partialSpendOrder.OrderId);
        var spend95 = await client.PostAsJsonAsync(
            "/api/economy/purchase",
            new { itemId = "butterbeer", quantity = 19, idempotencyKey = "spend-95" });
        Assert.Equal(HttpStatusCode.OK, spend95.StatusCode);
        Assert.Equal(5L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        fake.SetRefund("ref-clamp-5", new YooKassaRefundInfo("ref-clamp-5", "succeeded", partialSpendOrder.ProviderPaymentId!, partialSpendOrder.AmountMinorUnits, partialSpendOrder.Currency));
        var clampToZero = await PostRefundEventAsync(server, "ref-clamp-5", partialSpendOrder.ProviderPaymentId!);
        Assert.Equal(HttpStatusCode.OK, clampToZero.StatusCode);
        Assert.Equal(PaymentOrderStatus.Refunded, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{partialSpendOrder.OrderId:D}"))!.Status);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var ledger = await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger");
        var partialRefundEntry = Assert.Single(ledger!, x => x.Reason == "payment_refund");
        Assert.Equal(-5L, partialRefundEntry.GalleonsDelta);

        var zeroBalanceOrder = await CreateOrderAsync(client, fake, "yk-refund-spend-all");
        await PostPaymentEventAsync(server, "payment.succeeded", zeroBalanceOrder.ProviderPaymentId!, zeroBalanceOrder.OrderId);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var spend100 = await client.PostAsJsonAsync(
            "/api/economy/purchase",
            new { itemId = "butterbeer", quantity = 20, idempotencyKey = "spend-100" });
        Assert.Equal(HttpStatusCode.OK, spend100.StatusCode);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        fake.SetRefund("ref-clamp-0", new YooKassaRefundInfo("ref-clamp-0", "succeeded", zeroBalanceOrder.ProviderPaymentId!, zeroBalanceOrder.AmountMinorUnits, zeroBalanceOrder.Currency));
        var alreadyZero = await PostRefundEventAsync(server, "ref-clamp-0", zeroBalanceOrder.ProviderPaymentId!);
        Assert.Equal(HttpStatusCode.OK, alreadyZero.StatusCode);
        Assert.Equal(PaymentOrderStatus.Refunded, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{zeroBalanceOrder.OrderId:D}"))!.Status);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
    }

    [Fact]
    public async Task Callback_RefundSucceeded_PartialRefund_Returns200WithoutWalletOrLedgerChanges()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-refund-partial");
        await PostPaymentEventAsync(server, "payment.succeeded", order.ProviderPaymentId!, order.OrderId);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        fake.SetRefund("ref-partial", new YooKassaRefundInfo("ref-partial", "succeeded", order.ProviderPaymentId!, 5_000, order.Currency));
        var response = await PostRefundEventAsync(server, "ref-partial", order.ProviderPaymentId!);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(PaymentOrderStatus.Completed, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}"))!.Status);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var ledger = await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger");
        Assert.Single(ledger!, x => x.Reason == "payment");
        Assert.DoesNotContain(ledger!, x => x.Reason == "payment_refund");
    }

    [Fact]
    public async Task Callback_RefundSucceeded_FailedVerification_Returns400()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-refund-invalid");
        await PostPaymentEventAsync(server, "payment.succeeded", order.ProviderPaymentId!, order.OrderId);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        fake.SetRefund("ref-canceled", new YooKassaRefundInfo("ref-canceled", "canceled", order.ProviderPaymentId!, order.AmountMinorUnits, order.Currency));
        await AssertErrorAsync(
            await PostRefundEventAsync(server, "ref-canceled", order.ProviderPaymentId!),
            HttpStatusCode.BadRequest,
            "refund_verification_failed");

        fake.SetRefund("ref-usd", new YooKassaRefundInfo("ref-usd", "succeeded", order.ProviderPaymentId!, order.AmountMinorUnits, "USD"));
        await AssertErrorAsync(
            await PostRefundEventAsync(server, "ref-usd", order.ProviderPaymentId!),
            HttpStatusCode.BadRequest,
            "refund_verification_failed");

        fake.SetRefund("ref-missing", null);
        await AssertErrorAsync(
            await PostRefundEventAsync(server, "ref-missing", order.ProviderPaymentId!),
            HttpStatusCode.BadRequest,
            "refund_verification_failed");

        fake.SetRefund("ref-no-order", new YooKassaRefundInfo("ref-no-order", "succeeded", order.ProviderPaymentId!, order.AmountMinorUnits, order.Currency));
        fake.SetPayment(order.ProviderPaymentId!, SucceededPayment(order) with { OrderId = null });
        await AssertErrorAsync(
            await PostRefundEventAsync(server, "ref-no-order", order.ProviderPaymentId!),
            HttpStatusCode.BadRequest,
            "refund_verification_failed");

        Assert.Equal(PaymentOrderStatus.Completed, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}"))!.Status);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        Assert.DoesNotContain((await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger"))!, x => x.Reason == "payment_refund");
    }

    [Fact]
    public async Task Callback_UnknownEvent_Returns200AndIsIgnored()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-unknown-event");
        fake.SetPayment(order.ProviderPaymentId!, SucceededPayment(order) with { Status = "waiting_for_capture", Paid = false });

        var response = await PostPaymentEventAsync(
            server,
            "payment.waiting_for_capture",
            order.ProviderPaymentId!,
            order.OrderId,
            status: "waiting_for_capture");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(fake.RequestedPaymentIds);
        Assert.Empty(fake.RequestedRefundIds);
        Assert.Equal(PaymentOrderStatus.Pending, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}"))!.Status);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        Assert.Empty((await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger"))!);
    }

    [Fact]
    public async Task Callback_TemporaryStorageFailure_Returns500Json_AndSucceedsOnRetry()
    {
        FaultyPaymentStore? faultyStore = null;
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServer(configureServices: services =>
        {
            services.AddSingleton<IYooKassaApiClient>(fake);
            services.AddSingleton<IPaymentStore>(sp =>
            {
                faultyStore = new FaultyPaymentStore(new InMemoryPaymentStore(sp.GetRequiredService<InMemoryEconomyDatabase>()));
                return faultyStore;
            });
        });
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-db-fault");
        var store = Assert.IsType<FaultyPaymentStore>(faultyStore);

        store.CompleteFailure = new TimeoutException("Simulated database timeout.");
        await AssertErrorAsync(
            await PostPaymentEventAsync(server, "payment.succeeded", order.ProviderPaymentId!, order.OrderId),
            HttpStatusCode.InternalServerError,
            "temporary_storage_failure");

        store.CompleteFailure = new Npgsql.PostgresException("Simulated database failure.", "ERROR", "ERROR", "08006");
        await AssertErrorAsync(
            await PostPaymentEventAsync(server, "payment.succeeded", order.ProviderPaymentId!, order.OrderId),
            HttpStatusCode.InternalServerError,
            "temporary_storage_failure");

        var db = server.Services.GetRequiredService<InMemoryEconomyDatabase>();
        Assert.Equal(PaymentOrderStatus.Pending, db.PaymentOrders[order.OrderId].Status);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        store.CompleteFailure = null;
        var recovered = await PostPaymentEventAsync(server, "payment.succeeded", order.ProviderPaymentId!, order.OrderId);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Equal(PaymentOrderStatus.Completed, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}"))!.Status);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        Assert.Single((await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger"))!, x => x.Reason == "payment");
    }

    [Fact]
    public async Task Callback_RefundTemporaryStorageFailure_Returns500Json()
    {
        FaultyPaymentStore? faultyStore = null;
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServer(configureServices: services =>
        {
            services.AddSingleton<IYooKassaApiClient>(fake);
            services.AddSingleton<IPaymentStore>(sp =>
            {
                faultyStore = new FaultyPaymentStore(new InMemoryPaymentStore(sp.GetRequiredService<InMemoryEconomyDatabase>()));
                return faultyStore;
            });
        });
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-refund-db-fault");
        await PostPaymentEventAsync(server, "payment.succeeded", order.ProviderPaymentId!, order.OrderId);
        var store = Assert.IsType<FaultyPaymentStore>(faultyStore);

        fake.SetRefund("ref-fault", new YooKassaRefundInfo("ref-fault", "succeeded", order.ProviderPaymentId!, order.AmountMinorUnits, order.Currency));
        store.RefundFailure = new TimeoutException("Simulated refund storage timeout.");
        await AssertErrorAsync(
            await PostRefundEventAsync(server, "ref-fault", order.ProviderPaymentId!),
            HttpStatusCode.InternalServerError,
            "temporary_storage_failure");
        Assert.Equal(PaymentOrderStatus.Completed, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}"))!.Status);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        store.RefundFailure = null;
        var recovered = await PostRefundEventAsync(server, "ref-fault", order.ProviderPaymentId!);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Equal(PaymentOrderStatus.Refunded, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}"))!.Status);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
    }

    [Fact]
    public async Task Callback_UpstreamApiHttpFailure_Returns500Json()
    {
        var fake = new FakeYooKassaApiClient();
        using var server = CreateServerWithFake(fake);
        using var client = await SignInDevAsync(server);
        var order = await CreateOrderAsync(client, fake, "yk-upstream-fault");
        var paymentId = order.ProviderPaymentId!;

        fake.SetPaymentException(paymentId, new HttpRequestException("Simulated YooKassa outage."));
        await AssertErrorAsync(
            await PostPaymentEventAsync(server, "payment.succeeded", paymentId, order.OrderId),
            HttpStatusCode.InternalServerError,
            "yookassa_unavailable");
        Assert.Equal(PaymentOrderStatus.Pending, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}"))!.Status);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        fake.SetPaymentException(paymentId, new OperationCanceledException("Simulated upstream timeout."));
        await AssertErrorAsync(
            await PostPaymentEventAsync(server, "payment.succeeded", paymentId, order.OrderId),
            HttpStatusCode.InternalServerError,
            "yookassa_unavailable");

        fake.SetPayment(paymentId, SucceededPayment(order));
        await PostPaymentEventAsync(server, "payment.succeeded", paymentId, order.OrderId);
        fake.SetRefundException("ref-upstream", new HttpRequestException("Simulated refund lookup outage."));
        await AssertErrorAsync(
            await PostRefundEventAsync(server, "ref-upstream", paymentId),
            HttpStatusCode.InternalServerError,
            "yookassa_unavailable");
        Assert.Equal(PaymentOrderStatus.Completed, (await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}"))!.Status);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
    }

    [Fact]
    public async Task ApiClient_CreatePaymentAsync_SendsExpectedRequestAndParsesConfirmation()
    {
        var handler = new FakeHttpMessageHandler();
        string? authorizationHeader = null;
        string? idempotenceKey = null;
        handler.Enqueue((request, _) =>
        {
            authorizationHeader = request.Headers.TryGetValues("Authorization", out var authValues)
                ? Assert.Single(authValues)
                : null;
            idempotenceKey = request.Headers.TryGetValues("Idempotence-Key", out var keyValues)
                ? Assert.Single(keyValues)
                : null;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"id":"pay-1","status":"pending","confirmation":{"type":"redirect","confirmation_url":"https://yookassa.example/checkout/pay-1"}}""",
                    Encoding.UTF8,
                    "application/json"),
            };
        });

        using var httpClient = new HttpClient(handler);
        var apiClient = new YooKassaApiClient(httpClient, CreateApiOptions());
        var orderId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var order = new PaymentOrder { Id = orderId, PlayerId = Guid.NewGuid(), Provider = "yookassa" };
        var package = new PaymentPackageDto("galleons_100", "100 Galleons", "A small pouch of 100 galleons.", 100, 9_900, "RUB");

        var result = await apiClient.CreatePaymentAsync(order, package, CancellationToken.None);

        Assert.Equal(PaymentProviderStatus.Available, result.Status);
        Assert.Equal("pay-1", result.ProviderPaymentId);
        Assert.Equal("https://yookassa.example/checkout/pay-1", result.ConfirmationUrl);
        Assert.False(result.AwaitsPlatformPaymentId);

        var recorded = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, recorded.Method);
        Assert.Equal("https://api.yookassa.ru/v3/payments", recorded.Uri!.ToString());
        Assert.Equal("application/json; charset=utf-8", recorded.ContentType);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("shop-1:secret-key")), authorizationHeader);
        Assert.Equal(orderId.ToString("N"), idempotenceKey);

        using var body = JsonDocument.Parse(recorded.Body!);
        var root = body.RootElement;
        Assert.Equal("99.00", root.GetProperty("amount").GetProperty("value").GetString());
        Assert.Equal("RUB", root.GetProperty("amount").GetProperty("currency").GetString());
        Assert.True(root.GetProperty("capture").GetBoolean());
        Assert.Equal("redirect", root.GetProperty("confirmation").GetProperty("type").GetString());
        Assert.Equal(TestReturnUrl, root.GetProperty("confirmation").GetProperty("return_url").GetString());
        Assert.Equal(orderId.ToString("D"), root.GetProperty("metadata").GetProperty("order_id").GetString());
        Assert.Equal("100 Galleons", root.GetProperty("description").GetString());
    }

    [Fact]
    public async Task ApiClient_CreatePaymentAsync_CustomBaseUrl_IsUsed()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson("""{"id":"pay-2","status":"pending","confirmation":{"type":"redirect","confirmation_url":"https://yookassa.example/checkout/pay-2"}}""");
        using var httpClient = new HttpClient(handler);
        var options = Options.Create(new YooKassaOptions
        {
            Enabled = true,
            ShopId = TestShopId,
            SecretKey = TestSecretKey,
            ReturnUrl = TestReturnUrl,
            BaseUrl = "https://payments-proxy.example/v3/",
        });
        var apiClient = new YooKassaApiClient(httpClient, options);
        var order = new PaymentOrder { Id = Guid.NewGuid() };
        var package = new PaymentPackageDto("galleons_300", "300 Galleons", "A purse of 300 galleons.", 300, 24_900, "RUB");

        var result = await apiClient.CreatePaymentAsync(order, package, CancellationToken.None);

        Assert.Equal(PaymentProviderStatus.Available, result.Status);
        Assert.Equal("pay-2", result.ProviderPaymentId);
        var recorded = Assert.Single(handler.Requests);
        Assert.Equal("https://payments-proxy.example/v3/payments", recorded.Uri!.ToString());
        using var body = JsonDocument.Parse(recorded.Body!);
        Assert.Equal("249.00", body.RootElement.GetProperty("amount").GetProperty("value").GetString());
    }

    [Fact]
    public async Task ApiClient_CreatePaymentAsync_NonSuccessOrNetworkError_ReturnsSafeInvalidRequest()
    {
        var order = new PaymentOrder { Id = Guid.NewGuid() };
        var package = new PaymentPackageDto("galleons_100", "100 Galleons", "A small pouch of 100 galleons.", 100, 9_900, "RUB");
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes("shop-1:secret-key"));

        var unauthorizedHandler = new FakeHttpMessageHandler();
        unauthorizedHandler.EnqueueJson("""{"error":"Invalid secret-key for shop-1"}""", HttpStatusCode.Unauthorized);
        using (var httpClient = new HttpClient(unauthorizedHandler))
        {
            var result = await new YooKassaApiClient(httpClient, CreateApiOptions()).CreatePaymentAsync(order, package, CancellationToken.None);
            AssertSafeInvalidRequest(result, credentials);
        }

        var serverErrorHandler = new FakeHttpMessageHandler();
        serverErrorHandler.EnqueueJson("""{"error":"internal"}""", HttpStatusCode.InternalServerError);
        using (var httpClient = new HttpClient(serverErrorHandler))
        {
            var result = await new YooKassaApiClient(httpClient, CreateApiOptions()).CreatePaymentAsync(order, package, CancellationToken.None);
            AssertSafeInvalidRequest(result, credentials);
        }

        var missingConfirmationHandler = new FakeHttpMessageHandler();
        missingConfirmationHandler.EnqueueJson("""{"id":"pay-1","status":"pending"}""");
        using (var httpClient = new HttpClient(missingConfirmationHandler))
        {
            var result = await new YooKassaApiClient(httpClient, CreateApiOptions()).CreatePaymentAsync(order, package, CancellationToken.None);
            AssertSafeInvalidRequest(result, credentials);
        }

        var networkHandler = new FakeHttpMessageHandler();
        networkHandler.Enqueue((_, _) => throw new HttpRequestException("Connection failed for shop-1:secret-key"));
        using (var httpClient = new HttpClient(networkHandler))
        {
            var result = await new YooKassaApiClient(httpClient, CreateApiOptions()).CreatePaymentAsync(order, package, CancellationToken.None);
            AssertSafeInvalidRequest(result, credentials);
        }
    }

    [Fact]
    public async Task ApiClient_CreatePaymentAsync_BadRequestErrorJson_ReturnsSafeMessageWithDescriptionAndParameter()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson(
            """{"type":"error","code":"invalid_request","description":"Invalid parameter value","parameter":"confirmation.return_url"}""",
            HttpStatusCode.BadRequest);
        using var httpClient = new HttpClient(handler);
        var apiClient = new YooKassaApiClient(httpClient, CreateApiOptions());
        var order = new PaymentOrder { Id = Guid.NewGuid() };
        var package = new PaymentPackageDto("galleons_100", "100 Galleons", "A small pouch of 100 galleons.", 100, 9_900, "RUB");
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{TestShopId}:{TestSecretKey}"));

        var result = await apiClient.CreatePaymentAsync(order, package, CancellationToken.None);

        AssertSafeInvalidRequest(result, credentials);
        Assert.NotNull(result.Message);
        Assert.Contains("Invalid parameter value", result.Message);
        Assert.Contains("confirmation.return_url", result.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ApiClient_CreatePaymentAsync_AuthErrorJson_ReturnsSafeMessageToCheckCredentials()
    {
        var order = new PaymentOrder { Id = Guid.NewGuid() };
        var package = new PaymentPackageDto("galleons_100", "100 Galleons", "A small pouch of 100 galleons.", 100, 9_900, "RUB");
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{TestShopId}:{TestSecretKey}"));

        foreach (var statusCode in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden })
        {
            var handler = new FakeHttpMessageHandler();
            handler.EnqueueJson(
                """{"type":"error","code":"invalid_credentials","description":"Invalid Credentials"}""",
                statusCode);
            using var httpClient = new HttpClient(handler);
            var apiClient = new YooKassaApiClient(httpClient, CreateApiOptions());

            var result = await apiClient.CreatePaymentAsync(order, package, CancellationToken.None);

            AssertSafeInvalidRequest(result, credentials);
            Assert.NotNull(result.Message);
            Assert.Contains("ShopId", result.Message);
            Assert.Contains("SecretKey", result.Message);
            Assert.DoesNotContain("Invalid Credentials", result.Message);
            Assert.Single(handler.Requests);
        }
    }

    [Fact]
    public async Task ApiClient_CreatePaymentAsync_ErrorEchoingSecrets_MasksSecretsInMessage()
    {
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{TestShopId}:{TestSecretKey}"));
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson(
            JsonSerializer.Serialize(new
            {
                type = "error",
                code = "invalid_request",
                description = $"Invalid {TestSecretKey} for {TestShopId} with Basic {credentials} and basic {credentials}",
                parameter = $"confirmation.return_url.{TestSecretKey}",
            }),
            HttpStatusCode.BadRequest);
        using var httpClient = new HttpClient(handler);
        var apiClient = new YooKassaApiClient(httpClient, CreateApiOptions());
        var order = new PaymentOrder { Id = Guid.NewGuid() };
        var package = new PaymentPackageDto("galleons_100", "100 Galleons", "A small pouch of 100 galleons.", 100, 9_900, "RUB");

        var result = await apiClient.CreatePaymentAsync(order, package, CancellationToken.None);

        AssertSafeInvalidRequest(result, credentials);
        Assert.NotNull(result.Message);
        Assert.Contains("***", result.Message);
        Assert.Contains("confirmation.return_url", result.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ApiClient_CreatePaymentAsync_InvalidArgumentsOrUnconfigured_ReturnsError()
    {
        var handler = new FakeHttpMessageHandler();
        using var httpClient = new HttpClient(handler);
        var package = new PaymentPackageDto("galleons_100", "100 Galleons", "A small pouch of 100 galleons.", 100, 9_900, "RUB");

        var unconfigured = new YooKassaApiClient(httpClient, Options.Create(new YooKassaOptions
        {
            Enabled = false,
            ShopId = TestShopId,
            SecretKey = TestSecretKey,
            ReturnUrl = TestReturnUrl,
        }));
        var notConfigured = await unconfigured.CreatePaymentAsync(new PaymentOrder { Id = Guid.NewGuid() }, package, CancellationToken.None);
        Assert.Equal(PaymentProviderStatus.NotConfigured, notConfigured.Status);

        var apiClient = new YooKassaApiClient(httpClient, CreateApiOptions());
        var emptyOrder = await apiClient.CreatePaymentAsync(new PaymentOrder { Id = Guid.Empty }, package, CancellationToken.None);
        var zeroAmount = await apiClient.CreatePaymentAsync(
            new PaymentOrder { Id = Guid.NewGuid() },
            package with { AmountMinorUnits = 0 },
            CancellationToken.None);
        var badCurrency = await apiClient.CreatePaymentAsync(
            new PaymentOrder { Id = Guid.NewGuid() },
            package with { Currency = " " },
            CancellationToken.None);

        Assert.Equal(PaymentProviderStatus.InvalidRequest, emptyOrder.Status);
        Assert.Equal(PaymentProviderStatus.InvalidRequest, zeroAmount.Status);
        Assert.Equal(PaymentProviderStatus.InvalidRequest, badCurrency.Status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ApiClient_GetPaymentAsync_ParsesPaymentAndReturnsNullOn404()
    {
        var handler = new FakeHttpMessageHandler();
        var orderId = Guid.NewGuid();
        handler.EnqueueJson(JsonSerializer.Serialize(new
        {
            id = "pay-1",
            status = "succeeded",
            paid = true,
            amount = new { value = "99.00", currency = "RUB" },
            metadata = new { order_id = orderId.ToString("D") },
            test = true,
        }));
        handler.EnqueueJson(JsonSerializer.Serialize(new
        {
            id = "pay-half",
            status = "pending",
            paid = false,
            amount = new { value = "0.5", currency = "RUB" },
        }));
        handler.EnqueueJson("""{"error":"not_found"}""", HttpStatusCode.NotFound);

        using var httpClient = new HttpClient(handler);
        var apiClient = new YooKassaApiClient(httpClient, CreateApiOptions());

        var payment = await apiClient.GetPaymentAsync("pay-1", CancellationToken.None);
        Assert.NotNull(payment);
        Assert.Equal("pay-1", payment.Id);
        Assert.Equal("succeeded", payment.Status);
        Assert.True(payment.Paid);
        Assert.Equal(9_900L, payment.AmountMinorUnits);
        Assert.Equal("RUB", payment.Currency);
        Assert.Equal(orderId, payment.OrderId);
        Assert.True(payment.IsTestMode);

        var half = await apiClient.GetPaymentAsync("pay-half", CancellationToken.None);
        Assert.NotNull(half);
        Assert.Equal(50L, half.AmountMinorUnits);
        Assert.False(half.Paid);
        Assert.Null(half.OrderId);
        Assert.False(half.IsTestMode);

        Assert.Null(await apiClient.GetPaymentAsync("pay-missing", CancellationToken.None));
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal("https://api.yookassa.ru/v3/payments/pay-1", handler.Requests[0].Uri!.ToString());
        Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);
    }

    [Fact]
    public async Task ApiClient_GetPaymentAsync_InvalidAmountReturnsNull_AndServerErrorThrows()
    {
        foreach (var invalidValue in new[] { "0.00", "99.001", "1,00", "92233720368547758.08" })
        {
            var handler = new FakeHttpMessageHandler();
            handler.EnqueueJson(JsonSerializer.Serialize(new
            {
                id = "pay-1",
                status = "succeeded",
                paid = true,
                amount = new { value = invalidValue, currency = "RUB" },
            }));
            using var httpClient = new HttpClient(handler);
            var apiClient = new YooKassaApiClient(httpClient, CreateApiOptions());
            Assert.Null(await apiClient.GetPaymentAsync("pay-1", CancellationToken.None));
        }

        var errorHandler = new FakeHttpMessageHandler();
        errorHandler.EnqueueJson("""{"error":"unavailable"}""", HttpStatusCode.BadGateway);
        using var errorHttp = new HttpClient(errorHandler);
        var errorClient = new YooKassaApiClient(errorHttp, CreateApiOptions());
        await Assert.ThrowsAsync<HttpRequestException>(() => errorClient.GetPaymentAsync("pay-1", CancellationToken.None));
    }

    [Fact]
    public async Task ApiClient_GetRefundAsync_ParsesRefundAndReturnsNullOn404()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson("""{"id":"ref-1","status":"succeeded","payment_id":"pay-1","amount":{"value":"99.00","currency":"RUB"}}""");
        handler.EnqueueJson("""{"error":"not_found"}""", HttpStatusCode.NotFound);

        using var httpClient = new HttpClient(handler);
        var apiClient = new YooKassaApiClient(httpClient, CreateApiOptions());

        var refund = await apiClient.GetRefundAsync("ref-1", CancellationToken.None);
        Assert.NotNull(refund);
        Assert.Equal("ref-1", refund.Id);
        Assert.Equal("succeeded", refund.Status);
        Assert.Equal("pay-1", refund.PaymentId);
        Assert.Equal(9_900L, refund.AmountMinorUnits);
        Assert.Equal("RUB", refund.Currency);

        Assert.Null(await apiClient.GetRefundAsync("ref-missing", CancellationToken.None));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("https://api.yookassa.ru/v3/refunds/ref-1", handler.Requests[0].Uri!.ToString());
        Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);
    }

    [Fact]
    public void ApiClient_TryParseAmountMinorUnits_ValidatesEdgeCases()
    {
        Assert.True(YooKassaApiClient.TryParseAmountMinorUnits("99.00", out var standard));
        Assert.Equal(9_900L, standard);

        Assert.True(YooKassaApiClient.TryParseAmountMinorUnits("99", out var whole));
        Assert.Equal(9_900L, whole);

        Assert.True(YooKassaApiClient.TryParseAmountMinorUnits("0.5", out var singleFractionDigit));
        Assert.Equal(50L, singleFractionDigit);

        Assert.True(YooKassaApiClient.TryParseAmountMinorUnits("0.05", out var leadingZeroFraction));
        Assert.Equal(5L, leadingZeroFraction);

        Assert.True(YooKassaApiClient.TryParseAmountMinorUnits("92233720368547758.07", out var maxValue));
        Assert.Equal(long.MaxValue, maxValue);

        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits("0.00", out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits("0", out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits("99.001", out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits("99.", out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits(".50", out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits("1,00", out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits("-1.00", out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits("+1.00", out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits(" 1.00", out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits("1.00 ", out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits("", out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits(null, out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits("92233720368547758.08", out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits("999999999999999999.99", out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits("1000000000000000000.00", out _));
        Assert.False(YooKassaApiClient.TryParseAmountMinorUnits("999999999999999999999999999999999999.00", out _));
    }

    private static IOptions<YooKassaOptions> CreateApiOptions() =>
        Options.Create(new YooKassaOptions
        {
            Enabled = true,
            ShopId = TestShopId,
            SecretKey = TestSecretKey,
            ReturnUrl = TestReturnUrl,
        });

    private static void AssertSafeInvalidRequest(ProviderCreateOrderResult result, string credentials)
    {
        Assert.Equal(PaymentProviderStatus.InvalidRequest, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.DoesNotContain(TestSecretKey, result.Message);
        Assert.DoesNotContain(TestShopId, result.Message);
        Assert.DoesNotContain("Basic", result.Message);
        Assert.DoesNotContain(credentials, result.Message);
    }

    private static async Task AssertOrderNotConfiguredAsync(HttpClient client, string idempotencyKey)
    {
        var response = await client.PostAsJsonAsync(
            "/api/payments/orders",
            new { packageId = "galleons_100", idempotencyKey, provider = "yookassa" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<PaymentOrderResultDto>();
        Assert.False(body!.Success);
        Assert.Equal(PaymentErrorCode.ProviderNotConfigured, body.ErrorCode);
    }

    private static YooKassaPaymentInfo SucceededPayment(PaymentOrderDto order) =>
        new(order.ProviderPaymentId!, "succeeded", Paid: true, order.AmountMinorUnits, order.Currency, order.OrderId, IsTestMode: true);

    private static async Task<PaymentOrderDto> CreateOrderAsync(
        HttpClient client,
        FakeYooKassaApiClient fake,
        string idempotencyKey)
    {
        var response = await client.PostAsJsonAsync(
            "/api/payments/orders",
            new { packageId = "galleons_100", idempotencyKey, provider = "yookassa" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<PaymentOrderResultDto>();
        Assert.True(result!.Success, result.Message);
        var order = result.Order!;
        fake.SetPayment(order.ProviderPaymentId!, SucceededPayment(order));
        return order;
    }

    private static Task<HttpResponseMessage> PostNotificationAsync(TestServer server, object payload) =>
        PostRawNotificationAsync(server, JsonSerializer.Serialize(payload));

    private static async Task<HttpResponseMessage> PostRawNotificationAsync(TestServer server, string body)
    {
        using var client = server.CreateClient();
        return await client.PostAsync(
            "/api/payments/callback/yookassa",
            new StringContent(body, Encoding.UTF8, "application/json"));
    }

    private static Task<HttpResponseMessage> PostPaymentEventAsync(
        TestServer server,
        string eventName,
        string paymentId,
        Guid orderId,
        string? status = null) =>
        PostNotificationAsync(server, new
        {
            type = "notification",
            @event = eventName,
            @object = new
            {
                id = paymentId,
                status = status ?? (eventName == "payment.canceled" ? "canceled" : "succeeded"),
                metadata = new { order_id = orderId.ToString("D") },
            },
        });

    private static Task<HttpResponseMessage> PostRefundEventAsync(TestServer server, string refundId, string paymentId) =>
        PostNotificationAsync(server, new
        {
            type = "notification",
            @event = "refund.succeeded",
            @object = new
            {
                id = refundId,
                payment_id = paymentId,
                status = "succeeded",
            },
        });

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode statusCode, string expectedError)
    {
        Assert.Equal(statusCode, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expectedError, doc.RootElement.GetProperty("error").GetString());
    }

    private static async Task<HttpClient> SignInDevAsync(TestServer server)
    {
        var client = server.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/dev-login", new { displayName = "StandaloneWizard" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        SetSessionCookie(client, login);
        return client;
    }

    private static async Task<HttpClient> SignInMiniAppAsync(TestServer server)
    {
        var client = server.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new { launchParams = CreateFreshLaunchQuery() });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        SetSessionCookie(client, login);
        return client;
    }

    private static void SetSessionCookie(HttpClient client, HttpResponseMessage response)
    {
        var cookie = response.Headers.GetValues("Set-Cookie")
            .First(x => x.StartsWith(AuthModule.SessionCookieName + "=", StringComparison.Ordinal))
            .Split(';')[0];
        client.DefaultRequestHeaders.Add("Cookie", cookie);
    }

    private static string CreateFreshLaunchQuery()
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var canonical = $"vk_app_id={TestAppId}&vk_ts={ts}&vk_user_id=494075";
        return $"vk_user_id=494075&vk_app_id={TestAppId}&vk_ts={ts}&sign={VkLaunchParamsVerifier.ComputeSign(canonical, TestLaunchSecret)}";
    }

    private static TestServer CreateServerWithFake(FakeYooKassaApiClient fake) =>
        CreateServer(configureServices: services => services.AddSingleton<IYooKassaApiClient>(fake));

    private static TestServer CreateServer(
        bool yooKassaEnabled = true,
        string? shopId = TestShopId,
        string? secretKey = TestSecretKey,
        string? returnUrl = TestReturnUrl,
        Action<IServiceCollection>? configureServices = null)
    {
        var host = new HostBuilder()
            .UseEnvironment("Development")
            .ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Persistence:Provider"] = "InMemory",
                    ["DevAuth:Enabled"] = "true",
                    ["MockPayments:Enabled"] = "true",
                    ["VkMiniApp:Enabled"] = "true",
                    ["VkMiniApp:AppId"] = TestAppId,
                    ["VkMiniApp:Secret"] = TestLaunchSecret,
                    ["YooKassa:Enabled"] = yooKassaEnabled ? "true" : "false",
                    ["YooKassa:ShopId"] = shopId,
                    ["YooKassa:SecretKey"] = secretKey,
                    ["YooKassa:ReturnUrl"] = returnUrl,
                });
            })
            .ConfigureWebHost(webBuilder =>
            {
                webBuilder
                    .UseTestServer()
                    .ConfigureServices((context, services) =>
                    {
                        services.AddRouting();
                        services.AddAuthModule(context.Configuration, context.HostingEnvironment);
                        services.AddAuthorization();
                        services.AddEconomyModule();
                        services.AddPaymentsModule(context.Configuration);
                        configureServices?.Invoke(services);
                    })
                    .Configure(app =>
                    {
                        app.UseRouting();
                        app.UseAuthentication();
                        app.UseAuthorization();
                        app.UseEndpoints(endpoints =>
                        {
                            endpoints.MapAuthEndpoints();
                            endpoints.MapEconomyEndpoints();
                            endpoints.MapPaymentEndpoints();
                        });
                    });
            })
            .Start();

        return host.GetTestServer();
    }

    private sealed record CapabilitiesDto(
        bool VkVotesEnabled,
        bool VkVotesRequiresMiniApp,
        bool YooKassaEnabled,
        bool YooKassaRequiresStandalone);

    private sealed record SessionInfoDto(string Provider);

    private sealed class FakeYooKassaApiClient : IYooKassaApiClient
    {
        private readonly object _gate = new();
        private readonly List<string> _requestedPaymentIds = [];
        private readonly List<string> _requestedRefundIds = [];
        private Func<string, YooKassaPaymentInfo?> _getPayment = _ => null;
        private Func<string, YooKassaRefundInfo?> _getRefund = _ => null;

        public Func<PaymentOrder, PaymentPackageDto, ProviderCreateOrderResult>? CreateHandler { get; set; }

        public int CreateCallCount { get; private set; }

        public string[] RequestedPaymentIds
        {
            get { lock (_gate) return _requestedPaymentIds.ToArray(); }
        }

        public string[] RequestedRefundIds
        {
            get { lock (_gate) return _requestedRefundIds.ToArray(); }
        }

        public void SetPayment(string paymentId, YooKassaPaymentInfo? payment)
        {
            lock (_gate)
            {
                var previous = _getPayment;
                _getPayment = id => string.Equals(id, paymentId, StringComparison.Ordinal) ? payment : previous(id);
            }
        }

        public void SetPaymentException(string paymentId, Exception exception)
        {
            lock (_gate)
            {
                var previous = _getPayment;
                _getPayment = id => string.Equals(id, paymentId, StringComparison.Ordinal) ? throw exception : previous(id);
            }
        }

        public void SetRefund(string refundId, YooKassaRefundInfo? refund) =>
            _getRefund = id => string.Equals(id, refundId, StringComparison.Ordinal) ? refund : null;

        public void SetRefundException(string refundId, Exception exception) =>
            _getRefund = id => string.Equals(id, refundId, StringComparison.Ordinal) ? throw exception : null;

        public Task<ProviderCreateOrderResult> CreatePaymentAsync(
            PaymentOrder order,
            PaymentPackageDto package,
            CancellationToken cancellationToken)
        {
            int callNumber;
            lock (_gate)
            {
                CreateCallCount++;
                callNumber = CreateCallCount;
            }

            var result = CreateHandler?.Invoke(order, package)
                ?? new ProviderCreateOrderResult(
                    PaymentProviderStatus.Available,
                    $"pay-{callNumber}",
                    $"https://yookassa.example/checkout/pay-{callNumber}");
            return Task.FromResult(result);
        }

        public Task<YooKassaPaymentInfo?> GetPaymentAsync(string paymentId, CancellationToken cancellationToken)
        {
            Func<string, YooKassaPaymentInfo?> handler;
            lock (_gate)
            {
                _requestedPaymentIds.Add(paymentId);
                handler = _getPayment;
            }

            return Task.FromResult(handler(paymentId));
        }

        public Task<YooKassaRefundInfo?> GetRefundAsync(string refundId, CancellationToken cancellationToken)
        {
            Func<string, YooKassaRefundInfo?> handler;
            lock (_gate)
            {
                _requestedRefundIds.Add(refundId);
                handler = _getRefund;
            }

            return Task.FromResult(handler(refundId));
        }
    }

    private sealed class FaultyPaymentStore(InMemoryPaymentStore inner) : IPaymentStore
    {
        public Exception? CompleteFailure { get; set; }
        public Exception? RefundFailure { get; set; }

        public Task<PaymentOrderResultDto> CreatePendingOrderAsync(
            Guid playerId,
            PaymentPackageDto package,
            string provider,
            string idempotencyKey,
            CancellationToken cancellationToken = default) =>
            inner.CreatePendingOrderAsync(playerId, package, provider, idempotencyKey, cancellationToken);

        public Task<PaymentOrderDto?> AttachProviderPaymentIdAsync(
            Guid orderId,
            string providerPaymentId,
            CancellationToken cancellationToken = default) =>
            inner.AttachProviderPaymentIdAsync(orderId, providerPaymentId, cancellationToken);

        public Task<PaymentOrderDto?> GetOrderAsync(Guid playerId, Guid orderId, CancellationToken cancellationToken = default) =>
            inner.GetOrderAsync(playerId, orderId, cancellationToken);

        public Task<PaymentOrderDto?> GetOrderByIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
            inner.GetOrderByIdAsync(orderId, cancellationToken);

        public Task<PaymentCallbackResultDto> CompleteOrderAsync(
            string provider,
            VerifiedPaymentCallback callback,
            CancellationToken cancellationToken = default) =>
            CompleteFailure is { } failure
                ? throw failure
                : inner.CompleteOrderAsync(provider, callback, cancellationToken);

        public Task<PaymentOrderDto?> PrepareVkVotesOrderAsync(
            Guid orderId,
            string externalItemId,
            string externalUserId,
            CancellationToken cancellationToken = default) =>
            inner.PrepareVkVotesOrderAsync(orderId, externalItemId, externalUserId, cancellationToken);

        public Task<PaymentOrderDto?> GetOrderByExternalItemIdAsync(
            string provider,
            string externalItemId,
            CancellationToken cancellationToken = default) =>
            inner.GetOrderByExternalItemIdAsync(provider, externalItemId, cancellationToken);

        public Task<PaymentOrderDto?> BindVkVotesPlatformOrderAsync(
            Guid orderId,
            string providerPaymentId,
            string? providerItemId,
            bool isTestMode,
            CancellationToken cancellationToken = default) =>
            inner.BindVkVotesPlatformOrderAsync(orderId, providerPaymentId, providerItemId, isTestMode, cancellationToken);

        public Task<PaymentCallbackResultDto> RefundOrderAsync(
            string provider,
            VerifiedPaymentCallback callback,
            CancellationToken cancellationToken = default) =>
            RefundFailure is { } failure
                ? throw failure
                : inner.RefundOrderAsync(provider, callback, cancellationToken);
    }
}
