using System.Globalization;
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
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.Payments;

public sealed class VkVotesTests
{
    private const string TestAppId = "6736218";
    private const string TestPaymentSecret = "abcdEFGHji12345";
    private const string TestLaunchSecret = "wvl68m4dR1UpLrVRli";

    [Fact]
    public void Signature_OfficialOrderStatusChangeParams_MatchIndependentMd5Fixture()
    {
        var decoded = new Dictionary<string, string>
        {
            ["app_id"] = "12345678",
            ["date"] = "1656358147",
            ["item"] = "sale_item_1",
            ["item_discount"] = "3",
            ["item_id"] = "sale_item_1_internal_id",
            ["item_photo_url"] = "http://my-app.example.com/sale-item-images/sale-item-1.png",
            ["item_price"] = "24",
            ["item_title"] = "Чудо-здание",
            ["notification_type"] = "order_status_change_test",
            ["order_id"] = "2044861",
            ["receiver_id"] = "1",
            ["status"] = "chargeable",
            ["user_id"] = "1",
            ["version"] = "5.132",
        };

        Assert.Equal("5c60b67e6af69642580c3f340bccafae", VkVotesFormParser.ComputeSignature(decoded, TestPaymentSecret));
    }

    [Fact]
    public void Signature_PlusSpacesSpecialsAndCyrillic_MatchIndependentMd5Fixture()
    {
        const string rawBody =
            "app_id=1524456&item=galleons_100&item_title=100+Galleons+%21%27%28%29%2A~+%2B+%D0%97%D0%B8%D0%BC%D0%B0&lang=ru_RU&notification_type=get_item&order_id=2044594&receiver_id=494075&user_id=494075&version=5.199&sig=78ac85af03a838929d3e78fd13aef492";

        var parsed = VkVotesFormParser.Parse(rawBody);
        Assert.NotNull(parsed);
        Assert.Equal("100 Galleons !'()*~ + Зима", parsed["item_title"]);
        Assert.True(VkVotesFormParser.VerifySignature(parsed, TestPaymentSecret));
    }

    [Fact]
    public void FormParser_RejectsMalformedEncodingAndDuplicateKeys()
    {
        Assert.Null(VkVotesFormParser.Parse("a=%ZZ&sig=abc"));
        Assert.Null(VkVotesFormParser.Parse("a=%D0&sig=abc"));
        Assert.Null(VkVotesFormParser.Parse("a=1&a=2&sig=abc"));
        Assert.Equal("a=b=c", VkVotesFormParser.PhpUrlDecode("a%3Db%3Dc"));
    }

    [Fact]
    public async Task DisabledWithoutConfiguration_Returns503ForOrdersAndCallback()
    {
        using var server = CreateServer(vkVotesEnabled: false);
        using var client = await SignInMiniAppAsync(server);

        var order = await client.PostAsJsonAsync("/api/payments/orders", new { packageId = "galleons_100", idempotencyKey = "off-1", provider = "vk_votes" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, order.StatusCode);

        var callback = await client.PostAsync("/api/payments/callback/vk_votes", new StringContent("a=1", Encoding.UTF8, "application/x-www-form-urlencoded"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, callback.StatusCode);
    }

    [Fact]
    public async Task StandaloneBrowserSession_CannotCreateVkVotesOrder()
    {
        using var server = CreateServer(vkVotesEnabled: true);
        using var browserClient = server.CreateClient();
        var login = await browserClient.PostAsJsonAsync("/api/auth/dev-login", new { displayName = "BrowserWizard" });
        var cookie = login.Headers.GetValues("Set-Cookie").First(x => x.StartsWith("hogsmeade_session=", StringComparison.Ordinal)).Split(';')[0];
        browserClient.DefaultRequestHeaders.Add("Cookie", cookie);

        var result = await browserClient.PostAsJsonAsync("/api/payments/orders", new { packageId = "galleons_100", idempotencyKey = "web-1", provider = "vk_votes" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.StatusCode);
        var body = await result.Content.ReadFromJsonAsync<PaymentOrderResultDto>();
        Assert.Equal(PaymentErrorCode.ProviderNotConfigured, body!.ErrorCode);
        Assert.Contains("VK Mini App", body.Message);

        var wallet = await browserClient.GetFromJsonAsync<WalletDto>("/api/economy/wallet");
        Assert.Equal(0L, wallet!.Galleons);
    }

    [Fact]
    public async Task MiniApp_GetItem_Chargeable_AndReplay_CreditsExactlyOnce()
    {
        using var server = CreateServer(vkVotesEnabled: true);
        var (client, order) = await CreateMiniAppOrderAsync(server, "vk-order-1");
        var item = order.ExternalItemId!;
        Assert.Equal(32, item.Length);
        Assert.Equal(14L, order.VotesAmount);
        Assert.True(order.AppOrderId > 0);
        Assert.Null(order.ProviderPaymentId);

        var getItem = await PostNotificationAsync(server, BaseParams(item, "get_item", "2044594"));
        Assert.Equal(HttpStatusCode.OK, getItem.StatusCode);
        using (var doc = await ReadJsonAsync(getItem))
        {
            var response = doc.RootElement.GetProperty("response");
            Assert.Equal(item, response.GetProperty("item_id").GetString());
            Assert.Equal("100 Galleons", response.GetProperty("title").GetString());
            Assert.Equal(14L, response.GetProperty("price").GetInt64());
        }

        Assert.Equal(25L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        var chargeParams = BaseParams(item, "order_status_change", "2044594");
        chargeParams["status"] = "chargeable";
        chargeParams["item_price"] = "14";
        chargeParams["item_id"] = "vk-internal-1";
        var charge = await PostNotificationAsync(server, chargeParams);
        using (var doc = await ReadJsonAsync(charge))
        {
            var response = doc.RootElement.GetProperty("response");
            Assert.Equal(2044594L, response.GetProperty("order_id").GetInt64());
            Assert.Equal(order.AppOrderId!.Value, response.GetProperty("app_order_id").GetInt64());
        }

        var completedOrder = await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}");
        Assert.Equal(PaymentOrderStatus.Completed, completedOrder!.Status);
        Assert.Equal("vk_votes:live:2044594", completedOrder.ProviderPaymentId);
        Assert.Equal(125L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        var replay = await PostNotificationAsync(server, chargeParams);
        using (var doc = await ReadJsonAsync(replay))
        {
            Assert.Equal(2044594L, doc.RootElement.GetProperty("response").GetProperty("order_id").GetInt64());
        }
        Assert.Equal(125L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var ledger = await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger");
        Assert.Single(ledger!, x => x.Reason == "payment");
    }

    [Fact]
    public async Task WrongSignature_ReturnsError10_AndDoesNotCredit()
    {
        using var server = CreateServer(vkVotesEnabled: true);
        var (client, order) = await CreateMiniAppOrderAsync(server, "vk-bad-sig");
        var parameters = BaseParams(order.ExternalItemId!, "order_status_change", "2044594");
        parameters["status"] = "chargeable";
        parameters["item_price"] = "14";

        var tampered = parameters.ToDictionary(x => x.Key, x => x.Value);
        tampered["item_price"] = "15";
        var response = await PostNotificationAsync(server, tampered, signWith: parameters);

        await AssertVkErrorAsync(response, 10);
        Assert.Equal(25L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
    }

    [Fact]
    public async Task WrongUser_ReturnsError22_AndDoesNotCredit()
    {
        using var server = CreateServer(vkVotesEnabled: true);
        var (client, order) = await CreateMiniAppOrderAsync(server, "vk-bad-user");
        var parameters = BaseParams(order.ExternalItemId!, "order_status_change", "2044594", userId: "99999");
        parameters["status"] = "chargeable";
        parameters["item_price"] = "14";

        var response = await PostNotificationAsync(server, parameters);
        await AssertVkErrorAsync(response, 22);
        Assert.Equal(25L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
    }

    [Fact]
    public async Task WrongAmount_ReturnsError11_AndDoesNotCredit()
    {
        using var server = CreateServer(vkVotesEnabled: true);
        var (client, order) = await CreateMiniAppOrderAsync(server, "vk-bad-amount");
        var parameters = BaseParams(order.ExternalItemId!, "order_status_change", "2044594");
        parameters["status"] = "chargeable";
        parameters["item_price"] = "15";

        var response = await PostNotificationAsync(server, parameters);
        await AssertVkErrorAsync(response, 11);
        Assert.Equal(25L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
    }

    [Fact]
    public async Task TestAndLiveOrderIds_AreNamespaced_AndModeSwitchIsRejected()
    {
        using var server = CreateServer(vkVotesEnabled: true);
        var (client, testOrder) = await CreateMiniAppOrderAsync(server, "vk-test-mode");

        var testCharge = BaseParams(testOrder.ExternalItemId!, "order_status_change_test", "2044594");
        testCharge["status"] = "chargeable";
        testCharge["item_price"] = "14";
        var testResponse = await PostNotificationAsync(server, testCharge);
        Assert.Equal(HttpStatusCode.OK, testResponse.StatusCode);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        var liveChargeOnTestOrder = BaseParams(testOrder.ExternalItemId!, "order_status_change", "2044595");
        liveChargeOnTestOrder["status"] = "chargeable";
        liveChargeOnTestOrder["item_price"] = "14";
        await AssertVkErrorAsync(await PostNotificationAsync(server, liveChargeOnTestOrder), 11);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        var (_, liveOrder) = await CreateMiniAppOrderAsync(server, "vk-live-mode");
        var liveCharge = BaseParams(liveOrder.ExternalItemId!, "order_status_change", "2044594");
        liveCharge["status"] = "chargeable";
        liveCharge["item_price"] = "14";
        var liveResponse = await PostNotificationAsync(server, liveCharge);
        using var doc = await ReadJsonAsync(liveResponse);
        Assert.Equal(2044594L, doc.RootElement.GetProperty("response").GetProperty("order_id").GetInt64());

        var updatedTest = await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{testOrder.OrderId:D}");
        var updatedLive = await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{liveOrder.OrderId:D}");
        Assert.Equal("vk_votes:test:2044594", updatedTest!.ProviderPaymentId);
        Assert.Equal("vk_votes:live:2044594", updatedLive!.ProviderPaymentId);
        Assert.Equal(200L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
    }

    [Fact]
    public async Task Refunded_RevokesGalleons_Idempotently_AndClampsAtZero()
    {
        using var server = CreateServer(vkVotesEnabled: true);
        var (client, order) = await CreateMiniAppOrderAsync(server, "vk-refund-1");

        var charge = BaseParams(order.ExternalItemId!, "order_status_change", "2044594");
        charge["status"] = "chargeable";
        charge["item_price"] = "14";
        await PostNotificationAsync(server, charge);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        var spend = await client.PostAsJsonAsync("/api/economy/purchase", new { itemId = "butterbeer", quantity = 1, idempotencyKey = "spend-1" });
        Assert.Equal(HttpStatusCode.OK, spend.StatusCode);
        Assert.Equal(95L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        var refund = BaseParams(order.ExternalItemId!, "order_status_change", "2044594");
        refund["status"] = "refunded";
        refund["item_price"] = "14";
        var refundResponse = await PostNotificationAsync(server, refund);
        using (var doc = await ReadJsonAsync(refundResponse))
        {
            Assert.Equal(order.AppOrderId!.Value, doc.RootElement.GetProperty("response").GetProperty("app_order_id").GetInt64());
        }

        var afterRefund = await client.GetFromJsonAsync<PaymentOrderDto>($"/api/payments/orders/{order.OrderId:D}");
        Assert.Equal(PaymentOrderStatus.Refunded, afterRefund!.Status);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        var replay = await PostNotificationAsync(server, refund);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
        var ledger = await client.GetFromJsonAsync<List<LedgerEntryDto>>("/api/economy/ledger");
        var refundEntry = Assert.Single(ledger!, x => x.Reason == "payment_refund");
        Assert.Equal(-95L, refundEntry.GalleonsDelta);
    }

    [Fact]
    public async Task MockProvider_RejectsCallbackCarryingVotesAmount()
    {
        using var server = CreateServer(vkVotesEnabled: true);
        using var client = await SignInMiniAppAsync(server);
        var created = await client.PostAsJsonAsync("/api/payments/orders", new { packageId = "galleons_100", idempotencyKey = "mock-x", provider = "mock" });
        var order = (await created.Content.ReadFromJsonAsync<PaymentOrderResultDto>())!.Order!;

        var spoof = await client.PostAsJsonAsync("/api/payments/callback/mock", new
        {
            orderId = order.OrderId,
            providerPaymentId = order.ProviderPaymentId,
            amountMinorUnits = order.AmountMinorUnits,
            currency = order.Currency,
        });
        Assert.Equal(HttpStatusCode.OK, spoof.StatusCode);
        Assert.Equal(100L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        var store = server.Services.GetRequiredService<IPaymentStore>();
        var directSpoof = await store.CompleteOrderAsync(
            "mock",
            new VerifiedPaymentCallback(order.OrderId, order.ProviderPaymentId!, order.AmountMinorUnits, order.Currency, order.PlayerId, VotesAmount: 14));
        Assert.False(directSpoof.Success);
        Assert.Equal(PaymentErrorCode.InvalidAmount, directSpoof.ErrorCode);

        var secondOrder = (await (await client.PostAsJsonAsync("/api/payments/orders", new { packageId = "galleons_100", idempotencyKey = "mock-y", provider = "mock" })).Content.ReadFromJsonAsync<PaymentOrderResultDto>())!.Order!;
        var rejected = await store.CompleteOrderAsync(
            "mock",
            new VerifiedPaymentCallback(secondOrder.OrderId, secondOrder.ProviderPaymentId!, secondOrder.AmountMinorUnits, secondOrder.Currency, secondOrder.PlayerId, VotesAmount: 14));
        Assert.False(rejected.Success);
        Assert.Equal(PaymentErrorCode.InvalidAmount, rejected.ErrorCode);
    }

    [Fact]
    public async Task DbFailureDuringVkCallback_ReturnsContractualRetryableError2()
    {
        FaultyPaymentStore? faultyStore = null;
        using var server = CreateServer(vkVotesEnabled: true, services =>
        {
            services.AddSingleton<IPaymentStore>(sp =>
            {
                faultyStore = new FaultyPaymentStore(new InMemoryPaymentStore(sp.GetRequiredService<InMemoryEconomyDatabase>()));
                return faultyStore;
            });
        });
        var (client, order) = await CreateMiniAppOrderAsync(server, "vk-db-fault");
        Assert.NotNull(faultyStore);

        var charge = BaseParams(order.ExternalItemId!, "order_status_change", "2044594");
        charge["status"] = "chargeable";
        charge["item_price"] = "14";

        faultyStore.ThrowOnRead = true;
        await AssertVkRetryableError2Async(await PostNotificationAsync(server, charge));

        faultyStore.ThrowOnRead = false;
        faultyStore.ThrowOnComplete = true;
        await AssertVkRetryableError2Async(await PostNotificationAsync(server, charge));
        Assert.Equal(25L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        faultyStore.ThrowOnComplete = false;
        var recovered = await PostNotificationAsync(server, charge);
        using var doc = await ReadJsonAsync(recovered);
        Assert.Equal(order.AppOrderId!.Value, doc.RootElement.GetProperty("response").GetProperty("app_order_id").GetInt64());
        Assert.Equal(125L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
    }

    private static async Task AssertVkRetryableError2Async(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = await ReadJsonAsync(response);
        var error = doc.RootElement.GetProperty("error");
        Assert.Equal(2, error.GetProperty("error_code").GetInt32());
        Assert.False(error.GetProperty("critical").GetBoolean());
    }

    private sealed class FaultyPaymentStore(InMemoryPaymentStore inner) : IPaymentStore
    {
        private readonly InMemoryPaymentStore _inner = inner;

        public bool ThrowOnRead { get; set; }
        public bool ThrowOnComplete { get; set; }

        public Task<PaymentOrderResultDto> CreatePendingOrderAsync(Guid playerId, PaymentPackageDto package, string provider, string idempotencyKey, CancellationToken cancellationToken = default) =>
            _inner.CreatePendingOrderAsync(playerId, package, provider, idempotencyKey, cancellationToken);

        public Task<PaymentOrderDto?> AttachProviderPaymentIdAsync(Guid orderId, string providerPaymentId, CancellationToken cancellationToken = default) =>
            _inner.AttachProviderPaymentIdAsync(orderId, providerPaymentId, cancellationToken);

        public Task<PaymentOrderDto?> GetOrderAsync(Guid playerId, Guid orderId, CancellationToken cancellationToken = default) =>
            _inner.GetOrderAsync(playerId, orderId, cancellationToken);

        public Task<PaymentOrderDto?> GetOrderByIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
            _inner.GetOrderByIdAsync(orderId, cancellationToken);

        public Task<PaymentCallbackResultDto> CompleteOrderAsync(string provider, VerifiedPaymentCallback callback, CancellationToken cancellationToken = default) =>
            ThrowOnComplete ? throw new TimeoutException("Simulated database timeout.") : _inner.CompleteOrderAsync(provider, callback, cancellationToken);

        public Task<PaymentOrderDto?> PrepareVkVotesOrderAsync(Guid orderId, string externalItemId, string externalUserId, CancellationToken cancellationToken = default) =>
            _inner.PrepareVkVotesOrderAsync(orderId, externalItemId, externalUserId, cancellationToken);

        public Task<PaymentOrderDto?> GetOrderByExternalItemIdAsync(string provider, string externalItemId, CancellationToken cancellationToken = default) =>
            ThrowOnRead ? throw new Npgsql.PostgresException("Simulated database failure.", "ERROR", "ERROR", "08006") : _inner.GetOrderByExternalItemIdAsync(provider, externalItemId, cancellationToken);

        public Task<PaymentOrderDto?> BindVkVotesPlatformOrderAsync(Guid orderId, string providerPaymentId, string? providerItemId, bool isTestMode, CancellationToken cancellationToken = default) =>
            _inner.BindVkVotesPlatformOrderAsync(orderId, providerPaymentId, providerItemId, isTestMode, cancellationToken);

        public Task<PaymentCallbackResultDto> RefundOrderAsync(string provider, VerifiedPaymentCallback callback, CancellationToken cancellationToken = default) =>
            _inner.RefundOrderAsync(provider, callback, cancellationToken);
    }

    private static string CreateFreshLaunchQuery()
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var canonical = $"vk_app_id={TestAppId}&vk_ts={ts}&vk_user_id=494075";
        return $"vk_user_id=494075&vk_app_id={TestAppId}&vk_ts={ts}&sign={VkLaunchParamsVerifier.ComputeSign(canonical, TestLaunchSecret)}";
    }

    private static Dictionary<string, string> BaseParams(string item, string notificationType, string orderId, string userId = "494075") =>
        new()
        {
            ["app_id"] = TestAppId,
            ["date"] = "1656358147",
            ["item"] = item,
            ["item_id"] = "vk-item-" + orderId,
            ["item_price"] = "14",
            ["lang"] = "ru_RU",
            ["notification_type"] = notificationType,
            ["order_id"] = orderId,
            ["receiver_id"] = userId,
            ["user_id"] = userId,
            ["version"] = "5.199",
        };

    private static async Task<(HttpClient Client, PaymentOrderDto Order)> CreateMiniAppOrderAsync(TestServer server, string idempotencyKey)
    {
        var client = await SignInMiniAppAsync(server);
        var response = await client.PostAsJsonAsync("/api/payments/orders", new { packageId = "galleons_100", idempotencyKey, provider = "vk_votes" });
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var result = await response.Content.ReadFromJsonAsync<PaymentOrderResultDto>();
        Assert.True(result!.Success, result.Message);
        return (client, result.Order!);
    }

    private static async Task<HttpClient> SignInMiniAppAsync(TestServer server)
    {
        var client = server.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new { launchParams = CreateFreshLaunchQuery() });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = login.Headers.GetValues("Set-Cookie").First(x => x.StartsWith("hogsmeade_session=", StringComparison.Ordinal)).Split(';')[0];
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        return client;
    }

    private static async Task<HttpResponseMessage> PostNotificationAsync(
        TestServer server,
        Dictionary<string, string> parameters,
        Dictionary<string, string>? signWith = null)
    {
        var toSign = signWith ?? parameters;
        var sig = VkVotesFormParser.ComputeSignature(toSign, TestPaymentSecret);
        var all = new Dictionary<string, string>(parameters) { ["sig"] = sig };
        var body = string.Join("&", all.Select(x => $"{Uri.EscapeDataString(x.Key)}={EncodePhp(x.Value)}"));
        using var client = server.CreateClient();
        return await client.PostAsync(
            "/api/payments/callback/vk_votes",
            new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded"));
    }

    private static string EncodePhp(string value) =>
        Uri.EscapeDataString(value).Replace("%20", "+", StringComparison.Ordinal);

    private static async Task AssertVkErrorAsync(HttpResponseMessage response, int expectedCode)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = await ReadJsonAsync(response);
        var error = doc.RootElement.GetProperty("error");
        Assert.Equal(expectedCode, error.GetProperty("error_code").GetInt32());
        Assert.True(error.GetProperty("critical").GetBoolean());
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    private static TestServer CreateServer(bool vkVotesEnabled, Action<IServiceCollection>? configureServices = null)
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
                    ["VkVotes:Enabled"] = vkVotesEnabled ? "true" : "false",
                    ["VkVotes:AppId"] = TestAppId,
                    ["VkVotes:Secret"] = TestPaymentSecret,
                    ["VkVotes:ItemPhotoUrl"] = "https://game.example.com/img/galleons.png",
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
}
