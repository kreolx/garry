using Hogsmeade.Server.Modules.Payments;

namespace Hogsmeade.Server.Persistence.Stores;

public interface IPaymentStore
{
    Task<PaymentOrderResultDto> CreatePendingOrderAsync(
        Guid playerId,
        PaymentPackageDto package,
        string provider,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<PaymentOrderDto?> AttachProviderPaymentIdAsync(
        Guid orderId,
        string providerPaymentId,
        CancellationToken cancellationToken = default);

    Task<PaymentOrderDto?> SetConfirmationUrlAsync(
        Guid orderId,
        string confirmationUrl,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<PaymentOrderDto?>(null);

    Task<PaymentOrderDto?> GetOrderAsync(Guid playerId, Guid orderId, CancellationToken cancellationToken = default);

    Task<PaymentOrderDto?> GetOrderByIdAsync(Guid orderId, CancellationToken cancellationToken = default);

    Task<PaymentCallbackResultDto> CompleteOrderAsync(
        string provider,
        VerifiedPaymentCallback callback,
        CancellationToken cancellationToken = default);

    Task<PaymentOrderDto?> PrepareVkVotesOrderAsync(
        Guid orderId,
        string externalItemId,
        string externalUserId,
        CancellationToken cancellationToken = default);

    Task<PaymentOrderDto?> GetOrderByExternalItemIdAsync(
        string provider,
        string externalItemId,
        CancellationToken cancellationToken = default);

    Task<PaymentOrderDto?> BindVkVotesPlatformOrderAsync(
        Guid orderId,
        string providerPaymentId,
        string? providerItemId,
        bool isTestMode,
        CancellationToken cancellationToken = default);

    Task<PaymentCallbackResultDto> RefundOrderAsync(
        string provider,
        VerifiedPaymentCallback callback,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PaymentOrderDto>> ListPendingOrdersAsync(
        string provider,
        DateTimeOffset olderThanUtc,
        int limit,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PaymentOrderDto>>([]);
}
