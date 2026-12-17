using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Notifications;
using Hogsmeade.Server.Modules.Payments;
using Hogsmeade.Server.Modules.Payments.Providers;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.Notifications;

public sealed class VkNotificationTests
{
    private const string TestAccessToken = "vk-test-access-token-9f8e7d6c5b4a";

    [Fact]
    public async Task Queue_WhenCapacityExceeded_DropsOldestAndKeepsLastTwoMessages()
    {
        var queue = new VkNotificationQueue(Options.Create(new VkNotifyOptions { QueueCapacity = 2 }));

        Assert.True(queue.Enqueue("first"));
        Assert.True(queue.Enqueue("second"));
        Assert.True(queue.Enqueue("third"));
        Assert.Equal(2, queue.PendingCount);

        var messages = await ReadMessagesAsync(queue, expectedCount: 2);

        Assert.Equal(["second", "third"], messages.Select(x => x.Text).ToArray());
        Assert.All(messages, x => Assert.InRange(x.RandomId, 1, int.MaxValue - 1));
    }

    [Fact]
    public async Task Queue_EnqueueBlankOrWhitespace_ReturnsFalseWithoutEnqueuing()
    {
        var queue = new VkNotificationQueue(Options.Create(new VkNotifyOptions { QueueCapacity = 5 }));

        Assert.False(queue.Enqueue(""));
        Assert.False(queue.Enqueue("  "));
        Assert.False(queue.Enqueue("\t\r\n"));
        Assert.Equal(0, queue.PendingCount);

        Assert.True(queue.Enqueue("valid"));
        var message = Assert.Single(await ReadMessagesAsync(queue, expectedCount: 1));
        Assert.True(message.RandomId > 0);
    }

    [Fact]
    public async Task Queue_CapacityBelowOne_IsClampedToOne()
    {
        var queue = new VkNotificationQueue(Options.Create(new VkNotifyOptions { QueueCapacity = 0 }));

        Assert.True(queue.Enqueue("first"));
        Assert.True(queue.Enqueue("second"));

        var message = Assert.Single(await ReadMessagesAsync(queue, expectedCount: 1));
        Assert.Equal("second", message.Text);
    }

    [Fact]
    public async Task Dispatcher_TransientFailureThenSuccess_RetriesWithSameRandomId()
    {
        var sender = new FakeVkMessageSender();
        sender.EnqueueException(new VkMessageException("provider_unavailable", "x", isTransient: true));
        sender.EnqueueSuccess();
        var dispatcher = CreateDispatcher(sender, maxAttempts: 3);

        await dispatcher.DispatchWithRetriesAsync(new VkNotificationMessage("text", 42), CancellationToken.None);

        Assert.Equal(2, sender.Calls.Count);
        Assert.All(sender.Calls, call =>
        {
            Assert.Equal("text", call.Text);
            Assert.Equal(42, call.RandomId);
        });
    }

    [Fact]
    public async Task Dispatcher_PermanentFailure_DoesNotRetry()
    {
        var sender = new FakeVkMessageSender();
        sender.EnqueueException(new VkMessageException("vk_error_901", "x", isTransient: false));
        var dispatcher = CreateDispatcher(sender, maxAttempts: 3);

        await dispatcher.DispatchWithRetriesAsync(new VkNotificationMessage("text", 42), CancellationToken.None);

        var call = Assert.Single(sender.Calls);
        Assert.Equal(42, call.RandomId);
    }

    [Fact]
    public async Task Dispatcher_AlwaysTransient_StopsAfterConfiguredMaxAttempts()
    {
        var sender = new FakeVkMessageSender();
        for (var i = 0; i < 5; i++)
        {
            sender.EnqueueException(new VkMessageException("provider_error", "x", isTransient: true));
        }

        var dispatcher = CreateDispatcher(sender, maxAttempts: 3);

        await dispatcher.DispatchWithRetriesAsync(new VkNotificationMessage("text", 42), CancellationToken.None);

        Assert.Equal(3, sender.Calls.Count);
        Assert.All(sender.Calls, call => Assert.Equal(42, call.RandomId));
    }

    [Fact]
    public async Task Dispatcher_UnexpectedException_DoesNotThrow()
    {
        var sender = new FakeVkMessageSender();
        sender.EnqueueException(new InvalidOperationException("unexpected failure"));
        var dispatcher = CreateDispatcher(sender, maxAttempts: 3);

        await dispatcher.DispatchWithRetriesAsync(new VkNotificationMessage("text", 42), CancellationToken.None);

        Assert.Single(sender.Calls);
    }

    [Theory]
    [InlineData(false, TestAccessToken, 12345L)]
    [InlineData(true, "", 12345L)]
    [InlineData(true, TestAccessToken, 0L)]
    public void Notifier_NotConfigured_DoesNotEnqueueAnything(bool enabled, string? accessToken, long peerId)
    {
        var options = Options.Create(new VkNotifyOptions
        {
            Enabled = enabled,
            AccessToken = accessToken,
            PeerId = peerId,
        });
        var queue = new VkNotificationQueue(options);
        var notifier = new VkGameEventNotifier(queue, options);
        var payment = new PaymentEventNotification(Guid.NewGuid(), "mock", 100, 9_900, "RUB", "100 Galleons");

        notifier.PaymentCompleted(payment);
        notifier.PaymentRefunded(payment);
        notifier.NotifyText("Произвольный текст");

        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public async Task Notifier_PaymentCompleted_EnqueuesFormattedPaymentMessage()
    {
        var options = Options.Create(CreateConfiguredOptions());
        var queue = new VkNotificationQueue(options);
        var notifier = new VkGameEventNotifier(queue, options);
        var orderId = Guid.NewGuid();
        var payment = new PaymentEventNotification(orderId, "mock", 100, 9_900, "RUB", "100 Galleons");

        notifier.PaymentCompleted(payment);

        var message = Assert.Single(await ReadMessagesAsync(queue, expectedCount: 1));
        Assert.Contains("Новая оплата", message.Text, StringComparison.Ordinal);
        Assert.Contains("Пакет: 100 Galleons", message.Text, StringComparison.Ordinal);
        Assert.Contains("Галлеоны: +100", message.Text, StringComparison.Ordinal);
        Assert.Contains("Сумма: 99 RUB", message.Text, StringComparison.Ordinal);
        Assert.Contains("Провайдер: mock", message.Text, StringComparison.Ordinal);
        Assert.Contains($"Заказ: {orderId:D}", message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("(тест)", message.Text, StringComparison.Ordinal);
        Assert.True(message.RandomId > 0);
    }

    [Fact]
    public async Task Notifier_PaymentRefunded_EnqueuesNegativeGalleons()
    {
        var options = Options.Create(CreateConfiguredOptions());
        var queue = new VkNotificationQueue(options);
        var notifier = new VkGameEventNotifier(queue, options);
        var orderId = Guid.NewGuid();
        var payment = new PaymentEventNotification(orderId, "vk_votes", 100, 9_900, "RUB", "100 Galleons");

        notifier.PaymentRefunded(payment);

        var message = Assert.Single(await ReadMessagesAsync(queue, expectedCount: 1));
        Assert.Contains("Возврат платежа", message.Text, StringComparison.Ordinal);
        Assert.Contains("Галлеоны: -100", message.Text, StringComparison.Ordinal);
        Assert.Contains("Сумма: 99 RUB", message.Text, StringComparison.Ordinal);
        Assert.Contains("Провайдер: vk_votes", message.Text, StringComparison.Ordinal);
        Assert.Contains($"Заказ: {orderId:D}", message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Notifier_TestModePayment_AddsTestSuffixToHeader()
    {
        var options = Options.Create(CreateConfiguredOptions());
        var queue = new VkNotificationQueue(options);
        var notifier = new VkGameEventNotifier(queue, options);
        var payment = new PaymentEventNotification(Guid.NewGuid(), "vk_votes", 100, 9_900, "RUB", IsTestMode: true);

        notifier.PaymentCompleted(payment);
        notifier.PaymentRefunded(payment);

        var messages = await ReadMessagesAsync(queue, expectedCount: 2);
        Assert.StartsWith("💰 Новая оплата (тест)\n", messages[0].Text, StringComparison.Ordinal);
        Assert.StartsWith("↩️ Возврат платежа (тест)\n", messages[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Notifier_NotifyText_EnqueuesRawText()
    {
        var options = Options.Create(CreateConfiguredOptions());
        var queue = new VkNotificationQueue(options);
        var notifier = new VkGameEventNotifier(queue, options);

        notifier.NotifyText("Произвольное сообщение для админов");

        var message = Assert.Single(await ReadMessagesAsync(queue, expectedCount: 1));
        Assert.Equal("Произвольное сообщение для админов", message.Text);
    }

    [Theory]
    [InlineData(9_900L, "99")]
    [InlineData(9_950L, "99.5")]
    [InlineData(9_905L, "99.05")]
    public void Notifier_FormatPayment_FormatsAmountInvariantAndOmitsMissingPackage(long amountMinorUnits, string expectedAmount)
    {
        var orderId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var payment = new PaymentEventNotification(orderId, "mock", 300, amountMinorUnits, "RUB");

        var text = VkGameEventNotifier.FormatPayment("💰 Новая оплата", isRefund: false, payment);

        Assert.Equal(
            $"💰 Новая оплата\nГаллеоны: +300\nСумма: {expectedAmount} RUB\nПровайдер: mock\nЗаказ: {orderId:D}",
            text);
    }

    [Fact]
    public async Task PaymentService_CompletionAndRefund_NotifyOnlyOnFirstTransition()
    {
        var notifier = new RecordingGameEventNotifier();
        var (payments, _) = CreatePaymentServices(new[] { notifier });
        var playerId = Guid.NewGuid();
        var order = (await payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_100", "order-notify-1"))).Order!;
        var callback = new VerifiedPaymentCallback(order.OrderId, order.ProviderPaymentId!, order.AmountMinorUnits, order.Currency, playerId);

        var completed = await payments.ProcessVerifiedCallbackAsync("mock", callback);

        Assert.True(completed.Success);
        Assert.False(completed.AlreadyProcessed);
        var completedEvent = Assert.Single(notifier.Completed);
        Assert.Equal(order.OrderId, completedEvent.OrderId);
        Assert.Equal("mock", completedEvent.Provider);
        Assert.Equal(100L, completedEvent.GalleonsAmount);
        Assert.Equal(9_900L, completedEvent.AmountMinorUnits);
        Assert.Equal("RUB", completedEvent.Currency);
        Assert.Empty(notifier.Refunded);

        var replayedCompletion = await payments.ProcessVerifiedCallbackAsync("mock", callback);

        Assert.True(replayedCompletion.Success);
        Assert.True(replayedCompletion.AlreadyProcessed);
        Assert.Single(notifier.Completed);
        Assert.Empty(notifier.Refunded);

        var refunded = await payments.ProcessRefundAsync("mock", callback);

        Assert.True(refunded.Success);
        Assert.False(refunded.AlreadyProcessed);
        var refundedEvent = Assert.Single(notifier.Refunded);
        Assert.Equal(order.OrderId, refundedEvent.OrderId);
        Assert.Equal("mock", refundedEvent.Provider);
        Assert.Equal(100L, refundedEvent.GalleonsAmount);
        Assert.Single(notifier.Completed);

        var replayedRefund = await payments.ProcessRefundAsync("mock", callback);

        Assert.True(replayedRefund.Success);
        Assert.True(replayedRefund.AlreadyProcessed);
        Assert.Single(notifier.Refunded);
        Assert.Single(notifier.Completed);
    }

    [Fact]
    public async Task PaymentService_ThrowingNotifier_DoesNotFailCompletionOrRefund()
    {
        var (payments, economy) = CreatePaymentServices(new[] { new ThrowingGameEventNotifier() });
        var playerId = Guid.NewGuid();
        var order = (await payments.CreateOrderAsync(playerId, new CreatePaymentOrderRequestDto("galleons_100", "order-throwing-notifier"))).Order!;
        var callback = new VerifiedPaymentCallback(order.OrderId, order.ProviderPaymentId!, order.AmountMinorUnits, order.Currency, playerId);

        var completed = await payments.ProcessVerifiedCallbackAsync("mock", callback);

        Assert.True(completed.Success);
        Assert.False(completed.AlreadyProcessed);
        Assert.Equal(100L, (await economy.GetWalletAsync(playerId)).Galleons);

        var refunded = await payments.ProcessRefundAsync("mock", callback);

        Assert.True(refunded.Success);
        Assert.False(refunded.AlreadyProcessed);
        Assert.Equal(0L, (await economy.GetWalletAsync(playerId)).Galleons);
    }

    private static VkNotifyOptions CreateConfiguredOptions() => new()
    {
        Enabled = true,
        AccessToken = TestAccessToken,
        PeerId = 2_000_000_001,
        RetryDelayMilliseconds = 0,
    };

    private static VkNotificationDispatcher CreateDispatcher(FakeVkMessageSender sender, int maxAttempts)
    {
        var options = Options.Create(new VkNotifyOptions
        {
            MaxAttempts = maxAttempts,
            RetryDelayMilliseconds = 0,
        });
        var queue = new VkNotificationQueue(options);
        return new VkNotificationDispatcher(queue, sender, options);
    }

    private static async Task<List<VkNotificationMessage>> ReadMessagesAsync(VkNotificationQueue queue, int expectedCount)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var messages = new List<VkNotificationMessage>(expectedCount);
        try
        {
            await foreach (var message in queue.ReadAllAsync(cts.Token))
            {
                messages.Add(message);
                if (messages.Count == expectedCount)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Asserted below with the actual number of read messages.
        }

        Assert.Equal(expectedCount, messages.Count);
        Assert.Equal(0, queue.PendingCount);
        return messages;
    }

    private static (PaymentService Payments, EconomyService Economy) CreatePaymentServices(
        IEnumerable<IGameEventNotifier>? notifiers = null)
    {
        var db = new InMemoryEconomyDatabase();
        var economy = new EconomyService(new InMemoryEconomyStore(db), new ServerShopCatalog());
        var services = new ServiceCollection();
        services.AddSingleton<IVkVotesCallbackVerifier>(new StubVkVerifier());
        var providerServices = services.BuildServiceProvider();

        var env = new StubHostEnvironment("Development");
        var mockProvider = new MockPaymentProvider(env, Options.Create(new PaymentsOptions { MockEnabled = true }));
        var vkProvider = new VkVotesPaymentProvider(Options.Create(new VkVotesOptions()), providerServices);
        var resolver = new PaymentProviderResolver([mockProvider, vkProvider]);
        var payments = new PaymentService(
            new InMemoryPaymentStore(db),
            new ServerPaymentCatalog(),
            resolver,
            notifiers: notifiers);
        return (payments, economy);
    }

    private sealed class FakeVkMessageSender : IVkMessageSender
    {
        private readonly Queue<Exception?> _results = new();

        public List<(string Text, int RandomId)> Calls { get; } = [];

        public void EnqueueException(Exception exception) => _results.Enqueue(exception);

        public void EnqueueSuccess() => _results.Enqueue(null);

        public Task<long> SendMessageAsync(string text, int randomId, CancellationToken cancellationToken = default)
        {
            Calls.Add((text, randomId));
            var error = _results.Count > 0 ? _results.Dequeue() : null;
            return error is null ? Task.FromResult(1L) : Task.FromException<long>(error);
        }
    }

    private sealed class RecordingGameEventNotifier : IGameEventNotifier
    {
        public List<PaymentEventNotification> Completed { get; } = [];
        public List<PaymentEventNotification> Refunded { get; } = [];

        public void PaymentCompleted(PaymentEventNotification payment) => Completed.Add(payment);

        public void PaymentRefunded(PaymentEventNotification payment) => Refunded.Add(payment);

        public void NotifyText(string text)
        {
        }
    }

    private sealed class ThrowingGameEventNotifier : IGameEventNotifier
    {
        public void PaymentCompleted(PaymentEventNotification payment) =>
            throw new InvalidOperationException("Notifier failure on completion.");

        public void PaymentRefunded(PaymentEventNotification payment) =>
            throw new InvalidOperationException("Notifier failure on refund.");

        public void NotifyText(string text) =>
            throw new InvalidOperationException("Notifier failure on text.");
    }

    private sealed class StubVkVerifier : IVkVotesCallbackVerifier
    {
        public Task<VkVotesVerificationResult> VerifyAsync(HttpContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new VkVotesVerificationResult(false, ErrorMessage: "Not configured"));
    }

    private sealed class StubHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
