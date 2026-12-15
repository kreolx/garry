using System.Net;
using System.Net.Http.Json;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Payments;
using Hogsmeade.Tests.Economy;

namespace Hogsmeade.Tests.Payments;

public sealed class PaymentEndpointsTests
{
    [Fact]
    public async Task PaymentEndpoints_RequireCookieAuthentication()
    {
        using var server = EconomyTestHost.CreateServer();
        using var client = server.CreateClient();

        var packages = await client.GetAsync("/api/payments/packages");
        var create = await client.PostAsJsonAsync("/api/payments/orders", new { packageId = "galleons_100", idempotencyKey = "o1" });
        var get = await client.GetAsync($"/api/payments/orders/{Guid.NewGuid()}");
        var mockCallback = await client.PostAsync($"/api/payments/orders/{Guid.NewGuid()}/mock-callback", null);

        Assert.Equal(HttpStatusCode.Unauthorized, packages.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, get.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, mockCallback.StatusCode);
    }

    [Fact]
    public async Task MockOrder_StatusCallbackAndRepeatCallback_WorkOverHttp()
    {
        using var server = EconomyTestHost.CreateServer();
        using var client = await EconomyTestHost.CreateAuthenticatedClientAsync(server);

        var create = await client.PostAsJsonAsync("/api/payments/orders", new { packageId = "galleons_100", idempotencyKey = "order-1" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = (await create.Content.ReadFromJsonAsync<PaymentOrderResultDto>())!;
        Assert.True(created.Success);
        Assert.Equal(100L, created.Order!.GalleonsAmount);
        Assert.Equal(9_900L, created.Order.AmountMinorUnits);

        var createReplay = await client.PostAsJsonAsync("/api/payments/orders", new { packageId = "galleons_100", idempotencyKey = "order-1" });
        Assert.Equal(HttpStatusCode.OK, createReplay.StatusCode);

        var status = await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{created.Order.OrderId}");
        Assert.Equal(Hogsmeade.Server.Persistence.Entities.PaymentOrderStatus.Pending, status!.Status);

        var callbackPayload = new
        {
            orderId = created.Order.OrderId,
            providerPaymentId = created.Order.ProviderPaymentId,
            amountMinorUnits = created.Order.AmountMinorUnits,
            currency = "RUB",
        };

        var callback = await client.PostAsJsonAsync("/api/payments/callback/mock", callbackPayload);
        Assert.Equal(HttpStatusCode.OK, callback.StatusCode);
        var processed = (await callback.Content.ReadFromJsonAsync<PaymentCallbackResultDto>())!;
        Assert.True(processed.Success);
        Assert.False(processed.AlreadyProcessed);
        Assert.Equal(100L, processed.Wallet!.Galleons);

        var repeatCallback = await client.PostAsJsonAsync("/api/payments/callback/mock", callbackPayload);
        Assert.Equal(HttpStatusCode.OK, repeatCallback.StatusCode);
        var repeated = (await repeatCallback.Content.ReadFromJsonAsync<PaymentCallbackResultDto>())!;
        Assert.True(repeated.Success);
        Assert.True(repeated.AlreadyProcessed);

        var wallet = await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet");
        Assert.Equal(100L, wallet!.Galleons);
    }

    [Fact]
    public async Task Callback_RejectsInvalidAmount_AndVkVotesIsNotConfigured()
    {
        using var server = EconomyTestHost.CreateServer();
        using var client = await EconomyTestHost.CreateAuthenticatedClientAsync(server);

        var created = (await (await client.PostAsJsonAsync(
            "/api/payments/orders",
            new { packageId = "galleons_300", idempotencyKey = "order-2" })).Content.ReadFromJsonAsync<PaymentOrderResultDto>())!;

        var badAmount = await client.PostAsJsonAsync("/api/payments/callback/mock", new
        {
            orderId = created.Order!.OrderId,
            providerPaymentId = created.Order.ProviderPaymentId,
            amountMinorUnits = 1,
            currency = "RUB",
        });
        Assert.Equal(HttpStatusCode.BadRequest, badAmount.StatusCode);

        var vkCallback = await client.PostAsJsonAsync("/api/payments/callback/vk_votes", new { orderId = created.Order.OrderId });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, vkCallback.StatusCode);

        var wallet = await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet");
        Assert.Equal(0L, wallet!.Galleons);
    }

    [Fact]
    public async Task MockCallbackEndpoint_IsNotFoundWhenFlagDisabled()
    {
        using var server = EconomyTestHost.CreateServer(mockPaymentsEnabled: false);
        using var client = await EconomyTestHost.CreateAuthenticatedClientAsync(server);

        var response = await client.PostAsync($"/api/payments/orders/{Guid.NewGuid()}/mock-callback", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
