using Hogsmeade.Server.Modules.Payments;
using Hogsmeade.Server.Modules.Payments.Providers;
using Hogsmeade.Server.Persistence.Entities;

namespace Hogsmeade.Server.Persistence.Stores;

internal static class PaymentDomain
{
    public static PaymentOrderDto ToDto(
        PaymentOrder order,
        string? packageId = null,
        string? confirmationUrl = null,
        bool isReplay = false) =>
        new(
            order.Id,
            order.PlayerId,
            packageId,
            order.Provider,
            order.Status,
            order.GalleonsAmount,
            order.AmountMinorUnits,
            order.Currency,
            order.ProviderPaymentId,
            confirmationUrl ?? order.ConfirmationUrl,
            order.CreatedAtUtc,
            order.CompletedAtUtc,
            isReplay,
            order.VotesAmount,
            order.AppOrderId,
            order.ExternalItemId,
            order.IsTestMode ?? false,
            order.ExternalUserId);

    public static PaymentErrorCode ValidateCallback(
        PaymentOrder order,
        string provider,
        VerifiedPaymentCallback callback)
    {
        if (!string.Equals(order.Provider, provider, StringComparison.Ordinal))
        {
            return PaymentErrorCode.ProviderMismatch;
        }

        if (callback.PlayerId is { } expectedPlayerId && expectedPlayerId != order.PlayerId)
        {
            return PaymentErrorCode.InvalidUser;
        }

        if (callback.AmountMinorUnits != order.AmountMinorUnits
            || !string.Equals(callback.Currency, order.Currency, StringComparison.OrdinalIgnoreCase))
        {
            return PaymentErrorCode.InvalidAmount;
        }

        if (string.Equals(provider, VkVotesPaymentProvider.ProviderName, StringComparison.Ordinal))
        {
            if (order.VotesAmount is not > 0 || callback.VotesAmount != order.VotesAmount)
            {
                return PaymentErrorCode.InvalidAmount;
            }

            if (order.IsTestMode.HasValue && order.IsTestMode.Value != callback.IsTestMode)
            {
                return PaymentErrorCode.InvalidAmount;
            }

            if (string.IsNullOrWhiteSpace(order.ExternalUserId)
                || !string.Equals(callback.ExternalUserId, order.ExternalUserId, StringComparison.Ordinal))
            {
                return PaymentErrorCode.InvalidUser;
            }
        }
        else if (callback.VotesAmount is not null)
        {
            return PaymentErrorCode.InvalidAmount;
        }

        if (string.IsNullOrWhiteSpace(callback.ProviderPaymentId)
            || callback.ProviderPaymentId.Length > 128
            || callback.ProviderPaymentId.Any(char.IsControl))
        {
            return PaymentErrorCode.InvalidProviderPaymentId;
        }

        if (order.ProviderPaymentId is { } attachedId
            && !string.Equals(attachedId, callback.ProviderPaymentId, StringComparison.Ordinal))
        {
            return PaymentErrorCode.InvalidProviderPaymentId;
        }

        if (order.Status == PaymentOrderStatus.Completed)
        {
            return string.Equals(order.ProviderPaymentId, callback.ProviderPaymentId, StringComparison.Ordinal)
                ? PaymentErrorCode.None
                : PaymentErrorCode.InvalidProviderPaymentId;
        }

        return order.Status == PaymentOrderStatus.Pending
            ? PaymentErrorCode.None
            : PaymentErrorCode.OrderNotPayable;
    }

    public static PaymentErrorCode ValidateRefund(
        PaymentOrder order,
        string provider,
        VerifiedPaymentCallback callback)
    {
        if (!string.Equals(order.Provider, provider, StringComparison.Ordinal))
        {
            return PaymentErrorCode.ProviderMismatch;
        }

        if (callback.PlayerId is { } expectedPlayerId && expectedPlayerId != order.PlayerId)
        {
            return PaymentErrorCode.InvalidUser;
        }

        if (string.Equals(provider, VkVotesPaymentProvider.ProviderName, StringComparison.Ordinal))
        {
            if (order.VotesAmount is not > 0 || callback.VotesAmount != order.VotesAmount)
            {
                return PaymentErrorCode.InvalidAmount;
            }

            if (order.IsTestMode.HasValue && order.IsTestMode.Value != callback.IsTestMode)
            {
                return PaymentErrorCode.InvalidAmount;
            }

            if (string.IsNullOrWhiteSpace(order.ExternalUserId)
                || !string.Equals(callback.ExternalUserId, order.ExternalUserId, StringComparison.Ordinal))
            {
                return PaymentErrorCode.InvalidUser;
            }
        }
        else if (callback.VotesAmount is not null)
        {
            return PaymentErrorCode.InvalidAmount;
        }

        if (string.IsNullOrWhiteSpace(order.ProviderPaymentId)
            || !string.Equals(order.ProviderPaymentId, callback.ProviderPaymentId, StringComparison.Ordinal))
        {
            return PaymentErrorCode.InvalidProviderPaymentId;
        }

        if (order.Status is PaymentOrderStatus.Completed or PaymentOrderStatus.Refunded)
        {
            return PaymentErrorCode.None;
        }

        return order.Status == PaymentOrderStatus.Pending
            ? PaymentErrorCode.None
            : PaymentErrorCode.OrderNotPayable;
    }

    public static PaymentCallbackResultDto CallbackFailure(
        PaymentErrorCode code,
        Guid? orderId,
        PaymentOrderStatus? status,
        string message) =>
        new(false, code, orderId, status, null, false, message);

    public static string DescribeValidation(PaymentErrorCode code) => code switch
    {
        PaymentErrorCode.ProviderMismatch => "Callback provider does not match the order provider.",
        PaymentErrorCode.InvalidUser => "Callback user does not match the order owner.",
        PaymentErrorCode.InvalidAmount => "Callback amount or currency does not match the order.",
        PaymentErrorCode.InvalidProviderPaymentId => "Provider payment id is invalid or already bound to another payment.",
        PaymentErrorCode.OrderNotPayable => "Payment order is no longer payable.",
        _ => "Callback validation failed.",
    };
}
