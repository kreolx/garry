using System.Data.Common;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Notifications;
using Hogsmeade.Server.Modules.Payments.Providers;
using Hogsmeade.Server.Persistence.Entities;
using Hogsmeade.Server.Persistence.Stores;

namespace Hogsmeade.Server.Modules.Payments;

public interface IPaymentService
{
    IReadOnlyList<PaymentPackageDto> GetPackages();

    Task<PaymentOrderResultDto> CreateOrderAsync(Guid playerId, CreatePaymentOrderRequestDto request, CancellationToken cancellationToken = default);

    Task<PaymentOrderDto?> GetOrderAsync(Guid playerId, Guid orderId, CancellationToken cancellationToken = default);

    Task<PaymentCallbackResultDto> HandleCallbackAsync(string provider, HttpContext context, CancellationToken cancellationToken = default);

    Task<PaymentCallbackResultDto> ProcessVerifiedCallbackAsync(string provider, VerifiedPaymentCallback callback, CancellationToken cancellationToken = default);

    Task<PaymentCallbackResultDto> ProcessRefundAsync(string provider, VerifiedPaymentCallback callback, CancellationToken cancellationToken = default);

    Task<int> ReconcilePendingOrdersAsync(CancellationToken cancellationToken = default);
}

public sealed class PaymentService(
    IPaymentStore store,
    IPaymentCatalog catalog,
    IPaymentProviderResolver providers,
    ILogger<PaymentService>? logger = null,
    IEnumerable<IGameEventNotifier>? notifiers = null) : IPaymentService
{
    private readonly IGameEventNotifier[] _notifiers = notifiers?.ToArray() ?? [];

    public IReadOnlyList<PaymentPackageDto> GetPackages() => catalog.Packages;

    public async Task<PaymentOrderResultDto> CreateOrderAsync(
        Guid playerId,
        CreatePaymentOrderRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new PaymentOrderResultDto(false, PaymentErrorCode.InvalidUser, null, "Игрок не авторизован.");
        }

        if (!EconomyValidation.IsValidIdempotencyKey(request.IdempotencyKey))
        {
            return new PaymentOrderResultDto(false, PaymentErrorCode.InvalidPayload, null, "Требуется корректный ключ идемпотентности (1..128 печатных символов).");
        }

        if (!catalog.TryGet(request.PackageId, out var package))
        {
            return new PaymentOrderResultDto(false, PaymentErrorCode.InvalidPayload, null, "Платёжный пакет не найден.");
        }

        var provider = providers.Find(request.Provider);
        if (provider is null)
        {
            return new PaymentOrderResultDto(false, PaymentErrorCode.ProviderNotConfigured, null, $"Неизвестный платёжный провайдер '{request.Provider}'.");
        }

        if (!provider.IsEnabled)
        {
            return new PaymentOrderResultDto(false, PaymentErrorCode.ProviderNotConfigured, null, $"Платёжный провайдер '{provider.Name}' не настроен или отключён.");
        }

        var createResult = await store.CreatePendingOrderAsync(playerId, package, provider.Name, request.IdempotencyKey, cancellationToken);
        if (!createResult.Success || createResult.Order is null)
        {
            return createResult;
        }

        var order = createResult.Order;
        if (order.Status != PaymentOrderStatus.Pending)
        {
            return new PaymentOrderResultDto(true, PaymentErrorCode.None, Enrich(order, package), "Платёжный заказ уже обработан.");
        }

        if (order.ProviderPaymentId is not null)
        {
            return new PaymentOrderResultDto(true, PaymentErrorCode.None, Enrich(order, package) with { IsReplay = true });
        }

        var entity = new PaymentOrder
        {
            Id = order.OrderId,
            PlayerId = order.PlayerId,
            Provider = order.Provider,
            IdempotencyKey = request.IdempotencyKey,
            GalleonsAmount = order.GalleonsAmount,
            AmountMinorUnits = order.AmountMinorUnits,
            Currency = order.Currency,
            VotesAmount = order.VotesAmount,
            AppOrderId = order.AppOrderId,
            ExternalItemId = order.ExternalItemId,
            IsTestMode = order.IsTestMode ? true : null,
            Status = order.Status,
            CreatedAtUtc = order.CreatedAtUtc,
        };

        var providerResult = await provider.CreateOrderAsync(entity, package, cancellationToken);
        if (providerResult.Status != PaymentProviderStatus.Available
            || (!providerResult.AwaitsPlatformPaymentId && string.IsNullOrWhiteSpace(providerResult.ProviderPaymentId)))
        {
            var error = providerResult.Status switch
            {
                PaymentProviderStatus.NotConfigured => PaymentErrorCode.ProviderNotConfigured,
                PaymentProviderStatus.Unsupported => PaymentErrorCode.ProviderUnsupported,
                PaymentProviderStatus.InvalidRequest => PaymentErrorCode.ProviderUnavailable,
                _ => PaymentErrorCode.InvalidPayload,
            };
            return new PaymentOrderResultDto(false, error, Enrich(order, package), providerResult.Message);
        }

        if (providerResult.AwaitsPlatformPaymentId)
        {
            var refreshed = await store.GetOrderAsync(playerId, order.OrderId, cancellationToken) ?? order;
            return new PaymentOrderResultDto(
                true,
                PaymentErrorCode.None,
                Enrich(refreshed, package, providerResult.ConfirmationUrl, createResult.Order.IsReplay));
        }

        var attached = await store.AttachProviderPaymentIdAsync(order.OrderId, providerResult.ProviderPaymentId!, cancellationToken);
        if (attached is null)
        {
            return new PaymentOrderResultDto(false, PaymentErrorCode.InvalidProviderPaymentId, null, "Идентификатор платежа провайдера уже привязан к другому заказу.");
        }

        var persisted = attached;
        if (!string.IsNullOrWhiteSpace(providerResult.ConfirmationUrl))
        {
            persisted = await store.SetConfirmationUrlAsync(order.OrderId, providerResult.ConfirmationUrl, cancellationToken) ?? attached;
        }

        return new PaymentOrderResultDto(true, PaymentErrorCode.None, Enrich(persisted, package, providerResult.ConfirmationUrl, createResult.Order.IsReplay));
    }

    public async Task<PaymentOrderDto?> GetOrderAsync(Guid playerId, Guid orderId, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty || orderId == Guid.Empty)
        {
            return null;
        }

        var order = await store.GetOrderAsync(playerId, orderId, cancellationToken);
        if (order is null)
        {
            return null;
        }

        if (order.Status == PaymentOrderStatus.Pending && !string.IsNullOrWhiteSpace(order.ProviderPaymentId))
        {
            _ = await TryReconcilePendingOrderAsync(order, cancellationToken);
            order = await store.GetOrderAsync(playerId, orderId, cancellationToken) ?? order;
        }

        return Enrich(order);
    }

    public async Task<int> ReconcilePendingOrdersAsync(CancellationToken cancellationToken = default)
    {
        var provider = providers.Find(YooKassaPaymentProvider.ProviderName);
        if (provider is null || !provider.IsEnabled)
        {
            return 0;
        }

        var olderThanUtc = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(30);
        var orders = await store.ListPendingOrdersAsync(provider.Name, olderThanUtc, 100, cancellationToken);
        var completed = 0;
        var failed = 0;
        foreach (var order in orders)
        {
            try
            {
                if (await TryReconcilePendingOrderAsync(order, cancellationToken))
                {
                    completed++;
                }
            }
            catch (Exception ex) when (ex is DbException or TimeoutException or HttpRequestException
                || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                failed++;
                logger?.LogWarning(
                    ex,
                    "Failed to reconcile pending payment order {OrderId} during background reconciliation.",
                    order.OrderId);
            }
        }

        if (completed > 0)
        {
            logger?.LogInformation(
                "Background payment reconciliation completed {Completed} of {Total} pending orders.",
                completed,
                orders.Count);
        }

        if (failed > 0)
        {
            logger?.LogWarning(
                "Background payment reconciliation failed for {Failed} of {Total} pending orders.",
                failed,
                orders.Count);
        }

        return completed;
    }

    private async Task<bool> TryReconcilePendingOrderAsync(PaymentOrderDto order, CancellationToken cancellationToken)
    {
        var provider = providers.Find(order.Provider);
        if (provider is null || !provider.IsEnabled)
        {
            return false;
        }

        VerifiedPaymentCallback? callback;
        try
        {
            callback = await provider.GetVerifiedCompletionAsync(order, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger?.LogWarning(
                ex,
                "Failed to reconcile pending payment order {OrderId} via provider {Provider}; returning stored state.",
                order.OrderId,
                provider.Name);
            return false;
        }

        if (callback is null)
        {
            return false;
        }

        var result = await ProcessVerifiedCallbackAsync(provider.Name, callback, cancellationToken);
        if (result is null || !result.Success)
        {
            logger?.LogWarning(
                "Reconciliation of payment order {OrderId} via provider {Provider} did not complete: {ErrorCode} {Message}",
                order.OrderId,
                provider.Name,
                result?.ErrorCode,
                result?.Message);
            return false;
        }

        logger?.LogInformation(
            "Reconciled pending payment order {OrderId} via provider {Provider} with payment {ProviderPaymentId}.",
            order.OrderId,
            provider.Name,
            callback.ProviderPaymentId);
        return true;
    }

    public async Task<PaymentCallbackResultDto> HandleCallbackAsync(
        string providerName,
        HttpContext context,
        CancellationToken cancellationToken = default)
    {
        var provider = providers.Find(providerName);
        if (provider is null || !string.Equals(provider.Name, providerName, StringComparison.OrdinalIgnoreCase))
        {
            return new PaymentCallbackResultDto(false, PaymentErrorCode.ProviderNotConfigured, null, null, null, false, $"Неизвестный платёжный провайдер '{providerName}'.");
        }

        var verification = await provider.VerifyCallbackAsync(context, cancellationToken);
        if (verification.Status != PaymentProviderStatus.Available || verification.Callback is null)
        {
            var error = verification.Status switch
            {
                PaymentProviderStatus.NotConfigured => PaymentErrorCode.ProviderNotConfigured,
                PaymentProviderStatus.Unsupported => PaymentErrorCode.ProviderUnsupported,
                _ => PaymentErrorCode.InvalidPayload,
            };
            return new PaymentCallbackResultDto(false, error, null, null, null, false, verification.Message);
        }

        return await ProcessVerifiedCallbackAsync(provider.Name, verification.Callback, cancellationToken);
    }

    public async Task<PaymentCallbackResultDto> ProcessVerifiedCallbackAsync(
        string provider,
        VerifiedPaymentCallback callback,
        CancellationToken cancellationToken = default)
    {
        if (callback.OrderId == Guid.Empty
            || string.IsNullOrWhiteSpace(callback.ProviderPaymentId)
            || callback.AmountMinorUnits <= 0
            || string.IsNullOrWhiteSpace(callback.Currency))
        {
            return new PaymentCallbackResultDto(
                false,
                PaymentErrorCode.InvalidPayload,
                callback.OrderId == Guid.Empty ? null : callback.OrderId,
                null,
                null,
                false,
                "Для callback требуются корректные orderId, providerPaymentId, положительный amountMinorUnits и currency.");
        }

        var result = await store.CompleteOrderAsync(provider, callback, cancellationToken);
        if (result.Success && !result.AlreadyProcessed && result.OrderId is { } orderId)
        {
            await NotifyPaymentAsync(false, provider, orderId, callback, cancellationToken);
        }

        return result;
    }

    public async Task<PaymentCallbackResultDto> ProcessRefundAsync(
        string provider,
        VerifiedPaymentCallback callback,
        CancellationToken cancellationToken = default)
    {
        if (callback.OrderId == Guid.Empty || string.IsNullOrWhiteSpace(callback.ProviderPaymentId))
        {
            return new PaymentCallbackResultDto(
                false,
                PaymentErrorCode.InvalidPayload,
                callback.OrderId == Guid.Empty ? null : callback.OrderId,
                null,
                null,
                false,
                "Для возврата требуются корректные orderId и providerPaymentId.");
        }

        var result = await store.RefundOrderAsync(provider, callback, cancellationToken);
        if (result.Success && !result.AlreadyProcessed && result.OrderId is { } orderId)
        {
            await NotifyPaymentAsync(true, provider, orderId, callback, cancellationToken);
        }

        return result;
    }

    private async Task NotifyPaymentAsync(
        bool isRefund,
        string provider,
        Guid orderId,
        VerifiedPaymentCallback callback,
        CancellationToken cancellationToken)
    {
        if (_notifiers.Length == 0)
        {
            return;
        }

        PaymentOrderDto? order = null;
        try
        {
            order = await store.GetOrderByIdAsync(orderId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to load payment order {OrderId} for notification.", orderId);
            order = null;
        }

        var galleonsAmount = order?.GalleonsAmount ?? 0;
        var amountMinorUnits = order?.AmountMinorUnits ?? callback.AmountMinorUnits;
        var currency = order?.Currency ?? callback.Currency;

        string? packageTitle = null;
        if (order is not null && catalog.TryGet(order.PackageId, out var package))
        {
            packageTitle = package.Title;
        }

        if (packageTitle is null && galleonsAmount > 0)
        {
            var packageId = catalog.FindPackageId(galleonsAmount, amountMinorUnits, currency);
            if (catalog.TryGet(packageId, out var fallbackPackage))
            {
                packageTitle = fallbackPackage.Title;
            }
        }

        var notification = new PaymentEventNotification(
            orderId,
            order?.Provider ?? provider,
            galleonsAmount,
            amountMinorUnits,
            currency,
            packageTitle,
            callback.IsTestMode || order?.IsTestMode == true);

        foreach (var notifier in _notifiers)
        {
            try
            {
                if (isRefund)
                {
                    notifier.PaymentRefunded(notification);
                }
                else
                {
                    notifier.PaymentCompleted(notification);
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Payment notification failed for order {OrderId}.", orderId);
            }
        }
    }

    private PaymentOrderDto Enrich(
        PaymentOrderDto order,
        PaymentPackageDto? package = null,
        string? confirmationUrl = null,
        bool? isReplay = null)
    {
        var packageId = package?.PackageId ?? catalog.FindPackageId(order.GalleonsAmount, order.AmountMinorUnits, order.Currency);
        var url = confirmationUrl ?? order.ConfirmationUrl;
        if (url is null && order.Status == PaymentOrderStatus.Pending && string.Equals(order.Provider, MockPaymentProvider.ProviderName, StringComparison.Ordinal))
        {
            var mock = providers.Find(MockPaymentProvider.ProviderName);
            if (mock?.IsEnabled == true)
            {
                url = $"/api/payments/orders/{order.OrderId:D}/mock-callback";
            }
        }

        return order with
        {
            PackageId = packageId,
            ConfirmationUrl = url,
            IsReplay = isReplay ?? order.IsReplay,
        };
    }
}
