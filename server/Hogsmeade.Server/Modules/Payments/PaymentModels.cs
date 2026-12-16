using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence.Entities;

namespace Hogsmeade.Server.Modules.Payments;

public enum PaymentErrorCode
{
    None = 0,
    InvalidPayload = 1,
    IdempotencyConflict = 2,
    OrderNotFound = 3,
    ProviderNotConfigured = 4,
    ProviderUnsupported = 5,
    ProviderMismatch = 6,
    InvalidAmount = 7,
    InvalidUser = 8,
    InvalidProviderPaymentId = 9,
    OrderNotPayable = 10,
    Overflow = 11,
    ProviderRestricted = 12,
    ProviderUnavailable = 13,
}

public sealed record PaymentPackageDto(
    string PackageId,
    string Title,
    string Description,
    long GalleonsAmount,
    long AmountMinorUnits,
    string Currency,
    long? VotesAmount = null);

public sealed record CreatePaymentOrderRequestDto(
    string PackageId,
    string IdempotencyKey,
    string? Provider = null);

public sealed record PaymentOrderDto(
    Guid OrderId,
    Guid PlayerId,
    string? PackageId,
    string Provider,
    PaymentOrderStatus Status,
    long GalleonsAmount,
    long AmountMinorUnits,
    string Currency,
    string? ProviderPaymentId,
    string? ConfirmationUrl,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    bool IsReplay = false,
    long? VotesAmount = null,
    long? AppOrderId = null,
    string? ExternalItemId = null,
    bool IsTestMode = false,
    string? ExternalUserId = null);

public sealed record PaymentOrderResultDto(
    bool Success,
    PaymentErrorCode ErrorCode,
    PaymentOrderDto? Order,
    string? Message = null);

public sealed record VerifiedPaymentCallback(
    Guid OrderId,
    string ProviderPaymentId,
    long AmountMinorUnits,
    string Currency,
    Guid? PlayerId = null,
    long? VotesAmount = null,
    bool IsTestMode = false,
    string? ExternalUserId = null,
    string? ProviderItemId = null);

public sealed record PaymentCallbackResultDto(
    bool Success,
    PaymentErrorCode ErrorCode,
    Guid? OrderId,
    PaymentOrderStatus? Status,
    WalletDto? Wallet,
    bool AlreadyProcessed,
    string? Message = null);
