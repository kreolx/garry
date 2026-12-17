using System.Data.Common;
using Hogsmeade.Server.Persistence.Entities;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Payments.Providers;

public sealed class YooKassaNotificationHandler(
    IOptions<YooKassaOptions> options,
    IYooKassaNotificationVerifier verifier,
    IPaymentService payments,
    ILogger<YooKassaNotificationHandler>? logger = null)
{
    public async Task<IResult> HandleAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!options.Value.HasOfficialConfiguration)
        {
            return ErrorResult(
                StatusCodes.Status503ServiceUnavailable,
                "yookassa_not_configured",
                "ЮKassa не настроена на сервере.");
        }

        try
        {
            var notification = await verifier.VerifyNotificationAsync(context, cancellationToken);
            if (!notification.IsValid)
            {
                logger?.LogWarning(
                    "Rejected invalid YooKassa notification: {ErrorCode} {ErrorMessage}",
                    notification.ErrorCode,
                    notification.ErrorMessage);
                return ErrorResult(
                    StatusCodes.Status400BadRequest,
                    notification.ErrorCode ?? "invalid_notification",
                    notification.ErrorMessage ?? "Некорректное уведомление ЮKassa.");
            }

            switch (notification.Kind)
            {
                case YooKassaNotificationKind.PaymentSucceeded when notification.Callback is { } paymentCallback:
                {
                    var completion = await payments.ProcessVerifiedCallbackAsync(
                        YooKassaPaymentProvider.ProviderName,
                        paymentCallback,
                        cancellationToken);
                    if (completion.Success)
                    {
                        logger?.LogInformation(
                            "Processed YooKassa payment.succeeded for payment {PaymentId} and order {OrderId}.",
                            notification.PaymentId,
                            notification.Callback?.OrderId);
                        return Results.Ok();
                    }

                    logger?.LogWarning(
                        "Failed to process YooKassa payment.succeeded for payment {PaymentId} and order {OrderId}: {ErrorCode} {Message}",
                        notification.PaymentId,
                        notification.Callback?.OrderId,
                        completion.ErrorCode,
                        completion.Message);
                    return ErrorResult(StatusCodes.Status400BadRequest, ToErrorCode(completion.ErrorCode), completion.Message ?? "Не удалось обработать платёж.");
                }

                case YooKassaNotificationKind.PaymentCanceled when notification.Callback is { } cancelCallback:
                {
                    var cancellation = await payments.ProcessRefundAsync(
                        YooKassaPaymentProvider.ProviderName,
                        cancelCallback,
                        cancellationToken);
                    if (cancellation.Success || IsCancelledReplay(cancellation))
                    {
                        return Results.Ok();
                    }

                    return ErrorResult(StatusCodes.Status400BadRequest, ToErrorCode(cancellation.ErrorCode), cancellation.Message ?? "Не удалось обработать отмену платежа.");
                }

                case YooKassaNotificationKind.RefundSucceeded when notification.IsPartialRefund:
                    logger?.LogWarning(
                        "Partial YooKassa refund {RefundId} for payment {PaymentId} requires manual review; wallet was not changed.",
                        notification.RefundId,
                        notification.PaymentId);
                    return Results.Ok();

                case YooKassaNotificationKind.RefundSucceeded when notification.Callback is { } refundCallback:
                {
                    var refund = await payments.ProcessRefundAsync(
                        YooKassaPaymentProvider.ProviderName,
                        refundCallback,
                        cancellationToken);
                    if (refund.Success || IsCancelledReplay(refund))
                    {
                        return Results.Ok();
                    }

                    return ErrorResult(StatusCodes.Status400BadRequest, ToErrorCode(refund.ErrorCode), refund.Message ?? "Не удалось обработать возврат платежа.");
                }

                default:
                    return Results.Ok();
            }
        }
        catch (Exception ex) when (ex is DbException or TimeoutException)
        {
            logger?.LogWarning(ex, "Temporary storage failure while processing a YooKassa notification; requesting YooKassa retry.");
            return ErrorResult(
                StatusCodes.Status500InternalServerError,
                "temporary_storage_failure",
                "Временная ошибка хранилища. Повторите уведомление позже.");
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger?.LogWarning(ex, "Temporary YooKassa API failure while processing a notification; requesting YooKassa retry.");
            return ErrorResult(
                StatusCodes.Status500InternalServerError,
                "yookassa_unavailable",
                "Временная ошибка связи с ЮKassa. Повторите уведомление позже.");
        }
    }

    private static bool IsCancelledReplay(PaymentCallbackResultDto result) =>
        result.ErrorCode == PaymentErrorCode.OrderNotPayable
        && result.Status == PaymentOrderStatus.Cancelled;

    private static string ToErrorCode(PaymentErrorCode errorCode) => errorCode switch
    {
        PaymentErrorCode.OrderNotFound => "order_not_found",
        PaymentErrorCode.InvalidAmount => "invalid_amount",
        PaymentErrorCode.ProviderMismatch => "provider_mismatch",
        PaymentErrorCode.InvalidProviderPaymentId => "invalid_payment_id",
        PaymentErrorCode.OrderNotPayable => "order_not_payable",
        _ => "payment_processing_failed",
    };

    private static IResult ErrorResult(int statusCode, string error, string message) =>
        Results.Json(new { error, message }, statusCode: statusCode);
}
